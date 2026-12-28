using NepPOS.Application.Hardware;
using NepPOS.Application.Orders;
using NepPOS.Domain.Entities;
using Xunit;

namespace NepPOS.Application.Tests.Orders;

public class PickAndPackTests
{
    private static readonly Product Rice = new() { Name = "Basmati rice 5kg", Category = "Rice & dal" };
    private static readonly Product Masala = new() { Name = "MDH garam masala", Category = "Spices" };
    private static readonly Product Chips = new() { Name = "Kurkure", Category = "Snacks" };

    private static WebOrder Order() => new()
    {
        Reference = "1042", CustomerName = "Sita Rai", Fulfilment = "Pickup", Note = "No substitutes please",
        Lines =
        {
            new WebOrderLine { Id = 1, LineNumber = 1, ProductSyncId = Masala.SyncId, Name = Masala.Name, Quantity = 2, UnitPrice = 3.5m },
            new WebOrderLine { Id = 2, LineNumber = 2, ProductSyncId = Rice.SyncId, Name = Rice.Name, Quantity = 1, UnitPrice = 18m },
            new WebOrderLine { Id = 3, LineNumber = 3, Name = "Delivery fee", Quantity = 1, UnitPrice = 5m },
        }
    };

    /// <summary>The page starts each line at nothing found once picking starts.</summary>
    private static Dictionary<int, int> Nothing(WebOrder order) => order.Lines.ToDictionary(l => l.Id, _ => 0);

    [Fact]
    public void Scanning_counts_the_item_up_until_the_line_is_full()
    {
        var order = Order();
        var found = Nothing(order);

        var first = PackScan.Count(order, Masala, 1, found);
        Assert.False(first.IsProblem);
        Assert.Equal(1, found[1]);
        Assert.Contains("2 more to go", first.Message);

        PackScan.Count(order, Masala, 1, found);
        var third = PackScan.Count(order, Masala, 1, found);
        Assert.True(third.IsProblem);
        Assert.Contains("Already have 2 of 2", third.Message);
        Assert.Equal(2, found[1]);
    }

    [Fact]
    public void An_item_not_in_the_order_is_refused()
    {
        var order = Order();
        var found = Nothing(order);
        var result = PackScan.Count(order, Chips, 1, found);
        Assert.True(result.IsProblem);
        Assert.Contains("isn't in this order", result.Message);
        Assert.All(found.Values, v => Assert.Equal(0, v));
    }

    [Fact]
    public void The_last_item_says_everything_is_packed_and_nothing_is_short()
    {
        var order = Order();
        var found = Nothing(order);
        PackScan.Count(order, Masala, 2, found);
        Assert.Single(PackScan.Short(order, found));
        var last = PackScan.Count(order, Rice, 1, found);
        Assert.Contains("Everything is packed", last.Message);
        Assert.Empty(PackScan.Short(order, found));   // the delivery fee isn't a stock item, so it's never "short"
    }

    [Fact]
    public void The_pick_list_groups_items_by_department_with_the_note()
    {
        var departments = new Dictionary<Guid, string> { [Rice.SyncId] = Rice.Category, [Masala.SyncId] = Masala.Category };
        var text = ReceiptBuilder.BuildPickList(Order(), departments, new StoreProfile(), 32).Lines.Select(l => l.Text).ToList();

        Assert.Contains("PICK LIST", text);
        Assert.Contains(text, l => l.Contains("No substitutes"));
        var rice = text.IndexOf("RICE & DAL");
        var spices = text.IndexOf("SPICES");
        var other = text.IndexOf("OTHER");
        Assert.True(rice >= 0 && rice < spices && spices < other);   // A–Z, with "Other" last
        Assert.Contains(text, l => l.StartsWith("[ ]   2  MDH garam masala"));
    }
}
