using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NepPOS.Application.Abstractions;
using NepPOS.Application.Sales;
using NepPOS.Application.Sync;
using NepPOS.Contracts.Sync;
using NepPOS.Domain.Entities;
using NepPOS.Domain.Enums;

namespace NepPOS.Infrastructure.Database.Sales;

/// <summary>
/// Finds sales for returns, with how much of each line can still come back. A receipt from this register is found here;
/// one from any other register of the business (this store or another) is asked of Head Office, so it can be returned
/// on any till. What came back counts every register: this one's returns, plus those Head Office has from the others.
/// </summary>
public sealed class ReturnsService : IReturnsService
{
    private readonly NepPosDbContext _db;
    private readonly RegisterTerminal _terminal;
    private readonly IHeadOfficeClient? _headOffice;
    private readonly IHeadOfficeConnectionStore? _connections;

    public ReturnsService(NepPosDbContext db, RegisterTerminal terminal,
        IHeadOfficeClient? headOffice = null, IHeadOfficeConnectionStore? connections = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _terminal = terminal ?? throw new ArgumentNullException(nameof(terminal));
        _headOffice = headOffice;
        _connections = connections;
    }

    public async Task<ReturnableSale?> FindAsync(string receiptCodeOrInvoice, CancellationToken cancellationToken = default)
    {
        var text = (receiptCodeOrInvoice ?? "").Trim();
        long invoice;
        if (ReceiptCode.TryParse(text, out var registerPart, out var fromCode))
        {
            if (registerPart != ReceiptCode.RegisterPart(_terminal.RegisterId))
                return await FromAnotherRegisterAsync(registerPart, fromCode, cancellationToken);
            invoice = fromCode;
        }
        else if (!long.TryParse(text.TrimStart('#'), out invoice) || invoice <= 0)
        {
            return null;
        }

        var sale = await _db.SaleTransactions.AsNoTracking()
            .Include(s => s.LineItems)
            .Include(s => s.Payments)
            .FirstOrDefaultAsync(s => s.StoreId == _terminal.StoreId && s.RegisterId == _terminal.RegisterId
                                      && s.InvoiceNumber == invoice && s.Status == SaleTransactionStatus.Completed, cancellationToken);
        if (sale is null)
            return null;

        // Returns of this sale taken on other tills (when Head Office can be reached; offline, this till's own count).
        IReadOnlyList<ReturnedLineV1> elsewhere = Array.Empty<ReturnedLineV1>();
        if (Connection() is { } connection)
        {
            try
            {
                elsewhere = (await _headOffice!.FindSaleAsync(connection, ReceiptCode.RegisterPart(_terminal.RegisterId), invoice, cancellationToken))
                    ?.Returned ?? Array.Empty<ReturnedLineV1>();
            }
            catch (HeadOfficeException)
            {
                // Offline: this till's own returns still count.
            }
        }
        return await WithReturnsAsync(sale, elsewhere, cancellationToken);
    }

