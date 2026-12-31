using NepPOS.Domain.Enums;

namespace NepPOS.Domain.Entities;

public sealed class Product
{
    public int Id { get; set; }

    /// <summary>
    /// The product's id outside this register (Head Office, the website). Never changes once set;
    /// <see cref="Id"/> is only this register's own number.
    /// </summary>
    public Guid SyncId { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public decimal? CostPrice { get; set; }
    public string Category { get; set; } = string.Empty;
    public string? ImageUrl { get; set; }
    public string? Barcode { get; set; }
    public string? Plu { get; set; }
    public decimal StockOnHand { get; set; }
    public string? ProductUrl { get; set; }
    public int PointsPerUnit { get; set; }
    public bool EnableOnWebsite { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>Cost of one single on the latest delivery, ex GST. <see cref="CostPrice"/> is the average cost.</summary>
    public decimal? LastCost { get; set; }

    /// <summary>GST-free (fresh food, some basics). False = 10% GST included in the price.</summary>
    public bool IsGstFree { get; set; }

    /// <summary>Order more when stock on hand falls to this (singles). Null = not tracked.</summary>
    public decimal? ReorderPoint { get; set; }

    /// <summary>How many singles a suggested order brings in. Null = enough to reach twice the reorder point.</summary>
    public decimal? ReorderQuantity { get; set; }

    /// <summary>The stock on hand last sent to Head Office (for the website). Null = never sent.</summary>
    public decimal? StockSent { get; set; }

    /// <summary>The price each for trade customers (Manage → Customers → Trade customer). Null = the normal price.</summary>
    public decimal? TradePrice { get; set; }

    /// <summary>18+ only (tobacco, vapes, alcohol): the cashier confirms the customer's age before it goes on a sale.</summary>
    public bool AgeRestricted { get; set; }

    /// <summary>The usual supplier.</summary>
    public int? SupplierId { get; set; }

    /// <summary>
    /// Changes stock on hand and returns the movement that explains it, to be saved in the same
    /// transaction. <paramref name="quantity"/> is in singles: positive in, negative out.
    /// </summary>
    public StockMovement MoveStock(StockMovementType type, decimal quantity, string? reference, DateTime atUtc,
        decimal? unitCost = null, string? employeeName = null)
    {
        StockOnHand += quantity;
        return new StockMovement
        {
            ProductId = Id,
            Product = this,
            Type = type,
            Quantity = quantity,
            UnitCost = unitCost,
            Reference = reference,
            EmployeeName = employeeName,
            AtUtc = atUtc
        };
    }
}