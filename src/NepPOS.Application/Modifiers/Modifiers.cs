using System.Text.Json;
using NepPOS.Domain.Entities;

namespace NepPOS.Application.Modifiers;

/// <summary>One choice in a group: its name and what it adds to the price (0 for free choices).</summary>
public sealed record ModifierOption(string Name, decimal Price);

/// <summary>A modifier group as the screens use it (see <see cref="ModifierGroup"/>).</summary>
public sealed record ModifierSet(
    Guid Id,
    string Name,
    bool Required,
    bool MultiSelect,
    int SortOrder,
    IReadOnlyList<string> Departments,
    IReadOnlyList<ModifierOption> Options,
    bool IsActive = true)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static ModifierSet From(ModifierGroup g) => new(g.Id, g.Name, g.Required, g.MultiSelect, g.SortOrder,
        Read<List<string>>(g.DepartmentsJson) ?? new List<string>(),
        Read<List<ModifierOption>>(g.OptionsJson) ?? new List<ModifierOption>(), g.IsActive);

    public void CopyTo(ModifierGroup g)
    {
        g.Name = Name;
        g.Required = Required;
        g.MultiSelect = MultiSelect;
        g.SortOrder = SortOrder;
        g.DepartmentsJson = JsonSerializer.Serialize(Departments, Json);
        g.OptionsJson = JsonSerializer.Serialize(Options, Json);
        g.IsActive = IsActive;
    }

    private static T? Read<T>(string json) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(string.IsNullOrWhiteSpace(json) ? "[]" : json, Json); }
        catch (JsonException) { return null; }
    }
}

/// <summary>What was chosen on the pop-up: the group and the option.</summary>
public sealed record ModifierChoice(string Group, ModifierOption Option);

public interface IModifierService
{
    /// <summary>Every group, including switched-off ones (Manage → Modifiers).</summary>
    Task<IReadOnlyList<ModifierSet>> AllAsync(CancellationToken cancellationToken = default);

    /// <summary>Adds or changes a group, and shares it with the store's other registers.</summary>
    Task<ModifierSet> SaveAsync(ModifierSet set, CancellationToken cancellationToken = default);

    /// <summary>Switches a group off (it stays in the list, and can be switched on again).</summary>
    Task RemoveAsync(Guid id, CancellationToken cancellationToken = default);
}

/// <summary>The rules, kept apart so they're easy to test.</summary>
public static class ModifierRules
{
    public const int MaxOptions = 20;

    /// <summary>The groups offered for a product of this department, left to right.</summary>
    public static IReadOnlyList<ModifierSet> For(string? department, IEnumerable<ModifierSet> groups)
    {
        if (string.IsNullOrWhiteSpace(department)) return Array.Empty<ModifierSet>();
        var dept = department.Trim();
        return groups
            .Where(g => g.IsActive && g.Options.Count > 0 && g.Departments.Any(d => string.Equals(d.Trim(), dept, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(g => g.SortOrder).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Why the choices can't go on the sale yet (a required group not chosen), or null.</summary>
    public static string? Problem(IReadOnlyList<ModifierSet> groups, IReadOnlyCollection<ModifierChoice> chosen)
    {
        var missing = groups.FirstOrDefault(g => g.Required && !chosen.Any(c => c.Group == g.Name));
        return missing is null ? null : $"Choose the {missing.Name.ToLowerInvariant()}.";
    }

    /// <summary>The line's name: "Flat White (Soy milk, Takeaway)". Without choices, just the name.</summary>
    public static string Name(string productName, IReadOnlyCollection<ModifierChoice> chosen) =>
        chosen.Count == 0 ? productName : $"{productName} ({string.Join(", ", chosen.Select(c => c.Option.Name))})";

    /// <summary>What the choices add to the price each.</summary>
    public static decimal Extra(IReadOnlyCollection<ModifierChoice> chosen) => chosen.Sum(c => c.Option.Price);

    /// <summary>
    /// Part of the sale line's key, so a flat white with soy and one with full milk are two lines, and the same
    /// choices again add to the same line.
    /// </summary>
    public static string Key(IReadOnlyCollection<ModifierChoice> chosen) =>
        chosen.Count == 0 ? "" : "|" + string.Join("|", chosen.Select(c => $"{c.Group}:{c.Option.Name}").OrderBy(x => x, StringComparer.Ordinal));

    /// <summary>
    /// Taps an option: in a one-only group it replaces that group's choice (tapping it again clears it); in a
    /// many group it's added or taken off.
    /// </summary>
    public static List<ModifierChoice> Toggle(IReadOnlyList<ModifierChoice> chosen, ModifierSet group, ModifierOption option)
    {
        var list = chosen.ToList();
        var already = list.FirstOrDefault(c => c.Group == group.Name && c.Option.Name == option.Name);
        if (already is not null)
        {
            list.Remove(already);
            return list;
        }
        if (!group.MultiSelect)
            list.RemoveAll(c => c.Group == group.Name);
        list.Add(new ModifierChoice(group.Name, option));
        return list;
    }

    /// <summary>A group as typed in Manage, tidied: names trimmed, empty options dropped, prices not negative.</summary>
    public static (ModifierSet? Set, string? Problem) Clean(ModifierSet input)
    {
        var name = input.Name.Trim();
        if (name.Length == 0) return (null, "Give the group a name, e.g. Milk.");
        if (name.Length > 40) return (null, "The group's name can be at most 40 letters.");
        var options = input.Options
            .Select(o => new ModifierOption(o.Name.Trim(), decimal.Round(Math.Max(0, o.Price), 2)))
            .Where(o => o.Name.Length > 0)
            .GroupBy(o => o.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .ToList();
        if (options.Count == 0) return (null, "Add at least one option, e.g. Soy milk.");
        if (options.Count > MaxOptions) return (null, $"A group can have at most {MaxOptions} options.");
        if (options.Any(o => o.Name.Length > 30)) return (null, "An option's name can be at most 30 letters.");
        var departments = input.Departments.Select(d => d.Trim()).Where(d => d.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (departments.Count == 0) return (null, "Choose the departments it's for, e.g. Coffee.");
        return (input with { Name = name, Options = options, Departments = departments }, null);
    }
}
