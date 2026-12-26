using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RabbitMQ.Stream.Client;
using RabbitMQ.Stream.Client.AMQP;
using RabbitMQ.Stream.Client.Reliable;

namespace EsbDemo.Transport.RabbitMQ;

/// <summary>
/// A transport over RabbitMQ Streams: one stream per bus topic, which every subscribing app reads from
/// its own position.
/// </summary>
/// <remarks>
/// <para>
/// Starting creates the streams the apps subscribe to and starts one consumer per app and topic. Taking
/// an app offline holds its next message back unprocessed, so its position stays where it is and its
/// messages wait in the broker; its backlog is the streams' ends minus its positions. A position moves
/// once <see cref="MessageReceived"/> has returned for the message.
/// </para>
/// <para>
/// The positions are kept on the broker as the offsets of a stream of their own, <c>_positions</c>. A
/// stream keeps its offset tracking among its messages, where each update uses up an offset, so in the
/// topics' own streams they would make the backlog count too high. For the same reason nothing else may
/// store offsets in the topics' streams.
/// </para>
/// <para>
/// A message's body is the envelope as JSON, and its correlation ID the envelope's. Messages that are
/// not an envelope are skipped and logged.
/// </para>
/// </remarks>
public sealed partial class RabbitMQMessageTransport : IMessageTransport
{
    private const byte EntitiesPerConnection = 50;



    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);



    private readonly RabbitMQTransportOptions _options;
    private readonly ILogger<RabbitMQMessageTransport> _logger;
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<string, AppConsumer> _consumers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pausedBeforeStart = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<Producer>> _producers = new(StringComparer.Ordinal);
    private readonly HashSet<Task> _publishing = [];
    private readonly ConcurrentDictionary<Message, TaskCompletionSource<ConfirmationStatus>> _unconfirmed = new(ReferenceEqualityComparer.Instance);
    private readonly ConcurrentDictionary<string, StreamEnd> _ends = new(StringComparer.Ordinal);
    private StreamSystem? _system;
    private bool _started;
    private bool _stopped;



    /// <summary>
    /// Initializes a new instance of the <see cref="RabbitMQMessageTransport"/> class.
    /// </summary>
    /// <param name="options">The broker and stream settings.</param>
    /// <param name="logger">Receives skipped messages and faults in the handlers.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    public RabbitMQMessageTransport(RabbitMQTransportOptions options, ILogger<RabbitMQMessageTransport>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _logger = logger ?? NullLogger<RabbitMQMessageTransport>.Instance;
    }



    /// <inheritdoc/>
    public event EventHandler<MessageReceivedEventArgs>? MessageReceived;



    /// <summary>
    /// Gets the broker and stream settings the transport was created with.
    /// </summary>
    public RabbitMQTransportOptions Options => _options;



    /// <inheritdoc/>
    public string Name => "RabbitMQ";



    private string PositionsStream => _options.StreamPrefix + "_positions";



    /// <inheritdoc/>
    /// <exception cref="StreamSystemInitialisationException">The broker cannot be reached.</exception>
    /// <exception cref="TimeoutException">The broker does not answer within <see cref="RabbitMQTransportOptions.Timeout"/>.</exception>
    public async Task StartAsync(IReadOnlyCollection<TransportSubscription> subscriptions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);

        var consumers = subscriptions
            .Select(s => new AppConsumer(this, s))
            .ToList();
        var topics = consumers
            .SelectMany(c => c.Positions)
            .Select(p => p.Topic)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var system = await StreamSystem
            .Create(SystemConfig())
            .WaitAsync(_options.Timeout, cancellationToken)
            .ConfigureAwait(false);
        lock (_gate)
            _system = system;

        // No retention: a position must outlive the messages it points at.
        await system.CreateStream(new StreamSpec(PositionsStream)).ConfigureAwait(false);
        await Task.WhenAll(topics.Select(GetProducerAsync)).WaitAsync(cancellationToken).ConfigureAwait(false);

        lock (_gate)
        {
            foreach (var consumer in consumers)
            {
                _consumers[consumer.App] = consumer;

                if (_pausedBeforeStart.Contains(consumer.App))
                    consumer.Pause();
            }
        }

        await Task.WhenAll(consumers.Select(c => c.StartAsync(system))).WaitAsync(cancellationToken).ConfigureAwait(false);
        lock (_gate)
            _started = true;
    }



    /// <inheritdoc/>
    /// <exception cref="IOException">
    /// The broker did not confirm the message within <see cref="RabbitMQTransportOptions.Timeout"/>. The
    /// client may still send it if the broker comes back.
    /// </exception>
    public async Task PublishAsync(MessageEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        cancellationToken.ThrowIfCancellationRequested();

        Task publish;
        lock (_gate)
        {
            ThrowIfNotRunning();

            // Tracked until the broker has the message, so a replay that starts meanwhile waits for it.
            publish = SendAsync(GetProducerAsync(envelope.Topic), envelope, cancellationToken);
            _publishing.Add(publish);
        }

        try
        {
            await publish.ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
                _publishing.Remove(publish);
        }
    }



    /// <inheritdoc/>
    public Task PauseAsync(string app, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(app);

        lock (_gate)
        {
            if (_consumers.TryGetValue(app, out var consumer))
                consumer.Pause();
            else
                _pausedBeforeStart.Add(app);
        }

        return Task.CompletedTask;
    }



    /// <inheritdoc/>
    public Task ResumeAsync(string app, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(app);

        lock (_gate)
        {
            if (_consumers.TryGetValue(app, out var consumer))
                consumer.Resume();
            else
                _pausedBeforeStart.Remove(app);
        }

        return Task.CompletedTask;
    }



    /// <inheritdoc/>
    public async Task<long> GetBacklogAsync(string app, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(app);

        AppConsumer? consumer;
        lock (_gate)
        {
            if (!_started || _stopped || !_consumers.TryGetValue(app, out consumer))
                return 0;
        }

        var waiting = await Task.WhenAll
        (
            consumer.Positions.Select
            (
                async position =>
                {
                    var end = await EndAsync(position.Topic, cancellationToken).ConfigureAwait(false);
                    return Math.Max(0L, end.Next - Math.Max(position.Next, end.First));
                }
            )
        ).ConfigureAwait(false);

        return waiting.Sum();
    }



    /// <inheritdoc/>
    /// <remarks>
    /// A replay first waits for the publishes already under way, as a message counts as published
    /// once <see cref="PublishAsync"/> is called but reaches the broker only later. It then reads the
    /// app's streams from the oldest retained message up to their ends, with consumers of its own, and
    /// delivers what it read in sequence order. The app's positions then move to those ends, so
    /// nothing replayed waits for it.
    /// </remarks>
    public async Task<int> ReplayAsync(string app, long fromSequence, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(app);

        AppConsumer? consumer;
        Task[] publishing;
        lock (_gate)
        {
            ThrowIfNotRunning();
            _consumers.TryGetValue(app, out consumer);
            publishing = [.. _publishing];
        }

        if (consumer is null)
            return 0;

        // Every message published before the call is in the broker before the streams' ends are read.
        // A publish that failed never reached the broker, and its caller has the error.
        var settled = publishing.Select(p => p.ContinueWith(static _ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default));
        await Task.WhenAll(settled).WaitAsync(cancellationToken).ConfigureAwait(false);

        var read = await Task.WhenAll
        (
            consumer.Positions.Select
            (
                async position =>
                {
                    var end = await EndAsync(position.Topic, cancellationToken).ConfigureAwait(false);
                    var envelopes = await ReadUpToAsync(position.Topic, end, cancellationToken).ConfigureAwait(false);
                    return (Position: position, End: end, Envelopes: envelopes);
                }
            )
        ).ConfigureAwait(false);

        var replayed = read
            .SelectMany(r => r.Envelopes)
            .Where(e => e.Sequence >= fromSequence)
            .OrderBy(e => e.Sequence)
            .ToList();

        foreach (var envelope in replayed)
            Deliver(app, envelope, isReplay: true);

        foreach (var (position, end, _) in read)
            await position.MoveToAsync(end.Next).ConfigureAwait(false);

        return replayed.Count;
    }



    /// <inheritdoc/>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        List<AppConsumer> consumers;
        List<Task<Producer>> producers;
        lock (_gate)
        {
            if (_stopped)
                return;

            _stopped = true;
            consumers = [.. _consumers.Values];
            producers = [.. _producers.Values];
        }

        await _stop.CancelAsync().ConfigureAwait(false);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_options.Timeout);
        var deadlineToken = deadline.Token;
        try
        {
            await Task.WhenAll(consumers.Select(c => c.StopAsync(deadlineToken))).WaitAsync(deadlineToken).ConfigureAwait(false);
            await Task.WhenAll(producers.Select(CloseAsync)).WaitAsync(deadlineToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // The broker is gone, so there is nothing left to tell it.
            LogStopFault(_logger, ex);
        }
    }



    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);

        StreamSystem? system;
        List<AppConsumer> consumers;
        lock (_gate)
        {
            system = _system;
            _system = null;
            consumers = [.. _consumers.Values];
            _consumers.Clear();
        }

        foreach (var consumer in consumers)
            consumer.Dispose();

        if (system is not null)
            await system.Close().ConfigureAwait(false);

        _stop.Dispose();
    }



    private string StreamName(string topic) => _options.StreamPrefix + topic;



    private void ThrowIfNotRunning()
    {
        if (!_started || _stopped)
            throw new InvalidOperationException("The RabbitMQ transport is not started.");
    }



    // The resolver sends every connection to the configured address (see RabbitMQTransportOptions.Host).
    private StreamSystemConfig SystemConfig()
    {
        EndPoint endpoint = IPAddress.TryParse(_options.Host, out var address)
            ? new IPEndPoint(address, _options.Port)
            : new DnsEndPoint(_options.Host, _options.Port);

        return new StreamSystemConfig
        {
            Endpoints = [endpoint],
            AddressResolver = new AddressResolver(endpoint),
            VirtualHost = _options.VirtualHost,
            UserName = _options.UserName,
            Password = _options.Password,
            Ssl = new SslOption { Enabled = _options.UseTls, ServerName = _options.Host },
            RpcTimeOut = _options.Timeout,
            ClientProvidedName = "esbdemo",
            ConnectionPoolConfig = new ConnectionPoolConfig
            {
                ConsumersPerConnection = EntitiesPerConnection,
                ProducersPerConnection = EntitiesPerConnection
            }
        };
    }



    // The topic's producer, created with the topic's stream on first use. A failed creation is tried again.
    private Task<Producer> GetProducerAsync(string topic)
    {
        lock (_gate)
        {
            if (!_producers.TryGetValue(topic, out var producer) || producer.IsFaulted)
            {
                var system = _system!;
                // Stopping closes every producer, so a creation always runs to its end.
                producer = Task.Run(() => CreateProducerAsync(system, topic), CancellationToken.None);
                _producers[topic] = producer;
            }

            return producer;
        }
    }



    private async Task<Producer> CreateProducerAsync(StreamSystem system, string topic)
    {
        // Does nothing when an earlier run created it: the broker keeps streams, and their messages.
        await system.CreateStream(new StreamSpec(StreamName(topic)) { MaxAge = _options.Retention }).ConfigureAwait(false);

        return await Producer
            .Create(new ProducerConfig(system, StreamName(topic)) { ConfirmationHandler = OnConfirmed })
            .ConfigureAwait(false);
    }



    private Task OnConfirmed(MessagesConfirmation confirmation)
    {
        foreach (var message in confirmation.Messages)
        {
            if (_unconfirmed.TryRemove(message, out var confirmed))
                confirmed.TrySetResult(confirmation.Status);
        }

        return Task.CompletedTask;
    }



    [SuppressMessage("Usage", "VSTHRD003:Avoid awaiting foreign Tasks", Justification = "The producer is created by this transport itself, and the app has no JoinableTaskFactory to deadlock.")]
    private async Task SendAsync(Task<Producer> creating, MessageEnvelope envelope, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_options.Timeout);
        var producer = await creating.WaitAsync(cancellationToken).ConfigureAwait(false);
        var confirmed = new TaskCompletionSource<ConfirmationStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        var message = new Message(Encoding.UTF8.GetBytes(EnvelopeJson.Serialize(envelope)))
        {
            Properties = new Properties { CorrelationId = envelope.CorrelationId }
        };

        _unconfirmed[message] = confirmed;
        ConfirmationStatus status;
        try
        {
            // While the client reconnects, sending waits too.
            await producer.Send(message).AsTask().WaitAsync(deadline.Token).ConfigureAwait(false);
            status = await confirmed.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            status = ConfirmationStatus.ClientTimeoutError;
        }
        finally
        {
            _unconfirmed.TryRemove(message, out _);
        }

        if (status != ConfirmationStatus.Confirmed)
            throw new IOException($"RabbitMQ did not confirm the message on {envelope.Topic}: {status}.");
    }



    [SuppressMessage("Usage", "VSTHRD003:Avoid awaiting foreign Tasks", Justification = "The producer is created by this transport itself, and the app has no JoinableTaskFactory to deadlock.")]
    private static async Task CloseAsync(Task<Producer> creating)
    {
        var producer = await creating.ConfigureAwait(false);
        await producer.Close().ConfigureAwait(false);
    }



    // Where the topic's stream starts and ends. The broker reports the first offset of the last chunk,
    // and only a message of that chunk says how many it holds. A chunk never changes, so it is read once.
    private async Task<StreamEnd> EndAsync(string topic, CancellationToken cancellationToken)
    {
        var stats = await _system!.StreamStats(StreamName(topic)).ConfigureAwait(false);
        long first;
        long chunk;
        try
        {
            first = (long)stats.FirstOffset();
            chunk = (long)stats.CommittedChunkId();
        }
        catch (OffsetNotFoundException)
        {
            return StreamEnd.Empty;
        }

        if (!_ends.TryGetValue(topic, out var end) || end.LastChunk != chunk)
        {
            var next = 0L;
            await ReadAsync
            (
                topic,
                chunk,
                (context, _) =>
                {
                    next = (long)context.ChunkId + context.ChunkMessagesCount;
                    return false;
                },
                cancellationToken
            )
                .WaitAsync(_options.Timeout, cancellationToken)
                .ConfigureAwait(false);
            end = new StreamEnd(first, chunk, next);
            _ends[topic] = end;
        }

        return end with { First = first };
    }



    // Every retained envelope on the topic below its end.
    private async Task<List<MessageEnvelope>> ReadUpToAsync(string topic, StreamEnd end, CancellationToken cancellationToken)
    {
        var envelopes = new List<MessageEnvelope>();
        if (end.Next == 0)
            return envelopes;

        await ReadAsync
        (
            topic,
            end.First,
            (context, message) =>
            {
                if (EnvelopeOf(message) is { } envelope)
                    envelopes.Add(envelope);

                return (long)context.Offset + 1 < end.Next;
            },
            cancellationToken
        ).ConfigureAwait(false);

        return envelopes;
    }



    // Reads the topic's stream from an offset, in order, until onMessage returns false.
    private async Task ReadAsync(string topic, long from, Func<MessageContext, Message, bool> onMessage, CancellationToken cancellationToken)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var config = new RawConsumerConfig(StreamName(topic))
        {
            OffsetSpec = new OffsetTypeOffset((ulong)from),
            ConnectionClosedHandler = reason =>
            {
                done.TrySetException(new IOException($"The connection to RabbitMQ closed: {reason}"));
                return Task.CompletedTask;
            },
            MessageHandler = (_, context, message) =>
            {
                if (!done.Task.IsCompleted && !onMessage(context, message))
                    done.TrySetResult();

                return Task.CompletedTask;
            }
        };

        var reader = await _system!.CreateRawConsumer(config, _logger).ConfigureAwait(false);
        try
        {
            await done.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await reader.Close().ConfigureAwait(false);
        }
    }



    private static MessageEnvelope? EnvelopeOf(Message message)
    {
        var body = message.Data.Contents;
        return EnvelopeJson.Deserialize(Encoding.UTF8.GetString(in body));
    }



    private void Deliver(string app, MessageEnvelope envelope, bool isReplay = false)
    {
        try
        {
            MessageReceived?.Invoke(this, new MessageReceivedEventArgs(app, envelope, isReplay));
        }
        catch (Exception ex)
        {
            LogHandlerFault(_logger, ex, app, envelope.Topic);
        }
    }



    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Skipped a RabbitMQ message for {App} on {Topic} at offset {Offset}: it is not a bus envelope")]
    private static partial void LogSkipped(ILogger logger, string app, string topic, long offset);



    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "A MessageReceived handler threw for {App} on {Topic}")]
    private static partial void LogHandlerFault(ILogger logger, Exception exception, string app, string topic);



    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "The RabbitMQ transport could not close cleanly; some messages may be delivered again after a restart")]
    private static partial void LogStopFault(ILogger logger, Exception exception);



    /// <summary>The first retained offset of a stream, the first offset of its last chunk, and the offset its next message will get.</summary>
    private sealed record StreamEnd(long First, long LastChunk, long Next)
    {
        public static StreamEnd Empty { get; } = new(0, 0, 0);
    }



    /// <summary>
    /// One app's consumers, one per topic. The app takes one message at a time, whichever topic it is on.
    /// </summary>
    private sealed class AppConsumer : IDisposable
    {
        private readonly RabbitMQMessageTransport _owner;
        private readonly SemaphoreSlim _turn = new(1, 1);
        private readonly List<Consumer> _consumers = [];
        private volatile TaskCompletionSource? _paused;



        public AppConsumer(RabbitMQMessageTransport owner, TransportSubscription subscription)
        {
            _owner = owner;
            App = subscription.App;
            Positions = subscription.Topics
                .Distinct(StringComparer.Ordinal)
                .Select(t => new Position(owner, App, t))
                .ToList();
        }



        public string App { get; }



        public IReadOnlyList<Position> Positions { get; }



        public void Pause() => Interlocked.CompareExchange(ref _paused, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), comparand: null);



        public void Resume() => Interlocked.Exchange(ref _paused, value: null)?.TrySetResult();



        public async Task StartAsync(StreamSystem system)
        {
            foreach (var position in Positions)
            {
                await position.LoadAsync(system).ConfigureAwait(false);

                var config = new ConsumerConfig(system, _owner.StreamName(position.Topic))
                {
                    OffsetSpec = new OffsetTypeOffset((ulong)position.Next),
                    MessageHandler = (_, _, context, message) => ReceiveAsync(position, (long)context.Offset, message)
                };
                _consumers.Add(await Consumer.Create(config).ConfigureAwait(false));
            }
        }



        public async Task StopAsync(CancellationToken cancellationToken)
        {
            foreach (var consumer in _consumers)
                await consumer.Close().ConfigureAwait(false);

            // Keeping the turn lets a delivery in progress finish and no other one start.
            await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);

            foreach (var position in Positions)
                await position.SavedAsync(cancellationToken).ConfigureAwait(false);
        }



        public void Dispose() => _turn.Dispose();



        // While the app is offline its message waits here: the client asks the broker for no more until
        // it is processed, and its position does not move.
        private async Task ReceiveAsync(Position position, long offset, Message message)
        {
            try
            {
                while (!await TryReceiveAsync(position, offset, message).ConfigureAwait(false))
                {
                    if (_paused is { } paused)
                        await paused.Task.WaitAsync(_owner._stop.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                // The transport stopped: the message is delivered after the next start.
            }
        }



        // False when the app is offline, so the message still has to be delivered.
        private async Task<bool> TryReceiveAsync(Position position, long offset, Message message)
        {
            await _turn.WaitAsync(_owner._stop.Token).ConfigureAwait(false);
            try
            {
                if (_paused is not null)
                    return false;

                // A replay moved the app past this message while it waited.
                if (offset < position.Next)
                    return true;

                if (EnvelopeOf(message) is { } envelope)
                    _owner.Deliver(App, envelope);
                else
                    LogSkipped(_owner._logger, App, position.Topic, offset);

                await position.MoveToAsync(offset + 1).ConfigureAwait(false);
                return true;
            }
            finally
            {
                _turn.Release();
            }
        }
    }



    /// <summary>The offset of the next message an app takes from a topic, kept on the broker.</summary>
    private sealed class Position
    {
        private readonly RabbitMQMessageTransport _owner;
        private readonly string _reference;
        private long _next;



        public Position(RabbitMQMessageTransport owner, string app, string topic)
        {
            _owner = owner;
            _reference = app + "|" + topic;
            Topic = topic;
        }



        public string Topic { get; }



        public long Next => Interlocked.Read(ref _next);



        public async Task LoadAsync(StreamSystem system)
        {
            var stored = await system.TryQueryOffset(_reference, _owner.PositionsStream).ConfigureAwait(false);
            Interlocked.Exchange(ref _next, (long)(stored ?? 0));
        }



        /// <summary>Moves the position forward to <paramref name="next"/>, never back.</summary>
        public async Task MoveToAsync(long next)
        {
            long current;
            do
            {
                current = Next;
                if (next <= current)
                    return;
            }
            while (Interlocked.CompareExchange(ref _next, next, current) != current);

            await _owner._system!.StoreOffset(_reference, _owner.PositionsStream, (ulong)next).ConfigureAwait(false);
        }



        /// <summary>Completes once the broker has the position: it does not confirm storing one.</summary>
        public async Task SavedAsync(CancellationToken cancellationToken)
        {
            while (Next > 0 && await _owner._system!.TryQueryOffset(_reference, _owner.PositionsStream).ConfigureAwait(false) != (ulong)Next)
                await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
        }
    }
}
