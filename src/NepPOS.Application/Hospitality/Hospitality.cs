using NepPOS.Application.Hardware;

namespace NepPOS.Application.Hospitality;

/// <summary>Café and restaurant settings (Manage → Hospitality, on a Hospitality edition till).</summary>
public sealed record HospitalitySettings
{
    /// <summary>The kitchen's docket printer (a thermal printer in Windows). Empty = no kitchen dockets.</summary>
    public string KitchenPrinter { get; init; } = "";

    /// <summary>Departments printed in the kitchen, one per line. Empty = every department not sent to the bar.</summary>
    public string KitchenDepartments { get; init; } = "";

    /// <summary>The bar's docket printer (coffee, drinks). Empty = no bar dockets.</summary>
    public string BarPrinter { get; init; } = "";

    /// <summary>Departments printed at the bar, one per line ("Coffee", "Drinks").</summary>
    public string BarDepartments { get; init; } = "";

    /// <summary>Table names, one per line ("1"…"12", "Patio 1", "Bar").</summary>
    public string Tables { get; init; } = string.Join("\n", Enumerable.Range(1, 12));

    /// <summary>Counter orders get a number (on the receipt, the docket and the customer display).</summary>
    public bool OrderNumbers { get; init; } = true;

    /// <summary>A ＋ Tip button on the sale screen.</summary>
    public bool Tips { get; init; } = true;

    /// <summary>QR table ordering is on: each table's QR code opens the menu on the customer's phone.</summary>
    public bool QrEnabled { get; init; }

    /// <summary>This till prints QR orders and adds them to the tables (turn it on for one till only).</summary>
    public bool QrReceiver { get; init; }

    /// <summary>Departments on the QR menu, one per line. Empty = every department.</summary>
    public string QrDepartments { get; init; } = "";

    /// <summary>From Head Office when the menu is published: the start of every table's QR address.</summary>
    public string QrOrderUrl { get; init; } = "";

    public DateTime? QrPublishedUtc { get; init; }

    /// <summary>QR ordering paused (⏸ on the QR orders window): phones say to order at the counter.</summary>
    public bool QrPaused { get; init; }
}

public enum DocketStation
{
    None,
    Kitchen,
    Bar
}

/// <summary>One item on a docket: how many, the item, and its modifiers on their own lines.</summary>
public sealed record DocketItem(int Quantity, string Name, string? Category);

/// <summary>Where each item is made, the docket it prints on, order numbers and tables.</summary>
public static class HospitalityRules
{
    public const string TipSku = "TIP";
    public const string TipCategory = "Tips";
    public const string TablePrefix = "Table ";

    public static IReadOnlyList<string> Lines(string? text) =>
        (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public static IReadOnlyList<string> TableNames(HospitalitySettings settings) => Lines(settings.Tables).Take(100).ToList();

    /// <summary>"Table 5": also the name the order is held under while the table is open.</summary>
    public static string TableLabel(string table) => TablePrefix + table.Trim();

    /// <summary>The table of a held sale's name, or null when it isn't a table.</summary>
    public static string? TableOf(string? heldLabel) =>
        heldLabel is { } label && label.StartsWith(TablePrefix, StringComparison.OrdinalIgnoreCase) && label.Length > TablePrefix.Length
            ? label[TablePrefix.Length..].Trim()
            : null;

    /// <summary>
    /// Where an item is made: the bar if its department is a bar department, else the kitchen if there's a kitchen
    /// printer (and the department is a kitchen one, when they're listed). Nothing else prints.
    /// </summary>
    public static DocketStation StationFor(string? category, HospitalitySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var department = (category ?? "").Trim();
        if (string.Equals(department, TipCategory, StringComparison.OrdinalIgnoreCase))
            return DocketStation.None;
        // Bar departments only count when there's a bar printer; without one, everything goes to the kitchen.
        var bar = settings.BarPrinter.Length > 0 ? Lines(settings.BarDepartments) : Array.Empty<string>();
        if (bar.Contains(department, StringComparer.OrdinalIgnoreCase))
            return DocketStation.Bar;
        if (settings.KitchenPrinter.Length == 0)
            return DocketStation.None;
        var kitchen = Lines(settings.KitchenDepartments);
        if (kitchen.Count == 0)
            return DocketStation.Kitchen;
        return kitchen.Contains(department, StringComparer.OrdinalIgnoreCase) ? DocketStation.Kitchen : DocketStation.None;
    }

    /// <summary>Why nothing on this order would print, or null when something does.</summary>
    public static string? WhyNothingPrints(IEnumerable<string?> categories, HospitalitySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.KitchenPrinter.Length == 0 && settings.BarPrinter.Length == 0)
            return "No kitchen printer is set up: ⚙ Manage → Hospitality → Kitchen printer.";
        var list = categories.ToList();
        if (list.Count == 0 || list.Any(c => StationFor(c, settings) != DocketStation.None))
            return null;
        var departments = string.Join(", ", list.Select(c => string.IsNullOrWhiteSpace(c) ? "(no department)" : c!.Trim()).Distinct());
        return $"Nothing printed: {departments} isn't in the kitchen or bar departments (⚙ Manage → Hospitality).";
    }

