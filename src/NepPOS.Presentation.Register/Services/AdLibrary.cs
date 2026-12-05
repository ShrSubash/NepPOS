using Microsoft.Web.WebView2.Core;

namespace NepPOS.Presentation.Register.Services;

/// <summary>
/// The ads for the second screen: pictures and videos in %LOCALAPPDATA%\NepPOS\Ads, played in name order (start names
/// with 01, 02… to choose the order). The web view sees the folder as https://neppos-ads.local/. Works offline.
/// </summary>
public static class AdLibrary
{
    private const string Host = "neppos-ads.local";
    private static readonly string[] Pictures = { ".png", ".jpg", ".jpeg", ".webp", ".gif" };
    private static readonly string[] Videos = { ".mp4", ".webm" };

    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NepPOS", "Ads");

    /// <summary>
    /// One ad: the address to show it from, whether it's a video (played to the end, muted), and its own time on screen
    /// when its name says so ("02-diwali-sale-20s.jpg" shows for 20 seconds), else null (the till's setting).
    /// </summary>
    public sealed record Ad(string Url, bool IsVideo, string Name, int? Seconds = null);

    /// <summary>"…-20s.jpg" → 20 (3–600); no such ending → null.</summary>
    public static int? SecondsFromName(string fileName)
    {
        var m = System.Text.RegularExpressions.Regex.Match(Path.GetFileNameWithoutExtension(fileName ?? ""), @"[-_ ](\d{1,3})s$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? Math.Clamp(int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 3, 600) : null;
    }

    public static void Map(CoreWebView2 webView)
    {
        ArgumentNullException.ThrowIfNull(webView);
        Directory.CreateDirectory(Folder);
        webView.SetVirtualHostNameToFolderMapping(Host, Folder, CoreWebView2HostResourceAccessKind.Allow);
    }

    /// <summary>The ads in the folder now (re-read so pictures dropped in while running are picked up).</summary>
    public static IReadOnlyList<Ad> List()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            return Directory.EnumerateFiles(Folder)
                .Select(path => (path, ext: Path.GetExtension(path).ToLowerInvariant()))
                .Where(f => Pictures.Contains(f.ext) || Videos.Contains(f.ext))
                .OrderBy(f => Path.GetFileName(f.path), StringComparer.OrdinalIgnoreCase)
                .Select(f => new Ad($"https://{Host}/{Uri.EscapeDataString(Path.GetFileName(f.path))}", Videos.Contains(f.ext),
                    Path.GetFileName(f.path), SecondsFromName(f.path)))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<Ad>();   // no ads: the screen shows the welcome and messages instead
        }
    }

    /// <summary>Opens the folder in File Explorer so the owner can drop ads in.</summary>
    public static void OpenFolder()
    {
        Directory.CreateDirectory(Folder);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{Folder}\"") { UseShellExecute = true });
    }
}
