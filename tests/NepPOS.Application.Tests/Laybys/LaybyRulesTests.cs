using NepPOS.Application.Laybys;
using NepPOS.Domain.Entities;
using Xunit;

namespace NepPOS.Application.Tests.LaybyTesting;

public class LaybyRulesTests
{
    private static readonly LaybySettings Settings = new() { MinDepositPercent = 10, Weeks = 8, CancellationFee = 10 };

    [Fact]
    public void Numbers_are_LB_and_eight_digits()
    {
        var number = LaybyRules.NewNumber();
        Assert.True(LaybyRules.Looks(number));
        Assert.False(LaybyRules.Looks("LB-123"));
        Assert.False(LaybyRules.Looks("SC-12345678"));
    }

    [Fact]
    public void Deposit_must_be_at_least_the_minimum_and_less_than_the_total()
    {
        Assert.Equal(25m, LaybyRules.MinDeposit(250m, Settings));
        Assert.NotNull(LaybyRules.DepositProblem(20m, 250m, Settings));
        Assert.Null(LaybyRules.DepositProblem(25m, 250m, Settings));
        Assert.NotNull(LaybyRules.DepositProblem(250m, 250m, Settings));
    }

    [Fact]
    public void A_payment_cannot_be_more_than_what_is_left()
    {
        Assert.Null(LaybyRules.PaymentProblem(50m, 50m));
        Assert.NotNull(LaybyRules.PaymentProblem(50.01m, 50m));
        Assert.NotNull(LaybyRules.PaymentProblem(0m, 50m));
    }

    [Fact]
    public void Cancelling_refunds_what_was_paid_less_the_fee()
    {
        Assert.Equal(90m, LaybyRules.Refund(100m, Settings));
        Assert.Equal(0m, LaybyRules.Refund(5m, Settings));
    }

    [Fact]
    public void Items_keep_their_agreed_price_through_storage()
    {
        var lines = new[]
        {
            new LaybyLine("1001", "Kurta", 2, 45m, 9m, 0.1m, "Clothing", 7, 1),
            new LaybyLine("1002", "Shawl", 1, 30m, 0m, 0.1m, "Clothing", 8, 1)
        };
        var back = LaybyRules.ReadLines(LaybyRules.WriteLines(lines));
        Assert.Equal(2, back.Count);
        Assert.Equal(81m, back[0].Total);
        Assert.Equal(111m, LaybyRules.Total(back));
        Assert.Empty(LaybyRules.ReadLines("not json"));
    }

    [Fact]
    public void Only_lines_in_the_layby_category_with_a_number_are_layby_lines()
    {
        Assert.True(LaybyRules.IsLaybyLine(new SaleLineItem("LB-12345678", "Lay-by deposit", 1, 20m, 0m, LaybyRules.Category)));
        Assert.False(LaybyRules.IsLaybyLine(new SaleLineItem("LB-12345678", "Something", 1, 20m, 0m, "Grocery")));
        Assert.False(LaybyRules.IsLaybyLine(new SaleLineItem("1001", "Rice", 1, 20m, 0m, LaybyRules.Category)));
    }

    [Fact]
    public void Due_date_is_the_set_number_of_weeks_away()
    {
        Assert.Equal(new DateOnly(2026, 3, 1), LaybyRules.DefaultDue(new DateOnly(2026, 1, 4), Settings));
    }
}
