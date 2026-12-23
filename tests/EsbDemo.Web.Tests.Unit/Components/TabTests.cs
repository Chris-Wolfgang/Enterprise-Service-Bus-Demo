using System.Globalization;
using Bunit;
using EsbDemo.Web.Components.Pages.Tabs;
using EsbDemo.Web.Data.Crm;
using EsbDemo.Web.Data.CustomerPortal;
using EsbDemo.Web.Data.ECommerce;
using EsbDemo.Web.Data.Erp;

namespace EsbDemo.Web.Tests.Unit.Components;

public sealed class TabTests : ComponentTestBase
{
    // ── CRM ──────────────────────────────────────────────────────────────

    [Fact]
    public void CrmTab_when_rendered_lists_the_seeded_accounts()
    {
        var cut = Render<CrmTab>();

        Assert.Equal(5, cut.FindAll("tbody tr").Count);
        Assert.Equal("CUST0001", cut.Find("tbody tr td.mono").TextContent);
        Assert.Equal("Customer", cut.Find(".type-badge").TextContent);
    }



    [Fact]
    public void CrmTab_when_an_edited_row_is_saved_publishes_account_updated_and_closes()
    {
        var cut = Render<CrmTab>();

        cut.FindAll("tbody tr")[0].Click();
        Assert.Equal(3, cut.FindAll(".cell-input").Count);
        cut.FindAll(".cell-input")[0].Input("Acme Renamed");
        cut.FindAll(".cell-input")[1].Input("renamed@acme.com");
        cut.FindAll(".cell-input")[2].Input("555-0100");
        cut.Find(".btn-save").Click();

        Assert.Empty(cut.FindAll(".cell-input"));
        var saved = Query<CrmDbContext, CrmAccount>(db => db.Accounts.Single(a => a.AccountNumber == "CUST0001"));
        Assert.Equal(("Acme Renamed", "renamed@acme.com", "555-0100"), (saved.Name, saved.EMailAddress1, saved.Telephone1));
        Assert.Equal("account.updated", Assert.Single(SentBy("CRM")).Topic);
    }



    [Fact]
    public void CrmTab_when_a_save_has_a_blank_name_keeps_editing_and_blank_contacts_are_stored_as_not_set()
    {
        var cut = Render<CrmTab>();

        cut.FindAll("tbody tr")[0].Click();
        cut.FindAll(".cell-input")[0].Input("  ");
        cut.Find(".btn-save").Click();
        Assert.Equal(3, cut.FindAll(".cell-input").Count);
        Assert.Empty(SentBy("CRM"));

        cut.FindAll(".cell-input")[0].Input("Acme Renamed");
        cut.FindAll(".cell-input")[1].Input(string.Empty);
        cut.FindAll(".cell-input")[2].Input(" ");
        cut.Find(".btn-save").Click();

        var saved = Query<CrmDbContext, CrmAccount>(db => db.Accounts.Single(a => a.AccountNumber == "CUST0001"));
        Assert.Equal(("Acme Renamed", (string?)null, (string?)null), (saved.Name, saved.EMailAddress1, saved.Telephone1));
        Assert.Single(SentBy("CRM"));
    }



    [Fact]
    public void CrmTab_when_the_editing_row_is_clicked_again_or_cancelled_closes_the_editor()
    {
        var cut = Render<CrmTab>();

        cut.FindAll("tbody tr")[0].Click();
        cut.FindAll("tbody tr")[0].Click();
        Assert.Empty(cut.FindAll(".cell-input"));

        cut.FindAll("tbody tr")[0].Click();
        cut.Find(".btn-cancel").Click();
        Assert.Empty(cut.FindAll(".cell-input"));
        Assert.Empty(SentBy("CRM"));
    }



