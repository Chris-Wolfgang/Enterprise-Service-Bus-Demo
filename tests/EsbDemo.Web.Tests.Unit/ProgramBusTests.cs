using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace EsbDemo.Web.Tests.Unit;

/// <summary>Runs the real Program.cs startup with a bus provider chosen in bus-settings.json.</summary>
public sealed class ProgramBusTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "esb-bus-" + Guid.NewGuid().ToString("N"));



    public void Dispose() => Directory.Delete(_folder, recursive: true);



    [Fact]
    public async Task A_saved_provider_that_cannot_start_still_serves_the_page_with_the_banner_and_the_choice()
    {
        var path = Path.Combine(_folder, "bus-settings.json");
        Directory.CreateDirectory(_folder);
        await File.WriteAllTextAsync(path, """{ "Bus": { "Provider": "Carrier Pigeon" } }""");
        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b => b.UseSetting(EsbDemo.Web.Services.BusSettingsStore.PathKey, path));
        using var client = factory.CreateClient();

        var response = await client.GetAsync(new Uri("/", UriKind.Relative));
        var html = await response.Content.ReadAsStringAsync();

        var monitor = factory.Services.GetRequiredService<EsbDemo.Web.Services.MonitorService>();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(("Carrier Pigeon", false), (monitor.SelectedBus, monitor.IsBusAvailable));
        Assert.Contains("The Carrier Pigeon bus is unavailable: 'Carrier Pigeon' is not a bus provider. Choose Mock, Kafka or RabbitMQ.", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
    }
}
