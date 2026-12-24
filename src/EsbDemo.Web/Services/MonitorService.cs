using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using EsbDemo.Core.Config;
using EsbDemo.Core.Services;
using EsbDemo.Transport;
using EsbDemo.Transport.Mock;
using EsbDemo.Web.Connectors;
using EsbDemo.Web.Models;
using Microsoft.Extensions.Logging.Abstractions;

namespace EsbDemo.Web.Services;

/// <summary>
/// The bus: publishes messages through an <see cref="IMessageTransport"/>, takes apps offline and
/// back online, runs each app's connector handler when the transport delivers a message to it, and
/// keeps the message log and account tracking that the UI displays.
/// </summary>
/// <remarks>
/// The service is a singleton shared by every circuit and is safe to call from any thread.
/// <see cref="GetEntries"/> and <see cref="GetAccounts"/> return snapshots. Connector handlers run
/// after the bus lock is released, and a handler, auto-response or timeout task that faults is
/// logged rather than lost. Every published message is stamped with a bus-wide sequence number.
/// </remarks>
public sealed partial class MonitorService
{
    /// <summary>How long an app takes to send its configured auto-response.</summary>
    internal static readonly TimeSpan AutoResponseDelay = TimeSpan.FromMilliseconds(500);



    /// <summary>How long an <c>account.create</c> waits for the matching <c>account.created</c>.</summary>
    internal static readonly TimeSpan AccountCreateTimeout = TimeSpan.FromSeconds(10);



    private readonly ConfigService _config;
    private readonly IMessageTransport _transport;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MonitorService> _logger;

    // Guards every collection below. Blazor circuits call in on their own threads, and the delayed
    // auto-response and timeout tasks call in from the thread pool, so all access is serialized.
    private readonly Lock _gate = new();

    // Backs OnChanged. Explicit accessors because NotifyChanged raises each subscriber separately
    // through the invocation list rather than through a single field-like event invoke.
    private EventHandler? _onChanged;

    /// <summary>The most entries the log keeps; older ones are dropped first.</summary>
    internal const int MaxEntries = 500;

    private readonly List<MonitorEntry> _entries = new();
    private readonly Dictionary<string, bool> _onlineStatus = new(StringComparer.OrdinalIgnoreCase);

    // The sequence numbers of the messages published while each app was offline and not delivered
    // to it yet: the queued count the UI shows, and how a delivery is recognised as a queued one.
    private readonly Dictionary<string, HashSet<long>> _waiting = new(StringComparer.OrdinalIgnoreCase);

    // For a message whose receivers show an old-to-new diff, the account's fields as they were when
    // it was published, kept until every subscriber has received it.
    private readonly Dictionary<long, PublishedDiff> _diffs = new();

    // The last sequence number stamped, and the last one before the log was reset: a message from
    // before the reset that the transport delivers later is dropped.
    private long _lastSequence;
    private long _resetSequence;

    // Set while this thread holds _gate and is publishing or bringing an app online. A transport
    // that delivers on the calling thread (the Mock) re-enters OnMessageReceived, which adds its
    // handler calls here, so they run, and OnChanged is raised, once, after the lock is released.
    private List<HandlerCall>? _deliveryBatch;

    // Connector handlers — keyed by app name, called when a message is delivered to that app
    private readonly Dictionary<string, Func<string, Dictionary<string, string>, Task>> _handlers
        = new(StringComparer.OrdinalIgnoreCase);

    // Reply field suppliers — keyed by app name, asked for the values the app's auto-response carries
    private readonly Dictionary<string, Func<string, Dictionary<string, string>, Task<IReadOnlyDictionary<string, string>>>> _replyFieldSuppliers
        = new(StringComparer.OrdinalIgnoreCase);

    // Account tracking
    private readonly Dictionary<string, AccountRecord> _accountsByCorrelation = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AccountRecord> _accountsById = new(StringComparer.OrdinalIgnoreCase);

    // Customers that already exist in the systems' databases (the seeded ones). ResetLog keeps them,
    // because switching the bus does not reset the databases.
    private readonly Dictionary<string, AccountRecord> _existingAccounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CancellationTokenSource> _pendingCreateCts = new(StringComparer.Ordinal);

    // Every message published since the last reset, in sequence order: what a recovery searches
    // for the requests to replay and the replies to check.
    private readonly List<MessageEnvelope> _journal = [];

    // Per app, the end of the chain its auto-responses and replayed handler calls run on, so the app
    // acts on them one at a time in the order it received them, as a system that mints numbers
    // (the ERP's customer and order numbers) must for a replay to mint the same ones.
    private readonly Dictionary<string, Task> _appChains = new(StringComparer.OrdinalIgnoreCase);

    // Bumped by ResetLog. An auto-response scheduled before the reset carries the old value and is
    // dropped, so a reply to a request from the old log never reaches the reset one.
    private int _busGeneration;

    /// <summary>
    /// Gets the name of the bus provider in use, such as <c>Mock</c> or <c>Kafka</c>. It is chosen at
    /// startup and does not change while the app runs.
    /// </summary>
    public string SelectedBus => _transport.Name;



    /// <summary>
    /// Gets why the bus provider could not be started, or <see langword="null"/> if it is running.
    /// While it is set, nothing is published.
    /// </summary>
    public string? BusError { get; private set; }



    /// <summary>
    /// Gets a value indicating whether the bus provider is running, so messages can be published.
    /// </summary>
    public bool IsBusAvailable => BusError is null;



    /// <summary>
    /// Gets the sequence number of the last message published, or 0 before the first.
    /// </summary>
    public long LastSequence
    {
        get
        {
            lock (_gate)
                return _lastSequence;
        }
    }



