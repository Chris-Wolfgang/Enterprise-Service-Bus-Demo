using EsbDemo.Transport.Tests.Contract;

namespace EsbDemo.Transport.Kafka.Tests.Integration;

/// <summary>Runs the transport contract against a real Kafka broker.</summary>
[Collection(KafkaCollection.Name)]
public sealed class KafkaMessageTransportContractTests : MessageTransportContractTests
{
    private readonly KafkaBroker _broker;



    public KafkaMessageTransportContractTests(KafkaBroker broker)
        : base(deliveryTimeout: TimeSpan.FromSeconds(60), quietPeriod: TimeSpan.FromSeconds(2))
    {
        _broker = broker;
    }



    protected override Task<IMessageTransport> CreateTransportAsync() =>
        Task.FromResult<IMessageTransport>(new KafkaMessageTransport(_broker.NewOptions()));
}
