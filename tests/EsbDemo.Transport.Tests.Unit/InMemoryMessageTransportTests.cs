using EsbDemo.Tests.InMemoryBus;

namespace EsbDemo.Transport.Tests.Unit;

public sealed class InMemoryMessageTransportTests
{
    private static readonly TransportSubscription[] Subscriptions =
    [
        new("CRM", ["account.created", "account.updated"]),
        new("ERP", ["account.create", "account.updated"]),
        new("Data Warehouse", ["account.created"])
    ];



    private static MessageEnvelope Envelope(long sequence, string topic, string source = "Tester") =>
        new()
        {
            Sequence = sequence,
            Topic = topic,
            SourceApp = source,
            CorrelationId = "c-" + sequence.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Fields = new Dictionary<string, string>(StringComparer.Ordinal) { ["N"] = sequence.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            Timestamp = DateTimeOffset.UnixEpoch.AddSeconds(sequence),
            IsUserInitiated = true
        };



    private static List<MessageReceivedEventArgs> Record(IMessageTransport transport)
    {
        var received = new List<MessageReceivedEventArgs>();
        transport.MessageReceived += (_, e) => received.Add(e);
        return received;
    }



    [Fact]
    public async Task A_message_is_delivered_before_PublishAsync_returns_to_every_subscriber_with_its_own_copy()
    {
        await using var sut = new InMemoryMessageTransport(Subscriptions);
        var received = Record(sut);
        var sent = Envelope(1, "account.created");

        var publish = sut.PublishAsync(sent, CancellationToken.None);

        Assert.True(publish.IsCompletedSuccessfully);
        await publish;
        Assert.Equal(new[] { "CRM", "Data Warehouse" }, received.Select(r => r.App));
        Assert.All(received, r => Assert.Equal(sent.Fields, r.Envelope.Fields));
        Assert.All(received, r => Assert.NotSame(sent.Fields, r.Envelope.Fields));
        Assert.NotSame(received[0].Envelope.Fields, received[1].Envelope.Fields);
        Assert.Equal(sent with { Fields = received[0].Envelope.Fields }, received[0].Envelope);
    }



    [Fact]
    public async Task The_subscriptions_are_read_at_each_publish()
    {
        var subscriptions = new List<TransportSubscription>();
        await using var sut = new InMemoryMessageTransport(subscriptions);
        var received = Record(sut);

        await sut.PublishAsync(Envelope(1, "ping"), CancellationToken.None);
        subscriptions.Add(new TransportSubscription("Listener", ["ping"]));
        await sut.PublishAsync(Envelope(2, "ping"), CancellationToken.None);

        Assert.Equal(2, Assert.Single(received).Envelope.Sequence);
    }



    [Fact]
    public async Task Resuming_after_a_stop_delivers_nothing_and_a_restart_delivers_again()
    {
        await using var sut = new InMemoryMessageTransport();
        var received = Record(sut);
        await sut.StartAsync(Subscriptions, CancellationToken.None);
        await sut.PauseAsync("CRM", CancellationToken.None);
        await sut.PublishAsync(Envelope(1, "account.created"), CancellationToken.None);
        await sut.StopAsync(CancellationToken.None);

        await sut.ResumeAsync("CRM", CancellationToken.None);
        await sut.StartAsync(Subscriptions, CancellationToken.None);
        await sut.PublishAsync(Envelope(2, "account.created"), CancellationToken.None);

        Assert.Equal(new[] { ("Data Warehouse", 1L), ("CRM", 2L), ("Data Warehouse", 2L) }, received.Select(r => (r.App, r.Envelope.Sequence)));
        Assert.Equal(1, await sut.GetBacklogAsync("CRM", CancellationToken.None));
        Assert.Equal("InMemory", sut.Name);
    }



    [Fact]
    public async Task Null_arguments_and_a_cancelled_token_are_rejected()
    {
        await using var sut = new InMemoryMessageTransport(Subscriptions);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        Assert.Throws<ArgumentNullException>(() => new InMemoryMessageTransport(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => sut.StartAsync(null!, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => sut.PublishAsync(null!, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => sut.PauseAsync(null!, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => sut.ResumeAsync(null!, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => sut.GetBacklogAsync(null!, CancellationToken.None));
        await Assert.ThrowsAsync<OperationCanceledException>(() => sut.StartAsync(Subscriptions, cancelled.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => sut.PublishAsync(Envelope(1, "account.created"), cancelled.Token));
        Assert.Throws<ArgumentNullException>(() => new MessageReceivedEventArgs(null!, Envelope(1, "x")));
        Assert.Throws<ArgumentNullException>(() => new MessageReceivedEventArgs("CRM", null!));
    }
}
