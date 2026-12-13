using System.Globalization;
using System.Net;
using NepPOS.Application.Hardware;
using NepPOS.Application.Reports;
using NepPOS.Domain.Entities;
using static NepPOS.Application.Reports.SimplePdf;

namespace NepPOS.Application.Billing;

/// <summary>Quote and invoice settings (Manage → Quotes &amp; invoices → Settings), saved with the register settings.</summary>
public sealed record BillingSettings
{
    /// <summary>How customers pay an invoice, printed on it: "BSB 062-000  Account 1234 5678  Name Hamro Grocery".</summary>
    public string PaymentDetails { get; init; } = "";

    /// <summary>Printed at the bottom of every invoice (e.g. "Please use the invoice number as the reference").</summary>
    public string InvoiceFooter { get; init; } = "";

    /// <summary>Printed at the bottom of every quote.</summary>
    public string QuoteFooter { get; init; } = "";

    /// <summary>How many days a new quote stands.</summary>
    public int QuoteValidDays { get; init; } = 30;
}

/// <summary>A quote or invoice as an A4 PDF, and the emails that carry it.</summary>
public static class BillingPdf
{
    private const float Margin = 45f;
    private const float Right = PageWidth - Margin;
    private const float Bottom = PageHeight - 60f;
    private static readonly CultureInfo Au = CultureInfo.GetCultureInfo("en-AU");

    public static string FileName(BillingDocument document) =>
        $"{(document.Kind == BillingKind.Quote ? "Quote" : "Invoice")} {document.Number} {Safe(document.CustomerName)}.pdf";

    public static byte[] Build(BillingDocument document, StoreProfile store, BillingSettings settings)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(store);
        settings ??= new BillingSettings();

        var pdf = new SimplePdf();
        var isQuote = document.Kind == BillingKind.Quote;
        var hasGst = document.Gst > 0;
        var title = isQuote ? "QUOTE" : hasGst ? "TAX INVOICE" : "INVOICE";

        // ---- seller (left) and title (right) ----
        var y = 60f;
        pdf.Text(Margin, y, Fit(store.BusinessName.Trim(), 300, 16, bold: true), 16, bold: true);
        pdf.TextRight(Right, y, title, 20, bold: true, Colors.Accent);
        y += 16;
        foreach (var line in store.AddressLines.Where(a => !string.IsNullOrWhiteSpace(a)))
        {
            pdf.Text(Margin, y, line.Trim(), 9, color: Colors.Muted);
            y += 12;
        }
        if (!string.IsNullOrWhiteSpace(store.Phone))
        {
            pdf.Text(Margin, y, "Ph " + store.Phone.Trim(), 9, color: Colors.Muted);
            y += 12;
        }
        if (!string.IsNullOrWhiteSpace(store.Abn))
        {
            pdf.Text(Margin, y, "ABN " + ReceiptBuilder.FormatAbn(store.Abn), 9, color: Colors.Muted);
            y += 12;
        }

        // ---- number and dates (right) ----
        var dy = 84f;
        Detail(pdf, ref dy, isQuote ? "Quote number" : "Invoice number", document.Number);
        Detail(pdf, ref dy, isQuote ? "Date" : "Invoice date", Date(document.IssueDate));
        Detail(pdf, ref dy, isQuote ? "Valid until" : "Due date", Date(document.DueDate));
        if (!string.IsNullOrWhiteSpace(document.Reference))
            Detail(pdf, ref dy, "Reference", document.Reference!);

        // ---- customer ----
        y = Math.Max(y, dy) + 18;
        pdf.Text(Margin, y, isQuote ? "QUOTE FOR" : "BILL TO", 8, bold: true, Colors.Muted);
        y += 14;
        pdf.Text(Margin, y, Fit(document.CustomerName, 320, 11, bold: true), 11, bold: true);
        y += 14;
        foreach (var part in (document.CustomerAddress ?? "").Split('\n', ',').Select(p => p.Trim()).Where(p => p.Length > 0).Take(4))
        {
            pdf.Text(Margin, y, Fit(part, 320, 9), 9, color: Colors.Muted);
            y += 12;
        }
        // The customer's ABN sits under their address (not with the lines).
        if (!string.IsNullOrWhiteSpace(document.CustomerAbn))
        {
            pdf.Text(Margin, y, "ABN " + ReceiptBuilder.FormatAbn(document.CustomerAbn!), 9);
            y += 12;
        }
        if (!string.IsNullOrWhiteSpace(document.CustomerEmail))
        {
            pdf.Text(Margin, y, document.CustomerEmail!, 9, color: Colors.Muted);
            y += 12;
        }

