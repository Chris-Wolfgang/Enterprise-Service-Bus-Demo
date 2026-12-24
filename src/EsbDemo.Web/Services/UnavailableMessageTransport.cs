using EsbDemo.Transport;

namespace EsbDemo.Web.Services;

/// <summary>
/// Stands in for a provider the app cannot use: starting it fails with the reason, so the bus shows
/// the unavailable-bus banner and the user can choose another provider.
/// </summary>
internal sealed class UnavailableMessageTransport : IMessageTransport
{
    private readonly string _reason;



    public UnavailableMessageTransport(string name, string reason)
    {
        Name = name;
        _reason = reason;
    }



    // Never raised: nothing is ever delivered.
    public event EventHandler<MessageReceivedEventArgs>? MessageReceived
    {
        add { /* Nothing is delivered, so the handler is not kept. */ }
        remove { /* No handler was kept, so there is nothing to remove. */ }
    }



    public string Name { get; }



    public Task StartAsync(IReadOnlyCollection<TransportSubscription> subscriptions, CancellationToken cancellationToken) =>
        Task.FromException(new InvalidOperationException(_reason));



    public Task PublishAsync(MessageEnvelope envelope, CancellationToken cancellationToken) =>
        Task.FromException(new InvalidOperationException(_reason));



    public Task PauseAsync(string app, CancellationToken cancellationToken) => Task.CompletedTask;



    public Task ResumeAsync(string app, CancellationToken cancellationToken) => Task.CompletedTask;



    public Task<long> GetBacklogAsync(string app, CancellationToken cancellationToken) => Task.FromResult(0L);



    public Task<int> ReplayAsync(string app, long fromSequence, CancellationToken cancellationToken) =>
        Task.FromException<int>(new InvalidOperationException(_reason));



    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;



    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
