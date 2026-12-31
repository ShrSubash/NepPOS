using NepPOS.Application.Editions;
using Xunit;

namespace NepPOS.Application.Tests.EditionTesting;

public class EditionTests
{
    [Fact]
    public void Lite_hides_the_advanced_pages_but_keeps_selling_ones()
    {
        Assert.False(EditionRules.Shows(Edition.Lite, "manage/stocktake"));
        Assert.False(EditionRules.Shows(Edition.Lite, "manage/promotions"));
        Assert.True(EditionRules.Shows(Edition.Lite, "manage/plu"));
        Assert.True(EditionRules.Shows(Edition.Lite, "manage/reports"));
        Assert.True(EditionRules.Shows(Edition.Retail, "manage/stocktake"));
    }

    [Fact]
    public void Only_hospitality_has_the_cafe_features()
    {
        Assert.True(EditionRules.HasHospitality(Edition.Hospitality));
        Assert.False(EditionRules.HasHospitality(Edition.Retail));
        Assert.False(EditionRules.Shows(Edition.Retail, "manage/hospitality"));
        Assert.True(EditionRules.Shows(Edition.Hospitality, "manage/hospitality"));
        Assert.True(EditionRules.Shows(Edition.Hospitality, "manage/stocktake"));
    }

    [Fact]
    public void Lite_has_no_layby_or_trade_prices()
    {
        Assert.False(EditionRules.HasLayby(Edition.Lite));
        Assert.False(EditionRules.HasTradePrices(Edition.Lite));
        Assert.True(EditionRules.HasLayby(Edition.Retail));
        Assert.True(EditionRules.HasTradePrices(Edition.Retail));
    }

    [Fact]
    public void Hospitality_has_no_layby_or_trade_prices()
    {
        Assert.False(EditionRules.HasLayby(Edition.Hospitality));
        Assert.False(EditionRules.HasTradePrices(Edition.Hospitality));
        Assert.False(EditionRules.Shows(Edition.Hospitality, "manage/laybys"));
        Assert.True(EditionRules.Shows(Edition.Retail, "manage/laybys"));
    }
}