    [Fact]
    public void CrmTab_when_the_status_button_is_clicked_toggles_the_account_and_publishes_each_change()
    {
        var cut = Render<CrmTab>();

        cut.FindAll(".status-toggle")[1].Click();
        Assert.Equal("Inactive", cut.FindAll(".status-toggle")[1].TextContent.Trim());
        cut.FindAll(".status-toggle")[1].Click();

        Assert.Equal("Active", cut.FindAll(".status-toggle")[1].TextContent.Trim());
        Assert.Equal(new[] { "account.deactivated", "account.activated" }, SentBy("CRM").Select(e => e.Topic));
        Assert.Equal(AccountStatusCode.Active, Query<CrmDbContext, AccountStatusCode>(db => db.Accounts.Single(a => a.AccountNumber == "CUST0002").StatusCode));
    }



    [Fact]
    public void CrmTab_when_the_bus_changes_an_account_refreshes_the_list()
    {
        var cut = Render<CrmTab>();

        Monitor.Publish("account.updated", "Tester", "u-1", Fields(("CustomerId", "CUST0003"), ("Name", "Initech From Bus")));

        cut.WaitForAssertion(() => Assert.Contains("Initech From Bus", cut.Markup, StringComparison.Ordinal));
    }



    // ── ERP ──────────────────────────────────────────────────────────────

