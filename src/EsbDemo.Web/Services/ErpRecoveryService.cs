using EsbDemo.Transport;
using EsbDemo.Web.Connectors;
using EsbDemo.Web.Data.Erp;

namespace EsbDemo.Web.Services;

/// <summary>
/// Backs up the ERP on a schedule, and drives the demo's crash and recovery: the ERP is restored to
/// its last backup, and the requests whose results were lost are replayed through the bus so each
/// gets the same customer or order number it had before.
/// </summary>
/// <remarks>
/// <para>
/// Recovery looks at the ERP's replies on the bus. The first <c>account.created</c> whose customer
/// number the ERP no longer has, and the first <c>order.placed</c> whose order number it no longer
/// has, mark where its lost work starts. Each reply carries its request's correlation ID, which
/// leads to the request. Everything the ERP subscribes to is replayed to it from the earlier of the
/// two requests, in the original order, so it mints the same numbers again.
/// </para>
/// <para>
/// Changes the ERP received after the backup but before the first lost number (an update to an
/// existing customer, say) carry no number to find, and are not replayed.
/// </para>
/// </remarks>
public sealed class ErpRecoveryService : IDisposable
{
    /// <summary>The app whose crash and recovery the service drives.</summary>
    public const string Erp = "ERP";



    /// <summary>The configuration key of the interval between backups.</summary>
    public const string IntervalKey = "Erp:SnapshotInterval";



    private static readonly ReplyKind[] Kinds =
    [
        new("account.create", "account.created", "CustomerId"),
        new("order.place", "order.placed", "OrderId")
    ];



    private readonly MonitorService _monitor;
    private readonly ErpConnector _erp;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ITimer? _timer;
    private ErpSnapshot? _snapshot;



    /// <summary>
    /// Initializes a new instance of the <see cref="ErpRecoveryService"/> class.
    /// </summary>
    /// <param name="monitor">The bus, for the published messages, taking the ERP offline and replaying.</param>
    /// <param name="erp">The ERP, to back up and restore.</param>
    /// <param name="timeProvider">The clock that schedules the backups.</param>
    /// <param name="configuration">The app's settings: <c>Erp:SnapshotInterval</c>, 15 minutes when unset.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The interval is not positive.</exception>
    public ErpRecoveryService(MonitorService monitor, ErpConnector erp, TimeProvider timeProvider, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        ArgumentNullException.ThrowIfNull(erp);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(configuration);
        _monitor = monitor;
        _erp = erp;
        _timeProvider = timeProvider;
        SnapshotInterval = configuration.GetValue(IntervalKey, TimeSpan.FromMinutes(15));
        if (SnapshotInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException
            (
                nameof(configuration),
                SnapshotInterval,
                $"{IntervalKey} must be positive."
            );
        }
    }



    /// <summary>Raised after a backup, a crash or a recovery.</summary>
    public event EventHandler? Changed;



    /// <summary>Gets the interval between scheduled backups.</summary>
    public TimeSpan SnapshotInterval { get; }



    /// <summary>Gets when the last backup was taken, or <see langword="null"/> before the first.</summary>
    public DateTimeOffset? LastSnapshotAt => _snapshot?.TakenAt;



    /// <summary>Gets a value indicating whether the ERP has crashed and is not recovered yet.</summary>
    public bool IsCrashed { get; private set; }



    /// <summary>Gets what the last recovery found and replayed, or <see langword="null"/> before the first.</summary>
    public RecoveryReport? LastRecovery { get; private set; }



    /// <summary>
    /// Takes the first backup and schedules the next ones every <see cref="SnapshotInterval"/>.
    /// </summary>
    /// <returns>A task that completes once the first backup is taken.</returns>
    public async Task StartAsync()
    {
        await TakeSnapshotAsync().ConfigureAwait(false);
        _timer ??= _timeProvider.CreateTimer(_ => StartScheduledSnapshot(), state: null, SnapshotInterval, SnapshotInterval);
    }



    // The timer's callback: starts a backup and does not wait for it. A scheduled backup that fails is
    // dropped, and the next tick takes a new one.
    private void StartScheduledSnapshot() => _ = TakeSnapshotAsync();



    /// <summary>Backs up the ERP now. Skipped while it is crashed, as its database is down.</summary>
    /// <returns>A task that completes once the backup is taken.</returns>
    public async Task TakeSnapshotAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (IsCrashed)
                return;

