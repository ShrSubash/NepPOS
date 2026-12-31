using NepPOS.Application.Editions;
using NepPOS.Application.Help;
using Xunit;

namespace NepPOS.Application.Tests.HelpTesting;

public class HelpAssistantTests
{
    private static string? Best(string question, Edition edition = Edition.Hospitality) =>
        HelpAssistant.Ask(question, edition).Best?.Id;

    [Fact]
    public void The_guide_topics_are_built_in()
    {
        Assert.True(HelpAssistant.Topics.Count >= 50);
        Assert.True(HelpAssistant.Topics.All(t => t.Steps.Count > 0));
        Assert.Equal(HelpAssistant.Topics.Count, HelpAssistant.Topics.Select(t => t.Id).Distinct().Count());
    }

    [Fact]
    public void Everyday_questions_find_the_right_steps()
    {
        Assert.Equal("add-customer", Best("how do I add a customer"));
        Assert.Equal("add-customer", Best("create new client"));
        Assert.Equal("return", Best("customer wants a refund"));
        Assert.Equal("end-of-day", Best("how to close the day"));
        Assert.Equal("void", Best("cancel the whole sale"));
        Assert.Equal("gift-card-balance", Best("check gift card balance"));
        Assert.Equal("layby", Best("start a lay-by", Edition.Retail));
        Assert.Equal("layby", Best("lay by deposit", Edition.Retail));
        Assert.Equal("age-check", Best("selling cigarettes 18+"));
        Assert.Equal("afterpay", Best("customer wants to pay with afterpay"));
        Assert.Equal("kitchen", Best("set up kitchen printer"));
        Assert.Equal("printer", Best("receipt not printing"));
        Assert.Equal("add-staff", Best("forgot my pin"));
        Assert.Equal("remove-item", Best("I scanned the wrong item"));
        Assert.Equal("stocktake", Best("count stock"));
    }

    [Fact]
    public void Topics_for_other_editions_are_left_out()
    {
        Assert.NotEqual("layby", Best("start a lay-by", Edition.Lite));
        Assert.NotEqual("layby", Best("start a lay-by", Edition.Hospitality));
        Assert.NotEqual("trade-prices", Best("trade price", Edition.Hospitality));
        Assert.NotEqual("tables", Best("open a table", Edition.Retail));
        Assert.Equal("tables", Best("open a table", Edition.Hospitality));
    }

    [Fact]
    public void Nonsense_finds_nothing()
    {
        Assert.Null(HelpAssistant.Ask("weather in Sydney tomorrow", Edition.Retail).Best);
        Assert.Null(HelpAssistant.Ask("   ", Edition.Retail).Best);
    }
}
