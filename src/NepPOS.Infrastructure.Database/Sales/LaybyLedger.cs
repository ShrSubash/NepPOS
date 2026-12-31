using Microsoft.EntityFrameworkCore;
using NepPOS.Application.Laybys;
using NepPOS.Domain.Entities;
using NepPOS.Infrastructure.Database.Outbox;

namespace NepPOS.Infrastructure.Database.Sales;

/// <summary>
/// Writes a sale's lay-by lines in the same save as the sale (see <see cref="LaybyRules"/>): a payment adds to what's
/// been paid, a collection closes it, a refund cancels it. Each change also goes in the outbox for the store's other
/// registers.
/// </summary>
internal sealed class LaybyLedger
{
    private readonly NepPosDbContext _db;

    public LaybyLedger(NepPosDbContext db) => _db = db;

    public async Task ApplyAsync(SaleTransaction sale, CancellationToken cancellationToken)
    {
        var laybyLines = sale.LineItems.Where(LaybyRules.IsLaybyLine).ToList();
        if (laybyLines.Count == 0)
            return;

        var hasGoods = sale.LineItems.Any(l => l.ProductId is not null && l.Quantity > 0);
        var now = DateTime.UtcNow;
        var where = $"{sale.StoreId} / {sale.RegisterId}";

        foreach (var line in laybyLines)
        {
            var number = line.Sku.Trim().ToUpperInvariant();
            var layby = await _db.Laybys.FirstOrDefaultAsync(l => l.Number == number, cancellationToken)
                ?? throw new InvalidOperationException($"Lay-by {number} isn't on this register yet. Wait a minute for it to arrive, then try again.");
            if (layby.Status != LaybyStatus.Open)
                throw new InvalidOperationException($"Lay-by {number} is already {layby.Status.ToString().ToLowerInvariant()}.");

            var amount = line.LineTotalIncGst;   // negative for collection and refunds
            if (amount > 0)
            {
                if (layby.Paid + amount > layby.Total)
                    throw new InvalidOperationException($"Only {layby.Total - layby.Paid:C} is left to pay on {number}.");
                AddPayment(layby, amount);
            }
            else if (hasGoods)
            {
                // Collected: the goods are on this sale, and what they paid comes off it.
                if (-amount != layby.Paid)
                    throw new InvalidOperationException($"{number}: {layby.Paid:C} has been paid, not {-amount:C}. Open it again to collect.");
                layby.Status = LaybyStatus.Completed;
                layby.CompletedSaleId = sale.Id;
            }
            else
            {
                // Cancelled: the refund comes back off what they paid (any fee stays with the shop).
                if (-amount > layby.Paid)
                    throw new InvalidOperationException($"Only {layby.Paid:C} was paid on {number}.");
                AddPayment(layby, amount);
                layby.Status = LaybyStatus.Cancelled;
            }

            layby.UpdatedUtc = now;
            var payments = await _db.LaybyPayments.AsNoTracking().Where(p => p.LaybyId == layby.Id).ToListAsync(cancellationToken);
            payments.AddRange(_db.LaybyPayments.Local.Where(p => p.LaybyId == layby.Id && payments.All(x => x.Id != p.Id)));
            _db.OutboxMessages.Add(OutboxMessage.LaybyChanged(layby, payments, sale.StoreId, sale.RegisterId));
        }

        void AddPayment(Layby layby, decimal amount)
        {
            _db.LaybyPayments.Add(new LaybyPayment
            {
                Id = Guid.NewGuid(),
                LaybyId = layby.Id,
                Amount = amount,
                AtUtc = now,
                SaleId = sale.Id,
                InvoiceNumber = sale.InvoiceNumber,
                EmployeeName = sale.EmployeeName,
                Where = where
            });
            layby.Paid += amount;
        }
    }
}
