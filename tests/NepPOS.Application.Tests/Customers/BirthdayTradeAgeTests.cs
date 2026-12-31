using NepPOS.Application.Customers;
using NepPOS.Domain.Entities;
using Xunit;

namespace NepPOS.Application.Tests.Customers;

public class BirthdayTradeAgeTests
{
    private static readonly DateOnly Today = new(2026, 3, 10);

    [Fact]
    public void Birthday_today_soon_and_just_gone_are_noticed()
    {
        Assert.Equal("🎂 It's their birthday today!", CustomerBirthday.Note(new Customer { Birthday = new DateOnly(1990, 3, 10) }, Today));
        Assert.Equal("🎂 Birthday in 3 days.", CustomerBirthday.Note(new Customer { Birthday = new DateOnly(1990, 3, 13) }, Today));
        Assert.Equal("🎂 Birthday was 1 day ago.", CustomerBirthday.Note(new Customer { Birthday = new DateOnly(1990, 3, 9) }, Today));
        Assert.Null(CustomerBirthday.Note(new Customer { Birthday = new DateOnly(1990, 6, 1) }, Today));
        Assert.Null(CustomerBirthday.Note(new Customer(), Today));
    }

    [Fact]
    public void Birthday_soon_crosses_the_new_year()
    {
        Assert.Equal(2, CustomerBirthday.DaysUntil(new DateOnly(1985, 1, 1), new DateOnly(2026, 12, 30)));
    }

    [Fact]
    public void Leap_day_birthday_is_the_28th_in_other_years()
    {
        Assert.Equal(0, CustomerBirthday.DaysUntil(new DateOnly(2000, 2, 29), new DateOnly(2027, 2, 28)));
        Assert.Equal(new DateOnly(2028, 2, 29), CustomerBirthday.InYear(new DateOnly(2000, 2, 29), 2028));
    }

    [Fact]
    public void Future_or_ancient_birthdays_are_refused()
    {
        Assert.False(CustomerBirthday.IsValid(Today.AddDays(1), Today));
        Assert.False(CustomerBirthday.IsValid(new DateOnly(1890, 1, 1), Today));
        Assert.True(CustomerBirthday.IsValid(new DateOnly(1970, 5, 5), Today));
    }

    [Fact]
    public void Trade_customers_pay_the_trade_price_only_where_there_is_one()
    {
        var milk = new Product { Price = 4.50m, TradePrice = 3.80m };
        var bread = new Product { Price = 5m };
        Assert.Equal(3.80m, TradePricing.PriceFor(milk, tradeCustomer: true));
        Assert.Equal(4.50m, TradePricing.PriceFor(milk, tradeCustomer: false));
        Assert.Equal(5m, TradePricing.PriceFor(bread, tradeCustomer: true));
    }

    [Fact]
    public void Trade_price_must_be_above_zero_and_not_above_the_price()
    {
        Assert.Null(TradePricing.Problem(null, 5m));
        Assert.Null(TradePricing.Problem(4m, 5m));
        Assert.NotNull(TradePricing.Problem(0m, 5m));
        Assert.NotNull(TradePricing.Problem(6m, 5m));
    }

    [Fact]
    public void Age_check_is_18_years_to_the_day()
    {
        Assert.Equal(new DateOnly(2008, 3, 10), AgeCheck.BornOnOrBefore(Today));
        Assert.True(AgeCheck.IsOldEnough(new DateOnly(2008, 3, 10), Today));
        Assert.False(AgeCheck.IsOldEnough(new DateOnly(2008, 3, 11), Today));
    }
}