            _snapshot = await _erp.TakeSnapshotAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }



    /// <summary>
    /// Crashes the ERP: it goes offline, so its messages wait on the bus, and its database is
    /// restored to the last backup, losing everything since.
    /// </summary>
    /// <returns>A task that completes once the ERP holds only the last backup.</returns>
    /// <exception cref="InvalidOperationException">No backup has been taken yet.</exception>
    public async Task CrashAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var snapshot = _snapshot ?? throw new InvalidOperationException("The ERP has no backup to restore yet.");
            _monitor.SetOnline(Erp, online: false);
            await _erp.RestoreAsync(snapshot).ConfigureAwait(false);
            IsCrashed = true;
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }



    /// <summary>
    /// Recovers the ERP: replays to it every message from the first request whose numbered result
    /// it lost, then brings it back online.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the replay.</param>
    /// <returns>What was lost and replayed. The ERP's new replies arrive after this returns; see <see cref="Verify"/>.</returns>
    public async Task<RecoveryReport> RecoverAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        RecoveryReport report;
        try
        {
            var published = _monitor.GetPublished();
            var startSequence = _monitor.LastSequence;
            var held = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
            {
                ["account.created"] = await _erp.GetCustomerNumbersAsync().ConfigureAwait(false),
                ["order.placed"] = await _erp.GetOrderNumbersAsync().ConfigureAwait(false)
            };

            var lost = Kinds
                .SelectMany(kind => LostReplies(published, kind, held[kind.Reply]))
                .OrderBy(l => l.RequestSequence)
                .ToList();

            var replayed = 0;
            long? from = lost.Count == 0 ? null : lost[0].RequestSequence;
            if (from is { } first)
                replayed = await _monitor.ReplayAsync(Erp, first, cancellationToken).ConfigureAwait(false);

            _monitor.SetOnline(Erp, online: true);
            IsCrashed = false;
            report = new RecoveryReport(from, replayed, startSequence, lost);
            LastRecovery = report;
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return report;
    }



    /// <summary>
    /// Compares each lost reply of the last recovery with the reply the ERP gave its request when it
    /// was replayed.
    /// </summary>
    /// <returns>One check per lost reply; empty before the first recovery.</returns>
    public IReadOnlyList<RecoveryCheck> Verify()
    {
        if (LastRecovery is not { } recovery)
            return [];

        var replies = _monitor
            .GetPublished()
            .Where(e => e.Sequence > recovery.StartSequence && IsErpReply(e))
            .ToList();

        return recovery.Lost
            .Select
            (
                lost =>
                {
                    var again = replies.Find
                    (
                        e => string.Equals(e.Topic, lost.Topic, StringComparison.Ordinal) &&
                             string.Equals(e.CorrelationId, lost.CorrelationId, StringComparison.Ordinal)
                    );
                    return new RecoveryCheck(lost, again?.Fields.GetValueOrDefault(lost.Field));
                }
            )
            .ToList();
    }



    /// <inheritdoc/>
    public void Dispose()
    {
        _timer?.Dispose();
        _gate.Dispose();
    }



    // The kind's replies from the first one whose number the ERP no longer holds, each with the
    // request it answered. A reply with no request on the bus (a customer added in the ERP itself)
    // cannot be replayed and is left out.
    private static IEnumerable<LostReply> LostReplies(IReadOnlyList<MessageEnvelope> published, ReplyKind kind, IReadOnlySet<string> held)
    {
        var lostStarted = false;

        foreach (var reply in published.Where(e => IsErpReply(e) && string.Equals(e.Topic, kind.Reply, StringComparison.Ordinal)))
        {
            if (!reply.Fields.TryGetValue(kind.Field, out var number))
                continue;

            lostStarted |= !held.Contains(number);
            if (!lostStarted)
                continue;

            var request = published.LastOrDefault
            (
                e => e.Sequence < reply.Sequence &&
                     string.Equals(e.Topic, kind.Request, StringComparison.Ordinal) &&
                     string.Equals(e.CorrelationId, reply.CorrelationId, StringComparison.Ordinal)
            );

            if (request is not null)
                yield return new LostReply(kind.Reply, kind.Field, reply.CorrelationId!, number, request.Sequence);
        }
    }



    private static bool IsErpReply(MessageEnvelope envelope) =>
        string.Equals(envelope.SourceApp, Erp, StringComparison.OrdinalIgnoreCase) && envelope.CorrelationId is not null;



    private sealed record ReplyKind(string Request, string Reply, string Field);
}
