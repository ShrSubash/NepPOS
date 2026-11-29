using System.Security.Cryptography;
using System.Text;
using Microsoft.Web.WebView2.Core;

namespace NepPOS.Presentation.Register.Services;

/// <summary>
/// Product pictures on this PC. The screens run in a web view that can't open "C:\…" paths, so pictures are kept in
/// %LOCALAPPDATA%\NepPOS\ProductImages and the web view sees that folder as https://neppos-images.local/.
/// A product's ImageUrl can be a web address, an app image (images/products/…), or a file on this PC.
/// </summary>
public static class ProductImages
{
    public const long MaxBytes = 5 * 1024 * 1024;
    private const string Host = "neppos-images.local";
    private static readonly string[] Allowed = { ".png", ".jpg", ".jpeg", ".webp", ".gif" };

    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NepPOS", "ProductImages");

    /// <summary>Lets a web view show the pictures folder. Call from BlazorWebViewInitialized.</summary>
    public static void Map(CoreWebView2 webView)
    {
        ArgumentNullException.ThrowIfNull(webView);
        Directory.CreateDirectory(Folder);
        webView.SetVirtualHostNameToFolderMapping(Host, Folder, CoreWebView2HostResourceAccessKind.Allow);
    }

    public static bool IsAllowed(string fileName) =>
        Allowed.Contains(Path.GetExtension(fileName ?? "").ToLowerInvariant());

    /// <summary>What to put in &lt;img src&gt; for a product's ImageUrl, or null when there's nothing to show.</summary>
    public static string? Src(string? imageUrl)
    {
        var value = imageUrl?.Trim().Trim('"');
        if (string.IsNullOrEmpty(value))
            return null;
        if (!Path.IsPathRooted(value) || value.StartsWith('/'))
            return value;   // web address, data: or an app image such as images/products/x.png

        try
        {
            var full = Path.GetFullPath(value);
            if (!IsAllowed(full) || !File.Exists(full))
                return null;

            // Kept in the pictures folder already, or copied there once (named by its path, so it isn't copied again).
            var name = string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(Folder), StringComparison.OrdinalIgnoreCase)
                ? Path.GetFileName(full)
                : CopyIn(full);
            return $"https://{Host}/{Uri.EscapeDataString(name)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Saves a chosen picture into the pictures folder and returns the path to keep on the product.</summary>
    public static async Task<string> SaveAsync(Stream picture, string fileName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(picture);
        if (!IsAllowed(fileName))
            throw new ArgumentException("Choose a PNG, JPG, WebP or GIF picture.", nameof(fileName));

        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, $"{Guid.NewGuid():N}{Path.GetExtension(fileName).ToLowerInvariant()}");
        await using var file = File.Create(path);
        await picture.CopyToAsync(file, cancellationToken);
        return path;
    }

    private static string CopyIn(string source)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.ToUpperInvariant())))[..16];
        var name = hash + Path.GetExtension(source).ToLowerInvariant();
        var target = Path.Combine(Folder, name);
        if (!File.Exists(target) || File.GetLastWriteTimeUtc(source) > File.GetLastWriteTimeUtc(target))
        {
            Directory.CreateDirectory(Folder);
            File.Copy(source, target, overwrite: true);
        }
        return name;
    }
}