    /// <summary>A receipt from another register: Head Office has the sale (needs the internet).</summary>
    private async Task<ReturnableSale?> FromAnotherRegisterAsync(string registerPart, long invoice, CancellationToken cancellationToken)
    {
        var connection = Connection() ?? throw new InvalidOperationException(
            $"This receipt is from register {registerPart}. Connect this till to Head Office (Manage → Head Office) to return it here, or return it at that register.");

        FoundSaleResponse? found;
        try
        {
            found = await _headOffice!.FindSaleAsync(connection, registerPart, invoice, cancellationToken);
        }
        catch (HeadOfficeException ex)
        {
            throw new InvalidOperationException($"This receipt is from register {registerPart}, and Head Office can't be reached to look it up: {ex.Message}", ex);
        }
        if (found is null)
            return null;

        var e = found.Sale;
        var payload = e.Payload.Deserialize<SaleCompletedV1>(SyncJson.Options)
                      ?? throw new InvalidOperationException("Head Office sent a sale this till can't read.");
        if (payload.Lines.Any(l => l.Quantity > 0 && l.LineId is null))
            throw new InvalidOperationException(
                $"Invoice #{invoice} was sold on {e.RegisterId} before tills could take each other's returns. Return it at {e.RegisterId}.");

        // The products here by their id across systems, so returned items go back on this till's stock.
        var productIds = payload.Lines.Where(l => l.ProductId is not null).Select(l => l.ProductId!.Value).Distinct().ToList();
        var products = productIds.Count == 0
            ? new Dictionary<Guid, int>()
            : (await _db.Products.AsNoTracking().Where(p => productIds.Contains(p.SyncId)).Select(p => new { p.SyncId, p.Id }).ToListAsync(cancellationToken))
                .GroupBy(p => p.SyncId).ToDictionary(g => g.Key, g => g.First().Id);

        var lines = payload.Lines
            .Where(l => l.LineId is not null && l.Quantity != 0)
            .Select(l => SaleLineItem.FromAnotherRegister(l.LineId!.Value, l.Sku, l.Name, l.Quantity, l.UnitPriceIncGst, l.GstRate, l.Category,
                l.ProductId is { } id && products.TryGetValue(id, out var local) ? local : null,
                l.PackUnits ?? 1, l.Discount ?? 0, l.GiftCardCode))
            .ToList();
        var payments = payload.Payments
            .Where(p => p.Amount != 0)
            .Select(p => new SalePayment(Enum.TryParse<TenderType>(p.Tender, true, out var tender) ? tender : TenderType.Other,
                p.Amount, p.Tendered, p.Change, p.AuthCode, p.CardType, p.MaskedPan, reference: p.Reference, tenderName: p.TenderName))
            .ToList();
        var sale = SaleTransaction.FromAnotherRegister(payload.SaleId, payload.InvoiceNumber, e.StoreId, e.RegisterId, payload.CreatedAtUtc,
            payload.EmployeeName, lines, payments, payload.CashRounding, payload.CustomerId);

        return await WithReturnsAsync(sale, found.Returned, cancellationToken);
    }

    /// <summary>
    /// What can still come back from each line: sold, less this till's returns of it, less those Head Office has from
    /// other tills (its count of this till's own is left out, so nothing is counted twice).
    /// </summary>
    private async Task<ReturnableSale> WithReturnsAsync(SaleTransaction sale, IReadOnlyList<ReturnedLineV1> fromHeadOffice,
        CancellationToken cancellationToken)
    {
        var ids = sale.LineItems.Select(li => li.Id).ToList();
        var here = await _db.SaleLineItems.AsNoTracking()
            .Where(li => li.ReturnOfLineId != null && ids.Contains(li.ReturnOfLineId.Value))
            .Select(li => new { Id = li.ReturnOfLineId!.Value, li.Quantity })
            .ToListAsync(cancellationToken);
        var others = fromHeadOffice
            .Where(r => !(string.Equals(r.StoreId, _terminal.StoreId, StringComparison.OrdinalIgnoreCase)
                          && string.Equals(r.RegisterId, _terminal.RegisterId, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var lines = sale.LineItems
            .Where(li => li.Quantity > 0)
            .Select(li => new ReturnableLine(li,
                -here.Where(r => r.Id == li.Id).Sum(r => r.Quantity) + others.Where(r => r.LineId == li.Id).Sum(r => r.Quantity)))
            .ToList();
        return new ReturnableSale(sale, lines);
    }

    private HeadOfficeConnection? Connection() => _headOffice is null ? null : _connections?.Load();

    public async Task<IReadOnlyList<SaleTransaction>> SalesOnAsync(DateOnly day, CancellationToken cancellationToken = default)
    {
        // Local day → UTC range; SQLite can't compare DateTimeOffset, so filter by invoice in memory after a broad pick.
        var recent = await _db.SaleTransactions.AsNoTracking()
            .Include(s => s.LineItems)
            .Include(s => s.Payments)
            .Where(s => s.RegisterId == _terminal.RegisterId && s.Status == SaleTransactionStatus.Completed)
            .OrderByDescending(s => s.InvoiceNumber)
            .Take(2000)
            .ToListAsync(cancellationToken);
        return recent.Where(s => DateOnly.FromDateTime(s.CreatedAtUtc.ToLocalTime().DateTime) == day).ToList();
    }
}
