using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using RabbitMQ.Stream.Client;
using RabbitMQ.Stream.Client.Reliable;

namespace EsbDemo.Transport.RabbitMQ.Tests.Integration;

/// <summary>What the RabbitMQ Streams transport does beyond the transport contract.</summary>
[Collection(RabbitMQCollection.Name)]
public sealed class RabbitMQMessageTransportTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);



    private readonly RabbitMQBroker _broker;



    public RabbitMQMessageTransportTests(RabbitMQBroker broker)
    {
        _broker = broker;
    }



    [Fact]
    public async Task A_broker_that_cannot_be_reached_fails_the_start_and_leaves_the_transport_not_started()
    {
        var options = new RabbitMQTransportOptions { Host = "127.0.0.1", Port = 1 };
        await using var sut = new RabbitMQMessageTransport(options);
        var started = DateTimeOffset.UtcNow;

        await Assert.ThrowsAsync<StreamSystemInitialisationException>(() => sut.StartAsync([new TransportSubscription("CRM", ["account.update"])], CancellationToken.None));

        Assert.InRange(DateTimeOffset.UtcNow - started, TimeSpan.Zero, TimeSpan.FromSeconds(30));
        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.PublishAsync(Envelope(1, "account.update"), CancellationToken.None));
        Assert.Equal(0, await sut.GetBacklogAsync("CRM", CancellationToken.None));
        Assert.Same(options, sut.Options);
        Assert.Equal("RabbitMQ", sut.Name);
    }



    [Fact]
    public async Task A_wrong_password_fails_the_start()
    {
        var options = _broker.NewOptions();
        options.Password = "wrong";
        await using var sut = new RabbitMQMessageTransport(options);

        await Assert.ThrowsAsync<AuthenticationFailureException>(() => sut.StartAsync([new TransportSubscription("CRM", ["account.update"])], CancellationToken.None));
    }



    [Fact]
    public async Task With_TLS_on_the_transport_does_not_connect_to_a_broker_port_without_TLS()
    {
        var options = _broker.NewOptions();
        options.UseTls = true;
        await using var sut = new RabbitMQMessageTransport(options);

        await Assert.ThrowsAsync<SslException>(() => sut.StartAsync([new TransportSubscription("CRM", ["account.update"])], CancellationToken.None));
    }



    [Fact]
    public async Task A_message_that_is_not_an_envelope_is_skipped_and_logged_and_the_next_message_is_delivered()
    {
        var options = _broker.NewOptions();
        var logger = new FakeLogger<RabbitMQMessageTransport>();
        await using var sut = new RabbitMQMessageTransport(options, logger);
        var received = new List<MessageEnvelope>();
        sut.MessageReceived += (_, e) => { lock (received) received.Add(e.Envelope); };
        await sut.StartAsync([new TransportSubscription("CRM", ["account.update"])], CancellationToken.None);

        var system = await ConnectAsync(options);
        // Closing the producer before the broker confirms the message can drop it.
        var confirmed = new TaskCompletionSource<ConfirmationStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        var producer = await Producer.Create
        (
            new ProducerConfig(system, options.StreamPrefix + "account.update")
            {
                ConfirmationHandler = c =>
                {
                    confirmed.TrySetResult(c.Status);
                    return Task.CompletedTask;
                }
            }
        );
        await producer.Send(new Message(Encoding.UTF8.GetBytes("not an envelope")));
        Assert.Equal(ConfirmationStatus.Confirmed, await confirmed.Task.WaitAsync(Timeout));
        await producer.Close();
        await WaitUntilAsync(() => logger.Collector.GetSnapshot().Any(r => r.Level == LogLevel.Warning));
        await system.Close();

        await sut.PublishAsync(Envelope(2, "account.update"), CancellationToken.None);
        await WaitUntilAsync(() => { lock (received) return received.Count == 1; });

        Assert.Equal(2, Assert.Single(received).Sequence);
        var skipped = Assert.Single(logger.Collector.GetSnapshot(), r => r.Level == LogLevel.Warning);
        Assert.Contains("at offset 0: it is not a bus envelope", skipped.Message, StringComparison.Ordinal);
        Assert.Equal(1, await sut.ReplayAsync("CRM", 1, CancellationToken.None));
    }



    [Fact]
    public async Task A_handler_that_throws_is_logged_and_the_message_still_counts_as_delivered()
    {
        var logger = new FakeLogger<RabbitMQMessageTransport>();
        await using var sut = new RabbitMQMessageTransport(_broker.NewOptions(), logger);
        sut.MessageReceived += (_, _) => throw new InvalidOperationException("handler failed");
        await sut.StartAsync([new TransportSubscription("CRM", ["account.update"])], CancellationToken.None);

        await sut.PublishAsync(Envelope(1, "account.update"), CancellationToken.None);
        await WaitUntilAsync(() => logger.Collector.GetSnapshot().Any(r => r.Level == LogLevel.Error));
        await WaitUntilAsync(async () => await sut.GetBacklogAsync("CRM", CancellationToken.None) == 0);

        var fault = Assert.Single(logger.Collector.GetSnapshot(), r => r.Level == LogLevel.Error);
        Assert.Equal("handler failed", fault.Exception?.Message);
    }



    [Fact]
    public async Task A_restarted_transport_reuses_the_streams_and_continues_after_the_last_delivered_message()
    {
        var options = _broker.NewOptions();
        var subscriptions = new[] { new TransportSubscription("CRM", ["account.update"]) };
        var received = new List<long>();

        await using (var first = new RabbitMQMessageTransport(options))
        {
            first.MessageReceived += (_, e) => { lock (received) received.Add(e.Envelope.Sequence); };
            await first.StartAsync(subscriptions, CancellationToken.None);
            await first.PublishAsync(Envelope(1, "account.update"), CancellationToken.None);
            await WaitUntilAsync(() => { lock (received) return received.Count == 1; });
        }

        await using var second = new RabbitMQMessageTransport(options);
        second.MessageReceived += (_, e) => { lock (received) received.Add(e.Envelope.Sequence); };
        await second.StartAsync(subscriptions, CancellationToken.None);
        await second.PublishAsync(Envelope(2, "account.update"), CancellationToken.None);
        await WaitUntilAsync(() => { lock (received) return received.Count == 2; });

        Assert.Equal([1L, 2L], received);
    }



    [Fact]
    public async Task An_app_paused_before_the_start_keeps_the_messages_already_waiting_in_the_broker_until_it_resumes()
    {
        var options = _broker.NewOptions();
        await using (var earlier = new RabbitMQMessageTransport(options))
        {
            await earlier.PauseAsync("CRM", CancellationToken.None);
            await earlier.StartAsync([new TransportSubscription("CRM", ["account.update"])], CancellationToken.None);
            await earlier.PublishAsync(Envelope(1, "account.update"), CancellationToken.None);
            await earlier.PublishAsync(Envelope(2, "account.update"), CancellationToken.None);
        }

        await using var sut = new RabbitMQMessageTransport(options);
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

        await WaitUntilAsync(() => { lock (received) return received.Count == 2; });
        Assert.Equal(2, await sut.GetBacklogAsync("CRM", CancellationToken.None));
        await sut.ResumeAsync("CRM", CancellationToken.None);
        await WaitUntilAsync(() => { lock (received) return received.Count == 4; });

        Assert.Equal([("ERP", 1L), ("ERP", 2L), ("CRM", 1L), ("CRM", 2L)], received);
    }



    [Fact]
    public async Task The_backlog_stays_exact_after_many_deliveries_have_moved_the_apps_positions()
    {
        await using var sut = new RabbitMQMessageTransport(_broker.NewOptions());
        var received = new StrongBox<int>();
        sut.MessageReceived += (_, _) => Interlocked.Increment(ref received.Value);
        await sut.StartAsync([new TransportSubscription("CRM", ["account.update"]), new TransportSubscription("ERP", ["account.update"])], CancellationToken.None);

        for (var sequence = 1; sequence <= 20; sequence++)
        {
            await sut.PublishAsync(Envelope(sequence, "account.update"), CancellationToken.None);
            var delivered = sequence * 2;
            await WaitUntilAsync(() => Volatile.Read(ref received.Value) == delivered);
        }

        await sut.PauseAsync("CRM", CancellationToken.None);
        await sut.PublishAsync(Envelope(21, "account.update"), CancellationToken.None);
        await WaitUntilAsync(() => Volatile.Read(ref received.Value) == 41);

        Assert.Equal(1, await sut.GetBacklogAsync("CRM", CancellationToken.None));
    }



    [Fact]
    public async Task Publishing_to_a_topic_nobody_subscribes_to_creates_its_stream_and_delivers_nothing()
    {
        var options = _broker.NewOptions();
        await using var sut = new RabbitMQMessageTransport(options);
        var received = new StrongBox<int>();
        sut.MessageReceived += (_, _) => Interlocked.Increment(ref received.Value);
        await sut.StartAsync([new TransportSubscription("CRM", ["account.update"])], CancellationToken.None);

        await sut.PublishAsync(Envelope(1, "invoice.sent"), CancellationToken.None);
        await sut.PublishAsync(Envelope(2, "invoice.sent"), CancellationToken.None);

        var system = await ConnectAsync(options);
        Assert.True(await system.StreamExists(options.StreamPrefix + "invoice.sent"));
        await system.Close();
        Assert.Equal(0, Volatile.Read(ref received.Value));
    }



    [Fact]
    public async Task A_cancelled_publish_to_a_new_topic_throws_and_creates_no_stream()
    {
        var options = _broker.NewOptions();
        await using var sut = new RabbitMQMessageTransport(options);
        await sut.StartAsync([new TransportSubscription("CRM", ["account.update"])], CancellationToken.None);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sut.PublishAsync(Envelope(1, "invoice.sent"), cancelled.Token));

        var system = await ConnectAsync(options);
        Assert.False(await system.StreamExists(options.StreamPrefix + "invoice.sent"));
        await system.Close();
    }



    [Fact]
    public async Task A_replay_includes_the_messages_whose_publish_had_not_finished_yet()
    {
        await using var sut = new RabbitMQMessageTransport(_broker.NewOptions());
        var replayed = new List<long>();
        sut.MessageReceived += (_, e) => { if (e.IsReplay) lock (replayed) replayed.Add(e.Envelope.Sequence); };
        await sut.PauseAsync("ERP", CancellationToken.None);
        await sut.StartAsync([new TransportSubscription("ERP", ["account.create", "order.place"])], CancellationToken.None);

        var publishing = Enumerable
            .Range(1, 50)
            .Select(i => sut.PublishAsync(Envelope(i, i % 2 == 0 ? "account.create" : "order.place"), CancellationToken.None))
            .ToList();
        var count = await sut.ReplayAsync("ERP", 1, CancellationToken.None);
        await Task.WhenAll(publishing);

        Assert.Equal(50, count);
        Assert.Equal(Enumerable.Range(1, 50).Select(i => (long)i), replayed);
        Assert.Equal(0, await sut.GetBacklogAsync("ERP", CancellationToken.None));
    }



    [Fact]
    public async Task A_replay_for_an_app_whose_topics_hold_no_messages_delivers_nothing()
    {
        await using var sut = new RabbitMQMessageTransport(_broker.NewOptions());
        var replayed = new StrongBox<int>();
        sut.MessageReceived += (_, e) => { if (e.IsReplay) Interlocked.Increment(ref replayed.Value); };
        await sut.StartAsync([new TransportSubscription("ERP", ["account.create", "order.place"])], CancellationToken.None);

        Assert.Equal(0, await sut.ReplayAsync("ERP", 1, CancellationToken.None));

        Assert.Equal(0, Volatile.Read(ref replayed.Value));
        Assert.Equal(0, await sut.GetBacklogAsync("ERP", CancellationToken.None));
    }



    [Fact]
    public async Task A_broker_that_fails_makes_publishing_fail_and_does_not_stop_the_transport_from_closing()
    {
        // A broker of its own, as the other tests need theirs.
        var broker = new RabbitMQBroker();
        await broker.InitializeAsync();
        var options = broker.NewOptions();
        var logger = new FakeLogger<RabbitMQMessageTransport>();
        var sut = new RabbitMQMessageTransport(options, logger);
        await sut.StartAsync([new TransportSubscription("CRM", ["account.update"])], CancellationToken.None);
        await sut.PublishAsync(Envelope(1, "account.update"), CancellationToken.None);

        options.Timeout = TimeSpan.FromSeconds(5);
        await broker.StopAsync();

        await Assert.ThrowsAsync<IOException>(() => sut.PublishAsync(Envelope(2, "account.update"), CancellationToken.None)).WaitAsync(Timeout);
        await sut.DisposeAsync().AsTask().WaitAsync(Timeout);
        await broker.DisposeAsync();
        Assert.Contains(logger.Collector.GetSnapshot(), r => r.Message.StartsWith("The RabbitMQ transport could not close cleanly", StringComparison.Ordinal));
    }



    private static Task<StreamSystem> ConnectAsync(RabbitMQTransportOptions options)
    {
        var endpoint = new DnsEndPoint(options.Host, options.Port);
        return StreamSystem.Create
        (
            new StreamSystemConfig
            {
                Endpoints = [endpoint],
                AddressResolver = new AddressResolver(endpoint),
                UserName = options.UserName,
                Password = options.Password
            }
        );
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
