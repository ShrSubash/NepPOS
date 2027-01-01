using Microsoft.EntityFrameworkCore;
using NepPOS.Application.Hospitality;
using NepPOS.Domain.Entities;

namespace NepPOS.Infrastructure.Database.Hospitality;

public sealed class QrOrderService : IQrOrderService
{
    private readonly NepPosDbContext _db;

    public QrOrderService(NepPosDbContext db) => _db = db ?? throw new ArgumentNullException(nameof(db));

    public async Task<IReadOnlyList<QrTableOrder>> WaitingAsync(CancellationToken cancellationToken = default)
    {
        // Older than a day: never added (no QR till was on); they're not printed so late.
        var since = DateTime.UtcNow.AddDays(-1);
        var waiting = await _db.QrTableOrders.AsNoTracking()
            .Where(q => q.HandledUtc == null && q.PlacedUtc >= since)
            .ToListAsync(cancellationToken);
        return waiting.OrderBy(q => q.PlacedUtc).ToList();
    }

    public async Task MarkHandledAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var order = await _db.QrTableOrders.FirstOrDefaultAsync(q => q.Id == orderId, cancellationToken);
        if (order is null || order.HandledUtc is not null)
            return;
        order.HandledUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);
    }
}
