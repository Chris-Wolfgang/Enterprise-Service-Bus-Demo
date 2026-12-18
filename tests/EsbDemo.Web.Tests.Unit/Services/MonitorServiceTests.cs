using System.Text.RegularExpressions;
using EsbDemo.Web.Models;
using EsbDemo.Web.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;

namespace EsbDemo.Web.Tests.Unit.Services;

public sealed class MonitorServiceTests
{
    private static readonly Regex CustomerIdPattern = new("^CUST[0-9]{4}$", RegexOptions.None, TimeSpan.FromSeconds(1));



    private static readonly Regex OrderIdPattern = new("OrderId: ERP-[0-9]{4}", RegexOptions.None, TimeSpan.FromSeconds(1));



    private static async Task<(MonitorService Sut, FakeTimeProvider Time)> CreateAsync()
    {
        var time = new FakeTimeProvider();
        return (new MonitorService(await ShippedConfig.LoadAsync(), time), time);
    }



    private static Dictionary<string, string> Fields(params (string Key, string Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => p.Value);



    private static MonitorEntry[] Sent(MonitorService sut, string topic) =>
        sut.GetEntries().Where(e => string.Equals(e.Topic, topic, StringComparison.Ordinal) && e.Direction == MonitorDirection.Send).ToArray();



    private static AccountRecord ByCorrelation(MonitorService sut, string correlationId) =>
        sut.GetAccounts().Single(a => string.Equals(a.CorrelationId, correlationId, StringComparison.Ordinal));



    private static AccountRecord ByCustomer(MonitorService sut, string customerId) =>
        sut.GetAccounts().Single(a => string.Equals(a.CustomerId, customerId, StringComparison.Ordinal));



    private static MonitorEntry? Received(MonitorService sut, string topic, string app) =>
        sut.GetEntries().SingleOrDefault(e => string.Equals(e.Topic, topic, StringComparison.Ordinal) && string.Equals(e.AppName, app, StringComparison.Ordinal) && e.Direction == MonitorDirection.Receive);



    [Fact]
    public void MonitorService_public_constructor_when_called_uses_the_system_clock_and_the_mock_bus()
    {
        var sut = new MonitorService(new ConfigService(new FakeWebHostEnvironment(AppContext.BaseDirectory)));

        Assert.Equal("Mock", sut.SelectedBus);
        Assert.Empty(sut.GetEntries());
        Assert.Empty(sut.GetAccounts());
    }



    [Fact]
    public async Task MonitorService_when_an_app_defaults_offline_starts_it_offline()
    {
        var config = await TestConfig.LoadAsync
        (
            """[ { "name": "Sleepy", "defaultOnline": false }, { "name": "Awake" } ]""",
            "[]"
        );

        var sut = new MonitorService(config, new FakeTimeProvider());

        Assert.False(sut.IsOnline("Sleepy"));
        Assert.True(sut.IsOnline("Awake"));
    }



    [Fact]
    public async Task IsOnline_when_app_is_unknown_returns_true()
    {
        var (sut, _) = await CreateAsync();

        Assert.True(sut.IsOnline("Nobody"));
    }



    [Fact]
    public async Task GetQueuedCount_when_app_is_unknown_returns_zero()
    {
        var (sut, _) = await CreateAsync();

        Assert.Equal(0, sut.GetQueuedCount("Nobody"));
    }



    [Fact]
    public async Task Publish_when_fields_is_null_throws_ArgumentNullException()
    {
        var (sut, _) = await CreateAsync();

        var ex = Assert.Throws<ArgumentNullException>(() => sut.Publish("account.updated", "CRM", null, null!));

        Assert.Equal("fields", ex.ParamName);
    }



    [Fact]
    public async Task Publish_when_a_topic_has_subscribers_logs_one_send_entry_and_one_receive_entry_per_subscriber()
    {
        var (sut, time) = await CreateAsync();

        sut.Publish("account.deactivated", "CRM", "c-1", Fields(("CustomerId", "CUST0001"), ("Name", "Acme")));

        var send = Assert.Single(sut.GetEntries(), e => e.Direction == MonitorDirection.Send);
        Assert.Equal("CRM", send.AppName);
        Assert.Equal("c-1", send.CorrelationId);
        Assert.Equal("CustomerId: CUST0001, Name: Acme", send.Summary);
        Assert.Equal("topic-red-dark", send.CssClass);
        Assert.Equal(time.GetUtcNow(), send.Timestamp);
        Assert.Equal
        (
            new[] { "CRM", "ERP", "eCommerce", "Customer Portal", "Data Warehouse" },
            sut.GetEntries().Where(e => e.Direction == MonitorDirection.Receive).Select(e => e.AppName)
        );
    }



    [Fact]
    public async Task Publish_when_config_loaded_after_construction_still_queues_for_offline_apps()
    {
        var config = new ConfigService(new FakeWebHostEnvironment(AppContext.BaseDirectory));
        var sut = new MonitorService(config, new FakeTimeProvider());
        await config.LoadAsync();
        sut.SetOnline("ERP", online: false);

        sut.Publish("account.updated", "CRM", "c-1", Fields(("CustomerId", "CUST0001")));

        Assert.Equal(1, sut.GetQueuedCount("ERP"));
    }



    [Fact]
    public async Task Publish_when_the_source_also_subscribes_logs_its_copy_as_self_originated()
    {
        var (sut, _) = await CreateAsync();

        sut.Publish("account.deactivated", "CRM", "c-1", Fields(("CustomerId", "CUST0001"), ("Name", "Acme")));

        var self = Received(sut, "account.deactivated", "CRM")!;
        Assert.Equal("Self-originated — no action taken", self.Summary);
        Assert.Equal("topic-self", self.CssClass);
        Assert.Equal("Customer CUST0001 (Acme) marked inactive", Received(sut, "account.deactivated", "ERP")!.Summary);
    }



    [Fact]
    public async Task Publish_when_called_raises_OnChanged()
    {
        var (sut, _) = await CreateAsync();
        var raised = 0;
        sut.OnChanged += (_, _) => raised++;

        sut.Publish("account.activated", "CRM", "c-1", Fields(("CustomerId", "CUST0001"), ("Name", "Acme")));

        Assert.Equal(1, raised);
        Assert.Equal("Customer CUST0001 (Acme) re-activated", Received(sut, "account.activated", "ERP")!.Summary);
    }



    [Fact]
    public async Task Publish_when_a_topic_has_subscribers_passes_each_handler_its_own_copy_and_skips_the_source()
    {
        var (sut, _) = await CreateAsync();
        var fields = Fields(("CustomerId", "CUST0001"), ("Name", "Acme"));
        var erpCalls = new List<(string Topic, Dictionary<string, string> Fields)>();
        var crmCalls = 0;
        sut.RegisterHandler("ERP", (topic, f) => { erpCalls.Add((topic, f)); return Task.CompletedTask; });
        sut.RegisterHandler("CRM", (_, _) => { crmCalls++; return Task.CompletedTask; });

        sut.Publish("account.updated", "CRM", "c-1", fields);

        var call = Assert.Single(erpCalls);
        Assert.Equal("account.updated", call.Topic);
        Assert.Equal(fields, call.Fields);
        Assert.NotSame(fields, call.Fields);
        Assert.Equal(0, crmCalls);
    }



    [Fact]
    public async Task RegisterHandler_when_called_again_replaces_the_previous_handler()
    {
        var (sut, _) = await CreateAsync();
        var first = 0;
        var second = 0;
        sut.RegisterHandler("ERP", (_, _) => { first++; return Task.CompletedTask; });
        sut.RegisterHandler("ERP", (_, _) => { second++; return Task.CompletedTask; });

        sut.Publish("account.updated", "CRM", "c-1", Fields(("CustomerId", "CUST0001")));

        Assert.Equal(0, first);
        Assert.Equal(1, second);
    }



    [Fact]
    public async Task Publish_when_a_subscriber_is_offline_queues_the_message_instead_of_delivering_it()
    {
        var (sut, _) = await CreateAsync();
        var handled = 0;
        sut.RegisterHandler("ERP", (_, _) => { handled++; return Task.CompletedTask; });
        sut.SetOnline("ERP", online: false);

        sut.Publish("account.updated", "CRM", "c-1", Fields(("CustomerId", "CUST0001")));

        Assert.False(sut.IsOnline("ERP"));
        Assert.Equal(1, sut.GetQueuedCount("ERP"));
        Assert.Null(Received(sut, "account.updated", "ERP"));
        Assert.Equal(0, handled);
    }



    [Fact]
    public async Task SetOnline_when_an_app_comes_back_delivers_its_queue_in_order_with_the_original_times()
    {
        var (sut, time) = await CreateAsync();
        var handled = new List<string>();
        sut.RegisterHandler("ERP", (_, f) => { handled.Add(f["CustomerId"]); return Task.CompletedTask; });
        sut.SetOnline("ERP", online: false);
        var sentAt = time.GetUtcNow();
        sut.Publish("account.updated", "CRM", "c-1", Fields(("CustomerId", "CUST0001")));
        sut.Publish("account.updated", "CRM", "c-2", Fields(("CustomerId", "CUST0002")));
        time.Advance(TimeSpan.FromMinutes(1));
        var raised = 0;
        sut.OnChanged += (_, _) => raised++;

        sut.SetOnline("ERP", online: true);

        Assert.Equal(new[] { "CUST0001", "CUST0002" }, handled);
        Assert.Equal(0, sut.GetQueuedCount("ERP"));
        var delivered = sut.GetEntries().Where(e => string.Equals(e.AppName, "ERP", StringComparison.Ordinal) && e.Direction == MonitorDirection.Receive).ToArray();
        Assert.Equal(new[] { "c-1", "c-2" }, delivered.Select(e => e.CorrelationId));
        Assert.All(delivered, e => Assert.Equal(sentAt, e.Timestamp));
        Assert.Equal("CustomerId: CUST0001", delivered[0].Summary);
        Assert.Equal(1, raised);
    }



    [Fact]
    public async Task SetOnline_when_an_app_comes_back_marks_only_the_deliveries_that_waited_in_the_queue_as_queued()
    {
        var (sut, _) = await CreateAsync();
        sut.SetOnline("ERP", online: false);
        sut.Publish("account.updated", "CRM", "c-1", Fields(("CustomerId", "CUST0001")));

        sut.SetOnline("ERP", online: true);

        Assert.True(Received(sut, "account.updated", "ERP")!.IsQueued);
        Assert.False(Received(sut, "account.updated", "eCommerce")!.IsQueued);
        Assert.False(Sent(sut, "account.updated")[0].IsQueued);
    }



    [Fact]
    public async Task SetOnline_when_a_queued_message_came_from_the_app_itself_does_not_call_its_handler()
    {
        var (sut, _) = await CreateAsync();
        var handled = 0;
        sut.RegisterHandler("ERP", (_, _) => { handled++; return Task.CompletedTask; });
        sut.SetOnline("ERP", online: false);
        sut.Publish("account.updated", "ERP", "c-1", Fields(("CustomerId", "CUST0001")));

        sut.SetOnline("ERP", online: true);

        Assert.Equal(0, handled);
        Assert.NotNull(Received(sut, "account.updated", "ERP"));
    }



    [Fact]
    public async Task Publish_when_a_user_creates_an_account_the_ERP_replies_with_a_minted_customer_id()
    {
        var (sut, time) = await CreateAsync();
        var fields = Fields(("Name", "Acme Corp 7"), ("Email", "a@acme.com"), ("Phone", "555-0001"));

        sut.Publish("account.create", "CRM", "corr-1", fields, isUserInitiated: true);

        var pending = ByCorrelation(sut, "corr-1");
        Assert.Equal("Pending", pending.Status);
        Assert.Equal("CRM", pending.SourceApp);
        Assert.Null(pending.CustomerId);

        time.Advance(MonitorService.AutoResponseDelay);
        await TestConfig.WaitUntilAsync(() => Sent(sut, "account.created").Length == 1);

        var reply = Sent(sut, "account.created")[0];
        Assert.Equal("ERP", reply.AppName);
        Assert.Equal("corr-1", reply.CorrelationId);
        Assert.Contains("Name: Acme Corp 7", reply.Summary, StringComparison.Ordinal);
        var account = ByCorrelation(sut, "corr-1");
        Assert.Equal("Active", account.Status);
        Assert.Matches(CustomerIdPattern, account.CustomerId);
        Assert.Equal("Acme Corp 7", account.Fields["Name"]);

        time.Advance(MonitorService.AccountCreateTimeout);
        Assert.DoesNotContain(sut.GetEntries(), e => e.Direction == MonitorDirection.Timeout);
    }



    [Fact]
    public async Task Publish_when_the_ERP_does_not_reply_within_10_seconds_marks_the_account_pending_create_finish()
    {
        var (sut, time) = await CreateAsync();
        sut.SetOnline("ERP", online: false);
        sut.Publish("account.create", "CRM", "corr-1", Fields(("Name", "Acme")), isUserInitiated: true);
        var raised = 0;
        sut.OnChanged += (_, _) => raised++;

        time.Advance(MonitorService.AccountCreateTimeout);
        await TestConfig.WaitUntilAsync(() => sut.GetEntries().Any(e => e.Direction == MonitorDirection.Timeout));

        var timeout = sut.GetEntries().Single(e => e.Direction == MonitorDirection.Timeout);
        Assert.Equal("CRM", timeout.AppName);
        Assert.Equal("topic-timeout", timeout.CssClass);
        Assert.Equal("Pending Create Finish", ByCorrelation(sut, "corr-1").Status);
        Assert.Equal(1, raised);

        sut.SetOnline("ERP", online: true);
        time.Advance(MonitorService.AutoResponseDelay);
        await TestConfig.WaitUntilAsync(() => string.Equals(ByCorrelation(sut, "corr-1").Status, "Active", StringComparison.Ordinal));
    }



    [Fact]
    public async Task Publish_when_account_create_has_no_correlation_id_does_not_track_it()
    {
        var (sut, _) = await CreateAsync();

        sut.Publish("account.create", "CRM", null, Fields(("Name", "Acme")));

        Assert.Empty(sut.GetAccounts());
    }



    [Fact]
    public async Task Publish_when_not_user_initiated_does_not_trigger_auto_responses()
    {
        var (sut, time) = await CreateAsync();

        sut.Publish("account.create", "CRM", "corr-1", Fields(("Name", "Acme")), isUserInitiated: false);
        time.Advance(TimeSpan.FromSeconds(1));

        Assert.Empty(Sent(sut, "account.created"));
    }



    [Fact]
    public async Task Publish_when_the_ERP_queues_its_own_request_does_not_reply_to_itself()
    {
        var (sut, time) = await CreateAsync();
        sut.SetOnline("ERP", online: false);
        sut.Publish("account.create", "ERP", "erp-corr", Fields(("Name", "Own")), isUserInitiated: true);

        sut.SetOnline("ERP", online: true);
        time.Advance(MonitorService.AutoResponseDelay);
        sut.Publish("account.create", "CRM", "crm-corr", Fields(("Name", "Other")), isUserInitiated: true);
        time.Advance(MonitorService.AutoResponseDelay);
        await TestConfig.WaitUntilAsync(() => Sent(sut, "account.created").Length == 1);

        Assert.Equal("crm-corr", Assert.Single(Sent(sut, "account.created")).CorrelationId);
        Assert.Equal
        (
            "Self-originated — no action taken",
            Assert.Single(sut.GetEntries(), e => string.Equals(e.CorrelationId, "erp-corr", StringComparison.Ordinal) && e.IsQueued).Summary
        );
    }



    [Fact]
    public async Task Publish_when_an_order_is_placed_the_reply_keeps_the_request_values_and_correlation()
    {
        var (sut, time) = await CreateAsync();

        sut.Publish
        (
            "order.place",
            "eCommerce",
            "ord-1",
            Fields(("CustomerId", "CUST0001"), ("OrderRef", "ORD-1234"), ("Amount", "$1,230.00")),
            isUserInitiated: true
        );
        time.Advance(MonitorService.AutoResponseDelay);
        await TestConfig.WaitUntilAsync(() => Sent(sut, "order.placed").Length == 1);

        var reply = Sent(sut, "order.placed")[0];
        Assert.Equal("ERP", reply.AppName);
        Assert.Equal("ord-1", reply.CorrelationId);
        Assert.Contains("OrderRef: ORD-1234", reply.Summary, StringComparison.Ordinal);
        Assert.Matches(OrderIdPattern, reply.Summary);
    }



    [Fact]
    public async Task Publish_when_an_auto_response_would_republish_the_same_topic_skips_it()
    {
        var config = await TestConfig.LoadAsync
        (
            """
            [
              { "name": "Echo",   "subscribes": [ "ping" ],  "autoResponses": [ { "on": "ping",  "publish": "ping" } ] },
              { "name": "Ponger", "subscribes": [ "ping2" ], "autoResponses": [ { "on": "ping2", "publish": "pong" } ] }
            ]
            """,
            "[]"
        );
        var time = new FakeTimeProvider();
        var sut = new MonitorService(config, time);

        sut.Publish("ping", "Tester", "p-1", Fields(("A", "1")), isUserInitiated: true);
        sut.Publish("ping2", "Tester", "p-2", Fields(("A", "2")), isUserInitiated: true);
        time.Advance(MonitorService.AutoResponseDelay);
        await TestConfig.WaitUntilAsync(() => Sent(sut, "pong").Length == 1);

        Assert.Single(Sent(sut, "ping"));
        Assert.Equal("A: 2", Sent(sut, "pong")[0].Summary);
        Assert.Equal("topic-default", Sent(sut, "pong")[0].CssClass);
    }



    [Fact]
    public async Task Publish_when_an_app_auto_responds_its_own_handler_sees_the_reply_before_anyone_else()
    {
        var (sut, time) = await CreateAsync();
        var seen = new List<(string Topic, bool AlreadyPublished)>();
        sut.RegisterHandler
        (
            "ERP",
            (topic, _) =>
            {
                seen.Add((topic, Sent(sut, "account.created").Length > 0));
                return Task.CompletedTask;
            }
        );

        sut.Publish("account.create", "CRM", "corr-1", Fields(("Name", "Acme")), isUserInitiated: true);
        time.Advance(MonitorService.AutoResponseDelay);
        await TestConfig.WaitUntilAsync(() => Sent(sut, "account.created").Length == 1);

        Assert.Equal(new[] { ("account.create", false), ("account.created", false) }, seen);
    }



    [Fact]
    public async Task Publish_when_account_created_arrives_without_a_pending_request_tracks_the_account()
    {
        var (sut, _) = await CreateAsync();

        sut.Publish("account.created", "ERP", "CUST0099", Fields(("CustomerId", "CUST0099"), ("Name", "New Co")));

        var account = Assert.Single(sut.GetAccounts());
        Assert.Equal("CUST0099", account.CustomerId);
        Assert.Equal("Active", account.Status);
        Assert.Equal(string.Empty, account.SourceApp);
        Assert.Equal
        (
            "Inserted new account — AccountNumber CUST0099: New Co",
            Received(sut, "account.created", "CRM")!.Summary
        );
        Assert.Equal
        (
            "Inserted new record — Account CUST0099: New Co",
            Received(sut, "account.created", "Data Warehouse")!.Summary
        );
    }



    [Fact]
    public async Task SetOnline_when_a_queued_message_is_the_apps_own_logs_it_as_self_originated_and_does_not_handle_it()
    {
        var (sut, _) = await CreateAsync();
        var crmCalls = 0;
        sut.RegisterHandler("CRM", (_, _) => { crmCalls++; return Task.CompletedTask; });
        sut.SetOnline("CRM", online: false);

        sut.Publish("account.deactivated", "CRM", "c-1", Fields(("CustomerId", "CUST0001"), ("Name", "Acme")));
        sut.SetOnline("CRM", online: true);

        var self = Received(sut, "account.deactivated", "CRM")!;
        Assert.Equal(("Self-originated — no action taken", "topic-self", true), (self.Summary, self.CssClass, self.IsQueued));
        Assert.Equal(0, crmCalls);
    }



    [Fact]
    public async Task SetOnline_when_a_queued_message_is_the_apps_own_does_not_fire_its_auto_response()
    {
        var config = await TestConfig.LoadAsync
        (
            """
            [
              { "name": "Echo", "publishes": [ "ping" ], "subscribes": [ "ping" ], "autoResponses": [ { "on": "ping", "publish": "pong" } ] },
              { "name": "Listener", "subscribes": [ "ping", "pong" ] }
            ]
            """,
            "[]"
        );
        var time = new FakeTimeProvider();
        var sut = new MonitorService(config, time);
        sut.SetOnline("Echo", online: false);

        sut.Publish("ping", "Echo", "p-1", Fields(("A", "1")), isUserInitiated: true);
        sut.SetOnline("Echo", online: true);
        time.Advance(MonitorService.AutoResponseDelay);
        sut.Publish("ping", "Tester", "p-2", Fields(("A", "2")), isUserInitiated: true);
        time.Advance(MonitorService.AutoResponseDelay);
        await TestConfig.WaitUntilAsync(() => Sent(sut, "pong").Length == 1);

        Assert.Equal("p-2", Assert.Single(Sent(sut, "pong")).CorrelationId);
    }



    [Fact]
    public async Task SetOnline_when_a_queued_account_updated_is_delivered_shows_the_old_to_new_diff()
    {
        var (sut, _) = await CreateAsync();
        sut.Publish("account.updated", "CRM", "u-1", Fields(("CustomerId", "CUST0001"), ("Email", "old@acme.com")));
        sut.SetOnline("ERP", online: false);

        sut.Publish("account.updated", "CRM", "u-2", Fields(("CustomerId", "CUST0001"), ("Email", "new@acme.com")));
        sut.Publish("account.updated", "CRM", "u-3", Fields(("CustomerId", "CUST0001"), ("Email", "newer@acme.com")));
        sut.SetOnline("ERP", online: true);

        var queued = sut.GetEntries()
            .Where(e => string.Equals(e.AppName, "ERP", StringComparison.Ordinal) && e.IsQueued)
            .Select(e => e.Summary)
            .ToArray();
        Assert.Equal
        (
            new[]
            {
                "Email: \"old@acme.com\" → \"new@acme.com\"",
                "Email: \"new@acme.com\" → \"newer@acme.com\""
            },
            queued
        );
    }



    [Fact]
    public async Task Publish_when_the_first_account_updated_is_for_a_seeded_customer_shows_the_old_to_new_diff()
    {
        var (sut, _) = await CreateAsync();
        sut.TrackExistingAccount("CUST0001", Fields(("CustomerId", "CUST0001"), ("Name", "A"), ("Email", "a@acme.com")));

        sut.Publish("account.updated", "CRM", "u-1", Fields(("CustomerId", "CUST0001"), ("Name", "B")));
        sut.Publish("account.updated", "CRM", "u-2", Fields(("CustomerId", "CUST0001"), ("Email", "b@acme.com")));

        var erp = sut.GetEntries()
            .Where(e => string.Equals(e.AppName, "ERP", StringComparison.Ordinal) && e.Direction == MonitorDirection.Receive)
            .Select(e => e.Summary)
            .ToArray();
        Assert.Equal
        (
            new[]
            {
                "Name: \"A\" → \"B\"",
                "Email: \"a@acme.com\" → \"b@acme.com\""
            },
            erp
        );
    }



    [Fact]
    public async Task An_account_updated_with_an_empty_email_neither_diffs_nor_tracks_it_as_the_connectors_ignore_it()
    {
        var (sut, _) = await CreateAsync();
        sut.TrackExistingAccount("CUST0001", Fields(("CustomerId", "CUST0001"), ("Name", "A"), ("Email", "a@acme.com")));

        sut.Publish("account.updated", "CRM", "u-1", Fields(("CustomerId", "CUST0001"), ("Name", "B"), ("Email", "")));

        Assert.Equal("Name: \"A\" → \"B\"", Received(sut, "account.updated", "ERP")!.Summary);
        var tracked = ByCustomer(sut, "CUST0001").Fields;
        Assert.Equal(("B", "a@acme.com"), (tracked["Name"], tracked["Email"]));
    }



    [Fact]
    public async Task An_account_created_with_a_number_another_customer_holds_fails_the_request_and_keeps_that_customer()
    {
        var (sut, _) = await CreateAsync();
        sut.TrackExistingAccount("CUST0003", Fields(("CustomerId", "CUST0003"), ("Name", "Initech Solutions")));
        sut.SetOnline("ERP", online: false);
        sut.Publish("account.create", "CRM", "corr-1", Fields(("Name", "Brand New Co")), isUserInitiated: true);

        sut.Publish("account.created", "ERP", "corr-1", Fields(("CustomerId", "CUST0003"), ("Name", "Brand New Co")));

        var request = ByCorrelation(sut, "corr-1");
        Assert.Equal(("Failed", null), (request.Status, request.CustomerId));
        Assert.Equal("Initech Solutions", ByCustomer(sut, "CUST0003").Fields["Name"]);
        Assert.Equal
        (
            "Customer CUST0003 already exists (Initech Solutions) — not created",
            Received(sut, "account.created", "CRM")!.Summary
        );
    }



    [Fact]
    public async Task An_account_created_with_a_number_already_in_use_and_no_request_tracks_nothing_new()
    {
        var (sut, _) = await CreateAsync();
        sut.Publish("account.updated", "CRM", "u-1", Fields(("CustomerId", "CUST0077"), ("Name", "Only Updated")));

        sut.Publish("account.created", "ERP", "c-9", Fields(("CustomerId", "CUST0077"), ("Name", "Brand New Co")));
        sut.Publish("account.created", "ERP", null, Fields(("CustomerId", "CUST0077")));

        var account = Assert.Single(sut.GetAccounts());
        Assert.Equal(("CUST0077", string.Empty, "Only Updated"), (account.CustomerId, account.CorrelationId, account.Fields["Name"]));
        Assert.All
        (
            sut.GetEntries().Where(e => string.Equals(e.Topic, "account.created", StringComparison.Ordinal) && string.Equals(e.AppName, "Data Warehouse", StringComparison.Ordinal)),
            e => Assert.Equal("Customer CUST0077 already exists (Only Updated) — not created", e.Summary)
        );
    }



    [Fact]
    public async Task An_account_created_repeated_for_the_same_request_updates_its_account()
    {
        var (sut, _) = await CreateAsync();
        sut.Publish("account.created", "ERP", "c-1", Fields(("CustomerId", "CUST0099"), ("Name", "New Co")));

        sut.Publish("account.created", "ERP", "c-1", Fields(("CustomerId", "CUST0099"), ("Name", "New Co Ltd")));

        var account = Assert.Single(sut.GetAccounts());
        Assert.Equal(("Active", "New Co Ltd"), (account.Status, account.Fields["Name"]));
    }



    [Fact]
    public async Task An_auto_response_carries_the_values_the_responding_app_supplies()
    {
        var (sut, time) = await CreateAsync();
        var asked = new List<(string Topic, Dictionary<string, string> Fields)>();
        sut.RegisterReplyFieldSupplier
        (
            "ERP",
            (replyTopic, replyFields) =>
            {
                asked.Add((replyTopic, replyFields));
                return Task.FromResult<IReadOnlyDictionary<string, string>>(Fields(("CustomerId", "CUST0006")));
            }
        );

        sut.Publish("account.create", "CRM", "corr-1", Fields(("Name", "Acme Corp 7")), isUserInitiated: true);
        time.Advance(MonitorService.AutoResponseDelay);
        await TestConfig.WaitUntilAsync(() => Sent(sut, "account.created").Length == 1);

        var (topic, fields) = Assert.Single(asked);
        Assert.Equal(("account.created", "Acme Corp 7"), (topic, fields["Name"]));
        Assert.Equal(("Active", "CUST0006"), (ByCorrelation(sut, "corr-1").Status, ByCorrelation(sut, "corr-1").CustomerId));
    }



    [Fact]
    public async Task RegisterReplyFieldSupplier_when_the_supplier_is_null_throws()
    {
        var (sut, _) = await CreateAsync();

        Assert.Throws<ArgumentNullException>(() => sut.RegisterReplyFieldSupplier("ERP", null!));
    }



    [Fact]
    public async Task Publish_when_account_created_has_no_correlation_id_tracks_it_by_customer_id_only()
    {
        var (sut, _) = await CreateAsync();

        sut.Publish("account.created", "ERP", null, Fields(("CustomerId", "CUST0099"), ("Name", "New Co")));
        sut.Publish("account.updated", "CRM", "u-1", Fields(("CustomerId", "CUST0099"), ("Name", "Renamed Co")));

        var account = Assert.Single(sut.GetAccounts());
        Assert.Equal(("CUST0099", string.Empty), (account.CustomerId, account.CorrelationId));
        Assert.Equal("Name: \"New Co\" → \"Renamed Co\"", Received(sut, "account.updated", "ERP")!.Summary);
    }



    [Fact]
    public async Task Publish_when_account_created_has_no_customer_id_ignores_it()
    {
        var (sut, _) = await CreateAsync();

        sut.Publish("account.created", "ERP", "c-1", Fields(("Name", "No Id")));

        Assert.Empty(sut.GetAccounts());
        Assert.Equal("Inserted new account — AccountNumber ?: No Id", Received(sut, "account.created", "CRM")!.Summary);
    }



    [Fact]
    public async Task Publish_when_an_unknown_account_is_updated_starts_tracking_it_and_later_updates_show_the_changes()
    {
        var (sut, _) = await CreateAsync();

        sut.Publish("account.updated", "CRM", "u-1", Fields(("CustomerId", "CUST0001"), ("Email", "old@acme.com")));
        sut.Publish("account.updated", "CRM", "u-2", Fields(("CustomerId", "CUST0001"), ("Email", "new@acme.com")));
        sut.Publish("account.updated", "CRM", "u-3", Fields(("CustomerId", "CUST0001"), ("Email", "new@acme.com")));

        var summaries = sut.GetEntries()
            .Where(e => string.Equals(e.AppName, "ERP", StringComparison.Ordinal) && e.Direction == MonitorDirection.Receive)
            .Select(e => e.Summary)
            .ToArray();
        Assert.Equal
        (
            new[]
            {
                "CustomerId: CUST0001, Email: old@acme.com",
                "Email: \"old@acme.com\" → \"new@acme.com\"",
                "CustomerId: CUST0001, Email: new@acme.com"
            },
            summaries
        );
    }



    [Fact]
    public async Task Publish_when_an_update_has_no_customer_id_does_not_track_it()
    {
        var (sut, _) = await CreateAsync();

        sut.Publish("account.updated", "CRM", "u-1", Fields(("Name", "Nobody")));
        sut.Publish("account.updated", "CRM", "u-2", Fields(("CustomerId", string.Empty)));

        Assert.Empty(sut.GetAccounts());
    }



    [Fact]
    public async Task SetBus_when_called_resets_the_log_accounts_queues_and_pending_timeouts()
    {
        var (sut, time) = await CreateAsync();
        sut.SetOnline("ERP", online: false);
        sut.Publish("account.create", "CRM", "corr-1", Fields(("Name", "Acme")), isUserInitiated: true);
        var raised = 0;
        sut.OnChanged += (_, _) => raised++;

        sut.SetBus("Kafka");
        time.Advance(MonitorService.AccountCreateTimeout);

        Assert.Equal("Kafka", sut.SelectedBus);
        Assert.Empty(sut.GetEntries());
        Assert.Empty(sut.GetAccounts());
        Assert.Equal(0, sut.GetQueuedCount("ERP"));
        Assert.Equal(1, raised);
    }



    [Fact]
    public async Task A_late_auto_response_after_SetBus_is_dropped()
    {
        var (sut, time) = await CreateAsync();
        var supplied = new List<string>();
        sut.RegisterReplyFieldSupplier
        (
            "ERP",
            (_, f) =>
            {
                supplied.Add(f["Name"]);
                return Task.FromResult<IReadOnlyDictionary<string, string>>(Fields());
            }
        );
        sut.Publish("account.create", "CRM", "corr-old", Fields(("Name", "Old Co")), isUserInitiated: true);

        sut.SetBus("Kafka");
        sut.Publish("account.create", "CRM", "corr-new", Fields(("Name", "New Co")), isUserInitiated: true);
        time.Advance(MonitorService.AutoResponseDelay);
        await TestConfig.WaitUntilAsync(() => Sent(sut, "account.created").Length == 1);

        Assert.Equal(new[] { "New Co" }, supplied);
        Assert.DoesNotContain(sut.GetEntries(), e => string.Equals(e.CorrelationId, "corr-old", StringComparison.Ordinal));
        Assert.Equal("corr-new", Assert.Single(sut.GetAccounts()).CorrelationId);
    }



    [Fact]
    public async Task An_auto_response_whose_bus_is_switched_while_it_is_composed_is_dropped()
    {
        var (sut, time) = await CreateAsync();
        var supplierCalls = 0;
        sut.RegisterReplyFieldSupplier
        (
            "ERP",
            (_, _) =>
            {
                if (++supplierCalls == 1)
                    sut.SetBus("Kafka");

                return Task.FromResult<IReadOnlyDictionary<string, string>>(Fields());
            }
        );
        sut.Publish("account.create", "CRM", "corr-old", Fields(("Name", "Old Co")), isUserInitiated: true);
        time.Advance(MonitorService.AutoResponseDelay);
        await TestConfig.WaitUntilAsync(() => supplierCalls == 1);

        sut.Publish("account.create", "CRM", "corr-new", Fields(("Name", "New Co")), isUserInitiated: true);
        time.Advance(MonitorService.AutoResponseDelay);
        await TestConfig.WaitUntilAsync(() => Sent(sut, "account.created").Length == 1);

        Assert.Equal(2, supplierCalls);
        Assert.DoesNotContain(sut.GetEntries(), e => string.Equals(e.CorrelationId, "corr-old", StringComparison.Ordinal));
        Assert.Equal("corr-new", Assert.Single(sut.GetAccounts()).CorrelationId);
    }



    [Fact]
    public async Task KnownAccounts_when_accounts_come_from_every_source_lists_each_customer_once_ordered_with_pending_last()
    {
        var (sut, _) = await CreateAsync();
        sut.TrackExistingAccount("CUST0002", Fields(("CustomerId", "CUST0002"), ("Name", "Seeded Globex")));
        sut.TrackExistingAccount("CUST0001", Fields(("CustomerId", "CUST0001"), ("Name", "Seeded Acme")));
        sut.Publish("account.updated", "CRM", "u-1", Fields(("CustomerId", "CUST0002"), ("Name", "Updated Globex")));
        sut.Publish("account.updated", "CRM", "u-2", Fields(("CustomerId", "CUST0077"), ("Name", "Only Updated")));
        sut.Publish("account.created", "ERP", "CUST0099", Fields(("CustomerId", "CUST0099"), ("Name", "New Co")));
        sut.Publish("account.create", "CRM", "corr-p", Fields(("Name", "Waiting Co")));

        var known = sut.GetAccounts();

        Assert.Equal
        (
            new[] { "CUST0001", "CUST0002", "CUST0077", "CUST0099", null },
            known.Select(a => a.CustomerId)
        );
        Assert.Equal
        (
            new[] { "Seeded Acme", "Updated Globex", "Only Updated", "New Co", "Waiting Co" },
            known.Select(a => a.Fields["Name"])
        );
    }



    [Fact]
    public async Task TrackExistingAccount_when_registered_again_replaces_the_fields_and_survives_SetBus()
    {
        var (sut, _) = await CreateAsync();
        var raised = 0;
        sut.OnChanged += (_, _) => raised++;

        sut.TrackExistingAccount("CUST0001", Fields(("Name", "First")));
        sut.TrackExistingAccount("CUST0001", Fields(("Name", "Second")));
        sut.SetBus("Kafka");

        var account = Assert.Single(sut.GetAccounts());
        Assert.Equal(("CUST0001", "Active", "Second"), (account.CustomerId, account.Status, account.Fields["Name"]));
        Assert.Equal(string.Empty, account.CorrelationId);
        Assert.Equal(3, raised);
    }



    [Fact]
    public async Task TrackExistingAccount_when_an_argument_is_missing_throws()
    {
        var (sut, _) = await CreateAsync();

        Assert.Throws<ArgumentNullException>(() => sut.TrackExistingAccount(null!, Fields()));
        Assert.Throws<ArgumentException>(() => sut.TrackExistingAccount(string.Empty, Fields()));
        Assert.Throws<ArgumentNullException>(() => sut.TrackExistingAccount("CUST0001", null!));
    }



    [Fact]
    public async Task Entries_and_Accounts_when_activity_follows_return_snapshots_that_do_not_change()
    {
        var (sut, _) = await CreateAsync();
        sut.Publish("account.created", "ERP", "CUST0099", Fields(("CustomerId", "CUST0099"), ("Name", "New Co")));
        var entries = sut.GetEntries();
        var account = ByCustomer(sut, "CUST0099");

        sut.Publish("account.updated", "CRM", "u-1", Fields(("CustomerId", "CUST0099"), ("Name", "Renamed Co")));
        account.Status = "Changed by caller";

        // 1 send + 4 subscribers of account.created (CRM, eCommerce, Customer Portal, Data Warehouse).
        Assert.Equal(5, entries.Count);
        Assert.Equal("New Co", account.Fields["Name"]);
        Assert.Equal("Active", ByCustomer(sut, "CUST0099").Status);
        Assert.Equal("Renamed Co", ByCustomer(sut, "CUST0099").Fields["Name"]);
    }


    [Fact]
    public async Task Publish_when_a_handler_throws_synchronously_still_delivers_to_the_other_subscribers_and_logs_the_fault()
    {
        var logger = new FakeLogger<MonitorService>();
        var sut = new MonitorService(await ShippedConfig.LoadAsync(), new FakeTimeProvider(), logger);
        var warehouseCalls = 0;
        sut.RegisterHandler("CRM", (_, _) => throw new InvalidOperationException("CRM is broken"));
        sut.RegisterHandler("Data Warehouse", (_, _) => { warehouseCalls++; return Task.CompletedTask; });

        sut.Publish("account.created", "Tester", "c-1", Fields(("CustomerId", "CUST0001")));

        Assert.Equal(1, warehouseCalls);
        await TestConfig.WaitUntilAsync(() => logger.Collector.Count > 0);
        var record = Assert.Single(logger.Collector.GetSnapshot());
        Assert.Equal(LogLevel.Error, record.Level);
        Assert.IsType<InvalidOperationException>(record.Exception);
        Assert.Contains("CRM handler for account.created", record.Message, StringComparison.Ordinal);
    }



    [Fact]
    public async Task PublishAndApplyAsync_when_the_source_has_a_handler_applies_the_message_to_it_before_publishing()
    {
        var (sut, _) = await CreateAsync();
        var calls = new List<(string Topic, string Name, int EntriesAtCall)>();
        sut.RegisterHandler("ERP", (topic, fields) =>
        {
            calls.Add((topic, fields["Name"], sut.GetEntries().Count));
            return Task.CompletedTask;
        });

        await sut.PublishAndApplyAsync("account.created", "ERP", "CUST0042", Fields(("CustomerId", "CUST0042"), ("Name", "Panel Co")), isUserInitiated: true);

        Assert.Equal(("account.created", "Panel Co", 0), Assert.Single(calls));
        Assert.Equal("CUST0042", Assert.Single(Sent(sut, "account.created")).CorrelationId);
    }



    [Fact]
    public async Task PublishAndApplyAsync_when_the_source_handler_faults_logs_it_and_still_publishes()
    {
        var logger = new FakeLogger<MonitorService>();
        var sut = new MonitorService(await ShippedConfig.LoadAsync(), new FakeTimeProvider(), logger);
        sut.RegisterHandler("CRM", (_, _) => Task.FromException(new InvalidOperationException("CRM save failed")));

        await sut.PublishAndApplyAsync("account.updated", "CRM", "u-1", Fields(("CustomerId", "CUST0001"), ("Name", "Acme")));

        Assert.Single(Sent(sut, "account.updated"));
        var record = Assert.Single(logger.Collector.GetSnapshot());
        Assert.Equal("CRM save failed", record.Exception?.Message);
        Assert.Contains("CRM handler for its own account.updated", record.Message, StringComparison.Ordinal);
    }



    [Fact]
    public async Task PublishAndApplyAsync_when_the_source_has_no_handler_only_publishes_and_null_fields_throw()
    {
        var (sut, _) = await CreateAsync();

        await sut.PublishAndApplyAsync("order.shipped", "WMS", "o-1", Fields(("OrderId", "ERP-0001")));

        Assert.Single(Sent(sut, "order.shipped"));
        await Assert.ThrowsAsync<ArgumentNullException>(() => sut.PublishAndApplyAsync("order.shipped", "WMS", "o-2", null!));
    }



    [Fact]
    public async Task Publish_when_an_OnChanged_subscriber_throws_still_notifies_the_others_and_logs_the_fault()
    {
        var logger = new FakeLogger<MonitorService>();
        var sut = new MonitorService(await ShippedConfig.LoadAsync(), new FakeTimeProvider(), logger);
        var laterCalls = 0;
        sut.OnChanged += (_, _) => throw new InvalidOperationException("UI is broken");
        sut.OnChanged += (_, _) => laterCalls++;

        sut.Publish("account.activated", "CRM", "c-1", Fields(("CustomerId", "CUST0001")));

        Assert.Equal(1, laterCalls);
        var record = Assert.Single(logger.Collector.GetSnapshot());
        Assert.Equal(LogLevel.Error, record.Level);
        Assert.Equal("UI is broken", record.Exception?.Message);
    }



    [Fact]
    public async Task SetOnline_when_a_flushed_handler_faults_asynchronously_logs_the_fault()
    {
        var logger = new FakeLogger<MonitorService>();
        var sut = new MonitorService(await ShippedConfig.LoadAsync(), new FakeTimeProvider(), logger);
        sut.RegisterHandler("ERP", (_, _) => Task.FromException(new InvalidOperationException("ERP save failed")));
        sut.SetOnline("ERP", online: false);
        sut.Publish("account.updated", "CRM", "c-1", Fields(("CustomerId", "CUST0001")));

        sut.SetOnline("ERP", online: true);

        await TestConfig.WaitUntilAsync(() => logger.Collector.Count > 0);
        var record = Assert.Single(logger.Collector.GetSnapshot());
        Assert.Equal("ERP save failed", record.Exception?.Message);
        Assert.Contains("ERP handler for account.updated", record.Message, StringComparison.Ordinal);
    }



    [Fact]
    public async Task Publish_when_account_create_repeats_a_correlation_id_times_out_once_for_the_latest_request()
    {
        var (sut, time) = await CreateAsync();
        sut.SetOnline("ERP", online: false);
        sut.Publish("account.create", "CRM", "corr-1", Fields(("Name", "First")), isUserInitiated: true);
        sut.Publish("account.create", "eCommerce", "corr-1", Fields(("Name", "Second")), isUserInitiated: true);

        time.Advance(TimeSpan.FromSeconds(10));
        await TestConfig.WaitUntilAsync(() => sut.GetEntries().Any(e => e.Direction == MonitorDirection.Timeout));

        var timeout = Assert.Single(sut.GetEntries(), e => e.Direction == MonitorDirection.Timeout);
        Assert.Equal("eCommerce", timeout.AppName);
        Assert.Equal("Second", Assert.Single(sut.GetAccounts()).Fields["Name"]);
    }



    [Fact]
    public async Task Publish_when_the_log_is_full_drops_the_oldest_entries()
    {
        var (sut, _) = await CreateAsync();

        for (var i = 0; i <= MonitorService.MaxEntries; i++)
            sut.Publish("no.subscribers", "Tester", null, Fields(("N", i.ToString(System.Globalization.CultureInfo.InvariantCulture))));

        var entries = sut.GetEntries();
        Assert.Equal(MonitorService.MaxEntries, entries.Count);
        Assert.Equal("N: 1", entries[0].Summary);
        Assert.Equal("N: " + MonitorService.MaxEntries.ToString(System.Globalization.CultureInfo.InvariantCulture), entries[^1].Summary);
    }



    [Fact]
    public async Task The_account_create_timeout_names_the_app_configured_to_answer_and_the_timeout()
    {
        var config = await TestConfig.LoadAsync
        (
            """
            [
              { "name": "Front", "publishes": [ "account.create" ] },
              { "name": "Billing", "subscribes": [ "account.create" ], "autoResponses": [ { "on": "account.create", "publish": "account.created" } ] }
            ]
            """,
            "[]"
        );
        var time = new FakeTimeProvider();
        var sut = new MonitorService(config, time);
        sut.SetOnline("Billing", online: false);

        sut.Publish("account.create", "Front", "corr-1", Fields(("Name", "Acme")), isUserInitiated: true);
        time.Advance(MonitorService.AccountCreateTimeout);
        await TestConfig.WaitUntilAsync(() => sut.GetEntries().Any(e => e.Direction == MonitorDirection.Timeout));

        Assert.Equal
        (
            "No response from Billing after 10s — account creation pending",
            sut.GetEntries().Single(e => e.Direction == MonitorDirection.Timeout).Summary
        );
    }



    [Fact]
    public async Task The_account_create_timeout_names_no_app_when_none_is_configured_to_answer()
    {
        var config = await TestConfig.LoadAsync("""[ { "name": "Front", "publishes": [ "account.create" ] } ]""", "[]");
        var time = new FakeTimeProvider();
        var sut = new MonitorService(config, time);

        sut.Publish("account.create", "Front", "corr-1", Fields(("Name", "Acme")), isUserInitiated: true);
        time.Advance(MonitorService.AccountCreateTimeout);
        await TestConfig.WaitUntilAsync(() => sut.GetEntries().Any(e => e.Direction == MonitorDirection.Timeout));

        Assert.Equal
        (
            "No response after 10s — account creation pending",
            sut.GetEntries().Single(e => e.Direction == MonitorDirection.Timeout).Summary
        );
    }



    [Fact]
    public async Task An_account_created_summary_for_the_crm_and_the_warehouse_matches_their_names_ignoring_case()
    {
        var config = await TestConfig.LoadAsync
        (
            """
            [
              { "name": "crm", "subscribes": [ "account.created" ] },
              { "name": "DATA WAREHOUSE", "subscribes": [ "account.created" ] }
            ]
            """,
            "[]"
        );
        var sut = new MonitorService(config, new FakeTimeProvider());

        sut.Publish("account.created", "ERP", "CUST0099", Fields(("CustomerId", "CUST0099"), ("Name", "New Co")));

        Assert.Equal
        (
            "Inserted new account — AccountNumber CUST0099: New Co",
            Received(sut, "account.created", "crm")!.Summary
        );
        Assert.Equal
        (
            "Inserted new record — Account CUST0099: New Co",
            Received(sut, "account.created", "DATA WAREHOUSE")!.Summary
        );
    }
}
