namespace NepPOS.Presentation.Register.Services;

/// <summary>
/// The shop's own logo for the sign-in screen (Manage → Receipt &amp; store), kept beside the till's data in
/// %LOCALAPPDATA%\NepPOS\store-logo.*. None = the NepPOS logo. Shown as a data: URL, so nothing is served from disk.
/// </summary>
public static class StoreLogoFile
{
    /// <summary>Big enough for a sharp logo, small enough to load instantly.</summary>
    public const long MaxBytes = 1024 * 1024;

    private static readonly IReadOnlyDictionary<string, string> Types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["image/png"] = ".png",
        ["image/jpeg"] = ".jpg",
        ["image/webp"] = ".webp",
        ["image/svg+xml"] = ".svg"
    };

    private static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NepPOS");

    public static bool IsAllowed(string? contentType) => contentType is not null && Types.ContainsKey(contentType);

    /// <summary>The logo as a data: URL for an &lt;img&gt;, or null when the shop hasn't set one (or it can't be read).</summary>
    public static string? LoadDataUrl()
    {
        try
        {
            foreach (var (type, extension) in Types)
            {
                var path = Path.Combine(Folder, "store-logo" + extension);
                if (File.Exists(path))
                    return $"data:{type};base64,{Convert.ToBase64String(File.ReadAllBytes(path))}";
            }
        }
        catch (IOException)
        {
            // Can't read it now: the NepPOS logo shows instead.
        }
        catch (UnauthorizedAccessException)
        {
        }
        return null;
    }

    /// <summary>Replaces the logo (any older one of another type is removed).</summary>
    public static void Save(byte[] picture, string contentType)
    {
        ArgumentNullException.ThrowIfNull(picture);
        if (!Types.TryGetValue(contentType, out var extension))
            throw new ArgumentException("Use a PNG, JPG, WebP or SVG picture.", nameof(contentType));
        if (picture.Length == 0 || picture.Length > MaxBytes)
            throw new ArgumentException("The picture must be under 1 MB.", nameof(picture));

        Directory.CreateDirectory(Folder);
        Clear();
        File.WriteAllBytes(Path.Combine(Folder, "store-logo" + extension), picture);
    }

    /// <summary>Back to the NepPOS logo.</summary>
    public static void Clear()
    {
        foreach (var extension in Types.Values)
        {
            var path = Path.Combine(Folder, "store-logo" + extension);
            if (File.Exists(path))
                File.Delete(path);
        }
    }
}
