using System.Security.Cryptography;

namespace NepPOS.Contracts.Orders;

// ---- QR table ordering (Hospitality): the customer scans the table's QR code, orders on their phone, pays at the counter.

/// <summary>An item on the QR menu. <paramref name="Id"/> is the product's SyncId; <paramref name="Groups"/> are the
/// names of the modifier groups that apply to it (Size, Milk…).</summary>
public sealed record QrMenuItem(Guid Id, string Name, decimal Price, string Department, IReadOnlyList<string> Groups, bool GstFree = false);

public sealed record QrMenuOption(string Name, decimal Price);

public sealed record QrMenuGroup(string Name, bool MultiSelect, bool Required, IReadOnlyList<QrMenuOption> Options);

/// <summary>
/// The menu a till publishes to Head Office (POST /api/v1/sync/menu): what the phone shows, and what Head Office
/// prices every order from (never from what the phone sends).
/// </summary>
public sealed record QrMenuV1(string StoreName, IReadOnlyList<string> Tables, IReadOnlyList<string> Departments,
    IReadOnlyList<QrMenuItem> Items, IReadOnlyList<QrMenuGroup> Groups)
{
    public const int MaxItems = 1500;
}

/// <summary>Head Office's answer to a published menu: the store's secret part of every table's QR address.</summary>
public sealed record QrMenuPublished(string Token, string OrderUrl);

public sealed record QrOrderChoice(string Group, string Option);

public sealed record QrOrderLine(Guid ItemId, int Quantity, IReadOnlyList<QrOrderChoice>? Choices = null);

/// <summary>What the phone sends (POST /api/v1/qr/{token}/orders). <paramref name="OrderId"/> makes a resend the same order.</summary>
public sealed record PlaceQrOrderRequest(Guid OrderId, string Table, string? Name, string? Note, IReadOnlyList<QrOrderLine> Lines);

/// <summary>One priced line of a table order: the name carries the choices ("Coffee (Large, Soy)").</summary>
public sealed record TableOrderLineV1(Guid ProductId, string Name, int Quantity, decimal UnitPrice);

/// <summary>
/// Version 1 of <c>table.order</c>: an order placed from a table's QR code, priced by Head Office from the published
/// menu. The store's registers get it with the sync; the one set to receive QR orders prints the docket and adds it
/// to the table. Paid at the counter like any table order.
/// </summary>
public sealed record TableOrderPlacedV1(Guid OrderId, string StoreCode, string Table, string? CustomerName, string? Note,
    DateTime PlacedUtc, IReadOnlyList<TableOrderLineV1> Lines, decimal Total, int Number = 0)
{
    public const int Version = 1;
}

/// <summary>Where a QR order is up to. The phone shows it; the QR till sets it (<c>table.order.status</c>).</summary>
public static class QrOrderStatus
{
    /// <summary>Sent; a new table waits for staff to accept it.</summary>
    public const string Waiting = "Waiting";

    /// <summary>Accepted (or the table was already open): printed and on the table.</summary>
    public const string Accepted = "Accepted";

    /// <summary>Staff said no (nobody at that table).</summary>
    public const string Rejected = "Rejected";

    /// <summary>Nobody accepted it within <see cref="QrOrderRules.ExpireAfter"/>.</summary>
    public const string Expired = "Expired";

    public static bool IsKnown(string? status) => status is Waiting or Accepted or Rejected or Expired;
}

/// <summary>Version 1 of <c>table.order.status</c>: the QR till's answer to an order. Kept by Head Office for the phone.</summary>
public sealed record TableOrderStatusV1(Guid OrderId, string Status, DateTime AtUtc)
{
    public const int Version = 1;
}

/// <summary>A QR order as the phone shows it after sending: its number, table, items, totals and where it's up to.</summary>
public sealed record QrOrderView(Guid OrderId, int Number, string Table, string Status, DateTime PlacedUtc,
    IReadOnlyList<TableOrderLineV1> Lines, decimal Total, decimal Gst);

/// <summary>Checks and prices a QR order against the published menu. Shared by Head Office and the tests.</summary>
public static class QrOrderRules
{
    public const int MaxLines = 40;
    public const int MaxQuantity = 20;
    public const int MaxText = 200;

    /// <summary>A new table's order nobody accepted in this time expires (the phone says to order at the counter).</summary>
    public static readonly TimeSpan ExpireAfter = TimeSpan.FromMinutes(20);

