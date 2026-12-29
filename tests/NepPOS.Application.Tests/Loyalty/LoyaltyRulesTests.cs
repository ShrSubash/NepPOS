using NepPOS.Application.Loyalty;
using NepPOS.Application.Payments;
using NepPOS.Domain.Enums;
using Xunit;

namespace NepPOS.Application.Tests.Loyalty;

public class LoyaltyRulesTests
{
    private static readonly LoyaltySettings On = new() { Enabled = true, PointsPerDollar = 1, PointValue = 0.01m, MinimumToUse = 500 };

    [Fact]
    public void A_sale_earns_whole_dollars_times_the_rate_plus_bonus()
    {
        Assert.Equal(25, LoyaltyRules.EarnedFor(25.90m, 0, On));
        Assert.Equal(60, LoyaltyRules.EarnedFor(25.90m, 10, On with { PointsPerDollar = 2 }));
        Assert.Equal(-25, LoyaltyRules.EarnedFor(-25.90m, 0, On));                         // a refund takes them back
        Assert.Equal(0, LoyaltyRules.EarnedFor(25m, 0, On with { WebsiteGivesPoints = true }));   // the website gives them
        Assert.Equal(0, LoyaltyRules.EarnedFor(25m, 0, new LoyaltySettings()));               // off
    }

    [Fact]
    public void Points_pay_up_to_what_they_are_worth_and_never_more_than_is_due()
    {
        var (amount, points, problem) = LoyaltyRules.Spend(1240, 0, 30m, On);
        Assert.Null(problem);
        Assert.Equal((12.40m, 1240), (amount, points));

        (amount, points, problem) = LoyaltyRules.Spend(1240, 0, 5.55m, On);
        Assert.Equal((5.55m, 555), (amount, points));

        (amount, points, _) = LoyaltyRules.Spend(1240, 2m, 30m, On);   // the cashier typed $2
        Assert.Equal((2m, 200), (amount, points));
    }

    [Fact]
    public void Too_few_points_or_loyalty_off_says_why()
    {
        Assert.Contains("at least 500", LoyaltyRules.Spend(320, 0, 10m, On).Problem);
        Assert.Contains("off", LoyaltyRules.Spend(1000, 0, 10m, new LoyaltySettings()).Problem);
    }

    [Fact]
    public void The_payment_screen_takes_points_once()
    {
        var session = new TenderSession(Guid.NewGuid(), 30m);
        session.AddPoints(1240, 12.40m);
        Assert.Equal(17.60m, session.Remaining);
        var points = Assert.Single(session.Payments);
        Assert.Equal((TenderType.Points, "1240"), (points.TenderType, points.Reference));
        Assert.Throws<InvalidOperationException>(() => session.AddPoints(100, 1m));
    }
}
