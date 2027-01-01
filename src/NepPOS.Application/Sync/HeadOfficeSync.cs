using NepPOS.Application.Licensing;
using NepPOS.Contracts.Sync;

namespace NepPOS.Application.Sync;

/// <summary>
/// This register's link to Head Office, made once with an activation code (Manage → Head Office).
/// The API key is kept encrypted on disk; it is plain only in memory.
/// </summary>
public sealed record HeadOfficeConnection(
    string BaseUrl,
    Guid TenantId,
    string TenantName,
    Guid StoreId,
    string StoreCode,
    string StoreName,
    string RegisterCode,
    string ApiKey,
    DateTime ConnectedUtc);

/// <summary>Loads, saves and forgets the connection. Null = not connected.</summary>
public interface IHeadOfficeConnectionStore
{
    HeadOfficeConnection? Load();
    void Save(HeadOfficeConnection connection);
    void Clear();
}

/// <summary>Why a call to Head Office didn't work, in terms a person can act on.</summary>
public enum HeadOfficeProblem
{
    /// <summary>No internet, wrong address, Head Office down, or no answer in time. Try again later.</summary>
    Unreachable,

    /// <summary>Head Office no longer accepts this register's key (revoked). Connect again with a new code.</summary>
    Unauthorized,

    /// <summary>Head Office answered but refused the request (e.g. a used activation code).</summary>
    Refused
}

public sealed class HeadOfficeException : Exception
{
    public HeadOfficeException(HeadOfficeProblem problem, string message, Exception? inner = null) : base(message, inner)
    {
        Problem = problem;
    }

    public HeadOfficeProblem Problem { get; }
}

/// <summary>The Head Office API as the register uses it. Throws <see cref="HeadOfficeException"/> when it can't.</summary>
public interface IHeadOfficeClient
{
    Task<ActivateResponse> ActivateAsync(string baseUrl, ActivateRequest request, CancellationToken cancellationToken = default);
    Task<SyncEventsResponse> SendEventsAsync(HeadOfficeConnection connection, IReadOnlyList<SyncEvent> events, CancellationToken cancellationToken = default);
    Task<HeartbeatResponse> HeartbeatAsync(HeadOfficeConnection connection, CancellationToken cancellationToken = default);

    /// <summary>
    /// The owner's customers, accounts and gift card changes from other registers and the website after
    /// <paramref name="after"/> (GET /api/v1/sync/shared).
    /// </summary>
    Task<SharedEventsResponse> GetSharedAsync(HeadOfficeConnection connection, SharedCursor after, CancellationToken cancellationToken = default) =>
        Task.FromResult(new SharedEventsResponse(Array.Empty<SharedEvent>(), after.Registers, false, after.Website));

    /// <summary>
    /// A sale made on another register of the business, by its receipt's register part ("002") and invoice number, with
    /// what has come back from it on every register (GET /api/v1/sync/sales/find). Null when Head Office has no such sale.
    /// </summary>
    Task<FoundSaleResponse?> FindSaleAsync(HeadOfficeConnection connection, string registerPart, long invoiceNumber,
        CancellationToken cancellationToken = default) => Task.FromResult<FoundSaleResponse?>(null);

