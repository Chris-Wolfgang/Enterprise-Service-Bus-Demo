namespace EsbDemo.Transport;

/// <summary>
/// Carries one delivery of a message to one subscribing app.
/// </summary>
public sealed class MessageReceivedEventArgs : EventArgs
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MessageReceivedEventArgs"/> class.
    /// </summary>
    /// <param name="app">The subscribing app the message is delivered to.</param>
    /// <param name="envelope">The delivered message; its fields are this delivery's own copy.</param>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> or <paramref name="envelope"/> is <see langword="null"/>.</exception>
    public MessageReceivedEventArgs(string app, MessageEnvelope envelope)
        : this(app, envelope, isReplay: false)
    {
    }



    /// <summary>
    /// Initializes a new instance of the <see cref="MessageReceivedEventArgs"/> class.
    /// </summary>
    /// <param name="app">The subscribing app the message is delivered to.</param>
    /// <param name="envelope">The delivered message; its fields are this delivery's own copy.</param>
    /// <param name="isReplay">Whether the delivery comes from <see cref="IMessageTransport.ReplayAsync"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> or <paramref name="envelope"/> is <see langword="null"/>.</exception>
    public MessageReceivedEventArgs(string app, MessageEnvelope envelope, bool isReplay)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(envelope);
        App = app;
        Envelope = envelope;
        IsReplay = isReplay;
    }



    /// <summary>
    /// Gets the subscribing app the message is delivered to.
    /// </summary>
    public string App { get; }



    /// <summary>
    /// Gets the delivered message.
    /// </summary>
    public MessageEnvelope Envelope { get; }



    /// <summary>
    /// Gets a value indicating whether the message is delivered again by
    /// <see cref="IMessageTransport.ReplayAsync"/> rather than as it was published.
    /// </summary>
    public bool IsReplay { get; }
}
