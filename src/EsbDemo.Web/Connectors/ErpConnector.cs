using EsbDemo.Web.Data.Erp;
using EsbDemo.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace EsbDemo.Web.Connectors;

/// <summary>
/// Translates between the ERP's internal data model and the ESB's canonical message format.
/// Outbound: maps ERP fields (CustNum, ClosedDate semantics) → ESB fields (CustomerId, status events).
/// Inbound:  maps ESB fields → ERP fields (Email→Email, account.deactivated→ClosedDate, etc.)
///           and updates the ERP database.
/// </summary>
public sealed class ErpConnector
{
    private readonly MonitorService _monitor;
    private readonly IDbContextFactory<ErpDbContext> _dbFactory;
    private readonly TimeProvider _timeProvider;

    // Serializes picking and saving new customer numbers: the customer master is shared by every
    // session and by the auto-response, so two new customers never get the same number.
    private static readonly SemaphoreSlim NewCustomerGate = new(1, 1);

    // The same for order numbers.
    private static readonly SemaphoreSlim NewOrderGate = new(1, 1);


    /// <summary>Fired after an inbound ESB message updates the ERP database.</summary>
    public event EventHandler? DataChanged;


    /// <summary>
    /// Initializes a new instance of the <see cref="ErpConnector"/> class and registers its inbound handler
    /// with <paramref name="monitor"/> under the app name <c>ERP</c>.
    /// </summary>
    /// <param name="monitor">The bus monitor that delivers messages to the ERP system.</param>
    /// <param name="dbFactory">Creates the short-lived context each inbound message uses to reach the ERP database.</param>
    /// <param name="timeProvider">The clock that stamps the rows an inbound message creates or changes.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="monitor"/>, <paramref name="dbFactory"/> or <paramref name="timeProvider"/> is <see langword="null"/>.
    /// </exception>
    public ErpConnector(MonitorService monitor, IDbContextFactory<ErpDbContext> dbFactory, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        ArgumentNullException.ThrowIfNull(dbFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _monitor = monitor;
        _dbFactory = dbFactory;
        _timeProvider = timeProvider;
        monitor.RegisterHandler("ERP", HandleInboundAsync);
        monitor.RegisterReplyFieldSupplier("ERP", SupplyReplyFieldsAsync);
    }


    /// <summary>
    /// Adds a new customer to the ERP customer master under the next free customer number.
    /// </summary>
    /// <remarks>
    /// The number is picked from the database while no other new customer is being saved, and is
    /// written to <see cref="CustMast.CustNum"/> of <paramref name="cust"/>.
    /// </remarks>
    /// <param name="cust">The customer to add; its <see cref="CustMast.CustNum"/> is replaced.</param>
    /// <returns>A task that completes once the customer is saved.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cust"/> is <see langword="null"/>.</exception>
    public async Task AddWithNextFreeNumberAsync(CustMast cust)
    {
        ArgumentNullException.ThrowIfNull(cust);

        await NewCustomerGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var db = await _dbFactory.CreateDbContextAsync().ConfigureAwait(false);
            await using var dbDisposal = db.ConfigureAwait(false);

            cust.CustNum = NextFreeCustNum(await db.CustMast.Select(c => c.CustNum).ToListAsync().ConfigureAwait(false));
            await db.CustMast.AddAsync(cust).ConfigureAwait(false);
            await db.SaveChangesAsync().ConfigureAwait(false);
        }
        finally
        {
            NewCustomerGate.Release();
        }
    }


    /// <summary>
    /// Returns the lowest <c>ERP-nnnn</c> order number, from one past the count of
    /// <paramref name="taken"/>, that is not in <paramref name="taken"/>.
    /// </summary>
    /// <param name="taken">The order numbers already in use.</param>
    /// <returns>The next free order number.</returns>
    internal static string NextFreeOrderId(IEnumerable<string> taken)
    {
        var used = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
        var nextNum = used.Count + 1;
        while (used.Contains($"ERP-{nextNum:D4}"))
            nextNum++;

        return $"ERP-{nextNum:D4}";
    }


