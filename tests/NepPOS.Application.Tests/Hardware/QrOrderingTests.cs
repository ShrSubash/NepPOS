using NepPOS.Application.Hospitality;
using NepPOS.Application.Modifiers;
using NepPOS.Contracts.Orders;
using NepPOS.Domain.Entities;
using Xunit;

namespace NepPOS.Application.Tests.Hardware;

public class QrOrderingTests
{
    private static readonly Guid CoffeeId = Guid.NewGuid();
    private static readonly Guid ToastId = Guid.NewGuid();

    private static readonly QrMenuV1 Menu = new("Hamro Cafe", new[] { "1", "2", "Patio" }, new[] { "Coffee", "Food" },
        new[]
        {
            new QrMenuItem(CoffeeId, "Coffee", 4.50m, "Coffee", new[] { "Size", "Milk" }),
            new QrMenuItem(ToastId, "Toast", 6m, "Food", Array.Empty<string>())
        },
        new[]
        {
            new QrMenuGroup("Size", MultiSelect: false, Required: true, new[] { new QrMenuOption("Small", 0), new QrMenuOption("Large", 1m) }),
            new QrMenuGroup("Milk", MultiSelect: false, Required: false, new[] { new QrMenuOption("Soy", 0.5m) })
        });

    private static PlaceQrOrderRequest Order(string table, params QrOrderLine[] lines) => new(Guid.NewGuid(), table, "Sita", null, lines);

    [Fact]
    public void Prices_come_from_the_menu_with_the_choices_in_the_name()
    {
        var (lines, problem) = QrOrderRules.Price(Menu, Order("patio",
            new QrOrderLine(CoffeeId, 2, new[] { new QrOrderChoice("Size", "Large"), new QrOrderChoice("Milk", "Soy") }),
            new QrOrderLine(ToastId, 1)));
        Assert.Null(problem);
        Assert.Equal("Coffee (Large, Soy)", lines[0].Name);
        Assert.Equal(6m, lines[0].UnitPrice);
        Assert.Equal(18m, QrOrderRules.Total(lines));
    }

    [Fact]
    public void A_required_choice_must_be_made_and_one_only_groups_take_one()
    {
        Assert.Contains("choose a size", QrOrderRules.Price(Menu, Order("1", new QrOrderLine(CoffeeId, 1))).Problem!);
        Assert.Contains("choose one size", QrOrderRules.Price(Menu, Order("1", new QrOrderLine(CoffeeId, 1,
            new[] { new QrOrderChoice("Size", "Small"), new QrOrderChoice("Size", "Large") }))).Problem!);
    }

    [Fact]
    public void Unknown_tables_items_and_choices_are_refused()
    {
        Assert.NotNull(QrOrderRules.Price(Menu, Order("99", new QrOrderLine(ToastId, 1))).Problem);
        Assert.NotNull(QrOrderRules.Price(Menu, Order("1", new QrOrderLine(Guid.NewGuid(), 1))).Problem);
        Assert.NotNull(QrOrderRules.Price(Menu, Order("1", new QrOrderLine(ToastId, 1, new[] { new QrOrderChoice("Size", "Large") }))).Problem);
        Assert.NotNull(QrOrderRules.Price(Menu, Order("1", new QrOrderLine(ToastId, 21))).Problem);
        Assert.NotNull(QrOrderRules.Price(Menu, Order("1")).Problem);
    }

    [Fact]
    public void Tokens_are_long_and_url_safe()
    {
        var token = QrOrderRules.NewToken();
        Assert.Equal(22, token.Length);
        Assert.True(token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'));
        Assert.NotEqual(token, QrOrderRules.NewToken());
    }

    [Fact]
    public void The_menu_has_priced_items_of_the_chosen_departments_and_their_groups_but_no_18_plus_items()
    {
        var products = new[]
        {
            new Product { Name = "Coffee", Price = 4.5m, Category = "Coffee", IsActive = true },
            new Product { Name = "Beer", Price = 9m, Category = "Coffee", IsActive = true, AgeRestricted = true },
            new Product { Name = "Rice 5kg", Price = 12m, Category = "Grocery", IsActive = true },
            new Product { Name = "Free water", Price = 0m, Category = "Coffee", IsActive = true }
        };
        var sets = new[] { new ModifierSet(Guid.NewGuid(), "Size", true, false, 1, new[] { "Coffee" }, new[] { new ModifierOption("Large", 1m) }) };
        var menu = QrMenuBuilder.Build("Hamro Cafe", new HospitalitySettings { QrDepartments = "Coffee" }, products, sets);
        Assert.Single(menu.Items);
        Assert.Equal("Coffee", menu.Items[0].Name);
        Assert.Equal("Size", menu.Items[0].Groups[0]);
        Assert.Single(menu.Groups);
        Assert.Equal(12, menu.Tables.Count);
    }

    [Fact]
    public void Each_table_has_its_own_address()
    {
        Assert.Equal("https://ho.neppos.com.au/order/abc/Patio%201", QrMenuBuilder.TableUrl("https://ho.neppos.com.au/order/abc/", "Patio 1"));
    }

    [Fact]
    public void Text_from_phones_is_trimmed_and_cut()
    {
        Assert.Null(QrOrderRules.Clean("   "));
        Assert.Equal(200, QrOrderRules.Clean(new string('a', 500))!.Length);
    }

    [Fact]
    public void Gst_is_one_eleventh_of_the_items_that_have_it()
    {
        var menu = Menu with { Items = new[] { Menu.Items[0], Menu.Items[1] with { GstFree = true } } };
        var lines = new[] { new TableOrderLineV1(CoffeeId, "Coffee (Small)", 2, 5.5m), new TableOrderLineV1(ToastId, "Toast", 1, 6m) };
        Assert.Equal(1m, QrOrderRules.Gst(menu, lines));
    }

    [Fact]
    public void Only_known_statuses_are_taken()
    {
        Assert.True(QrOrderStatus.IsKnown("Accepted"));
        Assert.True(QrOrderStatus.IsKnown("Expired"));
        Assert.False(QrOrderStatus.IsKnown("Paid"));
        Assert.Equal(TimeSpan.FromMinutes(20), QrOrderRules.ExpireAfter);
    }
}
