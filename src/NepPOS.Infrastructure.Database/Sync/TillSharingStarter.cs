using Microsoft.EntityFrameworkCore;
using NepPOS.Application.Abstractions;
using NepPOS.Application.Sync;
using NepPOS.Application.Authentication;
using NepPOS.Infrastructure.Database.Catalog;

namespace NepPOS.Infrastructure.Database.Sync;

/// <summary>
/// Once per register, after the update that shares products and staff between tills: queues every product (with GST,
/// cost and pack barcodes, which older versions didn't send), its stock level to start from, and every staff member,
/// so the store's other tills get the full list. Remembered in <see cref="SyncCursor"/> "<see cref="CursorName"/>",
/// so it never runs again. (v2: v1 sent no stock levels, so a till that joined got products at 0 until they moved.)
/// </summary>
public sealed class TillSharingStarter : ITillSharingStarter
{
    public const string CursorName = "till-sharing-v2";

    private readonly NepPosDbContext _db;
    private readonly ProductManagementService _products;
    private readonly IStaffService _staff;
    private readonly RegisterTerminal _terminal;

    public TillSharingStarter(NepPosDbContext db, RegisterTerminal terminal, IStaffService staff)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _terminal = terminal ?? throw new ArgumentNullException(nameof(terminal));
        _products = new ProductManagementService(db, terminal ?? throw new ArgumentNullException(nameof(terminal)));
        _staff = staff ?? throw new ArgumentNullException(nameof(staff));
    }

    public async Task<bool> SendEverythingOnceAsync(CancellationToken cancellationToken = default)
    {
        if (await _db.SyncCursors.AnyAsync(c => c.Name == CursorName, cancellationToken))
            return false;

        await _products.SendAllToHeadOfficeAsync();

        // Every product's stock as a level to start from (no delta). Marked sent, so the next movement goes as a delta
        // on top of it and nothing is counted twice.
        foreach (var product in await _db.Products.ToListAsync(cancellationToken))
        {
            _db.OutboxMessages.Add(Outbox.OutboxMessage.StockChanged(product, _terminal.StoreId, _terminal.RegisterId, delta: null));
            product.StockSent = product.StockOnHand;
        }
        await _db.SaveChangesAsync(cancellationToken);

        await _staff.ShareAllAsync(cancellationToken);
        _db.SyncCursors.Add(new SyncCursor { Name = CursorName, Value = 1 });
        await _db.SaveChangesAsync(cancellationToken);
        return true;
    }
}
