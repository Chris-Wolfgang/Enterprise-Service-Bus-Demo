using System.Reflection;
using Bunit;
using EsbDemo.Web.Components.Pages.Tabs;
using EsbDemo.Web.Connectors;
using EsbDemo.Web.Data.Crm;
using EsbDemo.Web.Data.CustomerPortal;
using EsbDemo.Web.Data.DataWarehouse;
using EsbDemo.Web.Data.ECommerce;
using EsbDemo.Web.Data.Erp;
using EsbDemo.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;

namespace EsbDemo.Web.Tests.Unit.Components;

/// <summary>
/// Renders the tabs against database factories whose async context creation waits on a gate, as a
/// database provider with real I/O would, so a tab can be disposed while it is still loading.
/// </summary>
public sealed class TabDisposalTests : BunitContext, IAsyncLifetime
{
    private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly List<ServiceProvider> _databases = [];



    public async Task InitializeAsync()
    {
        var time = new FakeTimeProvider();
        var monitor = new MonitorService(await ShippedConfig.LoadAsync(), time);
        var suffix = Guid.NewGuid().ToString("N");

        Services.AddSingleton<TimeProvider>(time);
        Services.AddSingleton(monitor);
        Services.AddSingleton(Gated<CrmDbContext>("CRM-" + suffix));
        Services.AddSingleton(Gated<ErpDbContext>("ERP-" + suffix));
        Services.AddSingleton(Gated<ECommerceDbContext>("ECommerce-" + suffix));
        Services.AddSingleton(Gated<CustomerPortalDbContext>("Portal-" + suffix));
        Services.AddSingleton(Gated<DataWarehouseDbContext>("DW-" + suffix));
        Services.AddSingleton<CrmConnector>();
        Services.AddSingleton<ErpConnector>();
        Services.AddSingleton<ECommerceConnector>();
        Services.AddSingleton<CustomerPortalConnector>();
        Services.AddSingleton<DataWarehouseConnector>();
    }



    async Task IAsyncLifetime.DisposeAsync()
    {
        foreach (var database in _databases)
            await database.DisposeAsync();
    }



    [Fact]
    public Task A_CRM_tab_disposed_while_it_loads_leaves_no_handler_on_its_connector() =>
        AssertNoHandlerLeftAsync<CrmTab, CrmConnector>();



    [Fact]
    public Task An_ERP_tab_disposed_while_it_loads_leaves_no_handler_on_its_connector() =>
        AssertNoHandlerLeftAsync<ErpTab, ErpConnector>();



    [Fact]
    public Task An_eCommerce_tab_disposed_while_it_loads_leaves_no_handler_on_its_connector() =>
        AssertNoHandlerLeftAsync<ECommerceTab, ECommerceConnector>();



    [Fact]
    public Task A_Customer_Portal_tab_disposed_while_it_loads_leaves_no_handler_on_its_connector() =>
        AssertNoHandlerLeftAsync<CustomerPortalTab, CustomerPortalConnector>();



    [Fact]
    public Task A_Data_Warehouse_tab_disposed_while_it_loads_leaves_no_handler_on_its_connector() =>
        AssertNoHandlerLeftAsync<DataWarehouseTab, DataWarehouseConnector>();



    private async Task AssertNoHandlerLeftAsync<TTab, TConnector>()
        where TTab : IComponent
        where TConnector : class
    {
        var connector = Services.GetRequiredService<TConnector>();
        Render<TTab>();

        await DisposeComponentsAsync();
        _gate.SetResult();

        // Let the tab finish OnInitializedAsync: its continuation runs on the renderer's dispatcher,
        // queued ahead of these no-op calls.
        for (var i = 0; i < 5; i++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20));
            await Renderer.Dispatcher.InvokeAsync(() => { });
        }

        Assert.Null(DataChangedHandlers(connector));
    }



    // The connectors expose DataChanged as a field-like event, so its backing field holds the
    // subscribers; the test has no other way to see whether a disposed tab is still subscribed.
    private static Delegate? DataChangedHandlers(object connector) =>
        (Delegate?)connector
            .GetType()
            .GetField("DataChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(connector);



    private IDbContextFactory<TContext> Gated<TContext>(string databaseName)
        where TContext : DbContext
    {
        var database = new ServiceCollection()
            .AddDbContextFactory<TContext>(o => o.UseInMemoryDatabase(databaseName))
            .BuildServiceProvider();
        _databases.Add(database);

        return new GatedDbContextFactory<TContext>(database.GetRequiredService<IDbContextFactory<TContext>>(), _gate.Task);
    }



    private sealed class GatedDbContextFactory<TContext>(IDbContextFactory<TContext> inner, Task gate) : IDbContextFactory<TContext>
        where TContext : DbContext
    {
        public TContext CreateDbContext() => inner.CreateDbContext();



        public async Task<TContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            await gate.WaitAsync(cancellationToken);
            return CreateDbContext();
        }
    }
}