    /// <summary>
    /// Returns every message published since the log was last reset, in sequence order.
    /// </summary>
    /// <returns>A snapshot of the published messages.</returns>
    public IReadOnlyList<MessageEnvelope> GetPublished()
    {
        lock (_gate)
            return [.. _journal];
    }



    /// <summary>
    /// Delivers to <paramref name="appName"/> again, in sequence order, every message on its topics
    /// from <paramref name="fromSequence"/> on, through the bus.
    /// </summary>
    /// <remarks>
    /// The app acts on each replayed message as it did the first time, one at a time and in order:
    /// its handler runs and its auto-responses are published again. Afterwards nothing waits for
    /// the app any more, whether it is online or not. The log marks each replayed delivery.
    /// </remarks>
    /// <param name="appName">The app to replay to.</param>
    /// <param name="fromSequence">The sequence number of the first message to deliver again.</param>
    /// <param name="cancellationToken">A token that cancels the replay.</param>
    /// <returns>The number of messages delivered again.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="appName"/> is <see langword="null"/>.</exception>
    public async Task<int> ReplayAsync(string appName, long fromSequence, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(appName);

        var count = await _transport.ReplayAsync(appName, fromSequence, cancellationToken).ConfigureAwait(false);

        lock (_gate)
        {
            if (_waiting.TryGetValue(appName, out var waiting))
                waiting.Clear();
        }

        NotifyChanged();
        return count;
    }


    /// <summary>
    /// Raised after the log, account tracking or app status changes.
    /// </summary>
    /// <remarks>
    /// It can be raised from a thread-pool thread, so UI subscribers should marshal to their
    /// renderer, for example with <c>InvokeAsync</c>.
    /// </remarks>
    public event EventHandler? OnChanged
    {
        add
        {
            lock (_gate)
                _onChanged += value;
        }
        remove
        {
            lock (_gate)
                _onChanged -= value;
        }
    }


    /// <summary>
    /// Returns a snapshot of the message log, oldest first.
    /// </summary>
    public IReadOnlyList<MonitorEntry> GetEntries()
    {
        lock (_gate)
            return [.. _entries];
    }


