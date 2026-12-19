using EsbDemo.Web.Connectors;
using EsbDemo.Web.Data.Erp;
using EsbDemo.Web.Services;
using Microsoft.Extensions.Configuration;

namespace EsbDemo.Web.Tests.Unit.Services;

public sealed class ErpRecoveryServiceTests
{
    private static IConfiguration Configuration(string? interval = null) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection([new KeyValuePair<string, string?>(ErpRecoveryService.IntervalKey, interval)])
            .Build();



    [Fact]
    public async Task Backups_are_taken_at_the_start_and_then_every_configured_interval()
    {
        using var h = await ConnectorHarness.CreateAsync();
        using var sut = new ErpRecoveryService(h.Monitor, h.Erp, h.Time, Configuration("00:05:00"));
        var changes = 0;
        sut.Changed += (_, _) => changes++;
        var started = h.Time.GetUtcNow();

        Assert.Null(sut.LastSnapshotAt);
        await sut.StartAsync();
        await sut.StartAsync();
        h.Time.Advance(TimeSpan.FromMinutes(5));
        await TestConfig.WaitUntilAsync(() => sut.LastSnapshotAt == started + TimeSpan.FromMinutes(5));

        Assert.Equal(TimeSpan.FromMinutes(5), sut.SnapshotInterval);
        Assert.True(changes >= 3);
    }



    [Fact]
    public async Task The_interval_defaults_to_15_minutes_and_must_be_positive()
    {
        using var h = await ConnectorHarness.CreateAsync();
        using var sut = new ErpRecoveryService(h.Monitor, h.Erp, h.Time, Configuration());

        Assert.Equal(TimeSpan.FromMinutes(15), sut.SnapshotInterval);
        Assert.Throws<ArgumentOutOfRangeException>(() => new ErpRecoveryService(h.Monitor, h.Erp, h.Time, Configuration("00:00:00")));
        Assert.Throws<ArgumentNullException>(() => new ErpRecoveryService(null!, h.Erp, h.Time, Configuration()));
        Assert.Throws<ArgumentNullException>(() => new ErpRecoveryService(h.Monitor, null!, h.Time, Configuration()));
        Assert.Throws<ArgumentNullException>(() => new ErpRecoveryService(h.Monitor, h.Erp, null!, Configuration()));
        Assert.Throws<ArgumentNullException>(() => new ErpRecoveryService(h.Monitor, h.Erp, h.Time, null!));
    }



    [Fact]
    public async Task A_crash_needs_a_backup_and_no_backup_is_taken_while_crashed()
    {
        using var h = await ConnectorHarness.CreateAsync();
        using var sut = new ErpRecoveryService(h.Monitor, h.Erp, h.Time, Configuration());

        await Assert.ThrowsAsync<InvalidOperationException>(sut.CrashAsync);
        await sut.TakeSnapshotAsync();
        var taken = sut.LastSnapshotAt;
        await sut.CrashAsync();
        h.Time.Advance(TimeSpan.FromMinutes(1));
        await sut.TakeSnapshotAsync();

        Assert.Equal(taken, sut.LastSnapshotAt);
        Assert.True(sut.IsCrashed);
        Assert.False(h.Monitor.IsOnline("ERP"));
        Assert.Empty(sut.Verify());
    }



    [Fact]
    public async Task Replies_without_a_number_or_a_request_on_the_bus_are_not_replayed()
    {
        using var h = await ConnectorHarness.CreateAsync();
        using var sut = new ErpRecoveryService(h.Monitor, h.Erp, h.Time, Configuration());
        await sut.TakeSnapshotAsync();

        // An account.created the ERP sent itself (no request), and one without a customer number.
        h.Monitor.Publish("account.created", "ERP", "CUST0099", Fields(("CustomerId", "CUST0099"), ("Name", "Own")));
        h.Monitor.Publish("account.created", "ERP", "no-number", Fields(("Name", "Nameless")));
        await sut.CrashAsync();

        var report = await sut.RecoverAsync();

        Assert.Equal((null, 0), (report.FromSequence, report.Replayed));
        Assert.Empty(report.Lost);
        Assert.Same(report, sut.LastRecovery);
    }



    [Fact]
    public void A_check_matches_only_when_the_replayed_request_got_the_same_number()
    {
        var lost = new LostReply("account.created", "CustomerId", "c-1", "CUST0007", 2, 1);

        Assert.True(new RecoveryCheck(lost, "cust0007").IsMatch);
        Assert.False(new RecoveryCheck(lost, "CUST0008").IsMatch);
        Assert.False(new RecoveryCheck(lost, null).IsMatch);
    }



    [Fact]
    public async Task A_snapshot_restores_the_customers_and_orders_it_was_taken_with()
    {
        using var h = await ConnectorHarness.CreateAsync();
        h.Monitor.Publish("order.place", "eCommerce", "o-1", Fields(("CustomerId", "CUST0001"), ("OrderRef", "ORD-1"), ("Amount", "$10.00")), isUserInitiated: true);
        h.Time.Advance(MonitorService.AutoResponseDelay);
        await TestConfig.WaitUntilAsync(() => h.Query<ErpDbContext, int>(db => db.Orders.Count()) == 1);
        var snapshot = await h.Erp.TakeSnapshotAsync();
        h.Monitor.Publish("order.place", "eCommerce", "o-2", Fields(("CustomerId", "CUST0002")), isUserInitiated: true);
        h.Time.Advance(MonitorService.AutoResponseDelay);
        await TestConfig.WaitUntilAsync(() => h.Query<ErpDbContext, int>(db => db.Orders.Count()) == 2);

        await h.Erp.RestoreAsync(snapshot);

        var order = Assert.Single(h.Query<ErpDbContext, ErpOrder[]>(db => db.Orders.ToArray()));
        Assert.Equal(("ERP-0001", "ORD-1", "CUST0001", "$10.00"), (order.OrderId, order.OrderRef, order.CustomerId, order.Amount));
        Assert.Equal(snapshot.Customers.Count, h.Query<ErpDbContext, int>(db => db.CustMast.Count()));
        Assert.Equal(new[] { "ERP-0001" }, await h.Erp.GetOrderNumbersAsync());
        await Assert.ThrowsAsync<ArgumentNullException>(() => h.Erp.RestoreAsync(null!));
    }



    [Fact]
    public void The_next_order_number_is_the_lowest_free_one_from_the_count_up()
    {
        Assert.Equal("ERP-0001", ErpConnector.NextFreeOrderId([]));
        Assert.Equal("ERP-0003", ErpConnector.NextFreeOrderId(["ERP-0001", "ERP-0002"]));
        Assert.Equal("ERP-0004", ErpConnector.NextFreeOrderId(["erp-0002", "ERP-0003"]));
    }



    private static Dictionary<string, string> Fields(params (string Key, string Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => p.Value);
}
