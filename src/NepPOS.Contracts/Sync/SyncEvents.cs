using System.Text.Json;
using System.Text.Json.Serialization;

namespace NepPOS.Contracts.Sync;

/// <summary>Event type names. A name never changes meaning; a new shape gets a new <c>Version</c>.</summary>
public static class SyncEventTypes
{
    /// <summary>A sale was completed at a register (it has an invoice number). Payload: <see cref="SaleCompletedV1"/>.</summary>
    public const string SaleCompleted = "sale.completed";

    /// <summary>Something was written to a register's journal: sign-in, void, no sale, Z… Payload: <see cref="JournalRecordedV1"/>.</summary>
    public const string JournalRecorded = "journal.recorded";

    /// <summary>A product was added, edited or deactivated at a register. Payload: <see cref="ProductChangedV1"/>.</summary>
    public const string ProductChanged = "product.changed";

    /// <summary>A product's stock on hand at a store changed. Payload: <see cref="StockChangedV1"/>.</summary>
    public const string StockChanged = "stock.changed";

    /// <summary>A customer was added or edited. Payload: <see cref="CustomerChangedV1"/>. Shared with every register.</summary>
    public const string CustomerChanged = "customer.changed";

    /// <summary>A gift card or store credit balance changed. Payload: <see cref="GiftCardMovedV1"/>. Shared with every register.</summary>
    public const string GiftCardMoved = "giftcard.moved";

    /// <summary>A modifier group (Milk, Syrup…) was added or changed. Payload: <see cref="ModifierChangedV1"/>. Same store only.</summary>
    public const string ModifierChanged = "modifier.changed";

    /// <summary>A customer's loyalty points changed. Payload: <see cref="PointsMovedV1"/>. Shared with every register.</summary>
    public const string PointsMoved = "points.moved";

    /// <summary>A line on a customer's account (charge, payment, credit). Payload: <see cref="AccountEntryV1"/>. Shared with every register.</summary>
    public const string AccountEntry = "account.entry";

    /// <summary>An order placed on the business's website, for one store to pick. Payload: <see cref="Orders.WebOrderPlacedV1"/>. From the website only.</summary>
    public const string OrderPlaced = "order.placed";

    /// <summary>A website order moved on (picking, ready, completed, cancelled). Payload: <see cref="Orders.WebOrderStatusV1"/>. Shared with every register.</summary>
    public const string OrderStatus = "order.status";

    /// <summary>Stock sent from one store to another. Payload: <see cref="Orders.TransferSentV1"/>. Shared with every register.</summary>
    public const string TransferSent = "transfer.sent";

    /// <summary>A transfer arrived and was counted in. Payload: <see cref="Orders.TransferReceivedV1"/>. Shared with every register.</summary>
    public const string TransferReceived = "transfer.received";

    /// <summary>The website's list of categories (departments). Payload: <see cref="CategoriesChangedV1"/>. From the website only.</summary>
    public const string CategoriesChanged = "categories.changed";

    /// <summary>A staff member was added or edited (name, role, PIN). Payload: <see cref="StaffChangedV1"/>. Shared with the store's other registers.</summary>
    public const string StaffChanged = "staff.changed";

    /// <summary>A lay-by was started, paid on, collected or cancelled. Payload: <see cref="LaybyChangedV1"/>. Same store only.</summary>
    public const string LaybyChanged = "layby.changed";

    /// <summary>A problem reported from the register (❓ Help). Payload: <see cref="Support.SupportTicketV1"/>. Kept by Head Office only.</summary>
    public const string SupportTicket = "support.ticket";

    /// <summary>An order from a table's QR code, made by Head Office. Payload: <see cref="Orders.TableOrderPlacedV1"/>.</summary>
    public const string TableOrder = "table.order";

    /// <summary>The QR till accepted, rejected or let a QR order expire. Payload: <see cref="Orders.TableOrderStatusV1"/>. Kept by Head Office.</summary>
    public const string TableOrderStatus = "table.order.status";

