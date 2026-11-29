using System.Drawing;
using System.Drawing.Printing;
using System.Runtime.Versioning;
using NepPOS.Application.Hardware;

namespace NepPOS.Infrastructure.Adapters.Hardware;

/// <summary>
/// Prints address labels through the label printer's Windows driver (Zebra, Brother QL, Dymo, Rollo…), one label
/// per page at the chosen size. Text is scaled to the label width; long lines wrap; the order number is a Code 128
/// barcode at the bottom. "Microsoft Print to PDF" saves to %LOCALAPPDATA%\NepPOS\Labels for trying it without a printer.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsLabelPrinter
{
    private const float MmPerInch = 25.4f;

    /// <returns>The file written for PDF/XPS printers, otherwise null.</returns>
    public static string? Print(string printerName, LabelSize size, IReadOnlyList<AddressLabel> labels)
    {
        using var document = new PrintDocument
        {
            DocumentName = "NepPOS labels",
            PrintController = new StandardPrintController() // no "Printing…" dialog
        };
        document.PrinterSettings.PrinterName = printerName;
        if (!document.PrinterSettings.IsValid)
            throw new InvalidOperationException($"Label printer '{printerName}' was not found.");

        string? outputFile = null;
        var extension = printerName.Contains("PDF", StringComparison.OrdinalIgnoreCase) ? ".pdf"
                      : printerName.Contains("XPS", StringComparison.OrdinalIgnoreCase) ? ".oxps"
                      : null;
        if (extension is not null)
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NepPOS", "Labels");
            Directory.CreateDirectory(folder);
            outputFile = Path.Combine(folder, $"Labels {DateTime.Now:yyyy-MM-dd HHmmss}{extension}");
            document.PrinterSettings.PrintToFile = true;
            document.PrinterSettings.PrintFileName = outputFile;
        }

        // The label size in hundredths of an inch, portrait.
        var (widthMm, heightMm) = AddressLabels.Millimetres(size);
        var paper = new PaperSize($"NepPOS {widthMm:0}x{heightMm:0}mm",
            (int)Math.Round(widthMm / MmPerInch * 100), (int)Math.Round(heightMm / MmPerInch * 100));
        document.DefaultPageSettings.PaperSize = paper;
        document.DefaultPageSettings.Landscape = false;
        document.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);
        document.OriginAtMargins = false;

        var next = 0;
        document.PrintPage += (_, e) =>
        {
            Draw(e.Graphics!, ToBounds(e, widthMm, heightMm), labels[next]);
            next++;
            e.HasMorePages = next < labels.Count;
        };
        document.Print();
        return outputFile;
    }

    // The printable area, in the page's units (hundredths of an inch), never bigger than the label itself.
    private static RectangleF ToBounds(PrintPageEventArgs e, float widthMm, float heightMm)
    {
        var page = e.PageSettings.PrintableArea;
        var width = Math.Min(page.Width > 0 ? page.Width : widthMm / MmPerInch * 100, widthMm / MmPerInch * 100);
        var height = Math.Min(page.Height > 0 ? page.Height : heightMm / MmPerInch * 100, heightMm / MmPerInch * 100);
        var margin = Math.Min(width, height) * 0.05f;
        return new RectangleF(margin, margin, width - 2 * margin, height - 2 * margin);
    }

    private static void Draw(Graphics g, RectangleF box, AddressLabel label)
    {
        g.PageUnit = GraphicsUnit.Display;   // hundredths of an inch, matching the bounds
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

        // Fonts are sized for a 100 mm (≈ 3.94") wide label.
        var scale = box.Width / (100f / MmPerInch * 100 * 0.9f);
        var barcodeHeight = label.Barcode is null ? 0f : box.Height * 0.14f;
        var footerSize = 8f * scale;
        var reserved = barcodeHeight + footerSize * 1.6f + (label.Barcode is null ? 0 : footerSize);

        // Shrink everything a little if the text would run into the barcode.
        for (var fit = 1f; fit > 0.5f; fit -= 0.05f)
        {
            if (Measure(g, box.Width, label, scale * fit) <= box.Height - reserved || fit <= 0.55f)
            {
                scale *= fit;
                break;
            }
        }

        var y = box.Top;
        foreach (var line in label.Lines)
        {
            using var font = new Font("Arial", Math.Max(5f, line.Size * scale), line.Bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            var height = g.MeasureString(line.Text, font, (int)box.Width).Height;
            g.DrawString(line.Text, font, Brushes.Black, new RectangleF(box.Left, y, box.Width, height));
            y += height + 2 * scale;
        }

        // Footer and barcode at the bottom.
        using var small = new Font("Arial", Math.Max(5f, footerSize), FontStyle.Regular, GraphicsUnit.Point);
        var bottom = box.Bottom;
        if (label.Barcode is { } code)
        {
            var modules = Code128.Modules(code);
            var total = modules.Sum();
            var moduleWidth = Math.Min(box.Width / total, 3f);
            var x = box.Left + (box.Width - moduleWidth * total) / 2;
            var top = bottom - barcodeHeight;
            for (var i = 0; i < modules.Count; i++)
            {
                var w = modules[i] * moduleWidth;
                if (i % 2 == 0)
                    g.FillRectangle(Brushes.Black, x, top, w, barcodeHeight);
                x += w;
            }
            bottom = top - small.GetHeight(g) * 0.3f;
        }
        var footerHeight = g.MeasureString(label.Footer, small, (int)box.Width).Height;
        g.DrawString(label.Footer, small, Brushes.Black, new RectangleF(box.Left, bottom - footerHeight, box.Width, footerHeight));
    }

    private static float Measure(Graphics g, float width, AddressLabel label, float scale)
    {
        var total = 0f;
        foreach (var line in label.Lines)
        {
            using var font = new Font("Arial", Math.Max(5f, line.Size * scale), line.Bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            total += g.MeasureString(line.Text, font, (int)width).Height + 2 * scale;
        }
        return total;
    }
}