    /// <summary>
    /// Returns a snapshot of every customer the app panel can target: the accounts tracked through the
    /// bus (including pending <c>account.create</c> requests and customers first seen in an
    /// <c>account.updated</c>) and the customers registered with <see cref="TrackExistingAccount"/>.
    /// </summary>
    /// <remarks>
    /// Each customer number appears once, with the most recent field values the bus has seen for it.
    /// Customers with a number come first, ordered by number; pending requests follow.
    /// The records are copies, so later bus activity does not change them.
    /// </remarks>
    public IReadOnlyList<AccountRecord> GetAccounts()
    {
        lock (_gate)
        {
            var byNumber = new Dictionary<string, AccountRecord>(StringComparer.OrdinalIgnoreCase);
            var pending = new List<AccountRecord>();

            foreach (var record in _accountsByCorrelation.Values)
            {
                if (record.CustomerId is null)
                    pending.Add(CopyOf(record));
                else
                    byNumber.TryAdd(record.CustomerId, CopyOf(record));
            }

            foreach (var (id, record) in _accountsById)
                byNumber.TryAdd(id, CopyOf(record));

            foreach (var (id, record) in _existingAccounts)
                byNumber.TryAdd(id, CopyOf(record));

            return
            [
                .. byNumber.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => kv.Value),
                .. pending
            ];
        }
    }


    /// <summary>
    /// Initializes a new instance of the <see cref="MonitorService"/> class and sets every configured
    /// app to its <see cref="AppConfig.DefaultOnline"/> status.
    /// </summary>
    /// <param name="config">The app and topic configuration, which must already be loaded.</param>
    public MonitorService(ConfigService config)
        : this(config, TimeProvider.System, NullLogger<MonitorService>.Instance)
    {
    }



    /// <summary>
    /// Initializes a new instance of the <see cref="MonitorService"/> class with the clock that
    /// timestamps entries and drives the auto-response and account-creation delays. Tests pass a
    /// fake clock so those delays don't need real waiting.
    /// </summary>
    /// <param name="config">The app and topic configuration, which must already be loaded.</param>
    /// <param name="timeProvider">The clock to use.</param>
    internal MonitorService(ConfigService config, TimeProvider timeProvider)
        : this(config, timeProvider, NullLogger<MonitorService>.Instance)
    {
    }



    /// <summary>
    /// Initializes a new instance of the <see cref="MonitorService"/> class with a clock and a logger.
    /// </summary>
    /// <param name="config">The app and topic configuration, which must already be loaded.</param>
    /// <param name="timeProvider">The clock to use.</param>
    /// <param name="logger">Receives faults from connector handlers, auto-responses and timeouts.</param>
    internal MonitorService(ConfigService config, TimeProvider timeProvider, ILogger<MonitorService> logger)
        : this(config, new MockMessageTransport(new ConfigSubscriptions(config)), timeProvider, logger)
    {
    }



    /// <summary>
    /// Initializes a new instance of the <see cref="MonitorService"/> class that publishes through
    /// <paramref name="transport"/>, and takes every app whose <see cref="AppConfig.DefaultOnline"/>
    /// is <see langword="false"/> offline.
    /// </summary>
    /// <remarks>
    /// Call <see cref="StartAsync"/> before publishing, unless the transport is already started.
    /// </remarks>
    /// <param name="config">The app and topic configuration, which must already be loaded.</param>
    /// <param name="transport">The message broker the bus publishes through.</param>
    /// <param name="timeProvider">The clock to use.</param>
    /// <param name="logger">Receives faults from connector handlers, auto-responses, timeouts and the transport.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public MonitorService(
        ConfigService config,
        IMessageTransport transport,
        TimeProvider timeProvider,
        ILogger<MonitorService> logger
    )
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _config = config;
        _transport = transport;
        _timeProvider = timeProvider;
        _logger = logger;
        _transport.MessageReceived += OnMessageReceived;
        InitializeAppStatus();
    }



    /// <summary>
    /// Starts the transport with every configured app's subscriptions.
    /// </summary>
    /// <remarks>
    /// When the transport cannot start, for example because its broker cannot be reached, the app
    /// keeps running: <see cref="BusError"/> says why, and nothing is published.
    /// </remarks>
    /// <param name="cancellationToken">A token that cancels starting.</param>
    /// <returns>A task that completes once the transport has started or failed to.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _transport.StartAsync(new ConfigSubscriptions(_config), cancellationToken).ConfigureAwait(false);
            BusError = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            BusError = ex.Message;
            LogBusUnavailable(_logger, ex, _transport.Name);
        }

        NotifyChanged();
    }


    /// <summary>
    /// Registers a connector handler that is called whenever a message is delivered to
    /// <paramref name="appName"/>. The handler is NOT called when the app itself is the source,
    /// preventing loops.
    /// </summary>
    /// <remarks>
    /// The handler is also called with the app's own auto-response, and awaited, before that reply
    /// is published, so the responding system stores what it announces before the other systems
    /// receive it.
    /// </remarks>
    /// <param name="appName">The app name, matched case-insensitively.</param>
    /// <param name="handler">Receives the topic and a copy of the payload.</param>
    public void RegisterHandler(string appName, Func<string, Dictionary<string, string>, Task> handler)
    {
        lock (_gate)
            _handlers[appName] = handler;
    }


    /// <summary>
    /// Registers the app's own source of values for its auto-responses, such as the next free
    /// customer number the ERP gives a new account in <c>account.created</c>.
    /// </summary>
    /// <remarks>
    /// The supplier is called when the app's auto-response is due, before the responding app's
    /// handler runs, with the reply topic and a copy of the reply as composed so far: the request's
    /// payload, with configured defaults in the fields it left missing or empty. The values the
    /// supplier returns replace those.
    /// </remarks>
    /// <param name="appName">The app name, matched case-insensitively.</param>
    /// <param name="supplier">Returns the fields the app puts in its reply to that topic; empty for none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="supplier"/> is <see langword="null"/>.</exception>
    public void RegisterReplyFieldSupplier(
        string appName,
        Func<string, Dictionary<string, string>, Task<IReadOnlyDictionary<string, string>>> supplier
    )
    {
        ArgumentNullException.ThrowIfNull(supplier);

        lock (_gate)
            _replyFieldSuppliers[appName] = supplier;
    }


    /// <summary>
    /// Gets a value indicating whether an app is online.
    /// </summary>
    /// <param name="appName">The app name, matched case-insensitively.</param>
    /// <returns><see langword="true"/> if the app is online or unknown; otherwise <see langword="false"/>.</returns>
    public bool IsOnline(string appName)
    {
        lock (_gate)
            return IsOnlineCore(appName);
    }


    /// <summary>
    /// Gets the number of messages waiting for an offline app.
    /// </summary>
    /// <param name="appName">The app name, matched case-insensitively.</param>
    /// <returns>The number of queued messages; 0 for an unknown app.</returns>
    public int GetQueuedCount(string appName)
    {
        lock (_gate)
            return _waiting.TryGetValue(appName, out var waiting) ? waiting.Count : 0;
    }


    /// <summary>
    /// Takes an app online or offline. Messages for an offline app are queued; bringing it back
    /// online delivers them in the order they were sent.
    /// </summary>
    /// <param name="appName">The app name, matched case-insensitively.</param>
    /// <param name="online"><see langword="true"/> to take the app online; <see langword="false"/> to take it offline.</param>
    public void SetOnline(string appName, bool online)
    {
        var handlerCalls = new List<HandlerCall>();

        lock (_gate)
        {
            _onlineStatus[appName] = online;

            // Resuming delivers the app's waiting messages; a transport that delivers them on this
            // thread adds their handler calls to this batch.
            InBatch
            (
                handlerCalls,
                () => online
                    ? _transport.ResumeAsync(appName, CancellationToken.None)
                    : _transport.PauseAsync(appName, CancellationToken.None),
                $"{(online ? "resume" : "pause")} {appName}"
            );
        }

        InvokeHandlers(handlerCalls);
        NotifyChanged();
    }


    /// <summary>
    /// Registers a customer that already exists in the systems' databases, such as a seeded one, so
    /// <see cref="GetAccounts"/> offers it before any message about it has crossed the bus.
    /// </summary>
    /// <remarks>
    /// Registering the same customer number again replaces its fields. <see cref="ResetLog"/> keeps
    /// these registrations.
    /// </remarks>
    /// <param name="customerId">The shared customer number, such as <c>CUST0001</c>.</param>
    /// <param name="fields">The customer's canonical fields (for example <c>Name</c>, <c>Email</c>, <c>Phone</c>).</param>
    /// <exception cref="ArgumentException"><paramref name="customerId"/> is empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="customerId"/> or <paramref name="fields"/> is <see langword="null"/>.</exception>
    public void TrackExistingAccount(string customerId, IReadOnlyDictionary<string, string> fields)
    {
        ArgumentException.ThrowIfNullOrEmpty(customerId);
        ArgumentNullException.ThrowIfNull(fields);

        var record = new AccountRecord
        {
            CorrelationId = string.Empty,
            SourceApp = string.Empty,
            CustomerId = customerId,
            Status = "Active"
        };

        foreach (var kv in fields)
            record.Fields[kv.Key] = kv.Value;

        lock (_gate)
            _existingAccounts[customerId] = record;

        NotifyChanged();
    }


    /// <summary>
    /// Clears the message log and the account tracking, and drops pending timeouts, scheduled
    /// auto-responses and the queued counts. Messages still waiting in the transport from before the
    /// reset are dropped when they arrive. The bus provider does not change.
    /// </summary>
    public void ResetLog()
    {
        lock (_gate)
        {
            _busGeneration++;
            _entries.Clear();

            foreach (var cts in _pendingCreateCts.Values)
            {
                cts.Cancel();
                cts.Dispose();
            }

            _pendingCreateCts.Clear();
            _accountsByCorrelation.Clear();
            _accountsById.Clear();

            // Messages still waiting in the transport belong to the old log: drop them when they arrive.
            _resetSequence = _lastSequence;
            _diffs.Clear();
            _journal.Clear();

            foreach (var waiting in _waiting.Values)
                waiting.Clear();
        }

        NotifyChanged();
    }


    /// <summary>
    /// Publishes a message to every app that subscribes to <paramref name="topic"/>.
    /// </summary>
    /// <remarks>
    /// Each online subscriber logs the message and passes it to its connector; an offline subscriber
    /// queues it. The source app logs its own copy without acting on it. An <c>account.create</c>
    /// starts a 10-second wait for the matching <c>account.created</c>.
    /// </remarks>
    /// <param name="topic">The topic to publish.</param>
    /// <param name="sourceApp">The name of the publishing app.</param>
    /// <param name="correlationId">The correlation ID that links a request to its replies, or <see langword="null"/>.</param>
    /// <param name="fields">The payload, keyed by field name. Each subscriber receives its own copy.</param>
    /// <param name="isUserInitiated">
    /// <see langword="true"/> when a person triggered the message. Only user-initiated messages fire
    /// <see cref="AppConfig.AutoResponses"/>, which keeps replies from triggering further replies.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="fields"/> is <see langword="null"/>.</exception>
    public void Publish(
        string topic,
        string sourceApp,
        string? correlationId,
        Dictionary<string, string> fields,
        bool isUserInitiated = false
    )
    {
        if (fields is null) throw new ArgumentNullException(nameof(fields));

        if (!IsBusAvailable)
            return;

        PublishCore(topic, sourceApp, correlationId, fields, isUserInitiated, busGeneration: null);
    }


    // Publishes unless busGeneration is set and ResetLog has run since it was read: the check and the
    // publish share one hold of the lock, so a reset cannot slip in between.
    private void PublishCore(
        string topic,
        string sourceApp,
        string? correlationId,
        Dictionary<string, string> fields,
        bool isUserInitiated,
        int? busGeneration
    )
    {
        var handlerCalls = new List<HandlerCall>();

        lock (_gate)
        {
            if (busGeneration is { } generation && generation != _busGeneration)
                return;

            var now = _timeProvider.GetUtcNow();

            TrackAccountCreate(topic, sourceApp, correlationId, fields);

            var oldAccountFields = CaptureOldAccountFields(topic, correlationId, fields);

            var summary = BuildSummary(fields);
            var cssClass = _config.GetTopicCssClass(topic);

            AddEntry(
                new MonitorEntry
                {
                    Timestamp = now,
                    AppName = sourceApp,
                    Direction = MonitorDirection.Send,
                    Topic = topic,
                    CorrelationId = correlationId,
                    Summary = summary,
                    CssClass = cssClass
                }
            );

            ResolveAccountCreated(topic, correlationId, fields);
            UpdateAccountOnUpdated(topic, fields);

            var sequence = NextSequence(now);
            TrackDeliveries(topic, sequence, oldAccountFields);

            var envelope = new MessageEnvelope
            {
                Sequence = sequence,
                Topic = topic,
                SourceApp = sourceApp,
                CorrelationId = correlationId,
                Fields = new Dictionary<string, string>(fields),
                Timestamp = now,
                IsUserInitiated = isUserInitiated
            };

            _journal.Add(envelope);

            // Published under the lock, so the transport receives messages in sequence order.
            InBatch(handlerCalls, () => _transport.PublishAsync(envelope, CancellationToken.None), $"publish {topic}");
        }

        InvokeHandlers(handlerCalls);
        NotifyChanged();
    }


    /// <summary>
    /// Applies a message to <paramref name="sourceApp"/>'s own data through its connector, then
    /// publishes it. Use it for a message composed for a system outside that system's own UI (the
    /// app panel), so the sender ends up with the data it announces, as every subscriber does.
    /// </summary>
    /// <remarks>
    /// This mirrors how an auto-response is stored by the responding system before it is published:
    /// for example, a <c>Customer Created</c> sent from the ERP panel adds the customer to the ERP
    /// customer master. A fault in the source's handler is logged, and the message is still published.
    /// The tabs do not need this: they write their own database and then publish.
    /// </remarks>
    /// <param name="topic">The topic to publish.</param>
    /// <param name="sourceApp">The name of the publishing app.</param>
    /// <param name="correlationId">The correlation ID that links a request to its replies, or <see langword="null"/>.</param>
    /// <param name="fields">The payload, keyed by field name. The source and each subscriber receive their own copy.</param>
    /// <param name="isUserInitiated">
    /// <see langword="true"/> when a person triggered the message; see <see cref="Publish"/>.
    /// </param>
    /// <returns>A task that completes once the message is applied to the source and published.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="fields"/> is <see langword="null"/>.</exception>
    public async Task PublishAndApplyAsync(
        string topic,
        string sourceApp,
        string? correlationId,
        Dictionary<string, string> fields,
        bool isUserInitiated = false
    )
    {
        ArgumentNullException.ThrowIfNull(fields);

        Func<string, Dictionary<string, string>, Task>? sourceHandler;
        lock (_gate)
            _handlers.TryGetValue(sourceApp, out sourceHandler);

        if (sourceHandler is not null)
        {
            await ObserveAsync
            (
                () => sourceHandler(topic, new Dictionary<string, string>(fields)),
                $"{sourceApp} handler for its own {topic}"
            ).ConfigureAwait(false);
        }

        Publish(topic, sourceApp, correlationId, fields, isUserInitiated);
    }


    private void TrackAccountCreate(string topic, string sourceApp, string? correlationId, Dictionary<string, string> fields)
    {
        if (!string.Equals(topic, "account.create", StringComparison.Ordinal) ||
            string.IsNullOrEmpty(correlationId))
        {
            return;
        }

        var record = new AccountRecord { CorrelationId = correlationId, SourceApp = sourceApp, Status = "Pending" };
        foreach (var kv in fields) record.Fields[kv.Key] = kv.Value;
        _accountsByCorrelation[correlationId] = record;

        // A repeated correlation ID replaces the earlier wait; cancel it so it cannot fire for the new record.
        if (_pendingCreateCts.Remove(correlationId, out var previous))
        {
            previous.Cancel();
            previous.Dispose();
        }

        var cts = new CancellationTokenSource();
        _pendingCreateCts[correlationId] = cts;
        var token = cts.Token;
        Observe(() => WatchAccountCreateTimeoutAsync(correlationId, token), "account.create timeout");
    }


    private void ResolveAccountCreated(string topic, string? correlationId, Dictionary<string, string> fields)
    {
        if (!string.Equals(topic, "account.created", StringComparison.Ordinal) ||
            !fields.TryGetValue("CustomerId", out var customerId) ||
            string.IsNullOrEmpty(customerId))
        {
            return;
        }

        if (!string.IsNullOrEmpty(correlationId) &&
            _pendingCreateCts.TryGetValue(correlationId, out var cts))
        {
            cts.Cancel();
            cts.Dispose();
            _pendingCreateCts.Remove(correlationId);
        }

        AccountRecord? record = null;
        if (!string.IsNullOrEmpty(correlationId))
            _accountsByCorrelation.TryGetValue(correlationId, out record);

        // The number already belongs to another customer: the create failed, and the customer the
        // systems hold keeps its record.
        if (FindCustomerNumberOwner(customerId, record) is not null)
        {
            if (record is not null && record.CustomerId is null)
                record.Status = "Failed";

            return;
        }

        if (record is not null)
        {
            record.CustomerId = customerId;
            record.Status = "Active";
            foreach (var kv in fields) record.Fields[kv.Key] = kv.Value;
        }
        else
        {
            record = new AccountRecord
            {
                CorrelationId = correlationId ?? string.Empty,
                SourceApp = string.Empty,
                CustomerId = customerId,
                Status = "Active"
            };
            foreach (var kv in fields) record.Fields[kv.Key] = kv.Value;

            if (!string.IsNullOrEmpty(correlationId))
                _accountsByCorrelation[correlationId] = record;
        }

        _accountsById[customerId] = record;
    }


    // Caller holds _gate. For an account.updated, the customer's fields before the update; for an
    // account.created whose number already belongs to another customer, that customer's fields.
    private Dictionary<string, string>? CaptureOldAccountFields(
        string topic,
        string? correlationId,
        Dictionary<string, string> fields
    )
    {
        if (!fields.TryGetValue("CustomerId", out var id))
            return null;

        AccountRecord? existing = null;

        if (string.Equals(topic, "account.updated", StringComparison.Ordinal))
        {
            TryGetKnownAccount(id, out existing);
        }
        else if (string.Equals(topic, "account.created", StringComparison.Ordinal))
        {
            AccountRecord? request = null;
            if (!string.IsNullOrEmpty(correlationId))
                _accountsByCorrelation.TryGetValue(correlationId, out request);

            existing = FindCustomerNumberOwner(id, request);
        }

        return existing is null ? null : new Dictionary<string, string>(existing.Fields);
    }


    // Caller holds _gate. The customer that already holds customerId, unless it is the account
    // tracked for this same request (a repeated account.created for it).
    private AccountRecord? FindCustomerNumberOwner(string customerId, AccountRecord? request) =>
        TryGetKnownAccount(customerId, out var owner) && !ReferenceEquals(owner, request) ? owner : null;


    // The bus's own record of an account wins over the seeded one, the same precedence GetAccounts uses.
    private bool TryGetKnownAccount(string id, [NotNullWhen(true)] out AccountRecord? record) =>
        _accountsById.TryGetValue(id, out record) || _existingAccounts.TryGetValue(id, out record);


    private void UpdateAccountOnUpdated(string topic, Dictionary<string, string> fields)
    {
        if (!string.Equals(topic, "account.updated", StringComparison.Ordinal) ||
            !fields.TryGetValue("CustomerId", out var id) ||
            string.IsNullOrEmpty(id))
        {
            return;
        }

        if (!_accountsById.TryGetValue(id, out var record))
        {
            record = new AccountRecord
            {
                CorrelationId = string.Empty,
                SourceApp = string.Empty,
                CustomerId = id,
                Status = "Active"
            };

            // Start from the seeded values so later updates still diff the fields this one did not send.
            if (_existingAccounts.TryGetValue(id, out var seeded))
            {
                foreach (var kv in seeded.Fields) record.Fields[kv.Key] = kv.Value;
            }

            _accountsById[id] = record;
        }

        // An empty value changes nothing in any system (the connectors skip it), so the record keeps its value.
        foreach (var kv in fields.Where(field => ContactFields.IsSet(field.Value))) record.Fields[kv.Key] = kv.Value;
    }


    // Runs a transport call that may deliver messages on this thread with their handler calls
    // collected in handlerCalls. Caller holds _gate. A fault is logged, as for any background work.
    private void InBatch(List<HandlerCall> handlerCalls, Func<Task> start, string operation)
    {
        var previous = _deliveryBatch;
        _deliveryBatch = handlerCalls;
        try
        {
            Observe(start, operation);
        }
        finally
        {
            _deliveryBatch = previous;
        }
    }



    // The transport delivered a message to one subscribing app.
    private void OnMessageReceived(object? sender, MessageReceivedEventArgs e)
    {
        // Delivered on the thread that is publishing or resuming under the lock: join its batch.
        if (_gate.IsHeldByCurrentThread && _deliveryBatch is { } batch)
        {
            ReceiveEnvelope(e.App, e.Envelope, e.IsReplay, batch);
            return;
        }

        var handlerCalls = new List<HandlerCall>();
        bool logged;

        lock (_gate)
            logged = ReceiveEnvelope(e.App, e.Envelope, e.IsReplay, handlerCalls);

        if (!logged)
            return;

        InvokeHandlers(handlerCalls);
        NotifyChanged();
    }



    // Caller holds _gate. Returns false for a message published before the log was reset.
    private bool ReceiveEnvelope(string appName, MessageEnvelope envelope, bool isReplay, List<HandlerCall> handlerCalls)
    {
        if (envelope.Sequence <= _resetSequence)
            return false;

        var isQueued = _waiting.TryGetValue(appName, out var waiting) && waiting.Remove(envelope.Sequence);
        var app = _config.Apps.FirstOrDefault(a => string.Equals(a.Name, appName, StringComparison.OrdinalIgnoreCase));

        Receive(
            app, appName, envelope.Topic, envelope.SourceApp, envelope.CorrelationId,
            new Dictionary<string, string>(envelope.Fields), envelope.Timestamp, envelope.IsUserInitiated,
            TakeDiff(envelope.Sequence), isQueued, isReplay, handlerCalls
        );

        return true;
    }



    // Caller holds _gate. Notes which subscribers are offline, so their deliveries count as queued,
    // and keeps the old-to-new diff until every subscriber has received the message.
    private void TrackDeliveries(string topic, long sequence, Dictionary<string, string>? oldAccountFields)
    {
        var subscribers = _config.Apps
            .Where(a => a.Subscribes.Contains(topic))
            .Select(a => a.Name)
            .ToList();

        foreach (var offline in subscribers.Where(name => !IsOnlineCore(name)))
            WaitingFor(offline).Add(sequence);

        if (oldAccountFields is not null && subscribers.Count > 0)
            _diffs[sequence] = new PublishedDiff(oldAccountFields, subscribers.Count);
    }



    // Caller holds _gate. The account's fields before the message, for one more of its receivers.
    private Dictionary<string, string>? TakeDiff(long sequence)
    {
        if (!_diffs.TryGetValue(sequence, out var diff))
            return null;

        if (diff.Remaining <= 1)
            _diffs.Remove(sequence);
        else
            _diffs[sequence] = diff with { Remaining = diff.Remaining - 1 };

        return diff.OldFields;
    }



    // Caller holds _gate. Increasing across every topic, and seeded from the clock so the numbers
    // keep increasing across restarts against a broker that kept the earlier messages.
    private long NextSequence(DateTimeOffset now)
    {
        _lastSequence = Math.Max(_lastSequence + 1, now.ToUnixTimeMilliseconds() * 1000);
        return _lastSequence;
    }



    private HashSet<long> WaitingFor(string appName)
    {
        if (!_waiting.TryGetValue(appName, out var waiting))
        {
            waiting = new HashSet<long>();
            _waiting[appName] = waiting;
        }

        return waiting;
    }



    // Caller holds _gate. The one place that logs a delivery and decides its side effects, so a
    // message delivered from an offline system's queue reads and acts exactly as a live one: the
    // sender's own copy is marked self-originated and fires nothing, an account.updated keeps its
    // old-to-new diff, and only other systems' copies trigger auto-responses and connector handlers.
    private void Receive(
        AppConfig? app,
        string appName,
        string topic,
        string sourceApp,
        string? correlationId,
        Dictionary<string, string> fields,
        DateTimeOffset timestamp,
        bool isUserInitiated,
        Dictionary<string, string>? oldAccountFields,
        bool isQueued,
        bool isReplay,
        List<HandlerCall> handlerCalls
    )
    {
        var isSelfOrigin = string.Equals(appName, sourceApp, StringComparison.OrdinalIgnoreCase);

        AddEntry(
            new MonitorEntry
            {
                Timestamp = timestamp,
                AppName = appName,
                Direction = MonitorDirection.Receive,
                Topic = topic,
                CorrelationId = correlationId,
                Summary = isSelfOrigin
                    ? "Self-originated — no action taken"
                    : BuildReceiverSummary(appName, topic, fields, oldAccountFields) ?? BuildSummary(fields),
                CssClass = isSelfOrigin ? "topic-self" : _config.GetTopicCssClass(topic),
                IsQueued = isQueued,
                IsReplayed = isReplay
            }
        );

        if (isSelfOrigin)
            return;

        if (app is not null)
            TriggerAutoResponse(app, topic, correlationId, fields, isUserInitiated);

        if (!_handlers.TryGetValue(appName, out var handler))
            return;

        var copy = new Dictionary<string, string>(fields);

        // A replayed message waits behind the app's pending replies, as it did the first time.
        if (isReplay)
            Chain(appName, delay: null, () => handler(topic, copy), $"{appName} handler for replayed {topic}");
        else
            handlerCalls.Add(new HandlerCall(appName, handler, topic, copy));
    }


    private void TriggerAutoResponse(
        AppConfig app,
        string topic,
        string? correlationId,
        Dictionary<string, string> fields,
        bool isUserInitiated
    )
    {
        if (!isUserInitiated) return;

        var autoResponse = app.AutoResponses.FirstOrDefault(
            r => string.Equals(r.On, topic, StringComparison.Ordinal)
        );

        if (autoResponse is not null &&
            !string.Equals(autoResponse.Publish, topic, StringComparison.Ordinal))
        {
            var busGeneration = _busGeneration;

            // The delay starts now, but the reply waits for the app's earlier replies: an app answers
            // its requests in the order it received them.
            Chain
            (
                app.Name,
                Task.Delay(AutoResponseDelay, _timeProvider, CancellationToken.None),
                () => PublishAutoResponseAsync(autoResponse.Publish, app.Name, correlationId, fields, busGeneration),
                $"{app.Name} auto-response {autoResponse.Publish}"
            );
        }
    }


    private async Task WatchAccountCreateTimeoutAsync(string correlationId, CancellationToken ct)
    {
        try
        {
            await Task.Delay(AccountCreateTimeout, _timeProvider, ct).ConfigureAwait(false);

            var timedOut = false;
            lock (_gate)
            {
                if (_accountsByCorrelation.TryGetValue(correlationId, out var record) &&
                    string.Equals(record.Status, "Pending", StringComparison.Ordinal))
                {
                    record.Status = "Pending Create Finish";

                    AddEntry(
                        new MonitorEntry
                        {
                            Timestamp = _timeProvider.GetUtcNow(),
                            AppName = record.SourceApp,
                            Direction = MonitorDirection.Timeout,
                            Topic = "account.create",
                            CorrelationId = correlationId,
                            Summary = AccountCreateTimeoutSummary(),
                            CssClass = "topic-timeout"
                        }
                    );

                    timedOut = true;
                }
            }

            if (timedOut)
                NotifyChanged();
        }
        catch (OperationCanceledException)
        {
            // account.created arrived in time — no action needed
        }
    }


    /// <summary>
    /// The timeout entry's text, naming the apps configured to answer <c>account.create</c> and the
    /// <see cref="AccountCreateTimeout"/>.
    /// </summary>
    private string AccountCreateTimeoutSummary()
    {
        var responders = _config.Apps
            .Where(a => a.AutoResponses.Exists(r => string.Equals(r.On, "account.create", StringComparison.Ordinal)))
            .Select(a => a.Name)
            .ToList();
        var from = responders.Count == 0 ? string.Empty : " from " + string.Join(" or ", responders);
        var seconds = AccountCreateTimeout.TotalSeconds.ToString(CultureInfo.InvariantCulture);

        return $"No response{from} after {seconds}s — account creation pending";
    }


    private async Task PublishAutoResponseAsync(
        string responseTopic,
        string respondingApp,
        string? correlationId,
        Dictionary<string, string> originalFields,
        int busGeneration
    )
    {
        // The log was reset while the reply was waiting: the request it answers is gone.
        lock (_gate)
        {
            if (busGeneration != _busGeneration)
                return;
        }

        // The reply describes the same customer or order as the request, so the request's values
        // win. Generated defaults only fill fields the request left missing or empty.
        var merged = new Dictionary<string, string>(originalFields);
        foreach (var kv in GenerateDefaultFields(responseTopic))
        {
            if (!merged.TryGetValue(kv.Key, out var existing) || string.IsNullOrEmpty(existing))
                merged[kv.Key] = kv.Value;
        }

        // The responding system supplies the values it owns, such as the ERP's next free customer
        // number for account.created, in place of a generated placeholder.
        Func<string, Dictionary<string, string>, Task<IReadOnlyDictionary<string, string>>>? supplier;
        lock (_gate)
            _replyFieldSuppliers.TryGetValue(respondingApp, out supplier);

        if (supplier is not null)
        {
            foreach (var kv in await supplier(responseTopic, new Dictionary<string, string>(merged)).ConfigureAwait(false))
                merged[kv.Key] = kv.Value;
        }

        // Let the responding system store what it is about to announce before any other system
        // receives the reply.
        Func<string, Dictionary<string, string>, Task>? responderHandler;
        lock (_gate)
            _handlers.TryGetValue(respondingApp, out responderHandler);

        if (responderHandler is not null)
            await responderHandler(responseTopic, new Dictionary<string, string>(merged)).ConfigureAwait(false);

        // A reply carries the request's correlation ID. An app never answers its own request (a
        // self-originated copy fires no auto-response), so the reply always links back to another
        // app's request.
        PublishCore(responseTopic, respondingApp, correlationId, merged, isUserInitiated: false, busGeneration);
    }


    private Dictionary<string, string> GenerateDefaultFields(string topic)
    {
        var topicConfig = _config.GetTopic(topic);
        if (topicConfig is null) return new Dictionary<string, string>();

        var now = _timeProvider.GetUtcNow();
        var result = new Dictionary<string, string>();

        foreach (var field in topicConfig.Fields)
            result[field.Name] = PlaceholderResolver.Resolve(field.Default, now, Random.Shared);

        return result;
    }


    // Called after the bus lock is released, so a connector's synchronous work (context creation, the
    // first EF call) never runs under the lock, and one handler's fault cannot stop the others.
    private void InvokeHandlers(List<HandlerCall> handlerCalls)
    {
        foreach (var call in handlerCalls)
            Observe(() => call.Handler(call.Topic, call.Fields), $"{call.AppName} handler for {call.Topic}");
    }



    // Caller holds _gate. Keeps the singleton log bounded for a long-running demo.
    private void AddEntry(MonitorEntry entry)
    {
        _entries.Add(entry);

        if (_entries.Count > MaxEntries)
            _entries.RemoveRange(0, _entries.Count - MaxEntries);
    }



    // Starts the work inside the try, so a synchronous throw from it is logged the same way as a
    // faulted task, and the awaited task is always one this method started.
    // Caller holds _gate. Runs work after the app's chain so far, and after delay if one is given.
    // A failure is logged by Observe and does not stop the work queued behind it.
    [SuppressMessage("Usage", "VSTHRD003:Avoid awaiting foreign Tasks", Justification = "The chain awaits the tasks MonitorService itself queued for the app, and the app has no JoinableTaskFactory to deadlock.")]
    private void Chain(string appName, Task? delay, Func<Task> work, string operation)
    {
        var previous = _appChains.GetValueOrDefault(appName, Task.CompletedTask);
        var next = RunChainedAsync(previous, delay, work);
        _appChains[appName] = next;
        Observe(() => next, operation);
    }



    [SuppressMessage("Usage", "VSTHRD003:Avoid awaiting foreign Tasks", Justification = "The chain awaits the tasks MonitorService itself queued for the app, and the app has no JoinableTaskFactory to deadlock.")]
    private static async Task RunChainedAsync(Task previous, Task? delay, Func<Task> work)
    {
        if (delay is not null)
            await delay.ConfigureAwait(false);

        // WhenAny completes when previous does, faulted or not: its failure was logged already.
        await Task.WhenAny(previous).ConfigureAwait(false);
        await work().ConfigureAwait(false);
    }



    private void Observe(Func<Task> start, string operation) =>
        _ = ObserveAsync(start, operation);



    private async Task ObserveAsync(Func<Task> start, string operation)
    {
        try
        {
            await start().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogBackgroundFault(_logger, ex, operation);
        }
    }



    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Bus background work failed: {Operation}")]
    private static partial void LogBackgroundFault(ILogger logger, Exception exception, string operation);



    private void InitializeAppStatus()
    {
        foreach (var app in _config.Apps)
        {
            _onlineStatus[app.Name] = app.DefaultOnline;

            if (!app.DefaultOnline)
                Observe(() => _transport.PauseAsync(app.Name, CancellationToken.None), $"pause {app.Name}");
        }
    }


    private static AccountRecord CopyOf(AccountRecord source)
    {
        var copy = new AccountRecord
        {
            CorrelationId = source.CorrelationId,
            SourceApp = source.SourceApp,
            CustomerId = source.CustomerId,
            Status = source.Status
        };

        foreach (var kv in source.Fields)
            copy.Fields[kv.Key] = kv.Value;

        return copy;
    }


    private bool IsOnlineCore(string appName) =>
        !_onlineStatus.TryGetValue(appName, out var online) || online;


    // Invokes each subscriber on its own, so one throwing UI subscriber neither stops the others
    // nor propagates into the Publish / SetOnline / ResetLog call that raised the event (#165).
    private void NotifyChanged()
    {
        if (Volatile.Read(ref _onChanged) is not { } handlers)
            return;

        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler>())
        {
            try
            {
                handler(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                LogSubscriberFault(_logger, ex);
            }
        }
    }



    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "An OnChanged subscriber threw")]
    private static partial void LogSubscriberFault(ILogger logger, Exception exception);



    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "The {Provider} bus could not be started; publishing is disabled")]
    private static partial void LogBusUnavailable(ILogger logger, Exception exception, string provider);


    private static string? BuildReceiverSummary(
        string appName,
        string topic,
        Dictionary<string, string> fields,
        Dictionary<string, string>? oldFields = null
    )
    {
        if (string.Equals(topic, "account.created", StringComparison.Ordinal))
        {
            fields.TryGetValue("CustomerId", out var id);
            fields.TryGetValue("Name", out var name);

            // The number already belongs to another customer, so no system inserts this one.
            if (oldFields is not null)
            {
                oldFields.TryGetValue("Name", out var existingName);
                return $"Customer {id} already exists ({existingName ?? "?"}) — not created";
            }

            // The CRM keeps no pending account for its own Create Customer request: its connector
            // inserts a new account when the ERP's account.created arrives.
            if (string.Equals(appName, "CRM", StringComparison.OrdinalIgnoreCase))
                return $"Inserted new account — AccountNumber {id ?? "?"}: {name ?? "?"}";

            if (string.Equals(appName, "Data Warehouse", StringComparison.OrdinalIgnoreCase))
                return $"Inserted new record — Account {id ?? "?"}: {name ?? "?"}";
        }

        if (string.Equals(topic, "account.deactivated", StringComparison.Ordinal))
        {
            fields.TryGetValue("CustomerId", out var id);
            fields.TryGetValue("Name", out var name);
            return $"Customer {id ?? "?"} ({name ?? "?"}) marked inactive";
        }

        if (string.Equals(topic, "account.activated", StringComparison.Ordinal))
        {
            fields.TryGetValue("CustomerId", out var id);
            fields.TryGetValue("Name", out var name);
            return $"Customer {id ?? "?"} ({name ?? "?"}) re-activated";
        }

        if (string.Equals(topic, "account.updated", StringComparison.Ordinal) && oldFields is not null)
        {
            var changes = new List<string>();

            // An empty value changes nothing in any system (the connectors skip it), so it is no change.
            foreach (var kv in fields.Where(field => !string.Equals(field.Key, "CustomerId", StringComparison.Ordinal) && ContactFields.IsSet(field.Value)))
            {
                if (oldFields.TryGetValue(kv.Key, out var oldVal) &&
                    !string.Equals(oldVal, kv.Value, StringComparison.Ordinal))
                {
                    changes.Add($"{kv.Key}: \"{oldVal}\" → \"{kv.Value}\"");
                }
            }

            if (changes.Count > 0)
                return string.Join(", ", changes);
        }

        return null;
    }


    private static string BuildSummary(Dictionary<string, string> fields) =>
        string.Join(", ", fields.Select(kv => $"{kv.Key}: {kv.Value}"));



    private readonly record struct PublishedDiff(Dictionary<string, string> OldFields, int Remaining);



    private readonly record struct HandlerCall
    (
        string AppName,
        Func<string, Dictionary<string, string>, Task> Handler,
        string Topic,
        Dictionary<string, string> Fields
    );
}
