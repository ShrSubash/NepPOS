namespace NepPOS.Domain.Entities;

public enum LaybyStatus
{
    /// <summary>Being paid off; the goods are kept aside.</summary>
    Open = 0,

    /// <summary>Paid in full and collected (the goods sale is <see cref="Layby.CompletedSaleId"/>).</summary>
    Completed = 1,

    /// <summary>Cancelled: what was paid, less any fee, was refunded.</summary>
    Cancelled = 2
}

/// <summary>
/// A lay-by: goods kept aside while the customer pays them off, collected when paid. The same on every register
/// of the store. Its items are stored as JSON (see NepPOS.Application.Laybys); stock comes off when they're collected.
/// </summary>
public sealed class Layby
{
    public Guid Id { get; set; }

    /// <summary>"LB-12345678": on the customer's slip, and how they're found at the till.</summary>
    public string Number { get; set; } = "";

    public Guid? CustomerId { get; set; }
    public string CustomerName { get; set; } = "";
    public string? Phone { get; set; }

    /// <summary>JSON list of the items, at the price agreed when it started.</summary>
    public string LinesJson { get; set; } = "[]";

    /// <summary>What the items come to, GST inclusive.</summary>
    public decimal Total { get; set; }

    /// <summary>What's been paid so far: the sum of its <see cref="LaybyPayment"/>s.</summary>
    public decimal Paid { get; set; }

    /// <summary>When it should be paid off. Null = no date.</summary>
    public DateOnly? DueDate { get; set; }

    public LaybyStatus Status { get; set; }
    public string? Note { get; set; }
    public string? EmployeeName { get; set; }

    /// <summary>The sale that collected it.</summary>
    public Guid? CompletedSaleId { get; set; }

    public DateTime CreatedUtc { get; set; }

    /// <summary>The newest change wins when two registers change the same lay-by.</summary>
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>
/// Money paid onto a lay-by (positive), or refunded when it's cancelled (negative). Append-only, identified by a
/// GUID, so every register of the store can copy every payment without clashing.
/// </summary>
public sealed class LaybyPayment
{
    public Guid Id { get; set; }
    public Guid LaybyId { get; set; }
    public decimal Amount { get; set; }
    public DateTime AtUtc { get; set; }
    public Guid? SaleId { get; set; }
    public long? InvoiceNumber { get; set; }
    public string? EmployeeName { get; set; }

    /// <summary>Which store and register took it.</summary>
    public string Where { get; set; } = "";
}
