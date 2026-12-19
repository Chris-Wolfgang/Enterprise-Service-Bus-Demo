using EsbDemo.Transport.Mock;
using EsbDemo.Transport.Tests.Contract;

namespace EsbDemo.Transport.Tests.Unit;

/// <summary>Runs the transport contract against the Mock.</summary>
public sealed class MockMessageTransportContractTests : MessageTransportContractTests
{
    // The Mock delivers before PublishAsync returns, so there is nothing to wait for.
    public MockMessageTransportContractTests()
        : base(deliveryTimeout: TimeSpan.FromSeconds(5), quietPeriod: TimeSpan.Zero)
    {
    }



    protected override Task<IMessageTransport> CreateTransportAsync() =>
        Task.FromResult<IMessageTransport>(new MockMessageTransport());
}