    /// <summary>
    /// Copies every customer and order, as the backup <see cref="RestoreAsync"/> puts back.
    /// </summary>
    /// <returns>The snapshot, stamped with the current time.</returns>
    public async Task<ErpSnapshot> TakeSnapshotAsync()
    {
        var db = await _dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        await using var dbDisposal = db.ConfigureAwait(false);

        var customers = await db.CustMast.AsNoTracking().ToListAsync().ConfigureAwait(false);
        var orders = await db.Orders.AsNoTracking().ToListAsync().ConfigureAwait(false);
        return new ErpSnapshot(_timeProvider.GetUtcNow(), customers, orders);
    }


    /// <summary>
    /// Replaces every customer and order with the ones in <paramref name="snapshot"/>, as restoring
    /// the ERP's database from a backup does: everything since the snapshot is lost.
    /// </summary>
    /// <param name="snapshot">The snapshot to restore.</param>
    /// <returns>A task that completes once the ERP holds exactly the snapshot.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="snapshot"/> is <see langword="null"/>.</exception>
    public async Task RestoreAsync(ErpSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        await NewCustomerGate.WaitAsync().ConfigureAwait(false);
        await NewOrderGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var db = await _dbFactory.CreateDbContextAsync().ConfigureAwait(false);
            await using var dbDisposal = db.ConfigureAwait(false);

            db.CustMast.RemoveRange(await db.CustMast.ToListAsync().ConfigureAwait(false));
            db.Orders.RemoveRange(await db.Orders.ToListAsync().ConfigureAwait(false));
            await db.SaveChangesAsync().ConfigureAwait(false);

            await db.CustMast.AddRangeAsync(snapshot.Customers.Select(Copy)).ConfigureAwait(false);
            await db.Orders.AddRangeAsync(snapshot.Orders.Select(Copy)).ConfigureAwait(false);
            await db.SaveChangesAsync().ConfigureAwait(false);
        }
        finally
        {
            NewOrderGate.Release();
            NewCustomerGate.Release();
        }

