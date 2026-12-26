using EsbDemo.Tests.InMemoryBus;
using EsbDemo.Transport.Tests.Contract;

namespace EsbDemo.Transport.Tests.Unit;

/// <summary>Runs the transport contract against the in-memory transport the other tests use.</summary>
public sealed class InMemoryMessageTransportContractTests : MessageTransportContractTests
{
    // It delivers before PublishAsync returns, so there is nothing to wait for.
    public InMemoryMessageTransportContractTests()
        : base(deliveryTimeout: TimeSpan.FromSeconds(5), quietPeriod: TimeSpan.Zero)
    {
    }



    protected override Task<IMessageTransport> CreateTransportAsync() =>
        Task.FromResult<IMessageTransport>(new InMemoryMessageTransport());
}
