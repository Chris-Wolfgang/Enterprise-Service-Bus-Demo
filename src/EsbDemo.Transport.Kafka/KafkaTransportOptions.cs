namespace EsbDemo.Transport.Kafka;

/// <summary>
/// Settings for the Kafka transport, bound from the <c>Bus:Kafka</c> configuration section.
/// </summary>
public sealed class KafkaTransportOptions
{
    /// <summary>
    /// Gets or sets the brokers to connect to, as a comma-separated <c>host:port</c> list. Defaults to <c>127.0.0.1:9092</c>.
    /// </summary>
    /// <remarks>
    /// The default is not <c>localhost</c>: where that resolves to IPv6 first, as on Windows, the
    /// client spends the start timeout on <c>::1</c>, which a broker published on 127.0.0.1 never answers.
    /// </remarks>
    public string BootstrapServers { get; set; } = "127.0.0.1:9092";



    /// <summary>
    /// Gets or sets the prefix of every broker topic: bus topic <c>account.create</c> is broker topic
    /// <c>esbdemo.account.create</c> by default.
    /// </summary>
    public string TopicPrefix { get; set; } = "esbdemo.";



    /// <summary>
    /// Gets or sets the prefix of each app's consumer group: the CRM consumes as group <c>esbdemo.CRM</c> by default.
    /// </summary>
    public string ConsumerGroupPrefix { get; set; } = "esbdemo.";



    /// <summary>
    /// Gets or sets the replication factor of the topics the transport creates. Defaults to 1, for a single-node broker.
    /// </summary>
    public short ReplicationFactor { get; set; } = 1;



    /// <summary>
    /// Gets or sets how long the topics the transport creates keep messages, which bounds how far back
    /// a replay can reach. It must cover the ERP snapshot interval plus the longest expected outage.
    /// Defaults to seven days.
    /// </summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(7);



    /// <summary>
    /// Gets or sets how long starting waits for the broker before it gives up. Defaults to ten seconds.
    /// </summary>
    public TimeSpan StartupTimeout { get; set; } = TimeSpan.FromSeconds(10);



    /// <summary>
    /// Gets extra client settings passed to every Kafka client unchanged, such as
    /// <c>security.protocol</c>, <c>sasl.mechanism</c>, <c>sasl.username</c> or <c>ssl.ca.location</c>
    /// for a broker that needs authentication or TLS.
    /// </summary>
    public IDictionary<string, string> Settings { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
}
