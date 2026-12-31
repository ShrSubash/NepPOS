namespace NepPOS.Domain.Entities;

/// <summary>
/// A set of choices offered when an item is added (Manage → Modifiers): "Milk" (Full, Skim, Soy +$0.70…),
/// "Syrup", "Extras". Offered for every product in <see cref="Departments"/>. The same on every register of the
/// store. Options and departments are stored as JSON (see NepPOS.Application.Modifiers).
/// </summary>
public sealed class ModifierGroup
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";

    /// <summary>The cashier must choose one before the item goes on the sale.</summary>
    public bool Required { get; set; }

    /// <summary>More than one option can be chosen (extras); otherwise one only (milk).</summary>
    public bool MultiSelect { get; set; }

    /// <summary>Left to right on the pop-up.</summary>
    public int SortOrder { get; set; }

    /// <summary>JSON list of department names this group is offered for.</summary>
    public string DepartmentsJson { get; set; } = "[]";

    /// <summary>JSON list of options: name and extra price.</summary>
    public string OptionsJson { get; set; } = "[]";

    public bool IsActive { get; set; } = true;
    public DateTime UpdatedUtc { get; set; }
}
