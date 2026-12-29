using System.Globalization;
using Microsoft.EntityFrameworkCore;
using NepPOS.Application.Customers;
using NepPOS.Application.Loyalty;
using NepPOS.Domain.Entities;
using NepPOS.Domain.Enums;
using NepPOS.Infrastructure.Database.Outbox;

namespace NepPOS.Infrastructure.Database.Sales;

/// <summary>
/// Writes a sale's loyalty points in the same save as the sale: points used to pay come off, the points the sale
/// earns go on (a refund takes them back), and each change goes in the outbox for every other register and Head
/// Office. Only sales with a customer; when the website gives the points, only what was used.
/// </summary>
internal sealed class LoyaltyLedger
{
    private readonly NepPosDbContext _db;
    private readonly LoyaltySettings _settings;

    public LoyaltyLedger(NepPosDbContext db, LoyaltySettings settings) => (_db, _settings) = (db, settings);

    public async Task ApplyAsync(SaleTransaction sale, CancellationToken cancellationToken)
    {
        var pointsPayments = sale.Payments.Where(p => p.TenderType == TenderType.Points).ToList();
        if (sale.CustomerId is not { } customerId)
        {
            if (pointsPayments.Count > 0)
                throw new InvalidOperationException("Choose the customer before paying with points.");
            return;
        }
        if (!_settings.Enabled && pointsPayments.Count == 0)
            return;

        var customer = await _db.Customers.FirstOrDefaultAsync(c => c.Id == customerId, cancellationToken)
            ?? throw new InvalidOperationException("That customer isn't on this register any more.");

        var used = 0;
        foreach (var payment in pointsPayments)
        {
            if (!int.TryParse(payment.Reference, NumberStyles.Integer, CultureInfo.InvariantCulture, out var points) || points <= 0)
                throw new InvalidOperationException("The points payment doesn't say how many points.");
            used += payment.IsRefund ? -points : points;
        }
        if (used > 0 && used > customer.LoyaltyPoints)
            throw new InvalidOperationException($"{customer.Name} has {customer.LoyaltyPoints:N0} points, not {used:N0}.");

        // What counts towards points: the sale less gift cards sold, account payments and what points paid.
        var spend = sale.GrandTotal
                    - sale.LineItems.Where(l => l.GiftCardCode is not null || AccountPayment.IsAccountPayment(l)).Sum(l => l.LineTotalIncGst)
                    - pointsPayments.Sum(p => p.Amount);
        var productIds = sale.LineItems.Where(l => l.ProductId is not null).Select(l => l.ProductId!.Value).Distinct().ToList();
        var bonusPer = productIds.Count == 0
            ? new Dictionary<int, int>()
            : await _db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id) && p.PointsPerUnit != 0)
                .ToDictionaryAsync(p => p.Id, p => p.PointsPerUnit, cancellationToken);
        var bonus = sale.LineItems.Where(l => l.ProductId is { } id && bonusPer.ContainsKey(id)).Sum(l => bonusPer[l.ProductId!.Value] * l.Quantity);
        var earned = LoyaltyRules.EarnedFor(spend, bonus, _settings);

        if (used != 0)
            Add(customer, -used, LoyaltyRules.Used, used > 0 ? $"Paid {pointsPayments.Sum(p => p.Amount):C} with points" : "Points given back on a refund");
        if (earned != 0)
            Add(customer, earned, LoyaltyRules.Earned, earned > 0 ? "Earned" : "Taken back on a refund");

        void Add(Customer target, int points, string kind, string note)
        {
            var movement = new LoyaltyMovement
            {
                CustomerId = target.Id,
                Points = points,
                Kind = kind,
                SaleId = sale.Id,
                InvoiceNumber = sale.InvoiceNumber,
                AtUtc = DateTime.UtcNow,
                Note = note,
                Where = $"{sale.StoreId} / {sale.RegisterId}"
            };
            _db.OutboxMessages.Add(OutboxMessage.PointsMoved(movement, sale.StoreId, sale.RegisterId));   // sets movement.Id
            _db.LoyaltyMovements.Add(movement);
            target.LoyaltyPoints += points;
        }
    }
}
