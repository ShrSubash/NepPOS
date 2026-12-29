using NepPOS.Domain.Entities;
using NepPOS.Domain.Enums;

namespace NepPOS.Application.Reports;

/// <summary>
/// End-of-day totals for one register since its last Z (day close).
/// X reading = these totals right now, nothing reset. Z report = the same totals, then the
/// period is closed so the next report starts from zero.
/// </summary>
public sealed record EndOfDayReport
{
    public bool IsZ { get; init; }

    /// <summary>1, 2, 3… per register. Set for a Z report; for an X it is the number the next Z will get.</summary>
    public int ZNumber { get; init; }

    public string StoreId { get; init; } = "";
    public string RegisterId { get; init; } = "";
    public string? PrintedBy { get; init; }

    /// <summary>When the period started: the last Z, or the first activity if there has never been a Z.</summary>
    public DateTime PeriodStartUtc { get; init; }
    public DateTime PeriodEndUtc { get; init; }

    // ---- sales ----
    public int SaleCount { get; init; }
    public long? FirstInvoice { get; init; }
    public long? LastInvoice { get; init; }
    public int ItemCount { get; init; }

    /// <summary>Refunds and exchanges that gave money back, and how much (positive). Already taken off GrossSales.</summary>
    public int RefundCount { get; init; }
    public decimal RefundAmount { get; init; }

    /// <summary>Sum of the receipt totals (GST inclusive), before cash rounding.</summary>
    public decimal GrossSales { get; init; }
    public decimal Gst { get; init; }
    public decimal NetSales => GrossSales - Gst;
    public decimal CashRounding { get; init; }

    // ---- tenders ----
    public IReadOnlyList<TenderTotal> Tenders { get; init; } = Array.Empty<TenderTotal>();

    /// <summary>All money kept: equals GrossSales + CashRounding.</summary>
    public decimal TotalTaken => Tenders.Sum(t => t.Amount);

    /// <summary>Cash that should be in the drawer from sales (the opening float is not included).</summary>
    public decimal CashExpected => Tenders.Where(t => t.Tender == TenderType.Cash).Sum(t => t.Amount);

    // ---- activity a manager should check ----
    public int VoidCount { get; init; }
    public decimal VoidAmount { get; init; }
    public int LinesRemoved { get; init; }
    public decimal LinesRemovedAmount { get; init; }
    public int NoSales { get; init; }
    public int CardDeclines { get; init; }
    public int CardOutcomeUnknown { get; init; }
    public int SaveFailures { get; init; }
    public int Reprints { get; init; }

    /// <summary>Wastage dockets (ullages) and their value at cost.</summary>
    public int WastageCount { get; init; }
    public decimal WastageValue { get; init; }

    public IReadOnlyList<EmployeeTotal> ByEmployee { get; init; } = Array.Empty<EmployeeTotal>();

    // ---- what was sold ----

    /// <summary>Sales per department (product category), biggest first.</summary>
    public IReadOnlyList<DepartmentTotal> Departments { get; init; } = Array.Empty<DepartmentTotal>();

    /// <summary>Sales per product line (PLU), biggest first.</summary>
    public IReadOnlyList<ProductTotal> Products { get; init; } = Array.Empty<ProductTotal>();

    /// <summary>Sales per hour of the day (local time), earliest first; only hours with sales.</summary>
    public IReadOnlyList<HourTotal> Hours { get; init; } = Array.Empty<HourTotal>();

    /// <summary>True when an old Z is printed again from the Reports screen.</summary>
    public bool IsReprint { get; init; }

    // ---- period reports (weekly / monthly / yearly): set only when this adds up closed days ----

    /// <summary>"WEEKLY REPORT", "MONTHLY REPORT"… Null for an X reading or a single Z.</summary>
    public string? Title { get; init; }

    /// <summary>Trading days asked for (inclusive).</summary>
    public DateOnly? RangeFrom { get; init; }
    public DateOnly? RangeTo { get; init; }

    /// <summary>Each daily Z included, oldest first.</summary>
    public IReadOnlyList<DayTotal> Days { get; init; } = Array.Empty<DayTotal>();
}