    [Fact]
    public void ErpTab_when_rendered_starts_on_the_list_with_the_record_count()
    {
        var cut = Render<ErpTab>();

        Assert.Contains("SELECT A CUSTOMER FROM THE LIST", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("5 RECORDS", cut.Find(".erp-trow-statusbar").TextContent, StringComparison.Ordinal);
        Assert.Equal(5, cut.FindAll(".erp-roster-row").Count);
    }



    [Fact]
    public void ErpTab_when_a_row_is_selected_shows_the_detail_and_selecting_it_again_returns_to_the_list()
    {
        var cut = Render<ErpTab>();

        cut.FindAll(".erp-roster-row")[0].Click();
        Assert.Contains("Acme Corporation", cut.Find(".erp-terminal").TextContent, StringComparison.Ordinal);
        Assert.Contains("ACTIVE", cut.Find(".erp-terminal").TextContent, StringComparison.Ordinal);
        Assert.Contains("(open)", cut.Find(".erp-terminal").TextContent, StringComparison.Ordinal);
        Assert.Contains("erp-roster-active", cut.FindAll(".erp-roster-row")[0].ClassName, StringComparison.Ordinal);

        cut.FindAll(".erp-roster-row")[0].Click();
        Assert.Contains("SELECT A CUSTOMER FROM THE LIST", cut.Markup, StringComparison.Ordinal);

        cut.FindAll(".erp-roster-row")[1].Click();
        ByText(cut, ".erp-key", "[ESC=BACK]").Click();
        Assert.Contains("SELECT A CUSTOMER FROM THE LIST", cut.Markup, StringComparison.Ordinal);
    }



    [Fact]
    public void ErpTab_when_an_edit_is_saved_publishes_account_updated_and_cancel_discards()
    {
        var cut = Render<ErpTab>();
        cut.FindAll(".erp-roster-row")[0].Click();

        ByText(cut, ".erp-key", "[F1=EDIT]").Click();
        ByText(cut, ".erp-key", "[ESC=CANCEL]").Click();
        Assert.Empty(cut.FindAll(".erp-input"));

        ByText(cut, ".erp-key", "[F1=EDIT]").Click();
        cut.FindAll(".erp-input")[0].Input("ACME RENAMED");
        cut.FindAll(".erp-input")[1].Input("ap@acme.com");
        cut.FindAll(".erp-input")[2].Input("555-2222");
        ByText(cut, ".erp-key", "[F2=SAVE]").Click();

        var saved = Query<ErpDbContext, CustMast>(db => db.CustMast.Single(c => c.CustNum == "CUST0001"));
        Assert.Equal(("ACME RENAMED", "ap@acme.com", "555-2222"), (saved.Name, saved.Email, saved.Phone));
        Assert.Equal("account.updated", Assert.Single(SentBy("ERP")).Topic);
        Assert.Empty(cut.FindAll(".erp-input"));
    }



    [Fact]
    public void ErpTab_when_a_save_has_a_blank_name_keeps_editing_and_blank_contacts_are_stored_as_not_set()
    {
        var cut = Render<ErpTab>();
        cut.FindAll(".erp-roster-row")[0].Click();

        ByText(cut, ".erp-key", "[F1=EDIT]").Click();
        cut.FindAll(".erp-input")[0].Input(string.Empty);
        ByText(cut, ".erp-key", "[F2=SAVE]").Click();
        Assert.NotEmpty(cut.FindAll(".erp-input"));
        Assert.Empty(SentBy("ERP"));

        cut.FindAll(".erp-input")[0].Input("ACME RENAMED");
        cut.FindAll(".erp-input")[1].Input(string.Empty);
        cut.FindAll(".erp-input")[2].Input(string.Empty);
        ByText(cut, ".erp-key", "[F2=SAVE]").Click();

        var saved = Query<ErpDbContext, CustMast>(db => db.CustMast.Single(c => c.CustNum == "CUST0001"));
        Assert.Equal(("ACME RENAMED", (string?)null, (string?)null), (saved.Name, saved.Email, saved.Phone));
        Assert.Single(SentBy("ERP"));
    }



    [Fact]
    public void ErpTab_when_the_status_key_is_pressed_closes_and_reopens_the_account_and_publishes_each_change()
    {
        var cut = Render<ErpTab>();
        cut.FindAll(".erp-roster-row")[0].Click();

        ByText(cut, ".erp-key", "[F3=DEACTIVATE]").Click();
        Assert.Contains("INACTIVE", cut.Find(".erp-terminal").TextContent, StringComparison.Ordinal);
        Assert.Contains("erp-roster-inactive", cut.FindAll(".erp-roster-row")[0].ClassName, StringComparison.Ordinal);
        Assert.NotNull(Query<ErpDbContext, DateTime?>(db => db.CustMast.Single(c => c.CustNum == "CUST0001").ClosedDate));

        ByText(cut, ".erp-key", "[F3=ACTIVATE]").Click();

        Assert.Null(Query<ErpDbContext, DateTime?>(db => db.CustMast.Single(c => c.CustNum == "CUST0001").ClosedDate));
        Assert.Equal(new[] { "account.deactivated", "account.activated" }, SentBy("ERP").Select(e => e.Topic));
    }



    [Fact]
    public void ErpTab_when_a_new_customer_is_saved_requires_a_name_then_applies_defaults_and_publishes_account_created()
    {
        var cut = Render<ErpTab>();

        cut.Find(".erp-roster-new").Click();
        Assert.Contains("*** NEW CUSTOMER ***", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("CUST0006", cut.Find(".erp-terminal").TextContent, StringComparison.Ordinal);
        ByText(cut, ".erp-key", "[F2=SAVE]").Click();
        Assert.Contains("*** NEW CUSTOMER ***", cut.Markup, StringComparison.Ordinal);

        cut.FindAll(".erp-input")[0].Input("Hooli");
        cut.FindAll(".erp-input")[3].Input(" ");
        cut.FindAll(".erp-input")[4].Input(string.Empty);
        cut.FindAll(".erp-input")[5].Input("not a number");
        SaveNewCustomer(cut);

        var saved = Query<ErpDbContext, CustMast>(db => db.CustMast.Single(c => c.CustNum == "CUST0006"));
        Assert.Equal(("Hooli", "GEN", (string?)null, 0m), (saved.Name, saved.CustType, saved.Terms, saved.CreditLim));
        Assert.Equal(((string?)null, (string?)null), (saved.Email, saved.Phone));
        Assert.Contains("6 RECORDS", cut.Find(".erp-trow-statusbar").TextContent, StringComparison.Ordinal);
        var sent = Assert.Single(SentBy("ERP"));
        Assert.Equal(("account.created", "CUST0006"), (sent.Topic, sent.CorrelationId));
    }



    [Fact]
    public void ErpTab_when_the_previewed_number_is_taken_before_saving_saves_with_the_next_free_number()
    {
        var cut = Render<ErpTab>();
        cut.Find(".erp-roster-new").Click();
        Assert.Contains("CUST0006", cut.Find(".erp-terminal").TextContent, StringComparison.Ordinal);

        // Another session saves CUST0006 while this form is open.
        Query<ErpDbContext, int>(db =>
        {
            db.CustMast.Add(new CustMast { CustNum = "CUST0006", Name = "Other Session", CustType = "GEN" });
            return db.SaveChanges();
        });

        cut.FindAll(".erp-input")[0].Input("Hooli");
        SaveNewCustomer(cut);

        Assert.Equal("Hooli", Query<ErpDbContext, string>(db => db.CustMast.Single(c => c.CustNum == "CUST0007").Name));
        Assert.Equal("Other Session", Query<ErpDbContext, string>(db => db.CustMast.Single(c => c.CustNum == "CUST0006").Name));
        Assert.Contains("CUST0007", cut.Find(".erp-terminal").TextContent, StringComparison.Ordinal);
        Assert.Equal("CUST0007", Assert.Single(SentBy("ERP")).CorrelationId);
    }



    [Fact]
    public void ErpTab_when_a_new_customer_has_type_terms_and_credit_upper_cases_them_and_parses_the_credit_limit()
    {
        var cut = Render<ErpTab>();
        cut.Find(".erp-roster-new").Click();

        cut.FindAll(".erp-input")[0].Input("Pied Piper");
        cut.FindAll(".erp-input")[1].Input("ops@piedpiper.example");
        cut.FindAll(".erp-input")[2].Input("555-0199");
        cut.FindAll(".erp-input")[3].Input("retl");
        cut.FindAll(".erp-input")[4].Input("net60");
        cut.FindAll(".erp-input")[5].Input("2500.50");
        SaveNewCustomer(cut);

        var saved = Query<ErpDbContext, CustMast>(db => db.CustMast.Single(c => c.CustNum == "CUST0006"));
        Assert.Equal(("RETL", "NET60", 2500.50m), (saved.CustType, saved.Terms, saved.CreditLim));
        Assert.Equal(("ops@piedpiper.example", "555-0199"), (saved.Email, saved.Phone));
    }



    [Fact]
    public void ErpTab_new_customer_when_current_culture_uses_a_decimal_comma_parses_the_credit_limit_invariantly()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var cut = Render<ErpTab>();
            cut.Find(".erp-roster-new").Click();

            cut.FindAll(".erp-input")[0].Input("Hooli");
            cut.FindAll(".erp-input")[5].Input("2500.50");
            SaveNewCustomer(cut);

            var saved = Query<ErpDbContext, CustMast>(db => db.CustMast.Single(c => c.CustNum == "CUST0006"));
            Assert.Equal(2500.50m, saved.CreditLim);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }



    [Fact]
    public void ErpTab_when_a_new_customer_is_cancelled_returns_to_the_list()
    {
        var cut = Render<ErpTab>();
        cut.Find(".erp-roster-new").Click();

        ByText(cut, ".erp-key", "[ESC=CANCEL]").Click();

        Assert.Contains("SELECT A CUSTOMER FROM THE LIST", cut.Markup, StringComparison.Ordinal);
        Assert.Empty(SentBy("ERP"));
    }



    [Fact]
    public void ErpTab_when_the_clock_ticks_or_the_bus_changes_refreshes_the_roster()
    {
        var cut = Render<ErpTab>();
        var firstClock = cut.FindAll(".erp-trow-dim")[0].TextContent;

        Monitor.Publish("account.updated", "Tester", "u-1", Fields(("CustomerId", "CUST0002"), ("Name", "Globex From Bus")));

        cut.WaitForAssertion(() => Assert.Contains("Globex From Bus", cut.Find(".erp-roster").TextContent, StringComparison.Ordinal));
        Time.Advance(TimeSpan.FromSeconds(1));
        cut.WaitForAssertion(() => Assert.NotEqual(firstClock, cut.FindAll(".erp-trow-dim")[0].TextContent));
    }



    [Fact]
    public async Task ErpTab_new_customer_when_the_next_number_is_taken_skips_to_a_free_one()
    {
        using (var scope = Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ErpDbContext>();
            db.CustMast.Add(new CustMast { CustNum = "CUST0007", Name = "Minted By The Bus" });
            await db.SaveChangesAsync();
        }

        var cut = Render<ErpTab>();
        cut.Find(".erp-roster-new").Click();
        cut.FindAll(".erp-input")[0].Input("Hooli");
        SaveNewCustomer(cut);

        var saved = Query<ErpDbContext, CustMast>(db => db.CustMast.Single(c => c.CustNum == "CUST0008"));
        Assert.Equal("Hooli", saved.Name);
    }



    // ErpConnector saves new customers one at a time behind a gate shared by every ErpConnector, so
    // when another test holds it the save finishes after Click returns. Wait for the form to close,
    // which SaveNew does only once the customer is in the database.
    private static void SaveNewCustomer(IRenderedComponent<ErpTab> cut)
    {
        ByText(cut, ".erp-key", "[F2=SAVE]").Click();
        cut.WaitForAssertion(() => Assert.DoesNotContain("*** NEW CUSTOMER ***", cut.Markup, StringComparison.Ordinal));
    }



    // ── eCommerce ────────────────────────────────────────────────────────

    [Fact]
    public void ECommerceTab_when_an_edit_is_saved_publishes_and_toggle_or_cancel_closes()
    {
        var cut = Render<ECommerceTab>();
        Assert.Equal(5, cut.FindAll("tbody tr").Count);

        cut.FindAll("tbody tr")[0].Click();
        cut.FindAll("tbody tr")[0].Click();
        Assert.Empty(cut.FindAll(".cell-input"));
        cut.FindAll("tbody tr")[0].Click();
        cut.Find(".btn-cancel").Click();
        Assert.Empty(cut.FindAll(".cell-input"));

        cut.FindAll("tbody tr")[0].Click();
        cut.FindAll(".cell-input")[0].Input("Acme Shop");
        cut.FindAll(".cell-input")[1].Input("shop@acme.com");
        cut.Find(".btn-save").Click();

        var saved = Query<ECommerceDbContext, ECommerceCustomer>(db => db.Customers.Single(c => c.CustNum == "CUST0001"));
        Assert.Equal(("Acme Shop", "shop@acme.com"), (saved.Name, saved.Email));
        Assert.Equal("account.updated", Assert.Single(SentBy("eCommerce")).Topic);
        Assert.Empty(cut.FindAll(".cell-input"));
    }



    [Fact]
    public void ECommerceTab_when_a_save_has_a_blank_name_keeps_editing_and_a_blank_email_is_stored_as_not_set()
    {
        var cut = Render<ECommerceTab>();

        cut.FindAll("tbody tr")[0].Click();
        cut.FindAll(".cell-input")[0].Input(string.Empty);
        cut.Find(".btn-save").Click();
        Assert.NotEmpty(cut.FindAll(".cell-input"));
        Assert.Empty(SentBy("eCommerce"));

        cut.FindAll(".cell-input")[0].Input("Acme Shop");
        cut.FindAll(".cell-input")[1].Input(string.Empty);
        cut.Find(".btn-save").Click();

        var saved = Query<ECommerceDbContext, ECommerceCustomer>(db => db.Customers.Single(c => c.CustNum == "CUST0001"));
        Assert.Equal(("Acme Shop", (string?)null), (saved.Name, saved.Email));
        Assert.Single(SentBy("eCommerce"));
    }



    [Fact]
    public void ECommerceTab_when_the_bus_deactivates_a_customer_refreshes_the_list()
    {
        var cut = Render<ECommerceTab>();

        Monitor.Publish("account.deactivated", "Tester", "d-1", Fields(("CustomerId", "CUST0004")));

        cut.WaitForAssertion(() => Assert.Contains("status-inactive", cut.FindAll("tbody tr")[3].InnerHtml, StringComparison.Ordinal));
    }



    // ── Customer Portal ──────────────────────────────────────────────────

    [Fact]
    public void CustomerPortalTab_when_an_edit_is_saved_publishes_and_toggle_or_cancel_closes()
    {
        var cut = Render<CustomerPortalTab>();
        Assert.Equal(5, cut.FindAll("tbody tr").Count);

        cut.FindAll("tbody tr")[0].Click();
        cut.FindAll("tbody tr")[0].Click();
        Assert.Empty(cut.FindAll(".cell-input"));
        cut.FindAll("tbody tr")[0].Click();
        cut.Find(".btn-cancel").Click();
        Assert.Empty(cut.FindAll(".cell-input"));

        cut.FindAll("tbody tr")[0].Click();
        cut.FindAll(".cell-input")[0].Input("Acme Portal");
        cut.FindAll(".cell-input")[1].Input("me@acme.com");
        cut.FindAll(".cell-input")[2].Input("555-7777");
        cut.Find(".btn-save").Click();

        var saved = Query<CustomerPortalDbContext, PortalCustomer>(db => db.Customers.Single(c => c.CustNum == "CUST0001"));
        Assert.Equal(("Acme Portal", "me@acme.com", "555-7777"), (saved.Name, saved.Email, saved.Phone));
        Assert.Equal("account.updated", Assert.Single(SentBy("Customer Portal")).Topic);
    }



    [Fact]
    public void CustomerPortalTab_when_a_save_has_a_blank_name_keeps_editing_and_blank_contacts_are_stored_as_not_set()
    {
        var cut = Render<CustomerPortalTab>();

        cut.FindAll("tbody tr")[0].Click();
        cut.FindAll(".cell-input")[0].Input(string.Empty);
        cut.Find(".btn-save").Click();
        Assert.NotEmpty(cut.FindAll(".cell-input"));
        Assert.Empty(SentBy("Customer Portal"));

        cut.FindAll(".cell-input")[0].Input("Acme Portal");
        cut.FindAll(".cell-input")[1].Input(string.Empty);
        cut.FindAll(".cell-input")[2].Input(string.Empty);
        cut.Find(".btn-save").Click();

        var saved = Query<CustomerPortalDbContext, PortalCustomer>(db => db.Customers.Single(c => c.CustNum == "CUST0001"));
        Assert.Equal(("Acme Portal", (string?)null, (string?)null), (saved.Name, saved.Email, saved.Phone));
        Assert.Single(SentBy("Customer Portal"));
    }



    [Fact]
    public void CustomerPortalTab_when_the_bus_creates_a_customer_adds_it_to_the_list()
    {
        var cut = Render<CustomerPortalTab>();

        Monitor.Publish("account.created", "Tester", "c-1", Fields(("CustomerId", "CUST0100"), ("Name", "Portal New")));

        cut.WaitForAssertion(() => Assert.Equal(6, cut.FindAll("tbody tr").Count));
    }



    // ── Data Warehouse ───────────────────────────────────────────────────

    [Fact]
    public void DataWarehouseTab_lists_customers_and_refreshes_when_the_bus_adds_one()
    {
        var cut = Render<DataWarehouseTab>();
        Assert.Equal(5, cut.FindAll("tbody tr").Count);

        Monitor.Publish("account.created", "Tester", "c-1", Fields(("CustomerId", "CUST0101"), ("Name", "DW New")));

        cut.WaitForAssertion(() => Assert.Equal(6, cut.FindAll("tbody tr").Count));
        var added = cut.FindAll("tbody tr")[5].TextContent;
        Assert.Contains("DW New", added, StringComparison.Ordinal);
        Assert.Contains("—", added, StringComparison.Ordinal);
    }


    // ── Offline systems ──────────────────────────────────────────────────

    [Fact]
    public void CrmTab_when_the_CRM_goes_offline_shows_a_banner_and_disables_saving_and_status_changes()
    {
        var cut = Render<CrmTab>();
        Assert.Empty(cut.FindAll(".tab-offline-banner"));

        Monitor.SetOnline("CRM", online: false);
        cut.WaitForAssertion(() => Assert.Contains("CRM is offline", cut.Find(".tab-offline-banner").TextContent, StringComparison.Ordinal));

        Assert.All(cut.FindAll(".status-toggle"), b => Assert.True(b.HasAttribute("disabled")));
        cut.FindAll("tbody tr")[0].Click();
        Assert.True(cut.Find(".btn-save").HasAttribute("disabled"));

        Monitor.Publish("order.shipped", "WMS", "o-1", Fields(("OrderId", "ERP-0001")));
        Monitor.SetOnline("CRM", online: true);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".tab-offline-banner")));
        Assert.False(cut.Find(".btn-save").HasAttribute("disabled"));
        Assert.Empty(SentBy("CRM"));
    }



    [Fact]
    public async Task CrmTab_when_offline_and_a_save_or_status_change_still_arrives_changes_and_publishes_nothing()
    {
        var cut = Render<CrmTab>();
        cut.FindAll("tbody tr")[0].Click();
        cut.FindAll(".cell-input")[0].Input("Offline Rename");
        Monitor.SetOnline("CRM", online: false);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".tab-offline-banner")));

        // A click that was already in flight when the system went offline reaches the handler
        // even though the button is now disabled.
        await cut.InvokeAsync(() => cut.Find(".btn-save").TriggerEventAsync("onclick", new Microsoft.AspNetCore.Components.Web.MouseEventArgs()));
        await cut.InvokeAsync(() => cut.FindAll(".status-toggle")[1].TriggerEventAsync("onclick", new Microsoft.AspNetCore.Components.Web.MouseEventArgs()));

        Assert.Empty(SentBy("CRM"));
        Assert.Equal("Acme Corporation", Query<CrmDbContext, string>(db => db.Accounts.Single(a => a.AccountNumber == "CUST0001").Name));
        Assert.Equal(AccountStatusCode.Active, Query<CrmDbContext, AccountStatusCode>(db => db.Accounts.Single(a => a.AccountNumber == "CUST0002").StatusCode));
    }



    [Fact]
    public void ErpTab_when_the_ERP_is_offline_shows_a_banner_and_its_keys_save_and_publish_nothing()
    {
        Monitor.SetOnline("ERP", online: false);
        var cut = Render<ErpTab>();
        Assert.Contains("ERP OFFLINE", cut.Find(".tab-offline-banner").TextContent, StringComparison.Ordinal);

        cut.FindAll(".erp-roster-row")[0].Click();
        ByText(cut, ".erp-key", "[F3=DEACTIVATE]").Click();
        ByText(cut, ".erp-key", "[F1=EDIT]").Click();
        cut.FindAll(".erp-input")[0].Input("OFFLINE RENAME");
        ByText(cut, ".erp-key", "[F2=SAVE]").Click();
        cut.Find(".erp-roster-new").Click();
        cut.FindAll(".erp-input")[0].Input("Offline Co");
        ByText(cut, ".erp-key", "[F2=SAVE]").Click();

        Assert.Empty(SentBy("ERP"));
        var acme = Query<ErpDbContext, CustMast>(db => db.CustMast.Single(c => c.CustNum == "CUST0001"));
        Assert.Equal(("Acme Corporation", null), (acme.Name, acme.ClosedDate));
        Assert.Equal(5, Query<ErpDbContext, int>(db => db.CustMast.Count()));
    }



    [Fact]
    public async Task ECommerce_and_Portal_tabs_when_their_system_is_offline_disable_saving_and_publish_nothing()
    {
        Monitor.SetOnline("eCommerce", online: false);
        Monitor.SetOnline("Customer Portal", online: false);
        var shop = Render<ECommerceTab>();
        var portal = Render<CustomerPortalTab>();

        Assert.Contains("eCommerce is offline", shop.Find(".tab-offline-banner").TextContent, StringComparison.Ordinal);
        Assert.Contains("Customer Portal is offline", portal.Find(".tab-offline-banner").TextContent, StringComparison.Ordinal);
        shop.FindAll("tbody tr")[0].Click();
        portal.FindAll("tbody tr")[0].Click();
        Assert.True(shop.Find(".btn-save").HasAttribute("disabled"));
        Assert.True(portal.Find(".btn-save").HasAttribute("disabled"));

        await shop.InvokeAsync(() => shop.Find(".btn-save").TriggerEventAsync("onclick", new Microsoft.AspNetCore.Components.Web.MouseEventArgs()));
        await portal.InvokeAsync(() => portal.Find(".btn-save").TriggerEventAsync("onclick", new Microsoft.AspNetCore.Components.Web.MouseEventArgs()));

        Assert.Empty(SentBy("eCommerce"));
        Assert.Empty(SentBy("Customer Portal"));
    }
}