    /// <summary>
    /// Events Head Office passes on to the owner's other registers (GET /api/v1/sync/shared), so customers,
    /// accounts, gift cards, website orders and transfers are the same at every store, and products, stock
    /// and staff are the same on every register of one store (<see cref="SameStoreOnly"/>).
    /// </summary>
    public static readonly IReadOnlyList<string> Shared = new[]
    {
        CustomerChanged, GiftCardMoved, AccountEntry, OrderStatus, TransferSent, TransferReceived,
        ProductChanged, StockChanged, StaffChanged, PointsMoved, ModifierChanged, LaybyChanged
    };

    /// <summary>Shared events a register applies only when they come from its own store (each store has its own products, stock and staff).</summary>
    public static readonly IReadOnlyList<string> SameStoreOnly = new[] { ProductChanged, StockChanged, StaffChanged, ModifierChanged, LaybyChanged };
}

/// <summary>
/// The envelope every store event travels in (docs/integration/events.md).
/// <paramref name="EventId"/> makes a resend harmless; <paramref name="Sequence"/> counts up by one
/// per register with no gaps, so Head Office can tell if one is missing.
/// </summary>
public sealed record SyncEvent(
    Guid EventId,
    string Type,
    int Version,
    string StoreId,
    string RegisterId,
    long Sequence,
    DateTime OccurredAtUtc,
    JsonElement Payload);

/// <summary>
/// Version 1 of <c>sale.completed</c>. Money is in AUD, GST inclusive unless the name says otherwise.
/// A return is the same event with negative lines (and a negative total for a refund) and
/// <c>ReturnOfInvoice</c> set when it came back with a receipt. <c>CustomerId</c> is the customer on the sale
/// (from version 1.0.4 of the register), so it earns them points on the website.
/// </summary>
public sealed record SaleCompletedV1(
    Guid SaleId,
    long InvoiceNumber,
    DateTimeOffset CreatedAtUtc,
    int? EmployeeId,
    string? EmployeeName,
    decimal Total,
    decimal Gst,
    decimal CashRounding,
    IReadOnlyList<SaleLineV1> Lines,
    IReadOnlyList<SalePaymentV1> Payments,
    long? ReturnOfInvoice = null,
    Guid? CustomerId = null,
    Guid? ReturnOfSaleId = null)
{
    public const int Version = 1;
}

/// <summary>
/// One line of a sale. The fields after <paramref name="LineTotalIncGst"/> (null from registers before they were added)
/// let another register of the business take a return of this sale: the line's id, the product's id across systems,
/// how many singles it holds, its discount, the gift card it sold, and on a return the line it brings back.
/// </summary>
public sealed record SaleLineV1(
    string Sku,
    string Name,
    string? Category,
    int Quantity,
    decimal UnitPriceIncGst,
    decimal GstRate,
    decimal LineTotalIncGst,
    Guid? LineId = null,
    Guid? ProductId = null,
    int? PackUnits = null,
    decimal? Discount = null,
    string? GiftCardCode = null,
    Guid? ReturnOfLineId = null);

/// <summary>
/// GET /api/v1/sync/sales/find: a sale made on another register of the business, found by its receipt, so it can be
/// returned here. <paramref name="Returned"/> is what has come back from it so far, on any register.
/// </summary>
public sealed record FoundSaleResponse(SyncEvent Sale, string StoreName, IReadOnlyList<ReturnedLineV1> Returned);

/// <summary>
/// GET /api/v1/sync/customers/{id}/sales?from=…&amp;to=…: a customer's sales and refunds on every register of the business
/// in that time (newest first, at most 2,000), for their purchase history.
/// </summary>
public sealed record CustomerSalesResponse(IReadOnlyList<CustomerSaleV1> Sales, bool Capped);

/// <summary>One of a customer's sales (or refunds, negative), with where it was made.</summary>
public sealed record CustomerSaleV1(Guid SaleId, long InvoiceNumber, DateTimeOffset AtUtc, string StoreId, string RegisterId,
    decimal Total, IReadOnlyList<SaleLineV1> Lines);

/// <summary>Items of one line of a sale brought back on a register (<paramref name="Quantity"/> is positive).</summary>
public sealed record ReturnedLineV1(Guid LineId, string StoreId, string RegisterId, int Quantity);

