using EsbDemo.Tests.InMemoryBus;
using EsbDemo.Transport;
using EsbDemo.Web.Models;
using EsbDemo.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace EsbDemo.Web.Tests.Unit.Services;

/// <summary>How the bus uses the transport it publishes through.</summary>
public sealed class MonitorServiceTransportTests
{
    private static Dictionary<string, string> Fields(params (string Key, string Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => p.Value);



    private static async Task<(MonitorService Sut, InMemoryMessageTransport Transport)> CreateStartedAsync()
    {
        var transport = new InMemoryMessageTransport();
        var sut = new MonitorService(await ShippedConfig.LoadAsync(), transport, new FakeTimeProvider(), NullLogger<MonitorService>.Instance);
        await sut.StartAsync();
        return (sut, transport);
    }



    [Fact]
    public async Task A_message_the_transport_delivers_on_its_own_thread_is_logged_handled_and_announced()
    {
        var (sut, transport) = await CreateStartedAsync();
        var handled = new List<string>();
        var raised = 0;
        sut.RegisterHandler("ERP", (topic, _) => { handled.Add(topic); return Task.CompletedTask; });
        await transport.PauseAsync("ERP", CancellationToken.None);
        sut.Publish("account.updated", "CRM", "u-1", Fields(("CustomerId", "CUST0001")));
        sut.OnChanged += (_, _) => raised++;

        await Task.Run(() => transport.ResumeAsync("ERP", CancellationToken.None));

        Assert.Equal(new[] { "account.updated" }, handled);
        Assert.Single(sut.GetEntries(), e => e.Direction == MonitorDirection.Receive && string.Equals(e.AppName, "ERP", StringComparison.Ordinal));
        Assert.Equal(1, raised);
    }



    [Fact]
    public async Task A_message_published_before_the_log_was_reset_is_dropped_when_it_arrives()
    {
        var (sut, transport) = await CreateStartedAsync();
        var handled = 0;
        sut.RegisterHandler("ERP", (_, _) => { handled++; return Task.CompletedTask; });
        await transport.PauseAsync("ERP", CancellationToken.None);
        sut.Publish("account.updated", "CRM", "u-1", Fields(("CustomerId", "CUST0001")));
        sut.ResetLog();
        var raised = 0;
        sut.OnChanged += (_, _) => raised++;

        await transport.ResumeAsync("ERP", CancellationToken.None);

        Assert.Empty(sut.GetEntries());
        Assert.Equal((0, 0), (handled, raised));
    }



    [Fact]
    public async Task Every_published_message_carries_a_larger_sequence_number_than_the_one_before()
    {
        var (sut, transport) = await CreateStartedAsync();
        var sequences = new List<long>();
        transport.MessageReceived += (_, e) =>
        {
            if (string.Equals(e.App, "ERP", StringComparison.Ordinal))
                sequences.Add(e.Envelope.Sequence);
        };

        sut.Publish("account.updated", "CRM", "u-1", Fields(("CustomerId", "CUST0001")));
        sut.Publish("account.create", "CRM", "c-1", Fields(("Name", "Acme")));
        sut.Publish("order.place", "eCommerce", "o-1", Fields(("CustomerId", "CUST0001")));

        Assert.Equal(3, sequences.Count);
        Assert.Equal(sequences.Order(), sequences);
        Assert.Equal(sequences.Count, sequences.Distinct().Count());
    }



    [Fact]
    public async Task The_subscriptions_follow_the_configuration_and_skip_apps_that_subscribe_to_nothing()
    {
        var config = await TestConfig.LoadAsync
        (
            """[ { "name": "Listener", "subscribes": [ "ping" ] }, { "name": "Quiet" } ]""",
            "[]"
        );

        IReadOnlyCollection<TransportSubscription> sut = new ConfigSubscriptions(config);

        Assert.Equal(1, sut.Count);
        var subscription = Assert.Single(sut);
        Assert.Equal(("Listener", "ping"), (subscription.App, Assert.Single(subscription.Topics)));
        var untyped = new List<object?>();
        foreach (var item in (System.Collections.IEnumerable)sut)
            untyped.Add(item);

        Assert.IsType<TransportSubscription>(Assert.Single(untyped));
    }



    [Fact]
    public async Task The_constructor_rejects_a_missing_argument()
    {
        var config = await ShippedConfig.LoadAsync();
        var transport = new InMemoryMessageTransport();
        var time = new FakeTimeProvider();
        var logger = NullLogger<MonitorService>.Instance;

        Assert.Throws<ArgumentNullException>(() => new MonitorService(null!, transport, time, logger));
        Assert.Throws<ArgumentNullException>(() => new MonitorService(config, null!, time, logger));
        Assert.Throws<ArgumentNullException>(() => new MonitorService(config, transport, null!, logger));
        Assert.Throws<ArgumentNullException>(() => new MonitorService(config, transport, time, null!));
    }



    [Fact]
    public async Task A_replay_redelivers_in_order_marks_the_log_and_runs_the_handler_once_per_message_in_order()
    {
        var (sut, transport) = await CreateStartedAsync();
        var handled = new List<string>();
        sut.RegisterHandler("ERP", (_, fields) => { lock (handled) handled.Add(fields["Name"]); return Task.CompletedTask; });
        sut.Publish("account.updated", "CRM", "u-1", Fields(("CustomerId", "CUST0001"), ("Name", "One")));
        sut.Publish("account.updated", "CRM", "u-2", Fields(("CustomerId", "CUST0001"), ("Name", "Two")));
        await TestConfig.WaitUntilAsync(() => { lock (handled) return handled.Count == 2; });
        await transport.PauseAsync("ERP", CancellationToken.None);
        sut.SetOnline("ERP", false);
        sut.Publish("account.updated", "CRM", "u-3", Fields(("CustomerId", "CUST0001"), ("Name", "Three")));

        var count = await sut.ReplayAsync("ERP", sut.GetPublished()[1].Sequence);
        await TestConfig.WaitUntilAsync(() => { lock (handled) return handled.Count == 4; });

        Assert.Equal(2, count);
        Assert.Equal(new[] { "One", "Two", "Two", "Three" }, handled);
        Assert.Equal
        (
            new[] { "u-2", "u-3" },
            sut.GetEntries().Where(e => e.IsReplayed).Select(e => e.CorrelationId)
        );
        Assert.Equal(0, sut.GetQueuedCount("ERP"));
        await Assert.ThrowsAsync<ArgumentNullException>(() => sut.ReplayAsync(null!, 1));
    }



    [Fact]
    public async Task Resetting_the_log_forgets_the_published_messages_but_not_the_last_sequence()
    {
        var (sut, _) = await CreateStartedAsync();
        Assert.Equal(0, sut.LastSequence);
        sut.Publish("account.updated", "CRM", "u-1", Fields(("CustomerId", "CUST0001")));
        var last = sut.LastSequence;

        sut.ResetLog();

        Assert.Empty(sut.GetPublished());
        Assert.Equal(last, sut.LastSequence);
        Assert.True(last > 0);
    }
}
