namespace NepPOS.Domain.Entities;

/// <summary>
/// One change to a customer's loyalty points: earned on a sale, used to pay, taken back on a refund, or set by the
/// website. <see cref="Id"/> is the sync event's id, so a change from another register is applied once.
/// </summary>
public sealed class LoyaltyMovement
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }

    /// <summary>Positive = added, negative = taken off.</summary>
    public int Points { get; set; }

    /// <summary>"Earned", "Used" (paid with, or given back on a refund) or "Website" (the website's balance).</summary>
    public string Kind { get; set; } = "";

    public Guid? SaleId { get; set; }
    public long? InvoiceNumber { get; set; }
    public DateTime AtUtc { get; set; }
    public string Note { get; set; } = "";

    /// <summary>"STORE-001 / REG-001", or "Website".</summary>
    public string? Where { get; set; }
}
