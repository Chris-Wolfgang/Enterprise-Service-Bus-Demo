using System.Collections.Concurrent;
using System.Globalization;

// This file is shared source linked into each provider's test project, so its namespace names the
// contract suite, not the folder of whichever project InspectCode sees it in.
// ReSharper disable once CheckNamespace
namespace EsbDemo.Transport.Tests.Contract;

// Compiled into every transport test project (see the <Compile Include> link in each csproj), so
// each provider runs the same suite: the in-memory transport in EsbDemo.Transport.Tests.Unit, real brokers in
// their integration test projects.

/// <summary>
/// The behaviour every <see cref="IMessageTransport"/> provider must have. A provider's test class
/// derives from this and supplies a new, unstarted transport for each test.
/// </summary>
public abstract class MessageTransportContractTests
{
    /// <summary>The apps and topics every test starts the transport with.</summary>
    protected static readonly IReadOnlyCollection<TransportSubscription> Subscriptions =
    [
        new("Orders", ["order.place"]),
        new("Billing", ["order.place", "invoice.sent"]),
        new("Shipping", ["order.placed"]),
        new("Sender", ["invoice.sent"])
    ];



    private readonly TimeSpan _deliveryTimeout;
    private readonly TimeSpan _quietPeriod;



    /// <summary>Sets how long the tests wait for the provider's deliveries.</summary>
    /// <param name="deliveryTimeout">How long a test waits for an expected delivery.</param>
    /// <param name="quietPeriod">
    /// How long a test waits before it concludes that no further message will arrive: zero for a
    /// transport that delivers before <see cref="IMessageTransport.PublishAsync"/> returns.
    /// </param>
    protected MessageTransportContractTests(TimeSpan deliveryTimeout, TimeSpan quietPeriod)
    {
        _deliveryTimeout = deliveryTimeout;
        _quietPeriod = quietPeriod;
    }



    /// <summary>Creates a new, unstarted transport that no other test uses.</summary>
    protected abstract Task<IMessageTransport> CreateTransportAsync();



    [Fact]
    public async Task A_published_message_reaches_its_subscriber_with_every_property_intact()
    {
        await using var sut = await StartAsync();
        var log = new DeliveryLog(sut);
        var sent = Envelope(1, "order.placed", "Orders", correlationId: null);

        await sut.PublishAsync(sent, CancellationToken.None);

        var received = Assert.Single(await log.WaitForAsync("Shipping", 1, _deliveryTimeout));
        Assert.Equal(sent with { Fields = received.Fields }, received);
        Assert.Equal(sent.Fields, received.Fields);
    }



    [Fact]
    public async Task A_message_fans_out_to_every_subscriber_of_its_topic_and_to_no_other_app()
    {
        await using var sut = await StartAsync();
        var log = new DeliveryLog(sut);

        await sut.PublishAsync(Envelope(1, "order.place", "Shop"), CancellationToken.None);

        await log.WaitForAsync("Orders", 1, _deliveryTimeout);
        await log.WaitForAsync("Billing", 1, _deliveryTimeout);
        await Task.Delay(_quietPeriod);
        Assert.Equal(new[] { "Billing", "Orders" }, log.Apps().Order(StringComparer.Ordinal));
    }



    [Fact]
    public async Task A_publisher_gets_a_copy_of_its_own_message_only_when_it_subscribes_to_the_topic()
    {
        await using var sut = await StartAsync();
        var log = new DeliveryLog(sut);

        await sut.PublishAsync(Envelope(1, "order.placed", "Sender"), CancellationToken.None);
        await sut.PublishAsync(Envelope(2, "invoice.sent", "Sender"), CancellationToken.None);

        var own = Assert.Single(await log.WaitForAsync("Sender", 1, _deliveryTimeout));
        await log.WaitForAsync("Billing", 1, _deliveryTimeout);
        await log.WaitForAsync("Shipping", 1, _deliveryTimeout);
        await Task.Delay(_quietPeriod);
        Assert.Equal(("invoice.sent", "Sender"), (own.Topic, own.SourceApp));
        Assert.Single(log.For("Sender"));
    }



    [Fact]
    public async Task Each_subscriber_gets_its_own_copy_of_the_fields()
    {
        await using var sut = await StartAsync();
        var log = new DeliveryLog(sut);
        var sent = Envelope(1, "order.place", "Shop");

        await sut.PublishAsync(sent, CancellationToken.None);

        var orders = Assert.Single(await log.WaitForAsync("Orders", 1, _deliveryTimeout));
        var billing = Assert.Single(await log.WaitForAsync("Billing", 1, _deliveryTimeout));
        Assert.NotSame(sent.Fields, orders.Fields);
        Assert.NotSame(orders.Fields, billing.Fields);
        Assert.Equal(sent.Fields, billing.Fields);
    }



