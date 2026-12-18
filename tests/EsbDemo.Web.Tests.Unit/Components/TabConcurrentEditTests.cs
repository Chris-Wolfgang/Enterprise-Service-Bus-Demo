using Bunit;
using EsbDemo.Web.Components.Pages.Tabs;
using EsbDemo.Web.Data.Crm;
using EsbDemo.Web.Data.CustomerPortal;
using EsbDemo.Web.Data.ECommerce;
using EsbDemo.Web.Data.Erp;

namespace EsbDemo.Web.Tests.Unit.Components;

/// <summary>
/// Two browser sessions share the singleton databases and connectors, and a tab's own save raises no
/// reload in the other session's copy of that tab. These tests render the same tab twice: the first
/// session saves a change, then the second session saves from the list it loaded before that change.
/// </summary>
public sealed class TabConcurrentEditTests : ComponentTestBase
{
    [Fact]
    public void A_second_CRM_session_toggling_the_status_keeps_the_first_sessions_rename()
    {
        var first = Render<CrmTab>();
        var second = Render<CrmTab>();

        first.FindAll("tbody tr")[0].Click();
        first.FindAll(".cell-input")[0].Input("Acme Renamed");
        first.Find(".btn-save").Click();

        second.FindAll(".status-toggle")[0].Click();

        var saved = Query<CrmDbContext, CrmAccount>(db => db.Accounts.Single(a => a.AccountNumber == "CUST0001"));
        Assert.Equal(("Acme Renamed", AccountStatusCode.Inactive), (saved.Name, saved.StatusCode));
    }



    [Fact]
    public void A_second_CRM_session_editing_only_the_phone_keeps_the_first_sessions_rename()
    {
        var first = Render<CrmTab>();
        var second = Render<CrmTab>();

        first.FindAll("tbody tr")[0].Click();
        first.FindAll(".cell-input")[0].Input("Acme Renamed");
        first.Find(".btn-save").Click();

        second.FindAll("tbody tr")[0].Click();
        second.FindAll(".cell-input")[2].Input("555-0199");
        second.Find(".btn-save").Click();

        var saved = Query<CrmDbContext, CrmAccount>(db => db.Accounts.Single(a => a.AccountNumber == "CUST0001"));
        Assert.Equal(("Acme Renamed", "555-0199"), (saved.Name, saved.Telephone1));
        Assert.Contains("Acme Renamed", second.Markup, StringComparison.Ordinal);
    }



    [Fact]
    public void A_second_ERP_session_closing_the_account_keeps_the_first_sessions_rename()
    {
        var first = Render<ErpTab>();
        var second = Render<ErpTab>();

        first.FindAll(".erp-roster-row")[0].Click();
        ByText(first, ".erp-key", "[F1=EDIT]").Click();
        first.FindAll(".erp-input")[0].Input("ACME RENAMED");
        ByText(first, ".erp-key", "[F2=SAVE]").Click();

        second.FindAll(".erp-roster-row")[0].Click();
        ByText(second, ".erp-key", "[F3=DEACTIVATE]").Click();

        var saved = Query<ErpDbContext, CustMast>(db => db.CustMast.Single(c => c.CustNum == "CUST0001"));
        Assert.Equal(("ACME RENAMED", true), (saved.Name, saved.ClosedDate.HasValue));
    }



    [Fact]
    public void A_second_ERP_session_editing_only_the_phone_keeps_the_first_sessions_rename()
    {
        var first = Render<ErpTab>();
        var second = Render<ErpTab>();

        first.FindAll(".erp-roster-row")[0].Click();
        ByText(first, ".erp-key", "[F1=EDIT]").Click();
        first.FindAll(".erp-input")[0].Input("ACME RENAMED");
        ByText(first, ".erp-key", "[F2=SAVE]").Click();

        second.FindAll(".erp-roster-row")[0].Click();
        ByText(second, ".erp-key", "[F1=EDIT]").Click();
        second.FindAll(".erp-input")[2].Input("555-2299");
        ByText(second, ".erp-key", "[F2=SAVE]").Click();

        var saved = Query<ErpDbContext, CustMast>(db => db.CustMast.Single(c => c.CustNum == "CUST0001"));
        Assert.Equal(("ACME RENAMED", "555-2299"), (saved.Name, saved.Phone));
    }



    [Fact]
    public void A_second_eCommerce_session_editing_only_the_email_keeps_the_first_sessions_rename()
    {
        var first = Render<ECommerceTab>();
        var second = Render<ECommerceTab>();

        first.FindAll("tbody tr")[0].Click();
        first.FindAll(".cell-input")[0].Input("Acme Shop");
        first.Find(".btn-save").Click();

        second.FindAll("tbody tr")[0].Click();
        second.FindAll(".cell-input")[1].Input("shop@acme.com");
        second.Find(".btn-save").Click();

        var saved = Query<ECommerceDbContext, ECommerceCustomer>(db => db.Customers.Single(c => c.CustNum == "CUST0001"));
        Assert.Equal(("Acme Shop", "shop@acme.com"), (saved.Name, saved.Email));
    }



    [Fact]
    public void A_second_Portal_session_editing_only_the_phone_keeps_the_first_sessions_rename()
    {
        var first = Render<CustomerPortalTab>();
        var second = Render<CustomerPortalTab>();

        first.FindAll("tbody tr")[0].Click();
        first.FindAll(".cell-input")[0].Input("Acme Portal");
        first.Find(".btn-save").Click();

        second.FindAll("tbody tr")[0].Click();
        second.FindAll(".cell-input")[2].Input("555-7799");
        second.Find(".btn-save").Click();

        var saved = Query<CustomerPortalDbContext, PortalCustomer>(db => db.Customers.Single(c => c.CustNum == "CUST0001"));
        Assert.Equal(("Acme Portal", "555-7799"), (saved.Name, saved.Phone));
    }
}
