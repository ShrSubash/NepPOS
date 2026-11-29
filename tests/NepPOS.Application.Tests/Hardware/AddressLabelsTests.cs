using NepPOS.Application.Hardware;
using NepPOS.Domain.Entities;
using Xunit;

namespace NepPOS.Application.Tests.Hardware;

public class AddressLabelsTests
{
    [Fact]
    public void TidyAddress_DropsRepeatsAndJoinsTheStateAndPostcode() =>
        Assert.Equal(new[] { "256 Longhurst road", "Minto", "Horsfield Bay NSW 2218" },
            AddressLabels.TidyAddress("256 Longhurst road, Minto, Horsfield Bay 2218, Horsfield Bay, Horsfield Bay, NSW 2218"));

    [Fact]
    public void TidyAddress_LeavesACleanAddressAlone() =>
        Assert.Equal(new[] { "12 King St", "Unit 4", "Newtown NSW 2042" }, AddressLabels.TidyAddress("12 King St, Unit 4, Newtown NSW 2042"));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void TidyAddress_NothingGivesNoLines(string? address) => Assert.Empty(AddressLabels.TidyAddress(address));

    [Fact]
    public void For_OneLabelPerBagWithTheOrderBarcode()
    {
        var order = new WebOrder
        {
            Reference = "ORD1001", CustomerName = "Asha Rai", Phone = "0400 111 222", Fulfilment = "Delivery",
            Address = "1 Example Street, Minto NSW 2566"
        };

        var labels = AddressLabels.For(order, 3, "Hamro Grocery", "02 9999 0000");

        Assert.Equal(3, labels.Count);
        Assert.Contains(labels[1].Lines, l => l.Text == "Bag 2 of 3");
        Assert.Contains(labels[0].Lines, l => l.Text == "Minto NSW 2566");
        Assert.All(labels, l => Assert.Equal("ORD1001", l.Barcode));
        Assert.Equal("From Hamro Grocery · 02 9999 0000", labels[0].Footer);
    }

    [Fact]
    public void For_PickupHasNoAddressAndAtLeastOneLabel()
    {
        var order = new WebOrder { Reference = "ORD1002", CustomerName = "Asha Rai", Fulfilment = "Pickup", Address = "somewhere" };

        var label = Assert.Single(AddressLabels.For(order, 0, "Hamro Grocery", null));

        Assert.Equal("PICKUP · COLLECT", label.Lines[0].Text);
        Assert.DoesNotContain(label.Lines, l => l.Text == "somewhere");
        Assert.Contains(label.Lines, l => l.Text == "1 bag");
    }
}
