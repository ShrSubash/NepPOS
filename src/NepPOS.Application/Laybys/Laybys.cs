using System.Security.Cryptography;
using System.Text.Json;
using NepPOS.Domain.Entities;

namespace NepPOS.Application.Laybys;

/// <summary>
/// One item on a lay-by, as it was on the sale when the lay-by started (price and discount kept, so the customer
/// pays what was agreed even if the price changes).
/// </summary>
public sealed record LaybyLine(string Sku, string Name, int Quantity, decimal UnitPrice, decimal Discount, decimal GstRate,
    string? Category, int? ProductId, int PackUnits)
{
    public decimal Total => UnitPrice * Quantity - Discount;
}

/// <summary>A lay-by with its items and every payment, newest payment first.</summary>
public sealed record LaybyView(Layby Layby, IReadOnlyList<LaybyLine> Lines, IReadOnlyList<LaybyPayment> Payments)
{
    public decimal Balance => Layby.Total - Layby.Paid;
    public bool IsOverdue(DateOnly today) => Layby.Status == LaybyStatus.Open && Layby.DueDate is { } due && due < today;
}

/// <summary>What the sale screen sends to start a lay-by: the items on the sale, the customer and when it's due.</summary>
public sealed record LaybyDraft(Guid? CustomerId, string CustomerName, string? Phone, IReadOnlyList<LaybyLine> Lines,
    DateOnly? DueDate, string? Note, string? EmployeeName);

/// <summary>Lay-by rules on this till (Manage → Payment types).</summary>
public sealed record LaybySettings
{
    /// <summary>The smallest deposit, as a % of the total.</summary>
    public decimal MinDepositPercent { get; init; } = 10m;

    /// <summary>Weeks the customer has to pay it off (the due date shown, and "overdue" after it).</summary>
    public int Weeks { get; init; } = 8;

    /// <summary>Kept when a lay-by is cancelled (the rest of what they paid is refunded). 0 = none.</summary>
    public decimal CancellationFee { get; init; } = 0m;
}

/// <summary>Lay-bys: started from a sale, paid off over time, collected when paid. Shared by the store's registers.</summary>
public interface ILaybyService
{
    /// <summary>Saves a new open lay-by (nothing paid yet). Throws with a message a person can act on.</summary>
    Task<Layby> CreateAsync(LaybyDraft draft, CancellationToken cancellationToken = default);

    /// <summary>By number, customer name or phone; open ones first (all of them when <paramref name="openOnly"/>).</summary>
    Task<IReadOnlyList<Layby>> SearchAsync(string? term, bool openOnly, int take = 100, CancellationToken cancellationToken = default);

    Task<LaybyView?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Cancels an open lay-by with nothing to refund (nothing paid, or the fee keeps all of it).</summary>
    Task CancelWithoutRefundAsync(Guid id, string? employeeName, CancellationToken cancellationToken = default);
}

/// <summary>
/// How lay-bys travel on sales. Each lay-by line on a sale has the lay-by's number as its SKU and the category
/// <see cref="Category"/>, GST-free (GST is on the goods, when they're collected):
/// <list type="bullet">
/// <item>a deposit or payment: quantity 1, the amount paid;</item>
/// <item>collection: the goods, plus "paid so far" as a returned line (quantity −1), so the sale charges only what's left;</item>
/// <item>cancellation: a returned line (quantity −1) of the refund, with no goods.</item>
/// </list>
/// </summary>
public static class LaybyRules
{
    public const string Category = "Lay-by";
    public const string Prefix = "LB-";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static bool IsLaybyLine(SaleLineItem line) =>
        string.Equals(line.Category, Category, StringComparison.OrdinalIgnoreCase) && Looks(line.Sku);

    /// <summary>"LB-" and 8 digits.</summary>
    public static bool Looks(string? number)
    {
        var n = (number ?? "").Trim();
        return n.Length == Prefix.Length + 8 && n.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && n[Prefix.Length..].All(char.IsAsciiDigit);
    }

    public static string NewNumber() => Prefix + RandomNumberGenerator.GetInt32(0, 100_000_000).ToString("D8");

    /// <summary>The smallest deposit for <paramref name="total"/>, to the cent (at least 1 cent).</summary>
    public static decimal MinDeposit(decimal total, LaybySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var min = decimal.Round(total * Math.Clamp(settings.MinDepositPercent, 0, 100) / 100m, 2, MidpointRounding.AwayFromZero);
        return Math.Max(0.01m, min);
    }

    /// <summary>Why this deposit can't start the lay-by, or null.</summary>
    public static string? DepositProblem(decimal deposit, decimal total, LaybySettings settings)
    {
        if (total <= 0)
            return "Put the items on the sale first.";
        if (deposit < MinDeposit(total, settings))
            return $"The deposit is at least {MinDeposit(total, settings):C} ({settings.MinDepositPercent:0.##}%).";
        if (deposit >= total)
            return "That pays it all: just sell it.";
        return null;
    }

    /// <summary>Why a payment of <paramref name="amount"/> can't be taken, or null.</summary>
    public static string? PaymentProblem(decimal amount, decimal balance)
    {
        if (amount <= 0)
            return "Enter how much they're paying.";
        if (amount > balance)
            return $"Only {balance:C} is left to pay. Use Collect to pay the rest and take the items.";
        return null;
    }

    /// <summary>What's refunded when it's cancelled: what they paid, less the fee (never below 0).</summary>
    public static decimal Refund(decimal paid, LaybySettings settings) =>
        Math.Max(0, paid - Math.Max(0, settings.CancellationFee));

    public static DateOnly DefaultDue(DateOnly today, LaybySettings settings) => today.AddDays(7 * Math.Clamp(settings.Weeks, 1, 52));

    public static string WriteLines(IEnumerable<LaybyLine> lines) => JsonSerializer.Serialize(lines.ToList(), Json);

    public static IReadOnlyList<LaybyLine> ReadLines(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<LaybyLine>();
        try { return JsonSerializer.Deserialize<List<LaybyLine>>(json, Json) ?? new List<LaybyLine>(); }
        catch (JsonException) { return Array.Empty<LaybyLine>(); }
    }

    /// <summary>The total of the items, to the cent.</summary>
    public static decimal Total(IEnumerable<LaybyLine> lines) =>
        decimal.Round(lines.Sum(l => l.Total), 2, MidpointRounding.AwayFromZero);
}
