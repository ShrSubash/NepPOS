using System.Text.Json;

namespace NepPOS.Presentation.Register.Services;

/// <summary>
/// Hospitality: tables that have paid but where the customers are still sitting, so the Tables window shows them as
/// taken (amber) until staff tap ✓ Clear. Kept in a small file on this till, so a restart doesn't lose them;
/// anything older than 4 hours is treated as cleared.
/// </summary>
public sealed class TableStatusStore
{
    private static readonly TimeSpan ForgetAfter = TimeSpan.FromHours(4);
    private readonly object _gate = new();
    private readonly string _file = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NepPOS", "paid-tables.json");
    private Dictionary<string, DateTime>? _paid;

    /// <summary>Paid tables still seated: table name → when they paid (UTC).</summary>
    public IReadOnlyDictionary<string, DateTime> Paid()
    {
        lock (_gate)
        {
            var paid = Load();
            var stale = paid.Where(p => DateTime.UtcNow - p.Value > ForgetAfter).Select(p => p.Key).ToList();
            if (stale.Count > 0)
            {
                foreach (var table in stale)
                    paid.Remove(table);
                Save(paid);
            }
            return new Dictionary<string, DateTime>(paid, StringComparer.OrdinalIgnoreCase);
        }
    }

    public void MarkPaid(string table)
    {
        lock (_gate)
        {
            var paid = Load();
            paid[table.Trim()] = DateTime.UtcNow;
            Save(paid);
        }
    }

    /// <summary>They've left (✓ Clear), or the table has a new order.</summary>
    public void Clear(string table)
    {
        lock (_gate)
        {
            var paid = Load();
            if (paid.Remove(table.Trim()))
                Save(paid);
        }
    }

    private Dictionary<string, DateTime> Load()
    {
        if (_paid is not null)
            return _paid;
        try
        {
            _paid = File.Exists(_file)
                ? JsonSerializer.Deserialize<Dictionary<string, DateTime>>(File.ReadAllText(_file)) ?? new()
                : new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _paid = new();
        }
        _paid = new Dictionary<string, DateTime>(_paid, StringComparer.OrdinalIgnoreCase);
        return _paid;
    }

    private void Save(Dictionary<string, DateTime> paid)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, JsonSerializer.Serialize(paid));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only a display aid: never stop a sale over it.
        }
    }
}