        // ---- lines ----
        const float qtyRight = 370f, priceRight = 450f, gstRight = 495f;
        y += 14;
        void Header()
        {
            pdf.Box(Margin, y - 11, Right - Margin, 18, Colors.HeaderFill);
            pdf.Text(Margin + 6, y, "Description", 8, bold: true, Colors.Muted);
            pdf.TextRight(qtyRight, y, "Qty", 8, bold: true, Colors.Muted);
            pdf.TextRight(priceRight, y, "Price", 8, bold: true, Colors.Muted);
            pdf.TextRight(gstRight, y, "GST", 8, bold: true, Colors.Muted);
            pdf.TextRight(Right - 6, y, "Amount", 8, bold: true, Colors.Muted);
            y += 20;
        }
        Header();
        foreach (var line in document.Lines.OrderBy(l => l.SortOrder))
        {
            if (y > Bottom - 40)
            {
                pdf.NewPage();
                y = 60f;
                Header();
            }
            pdf.Text(Margin + 6, y, Fit(line.Description, qtyRight - Margin - 60, 9.5f), 9.5f);
            pdf.TextRight(qtyRight, y, line.Quantity.ToString("0.###", Au), 9.5f);
            pdf.TextRight(priceRight, y, Money(line.UnitPrice), 9.5f);
            pdf.TextRight(gstRight, y, line.GstRate > 0 ? $"{line.GstRate * 100:0.#}%" : "Free", 8.5f, color: Colors.Muted);
            pdf.TextRight(Right - 6, y, Money(line.LineTotal), 9.5f);
            y += 7;
            pdf.Line(Margin, y, Right, Colors.Line);
            y += 13;
        }

        // ---- totals ----
        if (y > Bottom - 150)
        {
            pdf.NewPage();
            y = 60f;
        }
        // Subtotal (prices include GST), the GST in it, the total; an invoice then takes off what's paid and shows what's due.
        y += 6;
        Total(pdf, ref y, "Subtotal", Money(document.Total), false);
        Total(pdf, ref y, hasGst ? "Includes GST" : "GST", Money(document.Gst), false);
        Total(pdf, ref y, "Total", Money(document.Total), true);
        if (!isQuote)
        {
            if (document.AmountPaid > 0)
                Total(pdf, ref y, "Less amount paid", Money(document.AmountPaid), false);
            Total(pdf, ref y, "Amount due", Money(Math.Max(0, document.Total - document.AmountPaid)), true);
        }

        // ---- note, how to pay, footer ----
        y += 14;
        if (!string.IsNullOrWhiteSpace(document.Note))
            y = Paragraph(pdf, y, "Notes", document.Note!);
        if (!isQuote && !string.IsNullOrWhiteSpace(settings.PaymentDetails))
            y = Paragraph(pdf, y, "How to pay", settings.PaymentDetails + $"\nPlease use {document.Number} as the reference.");
        var footer = isQuote ? settings.QuoteFooter : settings.InvoiceFooter;
        if (!string.IsNullOrWhiteSpace(footer))
            Paragraph(pdf, y, "", footer);

        // The title stays the top line: a VOID or PAID stamp goes beside it, on the first page.
        var stamp = document.Status switch
        {
            BillingStatus.Void => ("VOID", Colors.Warn),
            BillingStatus.Paid => ("PAID", Colors.Accent),
            _ => ((string, string)?)null
        };
        if (stamp is { } s)
            pdf.OnPage(0, () => pdf.TextRight(Right - Width(title, 20, bold: true) - 14, 60, s.Item1, 14, bold: true, s.Item2));

