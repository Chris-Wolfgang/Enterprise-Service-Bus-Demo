using EsbDemo.Transport;
using EsbDemo.Web.Connectors;
using EsbDemo.Web.Data.Erp;
using EsbDemo.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace EsbDemo.Tests.Recovery;

// Compiled into EsbDemo.Web.Tests.Unit (on the in-memory bus) and into the broker integration tests (on a real
// broker), so the demo's crash and recovery is proven on each.

/// <summary>
/// The ERP is backed up, takes more orders and customers, crashes back to the backup, and is
/// recovered by replaying from the first request whose number it lost: every replayed request gets
/// the number it had before.
/// </summary>
public abstract class ErpCrashAndRecoverScenario
{
    private readonly TimeSpan _timeout;



    /// <summary>Sets how long the scenario waits for the bus and the ERP.</summary>
    /// <param name="timeout">How long to wait for the bus to deliver and the ERP to answer.</param>
    protected ErpCrashAndRecoverScenario(TimeSpan timeout)
    {
        _timeout = timeout;
    }



    /// <summary>Creates a new, unstarted transport that no other test uses.</summary>
    protected abstract IMessageTransport CreateTransport();



    [Fact]
    public async Task The_requests_whose_numbers_the_ERP_lost_are_replayed_in_order_and_get_their_numbers_back()
    {
        await using var demo = await Demo.StartAsync(CreateTransport());

        demo.Request("account.create", "CRM", "A", ("Name", "Alpha"));
        var a = await AnswerAsync(demo, "account.created", "A");
        await demo.Recovery.TakeSnapshotAsync();

        demo.Request("account.create", "CRM", "B", ("Name", "Bravo"));
        var b = await AnswerAsync(demo, "account.created", "B");
        demo.Request("order.place", "eCommerce", "O1", ("CustomerId", a), ("OrderRef", "ORD-1"));
        var o1 = await AnswerAsync(demo, "order.placed", "O1");
        demo.Request("account.create", "eCommerce", "C", ("Name", "Charlie"));
        var c = await AnswerAsync(demo, "account.created", "C");

        await demo.Recovery.CrashAsync();
        Assert.Equal((false, false), ((await demo.NumbersAsync()).Contains(b), demo.Monitor.IsOnline("ERP")));
        demo.Request("account.create", "CRM", "D", ("Name", "Delta"));

        var report = await demo.Recovery.RecoverAsync();
        var d = await AnswerAsync(demo, "account.created", "D");
        await PumpUntilAsync(demo, () => demo.Recovery.Verify().All(check => check.RecoveredNumber is not null));

        Assert.Equal(new[] { "B", "O1", "C" }, report.Lost.Select(l => l.CorrelationId));
        Assert.Equal(new[] { b, o1, c }, report.Lost.Select(l => l.Number));
        Assert.Equal(demo.RequestSequence("B"), report.FromSequence);
        Assert.All(demo.Recovery.Verify(), check => Assert.True(check.IsMatch, $"{check.Lost.CorrelationId}: {check.Lost.Number} became {check.RecoveredNumber}"));
        Assert.True(demo.Monitor.IsOnline("ERP"));
        Assert.DoesNotContain(d, new[] { a, b, c });
        Assert.Superset(new HashSet<string>(StringComparer.Ordinal) { a, b, c, d, o1 }, new HashSet<string>(await demo.NumbersAsync(), StringComparer.Ordinal));
        Assert.Equal
        (
            new[] { "B", "O1", "C", "D" },
            demo.Monitor.GetEntries().Where(e => e.IsReplayed && string.Equals(e.AppName, "ERP", StringComparison.Ordinal)).Select(e => e.CorrelationId)
        );
    }



    [Fact]
    public async Task A_recovery_with_nothing_lost_replays_nothing_and_brings_the_ERP_back_online()
    {
        await using var demo = await Demo.StartAsync(CreateTransport());
        demo.Request("account.create", "CRM", "A", ("Name", "Alpha"));
        await AnswerAsync(demo, "account.created", "A");
        await demo.Recovery.TakeSnapshotAsync();

        await demo.Recovery.CrashAsync();
        var report = await demo.Recovery.RecoverAsync();

        Assert.Equal((null, 0), (report.FromSequence, report.Replayed));
        Assert.Empty(report.Lost);
        Assert.Empty(demo.Recovery.Verify());
        Assert.Equal((true, false), (demo.Monitor.IsOnline("ERP"), demo.Recovery.IsCrashed));
    }



