using Testcontainers.Kafka;

namespace EsbDemo.Transport.Kafka.Tests.Integration;

/// <summary>
/// One single-node KRaft Kafka broker in Docker, shared by every test in the assembly. Each test
/// gets its own topic and consumer-group prefix, so tests never see each other's messages.
/// </summary>
public sealed class KafkaBroker : IAsyncLifetime
{
    private readonly KafkaContainer _container = new KafkaBuilder("confluentinc/cp-kafka:7.9.2")
        .WithKRaft()
        .Build();



    public string BootstrapServers => _container.GetBootstrapAddress();



    public Task InitializeAsync() => _container.StartAsync();



    public Task DisposeAsync() => _container.DisposeAsync().AsTask();



    /// <summary>Options for a transport that uses its own topics and consumer groups.</summary>
    public KafkaTransportOptions NewOptions()
    {
        var prefix = "t" + Guid.NewGuid().ToString("N")[..12] + ".";
        var options = new KafkaTransportOptions
        {
            BootstrapServers = BootstrapServers,
            TopicPrefix = prefix,
            ConsumerGroupPrefix = prefix,
            StartupTimeout = TimeSpan.FromSeconds(30)
        };
        options.Settings["client.id"] = "esbdemo-tests";
        return options;
    }
}



[CollectionDefinition(Name)]
public sealed class KafkaCollection : ICollectionFixture<KafkaBroker>
{
    public const string Name = "Kafka broker";
}
