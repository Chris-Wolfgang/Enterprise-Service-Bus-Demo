using System.Text;
using DotNet.Testcontainers.Builders;
using Testcontainers.RabbitMq;

namespace EsbDemo.Transport.RabbitMQ.Tests.Integration;

/// <summary>
/// One RabbitMQ broker with the stream plugin in Docker, shared by every test in the assembly. Each
/// test gets its own stream prefix, so tests never see each other's messages.
/// </summary>
public sealed class RabbitMQBroker : IAsyncLifetime
{
    private const int StreamPort = 5552;



    private readonly RabbitMqContainer _container = new RabbitMqBuilder("rabbitmq:4.4.2")
        .WithUsername("esbdemo")
        .WithPassword("esbdemo-tests")
        .WithResourceMapping(Encoding.ASCII.GetBytes("[rabbitmq_stream]."), FilePath.Of("/etc/rabbitmq/enabled_plugins"))
        .WithPortBinding(StreamPort, assignRandomHostPort: true)
        .Build();



    public Task InitializeAsync() => _container.StartAsync();



    public Task DisposeAsync() => _container.DisposeAsync().AsTask();



    /// <summary>Stops the broker, as if it had failed.</summary>
    public Task StopAsync() => _container.StopAsync();



    /// <summary>Options for a transport that uses its own streams.</summary>
    public RabbitMQTransportOptions NewOptions() =>
        new()
        {
            Host = _container.Hostname,
            Port = _container.GetMappedPublicPort(StreamPort),
            UserName = "esbdemo",
            Password = "esbdemo-tests",
            StreamPrefix = "t" + Guid.NewGuid().ToString("N")[..12] + ".",
            Timeout = TimeSpan.FromSeconds(30)
        };
}



[CollectionDefinition(Name)]
public sealed class RabbitMQCollection : ICollectionFixture<RabbitMQBroker>
{
    public const string Name = "RabbitMQ broker";
}
