using EsbDemo.Tests.Recovery;

namespace EsbDemo.Transport.Kafka.Tests.Integration;

/// <summary>The ERP crash and recovery on a real Kafka broker.</summary>
[Collection(KafkaCollection.Name)]
public sealed class KafkaErpCrashAndRecoverTests : ErpCrashAndRecoverScenario
{
    private readonly KafkaBroker _broker;



    public KafkaErpCrashAndRecoverTests(KafkaBroker broker)
        : base(timeout: TimeSpan.FromSeconds(90))
    {
        _broker = broker;
    }



    protected override IMessageTransport CreateTransport() => new KafkaMessageTransport(_broker.NewOptions());
}
