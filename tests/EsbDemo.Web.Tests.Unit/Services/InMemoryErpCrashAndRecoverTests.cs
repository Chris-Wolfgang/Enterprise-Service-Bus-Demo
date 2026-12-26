using EsbDemo.Tests.InMemoryBus;
using EsbDemo.Tests.Recovery;
using EsbDemo.Transport;

namespace EsbDemo.Web.Tests.Unit.Services;

/// <summary>The ERP crash and recovery on the in-memory bus.</summary>
public sealed class InMemoryErpCrashAndRecoverTests : ErpCrashAndRecoverScenario
{
    public InMemoryErpCrashAndRecoverTests()
        : base(timeout: TimeSpan.FromSeconds(10))
    {
    }



    protected override IMessageTransport CreateTransport() => new InMemoryMessageTransport();
}
