using NepPOS.Domain.Entities;

namespace NepPOS.Application.Catalog;

/// <summary>
/// The rules for a product's PLU, barcode and name when it's added or edited by hand: suggest the next free PLU,
/// and never let two products share a PLU or a barcode. Kept apart so they're easy to test.
/// </summary>
public static class PluRules
{
    /// <summary>One more than the highest number PLU in use (1 when there are none). Letters-and-numbers PLUs are skipped.</summary>
    public static string NextFree(IEnumerable<string?> plusInUse)
    {
        ArgumentNullException.ThrowIfNull(plusInUse);
        long highest = 0;
        foreach (var plu in plusInUse)
        {
            if (long.TryParse(plu?.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
                && number > highest && number < 99_999_999)
                highest = number;
        }
        return (highest + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The product already using this PLU (not counting the one being edited), or null.</summary>
    public static Product? PluTakenBy(string? plu, int editingId, IEnumerable<Product> products) =>
        string.IsNullOrWhiteSpace(plu) ? null
            : products.FirstOrDefault(p => p.Id != editingId && string.Equals(p.Plu?.Trim(), plu.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The product already using this barcode (not counting the one being edited), or null.</summary>
    public static Product? BarcodeTakenBy(string? barcode, int editingId, IEnumerable<Product> products) =>
        string.IsNullOrWhiteSpace(barcode) ? null
            : products.FirstOrDefault(p => p.Id != editingId && string.Equals(p.Barcode?.Trim(), barcode.Trim(), StringComparison.Ordinal));

    /// <summary>Why this product can't be saved, or null.</summary>
    public static string? Problem(Product editing, IEnumerable<Product> products)
    {
        ArgumentNullException.ThrowIfNull(editing);
        ArgumentNullException.ThrowIfNull(products);
        var all = products as IReadOnlyCollection<Product> ?? products.ToList();
        if (string.IsNullOrWhiteSpace(editing.Name))
            return "Give the product a name.";
        if (editing.Price < 0)
            return "The price can't be below $0.";
        if (Customers.TradePricing.Problem(editing.TradePrice, editing.Price) is { } trade)
            return trade;
        if (PluTakenBy(editing.Plu, editing.Id, all) is { } pluOwner)
            return $"PLU {editing.Plu!.Trim()} is already {pluOwner.Name}{(pluOwner.IsActive ? "" : " (deactivated)")}. Use {NextFree(all.Select(p => p.Plu))}.";
        if (BarcodeTakenBy(editing.Barcode, editing.Id, all) is { } barcodeOwner)
            return $"Barcode {editing.Barcode!.Trim()} is already on {barcodeOwner.Name}.";
        return null;
    }
}
