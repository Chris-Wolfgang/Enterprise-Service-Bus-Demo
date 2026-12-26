using EsbDemo.Transport;

namespace EsbDemo.Tests.InMemoryBus;

/// <summary>
/// An in-memory transport that needs no broker: it delivers each message on the publishing thread
/// and holds an offline app's messages in memory until the app is resumed.
/// </summary>
/// <remarks>
/// <para>
/// Delivery is synchronous: <see cref="PublishAsync"/> and <see cref="ResumeAsync"/> raise
/// <see cref="MessageReceived"/> for every delivery before they return, so the returned tasks are
/// already complete. The subscriptions are read at each publish, so a collection that reflects
/// later changes routes by them.
/// </para>
/// <para>
/// It is for tests that need a bus but no broker; the app itself runs only on real brokers. It passes
/// the same contract tests as they do.
/// </para>
/// </remarks>
public sealed class InMemoryMessageTransport : IMessageTransport
{
    private readonly Lock _gate = new();
    private readonly HashSet<string> _paused = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Queue<MessageEnvelope>> _waiting = new(StringComparer.OrdinalIgnoreCase);

    // Every message published, in publish order, so a replay can deliver them again.
    private readonly List<MessageEnvelope> _log = [];
    private IReadOnlyCollection<TransportSubscription>? _subscriptions;
    private bool _stopped;



    /// <summary>
    /// Initializes a new instance of the <see cref="InMemoryMessageTransport"/> class that delivers
    /// once <see cref="StartAsync"/> has been called.
    /// </summary>
    public InMemoryMessageTransport()
    {
    }



    /// <summary>
    /// Initializes a new instance of the <see cref="InMemoryMessageTransport"/> class that is already
    /// started with <paramref name="subscriptions"/>.
    /// </summary>
    /// <param name="subscriptions">The topics each app consumes, read at every publish.</param>
    /// <exception cref="ArgumentNullException"><paramref name="subscriptions"/> is <see langword="null"/>.</exception>
    public InMemoryMessageTransport(IReadOnlyCollection<TransportSubscription> subscriptions)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        _subscriptions = subscriptions;
    }



    /// <inheritdoc/>
    public event EventHandler<MessageReceivedEventArgs>? MessageReceived;



    /// <summary>
    /// Gets the provider name to report, so a test can stand this in for a real provider.
    /// </summary>
    public string Name { get; init; } = "InMemory";



    /// <inheritdoc/>
    public Task StartAsync(IReadOnlyCollection<TransportSubscription> subscriptions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            _subscriptions = subscriptions;
            _stopped = false;
        }

        return Task.CompletedTask;
    }



    /// <inheritdoc/>
    public Task PublishAsync(MessageEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        cancellationToken.ThrowIfCancellationRequested();

        var deliveries = new List<MessageReceivedEventArgs>();

        lock (_gate)
        {
            if (_subscriptions is null || _stopped)
                throw new InvalidOperationException($"The {Name} transport is not started.");

            _log.Add(CopyOf(envelope));

            foreach (var subscription in _subscriptions)
            {
                if (!subscription.Topics.Contains(envelope.Topic, StringComparer.Ordinal))
                    continue;

                var copy = CopyOf(envelope);

                if (_paused.Contains(subscription.App))
                    WaitingFor(subscription.App).Enqueue(copy);
                else
                    deliveries.Add(new MessageReceivedEventArgs(subscription.App, copy));
            }
        }

        Raise(deliveries);
        return Task.CompletedTask;
    }



    /// <inheritdoc/>
    public Task PauseAsync(string app, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(app);

        lock (_gate)
            _paused.Add(app);

        return Task.CompletedTask;
    }



    /// <inheritdoc/>
    public Task ResumeAsync(string app, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(app);

        var deliveries = new List<MessageReceivedEventArgs>();

        lock (_gate)
        {
            _paused.Remove(app);

            if (!_stopped && _waiting.TryGetValue(app, out var queue))
            {
                while (queue.TryDequeue(out var envelope))
                    deliveries.Add(new MessageReceivedEventArgs(app, envelope));
            }
        }

        Raise(deliveries);
        return Task.CompletedTask;
    }



    /// <inheritdoc/>
    public Task<long> GetBacklogAsync(string app, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(app);

        lock (_gate)
            return Task.FromResult(_waiting.TryGetValue(app, out var queue) ? queue.Count : 0L);
    }



    /// <inheritdoc/>
    public Task<int> ReplayAsync(string app, long fromSequence, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(app);
        cancellationToken.ThrowIfCancellationRequested();

        List<MessageReceivedEventArgs> deliveries;

        lock (_gate)
        {
            if (_subscriptions is null || _stopped)
                throw new InvalidOperationException($"The {Name} transport is not started.");

            var topics = _subscriptions
                .Where(s => string.Equals(s.App, app, StringComparison.OrdinalIgnoreCase))
                .SelectMany(s => s.Topics)
                .ToHashSet(StringComparer.Ordinal);

            deliveries = _log
                .Where(e => e.Sequence >= fromSequence && topics.Contains(e.Topic))
                .OrderBy(e => e.Sequence)
                .Select(e => new MessageReceivedEventArgs(app, CopyOf(e), isReplay: true))
                .ToList();

            // Everything published before the replay now counts as received, as a broker moves the
            // app's position past it: nothing replayed waits for the app to resume as well.
            if (_waiting.TryGetValue(app, out var queue))
                queue.Clear();
        }

        Raise(deliveries);
        return Task.FromResult(deliveries.Count);
    }



    /// <inheritdoc/>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
            _stopped = true;

        return Task.CompletedTask;
    }



    /// <inheritdoc/>
    public ValueTask DisposeAsync() => new(StopAsync(CancellationToken.None));



    private Queue<MessageEnvelope> WaitingFor(string app)
    {
        if (!_waiting.TryGetValue(app, out var queue))
        {
            queue = new Queue<MessageEnvelope>();
            _waiting[app] = queue;
        }

        return queue;
    }



    // Raised after the lock is released, so a handler that calls back into the transport cannot deadlock it.
    private void Raise(List<MessageReceivedEventArgs> deliveries)
    {
        foreach (var delivery in deliveries)
            MessageReceived?.Invoke(this, delivery);
    }



    private static MessageEnvelope CopyOf(MessageEnvelope envelope) =>
        envelope with { Fields = new Dictionary<string, string>(envelope.Fields, StringComparer.Ordinal) };
}
