using EsbDemo.Transport.Tests.Contract;

namespace EsbDemo.Transport.RabbitMQ.Tests.Integration;

/// <summary>Runs the transport contract against a real RabbitMQ broker.</summary>
[Collection(RabbitMQCollection.Name)]
public sealed class RabbitMQMessageTransportContractTests : MessageTransportContractTests
{
    private readonly RabbitMQBroker _broker;



    public RabbitMQMessageTransportContractTests(RabbitMQBroker broker)
        : base(deliveryTimeout: TimeSpan.FromSeconds(60), quietPeriod: TimeSpan.FromSeconds(2))
    {
        _broker = broker;
    }



    protected override Task<IMessageTransport> CreateTransportAsync() =>
        Task.FromResult<IMessageTransport>(new RabbitMQMessageTransport(_broker.NewOptions()));
}
