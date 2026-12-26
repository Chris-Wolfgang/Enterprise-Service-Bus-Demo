using System.Net;
using EsbDemo.Tests.InMemoryBus;
using EsbDemo.Transport;
using EsbDemo.Web.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;

namespace EsbDemo.Web.Tests.Unit;

/// <summary>Runs the real Program.cs startup and request pipeline in memory.</summary>
public sealed class ProgramTests
{
    // The app with the in-memory bus in place of the broker its settings name, so no broker is needed.
    private static WebApplicationFactory<Program> CreateHost(string environment = "Development") =>
        new WebApplicationFactory<Program>()
            .WithWebHostBuilder
            (
                b => b
                    .UseEnvironment(environment)
                    .UseSetting(BusSettingsStore.PathKey, Path.Combine(Path.GetTempPath(), "esb-no-such-file.json"))
                    .ConfigureTestServices(s => s.AddSingleton<IMessageTransport>(new InMemoryMessageTransport()))
            );



    [Fact]
    public async Task Host_when_in_development_serves_the_prerendered_home_page()
    {
        await using var factory = CreateHost();
        using var client = factory.CreateClient();

        var response = await client.GetAsync(new Uri("/", UriKind.Relative));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<title>ESB Demo</title>", html, StringComparison.Ordinal);
        Assert.Contains("Create Customer", html, StringComparison.Ordinal);
        Assert.Contains("No messages yet", html, StringComparison.Ordinal);
    }



    [Fact]
    public async Task Host_when_started_offers_the_seeded_customers_to_the_app_panel()
    {
        await using var factory = CreateHost();
        using var client = factory.CreateClient();

        var known = factory.Services.GetRequiredService<EsbDemo.Web.Services.MonitorService>().GetAccounts();

        Assert.Equal
        (
            new[] { "CUST0001", "CUST0002", "CUST0003", "CUST0004", "CUST0005" },
            known.Select(a => a.CustomerId)
        );
        Assert.Equal("Acme Corporation", known[0].Fields["Name"]);
        Assert.Equal("contact@acme.com", known[0].Fields["Email"]);
    }



    [Fact]
    public async Task Host_when_the_route_is_unknown_renders_the_not_found_page()
    {
        await using var factory = CreateHost();
        using var client = factory.CreateClient();

        var response = await client.GetAsync(new Uri("/no-such-page", UriKind.Relative));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("Sorry, the content you are looking for does not exist.", html, StringComparison.Ordinal);
    }



    [Fact]
    public async Task Host_when_in_production_serves_the_home_page_and_the_error_page()
    {
        await using var factory = CreateHost("Production");
        using var client = factory.CreateClient();

        var home = await client.GetAsync(new Uri("/", UriKind.Relative));
        var error = await client.GetAsync(new Uri("/Error", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
        Assert.Contains("An error occurred while processing your request.", await error.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }



    [Fact]
    public async Task Host_when_the_config_files_are_missing_prints_which_file_and_stops_before_serving()
    {
        var root = Path.Combine(Path.GetTempPath(), "esb-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var originalError = Console.Error;
        using var error = new StringWriter();
        Console.SetError(error);
        try
        {
            await using var factory = new WebApplicationFactory<Program>()
                .WithWebHostBuilder(b => b.UseContentRoot(root));

            Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
            Assert.Contains
            (
                "Configuration error: Config file not found: " + Path.Combine(root, "config", "apps.json"),
                error.ToString(),
                StringComparison.Ordinal
            );
        }
        finally
        {
            Console.SetError(originalError);
            Directory.Delete(root, recursive: true);
        }
    }
}
