using EsbDemo.Transport;
using EsbDemo.Transport.Kafka;
using EsbDemo.Transport.Mock;
using EsbDemo.Transport.RabbitMQ;

namespace EsbDemo.Web.Services;

/// <summary>
/// The bus providers the demo offers, and the transport for the one chosen at startup.
/// </summary>
public static class BusProviders
{
    /// <summary>The in-memory provider, the default.</summary>
    public const string Mock = "Mock";



    /// <summary>Apache Kafka.</summary>
    public const string Kafka = "Kafka";



    /// <summary>RabbitMQ Streams.</summary>
    public const string RabbitMQ = "RabbitMQ";



    /// <summary>
    /// Gets every provider the bus selector offers, with the label it shows, in display order.
    /// </summary>
    public static IReadOnlyList<(string Name, string Label)> All { get; } =
    [
        (Mock, "Mock In-Memory"),
        (Kafka, "Apache Kafka"),
        (RabbitMQ, "RabbitMQ Streams")
    ];



    /// <summary>
    /// Returns the label the selector shows for <paramref name="provider"/>, or the name itself for an unknown one.
    /// </summary>
    /// <param name="provider">The provider name, matched case-insensitively.</param>
    /// <returns>The provider's label.</returns>
    public static string LabelOf(string provider) =>
        All.FirstOrDefault(p => string.Equals(p.Name, provider, StringComparison.OrdinalIgnoreCase)).Label ?? provider;



    /// <summary>
    /// Creates the transport for the provider named by <c>Bus:Provider</c> (<see cref="Mock"/> when it is not set).
    /// </summary>
    /// <remarks>
    /// An unknown name gets a transport that fails to start with a message saying so, so the app
    /// starts with the unavailable-bus banner. Each broker's settings come from its own subsection:
    /// <c>Kafka</c>, bound to <see cref="KafkaTransportOptions"/>, and <c>RabbitMQ</c>, bound to
    /// <see cref="RabbitMQTransportOptions"/>.
    /// </remarks>
    /// <param name="bus">The <c>Bus</c> configuration section.</param>
    /// <param name="services">The app's services, for loggers.</param>
    /// <returns>The transport, not started.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="bus"/> or <paramref name="services"/> is <see langword="null"/>.</exception>
    public static IMessageTransport Create(IConfiguration bus, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(services);

        var provider = bus["Provider"];
        if (string.IsNullOrWhiteSpace(provider))
            provider = Mock;

        if (string.Equals(provider, Mock, StringComparison.OrdinalIgnoreCase))
            return new MockMessageTransport();

        if (string.Equals(provider, Kafka, StringComparison.OrdinalIgnoreCase))
        {
            var options = new KafkaTransportOptions();
            bus.GetSection("Kafka").Bind(options);
            return new KafkaMessageTransport(options, services.GetService<ILogger<KafkaMessageTransport>>());
        }

        if (string.Equals(provider, RabbitMQ, StringComparison.OrdinalIgnoreCase))
        {
            var options = new RabbitMQTransportOptions();
            bus.GetSection("RabbitMQ").Bind(options);
            return new RabbitMQMessageTransport(options, services.GetService<ILogger<RabbitMQMessageTransport>>());
        }

        return new UnavailableMessageTransport(provider, $"'{provider}' is not a bus provider. Choose Mock, Kafka or RabbitMQ.");
    }
}
