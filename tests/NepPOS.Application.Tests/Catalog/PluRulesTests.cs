using NepPOS.Application.Catalog;
using NepPOS.Domain.Entities;
using Xunit;

namespace NepPOS.Application.Tests.Catalog;

public class PluRulesTests
{
    private static readonly Product[] Products =
    {
        new() { Id = 1, Name = "Boodles Gin", Plu = "313", Barcode = "5000289929417" },
        new() { Id = 2, Name = "Bombay Sapphire 1L", Plu = "2297" },
        new() { Id = 3, Name = "Gift wrap", Plu = "GW1" },
        new() { Id = 4, Name = "No PLU", Plu = null }
    };

    [Fact]
    public void Next_free_is_one_more_than_the_highest_number_plu()
    {
        Assert.Equal("2298", PluRules.NextFree(Products.Select(p => p.Plu)));
        Assert.Equal("1", PluRules.NextFree(Array.Empty<string?>()));
    }

    [Fact]
    public void A_plu_or_barcode_used_by_another_product_is_refused()
    {
        Assert.Equal("PLU 313 is already Boodles Gin. Use 2298.",
            PluRules.Problem(new Product { Name = "New gin", Plu = "313" }, Products));
        Assert.Equal("Barcode 5000289929417 is already on Boodles Gin.",
            PluRules.Problem(new Product { Name = "New gin", Plu = "2298", Barcode = "5000289929417" }, Products));
    }

    [Fact]
    public void Editing_a_product_keeps_its_own_plu()
    {
        Assert.Null(PluRules.Problem(new Product { Id = 1, Name = "Boodles Gin 700ml", Plu = "313", Barcode = "5000289929417" }, Products));
        Assert.Equal("Give the product a name.", PluRules.Problem(new Product { Name = " ", Plu = "9000" }, Products));
    }
}
