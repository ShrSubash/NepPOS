using NepPOS.Application.Hospitality;
using Xunit;

namespace NepPOS.Application.Tests.Hardware;

public class HospitalityRulesTests
{
    private static readonly HospitalitySettings Cafe = new()
    {
        KitchenPrinter = "Kitchen", BarPrinter = "Bar", BarDepartments = "Coffee\nDrinks", KitchenDepartments = ""
    };

    [Fact]
    public void Bar_departments_go_to_the_bar_and_the_rest_to_the_kitchen()
    {
        Assert.Equal(DocketStation.Bar, HospitalityRules.StationFor("coffee", Cafe));
        Assert.Equal(DocketStation.Kitchen, HospitalityRules.StationFor("Breakfast", Cafe));
        Assert.Equal(DocketStation.None, HospitalityRules.StationFor(HospitalityRules.TipCategory, Cafe));
    }

    [Fact]
    public void Listed_kitchen_departments_limit_what_the_kitchen_gets()
    {
        var settings = Cafe with { KitchenDepartments = "Food" };
        Assert.Equal(DocketStation.Kitchen, HospitalityRules.StationFor("Food", settings));
        Assert.Equal(DocketStation.None, HospitalityRules.StationFor("Cakes", settings));
    }

    [Fact]
    public void Nothing_prints_without_a_printer()
    {
        Assert.Equal(DocketStation.None, HospitalityRules.StationFor("Food", new HospitalitySettings()));
    }

    [Fact]
    public void Order_numbers_run_1_to_100()
    {
        Assert.Equal(23, HospitalityRules.OrderNumber(1023));
        Assert.Equal(100, HospitalityRules.OrderNumber(1100));
        Assert.Equal(1, HospitalityRules.OrderNumber(1101));
    }

    [Fact]
    public void Tables_are_held_by_name()
    {
        Assert.Equal("Table 5", HospitalityRules.TableLabel("5"));
        Assert.Equal("Patio 1", HospitalityRules.TableOf("Table Patio 1"));
        Assert.Null(HospitalityRules.TableOf("Sita"));
        Assert.Equal(12, HospitalityRules.TableNames(new HospitalitySettings()).Count);
    }

    [Fact]
    public void Modifiers_print_on_their_own_lines()
    {
        var (name, modifiers) = HospitalityRules.SplitModifiers("Flat white (Soy, Large)");
        Assert.Equal("Flat white", name);
        Assert.Equal(2, modifiers.Count);
        Assert.Equal("Large", modifiers[1]);
        Assert.Empty(HospitalityRules.SplitModifiers("Toast").Modifiers);
    }

    [Fact]
    public void Docket_has_the_heading_the_items_and_their_modifiers()
    {
        var docket = HospitalityRules.BuildDocket(DocketStation.Bar, "Table 5", null,
            new[] { new DocketItem(2, "Flat white (Soy)", "Coffee") }, new DateTime(2026, 1, 1, 9, 30, 0), "Sita Rai", 42, addition: true);
        var text = string.Join("\n", docket.Lines.Select(l => l.Text));
        Assert.Contains("BAR", text);
        Assert.Contains("TABLE 5", text);
        Assert.Contains("ADDED ITEMS", text);
        Assert.Contains("2 x Flat white", text);
        Assert.Contains("+ Soy", text);
        Assert.Contains("Sita", text);
    }

    [Fact]
    public void Split_adds_up_to_the_bill()
    {
        var shares = HospitalityRules.Split(100m, 3);
        Assert.Equal(100m, shares.Sum());
        Assert.Equal(33.33m, shares[1]);
        Assert.Equal(33.34m, shares[0]);
    }

    [Fact]
    public void Tip_percent_is_to_the_cent()
    {
        Assert.Equal(6.75m, HospitalityRules.TipPercent(45m, 15m));
        Assert.Equal(0m, HospitalityRules.TipPercent(0m, 10m));
    }

    [Fact]
    public void Without_a_bar_printer_drinks_go_to_the_kitchen()
    {
        var kitchenOnly = new HospitalitySettings { KitchenPrinter = "Kitchen", BarDepartments = "Coffee" };
        Assert.Equal(DocketStation.Kitchen, HospitalityRules.StationFor("Coffee", kitchenOnly));
    }

    [Fact]
    public void The_till_says_why_nothing_printed()
    {
        Assert.Contains("No kitchen printer", HospitalityRules.WhyNothingPrints(new[] { "Food" }, new HospitalitySettings())!);
        var foodOnly = Cafe with { KitchenDepartments = "Food" };
        Assert.Contains("Cakes", HospitalityRules.WhyNothingPrints(new[] { "Cakes" }, foodOnly)!);
        Assert.Null(HospitalityRules.WhyNothingPrints(new[] { "Food" }, foodOnly));
    }
}
