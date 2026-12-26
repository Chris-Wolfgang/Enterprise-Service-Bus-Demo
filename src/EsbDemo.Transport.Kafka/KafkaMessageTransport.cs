using System.Diagnostics.CodeAnalysis;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EsbDemo.Transport.Kafka;

/// <summary>
/// A transport over Apache Kafka: one broker topic per bus topic and one consumer group per app.
/// </summary>
/// <remarks>
/// <para>
/// Starting creates the topics the apps subscribe to (one partition each, so each topic keeps its
/// order) and starts one consumer per app, each on its own thread. Taking an app offline pauses its
/// consumer, so its messages wait in the broker; its backlog is the topics' end offsets minus the
/// group's committed offsets. Each message is committed once <see cref="MessageReceived"/> has
/// returned for it.
/// </para>
/// <para>
/// A message's value is the envelope as JSON, its key the correlation ID and its timestamp the
/// envelope's. Values that are not an envelope are skipped and logged.
/// </para>
/// </remarks>
public sealed partial class KafkaMessageTransport : IMessageTransport
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);



    private readonly KafkaTransportOptions _options;
    private readonly ILogger<KafkaMessageTransport> _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, AppConsumer> _consumers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pausedBeforeStart = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _knownTopics = new(StringComparer.Ordinal);
    private readonly HashSet<Task> _publishing = [];
    private IAdminClient? _admin;
    private IProducer<string?, string>? _producer;
    private bool _stopped;



    /// <summary>
    /// Initializes a new instance of the <see cref="KafkaMessageTransport"/> class.
    /// </summary>
    /// <param name="options">The broker and topic settings.</param>
    /// <param name="logger">Receives skipped messages and faults in the consumers.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    public KafkaMessageTransport(KafkaTransportOptions options, ILogger<KafkaMessageTransport>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _logger = logger ?? NullLogger<KafkaMessageTransport>.Instance;
    }



    /// <inheritdoc/>
    public event EventHandler<MessageReceivedEventArgs>? MessageReceived;



    /// <summary>
    /// Gets the broker and topic settings the transport was created with.
    /// </summary>
    public KafkaTransportOptions Options => _options;



    /// <inheritdoc/>
    public string Name => "Kafka";



    /// <inheritdoc/>
    /// <exception cref="KafkaException">The broker cannot be reached within <see cref="KafkaTransportOptions.StartupTimeout"/>.</exception>
    public async Task StartAsync(IReadOnlyCollection<TransportSubscription> subscriptions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);

        var snapshot = subscriptions
            .Select(s => new TransportSubscription(s.App, s.Topics.ToArray()))
            .ToList();

        var admin = new AdminClientBuilder(ClientConfig<AdminClientConfig>()).Build();
        lock (_gate)
            _admin = admin;

        await EnsureTopicsAsync(snapshot.SelectMany(s => s.Topics), cancellationToken).ConfigureAwait(false);

        var producerConfig = ClientConfig<ProducerConfig>();
        producerConfig.Acks = Acks.All;
        producerConfig.EnableIdempotence = true;

        lock (_gate)
        {
            _producer = new ProducerBuilder<string?, string>(producerConfig).Build();

            foreach (var subscription in snapshot)
            {
                var consumer = new AppConsumer(this, subscription);
                _consumers[subscription.App] = consumer;

                if (_pausedBeforeStart.Contains(subscription.App))
                    consumer.Pause();

                consumer.Start();
            }
        }
    }



    /// <inheritdoc/>
    public async Task PublishAsync(MessageEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        IProducer<string?, string> producer;
        bool known;
        lock (_gate)
        {
            if (_producer is null || _stopped)
                throw new InvalidOperationException("The Kafka transport is not started.");

            producer = _producer;
            known = _knownTopics.Contains(envelope.Topic);
        }

        // Tracked until the broker has the message, so a replay that starts meanwhile waits for it.
        var publish = ProduceAsync(producer, envelope, known, cancellationToken);
        lock (_gate)
            _publishing.Add(publish);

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
        IAdminClient? admin;
        lock (_gate)
        {
            _consumers.TryGetValue(app, out consumer);
            admin = _admin;
        }

        if (consumer is null || admin is null)
            return 0;

        var partitions = consumer.Partitions;

        var committed = await admin.ListConsumerGroupOffsetsAsync
        (
            [new ConsumerGroupTopicPartitions(consumer.GroupId, [.. partitions])],
            new ListConsumerGroupOffsetsOptions { RequestTimeout = _options.StartupTimeout }
        ).ConfigureAwait(false);

        // A partition may appear once per request, so the oldest and the end offsets are two requests.
        var starts = await OffsetsAsync(admin, partitions, OffsetSpec.Earliest(), leaveOutDeleted: true).ConfigureAwait(false);
        var ends = await OffsetsAsync(admin, partitions, OffsetSpec.Latest(), leaveOutDeleted: true).ConfigureAwait(false);

        long backlog = 0;
        foreach (var tp in partitions)
        {
            // A topic deleted from the broker has no offsets, and no messages waiting.
            if (!starts.TryGetValue(tp, out var start) || !ends.TryGetValue(tp, out var end))
                continue;

            var done = committed
                .SelectMany(c => c.Partitions)
                .Where(p => p.TopicPartition == tp && !p.Offset.IsSpecial)
                .Select(p => p.Offset.Value)
                .DefaultIfEmpty(start)
                .Max();

            backlog += Math.Max(0, end - Math.Max(done, start));
        }

        return backlog;
    }



    /// <inheritdoc/>
    /// <remarks>
    /// A replay first waits for the publishes already under way, as a message counts as published
    /// once <see cref="PublishAsync"/> is called but reaches the broker only later. It then reads the
    /// app's topics from the oldest retained message up to their end offsets, with a consumer of its
    /// own, and delivers what it read in sequence order. The app's consumer group then moves to
    /// those end offsets, so nothing replayed waits for it.
    /// </remarks>
    public async Task<int> ReplayAsync(string app, long fromSequence, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(app);

        AppConsumer? consumer;
        IAdminClient? admin;
        Task[] publishing;
        lock (_gate)
        {
            if (_producer is null || _stopped)
                throw new InvalidOperationException("The Kafka transport is not started.");

            _consumers.TryGetValue(app, out consumer);
            admin = _admin;
            publishing = [.. _publishing];
        }

        if (consumer is null || admin is null)
            return 0;

        // Every message published before the call is in the broker before its end offsets are read.
        // A publish that failed never reached the broker, and its caller has the error.
        var settled = publishing.Select(p => p.ContinueWith(static _ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default));
        await Task.WhenAll(settled).WaitAsync(cancellationToken).ConfigureAwait(false);

        var ends = await EndOffsetsAsync(admin, consumer.Partitions).ConfigureAwait(false);
        var envelopes = await Task.Run(() => ReadUpTo(ends, cancellationToken), cancellationToken).ConfigureAwait(false);

        var replayed = envelopes
            .Where(e => e.Sequence >= fromSequence)
            .OrderBy(e => e.Sequence)
            .ToList();

        foreach (var envelope in replayed)
            Deliver(app, envelope, isReplay: true);

        await consumer.MoveToAsync(ends, cancellationToken).ConfigureAwait(false);
        return replayed.Count;
    }



    /// <inheritdoc/>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        List<AppConsumer> consumers;
        IProducer<string?, string>? producer;
        lock (_gate)
        {
            if (_stopped)
                return;

            _stopped = true;
            consumers = [.. _consumers.Values];
            producer = _producer;
        }

        foreach (var consumer in consumers)
        {
            await consumer.StopAsync().ConfigureAwait(false);
            consumer.Dispose();
        }

        if (producer is not null)
            await Task.Run(() => producer.Flush(_options.StartupTimeout), cancellationToken).ConfigureAwait(false);
    }



    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);

        lock (_gate)
        {
            _producer?.Dispose();
            _admin?.Dispose();
            _producer = null;
            _admin = null;
        }
    }



    private string TopicName(string topic) => _options.TopicPrefix + topic;



    private async Task ProduceAsync(IProducer<string?, string> producer, MessageEnvelope envelope, bool known, CancellationToken cancellationToken)
    {
        if (!known)
            await EnsureTopicsAsync([envelope.Topic], cancellationToken).ConfigureAwait(false);

        await producer.ProduceAsync
        (
            TopicName(envelope.Topic),
            new Message<string?, string>
            {
                Key = envelope.CorrelationId,
                Value = EnvelopeJson.Serialize(envelope),
                Timestamp = new Timestamp(envelope.Timestamp)
            },
            cancellationToken
        ).ConfigureAwait(false);
    }



    // A topic created moments ago can answer "no leader yet" for a short while: retry until the
    // startup timeout before giving up. With leaveOutDeleted, the partitions of topics the broker no
    // longer has are missing from the result instead of failing it.
    private async Task<Dictionary<TopicPartition, long>> OffsetsAsync(IAdminClient admin, IEnumerable<TopicPartition> partitions, OffsetSpec spec, bool leaveOutDeleted)
    {
        var request = partitions
            .Select(tp => new TopicPartitionOffsetSpec { TopicPartition = tp, OffsetSpec = spec })
            .ToList();
        var deadline = DateTimeOffset.UtcNow + _options.StartupTimeout;

        while (true)
        {
            try
            {
                var result = await admin.ListOffsetsAsync
                (
                    request,
                    new ListOffsetsOptions { RequestTimeout = _options.StartupTimeout }
                ).ConfigureAwait(false);

                return OffsetsByPartition(result.ResultInfos);
            }
            catch (ListOffsetsException ex) when (leaveOutDeleted && ex.Result.ResultInfos.TrueForAll(r => r.TopicPartitionOffsetError.Error.Code is ErrorCode.NoError or ErrorCode.UnknownTopicOrPart))
            {
                return OffsetsByPartition(ex.Result.ResultInfos);
            }
            catch (ListOffsetsException) when (DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(PollInterval).ConfigureAwait(false);
            }
        }
    }



    private static Dictionary<TopicPartition, long> OffsetsByPartition(List<ListOffsetsResultInfo> partitions) =>
        partitions
            .Select(r => r.TopicPartitionOffsetError)
            .Where(o => !o.Error.IsError)
            .ToDictionary(o => o.TopicPartition, o => o.Offset.Value);



    // Waits until every one of the topics has a leader for each partition, so a consumer that
    // subscribes next finds them. Otherwise it may not look for them again for minutes.
    private async Task WaitForLeadersAsync(IAdminClient admin, List<string> topics)
    {
        var names = TopicCollection.OfTopicNames(topics.Select(TopicName));
        var deadline = DateTimeOffset.UtcNow + _options.StartupTimeout;

        while (!await HaveLeadersAsync(admin, names).ConfigureAwait(false))
        {
            if (DateTimeOffset.UtcNow >= deadline)
                throw new KafkaException(ErrorCode.LeaderNotAvailable);

            await Task.Delay(PollInterval).ConfigureAwait(false);
        }
    }



    private async Task<bool> HaveLeadersAsync(IAdminClient admin, TopicCollection names)
    {
        try
        {
            var described = await admin.DescribeTopicsAsync
            (
                names,
                new DescribeTopicsOptions { RequestTimeout = _options.StartupTimeout }
            ).ConfigureAwait(false);

            return described.TopicDescriptions.TrueForAll(d => d.Partitions.Count > 0 && d.Partitions.TrueForAll(p => p.Leader is not null));
        }
        catch (DescribeTopicsException)
        {
            return false;
        }
    }



    private T ClientConfig<T>()
        where T : ClientConfig, new()
    {
        var config = new T { BootstrapServers = _options.BootstrapServers };

        foreach (var (key, value) in _options.Settings)
            config.Set(key, value);

        return config;
    }



    // Creates the topics that do not exist yet: one partition each, so a topic keeps its order.
    private async Task EnsureTopicsAsync(IEnumerable<string> topics, CancellationToken cancellationToken)
    {
        IAdminClient admin;
        List<string> missing;
        lock (_gate)
        {
            admin = _admin ?? throw new InvalidOperationException("The Kafka transport is not started.");
            missing = topics.Distinct(StringComparer.Ordinal).Where(t => !_knownTopics.Contains(t)).ToList();
        }

        if (missing.Count == 0)
            return;

        cancellationToken.ThrowIfCancellationRequested();

        var retention = ((long)_options.Retention.TotalMilliseconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var specifications = missing
            .Select
            (
                t => new TopicSpecification
                {
                    Name = TopicName(t),
                    NumPartitions = 1,
                    ReplicationFactor = _options.ReplicationFactor,
                    Configs = new Dictionary<string, string>(StringComparer.Ordinal) { ["retention.ms"] = retention }
                }
            )
            .ToList();

        try
        {
            await admin.CreateTopicsAsync
            (
                specifications,
                new CreateTopicsOptions { RequestTimeout = _options.StartupTimeout, OperationTimeout = _options.StartupTimeout }
            ).ConfigureAwait(false);
        }
        catch (CreateTopicsException ex) when (ex.Results.TrueForAll(r => r.Error.Code is ErrorCode.NoError or ErrorCode.TopicAlreadyExists))
        {
            // Created by an earlier run: the broker keeps topics, and their messages, across restarts.
        }

        await WaitForLeadersAsync(admin, missing).ConfigureAwait(false);

        lock (_gate)
            _knownTopics.UnionWith(missing);
    }



    // The end offset of each partition: the offset the next message published to it will get.
    private async Task<List<TopicPartitionOffset>> EndOffsetsAsync(IAdminClient admin, IReadOnlyList<TopicPartition> partitions)
    {
        var ends = await OffsetsAsync(admin, partitions, OffsetSpec.Latest(), leaveOutDeleted: false).ConfigureAwait(false);
        return ends.Select(e => new TopicPartitionOffset(e.Key, e.Value)).ToList();
    }



    // Reads every retained message of the partitions below their end offsets, with a consumer that
    // belongs to no group's committed position.
    private List<MessageEnvelope> ReadUpTo(List<TopicPartitionOffset> ends, CancellationToken cancellationToken)
    {
        var envelopes = new List<MessageEnvelope>();
        var pending = ends
            .Where(e => e.Offset.Value > 0)
            .ToDictionary(e => e.TopicPartition, e => e.Offset.Value);

        if (pending.Count == 0)
            return envelopes;

        var config = ClientConfig<ConsumerConfig>();
        config.GroupId = _options.ConsumerGroupPrefix + "replay." + Guid.NewGuid().ToString("N");
        config.EnableAutoCommit = false;
        config.AutoOffsetReset = AutoOffsetReset.Earliest;
        // Reports reaching the end of a partition: when the broker has deleted its last messages, no
        // message near the end offset ever arrives to show that there is nothing more to read.
        config.EnablePartitionEof = true;

        using var reader = new ConsumerBuilder<string?, string>(config).Build();
        reader.Assign(pending.Keys.Select(tp => new TopicPartitionOffset(tp, Offset.Beginning)));

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var result = reader.Consume(PollInterval);
            if (result is null)
                continue;

            // Published after the end offsets were read: not part of this replay.
            if (!pending.TryGetValue(result.TopicPartition, out var end))
                continue;

            if (!result.IsPartitionEOF && result.Offset.Value < end && EnvelopeJson.Deserialize(result.Message.Value) is { } envelope)
                envelopes.Add(envelope);

            if (result.IsPartitionEOF || result.Offset.Value + 1 >= end)
                pending.Remove(result.TopicPartition);
        }

        reader.Close();
        return envelopes;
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



    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Skipped a Kafka message for {App} on {Topic} at offset {Offset}: it is not a bus envelope")]
    private static partial void LogSkipped(ILogger logger, string app, string topic, long offset);



    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "A MessageReceived handler threw for {App} on {Topic}")]
    private static partial void LogHandlerFault(ILogger logger, Exception exception, string app, string topic);



    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "The Kafka consumer for {App} failed")]
    private static partial void LogConsumerFault(ILogger logger, Exception exception, string app);



    /// <summary>
    /// One app's consumer, driven by a dedicated thread. Pause and resume requests are applied on that
    /// thread, because a Kafka consumer is not safe to call from several threads at once.
    /// </summary>
    private sealed class AppConsumer : IDisposable
    {
        private readonly KafkaMessageTransport _owner;
        private readonly string _app;
        private readonly IConsumer<string?, string> _consumer;
        private readonly CancellationTokenSource _stop = new();
        private readonly System.Collections.Concurrent.ConcurrentQueue<(List<TopicPartitionOffset> Offsets, TaskCompletionSource Done)> _moves = new();
        private volatile bool _paused;
        private bool _pauseApplied;
        private Task _loop = Task.CompletedTask;



        public AppConsumer(KafkaMessageTransport owner, TransportSubscription subscription)
        {
            _owner = owner;
            _app = subscription.App;
            GroupId = owner._options.ConsumerGroupPrefix + subscription.App;
            Partitions = subscription.Topics
                .Distinct(StringComparer.Ordinal)
                .Select(t => new TopicPartition(owner.TopicName(t), new Partition(0)))
                .ToList();

            var config = owner.ClientConfig<ConsumerConfig>();
            config.GroupId = GroupId;
            config.AutoOffsetReset = AutoOffsetReset.Earliest;
            config.EnableAutoCommit = false;
            _consumer = new ConsumerBuilder<string?, string>(config).Build();
        }



        public string GroupId { get; }



        public IReadOnlyList<TopicPartition> Partitions { get; }



        public void Start()
        {
            _consumer.Subscribe(Partitions.Select(p => p.Topic));
            _loop = Task.Factory.StartNew(Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }



        public void Pause() => _paused = true;



        /// <summary>
        /// Moves the app's group to <paramref name="offsets"/> where it is behind them, on the consumer's
        /// own thread, and completes once that is committed.
        /// </summary>
        /// <exception cref="InvalidOperationException">The consumer has stopped.</exception>
        public async Task MoveToAsync(List<TopicPartitionOffset> offsets, CancellationToken cancellationToken)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _moves.Enqueue((offsets, done));

            var finished = await Task.WhenAny(done.Task, _loop).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (finished != done.Task)
                throw new InvalidOperationException($"The Kafka consumer for {_app} has stopped.");

            await done.Task.ConfigureAwait(false);
        }



        public void Resume() => _paused = false;



        [SuppressMessage("Usage", "VSTHRD003:Avoid awaiting foreign Tasks", Justification = "_loop is the consume loop this consumer started itself, and the app has no JoinableTaskFactory to deadlock.")]
        public async Task StopAsync()
        {
            await _stop.CancelAsync().ConfigureAwait(false);
            await _loop.ConfigureAwait(false);
            _consumer.Close();
        }



        public void Dispose()
        {
            _consumer.Dispose();
            _stop.Dispose();
        }



        private void Run()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                    Poll();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogConsumerFault(_owner._logger, ex, _app);
            }
        }



        private void Poll()
        {
            ApplyMoves();
            ApplyPause();

            var result = _consumer.Consume(PollInterval);
            if (result is null)
                return;

            // The partitions were assigned after the app went offline, in this same call: put the
            // message back, so it waits with the rest of the app's backlog.
            if (_paused)
            {
                _consumer.Seek(result.TopicPartitionOffset);
                _pauseApplied = false;
                return;
            }

            if (EnvelopeJson.Deserialize(result.Message.Value) is { } envelope)
                _owner.Deliver(_app, envelope);
            else
                LogSkipped(_owner._logger, _app, result.Topic, result.Offset.Value);

            _consumer.Commit(result);
        }



        private void ApplyMoves()
        {
            while (_moves.TryDequeue(out var move))
            {
                try
                {
                    var assigned = _consumer.Assignment.ToHashSet();
                    var committed = _consumer.Committed(move.Offsets.Select(o => o.TopicPartition), _owner._options.StartupTimeout);
                    var behind = move.Offsets
                        .Where(o => committed.Find(x => x.TopicPartition == o.TopicPartition) is not { Offset.IsSpecial: false } c || c.Offset.Value < o.Offset.Value)
                        .ToList();

                    foreach (var offset in behind.Where(o => assigned.Contains(o.TopicPartition)))
                        _consumer.Seek(offset);

                    if (behind.Count > 0)
                        _consumer.Commit(behind);

                    move.Done.TrySetResult();
                }
                catch (KafkaException ex)
                {
                    move.Done.TrySetException(ex);
                }
            }
        }



        private void ApplyPause()
        {
            var assignment = _consumer.Assignment;

            if (_paused && !_pauseApplied && assignment.Count > 0)
            {
                _consumer.Pause(assignment);
                _pauseApplied = true;
            }
            else if (!_paused && _pauseApplied)
            {
                _consumer.Resume(assignment);
                _pauseApplied = false;
            }
        }
    }
}