    /// <summary>A store's secret for its QR addresses: 22 URL-safe characters, unguessable.</summary>
    public static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// The order priced from the menu, or the reason it can't be taken (a person can read it on their phone).
    /// Unknown items, tables and choices are refused; a required group must be chosen; a one-only group takes one.
    /// </summary>
    public static (IReadOnlyList<TableOrderLineV1> Lines, string? Problem) Price(QrMenuV1 menu, PlaceQrOrderRequest request)
    {
        ArgumentNullException.ThrowIfNull(menu);
        ArgumentNullException.ThrowIfNull(request);
        var none = Array.Empty<TableOrderLineV1>();
        if (request.OrderId == Guid.Empty)
            return (none, "The order has no id. Reload the page and try again.");
        var table = menu.Tables.FirstOrDefault(t => string.Equals(t, (request.Table ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
        if (table is null)
            return (none, "That table isn't on this menu. Scan the QR code on your table again.");
        if (request.Lines is null || request.Lines.Count == 0)
            return (none, "Add something to your order first.");
        if (request.Lines.Count > MaxLines)
            return (none, $"That's a very big order: please order at the counter (up to {MaxLines} lines here).");

        var items = menu.Items.ToDictionary(i => i.Id);
        var groups = menu.Groups.ToDictionary(g => g.Name, StringComparer.OrdinalIgnoreCase);
        var priced = new List<TableOrderLineV1>();
        foreach (var line in request.Lines)
        {
            if (!items.TryGetValue(line.ItemId, out var item))
                return (none, "Something on your order is no longer on the menu. Reload the page.");
            if (line.Quantity is < 1 or > MaxQuantity)
                return (none, $"{item.Name}: order 1 to {MaxQuantity}.");

            var choices = line.Choices ?? Array.Empty<QrOrderChoice>();
            var picked = new List<(QrMenuGroup Group, QrMenuOption Option)>();
            foreach (var choice in choices)
            {
                if (!item.Groups.Contains(choice.Group, StringComparer.OrdinalIgnoreCase) || !groups.TryGetValue(choice.Group, out var group))
                    return (none, $"{item.Name}: {choice.Group} isn't a choice for it. Reload the page.");
                var option = group.Options.FirstOrDefault(o => string.Equals(o.Name, choice.Option, StringComparison.OrdinalIgnoreCase));
                if (option is null)
                    return (none, $"{item.Name}: {choice.Option} isn't available. Reload the page.");
                if (picked.Any(p => p.Group.Name == group.Name && p.Option.Name == option.Name))
                    continue;
                picked.Add((group, option));
            }
            foreach (var name in item.Groups)
            {
                if (!groups.TryGetValue(name, out var group))
                    continue;
                var count = picked.Count(p => p.Group.Name == group.Name);
                if (group.Required && count == 0)
                    return (none, $"{item.Name}: choose a {group.Name.ToLowerInvariant()}.");
                if (!group.MultiSelect && count > 1)
                    return (none, $"{item.Name}: choose one {group.Name.ToLowerInvariant()}.");
            }

            var unit = item.Price + picked.Sum(p => p.Option.Price);
            var lineName = picked.Count == 0 ? item.Name : $"{item.Name} ({string.Join(", ", picked.Select(p => p.Option.Name))})";
            priced.Add(new TableOrderLineV1(item.Id, lineName, line.Quantity, unit));
        }
        return (priced, null);
    }

    public static decimal Total(IEnumerable<TableOrderLineV1> lines) => lines.Sum(l => l.UnitPrice * l.Quantity);

    /// <summary>The GST in the total (1/11 of GST-able items), to the cent.</summary>
    public static decimal Gst(QrMenuV1 menu, IEnumerable<TableOrderLineV1> lines)
    {
        ArgumentNullException.ThrowIfNull(menu);
        var free = menu.Items.Where(i => i.GstFree).Select(i => i.Id).ToHashSet();
        var taxable = lines.Where(l => !free.Contains(l.ProductId)).Sum(l => l.UnitPrice * l.Quantity);
        return decimal.Round(taxable / 11m, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>Optional text from the phone, trimmed and cut to length. Null when empty.</summary>
    public static string? Clean(string? text, int max = MaxText)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var t = new string(text.Trim().Where(c => !char.IsControl(c)).ToArray());
        return t.Length <= max ? t : t[..max];
    }
}
