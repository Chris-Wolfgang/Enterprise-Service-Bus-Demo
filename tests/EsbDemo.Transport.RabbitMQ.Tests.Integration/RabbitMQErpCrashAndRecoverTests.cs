using EsbDemo.Tests.Recovery;

namespace EsbDemo.Transport.RabbitMQ.Tests.Integration;

/// <summary>The ERP crash and recovery on a real RabbitMQ broker.</summary>
[Collection(RabbitMQCollection.Name)]
public sealed class RabbitMQErpCrashAndRecoverTests : ErpCrashAndRecoverScenario
{
    private readonly RabbitMQBroker _broker;



    public RabbitMQErpCrashAndRecoverTests(RabbitMQBroker broker)
        : base(timeout: TimeSpan.FromSeconds(90))
    {
        _broker = broker;
    }



    protected override IMessageTransport CreateTransport() => new RabbitMQMessageTransport(_broker.NewOptions());
}
