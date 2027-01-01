using Microsoft.EntityFrameworkCore;
using NepPOS.Application.Abstractions;
using NepPOS.Application.Hospitality;
using NepPOS.Contracts.Orders;
using NepPOS.Domain.Entities;
using NepPOS.Infrastructure.Database.Outbox;

namespace NepPOS.Infrastructure.Database.Hospitality;

/// <summary>QR orders on the till that receives them. Each decision goes to Head Office, so the customer's phone shows it.</summary>
public sealed class QrOrderService : IQrOrderService
{
    private readonly NepPosDbContext _db;
    private readonly RegisterTerminal _terminal;

    public QrOrderService(NepPosDbContext db, RegisterTerminal terminal)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _terminal = terminal ?? throw new ArgumentNullException(nameof(terminal));
    }

    public async Task<IReadOnlyList<QrTableOrder>> WaitingAsync(CancellationToken cancellationToken = default)
    {
        var since = DateTime.UtcNow.AddDays(-1);
        var waiting = await _db.QrTableOrders.AsNoTracking()
            .Where(q => q.Status == QrOrderStatus.Waiting && q.PlacedUtc >= since)
            .ToListAsync(cancellationToken);
        return waiting.OrderBy(q => q.PlacedUtc).ToList();
    }

    public async Task<IReadOnlyList<QrTableOrder>> RecentAsync(int take = 15, CancellationToken cancellationToken = default)
    {
        var since = DateTime.UtcNow.AddDays(-1);
        var recent = await _db.QrTableOrders.AsNoTracking()
            .Where(q => q.Status != QrOrderStatus.Waiting && q.PlacedUtc >= since)
            .ToListAsync(cancellationToken);
        return recent.OrderByDescending(q => q.HandledUtc ?? q.PlacedUtc).Take(Math.Clamp(take, 1, 100)).ToList();
    }

    public async Task DecideAsync(Guid orderId, string status, CancellationToken cancellationToken = default)
    {
        if (status is not (QrOrderStatus.Accepted or QrOrderStatus.Rejected or QrOrderStatus.Expired))
            throw new ArgumentOutOfRangeException(nameof(status), status, "Accepted, Rejected or Expired.");
        var order = await _db.QrTableOrders.FirstOrDefaultAsync(q => q.Id == orderId, cancellationToken);
        if (order is null || order.Status != QrOrderStatus.Waiting)
            return;
        order.Status = status;
        order.HandledUtc = DateTime.UtcNow;
        _db.OutboxMessages.Add(OutboxMessage.TableOrderStatus(orderId, status, _terminal.StoreId, _terminal.RegisterId));
        await _db.SaveChangesAsync(cancellationToken);
    }
}
