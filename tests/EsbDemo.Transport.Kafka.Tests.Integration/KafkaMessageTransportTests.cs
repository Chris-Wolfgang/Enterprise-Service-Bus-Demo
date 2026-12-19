using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace EsbDemo.Transport.Kafka.Tests.Integration;

/// <summary>What the Kafka transport does beyond the transport contract.</summary>
[Collection(KafkaCollection.Name)]
public sealed class KafkaMessageTransportTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);



    private readonly KafkaBroker _broker;



    public KafkaMessageTransportTests(KafkaBroker broker)
    {
        _broker = broker;
    }



    [Fact]
    public async Task A_broker_that_cannot_be_reached_fails_the_start_within_the_startup_timeout()
    {
        var options = new KafkaTransportOptions { BootstrapServers = "127.0.0.1:1", StartupTimeout = TimeSpan.FromSeconds(2) };
        await using var sut = new KafkaMessageTransport(options);
        var started = DateTimeOffset.UtcNow;

        await Assert.ThrowsAnyAsync<KafkaException>(() => sut.StartAsync([new TransportSubscription("CRM", ["account.update"])], CancellationToken.None));

        Assert.InRange(DateTimeOffset.UtcNow - started, TimeSpan.Zero, TimeSpan.FromSeconds(30));
        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.PublishAsync(Envelope(1, "account.update"), CancellationToken.None));
        Assert.Same(options, sut.Options);
    }



    [Fact]
    public async Task A_value_that_is_not_an_envelope_is_skipped_and_logged_and_the_next_message_is_delivered()
    {
        var options = _broker.NewOptions();
        var logger = new FakeLogger<KafkaMessageTransport>();
        await using var sut = new KafkaMessageTransport(options, logger);
        var received = new List<MessageEnvelope>();
        sut.MessageReceived += (_, e) => { lock (received) received.Add(e.Envelope); };
        await sut.StartAsync([new TransportSubscription("CRM", ["account.update"])], CancellationToken.None);

        using (var producer = new ProducerBuilder<string?, string>(new ProducerConfig { BootstrapServers = options.BootstrapServers }).Build())
            await producer.ProduceAsync(options.TopicPrefix + "account.update", new Message<string?, string> { Value = "not an envelope" });

        await sut.PublishAsync(Envelope(2, "account.update"), CancellationToken.None);
        await WaitUntilAsync(() => { lock (received) return received.Count == 1; });

        Assert.Equal(2, Assert.Single(received).Sequence);
        var skipped = Assert.Single(logger.Collector.GetSnapshot(), r => r.Level == LogLevel.Warning);
        Assert.Contains("is not a bus envelope", skipped.Message, StringComparison.Ordinal);
    }



    [Fact]
    public async Task A_handler_that_throws_is_logged_and_the_message_still_counts_as_delivered()
    {
        var options = _broker.NewOptions();
        var logger = new FakeLogger<KafkaMessageTransport>();
        await using var sut = new KafkaMessageTransport(options, logger);
        sut.MessageReceived += (_, _) => throw new InvalidOperationException("handler failed");
        await sut.StartAsync([new TransportSubscription("CRM", ["account.update"])], CancellationToken.None);

        await sut.PublishAsync(Envelope(1, "account.update"), CancellationToken.None);
        await WaitUntilAsync(() => logger.Collector.GetSnapshot().Any(r => r.Level == LogLevel.Error));
        await WaitUntilAsync(async () => await sut.GetBacklogAsync("CRM", CancellationToken.None) == 0);

        var fault = Assert.Single(logger.Collector.GetSnapshot(), r => r.Level == LogLevel.Error);
        Assert.Equal("handler failed", fault.Exception?.Message);
    }



    [Fact]
    public async Task A_restarted_transport_reuses_the_topics_and_continues_after_the_last_delivered_message()
    {
        var options = _broker.NewOptions();
        var subscriptions = new[] { new TransportSubscription("CRM", ["account.update"]) };
        var received = new List<long>();

        await using (var first = new KafkaMessageTransport(options))
        {
            first.MessageReceived += (_, e) => { lock (received) received.Add(e.Envelope.Sequence); };
            await first.StartAsync(subscriptions, CancellationToken.None);
            await first.PublishAsync(Envelope(1, "account.update"), CancellationToken.None);
            await WaitUntilAsync(() => { lock (received) return received.Count == 1; });
        }

        await using var second = new KafkaMessageTransport(options);
        second.MessageReceived += (_, e) => { lock (received) received.Add(e.Envelope.Sequence); };
        await second.StartAsync(subscriptions, CancellationToken.None);
        await second.PublishAsync(Envelope(2, "account.update"), CancellationToken.None);
        await WaitUntilAsync(() => { lock (received) return received.Count == 2; });

        Assert.Equal([1L, 2L], received);
    }



    [Fact]
    public async Task An_app_paused_before_the_start_keeps_its_messages_in_the_broker_until_it_resumes()
    {
        var options = _broker.NewOptions();
        await using var sut = new KafkaMessageTransport(options);
        var received = new List<(string App, long Sequence)>();
        sut.MessageReceived += (_, e) => { lock (received) received.Add((e.App, e.Envelope.Sequence)); };
        await sut.PauseAsync("CRM", CancellationToken.None);
        await sut.PauseAsync("ERP", CancellationToken.None);
        await sut.ResumeAsync("ERP", CancellationToken.None);
        await sut.StartAsync
        (
            [new TransportSubscription("CRM", ["account.update"]), new TransportSubscription("ERP", ["account.update"])],
            CancellationToken.None
        );

        await sut.PublishAsync(Envelope(1, "account.update"), CancellationToken.None);
        await sut.PublishAsync(Envelope(2, "account.update"), CancellationToken.None);
        await WaitUntilAsync(() => { lock (received) return received.Count == 2; });
        await WaitUntilAsync(async () => await sut.GetBacklogAsync("CRM", CancellationToken.None) == 2);
        await sut.ResumeAsync("CRM", CancellationToken.None);
        await WaitUntilAsync(() => { lock (received) return received.Count == 4; });

        Assert.Equal([("ERP", 1L), ("ERP", 2L), ("CRM", 1L), ("CRM", 2L)], received);
    }



    [Fact]
    public async Task Publishing_to_a_topic_nobody_subscribes_to_creates_it_and_delivers_nothing()
    {
        var options = _broker.NewOptions();
        await using var sut = new KafkaMessageTransport(options);
        var received = 0;
        sut.MessageReceived += (_, _) => Interlocked.Increment(ref received);
        await sut.StartAsync([new TransportSubscription("CRM", ["account.update"])], CancellationToken.None);

        await sut.PublishAsync(Envelope(1, "invoice.sent"), CancellationToken.None);
        await sut.PublishAsync(Envelope(2, "invoice.sent"), CancellationToken.None);

        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = options.BootstrapServers }).Build();
        var described = await admin.DescribeTopicsAsync(TopicCollection.OfTopicNames([options.TopicPrefix + "invoice.sent"]));
        Assert.Equal(ErrorCode.NoError, Assert.Single(described.TopicDescriptions).Error.Code);
        Assert.Equal(0, Volatile.Read(ref received));
    }



    private static MessageEnvelope Envelope(long sequence, string topic) =>
        new()
        {
            Sequence = sequence,
            Topic = topic,
            SourceApp = "Tests",
            Fields = new Dictionary<string, string>(StringComparer.Ordinal) { ["N"] = sequence.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            Timestamp = DateTimeOffset.UtcNow
        };



    private static Task WaitUntilAsync(Func<bool> condition) =>
        WaitUntilAsync(() => Task.FromResult(condition()));



    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTimeOffset.UtcNow + Timeout;
        while (!await condition())
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, "The condition did not hold in time.");
            await Task.Delay(50);
        }
    }
}