    // The number the ERP's reply to the request carries, once it is on the bus.
    private async Task<string> AnswerAsync(Demo demo, string replyTopic, string correlationId)
    {
        string? number = null;
        await PumpUntilAsync
        (
            demo,
            () =>
            {
                number = demo.LastReply(replyTopic, correlationId);
                return number is not null;
            }
        );
        return number!;
    }



    // Moves the fake clock past the auto-response delay until the condition holds, giving a broker
    // time to deliver between steps.
    private async Task PumpUntilAsync(Demo demo, Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + _timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The bus did not get there in time.");
            demo.Time.Advance(TimeSpan.FromMilliseconds(500));
            await Task.Delay(20);
        }
    }



    /// <summary>The bus, the ERP on an in-memory database, and the recovery service.</summary>
    private sealed class Demo : IAsyncDisposable
    {
        private readonly ServiceProvider _services;
        private readonly IMessageTransport _transport;



        private Demo(ServiceProvider services, IMessageTransport transport, MonitorService monitor, FakeTimeProvider time)
        {
            _services = services;
            _transport = transport;
            Monitor = monitor;
            Time = time;
            Erp = new ErpConnector(monitor, services.GetRequiredService<IDbContextFactory<ErpDbContext>>(), time);
            Recovery = new ErpRecoveryService(monitor, Erp, time, new ConfigurationBuilder().Build());
        }



        public MonitorService Monitor { get; }



        public FakeTimeProvider Time { get; }



        public ErpConnector Erp { get; }



        public ErpRecoveryService Recovery { get; }



        public static async Task<Demo> StartAsync(IMessageTransport transport)
        {
            var services = new ServiceCollection()
                .AddDbContextFactory<ErpDbContext>(o => o.UseInMemoryDatabase("ERP-" + Guid.NewGuid().ToString("N")))
                .BuildServiceProvider();
            var factory = services.GetRequiredService<IDbContextFactory<ErpDbContext>>();
            var db = await factory.CreateDbContextAsync();
            await using (db)
                await db.Database.EnsureCreatedAsync();

            // From now, not the fake clock's default of the year 2000: a broker deletes messages whose
            // timestamp is older than its retention.
            var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
            var monitor = new MonitorService(await ShippedConfig.LoadAsync(), transport, time, NullLogger<MonitorService>.Instance);
            await monitor.StartAsync();
            return new Demo(services, transport, monitor, time);
        }



        public void Request(string topic, string sourceApp, string correlationId, params (string Key, string Value)[] fields) =>
            Monitor.Publish(topic, sourceApp, correlationId, fields.ToDictionary(f => f.Key, f => f.Value), isUserInitiated: true);



        public string? LastReply(string topic, string correlationId) =>
            Monitor
                .GetPublished()
                .LastOrDefault
                (
                    e => string.Equals(e.SourceApp, "ERP", StringComparison.Ordinal) &&
                         string.Equals(e.Topic, topic, StringComparison.Ordinal) &&
                         string.Equals(e.CorrelationId, correlationId, StringComparison.Ordinal)
                )?
                .Fields[string.Equals(topic, "order.placed", StringComparison.Ordinal) ? "OrderId" : "CustomerId"];



        public long RequestSequence(string correlationId) =>
            Monitor
                .GetPublished()
                .First(e => string.Equals(e.CorrelationId, correlationId, StringComparison.Ordinal) && !string.Equals(e.SourceApp, "ERP", StringComparison.Ordinal))
                .Sequence;



        // Every customer and order number the ERP holds.
        public async Task<IReadOnlySet<string>> NumbersAsync()
        {
            var numbers = new HashSet<string>(await Erp.GetCustomerNumbersAsync(), StringComparer.Ordinal);
            numbers.UnionWith(await Erp.GetOrderNumbersAsync());
            return numbers;
        }



        public async ValueTask DisposeAsync()
        {
            Recovery.Dispose();
            await _transport.DisposeAsync();
            await _services.DisposeAsync();
        }
    }
}