/// <summary>One tender. Card details are the masked number and auth code only: never a full card number.</summary>
public sealed record SalePaymentV1(
    string Tender,
    decimal Amount,
    decimal Tendered,
    decimal Change,
    string? AuthCode,
    string? CardType,
    string? MaskedPan,
    string? TenderName = null,
    string? Reference = null);

/// <summary>Version 1 of <c>journal.recorded</c>: one journal line, as the register's Journal screen shows it.</summary>
public sealed record JournalRecordedV1(
    Guid JournalId,
    long JournalSequence,
    string EventType,
    string Detail,
    int? EmployeeId,
    string? EmployeeName,
    Guid? SaleId,
    long? InvoiceNumber,
    decimal? Amount)
{
    public const int Version = 1;
}

/// <summary>
/// Version 1 of <c>product.changed</c>: the whole product as it is now, not just what changed, so the
/// latest event is always enough. <paramref name="ProductId"/> is the product's id across systems
/// (the register's own number stays local). Prices are AUD inc GST.
/// The fields after <paramref name="Variants"/> are for the store's other registers (null from older registers):
/// Head Office keeps them with the event but never gives them to the website, so cost prices stay private.
/// </summary>
public sealed record ProductChangedV1(
    Guid ProductId,
    string Name,
    string Category,
    decimal Price,
    string? Barcode,
    string? Plu,
    bool EnableOnWebsite,
    bool IsActive,
    IReadOnlyList<ProductVariantV1> Variants,
    bool? IsGstFree = null,
    decimal? CostPrice = null,
    decimal? LastCost = null,
    int? PointsPerUnit = null,
    decimal? ReorderPoint = null,
    decimal? ReorderQuantity = null,
    string? ImageUrl = null,
    IReadOnlyList<string>? ExtraBarcodes = null,
    IReadOnlyList<PackBarcodeV1>? PackBarcodes = null,
    decimal? TradePrice = null,
    bool? AgeRestricted = null)
{
    public const int Version = 1;
}

/// <summary>An extra barcode of one pack size; <paramref name="Pack"/> is <see cref="ProductPackKey"/> ("Pack x6").</summary>
public sealed record PackBarcodeV1(string? Pack, string Code);

/// <summary>How registers name a pack size to each other: its type and how many singles it holds.</summary>
public static class ProductPackKey
{
    public static string For(string packType, int unitQuantity) => $"{packType} x{unitQuantity}";
}

/// <summary>An extra pack size of a product (six-pack, carton…), with its own barcode and price.</summary>
public sealed record ProductVariantV1(
    string PackType,
    string? Barcode,
    string? Plu,
    int UnitQuantity,
    decimal Price,
    bool IsActive,
    string? Name = null);

/// <summary>The one JSON format for every event: camelCase names, enums as text.</summary>
public static class SyncJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };
}

// ---- Head Office API: register activation, sending events, heartbeat (docs/integration/README.md) ----

/// <summary>
/// POST /api/v1/activate: a one-time code from Head Office turns a PC into a register of one store.
/// <paramref name="StoreCode"/> (optional) is the store this register is set up as; if the code is for
/// another store, Head Office refuses without using the code up.
/// </summary>
public sealed record ActivateRequest(string Code, string RegisterCode, string? DeviceName, string? StoreCode = null);

/// <summary>
/// The register keeps <paramref name="ApiKey"/> (encrypted) and sends it as "Authorization: Bearer …".
/// It is shown only this once.
/// </summary>
/// <remarks><paramref name="Licence"/> is the business's signed licence; <paramref name="LicencePublicKey"/> checks it
/// (a register built with a fixed key ignores this one).</remarks>
public sealed record ActivateResponse(Guid TenantId, string TenantName, Guid StoreId, string StoreCode, string StoreName, string RegisterCode, string ApiKey,
    Licensing.SignedLicence? Licence = null, string? LicencePublicKey = null);

/// <summary>POST /api/v1/sync/events: up to <see cref="MaxEvents"/> outbox events, oldest first.</summary>
public sealed record SyncEventsRequest(IReadOnlyList<SyncEvent> Events)
{
    public const int MaxEvents = 500;
}

