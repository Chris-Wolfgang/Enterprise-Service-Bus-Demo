using System.Runtime.CompilerServices;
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
        var received = new StrongBox<int>();
        sut.MessageReceived += (_, _) => Interlocked.Increment(ref received.Value);
        await sut.StartAsync([new TransportSubscription("CRM", ["account.update"])], CancellationToken.None);

        await sut.PublishAsync(Envelope(1, "invoice.sent"), CancellationToken.None);
        await sut.PublishAsync(Envelope(2, "invoice.sent"), CancellationToken.None);

        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = options.BootstrapServers }).Build();
        var described = await admin.DescribeTopicsAsync(TopicCollection.OfTopicNames([options.TopicPrefix + "invoice.sent"]));
        Assert.Equal(ErrorCode.NoError, Assert.Single(described.TopicDescriptions).Error.Code);
        Assert.Equal(0, Volatile.Read(ref received.Value));
    }



    [Fact]
    public async Task An_app_paused_before_the_start_keeps_the_messages_already_waiting_in_the_broker_until_it_resumes()
    {
        var options = _broker.NewOptions();
        await using (var earlier = new KafkaMessageTransport(options))
        {
            await earlier.PauseAsync("CRM", CancellationToken.None);
            await earlier.StartAsync([new TransportSubscription("CRM", ["account.update"])], CancellationToken.None);
            await earlier.PublishAsync(Envelope(1, "account.update"), CancellationToken.None);
            await earlier.PublishAsync(Envelope(2, "account.update"), CancellationToken.None);
        }

        await using var sut = new KafkaMessageTransport(options);
        var received = new List<(string App, long Sequence)>();
        sut.MessageReceived += (_, e) => { lock (received) received.Add((e.App, e.Envelope.Sequence)); };
        await sut.PauseAsync("CRM", CancellationToken.None);
        await sut.StartAsync
        (
            [new TransportSubscription("CRM", ["account.update"]), new TransportSubscription("ERP", ["account.update"])],
            CancellationToken.None
        );

        await WaitUntilAsync(() => { lock (received) return received.Count == 2; });
        Assert.Equal(2, await sut.GetBacklogAsync("CRM", CancellationToken.None));
        await sut.ResumeAsync("CRM", CancellationToken.None);
        await WaitUntilAsync(() => { lock (received) return received.Count == 4; });

        Assert.Equal([("ERP", 1L), ("ERP", 2L), ("CRM", 1L), ("CRM", 2L)], received);
    }



    [Fact]
    public async Task The_transport_is_named_Kafka()
    {
        await using var sut = new KafkaMessageTransport(_broker.NewOptions());

        Assert.Equal("Kafka", sut.Name);
    }



    [Fact]
    public async Task A_cancelled_publish_to_a_new_topic_throws_and_creates_no_topic()
    {
        var options = _broker.NewOptions();
        await using var sut = new KafkaMessageTransport(options);
        await sut.StartAsync([new TransportSubscription("CRM", ["account.update"])], CancellationToken.None);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sut.PublishAsync(Envelope(1, "invoice.sent"), cancelled.Token));

        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = options.BootstrapServers }).Build();
        var missing = await Assert.ThrowsAsync<DescribeTopicsException>(() => admin.DescribeTopicsAsync(TopicCollection.OfTopicNames([options.TopicPrefix + "invoice.sent"])));
        Assert.Equal(ErrorCode.UnknownTopicOrPart, Assert.Single(missing.Results.TopicDescriptions).Error.Code);
    }



    [Fact]
    public async Task A_consumer_whose_topic_is_deleted_from_the_broker_logs_the_fault()
    {
        var options = OptionsThatNeverRecreateTopics();
        var logger = new FakeLogger<KafkaMessageTransport>();
        await using var sut = new KafkaMessageTransport(options, logger);
        await sut.StartAsync([new TransportSubscription("CRM", ["account.update"])], CancellationToken.None);

        await DeleteTopicAsync(options, "account.update");
        await WaitUntilAsync(() => logger.Collector.GetSnapshot().Any(r => r.Level == LogLevel.Error));

        var fault = Assert.Single(logger.Collector.GetSnapshot(), r => r.Level == LogLevel.Error);
        Assert.Equal("The Kafka consumer for CRM failed", fault.Message);
        Assert.IsType<ConsumeException>(fault.Exception);
    }



    [Fact]
    public async Task A_replay_includes_the_messages_whose_publish_had_not_reached_the_broker_yet()
    {
        var options = _broker.NewOptions();
        // The producer holds each message for a second before sending it, so the publishes are still
        // under way when the replay starts.
        options.Settings["linger.ms"] = "1000";
        await using var sut = new KafkaMessageTransport(options);
        var replayed = new List<long>();
        sut.MessageReceived += (_, e) => { if (e.IsReplay) lock (replayed) replayed.Add(e.Envelope.Sequence); };
        await sut.PauseAsync("ERP", CancellationToken.None);
        await sut.StartAsync([new TransportSubscription("ERP", ["account.create", "order.place"])], CancellationToken.None);

        var publishing = new[]
        {
            sut.PublishAsync(Envelope(1, "account.create"), CancellationToken.None),
            sut.PublishAsync(Envelope(2, "order.place"), CancellationToken.None)
        };
        var count = await sut.ReplayAsync("ERP", 1, CancellationToken.None);
        await Task.WhenAll(publishing);

        Assert.Equal(2, count);
        Assert.Equal([1L, 2L], replayed);
        Assert.Equal(0, await sut.GetBacklogAsync("ERP", CancellationToken.None));
    }



    [Fact]
    public async Task A_replay_for_an_app_whose_topics_hold_no_messages_delivers_nothing()
    {
        await using var sut = new KafkaMessageTransport(_broker.NewOptions());
        var replayed = new StrongBox<int>();
        sut.MessageReceived += (_, e) => { if (e.IsReplay) Interlocked.Increment(ref replayed.Value); };
        await sut.StartAsync([new TransportSubscription("ERP", ["account.create", "order.place"])], CancellationToken.None);

        Assert.Equal(0, await sut.ReplayAsync("ERP", 1, CancellationToken.None));

        Assert.Equal(0, Volatile.Read(ref replayed.Value));
        Assert.Equal(0, await sut.GetBacklogAsync("ERP", CancellationToken.None));
    }



    [Fact]
    public async Task A_replay_skips_the_messages_the_broker_no_longer_keeps_and_still_finishes()
    {
        var options = _broker.NewOptions();
        await using var sut = new KafkaMessageTransport(options);
        var replayed = new List<long>();
        sut.MessageReceived += (_, e) => { if (e.IsReplay) lock (replayed) replayed.Add(e.Envelope.Sequence); };
        await sut.PauseAsync("ERP", CancellationToken.None);
        await sut.StartAsync([new TransportSubscription("ERP", ["account.create", "order.place"])], CancellationToken.None);
        await sut.PublishAsync(Envelope(1, "account.create"), CancellationToken.None);
        await sut.PublishAsync(Envelope(2, "order.place"), CancellationToken.None);
        using (var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = options.BootstrapServers }).Build())
        {
            // What the broker does itself once the messages are older than the retention.
            await admin.DeleteRecordsAsync([new TopicPartitionOffset(options.TopicPrefix + "account.create", 0, 1)]);
        }

        var count = await sut.ReplayAsync("ERP", 1, CancellationToken.None).WaitAsync(Timeout);

        Assert.Equal(1, count);
        Assert.Equal([2L], replayed);
        Assert.Equal(0, await sut.GetBacklogAsync("ERP", CancellationToken.None));
    }



    [Fact]
    public async Task A_replay_to_an_app_whose_topic_was_deleted_from_the_broker_retries_until_the_startup_timeout_then_fails()
    {
        var options = OptionsThatNeverRecreateTopics();
        options.StartupTimeout = TimeSpan.FromSeconds(2);
        var logger = new FakeLogger<KafkaMessageTransport>();
        await using var sut = new KafkaMessageTransport(options, logger);
        await sut.StartAsync([new TransportSubscription("ERP", ["account.create", "order.place"])], CancellationToken.None);
        await DeleteTopicAsync(options, "order.place");
        // The consumer's fault shows the broker no longer has the topic.
        await WaitUntilAsync(() => logger.Collector.GetSnapshot().Any(r => r.Level == LogLevel.Error));
        var started = DateTimeOffset.UtcNow;

        await Assert.ThrowsAsync<ListOffsetsException>(() => sut.ReplayAsync("ERP", 1, CancellationToken.None));

        Assert.True(DateTimeOffset.UtcNow - started >= options.StartupTimeout, "The replay gave up before the startup timeout.");
    }



    [Fact]
    public async Task A_topic_deleted_from_the_broker_counts_as_empty_in_the_backlog_and_the_other_topics_still_count()
    {
        var options = OptionsThatNeverRecreateTopics();
        var logger = new FakeLogger<KafkaMessageTransport>();
        await using var sut = new KafkaMessageTransport(options, logger);
        await sut.PauseAsync("ERP", CancellationToken.None);
        await sut.StartAsync([new TransportSubscription("ERP", ["account.create", "order.place"])], CancellationToken.None);
        await sut.PublishAsync(Envelope(1, "account.create"), CancellationToken.None);
        await sut.PublishAsync(Envelope(2, "order.place"), CancellationToken.None);
        Assert.Equal(2, await sut.GetBacklogAsync("ERP", CancellationToken.None));
        await DeleteTopicAsync(options, "order.place");
        // The consumer's fault shows the broker no longer has the topic.
        await WaitUntilAsync(() => logger.Collector.GetSnapshot().Any(r => r.Level == LogLevel.Error));
        var asked = DateTimeOffset.UtcNow;

        Assert.Equal(1, await sut.GetBacklogAsync("ERP", CancellationToken.None));

        Assert.True(DateTimeOffset.UtcNow - asked < options.StartupTimeout, "The deleted topic was retried until the startup timeout.");
    }



    // A transport whose clients never create a topic by asking for it, and look at the broker's
    // topics every half second, so a deleted topic stays deleted and its consumer notices at once.
    private KafkaTransportOptions OptionsThatNeverRecreateTopics()
    {
        var options = _broker.NewOptions();
        options.Settings["allow.auto.create.topics"] = "false";
        options.Settings["topic.metadata.refresh.interval.ms"] = "500";
        return options;
    }



    private static async Task DeleteTopicAsync(KafkaTransportOptions options, string topic)
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = options.BootstrapServers }).Build();
        await admin.DeleteTopicsAsync([options.TopicPrefix + topic]);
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