    public static string PrinterFor(DocketStation station, HospitalitySettings settings) => station switch
    {
        DocketStation.Kitchen => settings.KitchenPrinter,
        DocketStation.Bar => settings.BarPrinter,
        _ => ""
    };

    /// <summary>A counter order's number, 1–100, from its invoice number (so every register agrees, with nothing to keep).</summary>
    public static int OrderNumber(long invoiceNumber)
    {
        var n = (int)(Math.Abs(invoiceNumber) % 100);
        return n == 0 ? 100 : n;
    }

    /// <summary>
    /// A docket for one station: big heading (the table or order number), the time and who took it, then each item
    /// large with its modifiers under it ("Flat white (Soy, Large)" → "Flat white" / "  + Soy" / "  + Large").
    /// </summary>
    public static ReceiptDocument BuildDocket(DocketStation station, string heading, string? customer, IReadOnlyList<DocketItem> items,
        DateTime atLocal, string? server, int lineWidth, bool addition = false, string? banner = null, string? note = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        var lines = new List<ReceiptLine>
        {
            new(station == DocketStation.Bar ? "BAR" : "KITCHEN", ReceiptAlign.Center, Bold: true),
            new(heading.ToUpperInvariant(), ReceiptAlign.Center, Bold: true, Large: true)
        };
        if (addition)
            lines.Add(new ReceiptLine("** ADDED ITEMS **", ReceiptAlign.Center, Bold: true));
        if (!string.IsNullOrWhiteSpace(banner))
            lines.Add(new ReceiptLine($"** {banner.Trim().ToUpperInvariant()} **", ReceiptAlign.Center, Bold: true));
        if (!string.IsNullOrWhiteSpace(customer))
            lines.Add(new ReceiptLine(customer.Trim(), ReceiptAlign.Center));
        lines.Add(new ReceiptLine($"{atLocal:h:mm tt}{(string.IsNullOrWhiteSpace(server) ? "" : " · " + server.Trim().Split(' ')[0])}", ReceiptAlign.Center));
        lines.Add(new ReceiptLine(new string('-', lineWidth)));
        foreach (var item in items)
        {
            var (name, modifiers) = SplitModifiers(item.Name);
            lines.Add(new ReceiptLine($"{item.Quantity} x {name}", Bold: true, Large: true));
            foreach (var m in modifiers)
                lines.Add(new ReceiptLine("   + " + m, Bold: true));
        }
        if (!string.IsNullOrWhiteSpace(note))
        {
            lines.Add(new ReceiptLine(new string('-', lineWidth)));
            lines.Add(new ReceiptLine("NOTE: " + note.Trim(), Bold: true));
        }
        lines.Add(new ReceiptLine(new string('-', lineWidth)));
        lines.Add(new ReceiptLine($"{items.Sum(i => i.Quantity)} item(s)", ReceiptAlign.Center));
        return new ReceiptDocument(lineWidth, lines);
    }

    /// <summary>"Flat white (Soy, Large)" → ("Flat white", ["Soy", "Large"]): how modifiers are written on a sale line.</summary>
    public static (string Name, IReadOnlyList<string> Modifiers) SplitModifiers(string lineName)
    {
        var name = (lineName ?? "").Trim();
        var open = name.IndexOf(" (", StringComparison.Ordinal);
        if (open <= 0 || !name.EndsWith(')'))
            return (name, Array.Empty<string>());
        var inside = name[(open + 2)..^1];
        return (name[..open], inside.Split(", ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>A table's QR card on the receipt printer: store, "Scan to order", the table, its QR code, "pay at the counter".</summary>
    public static ReceiptDocument BuildTableQrCard(string storeName, string table, string url, int lineWidth) =>
        new(lineWidth, new List<ReceiptLine>
        {
            new(storeName.Trim(), ReceiptAlign.Center, Bold: true),
            new("SCAN TO ORDER", ReceiptAlign.Center, Bold: true, Large: true),
            new(TableLabel(table).ToUpperInvariant(), ReceiptAlign.Center, Bold: true, Large: true),
            new(url, ReceiptAlign.Center, Qr: true),
            new("Order on your phone, pay at the counter.", ReceiptAlign.Center),
            new("Order again any time.", ReceiptAlign.Center),
            new("")
        });

    /// <summary>Each of <paramref name="people"/> pays this; the first pays the odd cents so it adds up.</summary>
    public static IReadOnlyList<decimal> Split(decimal total, int people)
    {
        if (people < 1)
            throw new ArgumentOutOfRangeException(nameof(people), "At least one person pays.");
        var each = Math.Floor(total * 100m / people) / 100m;
        var first = total - each * (people - 1);
        return Enumerable.Range(0, people).Select(i => i == 0 ? first : each).ToList();
    }

    /// <summary>A tip worked out as a % of the bill, to the cent.</summary>
    public static decimal TipPercent(decimal bill, decimal percent) =>
        bill <= 0 ? 0 : decimal.Round(bill * percent / 100m, 2, MidpointRounding.AwayFromZero);
}
