namespace EsbDemo.Transport;

/// <summary>
/// One message on the bus, as a transport carries it from the publishing app to each subscriber.
/// </summary>
/// <remarks>
/// <see cref="Sequence"/> is stamped by the bus when the message is published and increases with
/// every message across all topics, so a replay can deliver messages from several topics in the
/// order they were first published.
/// </remarks>
public sealed record MessageEnvelope
{
    /// <summary>
    /// Gets the bus-wide sequence number, which increases with every published message.
    /// </summary>
    public required long Sequence { get; init; }



    /// <summary>
    /// Gets the topic the message was published to, such as <c>account.create</c>.
    /// </summary>
    public required string Topic { get; init; }



    /// <summary>
    /// Gets the name of the app that published the message.
    /// </summary>
    public required string SourceApp { get; init; }



    /// <summary>
    /// Gets the correlation ID that links a request to its replies, or <see langword="null"/> if it has none.
    /// </summary>
    public string? CorrelationId { get; init; }



    /// <summary>
    /// Gets the payload, keyed by field name. Each subscriber receives its own copy.
    /// </summary>
    public required IReadOnlyDictionary<string, string> Fields { get; init; }



    /// <summary>
    /// Gets when the message was published, in UTC.
    /// </summary>
    public DateTimeOffset Timestamp { get; init; }



    /// <summary>
    /// Gets a value indicating whether a person triggered the message, rather than an app replying to one.
    /// </summary>
    public bool IsUserInitiated { get; init; }
}
