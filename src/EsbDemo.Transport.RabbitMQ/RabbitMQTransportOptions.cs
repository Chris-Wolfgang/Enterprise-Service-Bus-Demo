namespace EsbDemo.Transport.RabbitMQ;

/// <summary>
/// Settings for the RabbitMQ Streams transport, bound from the <c>Bus:RabbitMQ</c> configuration section.
/// </summary>
public sealed class RabbitMQTransportOptions
{
    /// <summary>
    /// Gets or sets the broker's host name or IP address, or its load balancer's. Defaults to <c>localhost</c>.
    /// </summary>
    /// <remarks>
    /// Every connection goes through this address. The addresses the brokers advertise are not used, as
    /// a broker in a container advertises a name that only resolves inside its network.
    /// </remarks>
    public string Host { get; set; } = "localhost";



    /// <summary>
    /// Gets or sets the port of the stream protocol, which is not the AMQP port. Defaults to 5552; a
    /// broker with TLS usually listens on 5551.
    /// </summary>
    public int Port { get; set; } = 5552;



    /// <summary>
    /// Gets or sets the virtual host. Defaults to <c>/</c>.
    /// </summary>
    public string VirtualHost { get; set; } = "/";



    /// <summary>
    /// Gets or sets the user name. Defaults to <c>guest</c>, which a broker accepts only from its own machine
    /// unless it is configured otherwise.
    /// </summary>
    public string UserName { get; set; } = "guest";



    /// <summary>
    /// Gets or sets the password. Defaults to <c>guest</c>.
    /// </summary>
    public string Password { get; set; } = "guest";



    /// <summary>
    /// Gets or sets a value indicating whether to connect with TLS. The broker's certificate must be
    /// valid for <see cref="Host"/>.
    /// </summary>
    public bool UseTls { get; set; }



    /// <summary>
    /// Gets or sets the prefix of every stream: bus topic <c>account.create</c> is stream
    /// <c>esbdemo.account.create</c> by default.
    /// </summary>
    public string StreamPrefix { get; set; } = "esbdemo.";



    /// <summary>
    /// Gets or sets how long the streams the transport creates keep messages, which bounds how far back
    /// a replay can reach. It must cover the ERP snapshot interval plus the longest expected outage.
    /// Defaults to seven days.
    /// </summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(7);



    /// <summary>
    /// Gets or sets how long starting, publishing a message and stopping each wait for the broker before
    /// they give up. Defaults to ten seconds.
    /// </summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);
}
