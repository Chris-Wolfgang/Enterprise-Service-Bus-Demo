using EsbDemo.Transport;
using EsbDemo.Transport.Mock;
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



    private static async Task<(MonitorService Sut, MockMessageTransport Transport)> CreateStartedAsync()
    {
        var transport = new MockMessageTransport();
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
        sut.SetBus("Mock");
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
        var transport = new MockMessageTransport();
        var time = new FakeTimeProvider();
        var logger = NullLogger<MonitorService>.Instance;

        Assert.Throws<ArgumentNullException>(() => new MonitorService(null!, transport, time, logger));
        Assert.Throws<ArgumentNullException>(() => new MonitorService(config, null!, time, logger));
        Assert.Throws<ArgumentNullException>(() => new MonitorService(config, transport, null!, logger));
        Assert.Throws<ArgumentNullException>(() => new MonitorService(config, transport, time, null!));
    }
}
