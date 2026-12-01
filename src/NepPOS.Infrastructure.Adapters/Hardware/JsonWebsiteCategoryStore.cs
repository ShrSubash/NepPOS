using System.Text.Json;
using NepPOS.Application.Catalog;

namespace NepPOS.Infrastructure.Adapters.Hardware;

/// <summary>The website's categories in %LOCALAPPDATA%\NepPOS\website-categories.json (next to the register settings).</summary>
public sealed class JsonWebsiteCategoryStore : IWebsiteCategoryStore
{
    private readonly string _path;
    private readonly object _gate = new();

    public JsonWebsiteCategoryStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NepPOS", "website-categories.json");
    }

    public IReadOnlyList<string> Load()
    {
        lock (_gate)
        {
            try
            {
                return File.Exists(_path)
                    ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(_path)) ?? new List<string>()
                    : new List<string>();
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                return new List<string>();   // unreadable: the editor still offers this till's own categories
            }
        }
    }

    public void Save(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(names));
            File.Move(temp, _path, overwrite: true);   // never leaves a half-written file
        }
    }
}
