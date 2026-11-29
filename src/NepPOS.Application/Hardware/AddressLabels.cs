using System.Text.RegularExpressions;
using NepPOS.Domain.Entities;

namespace NepPOS.Application.Hardware;

/// <summary>Label sizes for a label printer (Zebra, Brother QL, Dymo, Rollo… installed as a Windows printer).</summary>
public enum LabelSize
{
    /// <summary>100 × 150 mm (4 × 6"): the usual shipping label, also Australia Post and Sendle size.</summary>
    Label100x150,

    /// <summary>62 × 100 mm: Brother QL 62 mm roll.</summary>
    Label62x100,

    /// <summary>102 × 59 mm: Dymo 4XL / small shipping label.</summary>
    Label102x59
}

/// <summary>This register's label printer (Manage → Receipt &amp; Printer).</summary>
public sealed record LabelPrinterSettings
{
    /// <summary>The Windows printer. Empty = no label printer.</summary>
    public string PrinterName { get; init; } = "";

    public LabelSize Size { get; init; } = LabelSize.Label100x150;

    /// <summary>Print the labels when a website order is marked "Packed — ready".</summary>
    public bool PrintWhenReady { get; init; }
}

/// <summary>One line on a label. <see cref="Size"/> is in points on a 100 mm wide label; smaller labels scale it down.</summary>
public sealed record LabelLine(string Text, float Size, bool Bold = false);

/// <summary>One label: its lines top to bottom, then a Code 128 barcode of <see cref="Barcode"/> (the order number).</summary>
public sealed record AddressLabel(IReadOnlyList<LabelLine> Lines, string? Barcode, string Footer);

/// <summary>Builds delivery and pickup labels for a website order, one per bag ("Bag 2 of 3").</summary>
public static class AddressLabels
{
    public const int MaxBags = 20;

    public static (float WidthMm, float HeightMm) Millimetres(LabelSize size) => size switch
    {
        LabelSize.Label62x100 => (62f, 100f),
        LabelSize.Label102x59 => (102f, 59f),
        _ => (100f, 150f)
    };

    /// <summary>The labels for <paramref name="order"/>: <paramref name="bags"/> of them (1–20).</summary>
    public static IReadOnlyList<AddressLabel> For(WebOrder order, int bags, string storeName, string? storePhone)
    {
        ArgumentNullException.ThrowIfNull(order);
        bags = Math.Clamp(bags, 1, MaxBags);
        var delivery = string.Equals(order.Fulfilment, "Delivery", StringComparison.OrdinalIgnoreCase);
        var when = order.WantedUtc is { } wanted
            ? (delivery ? "Deliver " : "Ready ") + wanted.ToLocalTime().ToString("ddd d MMM h:mm tt")
            : null;
        var from = string.IsNullOrWhiteSpace(storePhone) ? storeName : $"{storeName} · {storePhone.Trim()}";

        var labels = new List<AddressLabel>(bags);
        for (var bag = 1; bag <= bags; bag++)
        {
            var lines = new List<LabelLine>
            {
                new(delivery ? "DELIVER TO" : "PICKUP · COLLECT", 9, Bold: true),
                new(order.CustomerName.Trim(), 20, Bold: true)
            };
            if (delivery)
                lines.AddRange(TidyAddress(order.Address).Select(a => new LabelLine(a, 14)));
            if (!string.IsNullOrWhiteSpace(order.Phone))
                lines.Add(new LabelLine("Ph " + order.Phone.Trim(), 13));
            if (when is not null)
                lines.Add(new LabelLine(when, 12, Bold: true));
            if (!string.IsNullOrWhiteSpace(order.Note))
                lines.Add(new LabelLine("Note: " + order.Note.Trim(), 10));
            lines.Add(new LabelLine($"Order #{order.Reference}", 11));
            lines.Add(new LabelLine(bags > 1 ? $"Bag {bag} of {bags}" : "1 bag", 16, Bold: true));

            labels.Add(new AddressLabel(lines, BarcodeText(order.Reference), "From " + from));
        }
        return labels;
    }

    /// <summary>
    /// The delivery address as label lines, without the repeats the website sometimes sends
    /// ("Minto, Horsfield Bay 2218, Horsfield Bay, Horsfield Bay, NSW 2218" → "Minto", "Horsfield Bay NSW 2218").
    /// </summary>
    public static IReadOnlyList<string> TidyAddress(string? address)
    {
        var parts = new List<string>();
        foreach (var raw in (address ?? "").Split(new[] { ',', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var part = Regex.Replace(raw, @"\s+", " ");
            if (!parts.Contains(part, StringComparer.OrdinalIgnoreCase))
                parts.Add(part);
        }

        // "Horsfield Bay" is dropped when "Horsfield Bay 2218" is there too.
        parts = parts.Where(p => !parts.Any(o => o.Length > p.Length && o.StartsWith(p + " ", StringComparison.OrdinalIgnoreCase))).ToList();

        // Last part "NSW 2218" and a suburb with the same postcode: one line "Horsfield Bay NSW 2218".
        if (parts.Count >= 2 && Regex.Match(parts[^1], @"^(?<state>[A-Za-z]{2,3})\s+(?<pc>\d{4})$") is { Success: true } last)
        {
            var postcode = last.Groups["pc"].Value;
            var state = last.Groups["state"].Value.ToUpperInvariant();
            var i = parts.FindLastIndex(parts.Count - 2, p => p.EndsWith(" " + postcode, StringComparison.Ordinal));
            if (i >= 0)
            {
                parts[i] = $"{parts[i][..^postcode.Length].TrimEnd()} {state} {postcode}";
                parts.RemoveAt(parts.Count - 1);
            }
        }
        return parts;
    }

    // Code 128 set B holds printable ASCII; anything else and there's no barcode (the number is printed anyway).
    private static string? BarcodeText(string? reference)
    {
        var text = reference?.Trim();
        return string.IsNullOrEmpty(text) || text.Length > 30 || text.Any(c => c < 32 || c > 126) ? null : text;
    }
}