/// <summary>
/// What happened to each event. Accepted and Duplicate both mean "Head Office has it": the register
/// marks those sent. A rejected event stays in the outbox with the reason, for a person to look at.
/// <paramref name="LastSequence"/> is the highest sequence Head Office holds for this register.
/// </summary>
public sealed record SyncEventsResponse(
    IReadOnlyList<Guid> Accepted,
    IReadOnlyList<Guid> Duplicates,
    IReadOnlyList<RejectedEvent> Rejected,
    long LastSequence);

public sealed record RejectedEvent(Guid EventId, string Reason);

/// <summary>
/// POST /api/v1/heartbeat, every minute: tells Head Office (and later the website) the register is online.
/// The answer carries a freshly signed licence, so a renewal or suspension reaches the register within a minute,
/// and the key to check it with (registers activated before licences existed never got one at activation).
/// </summary>
public sealed record HeartbeatResponse(DateTime ServerTimeUtc, Licensing.SignedLicence? Licence = null, string? LicencePublicKey = null);

/// <summary>Version 1 of <c>customer.changed</c>: the whole customer as it is now. The newest <c>UpdatedUtc</c> wins.</summary>
public sealed record CustomerChangedV1(
    Guid CustomerId,
    string Code,
    string Name,
    string? Phone,
    string? Email,
    string? Company,
    string? Abn,
    string? Address,
    string? Notes,
    bool IsAccount,
    decimal CreditLimit,
    int TermsDays,
    bool IsActive,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    bool? SmsOffers = null,
    decimal? DiscountPercent = null,
    DateOnly? Birthday = null,
    bool? TradePrices = null)
{
    public const int Version = 1;
}

/// <summary>
/// Version 1 of <c>giftcard.moved</c>: one change to a card's balance (positive = loaded, negative = spent).
/// <c>Kind</c> is "GiftCard" or "StoreCredit". <c>Cancelled</c> = the card was cancelled (amount 0).
/// </summary>
public sealed record GiftCardMovedV1(
    string Code,
    string Kind,
    decimal Amount,
    Guid? SaleId,
    long? InvoiceNumber,
    DateTime AtUtc,
    string Note,
    bool Cancelled = false)
{
    public const int Version = 1;
}

/// <summary>
/// Version 1 of <c>modifier.changed</c>: a modifier group as it is now. The newest <c>UpdatedUtc</c> wins.
/// </summary>
public sealed record ModifierChangedV1(
    Guid Id,
    string Name,
    bool Required,
    bool MultiSelect,
    int SortOrder,
    IReadOnlyList<string> Departments,
    IReadOnlyList<ModifierOptionV1> Options,
    bool IsActive,
    DateTime UpdatedUtc)
{
    public const int Version = 1;
}

/// <summary>One option of a modifier group: its name and extra price.</summary>
public sealed record ModifierOptionV1(string Name, decimal Price);

/// <summary>
/// Version 1 of <c>points.moved</c>: one change to a customer's loyalty points (positive = added).
/// <c>Kind</c> is "Earned" (a sale or refund), "Used" (paid with points, or given back) or "Website" (the website's
/// balance, when the website gives the points).
/// </summary>
public sealed record PointsMovedV1(
    Guid CustomerId,
    int Points,
    string Kind,
    Guid? SaleId,
    long? InvoiceNumber,
    DateTime AtUtc,
    string Note)
{
    public const int Version = 1;
}

/// <summary>
/// Version 1 of <c>account.entry</c>: one line on a customer's account. <c>Kind</c> is Charge, Payment, Credit or
/// Adjustment; positive amounts add to what they owe.
/// </summary>
public sealed record AccountEntryV1(
    Guid EntryId,
    Guid CustomerId,
    string Kind,
    decimal Amount,
    Guid? SaleId,
    long? InvoiceNumber,
    DateTime AtUtc,
    DateTime? DueUtc,
    string? Reference,
    string? Note)
{
    public const int Version = 1;
}

