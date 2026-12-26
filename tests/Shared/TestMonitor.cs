using EsbDemo.Tests.InMemoryBus;
using EsbDemo.Web.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EsbDemo.Tests.Shared;

internal static class TestMonitor
{
    /// <summary>
    /// Creates a bus that publishes through an in-memory transport named as the Kafka provider, already
    /// started with the subscriptions in <paramref name="config"/>.
    /// </summary>
    public static MonitorService Create(ConfigService config, TimeProvider timeProvider, ILogger<MonitorService>? logger = null) =>
        new
        (
            config,
            new InMemoryMessageTransport(new ConfigSubscriptions(config)) { Name = BusProviders.Kafka },
            timeProvider,
            logger ?? NullLogger<MonitorService>.Instance
        );
}
