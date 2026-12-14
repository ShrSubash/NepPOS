using NepPOS.Application.Authentication;
using Xunit;

namespace NepPOS.Application.Tests.Authentication;

public class StaffCardsTests
{
    [Fact]
    public void A_new_code_is_a_card_and_never_the_same_twice()
    {
        var codes = Enumerable.Range(0, 200).Select(_ => StaffCards.NewCode()).ToList();

        Assert.All(codes, c => Assert.Matches(@"^EMP\d{10}$", c));
        Assert.All(codes, c => Assert.True(StaffCards.Looks(c)));
        Assert.Equal(codes.Count, codes.Distinct().Count());
    }

    [Theory]
    [InlineData("emp0123456789", "EMP0123456789")]
    [InlineData(" EMP 0123456789 ", "EMP0123456789")]
    [InlineData("EMP012345678", null)]          // too short
    [InlineData("GC-0123456789", null)]          // a gift card
    [InlineData("9300000000011", null)]          // a product barcode
    [InlineData("2580", null)]                   // a PIN
    public void Only_staff_cards_read_as_cards(string typed, string? expected) =>
        Assert.Equal(expected, StaffCards.Normalise(typed));

    [Fact]
    public void Only_the_hash_is_kept_and_the_same_card_always_gives_the_same_hash()
    {
        var hash = StaffCards.Hash("EMP0123456789");

        Assert.Equal(64, hash!.Length);
        Assert.DoesNotContain("0123456789", hash);
        Assert.Equal(hash, StaffCards.Hash("emp 0123456789"));
        Assert.NotEqual(hash, StaffCards.Hash("EMP0123456780"));
        Assert.Null(StaffCards.Hash("2580"));
    }

    [Fact]
    public void The_printed_slip_has_the_barcode_and_the_name()
    {
        var slip = StaffCards.Slip("EMP0123456789", "Sita Rai", "Cashier", "Hamro Grocery", 42);

        Assert.Contains(slip.Lines, l => l.Barcode && l.Text == "EMP0123456789");
        Assert.Contains(slip.Lines, l => l.Text == "Sita Rai");
    }
}
