using Microsoft.EntityFrameworkCore;
using NepPOS.Application.Abstractions;
using NepPOS.Application.Customers;
using NepPOS.Application.Sync;
using NepPOS.Domain.Entities;

namespace NepPOS.Infrastructure.Database.Customers;

/// <summary>
/// A customer's purchase history: every register's sales through Head Office, or, when it can't be reached, this
/// register's own (the screen says so).
/// </summary>
public sealed class CustomerHistoryService : ICustomerHistoryService
{
    private readonly NepPosDbContext _db;
    private readonly RegisterTerminal _terminal;
    private readonly IHeadOfficeClient? _headOffice;
    private readonly IHeadOfficeConnectionStore? _connections;

    public CustomerHistoryService(NepPosDbContext db, RegisterTerminal terminal,
        IHeadOfficeClient? headOffice = null, IHeadOfficeConnectionStore? connections = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _terminal = terminal ?? throw new ArgumentNullException(nameof(terminal));
        _headOffice = headOffice;
        _connections = connections;
    }

    public async Task<CustomerHistory> GetAsync(Guid customerId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default)
    {
        if (_headOffice is not null && _connections?.Load() is { } connection)
        {
            try
            {
                var answer = await _headOffice.GetCustomerSalesAsync(connection, customerId, fromUtc, toUtc, cancellationToken);
                if (answer is not null)
                    return new CustomerHistory(answer.Sales.Select(s => new CustomerPurchase(s.SaleId, s.InvoiceNumber, s.AtUtc,
                            $"{s.StoreId} / {s.RegisterId}", s.Total,
                            s.Lines.Select(l => new PurchasedItem(l.Name, l.Category, l.Quantity, l.LineTotalIncGst)).ToList()))
                        .ToList(), AllRegisters: true, answer.Capped);
            }
            catch (HeadOfficeException)
            {
                // offline or refused: this register's own sales below
            }
        }

        // SQLite can't compare DateTimeOffset: pick the customer's sales, then the dates in memory.
        var mine = await _db.SaleTransactions.AsNoTracking()
            .Include(s => s.LineItems)
            .Where(s => s.CustomerId == customerId && s.Status == SaleTransactionStatus.Completed)
            .ToListAsync(cancellationToken);
        var purchases = mine
            .Where(s => s.CreatedAtUtc >= fromUtc && s.CreatedAtUtc <= toUtc && s.InvoiceNumber is not null)
            .OrderByDescending(s => s.CreatedAtUtc)
            .Select(s => new CustomerPurchase(s.Id, s.InvoiceNumber!.Value, s.CreatedAtUtc, $"{s.StoreId} / {s.RegisterId}", s.GrandTotal,
                s.LineItems.Select(l => new PurchasedItem(l.ProductName, l.Category, l.Quantity, l.LineTotalIncGst)).ToList()))
            .ToList();
        return new CustomerHistory(purchases, AllRegisters: false);
    }
}
