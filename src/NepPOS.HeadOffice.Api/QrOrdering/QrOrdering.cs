using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NepPOS.Contracts.Orders;
using NepPOS.Contracts.Sync;
using NepPOS.HeadOffice.Api.Data;
using NepPOS.HeadOffice.Api.Security;

namespace NepPOS.HeadOffice.Api.QrOrdering;

/// <summary>A store's QR menu: published by its till, read by customers' phones. <see cref="Token"/> is in every table's QR address.</summary>
public sealed class StoreMenu
{
    public Guid StoreId { get; set; }
    public Guid TenantId { get; set; }
    public string Token { get; set; } = "";
    public string MenuJson { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>
/// QR table ordering. The till publishes its menu (register key). Phones read it and place orders with no sign-in:
/// the store's token is the only key, prices always come from the published menu, and orders are limited per
/// store and per phone. An order becomes a <c>table.order</c> event for the store's registers.
/// </summary>
public static class QrOrderingEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Lazy<string> Page = new(LoadPage);

    // Simple limits held in memory: enough to stop a flood; a restart just starts counting again.
    private static readonly ConcurrentDictionary<string, Queue<DateTime>> Hits = new();

    public static void MapQrOrderingEndpoints(this IEndpointRouteBuilder app)
    {
        // The till: publish the menu (or switch QR ordering off for the store).
        var register = app.MapGroup("/api/v1/sync/menu").RequireAuthorization().WithTags("Registers");
        register.MapPost("", PublishAsync);
        register.MapDelete("", async (HttpContext http, HeadOfficeDbContext db, CancellationToken ct) =>
        {
            var caller = RegisterIdentity.From(http.User);
            var menu = await db.StoreMenus.FirstOrDefaultAsync(m => m.StoreId == caller.StoreId, ct);
            if (menu is not null)
            {
                menu.Enabled = false;
                menu.UpdatedUtc = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
            }
            return Results.NoContent();
        });

        // The customer's phone: the page, the menu, and placing an order.
        app.MapGet("/order/{token}/{**table}", () => Results.Content(Page.Value, "text/html; charset=utf-8")).AllowAnonymous().ExcludeFromDescription();
        var phone = app.MapGroup("/api/v1/qr/{token}").AllowAnonymous().WithTags("QR ordering");
        phone.MapGet("/menu", async (string token, HeadOfficeDbContext db, CancellationToken ct) =>
        {
            var menu = await FindAsync(db, token, ct);
            return menu is null ? Results.NotFound() : Results.Content(menu.MenuJson, "application/json");
        });
        phone.MapPost("/orders", PlaceAsync);
    }

    private static async Task<IResult> PublishAsync(QrMenuV1 request, HttpContext http, HeadOfficeDbContext db, CancellationToken ct)
    {
        var caller = RegisterIdentity.From(http.User);
        if (request is null || request.Items.Count > QrMenuV1.MaxItems || request.Tables.Count is 0 or > 200)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["menu"] = new[] { $"A menu needs 1–200 tables and up to {QrMenuV1.MaxItems} items." } });

        var menu = await db.StoreMenus.FirstOrDefaultAsync(m => m.StoreId == caller.StoreId, ct);
        if (menu is null)
        {
            menu = new StoreMenu { StoreId = caller.StoreId, TenantId = caller.TenantId, Token = QrOrderRules.NewToken() };
            db.StoreMenus.Add(menu);
        }
        menu.MenuJson = JsonSerializer.Serialize(request, Json);
        menu.Enabled = true;
        menu.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return Results.Ok(new QrMenuPublished(menu.Token, $"{http.Request.Scheme}://{http.Request.Host}/order/{menu.Token}/"));
    }

    private static async Task<IResult> PlaceAsync(string token, PlaceQrOrderRequest request, HttpContext http, HeadOfficeDbContext db, CancellationToken ct)
    {
        var phone = http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        if (!Allow($"ip:{phone}", 12, TimeSpan.FromMinutes(5)) || !Allow($"store:{token}", 120, TimeSpan.FromMinutes(5)))
            return Results.Problem("Too many orders just now. Please wait a minute, or order at the counter.", statusCode: 429);

        var stored = await FindAsync(db, token, ct);
        if (stored is null)
            return Results.NotFound();
        QrMenuV1? menu;
        try { menu = JsonSerializer.Deserialize<QrMenuV1>(stored.MenuJson, Json); }
        catch (JsonException) { menu = null; }
        if (menu is null)
            return Results.Problem("The menu isn't available right now. Please order at the counter.", statusCode: 503);

        var (lines, problem) = QrOrderRules.Price(menu, request);
        if (problem is not null)
            return Results.Problem(problem, statusCode: 400);

        // Sent twice (a slow connection): the same order, once.
        if (await db.WebsiteEvents.AnyAsync(e => e.EventId == request.OrderId, ct))
            return Results.Ok(new { request.OrderId, Total = QrOrderRules.Total(lines) });

        var store = await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == stored.StoreId, ct);
        if (store is null)
            return Results.NotFound();
        var table = menu.Tables.First(t => string.Equals(t, request.Table.Trim(), StringComparison.OrdinalIgnoreCase));
        var now = DateTime.UtcNow;
        var placed = new TableOrderPlacedV1(request.OrderId, store.StoreCode, table, QrOrderRules.Clean(request.Name, 60),
            QrOrderRules.Clean(request.Note), now, lines, QrOrderRules.Total(lines));
        db.WebsiteEvents.Add(new WebsiteEvent
        {
            EventId = request.OrderId,
            TenantId = stored.TenantId,
            WebsiteKeyId = null,   // made by Head Office, not sent by a website
            Type = SyncEventTypes.TableOrder,
            Version = TableOrderPlacedV1.Version,
            OccurredAtUtc = now,
            Payload = JsonSerializer.Serialize(placed, SyncJson.Options)
        });
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { request.OrderId, placed.Total });
    }

    private static Task<StoreMenu?> FindAsync(HeadOfficeDbContext db, string token, CancellationToken ct)
    {
        var t = (token ?? "").Trim();
        return t.Length is < 16 or > 40
            ? Task.FromResult<StoreMenu?>(null)
            : db.StoreMenus.AsNoTracking().FirstOrDefaultAsync(m => m.Token == t && m.Enabled, ct);
    }

    /// <summary>At most <paramref name="max"/> in <paramref name="window"/> for this key.</summary>
    private static bool Allow(string key, int max, TimeSpan window)
    {
        var now = DateTime.UtcNow;
        var hits = Hits.GetOrAdd(key, _ => new Queue<DateTime>());
        lock (hits)
        {
            while (hits.Count > 0 && now - hits.Peek() > window)
                hits.Dequeue();
            if (hits.Count >= max)
                return false;
            hits.Enqueue(now);
        }
        if (Hits.Count > 20_000)
            foreach (var old in Hits.Where(h => { lock (h.Value) return h.Value.Count == 0; }).Select(h => h.Key).ToList())
                Hits.TryRemove(old, out _);
        return true;
    }

    private static string LoadPage()
    {
        var assembly = typeof(QrOrderingEndpoints).Assembly;
        var name = assembly.GetManifestResourceNames().First(n => n.EndsWith("QrOrderPage.html", StringComparison.OrdinalIgnoreCase));
        using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    }
}
