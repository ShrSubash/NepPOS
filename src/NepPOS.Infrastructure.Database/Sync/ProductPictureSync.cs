using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NepPOS.Application.Sync;

namespace NepPOS.Infrastructure.Database.Sync;

/// <summary>
/// Downloads product pictures the business's other tills sent to Head Office and puts them on this till's products, so a
/// picture chosen on REG-001 shows on REG-002 too. A picture chosen on this till stays (its own choice wins here). Kept in
/// <see cref="ProductPictureFolders.FromHeadOffice"/>, and never sent back up. Its place is SyncCursor "pictures".
/// </summary>
public sealed class ProductPictureSync : IProductPictureSync
{
    private const string CursorName = "pictures";
    private const int MaxPerRun = 200;

    private readonly NepPosDbContext _db;
    private readonly IHeadOfficeClient _headOffice;
    private readonly IHeadOfficeConnectionStore _connections;
    private readonly ILogger<ProductPictureSync> _logger;
    private readonly string _folder;

    public ProductPictureSync(NepPosDbContext db, IHeadOfficeClient headOffice, IHeadOfficeConnectionStore connections,
        ILogger<ProductPictureSync> logger, string? folder = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _headOffice = headOffice ?? throw new ArgumentNullException(nameof(headOffice));
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _folder = folder ?? ProductPictureFolders.FromHeadOffice;
    }

    public async Task<int> PullAsync(CancellationToken cancellationToken = default)
    {
        if (_connections.Load() is not { } connection)
            return 0;

        var cursor = await _db.SyncCursors.FirstOrDefaultAsync(c => c.Name == CursorName, cancellationToken);
        if (cursor is null)
        {
            cursor = new SyncCursor { Name = CursorName, Value = 0 };
            _db.SyncCursors.Add(cursor);
        }

        var saved = 0;
        var done = 0;
        while (done < MaxPerRun)
        {
            var changes = await _headOffice.GetPictureChangesAsync(connection, cursor.Value, cancellationToken);
            foreach (var picture in changes.Images)
            {
                if (await SaveAsync(connection, picture, cancellationToken))
                    saved++;
                cursor.Value = picture.ChangeNumber;
                done++;
            }
            if (changes.Images.Count == 0)
                cursor.Value = Math.Max(cursor.Value, changes.Next);
            await _db.SaveChangesAsync(cancellationToken);
            if (!changes.More || changes.Images.Count == 0)
                break;
        }
        return saved;
    }

    private async Task<bool> SaveAsync(HeadOfficeConnection connection, NepPOS.Contracts.Catalog.CatalogImage picture, CancellationToken cancellationToken)
    {
        var product = await _db.Products.FirstOrDefaultAsync(p => p.SyncId == picture.ProductId, cancellationToken);
        if (product is null)
            return false;   // not on this till (another store's product, or not arrived yet: the next product change brings it)
        if (ChosenHere(product.ImageUrl))
            return false;

        var bytes = await _headOffice.DownloadPictureAsync(connection, picture.ProductId, cancellationToken);
        if (bytes is not { Length: > 0 })
            return false;

        try
        {
            Directory.CreateDirectory(_folder);
            var extension = picture.ContentType switch
            {
                "image/png" => ".png",
                "image/webp" => ".webp",
                "image/gif" => ".gif",
                _ => ".jpg"
            };
            var path = Path.Combine(_folder, product.SyncId.ToString("N") + extension);
            foreach (var old in Directory.EnumerateFiles(_folder, product.SyncId.ToString("N") + ".*"))
                File.Delete(old);
            await File.WriteAllBytesAsync(path, bytes, cancellationToken);
            product.ImageUrl = path;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Couldn't save the picture for product {ProductId}", picture.ProductId);
            return false;
        }
    }

    /// <summary>A picture file chosen on this till (it exists here and wasn't downloaded): this till's choice stays.</summary>
    private bool ChosenHere(string? imageUrl)
    {
        var value = imageUrl?.Trim().Trim('"');
        if (string.IsNullOrEmpty(value) || !Path.IsPathRooted(value) || value.StartsWith('/'))
            return false;
        try
        {
            var full = Path.GetFullPath(value);
            return File.Exists(full) && !full.StartsWith(Path.GetFullPath(_folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
