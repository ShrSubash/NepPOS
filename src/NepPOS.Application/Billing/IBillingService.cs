using NepPOS.Domain.Entities;

namespace NepPOS.Application.Billing;

/// <summary>Which documents the list shows.</summary>
public enum BillingFilter
{
    /// <summary>Quotes not yet accepted, declined or invoiced; invoices not yet paid or void (drafts included).</summary>
    Open = 1,

    /// <summary>Invoices past their due date with money owing.</summary>
    Overdue = 2,

    All = 3
}

/// <summary>Payment methods offered when recording a payment.</summary>
public static class BillingPaymentMethods
{
    /// <summary>The customer already paid through the till's "Payment on account": only marks the invoice paid.</summary>
    public const string PaidAtTill = "Paid at the till";

    public static readonly IReadOnlyList<string> All = new[] { "Bank transfer", "Cash", "Card", "Cheque", PaidAtTill };
}

/// <summary>Dates and numbers for quotes and invoices.</summary>
public static class BillingRules
{
    /// <summary>When an invoice is due: the customer's terms in days (0 = on receipt).</summary>
    public static DateOnly InvoiceDue(DateOnly issued, int termsDays) => issued.AddDays(Math.Max(0, termsDays));

    /// <summary>
    /// The quick picks under an invoice's due date, from its invoice date: in 7 and 14 days, the 1st, the 20th and the end of
    /// next month, and the customer's own terms (the default: on the invoice date when they have none).
    /// </summary>
    public static IReadOnlyList<(string Label, DateOnly Date)> DueDateOptions(DateOnly issued, int termsDays)
    {
        var nextMonth = new DateOnly(issued.Year, issued.Month, 1).AddMonths(1);
        return new[]
        {
            ("In 7 days", issued.AddDays(7)),
            ("In 14 days", issued.AddDays(14)),
            ("1st of next month", nextMonth),
            ("20th of next month", nextMonth.AddDays(19)),
            ("End of next month", nextMonth.AddMonths(1).AddDays(-1)),
            ("Reset to default due date", InvoiceDue(issued, termsDays))
        };
    }

    /// <summary>How long a quote stands (Manage → Quotes &amp; invoices → Settings), at least a day.</summary>
    public static DateOnly QuoteValidUntil(DateOnly issued, int validDays) => issued.AddDays(Math.Max(1, validDays));

    public static string Prefix(BillingKind kind) => kind == BillingKind.Quote ? "QU-" : "INV-";

    /// <summary>The number after <paramref name="lastNumber"/> ("INV-00041" → "INV-00042"); the first is 00001.</summary>
    public static string NextNumber(BillingKind kind, string? lastNumber)
    {
        var prefix = Prefix(kind);
        var last = lastNumber != null && lastNumber.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                   && int.TryParse(lastNumber[prefix.Length..], out var n) ? n : 0;
        return $"{prefix}{last + 1:D5}";
    }

    /// <summary>A problem that stops a document being saved, or null.</summary>
    public static string? Problem(BillingDocument document)
    {
        if (document.CustomerId == Guid.Empty)
            return "Choose the customer.";
        var lines = document.Lines.Where(l => !string.IsNullOrWhiteSpace(l.Description)).ToList();
        if (lines.Count == 0)
            return "Add at least one line.";
        if (lines.Any(l => l.Quantity <= 0))
            return "Quantities must be more than 0.";
        if (lines.Any(l => l.UnitPrice < 0))
            return "Prices can't be negative. Use a credit for money back.";
        if (document.DueDate < document.IssueDate)
            return document.Kind == BillingKind.Quote ? "\"Valid until\" can't be before the quote date." : "The due date can't be before the invoice date.";
        return null;
    }
}

/// <summary>
/// Quotes and invoices for customers. An issued invoice is charged to the customer's account (so Debtors,
/// statements and overdue ageing include it, at every store); payments recorded here come off the account.
/// Throws <see cref="InvalidOperationException"/> with a message a person can act on.
/// </summary>
public interface IBillingService
{
    Task<IReadOnlyList<BillingDocument>> ListAsync(BillingKind kind, BillingFilter filter, string? search = null, CancellationToken cancellationToken = default);

    Task<BillingDocument?> GetAsync(int id, CancellationToken cancellationToken = default);

    /// <summary>Adds (Id 0, gets the next number) or updates a draft. Quotes can also be changed after sending, until accepted.</summary>
    Task<BillingDocument> SaveAsync(BillingDocument document, CancellationToken cancellationToken = default);

    Task DeleteDraftAsync(int id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Quote: marked sent. Invoice: issued — charged to the customer's account with its due date, and can no
    /// longer be changed (void it instead). Call before emailing or printing it for the customer.
    /// </summary>
    Task<BillingDocument> SendAsync(int id, string? employeeName, CancellationToken cancellationToken = default);

    /// <summary>The customer said yes or no to a quote.</summary>
    Task SetQuoteOutcomeAsync(int id, bool accepted, CancellationToken cancellationToken = default);

    /// <summary>Makes a draft invoice from a quote (same lines, due by the customer's terms); the quote becomes Invoiced.</summary>
    Task<BillingDocument> InvoiceQuoteAsync(int quoteId, string? employeeName, CancellationToken cancellationToken = default);

    /// <summary>Money received: comes off the customer's account (except "Paid at the till"). Paid in full → Paid.</summary>
    Task<BillingDocument> RecordPaymentAsync(int id, decimal amount, string method, DateOnly paidOn, string? employeeName,
        CancellationToken cancellationToken = default);

    /// <summary>Cancels an issued invoice with nothing paid: its charge comes off the account.</summary>
    Task VoidAsync(int id, string reason, string? employeeName, CancellationToken cancellationToken = default);

    /// <summary>Records that a payment reminder was sent.</summary>
    Task MarkRemindedAsync(int id, CancellationToken cancellationToken = default);
}