/// <param name="Name">An owner-added tender's name ("Account"); null for the built-in ones.</param>
public sealed record TenderTotal(TenderType Tender, int Count, decimal Amount, string? Name = null)
{
    public string Label => Name ?? Tender switch
    {
        TenderType.Eftpos => "EFTPOS",
        TenderType.GiftCard => "Gift cards",
        TenderType.StoreCredit => "Store credit",
        TenderType.Account => "On account",
        TenderType.Points => "Loyalty points",
        TenderType.Other => "Other",
        _ => Tender.ToString()
    };
}

public sealed record EmployeeTotal(string Employee, int SaleCount, decimal Amount);

public sealed record DepartmentTotal(string Department, int Quantity, decimal Amount);

public sealed record ProductTotal(string Sku, string Name, int Quantity, decimal Amount);

/// <param name="Hour">0–23, local time.</param>
public sealed record HourTotal(int Hour, int SaleCount, decimal Amount);

/// <summary>Which parts of the report to print. Sales, tenders and cash in drawer are always printed.</summary>
public sealed record ReportSections
{
    public bool Departments { get; init; } = true;
    public bool Hourly { get; init; } = true;
    public bool Employees { get; init; } = true;
    public bool Activity { get; init; } = true;

    /// <summary>Every product sold. Off by default: it can be a long printout.</summary>
    public bool Products { get; init; }
}

/// <summary>What happens automatically when the day is closed, and where report files are saved.</summary>
public sealed record ReportOutput
{
    public bool PrintZ { get; init; } = true;
    public bool SavePdfOnZ { get; init; } = true;
    public bool SaveCsvOnZ { get; init; }

    /// <summary>Folder for saved reports. Empty = %LOCALAPPDATA%\NepPOS\Reports.</summary>
    public string Folder { get; init; } = "";
}

/// <summary>Saves report files (PDF, CSV) into this register's report folder.</summary>
public interface IReportFileStore
{
    /// <summary>The folder in use (the setting, or the default).</summary>
    string Folder { get; }

    /// <summary>
    /// Saves into Folder\yyyy\MM and returns the full path. An existing file is never overwritten:
    /// " (2)", " (3)"… is added. Throws if the folder can't be written.
    /// </summary>
    Task<string> SaveAsync(string fileName, byte[] content, CancellationToken cancellationToken = default);

    /// <summary>Opens the folder in File Explorer.</summary>
    void OpenFolder();
}

/// <summary>One closed day inside a period report.</summary>
public sealed record DayTotal(DateOnly TradingDay, int ZNumber, int SaleCount, decimal GrossSales);

/// <summary>Builds and closes end-of-day reports for this register.</summary>
public interface IEndOfDayReportService
{
    /// <summary>X reading: totals since the last Z. Closes nothing.</summary>
    Task<EndOfDayReport> GetCurrentAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Z report: the same totals, then the day is closed (recorded in the journal) so the next
    /// report starts from zero. Throws if the close could not be recorded.
    /// </summary>
    Task<EndOfDayReport> CloseDayAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Weekly / monthly / yearly report: adds up every daily Z whose trading day is between
    /// <paramref name="from"/> and <paramref name="to"/>. Resets nothing; the day still open is not included.
    /// </summary>
    Task<EndOfDayReport> GetPeriodAsync(DateOnly from, DateOnly to, string title, CancellationToken cancellationToken = default);