    /// <summary>Publishes this store's QR menu (POST /api/v1/sync/menu); the answer has the store's QR address.</summary>
    Task<NepPOS.Contracts.Orders.QrMenuPublished> PublishMenuAsync(HeadOfficeConnection connection, NepPOS.Contracts.Orders.QrMenuV1 menu,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This Head Office client can't publish a QR menu.");

    /// <summary>Takes this store's QR menu offline (DELETE /api/v1/sync/menu): phones say to order at the counter.</summary>
    Task PauseMenuAsync(HeadOfficeConnection connection, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>This store's support tickets and their answers, newest first (GET /api/v1/sync/support).</summary>
    Task<IReadOnlyList<NepPOS.Contracts.Support.SupportTicketRow>> GetSupportTicketsAsync(HeadOfficeConnection connection,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<NepPOS.Contracts.Support.SupportTicketRow>>(Array.Empty<NepPOS.Contracts.Support.SupportTicketRow>());

    /// <summary>Adds more to one of this store's tickets (POST /api/v1/sync/support/{id}/reply).</summary>
    Task ReplyToSupportAsync(HeadOfficeConnection connection, Guid ticketId, string text, string? author,
        CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>A customer's sales on every register of the business in a time (GET /api/v1/sync/customers/{id}/sales).</summary>
    Task<CustomerSalesResponse?> GetCustomerSalesAsync(HeadOfficeConnection connection, Guid customerId, DateTimeOffset fromUtc,
        DateTimeOffset toUtc, CancellationToken cancellationToken = default) => Task.FromResult<CustomerSalesResponse?>(null);

    /// <summary>Where these website orders are now at Head Office (only those moved on from Placed): POST /api/v1/sync/orders/statuses.</summary>
    Task<IReadOnlyList<NepPOS.Contracts.Orders.WebOrderStatusV1>> GetOrderStatusesAsync(HeadOfficeConnection connection, IReadOnlyList<Guid> orderIds,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<NepPOS.Contracts.Orders.WebOrderStatusV1>>(Array.Empty<NepPOS.Contracts.Orders.WebOrderStatusV1>());

    /// <summary>Product pictures added or changed after <paramref name="after"/> (GET /api/v1/sync/images), oldest first.</summary>
    Task<NepPOS.Contracts.Catalog.CatalogImageChanges> GetPictureChangesAsync(HeadOfficeConnection connection, long after,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new NepPOS.Contracts.Catalog.CatalogImageChanges(Array.Empty<NepPOS.Contracts.Catalog.CatalogImage>(), after, false));

    /// <summary>One product's picture (GET /api/v1/sync/images/{productId}); null when it has none any more.</summary>
    Task<byte[]?> DownloadPictureAsync(HeadOfficeConnection connection, Guid productId, CancellationToken cancellationToken = default) =>
        Task.FromResult<byte[]?>(null);

    /// <summary>The owner's stores (GET /api/v1/sync/stores), for sending transfers.</summary>
    Task<IReadOnlyList<NepPOS.Contracts.Orders.StoreRef>> GetStoresAsync(HeadOfficeConnection connection, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<NepPOS.Contracts.Orders.StoreRef>>(Array.Empty<NepPOS.Contracts.Orders.StoreRef>());

    /// <summary>
    /// Sends a product's picture for the website (PUT /api/v1/catalog/products/{productId}/image).
    /// Returns false when Head Office already had this exact picture.
    /// </summary>
    Task<bool> UploadProductImageAsync(HeadOfficeConnection connection, Guid productId, byte[] picture, string contentType,
        CancellationToken cancellationToken = default) => Task.FromResult(false);
}

/// <summary>
/// Brings product pictures chosen on the business's other tills to this one (through Head Office), so a product shows
/// the same picture everywhere. Returns how many it saved.
/// </summary>
public interface IProductPictureSync
{
    Task<int> PullAsync(CancellationToken cancellationToken = default);
}

/// <summary>Where pictures that came from Head Office are kept on this PC (they are never sent back up).</summary>
public static class ProductPictureFolders
{
    public static string FromHeadOffice => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NepPOS", "Pictures", "From Head Office");

    /// <summary>True for a picture this till downloaded (not one chosen here).</summary>
    public static bool IsDownloaded(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var full = Path.GetFullPath(path.Trim().Trim('"'));
            return full.StartsWith(Path.GetFullPath(FromHeadOffice) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}

/// <summary>
/// Once per register: queues every product and staff member so the store's other tills get the full list
/// (the first time this version runs). Returns true when it queued them.
/// </summary>
public interface ITillSharingStarter
{
    Task<bool> SendEverythingOnceAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Puts stock levels that changed since they were last sent into the outbox (a <c>stock.changed</c> event per product),
/// so Head Office (and the website) know what's on the shelf. Run before sending the outbox.
/// </summary>
public interface IStockPublisher
{
    /// <summary>Returns how many products were queued (at most <paramref name="max"/> per run).</summary>
    Task<int> QueueChangesAsync(int max = 500, CancellationToken cancellationToken = default);
}

/// <summary>
/// Where this register keeps what other registers shared (customers, account lines, gift card movements)
/// and how far through Head Office's list it has read.
/// </summary>
public interface ISharedDataStore
{
    /// <summary>Head Office's numbers of the last shared events applied here (0 = none yet).</summary>
    Task<SharedCursor> GetCursorAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies the events (skipping any already here) and moves the cursor to <paramref name="next"/>,
    /// in one save. Returns how many changed something.
    /// </summary>
    Task<int> ApplyAsync(IReadOnlyList<SharedEvent> events, SharedCursor next, CancellationToken cancellationToken = default);

    /// <summary>The website orders still open here (to ask Head Office where they are now).</summary>
    Task<IReadOnlyList<Guid>> OpenOrderIdsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Guid>>(Array.Empty<Guid>());

    /// <summary>Applies where Head Office says these orders are now (a finished order never reopens). Returns how many changed.</summary>
    Task<int> CatchUpOrdersAsync(IReadOnlyList<NepPOS.Contracts.Orders.WebOrderStatusV1> statuses, CancellationToken cancellationToken = default) =>
        Task.FromResult(0);
}

/// <summary>The register's outbox (integration step 1) as the sync sees it.</summary>
public interface IOutboxStore
{
    /// <summary>Oldest first: events not yet sent and not rejected.</summary>
    Task<IReadOnlyList<SyncEvent>> GetUnsentAsync(int max, CancellationToken cancellationToken = default);

    Task MarkSentAsync(IReadOnlyCollection<Guid> eventIds, CancellationToken cancellationToken = default);

    /// <summary>Put aside with Head Office's reason; not sent again until a person deals with it.</summary>
    Task MarkRejectedAsync(IReadOnlyCollection<RejectedEvent> rejected, CancellationToken cancellationToken = default);

    Task<OutboxCounts> GetCountsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The till's store or register number changed before it was connected: events still waiting are sent as the
    /// new one (Head Office only accepts events for the register its key belongs to). Returns how many.
    /// </summary>
    Task<int> RelabelUnsentAsync(string storeId, string registerId, CancellationToken cancellationToken = default) =>
        Task.FromResult(0);
}

public sealed record OutboxCounts(int Waiting, int Rejected, DateTime? LastSentUtc, string? LastRejectReason);

public enum SyncOutcome
{
    NotConnected,
    UpToDate,
    Failed,
    Unauthorized
}

/// <summary>One run of the sync: what was sent (and received from other registers) and what (if anything) went wrong.</summary>
public sealed record SyncRunResult(SyncOutcome Outcome, int Sent, int Rejected, string? Problem, int Received = 0);

/// <summary>
/// Sends the outbox to Head Office in batches, oldest first. Accepted and duplicate events are
/// marked sent; rejected ones are put aside with the reason. If Head Office can't be reached,
/// nothing is marked and the same events go next time, so nothing is lost or sent twice.
/// </summary>
public sealed class SyncService
{
    public const int BatchSize = SyncEventsRequest.MaxEvents;

    // Enough to catch up after a long outage in one run without holding the database for long.
    private const int MaxBatchesPerRun = 20;

    private readonly IHeadOfficeConnectionStore _connections;
    private readonly IHeadOfficeClient _client;
    private readonly IOutboxStore _outbox;
    private readonly LicenceGuard? _licence;
    private readonly ISharedDataStore? _shared;

    /// <param name="licence">Receives the licence each heartbeat brings (null in tests that don't need it).</param>
    /// <param name="shared">Keeps what other registers share (null in tests that don't need it).</param>
    public SyncService(IHeadOfficeConnectionStore connections, IHeadOfficeClient client, IOutboxStore outbox,
        LicenceGuard? licence = null, ISharedDataStore? shared = null)
    {
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _outbox = outbox ?? throw new ArgumentNullException(nameof(outbox));
        _licence = licence;
        _shared = shared;
    }

    /// <summary>
    /// Fetches what the owner's other registers shared since last time (customers, account lines, gift card
    /// movements) and applies it here. Run after sending, so this register's own changes are already at Head Office.
    /// </summary>
    public async Task<SyncRunResult> PullSharedAsync(CancellationToken cancellationToken = default)
    {
        var connection = _connections.Load();
        if (connection is null || _shared is null)
            return new SyncRunResult(_shared is null ? SyncOutcome.UpToDate : SyncOutcome.NotConnected, 0, 0, null);

        var received = 0;
        try
        {
            var cursor = await _shared.GetCursorAsync(cancellationToken);
            for (var page = 0; page < MaxBatchesPerRun; page++)
            {
                var answer = await _client.GetSharedAsync(connection, cursor, cancellationToken);
                var next = answer.Next(cursor);
                if (answer.Events.Count == 0 && next == cursor)
                    break;

                received += await _shared.ApplyAsync(answer.Events, next, cancellationToken);
                cursor = next;
                if (!answer.More)
                    break;
            }

            // Orders still open here that Head Office has moved on (a status that arrived before its order was missed).
            var open = await _shared.OpenOrderIdsAsync(cancellationToken);
            if (open.Count > 0)
                received += await _shared.CatchUpOrdersAsync(await _client.GetOrderStatusesAsync(connection, open, cancellationToken), cancellationToken);
            return new SyncRunResult(SyncOutcome.UpToDate, 0, 0, null, received);
        }
        catch (HeadOfficeException ex) when (ex.Problem == HeadOfficeProblem.Unauthorized)
        {
            return new SyncRunResult(SyncOutcome.Unauthorized, 0, 0, ex.Message, received);
        }
        catch (HeadOfficeException ex)
        {
            return new SyncRunResult(SyncOutcome.Failed, 0, 0, ex.Message, received);
        }
    }

    public async Task<SyncRunResult> SendOutboxAsync(CancellationToken cancellationToken = default)
    {
        var connection = _connections.Load();
        if (connection is null)
            return new SyncRunResult(SyncOutcome.NotConnected, 0, 0, null);

        var sent = 0;
        var rejected = 0;
        try
        {
            for (var batch = 0; batch < MaxBatchesPerRun; batch++)
            {
                var events = await _outbox.GetUnsentAsync(BatchSize, cancellationToken);
                if (events.Count == 0)
                    break;

                var answer = await _client.SendEventsAsync(connection, events, cancellationToken);

                var done = answer.Accepted.Concat(answer.Duplicates).ToList();
                if (done.Count > 0)
                    await _outbox.MarkSentAsync(done, cancellationToken);
                if (answer.Rejected.Count > 0)
                    await _outbox.MarkRejectedAsync(answer.Rejected, cancellationToken);

                sent += done.Count;
                rejected += answer.Rejected.Count;

                // Head Office answered for none of them: stop rather than loop on the same batch.
                if (done.Count + answer.Rejected.Count == 0 || events.Count < BatchSize)
                    break;
            }

            return new SyncRunResult(SyncOutcome.UpToDate, sent, rejected, null);
        }
        catch (HeadOfficeException ex) when (ex.Problem == HeadOfficeProblem.Unauthorized)
        {
            return new SyncRunResult(SyncOutcome.Unauthorized, sent, rejected, ex.Message);
        }
        catch (HeadOfficeException ex)
        {
            return new SyncRunResult(SyncOutcome.Failed, sent, rejected, ex.Message);
        }
    }

    /// <summary>Tells Head Office this register is online. Returns the problem, or null when it worked.</summary>
    public async Task<(SyncOutcome Outcome, string? Problem)> HeartbeatAsync(CancellationToken cancellationToken = default)
    {
        var connection = _connections.Load();
        if (connection is null)
            return (SyncOutcome.NotConnected, null);

        try
        {
            var answer = await _client.HeartbeatAsync(connection, cancellationToken);
            _licence?.Accept(answer.Licence, answer.LicencePublicKey, answer.ServerTimeUtc);
            return (SyncOutcome.UpToDate, null);
        }
        catch (HeadOfficeException ex)
        {
            return (ex.Problem == HeadOfficeProblem.Unauthorized ? SyncOutcome.Unauthorized : SyncOutcome.Failed, ex.Message);
        }
    }
}

/// <summary>How long to wait after failures: 10 s, 20 s, 40 s… never more than 5 minutes.</summary>
public static class SyncBackoff
{
    public static readonly TimeSpan Normal = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan Longest = TimeSpan.FromMinutes(5);

    public static TimeSpan After(int failuresInARow) =>
        failuresInARow <= 0
            ? Normal
            : TimeSpan.FromSeconds(Math.Min(Longest.TotalSeconds, Normal.TotalSeconds * Math.Pow(2, Math.Min(failuresInARow, 10))));
}
