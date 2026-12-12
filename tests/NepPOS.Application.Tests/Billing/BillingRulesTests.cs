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
}
