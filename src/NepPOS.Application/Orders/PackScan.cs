using NepPOS.Domain.Entities;

namespace NepPOS.Application.Orders;

/// <summary>What happened when an item was scanned while packing a web order.</summary>
public sealed record PackScanResult(WebOrderLine? Line, int Found, string Message, bool IsProblem)
{
    public static PackScanResult Problem(string message) => new(null, 0, message, true);
}

/// <summary>
/// Scan to pack (Web orders, while picking): each scanned item counts up its line, so a wrong item or one too many is
/// caught at the bag instead of at the customer's door. Pure, so it's easy to test; the page keeps the counts.
/// </summary>
public static class PackScan
{
    /// <summary>
    /// Counts <paramref name="units"/> of <paramref name="product"/> into the order (a 6-pack barcode counts 6).
    /// <paramref name="found"/> is the page's count per line id and is updated when the scan fits.
    /// </summary>
    public static PackScanResult Count(WebOrder order, Product product, int units, IDictionary<int, int> found)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(product);
        ArgumentNullException.ThrowIfNull(found);
        units = Math.Max(1, units);

        var lines = order.Lines.Where(l => l.ProductSyncId == product.SyncId).OrderBy(l => l.LineNumber).ToList();
        if (lines.Count == 0)
            return PackScanResult.Problem($"{product.Name} isn't in this order. Put it back.");

        // The same product can be on two lines: fill the first that still needs it.
        foreach (var line in lines)
        {
            var have = Of(line, found);
            if (have + units > line.Quantity) continue;
            found[line.Id] = have + units;
            var left = order.Lines.Where(l => l.ProductSyncId is not null).Sum(l => Math.Max(0, l.Quantity - Of(l, found)));
            return new PackScanResult(line, have + units,
                $"✓ {line.Name}: {have + units} of {line.Quantity}" + (left == 0 ? ". Everything is packed." : $". {left} more to go."), false);
        }

        var first = lines[0];
        return new PackScanResult(first, Of(first, found),
            units > 1 && lines.Any(l => Of(l, found) < l.Quantity)
                ? $"{product.Name}: that pack has {units}, but only {lines.Sum(l => l.Quantity - Of(l, found))} more are needed."
                : $"Already have {lines.Sum(l => Of(l, found))} of {lines.Sum(l => l.Quantity)} {product.Name}. Put that one back.", true);
    }

    /// <summary>The stock lines still short, for the warning before "Packed — ready".</summary>
    public static IReadOnlyList<(WebOrderLine Line, int Missing)> Short(WebOrder order, IReadOnlyDictionary<int, int> found) =>
        order.Lines.Where(l => l.ProductSyncId is not null)
            .Select(l => (Line: l, Missing: l.Quantity - (found.TryGetValue(l.Id, out var f) ? f : l.Supplied)))
            .Where(x => x.Missing > 0)
            .OrderBy(x => x.Line.LineNumber)
            .ToList();

    private static int Of(WebOrderLine line, IDictionary<int, int> found) => found.TryGetValue(line.Id, out var f) ? f : line.Supplied;
}
