namespace EsbDemo.Transport;

/// <summary>
/// A message broker the bus publishes through: it routes each message to the apps that subscribe
/// to its topic, and holds an offline app's messages until the app consumes again.
/// </summary>
/// <remarks>
/// <para>
/// One transport is chosen at startup and used for the life of the process. The bus starts it once
/// with every app's subscriptions, then publishes envelopes and handles
/// <see cref="MessageReceived"/>.
/// </para>
/// <para>
/// Every subscribing app receives its own copy of a message, the publishing app included when it
/// subscribes to the topic; <see cref="MessageEnvelope.SourceApp"/> tells the receiver it is its
/// own. An app that does not subscribe to a topic never receives it. Messages for one app on one
/// topic arrive in the order they were published.
/// </para>
/// </remarks>
public interface IMessageTransport : IAsyncDisposable
{
    /// <summary>
    /// Raised once for each delivery of a message to a subscribing app.
    /// </summary>
    /// <remarks>
    /// A transport may raise it on the thread that published the message or on one of its own
    /// threads, so handlers must be thread-safe.
    /// </remarks>
    event EventHandler<MessageReceivedEventArgs>? MessageReceived;



    /// <summary>
    /// Gets the provider's name, such as <c>Kafka</c> or <c>RabbitMQ</c>.
    /// </summary>
    string Name { get; }



    /// <summary>
    /// Creates whatever the broker needs for <paramref name="subscriptions"/> and starts consuming
    /// for each subscribing app.
    /// </summary>
    /// <param name="subscriptions">The topics each app consumes.</param>
    /// <param name="cancellationToken">A token that cancels starting.</param>
    /// <returns>A task that completes once the transport can publish and deliver.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="subscriptions"/> is <see langword="null"/>.</exception>
    Task StartAsync(IReadOnlyCollection<TransportSubscription> subscriptions, CancellationToken cancellationToken);



    /// <summary>
    /// Sends one message to every app that subscribes to its topic.
    /// </summary>
    /// <param name="envelope">The message to send.</param>
    /// <param name="cancellationToken">A token that cancels sending.</param>
    /// <returns>A task that completes once the broker has accepted the message.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="envelope"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The transport is not started, or has been stopped.</exception>
    Task PublishAsync(MessageEnvelope envelope, CancellationToken cancellationToken);



    /// <summary>
    /// Takes an app offline: it stops consuming, and its messages wait in the broker.
    /// </summary>
    /// <param name="app">The app name, matched case-insensitively.</param>
    /// <param name="cancellationToken">A token that cancels the request.</param>
    /// <returns>A task that completes once the request is accepted.</returns>
    Task PauseAsync(string app, CancellationToken cancellationToken);



    /// <summary>
    /// Brings an app back online: it consumes again, starting with the messages that waited for it, in order.
    /// </summary>
    /// <param name="app">The app name, matched case-insensitively.</param>
    /// <param name="cancellationToken">A token that cancels the request.</param>
    /// <returns>A task that completes once the request is accepted.</returns>
    Task ResumeAsync(string app, CancellationToken cancellationToken);



    /// <summary>
    /// Counts the messages waiting in the broker for an app.
    /// </summary>
    /// <param name="app">The app name, matched case-insensitively.</param>
    /// <param name="cancellationToken">A token that cancels the query.</param>
    /// <returns>The number of messages the app has not consumed yet; 0 for an unknown app.</returns>
    Task<long> GetBacklogAsync(string app, CancellationToken cancellationToken);



    /// <summary>
    /// Delivers to <paramref name="app"/> again, in <see cref="MessageEnvelope.Sequence"/> order
    /// across all its topics, every message on its topics with a sequence of at least
    /// <paramref name="fromSequence"/> that was published before the call and is still retained.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each delivery has <see cref="MessageReceivedEventArgs.IsReplay"/> set. Replay works whether the
    /// app is paused or not. Afterwards every message published before the call counts as received by
    /// the app: none is delivered to it again when it resumes, its backlog is empty, and a message
    /// below <paramref name="fromSequence"/> that was still waiting for it is skipped.
    /// </para>
    /// <para>
    /// How far back a replay can reach is the broker's retention, which must cover the longest outage
    /// to recover from.
    /// </para>
    /// </remarks>
    /// <param name="app">The subscribing app to deliver to.</param>
    /// <param name="fromSequence">The sequence of the first message to deliver again.</param>
    /// <param name="cancellationToken">A token that cancels the replay.</param>
    /// <returns>The number of messages delivered again.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The transport is not started, or is stopped.</exception>
    Task<int> ReplayAsync(string app, long fromSequence, CancellationToken cancellationToken);



    /// <summary>
    /// Stops consuming and publishing. Messages not yet consumed stay in the broker.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels waiting for a clean stop.</param>
    /// <returns>A task that completes once no more messages will be delivered.</returns>
    Task StopAsync(CancellationToken cancellationToken);
}