        return pdf.ToBytes();
    }

    // ---- emails ----

    public static string Subject(BillingDocument document, StoreProfile store) =>
        $"{(document.Kind == BillingKind.Quote ? "Quote" : "Invoice")} {document.Number} from {StoreName(store)}";

    public static string Body(BillingDocument document, StoreProfile store, BillingSettings settings)
    {
        var name = First(document.CustomerName);
        var text = document.Kind == BillingKind.Quote
            ? $"<p>Hi {E(name)},</p><p>Thanks for asking. Our quote {E(document.Number)} for <strong>{Money(document.Total)}</strong> is attached. " +
              $"It's valid until {Date(document.DueDate)}.</p><p>Just reply to this email to go ahead.</p>"
            : $"<p>Hi {E(name)},</p><p>Invoice {E(document.Number)} for <strong>{Money(document.Outstanding > 0 ? document.Outstanding : document.Total)}</strong> is attached, " +
              $"due {Date(document.DueDate)}.</p>" +
              (string.IsNullOrWhiteSpace(settings.PaymentDetails) ? "" : $"<p>{E(settings.PaymentDetails).Replace("\n", "<br>")}<br>Reference: {E(document.Number)}</p>");
        return Wrap(text + $"<p>Thank you,<br>{E(StoreName(store))}</p>");
    }

    /// <summary>A friendly reminder for an overdue invoice.</summary>
    public static string ReminderSubject(BillingDocument document, StoreProfile store) =>
        $"Reminder: invoice {document.Number} from {StoreName(store)} is overdue";

    public static string ReminderBody(BillingDocument document, StoreProfile store, BillingSettings settings) =>
        Wrap($"<p>Hi {E(First(document.CustomerName))},</p>" +
             $"<p>Just a reminder that invoice {E(document.Number)} was due on {Date(document.DueDate)} and " +
             $"<strong>{Money(document.Outstanding)}</strong> is still owing. A copy is attached.</p>" +
             (string.IsNullOrWhiteSpace(settings.PaymentDetails) ? "" : $"<p>{E(settings.PaymentDetails).Replace("\n", "<br>")}<br>Reference: {E(document.Number)}</p>") +
             "<p>If you've already paid, thank you, and please ignore this email.</p>" +
             $"<p>Thank you,<br>{E(StoreName(store))}</p>");

    // ---- helpers ----

    private static void Detail(SimplePdf pdf, ref float y, string label, string value)
    {
        pdf.TextRight(Right - 110, y, label, 9, color: Colors.Muted);
        pdf.TextRight(Right, y, value, 9.5f, bold: true);
        y += 14;
    }

    private static void Total(SimplePdf pdf, ref float y, string label, string value, bool strong)
    {
        if (strong)
            pdf.Line(330, y - 11, Right, Colors.Line);
        pdf.TextRight(Right - 100, y, label, strong ? 11 : 9.5f, bold: strong, strong ? Colors.Ink : Colors.Muted);
        pdf.TextRight(Right - 6, y, value, strong ? 11 : 9.5f, bold: strong);
        y += strong ? 20 : 15;
    }

    private static float Paragraph(SimplePdf pdf, float y, string heading, string text)
    {
        if (heading.Length > 0)
        {
            pdf.Text(Margin, y, heading.ToUpperInvariant(), 8, bold: true, Colors.Muted);
            y += 13;
        }
        foreach (var raw in text.Replace("\r", "").Split('\n'))
        {
            foreach (var line in WrapText(raw, Right - Margin, 9))
            {
                if (y > Bottom)
                    return y;
                pdf.Text(Margin, y, line, 9);
                y += 12;
            }
        }
        return y + 10;
    }

    private static IEnumerable<string> WrapText(string text, float width, float size)
    {
        var line = "";
        foreach (var word in text.Split(' '))
        {
            var candidate = line.Length == 0 ? word : line + " " + word;
            if (Width(candidate, size) > width && line.Length > 0)
            {
                yield return line;
                line = word;
            }
            else
            {
                line = candidate;
            }
        }
        yield return line;
    }

    private static string Wrap(string inner) =>
        $"<div style=\"font-family:Arial,Helvetica,sans-serif;color:#14162b;max-width:560px;font-size:14px\">{inner}</div>";

    private static string StoreName(StoreProfile store) => string.IsNullOrWhiteSpace(store.BusinessName) ? "us" : store.BusinessName.Trim();

    private static string First(string name)
    {
        // "Acme Pty Ltd (Ram Shrestha)" → "Ram"; "Ram Shrestha" → "Ram".
        var person = name.Contains('(') ? name[(name.IndexOf('(') + 1)..].TrimEnd(')') : name;
        return person.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "there";
    }

    private static string Money(decimal amount) => amount.ToString("C", Au);
    private static string Date(DateOnly date) => date.ToString("d MMM yyyy", Au);
    private static string E(string? text) => WebUtility.HtmlEncode(text ?? "");

    private static string Safe(string text) =>
        string.Concat(text.Where(c => !Path.GetInvalidFileNameChars().Contains(c))).Trim() is { Length: > 0 } s ? (s.Length > 40 ? s[..40] : s) : "customer";
}
