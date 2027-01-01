namespace NepPOS.Domain.Entities;

/// <summary>
/// An order from a table's QR code (Hospitality), as it arrived from Head Office. The till set to receive QR orders
/// prints its docket and adds it to the table, then marks it handled. Its lines are stored as JSON.
/// </summary>
public sealed class QrTableOrder
{
    public Guid Id { get; set; }
    public string Table { get; set; } = "";

    /// <summary>The store's QR order number, as the customer's phone shows it ("#27"). 0 = none.</summary>
    public int Number { get; set; }
    public string? CustomerName { get; set; }
    public string? Note { get; set; }
    public string LinesJson { get; set; } = "[]";
    public decimal Total { get; set; }
    public DateTime PlacedUtc { get; set; }

    /// <summary>When it was decided (accepted, rejected or expired). Null = still waiting.</summary>
    public DateTime? HandledUtc { get; set; }

    /// <summary>Waiting, Accepted, Rejected or Expired (see NepPOS.Contracts.Orders.QrOrderStatus).</summary>
    public string Status { get; set; } = "Waiting";
}
