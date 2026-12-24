using EsbDemo.Tests.Recovery;
using EsbDemo.Transport;
using EsbDemo.Transport.Mock;

namespace EsbDemo.Web.Tests.Unit.Services;

/// <summary>The ERP crash and recovery on the in-memory bus.</summary>
public sealed class MockErpCrashAndRecoverTests : ErpCrashAndRecoverScenario
{
    public MockErpCrashAndRecoverTests()
        : base(timeout: TimeSpan.FromSeconds(10))
    {
    }



    protected override IMessageTransport CreateTransport() => new MockMessageTransport();
}