    [Fact]
    public async Task Messages_for_one_app_on_one_topic_arrive_in_the_order_they_were_published()
    {
        await using var sut = await StartAsync();
        var log = new DeliveryLog(sut);

        for (var i = 1; i <= 5; i++)
            await sut.PublishAsync(Envelope(i, "order.place", "Shop"), CancellationToken.None);

        var received = await log.WaitForAsync("Orders", 5, _deliveryTimeout);
        Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, received.Select(e => e.Sequence));
    }



    [Fact]
    public async Task A_paused_app_builds_a_backlog_that_it_gets_in_order_once_resumed()
    {
        await using var sut = await StartAsync();
        var log = new DeliveryLog(sut);
        await sut.PauseAsync("Orders", CancellationToken.None);

        for (var i = 1; i <= 3; i++)
            await sut.PublishAsync(Envelope(i, "order.place", "Shop"), CancellationToken.None);

        await log.WaitForAsync("Billing", 3, _deliveryTimeout);
        await WaitForBacklogAsync(sut, "Orders", 3);
        Assert.Empty(log.For("Orders"));

        await sut.ResumeAsync("Orders", CancellationToken.None);

        var received = await log.WaitForAsync("Orders", 3, _deliveryTimeout);
        Assert.Equal(new long[] { 1, 2, 3 }, received.Select(e => e.Sequence));
        await WaitForBacklogAsync(sut, "Orders", 0);
        Assert.Equal(0, await sut.GetBacklogAsync("Nobody", CancellationToken.None));
    }



    [Fact]
    public async Task Publishing_before_start_throws()
    {
        await using var sut = await CreateTransportAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.PublishAsync(Envelope(1, "order.place", "Shop"), CancellationToken.None));
    }



    [Fact]
    public async Task After_a_clean_stop_publishing_throws_and_nothing_more_is_delivered()
    {
        await using var sut = await StartAsync();
        var log = new DeliveryLog(sut);
        await sut.PublishAsync(Envelope(1, "order.placed", "Orders"), CancellationToken.None);
        await log.WaitForAsync("Shipping", 1, _deliveryTimeout);

        await sut.StopAsync(CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.PublishAsync(Envelope(2, "order.placed", "Orders"), CancellationToken.None));
        await Task.Delay(_quietPeriod);
        Assert.Single(log.For("Shipping"));
    }



    [Fact]
    public async Task A_replay_delivers_again_from_the_sequence_in_sequence_order_across_the_apps_topics()
    {
        await using var sut = await StartAsync();
        var log = new DeliveryLog(sut);
        await sut.PublishAsync(Envelope(1, "order.place", "Shop"), CancellationToken.None);
        await sut.PublishAsync(Envelope(2, "invoice.sent", "Accounts"), CancellationToken.None);
        await sut.PublishAsync(Envelope(3, "order.place", "Shop"), CancellationToken.None);
        await sut.PublishAsync(Envelope(4, "invoice.sent", "Accounts"), CancellationToken.None);
        await log.WaitForAsync("Billing", 4, _deliveryTimeout);

        var count = await sut.ReplayAsync("Billing", 2, CancellationToken.None);

        var replayed = (await log.WaitForReplaysAsync("Billing", 3, _deliveryTimeout)).ToList();
        Assert.Equal(3, count);
        Assert.Equal(new long[] { 2, 3, 4 }, replayed.Select(e => e.Sequence));
        Assert.Equal(Envelope(3, "order.place", "Shop") with { Fields = replayed[1].Fields }, replayed[1]);
        Assert.Equal(Envelope(3, "order.place", "Shop").Fields, replayed[1].Fields);
        await Task.Delay(_quietPeriod);
        Assert.Empty(log.ReplaysFor("Orders"));
        Assert.Equal(7, log.For("Billing").Count);
    }



    [Fact]
    public async Task A_replay_to_a_paused_app_leaves_nothing_waiting_for_it()
    {
        await using var sut = await StartAsync();
        var log = new DeliveryLog(sut);
        await sut.PauseAsync("Billing", CancellationToken.None);
        for (var sequence = 1; sequence <= 3; sequence++)
            await sut.PublishAsync(Envelope(sequence, "order.place", "Shop"), CancellationToken.None);
        await WaitForBacklogAsync(sut, "Billing", 3);

        await sut.ReplayAsync("Billing", 2, CancellationToken.None);
        await WaitForBacklogAsync(sut, "Billing", 0);
        await sut.ResumeAsync("Billing", CancellationToken.None);
        await sut.PublishAsync(Envelope(4, "order.place", "Shop"), CancellationToken.None);

        var received = await log.WaitForAsync("Billing", 3, _deliveryTimeout);
        await Task.Delay(_quietPeriod);
        Assert.Equal(new long[] { 2, 3, 4 }, log.For("Billing").Select(e => e.Sequence));
        Assert.Equal(new long[] { 2, 3 }, log.ReplaysFor("Billing").Select(e => e.Sequence));
        Assert.Equal(3, received.Count);
    }



    [Fact]
    public async Task A_replay_for_an_app_with_no_subscriptions_delivers_nothing_and_before_start_it_throws()
    {
        await using (var unstarted = await CreateTransportAsync())
            await Assert.ThrowsAsync<InvalidOperationException>(() => unstarted.ReplayAsync("Billing", 1, CancellationToken.None));

        await using var sut = await StartAsync();
        await sut.PublishAsync(Envelope(1, "order.place", "Shop"), CancellationToken.None);

        Assert.Equal(0, await sut.ReplayAsync("Nobody", 1, CancellationToken.None));
    }



    // Recent, because a broker deletes messages whose timestamp is older than its retention.
    private static readonly DateTimeOffset FirstTimestamp = DateTimeOffset.UtcNow;



    /// <summary>A message with one field, numbered <paramref name="sequence"/>.</summary>
    protected static MessageEnvelope Envelope(long sequence, string topic, string source, string? correlationId = "corr") =>
        new()
        {
            Sequence = sequence,
            Topic = topic,
            SourceApp = source,
            CorrelationId = correlationId,
            Fields = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["N"] = sequence.ToString(CultureInfo.InvariantCulture),
                ["Name"] = "Acme – Ünïcode"
            },
            Timestamp = FirstTimestamp.AddMilliseconds(sequence),
            IsUserInitiated = sequence % 2 == 1
        };



    /// <summary>Creates a transport and starts it with <see cref="Subscriptions"/>.</summary>
    protected async Task<IMessageTransport> StartAsync()
    {
        var transport = await CreateTransportAsync();
        await transport.StartAsync(Subscriptions, CancellationToken.None);
        return transport;
    }



    private async Task WaitForBacklogAsync(IMessageTransport transport, string app, long expected)
    {
        var deadline = DateTime.UtcNow + _deliveryTimeout;
        long backlog;
        do
        {
            await Task.Delay(20);
            backlog = await transport.GetBacklogAsync(app, CancellationToken.None);
        }
        while (backlog != expected && DateTime.UtcNow < deadline);

        Assert.Equal(expected, backlog);
    }



    /// <summary>Records every delivery a transport makes, by app, in arrival order.</summary>
    protected sealed class DeliveryLog
    {
        private readonly ConcurrentQueue<MessageReceivedEventArgs> _deliveries = new();



        public DeliveryLog(IMessageTransport transport)
        {
            ArgumentNullException.ThrowIfNull(transport);
            transport.MessageReceived += (_, e) => _deliveries.Enqueue(e);
        }



        public IReadOnlyList<string> Apps() => _deliveries.Select(d => d.App).Distinct(StringComparer.Ordinal).ToList();



        public IReadOnlyList<MessageEnvelope> For(string app) =>
            _deliveries
                .Where(d => string.Equals(d.App, app, StringComparison.Ordinal))
                .Select(d => d.Envelope)
                .ToList();



        public IReadOnlyList<MessageEnvelope> ReplaysFor(string app) =>
            _deliveries
                .Where(d => d.IsReplay && string.Equals(d.App, app, StringComparison.Ordinal))
                .Select(d => d.Envelope)
                .ToList();



        /// <summary>Waits until <paramref name="app"/> has had at least <paramref name="count"/> replayed messages, and returns them.</summary>
        public async Task<IReadOnlyList<MessageEnvelope>> WaitForReplaysAsync(string app, int count, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            IReadOnlyList<MessageEnvelope> replayed;
            do
            {
                await Task.Delay(20);
                replayed = ReplaysFor(app);
            }
            while (replayed.Count < count && DateTime.UtcNow < deadline);

            Assert.True(replayed.Count >= count, $"{app} had {replayed.Count} of {count} replayed messages in {timeout}.");
            return replayed;
        }



        /// <summary>Waits until <paramref name="app"/> has received at least <paramref name="count"/> messages, and returns them.</summary>
        public async Task<IReadOnlyList<MessageEnvelope>> WaitForAsync(string app, int count, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            IReadOnlyList<MessageEnvelope> received;
            do
            {
                await Task.Delay(20);
                received = For(app);
            }
            while (received.Count < count && DateTime.UtcNow < deadline);

            Assert.True(received.Count >= count, $"{app} received {received.Count} of {count} messages in {timeout}.");
            return received;
        }
    }
}
