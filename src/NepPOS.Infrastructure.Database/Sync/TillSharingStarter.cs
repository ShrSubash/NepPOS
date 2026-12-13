using Microsoft.EntityFrameworkCore;
using NepPOS.Application.Abstractions;
using NepPOS.Application.Sync;
using NepPOS.Application.Authentication;
using NepPOS.Infrastructure.Database.Catalog;

namespace NepPOS.Infrastructure.Database.Sync;

/// <summary>
/// Once per register, after the update that shares products and staff between tills: queues every product (with GST,
/// cost and pack barcodes, which older versions didn't send) and every staff member, so the store's other tills get
/// the full list. Remembered in <see cref="SyncCursor"/> "<see cref="CursorName"/>", so it never runs again.
/// </summary>
public sealed class TillSharingStarter : ITillSharingStarter
{
    public const string CursorName = "till-sharing-v1";

    private readonly NepPosDbContext _db;
    private readonly ProductManagementService _products;
    private readonly IStaffService _staff;

    public TillSharingStarter(NepPosDbContext db, RegisterTerminal terminal, IStaffService staff)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _products = new ProductManagementService(db, terminal ?? throw new ArgumentNullException(nameof(terminal)));
        _staff = staff ?? throw new ArgumentNullException(nameof(staff));
    }

    public async Task<bool> SendEverythingOnceAsync(CancellationToken cancellationToken = default)
    {
        if (await _db.SyncCursors.AnyAsync(c => c.Name == CursorName, cancellationToken))
            return false;

        await _products.SendAllToHeadOfficeAsync();
        await _staff.ShareAllAsync(cancellationToken);
        _db.SyncCursors.Add(new SyncCursor { Name = CursorName, Value = 1 });
        await _db.SaveChangesAsync(cancellationToken);
        return true;
    }
}