    /// <summary>The most recent Z, rebuilt exactly as it was closed, for a reprint. Null if no day has been closed yet.</summary>
    Task<EndOfDayReport?> GetLastZAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// The money rules of the end-of-day report. No database, so every total is unit tested.
/// </summary>
public static class EndOfDayCalculator
{
    /// <param name="sales">Sales in the period. Only completed ones are counted.</param>
    /// <param name="journal">Journal entries in the period (voids, removed lines, no sales…).</param>
    public static EndOfDayReport Calculate(IEnumerable<SaleTransaction> sales, IEnumerable<JournalEntry> journal)
    {
        ArgumentNullException.ThrowIfNull(sales);
        ArgumentNullException.ThrowIfNull(journal);

        var completed = sales.Where(s => s.Status == SaleTransactionStatus.Completed).ToList();
        var entries = journal.ToList();

        // Per sale, the same rounded figures printed on its receipt, so the report matches the receipts.
        static decimal Cents(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

        var payments = completed.SelectMany(s => s.Payments).ToList();

        // Cash and EFTPOS are always listed, even at $0.00, so the cashier sees every tender; the others when used.
        // Refunds are negative payments, so each tender is the money it kept after refunds.
        var tenders = new[] { TenderType.Cash, TenderType.Eftpos }
            .Select(type =>
            {
                var ofType = payments.Where(p => p.TenderType == type).ToList();
                return new TenderTotal(type, ofType.Count, ofType.Sum(p => p.Amount));
            })
            .Concat(payments
                .Where(p => p.TenderType is not (TenderType.Cash or TenderType.Eftpos))
                .GroupBy(p => new { p.TenderType, Name = p.TenderType == TenderType.Other ? p.TenderName ?? "Other" : null })
                .OrderBy(g => g.Key.TenderType).ThenBy(g => g.Key.Name)
                .Select(g => new TenderTotal(g.Key.TenderType, g.Count(), g.Sum(p => p.Amount), g.Key.Name)))
            .ToList();
        var refunds = completed.Where(s => s.GrandTotal < 0).ToList();

        var byEmployee = completed
            .GroupBy(s => string.IsNullOrWhiteSpace(s.EmployeeName) ? "Unknown" : s.EmployeeName!)
            .Select(g => new EmployeeTotal(g.Key, g.Count(), g.Sum(s => Cents(s.GrandTotal))))
            .OrderByDescending(e => e.Amount)
            .ToList();

        var lines = completed.SelectMany(s => s.LineItems).ToList();

        // Lines kept before departments were recorded on the sale show as "No department".
        var departments = lines
            .GroupBy(li => li.Category ?? "No department")
            .Select(g => new DepartmentTotal(g.Key, g.Sum(li => li.Quantity), g.Sum(li => Cents(li.LineTotalIncGst))))
            .OrderByDescending(d => d.Amount)
            .ToList();

        var products = lines
            .GroupBy(li => new { li.Sku, li.ProductName })
            .Select(g => new ProductTotal(g.Key.Sku, g.Key.ProductName, g.Sum(li => li.Quantity), g.Sum(li => Cents(li.LineTotalIncGst))))
            .OrderByDescending(p => p.Amount)
            .ThenBy(p => p.Name)
            .ToList();

        var hours = completed
            .GroupBy(s => s.CreatedAtUtc.ToLocalTime().Hour)
            .Select(g => new HourTotal(g.Key, g.Count(), g.Sum(s => Cents(s.GrandTotal))))
            .OrderBy(h => h.Hour)
            .ToList();

        int Count(JournalEventType type) => entries.Count(e => e.EventType == type);

        var invoices = completed.Where(s => s.InvoiceNumber is not null).Select(s => s.InvoiceNumber!.Value).ToList();

        return new EndOfDayReport
        {
            SaleCount = completed.Count,
            FirstInvoice = invoices.Count == 0 ? null : invoices.Min(),
            LastInvoice = invoices.Count == 0 ? null : invoices.Max(),
            ItemCount = completed.Sum(s => s.LineItems.Sum(li => li.Quantity)),
            RefundCount = refunds.Count,
            RefundAmount = refunds.Sum(s => -Cents(s.GrandTotal)),
            GrossSales = completed.Sum(s => Cents(s.GrandTotal)),
            Gst = completed.Sum(s => Cents(s.GstTotal)),
            CashRounding = completed.Sum(s => s.CashRounding),
            Tenders = tenders,
            // A held sale deleted without being sold is a void too (it was rung up, then thrown away).
            VoidCount = Count(JournalEventType.SaleVoided) + Count(JournalEventType.HeldSaleDeleted),
            VoidAmount = entries.Where(e => e.EventType is JournalEventType.SaleVoided or JournalEventType.HeldSaleDeleted).Sum(e => e.Amount ?? 0),
            LinesRemoved = Count(JournalEventType.LineRemoved),
            LinesRemovedAmount = entries.Where(e => e.EventType == JournalEventType.LineRemoved).Sum(e => e.Amount ?? 0),
            NoSales = Count(JournalEventType.NoSale),
            CardDeclines = Count(JournalEventType.CardDeclined),
            CardOutcomeUnknown = Count(JournalEventType.CardOutcomeUnknown),
            SaveFailures = Count(JournalEventType.SaleSaveFailed),
            Reprints = Count(JournalEventType.ReceiptReprinted),
            WastageCount = Count(JournalEventType.WastageRecorded),
            WastageValue = entries.Where(e => e.EventType == JournalEventType.WastageRecorded).Sum(e => e.Amount ?? 0),
            ByEmployee = byEmployee,
            Departments = departments,
            Products = products,
            Hours = hours
        };
    }
}
