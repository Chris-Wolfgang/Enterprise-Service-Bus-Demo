using Bunit;
using EsbDemo.Tests.InMemoryBus;
using EsbDemo.Web.Components.Pages;
using EsbDemo.Web.Components.Shared;
using EsbDemo.Web.Connectors;
using EsbDemo.Web.Data.Erp;
using EsbDemo.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace EsbDemo.Web.Tests.Unit.Components;

public sealed class ErpRecoveryPanelTests : ComponentTestBase
{
    [Fact]
    public void Before_a_backup_only_a_backup_can_be_taken()
    {
        var cut = Render<ErpRecoveryPanel>();

        Assert.Contains("Backups every 15 min. Last backup: none.", cut.Find(".erp-recovery-status").TextContent, StringComparison.Ordinal);
        Assert.False(cut.Find(".btn-snapshot").HasAttribute("disabled"));
        Assert.True(cut.Find(".btn-crash").HasAttribute("disabled"));
        Assert.True(cut.Find(".btn-recover").HasAttribute("disabled"));
        Assert.Empty(cut.FindAll(".erp-recovery-summary"));
    }



    [Fact]
    public void A_crash_and_recovery_from_the_panel_gives_the_lost_customer_its_number_back()
    {
        var cut = Render<ErpRecoveryPanel>();
        cut.Find(".btn-snapshot").Click();
        cut.WaitForAssertion(() => Assert.Contains("Last backup: 00:00:00.", cut.Find(".erp-recovery-status").TextContent, StringComparison.Ordinal));
        Monitor.Publish("account.create", "CRM", "p-1", Fields(("Name", "Panel Co")), isUserInitiated: true);
        Time.Advance(MonitorService.AutoResponseDelay);
        cut.WaitForAssertion(() => Assert.Single(SentBy("ERP")));
        var number = Monitor.GetPublished()[^1].Fields["CustomerId"];

        cut.Find(".btn-crash").Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".erp-recovery-crashed")));
        Assert.True(cut.Find(".btn-snapshot").HasAttribute("disabled"));
        cut.Find(".btn-recover").Click();
        cut.WaitForAssertion(() => Assert.Equal("Pending", cut.Find(".check-pending").TextContent));
        Time.Advance(MonitorService.AutoResponseDelay);

        cut.WaitForAssertion(() => Assert.Equal("Same number", cut.Find(".check-match").TextContent));
        var cells = cut.FindAll(".erp-recovery-checks tbody td").Select(td => td.TextContent).ToArray();
        Assert.Equal(new[] { "account.created", "p-1", number, number }, cells.Take(4));
        Assert.StartsWith("Last recovery: 1 lost replies; 1 messages replayed to the ERP from sequence ", cut.Find(".erp-recovery-summary").TextContent, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".erp-recovery-crashed"));
    }



    [Fact]
    public void A_recovery_with_nothing_lost_says_so()
    {
        var cut = Render<ErpRecoveryPanel>();
        cut.Find(".btn-snapshot").Click();
        cut.WaitForAssertion(() => Assert.False(cut.Find(".btn-crash").HasAttribute("disabled")));

        cut.Find(".btn-crash").Click();
        cut.WaitForAssertion(() => Assert.False(cut.Find(".btn-recover").HasAttribute("disabled")));
        cut.Find(".btn-recover").Click();

        cut.WaitForAssertion(() => Assert.Equal("Last recovery: the ERP had lost no numbered replies, so nothing was replayed.", cut.Find(".erp-recovery-summary").TextContent));
        Assert.Empty(cut.FindAll(".erp-recovery-checks"));
    }



    [Fact]
    public async Task A_replay_the_bus_refuses_shows_why_and_leaves_the_ERP_crashed()
    {
        var transport = new InMemoryMessageTransport();
        var monitor = new MonitorService(Config, transport, Time, NullLogger<MonitorService>.Instance);
        await monitor.StartAsync();
        var erp = new ErpConnector(monitor, Services.GetRequiredService<IDbContextFactory<ErpDbContext>>(), Time);
        using var recovery = new ErpRecoveryService(monitor, erp, Time, new ConfigurationBuilder().Build());
        await recovery.TakeSnapshotAsync();
        monitor.Publish("account.create", "CRM", "p-2", Fields(("Name", "Lost Co")), isUserInitiated: true);
        Time.Advance(MonitorService.AutoResponseDelay);
        await TestConfig.WaitUntilAsync(() => monitor.GetPublished().Count == 2);
        await recovery.CrashAsync();
        await transport.StopAsync(CancellationToken.None);

        await using var context = new BunitContext();
        context.Services.AddSingleton(monitor);
        context.Services.AddSingleton(recovery);
        var cut = context.Render<ErpRecoveryPanel>();
        cut.Find(".btn-recover").Click();

        cut.WaitForAssertion(() => Assert.Equal("Recovery failed: The InMemory transport is not started.", cut.Find(".erp-recovery-error").TextContent));
        Assert.True(recovery.IsCrashed);
    }



    [Fact]
    public async Task The_monitor_marks_a_replayed_delivery()
    {
        var cut = Render<Home>();
        Monitor.Publish("account.updated", "CRM", "r-1", Fields(("CustomerId", "CUST0001"), ("Name", "Acme")));

        await Monitor.ReplayAsync("ERP", Monitor.GetPublished()[0].Sequence);

        cut.WaitForAssertion(() => Assert.Equal("REPLAY", cut.Find("tr.replayed .replay-badge").TextContent));
        ByText(cut, ".tab-btn", "ERP").Click();
        Assert.Single(cut.FindAll(".erp-recovery"));
    }
}
