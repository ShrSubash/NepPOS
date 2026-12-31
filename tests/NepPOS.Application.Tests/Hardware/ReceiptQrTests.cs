using NepPOS.Application.Hardware;
using NepPOS.Application.Payments;
using NepPOS.Domain.Entities;
using Xunit;

namespace NepPOS.Application.Tests.Hardware;

public class ReceiptQrTests
{
    private static SaleTransaction Sale()
    {
        var sale = new SaleTransaction("STORE-001", "REG-001");
        sale.AddLineItem(new SaleLineItem("101", "Wai Wai noodles", 1, 1.50m, 0.10m));
        var tender = new TenderSession(sale.Id, sale.GrandTotal);
        tender.AddCash(2m);
        sale.RecordPayments(tender.Payments, tender.RoundingAdjustment);
        sale.Complete(7);
        return sale;
    }

    [Fact]
    public void The_shops_links_print_last_as_qr_codes_with_their_captions()
    {
        var store = new StoreProfile
        {
            BusinessName = "Hamro Grocery",
            Links = new[]
            {
                new ReceiptLink("Order online", "hamrogrocerymarket.com.au"),
                new ReceiptLink("Follow us on Facebook", "https://facebook.com/hamrogrocery")
            }
        };
        var lines = ReceiptBuilder.Build(Sale(), store, 48).Lines.ToList();

        var codes = lines.Where(l => l.Qr).ToList();
        Assert.Equal(new[] { "https://hamrogrocerymarket.com.au", "https://facebook.com/hamrogrocery" }, codes.Select(c => c.Text));
        Assert.True(lines[^1].Qr);                                                    // at the very bottom
        Assert.Equal("Order online", lines[lines.IndexOf(codes[0]) - 1].Text);         // caption right above
    }

    [Theory]
    [InlineData("hamrogrocerymarket.com.au", "https://hamrogrocerymarket.com.au")]
    [InlineData("https://play.google.com/store/apps/details?id=au.com.hamrogrocery", "https://play.google.com/store/apps/details?id=au.com.hamrogrocery")]
    [InlineData("not a link", null)]
    [InlineData("https://", null)]
    [InlineData("", null)]
    public void Links_are_checked_before_they_print(string typed, string? printed) =>
        Assert.Equal(printed, ReceiptLink.Clean(typed));

    [Fact]
    public void A_bad_link_prints_nothing_rather_than_a_dead_code()
    {
        var store = new StoreProfile { Links = new[] { new ReceiptLink("Oops", "not a link") } };
        Assert.DoesNotContain(ReceiptBuilder.Build(Sale(), store, 48).Lines, l => l.Qr);
    }
}
