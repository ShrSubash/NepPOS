using NepPOS.Application.Sms;
using Xunit;

namespace NepPOS.Application.Tests.Sms;

public class SmsTextTests
{
    [Theory]
    [InlineData("0412 345 678", "61", "+61412345678")]
    [InlineData("412345678", "61", "+61412345678")]
    [InlineData("+61 412 345 678", "977", "+61412345678")]   // its own country, whatever the shop's
    [InlineData("9812345678", "977", "+9779812345678")]
    [InlineData("+977 981-234-5678", "61", "+9779812345678")]
    [InlineData("02 9876 5432", "61", null)]                // a landline can't get texts
    [InlineData("", "61", null)]
    public void Phones_become_mobile_numbers(string phone, string dialCode, string? expected) =>
        Assert.Equal(expected, SmsText.Mobile(phone, dialCode));

    [Fact]
    public void An_australian_offer_says_who_it_is_from_and_how_to_stop()
    {
        var text = SmsText.Compose("20% off momo this Saturday!", "Hamro Grocery", SmsProvider.ClickSend);
        Assert.Equal("Hamro Grocery: 20% off momo this Saturday! Reply STOP to opt out", text);
        Assert.Equal("Hamro Grocery: Sale!", SmsText.Compose("Sale!", "Hamro Grocery", SmsProvider.Sparrow));
    }

    [Fact]
    public void Long_or_nepali_texts_cost_more_parts()
    {
        Assert.Equal(1, SmsText.Parts(new string('a', 160)));
        Assert.Equal(2, SmsText.Parts(new string('a', 161)));
        Assert.Equal(1, SmsText.Parts("नमस्ते! आज मोमो सस्तो"));
        Assert.Equal(2, SmsText.Parts(new string('न', 71)));
    }

    [Fact]
    public void Settings_are_ready_only_when_complete()
    {
        Assert.False(new SmsSettings().IsReady);
        Assert.True(new SmsSettings { Provider = SmsProvider.ClickSend, Username = "shop", ApiKey = "k" }.IsReady);
        Assert.False(new SmsSettings { Provider = SmsProvider.Sparrow, ApiKey = "t" }.IsReady);   // needs the sender
        Assert.True(new SmsSettings { Provider = SmsProvider.Sparrow, ApiKey = "t", From = "HamroShop" }.IsReady);
    }
}
