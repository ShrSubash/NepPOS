using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using NepPOS.Contracts.Catalog;
using NepPOS.HeadOffice.Api.Data;
using NepPOS.HeadOffice.Api.Security;

namespace NepPOS.HeadOffice.Api.Endpoints;

/// <summary>
/// Product pictures: a register uploads the picture chosen on the till; the business's website reads which
/// pictures changed and downloads them. One picture per product per business; the same picture again changes nothing.
/// </summary>
public static class ProductImageEndpoints
{
    /// <summary>
    /// Register key: PUT /api/v1/catalog/products/{productId}/image with the picture as the body; and the same reads as the
    /// website (GET /api/v1/sync/images, GET /api/v1/sync/images/{productId}), so the business's other tills get the pictures.
    /// </summary>
    public static void MapProductImageUpload(this RouteGroupBuilder signedIn)
    {
        signedIn.MapPut("/catalog/products/{productId:guid}/image", UploadAsync);
        signedIn.MapGet("/sync/images", (long? after, HttpContext http, HeadOfficeDbContext db, CancellationToken ct) =>
            ChangesForAsync(RegisterIdentity.From(http.User).TenantId, after, db, ct));
        signedIn.MapGet("/sync/images/{productId:guid}", (Guid productId, HttpContext http, HeadOfficeDbContext db, CancellationToken ct) =>
            DownloadForAsync(RegisterIdentity.From(http.User).TenantId, productId, http, db, ct));
    }

    /// <summary>Website key: which pictures changed, and each picture's bytes.</summary>
    public static void MapProductImageReads(this RouteGroupBuilder website)
    {
        website.MapGet("/catalog/images", ChangesAsync);
        website.MapGet("/catalog/products/{productId:guid}/image", DownloadAsync);
    }

    internal static async Task<IResult> UploadAsync(Guid productId, HttpContext http, HeadOfficeDbContext db, CancellationToken ct)
    {
        var caller = RegisterIdentity.From(http.User);
        var contentType = (http.Request.ContentType ?? "").Split(';')[0].Trim().ToLowerInvariant();
        if (!CatalogImageChanges.ContentTypes.Contains(contentType))
            return Results.Problem("Send a JPEG, PNG, WebP or GIF picture.", statusCode: 415);
        if (http.Request.ContentLength > CatalogImageChanges.MaxBytes)
            return Results.Problem($"The picture is too big (at most {CatalogImageChanges.MaxBytes / 1024 / 1024} MB).", statusCode: 413);

        using var body = new MemoryStream();
        await http.Request.Body.CopyToAsync(body, ct);
        if (body.Length == 0)
            return Results.Problem("The picture is empty.", statusCode: 400);
        if (body.Length > CatalogImageChanges.MaxBytes)
            return Results.Problem($"The picture is too big (at most {CatalogImageChanges.MaxBytes / 1024 / 1024} MB).", statusCode: 413);

        var data = body.ToArray();
        var sha = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        var existing = await db.ProductImages.FirstOrDefaultAsync(i => i.TenantId == caller.TenantId && i.ProductId == productId, ct);
        if (existing is not null && existing.Sha256 == sha)
            return Results.Ok(new { Sha256 = sha, Changed = false });

        // A new row, so the picture gets a new change number for the website.
        if (existing is not null)
        {
            db.ProductImages.Remove(existing);
            await db.SaveChangesAsync(ct);
        }
        db.ProductImages.Add(new ProductImageRow
        {
            TenantId = caller.TenantId,
            ProductId = productId,
            ContentType = contentType,
            Sha256 = sha,
            Data = data,
            UploadedUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { Sha256 = sha, Changed = true });
    }

    internal static Task<IResult> ChangesAsync(long? after, HttpContext http, HeadOfficeDbContext db, CancellationToken ct) =>
        ChangesForAsync(WebsiteApiKeyHandler.TenantOf(http.User), after, db, ct);

    private static async Task<IResult> ChangesForAsync(Guid tenantId, long? after, HeadOfficeDbContext db, CancellationToken ct)
    {
        var from = Math.Max(0, after ?? 0);
        var rows = await db.ProductImages.AsNoTracking()
            .Where(i => i.TenantId == tenantId && i.Id > from)
            .OrderBy(i => i.Id)
            .Take(CatalogImageChanges.PageSize + 1)
            .Select(i => new CatalogImage(i.ProductId, i.Sha256, i.ContentType, i.Id))
            .ToListAsync(ct);
        var more = rows.Count > CatalogImageChanges.PageSize;
        if (more)
            rows.RemoveAt(rows.Count - 1);
        return Results.Ok(new CatalogImageChanges(rows, rows.Count > 0 ? rows[^1].ChangeNumber : from, more));
    }

    internal static Task<IResult> DownloadAsync(Guid productId, HttpContext http, HeadOfficeDbContext db, CancellationToken ct) =>
        DownloadForAsync(WebsiteApiKeyHandler.TenantOf(http.User), productId, http, db, ct);

    private static async Task<IResult> DownloadForAsync(Guid tenantId, Guid productId, HttpContext http, HeadOfficeDbContext db, CancellationToken ct)
    {
        var image = await db.ProductImages.AsNoTracking()
            .Where(i => i.TenantId == tenantId && i.ProductId == productId)
            .Select(i => new { i.Data, i.ContentType, i.Sha256 })
            .FirstOrDefaultAsync(ct);
        if (image is null)
            return Results.NotFound();
        http.Response.Headers.ETag = $"\"{image.Sha256}\"";
        return Results.File(image.Data, image.ContentType);
    }
}
