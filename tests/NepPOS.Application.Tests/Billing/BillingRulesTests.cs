using System.Text;
using NepPOS.Application.Billing;
using NepPOS.Application.Hardware;
using NepPOS.Domain.Entities;
using Xunit;

namespace NepPOS.Application.Tests.Billing;

public class BillingRulesTests
{
    [Theory]
    [InlineData(null, "INV-00001")]
    [InlineData("INV-00041", "INV-00042")]
    [InlineData("QU-00007", "INV-00001")]
    public void Invoice_numbers_follow_on(string? last, string next)
    {
        Assert.Equal(next, BillingRules.NextNumber(BillingKind.Invoice, last));
    }

    [Fact]
    public void Due_dates_from_terms()
    {
        var day = new DateOnly(2026, 12, 1);
        Assert.Equal(new DateOnly(2026, 12, 31), BillingRules.InvoiceDue(day, 30));
        Assert.Equal(day, BillingRules.InvoiceDue(day, 0));
        Assert.Equal(new DateOnly(2026, 12, 2), BillingRules.QuoteValidUntil(day, 0));
    }

    [Fact]
    public void Gst_is_included_in_prices()
    {
        var line = new BillingLine { Description = "Labour", Quantity = 2.5m, UnitPrice = 88m, GstRate = 0.10m };
        Assert.Equal(220m, line.LineTotal);
        Assert.Equal(20m, line.Gst);
        Assert.Equal(0m, new BillingLine { Quantity = 1, UnitPrice = 50m, GstRate = 0m }.Gst);
    }

    [Fact]
    public void Problems_stop_a_save()
    {
        var day = new DateOnly(2026, 12, 1);
        var document = new BillingDocument { Kind = BillingKind.Invoice, IssueDate = day, DueDate = day };
        Assert.Equal("Choose the customer.", BillingRules.Problem(document));
        document.CustomerId = Guid.NewGuid();
        Assert.Equal("Add at least one line.", BillingRules.Problem(document));
        document.Lines.Add(new BillingLine { Description = "Rice", Quantity = 1, UnitPrice = 10 });
        Assert.Null(BillingRules.Problem(document));
        document.DueDate = day.AddDays(-1);
        Assert.NotNull(BillingRules.Problem(document));
    }

    [Fact]
    public void Pdf_is_a_tax_invoice_with_the_numbers()
    {
        var day = new DateOnly(2026, 12, 1);
        var invoice = new BillingDocument
        {
            Kind = BillingKind.Invoice, Number = "INV-00042", CustomerName = "Everest Cafe (Ram Shrestha)", IssueDate = day, DueDate = day.AddDays(14),
            Status = BillingStatus.Sent, Lines = { new BillingLine { Description = "Delivery", Quantity = 1, UnitPrice = 22m, GstRate = 0.10m } }
        };
        var store = new StoreProfile { BusinessName = "Hamro Grocery", Abn = "51824753556" };

        var pdf = Encoding.Latin1.GetString(BillingPdf.Build(invoice, store, new BillingSettings { PaymentDetails = "BSB 062-000 Account 12345678" }));

        Assert.StartsWith("%PDF", pdf);
        Assert.Contains("TAX INVOICE", pdf);
        Assert.Contains("INV-00042", pdf);
        Assert.Contains("ABN 51 824 753 556", pdf);
        Assert.Contains("BSB 062-000", pdf);
        Assert.Equal("Invoice INV-00042 Everest Cafe (Ram Shrestha).pdf", BillingPdf.FileName(invoice));
        Assert.Contains("Ram", BillingPdf.Body(invoice, store, new BillingSettings()));
    }

    [Fact]
    public void Due_date_quick_picks_count_from_the_invoice_date()
    {
        var options = BillingRules.DueDateOptions(new DateOnly(2026, 12, 10), termsDays: 0).ToDictionary(o => o.Label, o => o.Date);

        Assert.Equal(new DateOnly(2026, 12, 17), options["In 7 days"]);
        Assert.Equal(new DateOnly(2026, 12, 24), options["In 14 days"]);
        Assert.Equal(new DateOnly(2027, 1, 1), options["1st of next month"]);
        Assert.Equal(new DateOnly(2027, 1, 20), options["20th of next month"]);
        Assert.Equal(new DateOnly(2027, 1, 31), options["End of next month"]);
        Assert.Equal(new DateOnly(2026, 12, 10), options["Reset to default due date"]);   // no terms: due on the day
        Assert.Equal(new DateOnly(2027, 1, 9),
            BillingRules.DueDateOptions(new DateOnly(2026, 12, 10), termsDays: 30).Single(o => o.Label == "Reset to default due date").Date);
        Assert.Equal(new DateOnly(2027, 2, 28),
            BillingRules.DueDateOptions(new DateOnly(2027, 1, 31), 0).Single(o => o.Label == "End of next month").Date);
    }

    [Fact]
    public void Pdf_puts_the_customer_abn_under_the_address_and_totals_in_order_with_what_is_due()
    {
        var day = new DateOnly(2026, 11, 19);
        var invoice = new BillingDocument
        {
            Kind = BillingKind.Invoice, Number = "INV-00043", CustomerName = "All Pro Painting", CustomerAddress = "34/972 Old Princes Hwy, Engadine",
            CustomerAbn = "44002090913", IssueDate = day, DueDate = day.AddDays(30), Status = BillingStatus.Paid, AmountPaid = 226m,
            Lines = { new BillingLine { Description = "Cap nozzle bag", Quantity = 1, UnitPrice = 226m, GstRate = 0.10m } }
        };

        var pdf = Encoding.Latin1.GetString(BillingPdf.Build(invoice, new StoreProfile { BusinessName = "Rose Bay" }, new BillingSettings()));

        Assert.True(pdf.IndexOf("TAX INVOICE", StringComparison.Ordinal) < pdf.IndexOf("BILL TO", StringComparison.Ordinal));
        Assert.True(pdf.IndexOf("Engadine", StringComparison.Ordinal) < pdf.IndexOf("ABN 44 002 090 913", StringComparison.Ordinal));
        Assert.True(pdf.IndexOf("ABN 44 002 090 913", StringComparison.Ordinal) < pdf.IndexOf("Cap nozzle bag", StringComparison.Ordinal));
        var subtotal = pdf.IndexOf("(Subtotal)", StringComparison.Ordinal);
        var gst = pdf.IndexOf("(Includes GST)", StringComparison.Ordinal);
        var total = pdf.IndexOf("(Total)", StringComparison.Ordinal);
        var paid = pdf.IndexOf("(Less amount paid)", StringComparison.Ordinal);
        var due = pdf.IndexOf("(Amount due)", StringComparison.Ordinal);
        Assert.True(subtotal > 0 && subtotal < gst && gst < total && total < paid && paid < due);
        Assert.Contains("($20.55)", pdf);
        Assert.Contains("($0.00)", pdf);
    }
}