/// <summary>
/// One event from another register (or from the business's website, <c>FromWebsite</c>), with Head Office's
/// running number for it. Register and website events are numbered separately.
/// </summary>
public sealed record SharedEvent(long Id, SyncEvent Event, bool FromWebsite = false);

/// <summary>How far a register has read the shared events: from registers, and from the website.</summary>
public readonly record struct SharedCursor(long Registers, long Website);

/// <summary>
/// Answer to GET /api/v1/sync/shared?after=N&amp;afterWeb=W: the owner's shared events from other registers after
/// number N and from the website after number W, oldest first. <c>LastId</c> / <c>LastWebId</c> are where to
/// continue; <c>More</c> = ask again straight away.
/// </summary>
public sealed record SharedEventsResponse(IReadOnlyList<SharedEvent> Events, long LastId, bool More, long LastWebId = 0)
{
    public const int MaxEvents = 500;

    public SharedCursor Next(SharedCursor previous) =>
        new(Math.Max(previous.Registers, LastId), Math.Max(previous.Website, LastWebId));
}

/// <summary>
/// Version 1 of <c>stock.changed</c>: the product's stock on hand (singles) at the sending register now, and
/// <paramref name="Delta"/>, how much it moved there since that register last sent it (sales, deliveries, counts).
/// The store's other registers add the delta, so two tills selling the same product both count; a null delta
/// (older registers) is a level to start from.
/// </summary>
public sealed record StockChangedV1(Guid ProductId, decimal StockOnHand, decimal? Delta = null)
{
    public const int Version = 1;
}

/// <summary>
/// Version 1 of <c>staff.changed</c>: a staff member as they are now, so the same PIN works on every register of
/// the store. The PIN travels only as its salted hash. <paramref name="Role"/> is "Owner", "Manager", "Cashier"…
/// <paramref name="CardHash"/>: the hash of their staff card's barcode, "" when they have none, null from registers that
/// don't have cards yet (the other register keeps its own).
/// </summary>
public sealed record StaffChangedV1(
    Guid StaffId,
    string FullName,
    string PinHash,
    string PinSalt,
    string Role,
    bool IsActive,
    string? Phone,
    string? Email,
    DateOnly? StartDate,
    decimal? HourlyRate,
    string? Avatar,
    DateTime UpdatedUtc,
    string? CardHash = null)
{
    public const int Version = 1;
}

/// <summary>
/// Version 1 of <c>categories.changed</c>: every category on the website, by name. The registers offer these (with their
/// own) when a product's category is chosen, so the till and the website use the same names. Also the body of
/// PUT /api/v1/catalog/categories (website key).
/// </summary>
public sealed record CategoriesChangedV1(IReadOnlyList<string> Names)
{
    public const int Version = 1;
    public const int MaxNames = 500;
    public const int MaxLength = 100;

    /// <summary>Trimmed, without blanks or repeats (ignoring case), sorted: the same list always looks the same.</summary>
    public static IReadOnlyList<string> Clean(IEnumerable<string?>? names) =>
        (names ?? Array.Empty<string?>())
            .Select(n => n?.Trim() ?? "")
            .Where(n => n.Length is > 0 and <= MaxLength)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .Take(MaxNames)
            .ToList();
}

/// <summary>
/// Version 1 of <c>layby.changed</c>: the lay-by as it is now, with every payment. The newest <c>UpdatedUtc</c> wins for
/// its details; payments are only ever added (matched by id), so two registers taking payments never lose one.
/// <c>Status</c> is "Open", "Completed" or "Cancelled".
/// </summary>
public sealed record LaybyChangedV1(
    Guid Id,
    string Number,
    Guid? CustomerId,
    string CustomerName,
    string? Phone,
    string LinesJson,
    decimal Total,
    DateOnly? DueDate,
    string Status,
    string? Note,
    string? EmployeeName,
    Guid? CompletedSaleId,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    IReadOnlyList<LaybyPaymentV1> Payments)
{
    public const int Version = 1;
}

public sealed record LaybyPaymentV1(Guid Id, decimal Amount, DateTime AtUtc, Guid? SaleId, long? InvoiceNumber, string? EmployeeName, string Where);
