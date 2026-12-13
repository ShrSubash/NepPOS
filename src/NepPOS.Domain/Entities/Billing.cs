namespace NepPOS.Domain.Entities;

public enum BillingKind
{
    Quote = 1,
    Invoice = 2
}

/// <summary>
/// Quote: Draft → Sent → Accepted / Declined → Invoiced (turned into an invoice).
/// Invoice: Draft → Sent (issued: charged to the customer's account) → Paid, or Void.
/// Part paid and overdue aren't statuses: they come from the amount paid and the due date.
/// </summary>
public enum BillingStatus
{
    Draft = 1,
    Sent = 2,
    Accepted = 3,
    Declined = 4,
    Invoiced = 5,
    Paid = 6,
    Void = 7
}

/// <summary>
/// A quote or an invoice for a customer. Prices include GST, like the till. An issued invoice is a charge on the
/// customer's account (Debtors, statements, overdue ageing), and payments come off it.
/// </summary>
public sealed class BillingDocument
{
    public int Id { get; set; }
    public BillingKind Kind { get; set; }

    /// <summary>"QU-00012" or "INV-00034".</summary>
    public string Number { get; set; } = "";

    public Guid CustomerId { get; set; }

    // Copied when saved, so the document stays as it was sent even if the customer's details change.
    public string CustomerName { get; set; } = "";
    public string? CustomerEmail { get; set; }
    public string? CustomerAddress { get; set; }

    /// <summary>The customer's ABN, printed under their address.</summary>
    public string? CustomerAbn { get; set; }

    /// <summary>The customer's order or job number, printed on the document.</summary>
    public string? Reference { get; set; }

    public DateOnly IssueDate { get; set; }

    /// <summary>Quote: valid until. Invoice: payment due.</summary>
    public DateOnly DueDate { get; set; }

    public BillingStatus Status { get; set; } = BillingStatus.Draft;

    /// <summary>Printed under the lines (what's included, delivery, conditions).</summary>
    public string? Note { get; set; }

    public decimal AmountPaid { get; set; }

    public DateTime CreatedUtc { get; set; }
    public DateTime? SentUtc { get; set; }
    public DateTime? LastReminderUtc { get; set; }

    /// <summary>Invoice made from a quote: the quote. Quote turned into an invoice: the invoice.</summary>
    public int? LinkedId { get; set; }

    /// <summary>The account charge an issued invoice made.</summary>
    public Guid? AccountEntryId { get; set; }

    public string? EmployeeName { get; set; }
    public string? VoidReason { get; set; }

    public List<BillingLine> Lines { get; set; } = new();
    public List<BillingPayment> Payments { get; set; } = new();

    public decimal Total => Lines.Sum(l => l.LineTotal);
    public decimal Gst => Lines.Sum(l => l.Gst);
    public decimal Outstanding => Kind == BillingKind.Invoice && Status == BillingStatus.Sent ? Math.Max(0m, Total - AmountPaid) : 0m;

    public bool IsOverdue(DateOnly today) => Outstanding > 0 && DueDate < today;
    public bool IsExpired(DateOnly today) => Kind == BillingKind.Quote && Status == BillingStatus.Sent && DueDate < today;

    /// <summary>What to show: Draft, Sent, Part paid, Overdue, Paid, Accepted, Expired…</summary>
    public string StatusText(DateOnly today) => Status switch
    {
        BillingStatus.Sent when Kind == BillingKind.Invoice && IsOverdue(today) => "Overdue",
        BillingStatus.Sent when Kind == BillingKind.Invoice && AmountPaid > 0 => "Part paid",
        BillingStatus.Sent when Kind == BillingKind.Invoice => "Awaiting payment",
        BillingStatus.Sent when IsExpired(today) => "Expired",
        BillingStatus.Invoiced => "Invoiced",
        _ => Status.ToString()
    };
}

/// <summary>One line: a product or anything typed (labour, delivery). Price per unit includes GST.</summary>
public sealed class BillingLine
{
    public int Id { get; set; }
    public int DocumentId { get; set; }
    public int? ProductId { get; set; }
    public string Description { get; set; } = "";
    public decimal Quantity { get; set; } = 1;
    public decimal UnitPrice { get; set; }

    /// <summary>0.10 = GST included; 0 = GST-free.</summary>
    public decimal GstRate { get; set; }

    public int SortOrder { get; set; }

    public decimal LineTotal => Math.Round(Quantity * UnitPrice, 2, MidpointRounding.AwayFromZero);
    public decimal Gst => GstRate <= 0 ? 0m : Math.Round(LineTotal - LineTotal / (1 + GstRate), 2, MidpointRounding.AwayFromZero);
}

/// <summary>Money received against an invoice.</summary>
public sealed class BillingPayment
{
    public int Id { get; set; }
    public int DocumentId { get; set; }
    public DateOnly PaidOn { get; set; }
    public decimal Amount { get; set; }

    /// <summary>"Bank transfer", "Cash", "Card", "Cheque", "Paid at the till".</summary>
    public string Method { get; set; } = "";

    /// <summary>The account payment it made (none for "Paid at the till": the till already took it off the account).</summary>
    public Guid? AccountEntryId { get; set; }

    public string? EmployeeName { get; set; }
    public DateTime CreatedUtc { get; set; }
}
