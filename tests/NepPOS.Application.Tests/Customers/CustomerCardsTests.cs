using NepPOS.Application.Customers;
using NepPOS.Application.Hardware;
using NepPOS.Domain.Entities;
using Xunit;

namespace NepPOS.Application.Tests.Customers;

public class CustomerCardsTests
{
    [Fact]
    public void A_customer_discount_comes_off_to_the_cent_and_is_capped()
    {
        Assert.Equal(1.00m, CustomerDiscount.Amount(9.99m, 10m));
        Assert.Equal(0m, CustomerDiscount.Amount(-5m, 10m));          // not on returns
        Assert.Equal(50m, CustomerDiscount.Clamp(80m));
        Assert.Equal(0m, CustomerDiscount.Clamp(-3m));
        Assert.Equal("Customer 7.5%", CustomerDiscount.Reason(7.5m));
    }

    [Fact]
    public void The_card_has_the_name_discount_and_a_scannable_code()
    {
        var card = ReceiptBuilder.BuildCustomerCard(
            new Customer { Code = "CUST-0042", Name = "Sita Rai", DiscountPercent = 10 }, new StoreProfile { BusinessName = "Hamro Grocery" }, 42);
        Assert.Contains(card.Lines, l => l.Text == "Sita Rai");
        Assert.Contains(card.Lines, l => l.Text == "10% off every visit");
        Assert.Contains(card.Lines, l => l.Barcode && l.Text == "CUST-0042");
    }

    private static CustomerPurchase Sale(int day, decimal total, params PurchasedItem[] items) =>
        new(Guid.NewGuid(), day, new DateTimeOffset(2027, 1, day, 10, 0, 0, TimeSpan.Zero), "STORE-001 / REG-001", total, items);

    [Fact]
    public void History_adds_up_visits_spend_top_items_and_months()
    {
        var purchases = new[]
        {
            Sale(4, 30m, new PurchasedItem("Basmati rice 5kg", "Rice", 1, 18m), new PurchasedItem("Wai Wai", "Noodles", 8, 12m)),
            Sale(11, 20m, new PurchasedItem("Wai Wai", "Noodles", 10, 15m), new PurchasedItem("Gift card GC-1", null, 1, 5m)),
            Sale(12, -6m, new PurchasedItem("Wai Wai", "Noodles", -4, -6m)),   // a refund
        };
        var sum = CustomerHistoryMath.Summarise(purchases, HistoryGrouping.Month, TimeZoneInfo.Utc);

        Assert.Equal(44m, sum.Spent);
        Assert.Equal(2, sum.Visits);                 // the refund isn't a visit
        Assert.Equal(25m, sum.Average);
        Assert.Equal(("Wai Wai", 14, 21m), sum.TopItems[0]);   // net of the refund; gift card isn't an item
        Assert.DoesNotContain(sum.TopItems, i => i.Name.StartsWith("Gift card"));
        Assert.Equal(("Jan 2027", 2, 44m), sum.ByPeriod.Single());
    }

    [Fact]
    public void Weeks_start_on_monday()
    {
        var (start, label) = CustomerHistoryMath.PeriodOf(new DateTimeOffset(2027, 1, 10, 9, 0, 0, TimeSpan.Zero), HistoryGrouping.Week); // a Sunday
        Assert.Equal(new DateTime(2027, 1, 4), start);
        Assert.Equal("Week of 4 Jan 2027", label);
    }
}
