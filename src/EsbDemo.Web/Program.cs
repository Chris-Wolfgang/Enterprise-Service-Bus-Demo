using EsbDemo.Web.Components;
using EsbDemo.Web.Connectors;
using EsbDemo.Web.Data.Crm;
using EsbDemo.Web.Data.CustomerPortal;
using EsbDemo.Web.Data.DataWarehouse;
using EsbDemo.Web.Data.ECommerce;
using EsbDemo.Web.Data.Erp;
using EsbDemo.Web.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ConfigService>();
// The bus provider is chosen once, at startup: Bus:Provider, which the selector saves to
// bus-settings.json in the user's app-data folder for the next start.
var busSettings = await BusSettingsStore.LoadAsync(builder.Configuration, Console.Error).ConfigureAwait(false);
builder.Services.AddSingleton(busSettings);
builder.Services.AddSingleton(sp => BusProviders.Create(builder.Configuration.GetSection("Bus"), sp));
builder.Services.AddSingleton<MonitorService>();
builder.Services.AddSingleton<CrmConnector>();
builder.Services.AddSingleton<ErpConnector>();
builder.Services.AddSingleton<DataWarehouseConnector>();
builder.Services.AddSingleton<ECommerceConnector>();
builder.Services.AddSingleton<CustomerPortalConnector>();
builder.Services.AddSingleton<ErpRecoveryService>();

builder.Services.AddDbContextFactory<CrmDbContext>(o => o.UseInMemoryDatabase("CRM"));
builder.Services.AddDbContextFactory<ErpDbContext>(o => o.UseInMemoryDatabase("ERP"));
builder.Services.AddDbContextFactory<ECommerceDbContext>(o => o.UseInMemoryDatabase("ECommerce"));
builder.Services.AddDbContextFactory<CustomerPortalDbContext>(o => o.UseInMemoryDatabase("CustomerPortal"));
builder.Services.AddDbContextFactory<DataWarehouseDbContext>(o => o.UseInMemoryDatabase("DataWarehouse"));

var app = builder.Build();
// Lets a shutdown requested during startup cancel the startup work below.
var stopping = app.Lifetime.ApplicationStopping;

var configService = app.Services.GetRequiredService<ConfigService>();
try
{
    await configService.LoadAsync(stopping).ConfigureAwait(false);
}
catch (InvalidOperationException ex)
{
    // A missing or invalid config/apps.json or config/topics.json: say what is wrong, without a stack trace.
    await Console.Error.WriteLineAsync($"Configuration error: {ex.Message}").ConfigureAwait(false);
    return 1;
}

// Start the transport with every app's subscriptions before anything publishes.
await app.Services.GetRequiredService<MonitorService>().StartAsync(stopping).ConfigureAwait(false);

var scope = app.Services.CreateAsyncScope();
await using (scope.ConfigureAwait(false))
{
    await scope.ServiceProvider.GetRequiredService<CrmDbContext>().Database.EnsureCreatedAsync(stopping).ConfigureAwait(false);
    await scope.ServiceProvider.GetRequiredService<ErpDbContext>().Database.EnsureCreatedAsync(stopping).ConfigureAwait(false);
    await scope.ServiceProvider.GetRequiredService<ECommerceDbContext>().Database.EnsureCreatedAsync(stopping).ConfigureAwait(false);
    await scope.ServiceProvider.GetRequiredService<CustomerPortalDbContext>().Database.EnsureCreatedAsync(stopping).ConfigureAwait(false);
    await scope.ServiceProvider.GetRequiredService<DataWarehouseDbContext>().Database.EnsureCreatedAsync(stopping).ConfigureAwait(false);

    // Offer the seeded customers in the app panel's customer pickers. The ERP customer master is
    // the system of record for customer numbers.
    var monitor = app.Services.GetRequiredService<MonitorService>();
    var erpCustomers = await scope.ServiceProvider
        .GetRequiredService<ErpDbContext>()
        .CustMast
        .AsNoTracking()
        .ToListAsync(stopping)
        .ConfigureAwait(false);
    foreach (var cust in erpCustomers)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["CustomerId"] = cust.CustNum,
            ["Name"]       = cust.Name
        }
        .AddIfSet("Email", cust.Email)
        .AddIfSet("Phone", cust.Phone);
        monitor.TrackExistingAccount(cust.CustNum, fields);
    }
}

_ = app.Services.GetRequiredService<MonitorService>();
// Eagerly resolve connectors so they register their handlers with MonitorService at startup
_ = app.Services.GetRequiredService<CrmConnector>();
_ = app.Services.GetRequiredService<ErpConnector>();
_ = app.Services.GetRequiredService<DataWarehouseConnector>();
_ = app.Services.GetRequiredService<ECommerceConnector>();
_ = app.Services.GetRequiredService<CustomerPortalConnector>();

// Back up the ERP now and every Erp:SnapshotInterval, for the crash-and-recover demo.
await app.Services.GetRequiredService<ErpRecoveryService>().StartAsync().ConfigureAwait(false);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();
app.UseAntiforgery();
app.MapStaticAssets();
app
    .MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

await app.RunAsync().ConfigureAwait(false);
return 0;
