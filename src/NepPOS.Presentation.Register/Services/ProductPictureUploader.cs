using NepPOS.Application.Sync;
using NepPOS.Contracts.Catalog;
using NepPOS.Domain.Entities;
using NepPOS.Infrastructure.Adapters.Hardware;

namespace NepPOS.Presentation.Register.Services;

/// <summary>
/// Sends product pictures chosen on this till to Head Office, which passes them to the website (the website shows
/// it unless the owner set a picture there). Pictures are shrunk first. Not connected or offline: nothing is lost,
/// "Send pictures to website" sends them later.
/// </summary>
public sealed class ProductPictureUploader
{
    private readonly IHeadOfficeConnectionStore _connections;
    private readonly IHeadOfficeClient _headOffice;

    public ProductPictureUploader(IHeadOfficeConnectionStore connections, IHeadOfficeClient headOffice)
    {
        _connections = connections;
        _headOffice = headOffice;
    }

    /// <summary>The picture file on this PC for a product, or null (none, a web address, or the file is gone).</summary>
    public static string? LocalFile(Product product)
    {
        var value = product.ImageUrl?.Trim().Trim('"');
        if (string.IsNullOrEmpty(value) || !Path.IsPathRooted(value) || value.StartsWith('/'))
            return null;
        try
        {
            return File.Exists(value) && ProductImages.IsAllowed(value) ? value : null;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>What happened to one picture: sent or not, and what to tell the owner (empty: no picture to send).</summary>
    public sealed record Result(bool Sent, string Message, bool NotConnected = false);

    /// <summary>Sends one product's picture.</summary>
    public async Task<Result> SendAsync(Product product, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(product);
        // A picture that came from Head Office is already there: never sent back up.
        if (LocalFile(product) is not { } path || ProductPictureFolders.IsDownloaded(path))
            return new Result(false, "");
        var connection = _connections.Load();
        if (connection is null)
            return new Result(false, "Not connected to Head Office, so the picture stays on this till.", NotConnected: true);
        try
        {
            var bytes = await Task.Run(() => PictureShrinker.ToJpeg(path), cancellationToken);
            if (bytes.Length > CatalogImageChanges.MaxBytes)
                return new Result(false, "The picture is still too big to send. Choose a smaller one.");
            await _headOffice.UploadProductImageAsync(connection, product.SyncId, bytes, "image/jpeg", cancellationToken);
            return new Result(true, "Picture sent to the website.");
        }
        catch (HeadOfficeException ex)
        {
            return new Result(false, $"Picture saved here, not sent to the website yet: {ex.Message} Use \"Send pictures to website\" later.");
        }
        catch (Exception ex) when (ex is IOException or OutOfMemoryException or ArgumentException or UnauthorizedAccessException)
        {
            return new Result(false, $"Couldn't read the picture file to send it: {ex.Message}");
        }
    }

    /// <summary>Sends every product's picture (Head Office ignores ones it already has). Returns (sent, failed, first problem).</summary>
    public async Task<(int Sent, int Failed, string? Problem)> SendAllAsync(IEnumerable<Product> products, CancellationToken cancellationToken = default)
    {
        int sent = 0, failed = 0;
        string? problem = null;
        foreach (var product in products.Where(p => p.IsActive && LocalFile(p) is { } file && !ProductPictureFolders.IsDownloaded(file)))
        {
            var result = await SendAsync(product, cancellationToken);
            if (result.Sent)
                sent++;
            else
            {
                failed++;
                problem ??= result.Message;
                if (result.NotConnected)
                    break;
            }
        }
        return (sent, failed, problem);
    }
}
