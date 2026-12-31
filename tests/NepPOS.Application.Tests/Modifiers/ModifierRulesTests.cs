using NepPOS.Application.Modifiers;
using Xunit;

namespace NepPOS.Application.Tests.Modifiers;

public class ModifierRulesTests
{
    private static readonly ModifierOption Full = new("Full milk", 0), Soy = new("Soy milk", 0.70m),
        Vanilla = new("Vanilla", 0.60m), Takeaway = new("Takeaway", 0);

    private static readonly ModifierSet Milk = new(Guid.NewGuid(), "Milk", true, false, 1, new[] { "Coffee" }, new[] { Full, Soy });
    private static readonly ModifierSet Extras = new(Guid.NewGuid(), "Extras", false, true, 2, new[] { "coffee", "Tea" }, new[] { Vanilla, Takeaway });
    private static readonly ModifierSet Off = new(Guid.NewGuid(), "Old", false, false, 0, new[] { "Coffee" }, new[] { Full }, IsActive: false);

    [Fact]
    public void Groups_are_offered_for_their_departments_left_to_right()
    {
        Assert.Equal(new[] { "Milk", "Extras" }, ModifierRules.For("Coffee", new[] { Extras, Off, Milk }).Select(g => g.Name));
        Assert.Equal(new[] { "Extras" }, ModifierRules.For("TEA", new[] { Milk, Extras }).Select(g => g.Name));
        Assert.Empty(ModifierRules.For("Rice & dal", new[] { Milk, Extras }));
        Assert.Empty(ModifierRules.For(null, new[] { Milk }));
    }

    [Fact]
    public void One_only_groups_swap_and_many_groups_add()
    {
        var chosen = ModifierRules.Toggle(new List<ModifierChoice>(), Milk, Full);
        chosen = ModifierRules.Toggle(chosen, Milk, Soy);                 // swaps full for soy
        chosen = ModifierRules.Toggle(chosen, Extras, Vanilla);
        chosen = ModifierRules.Toggle(chosen, Extras, Takeaway);          // both extras
        Assert.Equal(new[] { "Soy milk", "Vanilla", "Takeaway" }, chosen.Select(c => c.Option.Name));

        chosen = ModifierRules.Toggle(chosen, Extras, Vanilla);           // tap again: off
        Assert.Equal(new[] { "Soy milk", "Takeaway" }, chosen.Select(c => c.Option.Name));
    }

    [Fact]
    public void The_line_gets_the_choices_in_its_name_price_and_key()
    {
        var chosen = new[] { new ModifierChoice("Milk", Soy), new ModifierChoice("Extras", Vanilla) };
        Assert.Equal("Flat White (Soy milk, Vanilla)", ModifierRules.Name("Flat White", chosen));
        Assert.Equal(1.30m, ModifierRules.Extra(chosen));
        Assert.Equal(ModifierRules.Key(chosen), ModifierRules.Key(chosen.Reverse().ToArray()));   // same choices, same line
        Assert.NotEqual(ModifierRules.Key(chosen), ModifierRules.Key(new[] { new ModifierChoice("Milk", Full) }));
        Assert.Equal("Flat White", ModifierRules.Name("Flat White", Array.Empty<ModifierChoice>()));
    }

    [Fact]
    public void A_required_group_must_be_chosen()
    {
        Assert.Equal("Choose the milk.", ModifierRules.Problem(new[] { Milk, Extras }, new[] { new ModifierChoice("Extras", Takeaway) }));
        Assert.Null(ModifierRules.Problem(new[] { Milk, Extras }, new[] { new ModifierChoice("Milk", Full) }));
    }

    [Fact]
    public void Groups_are_tidied_before_saving()
    {
        var (set, problem) = ModifierRules.Clean(new ModifierSet(Guid.Empty, " Milk ", false, false, 1, new[] { " Coffee ", "coffee" },
            new[] { new ModifierOption(" Soy milk ", 0.7m), new ModifierOption("", 1), new ModifierOption("soy milk", 2), new ModifierOption("Oat", -1) }));
        Assert.Null(problem);
        Assert.Equal("Milk", set!.Name);
        Assert.Equal(new[] { "Coffee" }, set.Departments);
        Assert.Equal(new[] { ("Soy milk", 0.70m), ("Oat", 0m) }, set.Options.Select(o => (o.Name, o.Price)));

        Assert.Contains("departments", ModifierRules.Clean(Milk with { Departments = Array.Empty<string>() }).Problem);
        Assert.Contains("option", ModifierRules.Clean(Milk with { Options = Array.Empty<ModifierOption>() }).Problem);
    }
}