        DataChanged?.Invoke(this, EventArgs.Empty);
    }


    /// <summary>Returns the customer numbers the ERP holds.</summary>
    /// <returns>The customer numbers, compared case-insensitively.</returns>
    public async Task<IReadOnlySet<string>> GetCustomerNumbersAsync()
    {
        var db = await _dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        await using var dbDisposal = db.ConfigureAwait(false);

        var numbers = await db.CustMast.Select(c => c.CustNum).ToListAsync().ConfigureAwait(false);
        return numbers.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }


    /// <summary>Returns the order numbers the ERP holds.</summary>
    /// <returns>The order numbers, compared case-insensitively.</returns>
    public async Task<IReadOnlySet<string>> GetOrderNumbersAsync()
    {
        var db = await _dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        await using var dbDisposal = db.ConfigureAwait(false);

        var numbers = await db.Orders.Select(o => o.OrderId).ToListAsync().ConfigureAwait(false);
        return numbers.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }


    /// <summary>
    /// Returns the lowest <c>CUSTnnnn</c> number, from one past the count of <paramref name="taken"/>,
    /// that is not in <paramref name="taken"/>.
    /// </summary>
    /// <param name="taken">The customer numbers already in use.</param>
    /// <returns>The next free customer number.</returns>
    internal static string NextFreeCustNum(IEnumerable<string> taken)
    {
        var used = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
        var nextNum = used.Count + 1;
        while (used.Contains($"CUST{nextNum:D4}"))
            nextNum++;

        return $"CUST{nextNum:D4}";
    }


    // ── Outbound: ERP → ESB ──────────────────────────────────────────────

    /// <summary>Translates an ERP customer update to the ESB <c>account.updated</c> event.</summary>
    public void PublishAccountUpdated(CustMast cust)
    {
        ArgumentNullException.ThrowIfNull(cust);
        _monitor.Publish(
            topic: "account.updated",
            sourceApp: "ERP",
            correlationId: cust.CustNum,
            fields: new Dictionary<string, string>
            {
                // ERP CustNum is their customer identifier → ESB CustomerId
                ["CustomerId"] = cust.CustNum,
                ["Name"]       = cust.Name
            }
            .AddIfSet("Email", cust.Email)
            .AddIfSet("Phone", cust.Phone),
            isUserInitiated: true
        );
    }

    /// <summary>
    /// Translates an ERP status change to <c>account.deactivated</c> or <c>account.activated</c>.
    /// ERP stores status as ClosedDate (null = active, non-null = inactive);
    /// the ESB uses separate named events.
    /// </summary>
    /// <param name="cust">The customer record after the status change was applied.</param>
    /// <param name="wasActive">Whether the account was active before the change.</param>
    public void PublishStatusChanged(CustMast cust, bool wasActive)
    {
        ArgumentNullException.ThrowIfNull(cust);

        // wasActive=true  → just set ClosedDate → publish account.deactivated
        // wasActive=false → just cleared ClosedDate → publish account.activated
        var topic = wasActive ? "account.deactivated" : "account.activated";

        _monitor.Publish(
            topic: topic,
            sourceApp: "ERP",
            correlationId: cust.CustNum,
            fields: new Dictionary<string, string>
            {
                ["CustomerId"] = cust.CustNum,
                ["Name"]       = cust.Name
            },
            isUserInitiated: true
        );
    }

    /// <summary>
    /// Publishes <c>account.created</c> when a customer is added directly in ERP.
    /// ERP already owns the record — it notifies other systems rather than requesting creation.
    /// </summary>
    public void PublishNew(CustMast cust)
    {
        ArgumentNullException.ThrowIfNull(cust);
        _monitor.Publish(
            topic: "account.created",
            sourceApp: "ERP",
            correlationId: cust.CustNum,
            fields: new Dictionary<string, string>
            {
                ["CustomerId"] = cust.CustNum,
                ["Name"]       = cust.Name
            }
            .AddIfSet("Email", cust.Email)
            .AddIfSet("Phone", cust.Phone),
            isUserInitiated: true
        );
    }


    // ── Inbound: ESB → ERP ───────────────────────────────────────────────

    private async Task HandleInboundAsync(string topic, Dictionary<string, string> fields)
    {
        if (!fields.TryGetValue("CustomerId", out var customerId) || string.IsNullOrEmpty(customerId))
            return;

        var db = await _dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        await using var dbDisposal = db.ConfigureAwait(false);

        // ERP identifies customers by CustNum, which equals the ESB's CustomerId
        var cust = await db.CustMast.FirstOrDefaultAsync(
            c => c.CustNum == customerId
        ).ConfigureAwait(false);

        if (cust is null)
        {
            // Only reached for a Customer Created sent from the ERP app panel (the auto-response has
            // already stored its customer): store the customer it announces.
            if (string.Equals(topic, "account.created", StringComparison.Ordinal))
                await CreateFromEsbAsync(db, customerId, fields).ConfigureAwait(false);

            return;
        }

        if (string.Equals(topic, "account.updated", StringComparison.Ordinal))
        {
            // ESB canonical field names map directly to ERP field names here
            if (fields.TryGetSet("Name",  out var name))  cust.Name  = name;
            if (fields.TryGetSet("Email", out var email)) cust.Email = email;
            if (fields.TryGetSet("Phone", out var phone)) cust.Phone = phone;
            cust.ModDate = _timeProvider.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync().ConfigureAwait(false);
            DataChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (string.Equals(topic, "account.deactivated", StringComparison.Ordinal))
        {
            // ESB account.deactivated → ERP sets ClosedDate (their way of marking inactive)
            cust.ClosedDate = _timeProvider.GetUtcNow().UtcDateTime;
            cust.ModDate    = _timeProvider.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync().ConfigureAwait(false);
            DataChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (string.Equals(topic, "account.activated", StringComparison.Ordinal))
        {
            // ESB account.activated → ERP clears ClosedDate (their way of marking active)
            cust.ClosedDate = null;
            cust.ModDate    = _timeProvider.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync().ConfigureAwait(false);
            DataChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // The ERP answers account.create with account.created: it adds the requested customer under its
    // next free number and announces that number, so the reply never carries a number in use. It
    // answers order.place with order.placed in the same way, under its next free order number.
    private async Task<IReadOnlyDictionary<string, string>> SupplyReplyFieldsAsync(string topic, Dictionary<string, string> fields)
    {
        if (string.Equals(topic, "order.placed", StringComparison.Ordinal))
            return await AddOrderAsync(fields).ConfigureAwait(false);

        if (!string.Equals(topic, "account.created", StringComparison.Ordinal))
            return new Dictionary<string, string>();

        fields.TryGetValue("Name", out var name);
        fields.TryGetSet("Email", out var email);
        fields.TryGetSet("Phone", out var phone);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var cust = new CustMast
        {
            CustNum = string.Empty,
            Name    = name ?? string.Empty,
            Email   = email,
            Phone   = phone,
            AddDate = now,
            ModDate = now
        };

        await AddWithNextFreeNumberAsync(cust).ConfigureAwait(false);
        DataChanged?.Invoke(this, EventArgs.Empty);

        return new Dictionary<string, string> { ["CustomerId"] = cust.CustNum };
    }

    private async Task<IReadOnlyDictionary<string, string>> AddOrderAsync(Dictionary<string, string> fields)
    {
        var order = new ErpOrder
        {
            OrderRef   = fields.GetValueOrDefault("OrderRef"),
            CustomerId = fields.GetValueOrDefault("CustomerId"),
            Amount     = fields.GetValueOrDefault("Amount"),
            AddDate    = _timeProvider.GetUtcNow().UtcDateTime
        };

        await NewOrderGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var db = await _dbFactory.CreateDbContextAsync().ConfigureAwait(false);
            await using var dbDisposal = db.ConfigureAwait(false);

            order.OrderId = NextFreeOrderId(await db.Orders.Select(o => o.OrderId).ToListAsync().ConfigureAwait(false));
            await db.Orders.AddAsync(order).ConfigureAwait(false);
            await db.SaveChangesAsync().ConfigureAwait(false);
        }
        finally
        {
            NewOrderGate.Release();
        }

        DataChanged?.Invoke(this, EventArgs.Empty);
        return new Dictionary<string, string> { ["OrderId"] = order.OrderId };
    }


    private static CustMast Copy(CustMast c) =>
        new()
        {
            CustNum = c.CustNum, Name = c.Name, Email = c.Email, Phone = c.Phone, CustType = c.CustType,
            ClosedDate = c.ClosedDate, Terms = c.Terms, CreditLim = c.CreditLim, SalesRep = c.SalesRep,
            AddDate = c.AddDate, ModDate = c.ModDate
        };


    private static ErpOrder Copy(ErpOrder o) =>
        new() { OrderId = o.OrderId, OrderRef = o.OrderRef, CustomerId = o.CustomerId, Amount = o.Amount, AddDate = o.AddDate };


    /// <summary>Adds the customer announced by an ERP <c>account.created</c> sent from the app panel.</summary>
    private async Task CreateFromEsbAsync(ErpDbContext db, string customerId, Dictionary<string, string> fields)
    {
        fields.TryGetValue("Name",  out var name);
        fields.TryGetSet("Email", out var email);
        fields.TryGetSet("Phone", out var phone);

        var cust = new CustMast
        {
            CustNum = customerId,
            Name    = name ?? customerId,
            Email   = email,
            Phone   = phone,
            AddDate = _timeProvider.GetUtcNow().UtcDateTime,
            ModDate = _timeProvider.GetUtcNow().UtcDateTime
        };
        await db.CustMast.AddAsync(cust).ConfigureAwait(false);
        await db.SaveChangesAsync().ConfigureAwait(false);
        DataChanged?.Invoke(this, EventArgs.Empty);
    }
}
