using System.Globalization;

namespace NepPOS.Application.Customers;

/// <summary>A customer's own discount (Manage → Customers): the sums, kept apart so they're easy to test.</summary>
public static class CustomerDiscount
{
    public const decimal MaxPercent = 50m;

    public static decimal Clamp(decimal percent) => decimal.Round(Math.Clamp(percent, 0m, MaxPercent), 2);

    /// <summary>What comes off an item worth <paramref name="lineTotal"/>, to the cent.</summary>
    public static decimal Amount(decimal lineTotal, decimal percent) =>
        lineTotal <= 0 || percent <= 0 ? 0 : decimal.Round(lineTotal * Clamp(percent) / 100m, 2, MidpointRounding.AwayFromZero);

    /// <summary>"Customer 10%" (the reason shown on the line and the receipt).</summary>
    public static string Reason(decimal percent) => $"Customer {Clamp(percent).ToString("0.##", CultureInfo.InvariantCulture)}%";
}

/// <summary>One item on one of a customer's sales (negative quantity and total when it came back).</summary>
public sealed record PurchasedItem(string Name, string? Department, int Quantity, decimal Total);

/// <summary>One of a customer's sales or refunds, wherever it was made.</summary>
public sealed record CustomerPurchase(Guid SaleId, long InvoiceNumber, DateTimeOffset AtUtc, string Where, decimal Total,
    IReadOnlyList<PurchasedItem> Items);

/// <summary>
/// A customer's purchases in a period. <see cref="AllRegisters"/> is false when Head Office couldn't be reached, so
/// only this register's sales are in it.
/// </summary>
public sealed record CustomerHistory(IReadOnlyList<CustomerPurchase> Purchases, bool AllRegisters, bool Capped = false);

/// <summary>How the history is grouped: by week, month or year.</summary>
public enum HistoryGrouping { Week, Month, Year }

/// <summary>What a period adds up to.</summary>
public sealed record HistorySummary(decimal Spent, int Visits, decimal Average, DateTimeOffset? LastVisit, int Items,
    IReadOnlyList<(string Name, int Quantity, decimal Total)> TopItems,
    IReadOnlyList<(string Period, int Visits, decimal Spent)> ByPeriod);

public interface ICustomerHistoryService
{
    /// <summary>
    /// The customer's sales and refunds from <paramref name="fromUtc"/> to <paramref name="toUtc"/>: from every register
    /// through Head Office, or from this register when it can't be reached.
    /// </summary>
    Task<CustomerHistory> GetAsync(Guid customerId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default);
}

public static class CustomerHistoryMath
{
    /// <summary>
    /// Totals, top items and a row per week, month or year. Gift cards and account payments aren't "items bought";
    /// a visit is a sale (refunds aren't visits but do take off what was spent).
    /// </summary>
    public static HistorySummary Summarise(IReadOnlyList<CustomerPurchase> purchases, HistoryGrouping grouping, TimeZoneInfo? zone = null, int top = 10)
    {
        ArgumentNullException.ThrowIfNull(purchases);
        zone ??= TimeZoneInfo.Local;
        var sales = purchases.Where(p => p.Total > 0).ToList();
        var spent = purchases.Sum(p => p.Total);
        var items = purchases.SelectMany(p => p.Items).Where(i => !IsNotAnItem(i)).ToList();
        var topItems = items
            .GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.First().Name, Quantity: g.Sum(i => i.Quantity), Total: g.Sum(i => i.Total)))
            .Where(x => x.Quantity > 0)
            .OrderByDescending(x => x.Total).ThenByDescending(x => x.Quantity)
            .Take(top)
            .ToList();
        var byPeriod = purchases
            .GroupBy(p => PeriodOf(TimeZoneInfo.ConvertTime(p.AtUtc, zone), grouping))
            .OrderByDescending(g => g.Key.Start)
            .Select(g => (g.Key.Label, Visits: g.Count(p => p.Total > 0), Spent: g.Sum(p => p.Total)))
            .ToList();
        return new HistorySummary(spent, sales.Count, sales.Count == 0 ? 0 : decimal.Round(sales.Sum(p => p.Total) / sales.Count, 2),
            sales.Count == 0 ? null : sales.Max(p => p.AtUtc), items.Where(i => i.Quantity > 0).Sum(i => i.Quantity), topItems, byPeriod);
    }

    /// <summary>Week starts Monday ("Week of 5 Jan 2027"), months "Jan 2027", years "2027".</summary>
    public static (DateTime Start, string Label) PeriodOf(DateTimeOffset local, HistoryGrouping grouping)
    {
        var day = local.Date;
        var au = CultureInfo.GetCultureInfo("en-AU");
        switch (grouping)
        {
            case HistoryGrouping.Week:
                var monday = day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
                return (monday, "Week of " + monday.ToString("d MMM yyyy", au));
            case HistoryGrouping.Month:
                var first = new DateTime(day.Year, day.Month, 1);
                return (first, first.ToString("MMM yyyy", au));
            default:
                return (new DateTime(day.Year, 1, 1), day.Year.ToString(CultureInfo.InvariantCulture));
        }
    }

    private static bool IsNotAnItem(PurchasedItem item) =>
        item.Name.StartsWith("Gift card", StringComparison.OrdinalIgnoreCase)
        || string.Equals(item.Department, AccountPayment.Category, StringComparison.OrdinalIgnoreCase)
        || item.Name.StartsWith(AccountPayment.Name, StringComparison.OrdinalIgnoreCase);
}
