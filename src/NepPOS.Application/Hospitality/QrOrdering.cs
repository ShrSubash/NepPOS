using System.Text.Json;
using NepPOS.Application.Modifiers;
using NepPOS.Contracts.Orders;
using NepPOS.Domain.Entities;

namespace NepPOS.Application.Hospitality;

/// <summary>QR orders that arrived for this store, for the till that receives them.</summary>
public interface IQrOrderService
{
    /// <summary>Orders not decided yet, oldest first.</summary>
    Task<IReadOnlyList<QrTableOrder>> WaitingAsync(CancellationToken cancellationToken = default);

    /// <summary>The latest decided orders, newest first (the QR orders window).</summary>
    Task<IReadOnlyList<QrTableOrder>> RecentAsync(int take = 15, CancellationToken cancellationToken = default);

    /// <summary>Accepted, Rejected or Expired: saved, and sent to Head Office so the customer's phone shows it.</summary>
    Task DecideAsync(Guid orderId, string status, CancellationToken cancellationToken = default);
}

/// <summary>Building the QR menu the till publishes, and reading orders back.</summary>
public static class QrMenuBuilder
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// The menu: active products with a price, in the chosen departments (all when none are listed), with the modifier
    /// groups for their department, and the store's tables.
    /// </summary>
    public static QrMenuV1 Build(string storeName, HospitalitySettings settings, IEnumerable<Product> products, IEnumerable<ModifierSet> modifiers)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var wanted = HospitalityRules.Lines(settings.QrDepartments);
        var sets = modifiers.Where(m => m.IsActive && m.Options.Count > 0).OrderBy(m => m.SortOrder).ToList();
        var items = products
            .Where(p => p.IsActive && p.Price > 0 && !p.AgeRestricted && !string.IsNullOrWhiteSpace(p.Category))
            .Where(p => wanted.Count == 0 || wanted.Contains(p.Category!.Trim(), StringComparer.OrdinalIgnoreCase))
            .OrderBy(p => p.Category).ThenBy(p => p.Name)
            .Take(QrMenuV1.MaxItems)
            .Select(p => new QrMenuItem(p.SyncId, p.Name, p.Price, p.Category!.Trim(),
                sets.Where(s => s.Departments.Contains(p.Category!.Trim(), StringComparer.OrdinalIgnoreCase)).Select(s => s.Name).ToList(),
                p.IsGstFree))
            .ToList();
        var used = items.SelectMany(i => i.Groups).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var groups = sets.Where(s => used.Contains(s.Name))
            .Select(s => new QrMenuGroup(s.Name, s.MultiSelect, s.Required, s.Options.Select(o => new QrMenuOption(o.Name, o.Price)).ToList()))
            .ToList();
        var departments = wanted.Count > 0 ? wanted.ToList() : items.Select(i => i.Department).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new QrMenuV1(string.IsNullOrWhiteSpace(storeName) ? "Menu" : storeName.Trim(), HospitalityRules.TableNames(settings),
            departments, items, groups);
    }

    /// <summary>The address in a table's QR code.</summary>
    public static string TableUrl(string orderUrl, string table) =>
        orderUrl.TrimEnd('/') + "/" + Uri.EscapeDataString(table.Trim());

    public static string WriteLines(IEnumerable<TableOrderLineV1> lines) => JsonSerializer.Serialize(lines.ToList(), Json);

    public static IReadOnlyList<TableOrderLineV1> ReadLines(string? json)
    {
        try { return JsonSerializer.Deserialize<List<TableOrderLineV1>>(string.IsNullOrWhiteSpace(json) ? "[]" : json, Json) ?? new(); }
        catch (JsonException) { return Array.Empty<TableOrderLineV1>(); }
    }
}
