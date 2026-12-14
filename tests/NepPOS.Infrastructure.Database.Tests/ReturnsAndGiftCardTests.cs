using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using NepPOS.Application.Abstractions;
using NepPOS.Application.Catalog;
using NepPOS.Application.Payments;
using NepPOS.Domain.Entities;
using NepPOS.Domain.Enums;
using NepPOS.Infrastructure.Database.Catalog;
using NepPOS.Infrastructure.Database.Sales;
using Xunit;

namespace NepPOS.Infrastructure.Database.Tests;

/// <summary>Gift card balances, over-return checks and faulty returns written off, against a real (in-memory) database.</summary>
public class ReturnsAndGiftCardTests : IDisposable
{
    private static readonly RegisterTerminal Terminal = new("STORE-001", "REG-001");

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<NepPosDbContext> _options;
    private long _invoice;

    public ReturnsAndGiftCardTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<NepPosDbContext>().UseSqlite(_connection).Options;

        using var db = new NepPosDbContext(_options);
        db.Database.EnsureCreated();
    }

    private async Task SaveAsync(SaleTransaction sale, IPaymentSession payments)
    {
        sale.RecordPayments(payments.Payments, payments.RoundingAdjustment);
        sale.Complete(++_invoice);
        await using var db = new NepPosDbContext(_options);
        await new SaleTransactionRepository(db).AddAsync(sale);
    }

    private async Task<decimal?> BalanceAsync(string code)
    {
        await using var db = new NepPosDbContext(_options);
        return (await new GiftCardService(db).GetAsync(code))?.Balance;
    }

    /// <summary>Sells a $50 gift card for cash.</summary>
    private async Task SellGiftCardAsync(string code, decimal amount)
    {
        var sale = new SaleTransaction("STORE-001", "REG-001");
        sale.AddLineItem(new SaleLineItem("GIFTCARD", "Gift card", 1, amount, 0m, giftCardCode: code));
        var tender = new TenderSession(sale.Id, sale.GrandTotal);
        tender.AddCash(amount);
        await SaveAsync(sale, tender);
    }

    [Fact]
    public async Task Selling_then_spending_a_gift_card_moves_its_balance()
    {
        await SellGiftCardAsync("GC-111111", 50m);
        Assert.Equal(50m, await BalanceAsync("gc-111111"));

        var sale = new SaleTransaction("STORE-001", "REG-001");
        sale.AddLineItem(new SaleLineItem("101", "Heineken 6-Pack", 1, 30m, 0.10m));
        var tender = new TenderSession(sale.Id, sale.GrandTotal);
        tender.AddVoucher(TenderType.GiftCard, "GC-111111", 0m, 50m);
        await SaveAsync(sale, tender);

        Assert.Equal(20m, await BalanceAsync("GC-111111"));
        await using var db = new NepPosDbContext(_options);
        Assert.Equal(2, (await new GiftCardService(db).HistoryAsync("GC-111111")).Count);
    }

    [Fact]
    public async Task A_sale_can_never_overspend_a_card()
    {
        await SellGiftCardAsync("GC-222222", 10m);

        var sale = new SaleTransaction("STORE-001", "REG-001");
        sale.AddLineItem(new SaleLineItem("101", "Heineken 6-Pack", 1, 30m, 0.10m));
        var tender = new TenderSession(sale.Id, sale.GrandTotal);
        tender.AddVoucher(TenderType.GiftCard, "GC-222222", 30m, 30m);   // the screen was told a wrong balance

        await Assert.ThrowsAsync<InvalidOperationException>(() => SaveAsync(sale, tender));
        Assert.Equal(10m, await BalanceAsync("GC-222222"));
    }

    [Fact]
    public async Task A_cancelled_card_cannot_be_spent()
    {
        await SellGiftCardAsync("GC-333333", 10m);
        await using (var db = new NepPosDbContext(_options))
            await new GiftCardService(db).CancelAsync("GC-333333");

        var sale = new SaleTransaction("STORE-001", "REG-001");
        sale.AddLineItem(new SaleLineItem("101", "Heineken 6-Pack", 1, 5m, 0.10m));
        var tender = new TenderSession(sale.Id, sale.GrandTotal);
        tender.AddVoucher(TenderType.GiftCard, "GC-333333", 0m, 10m);

        await Assert.ThrowsAsync<InvalidOperationException>(() => SaveAsync(sale, tender));
    }

    [Fact]
    public async Task A_refund_to_store_credit_creates_the_card()
    {
        var sold = new SaleTransaction("STORE-001", "REG-001");
        sold.AddLineItem(new SaleLineItem("101", "Heineken 6-Pack", 1, 20m, 0.10m));
        var tender = new TenderSession(sold.Id, sold.GrandTotal);
        tender.AddCash(20m);
        await SaveAsync(sold, tender);

        var back = new SaleTransaction("STORE-001", "REG-001");
        back.AddLineItem(new SaleLineItem("101", "Heineken 6-Pack", -1, 20m, 0.10m, returnOfLineId: sold.LineItems.First().Id));
        back.MarkAsReturnOf(sold.Id, sold.InvoiceNumber!.Value);
        var refund = new RefundSession(back.Id, back.GrandTotal);
        refund.RefundToVoucher(TenderType.StoreCredit, "SC-444444", 20m);
        await SaveAsync(back, refund);

        Assert.Equal(20m, await BalanceAsync("SC-444444"));
    }

    [Fact]
    public async Task An_item_cannot_be_returned_twice()
    {
        var sold = new SaleTransaction("STORE-001", "REG-001");
        sold.AddLineItem(new SaleLineItem("101", "Heineken 6-Pack", 2, 20m, 0.10m));
        var tender = new TenderSession(sold.Id, sold.GrandTotal);
        tender.AddCash(40m);
        await SaveAsync(sold, tender);

        async Task ReturnAsync(int quantity)
        {
            var back = new SaleTransaction("STORE-001", "REG-001");
            back.AddLineItem(new SaleLineItem("101", "Heineken 6-Pack", -quantity, 20m, 0.10m, returnOfLineId: sold.LineItems.First().Id));
            var refund = new RefundSession(back.Id, back.GrandTotal);
            refund.RefundCash();
            await SaveAsync(back, refund);
        }

        await ReturnAsync(1);
        await ReturnAsync(1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ReturnAsync(1));   // both already back
    }

    [Fact]
    public async Task A_faulty_return_comes_back_and_goes_out_as_wastage()
    {
        var plan = LegacyPluImport.Plan(
            "Number\tdescription\tlongdescrip\tSOH\tpacksize\tsplitsize\taveragecost\tsingleprice\tsplitprice\tpackprice\tprice4\tsplit2price\tsupplier\tdept\tStatus\tscancodes1\tscancodes2\tscancodes3\tscancodes4\tsuppcodes1\ttaxcode\n" +
            "37\tASAHI SUPER DRY 5%\tASAHI SUPER DRY\t10\t24\t6\t2.42\t5.50\t0\t0\t0\t0\t3\t3\t3\t\t\t\t\t\tB\n",
            "Number\tdpn\n3\tBEER\n", "Number\tsupplier\n3\tCUB\n", Array.Empty<string>(), Array.Empty<string>());
        int productId;
        await using (var db = new NepPosDbContext(_options))
        {
            await new ProductManagementService(db, Terminal).ImportLegacyAsync(plan, "Owner");
            productId = (await db.Products.SingleAsync(p => p.Plu == "37")).Id;
        }

        var sold = new SaleTransaction("STORE-001", "REG-001");
        sold.AddLineItem(new SaleLineItem("37", "ASAHI SUPER DRY", 2, 5.50m, 0.10m, productId: productId));
        var tender = new TenderSession(sold.Id, sold.GrandTotal);
        tender.AddCash(11m);
        await SaveAsync(sold, tender);

        var back = new SaleTransaction("STORE-001", "REG-001");
        back.AddLineItem(new SaleLineItem("37", "ASAHI SUPER DRY", -1, 5.50m, 0.10m, productId: productId,
            returnOfLineId: sold.LineItems.First().Id, returnReason: "Faulty", restock: false));
        var refund = new RefundSession(back.Id, back.GrandTotal);
        refund.RefundCash();
        await SaveAsync(back, refund);

        await using var check = new NepPosDbContext(_options);
        Assert.Equal(8m, (await check.Products.SingleAsync(p => p.Id == productId)).StockOnHand);   // 10 − 2 + 1 − 1
        Assert.Equal(-1m, (await check.StockMovements.SingleAsync(m => m.ProductId == productId && m.Type == StockMovementType.Wastage)).Quantity);
    }

    public void Dispose() => _connection.Dispose();
}

/// <summary>
/// A sale made on REG-001 returned on REG-002 (or at another store): found through Head Office, played here by a fake
/// that hands back REG-001's own sale event, with what came back from it on every till.
/// </summary>
public sealed class ReturnsFromAnotherTillTests : IDisposable
{
    private sealed class FakeHeadOffice(Func<string, long, NepPOS.Contracts.Sync.FoundSaleResponse?> find) : NepPOS.Application.Sync.IHeadOfficeClient
    {
        public Task<NepPOS.Contracts.Sync.ActivateResponse> ActivateAsync(string baseUrl, NepPOS.Contracts.Sync.ActivateRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<NepPOS.Contracts.Sync.SyncEventsResponse> SendEventsAsync(NepPOS.Application.Sync.HeadOfficeConnection connection, IReadOnlyList<NepPOS.Contracts.Sync.SyncEvent> events, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<NepPOS.Contracts.Sync.HeartbeatResponse> HeartbeatAsync(NepPOS.Application.Sync.HeadOfficeConnection connection, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<NepPOS.Contracts.Sync.FoundSaleResponse?> FindSaleAsync(NepPOS.Application.Sync.HeadOfficeConnection connection, string registerPart, long invoiceNumber, CancellationToken cancellationToken = default) =>
            Task.FromResult(find(registerPart, invoiceNumber));
    }

    private sealed class Connected(bool connected) : NepPOS.Application.Sync.IHeadOfficeConnectionStore
    {
        public NepPOS.Application.Sync.HeadOfficeConnection? Load() => connected
            ? new("https://ho.example", Guid.NewGuid(), "Nep Grocery", Guid.NewGuid(), "STORE-001", "Main", "REG-002", "npk_test", DateTime.UtcNow)
            : null;
        public void Save(NepPOS.Application.Sync.HeadOfficeConnection connection) { }
        public void Clear() { }
    }

    private static readonly RegisterTerminal Reg1 = new("STORE-001", "REG-001");
    private static readonly RegisterTerminal Reg2 = new("STORE-001", "REG-002");
    private readonly SqliteConnection _one = new("DataSource=:memory:");
    private readonly SqliteConnection _two = new("DataSource=:memory:");
    private readonly Guid _riceId = Guid.NewGuid();
    private NepPOS.Contracts.Sync.SyncEvent? _soldOnOne;
    private List<NepPOS.Contracts.Sync.ReturnedLineV1> _returnedElsewhere = new();

    public ReturnsFromAnotherTillTests()
    {
        foreach (var connection in new[] { _one, _two })
        {
            connection.Open();
            using var db = new NepPosDbContext(Options(connection));
            db.Database.EnsureCreated();
            db.Products.Add(new Product { Name = "Rice 5kg", Price = 16m, Barcode = "9300000000042", SyncId = _riceId, StockOnHand = 10 });
            db.SaveChanges();
        }
    }

    public void Dispose()
    {
        _one.Dispose();
        _two.Dispose();
    }

    private static DbContextOptions<NepPosDbContext> Options(SqliteConnection connection) =>
        new DbContextOptionsBuilder<NepPosDbContext>().UseSqlite(connection).Options;

    private ReturnsService ReturnsOnTwo(NepPosDbContext db, bool connected = true) =>
        new(db, Reg2, new FakeHeadOffice((register, invoice) => register == "001" && invoice == 1 && _soldOnOne is not null
            ? new NepPOS.Contracts.Sync.FoundSaleResponse(_soldOnOne, "Main", _returnedElsewhere)
            : null), new Connected(connected));

    /// <summary>REG-001 sells 3 rice for cash; its sale event is what Head Office would hold.</summary>
    private async Task SellThreeRiceOnOneAsync()
    {
        await using var db = new NepPosDbContext(Options(_one));
        var rice = await db.Products.SingleAsync();
        var sale = new SaleTransaction("STORE-001", "REG-001", 1, "Ram");
        sale.AddLineItem(new SaleLineItem("101", "Rice 5kg", 3, 16m, 0m, productId: rice.Id));
        sale.RecordPayments(new[] { new SalePayment(TenderType.Cash, 48m, 50m, 2m) }, 0m);
        sale.Complete(1);
        await new SaleTransactionRepository(db).AddAsync(sale);
        _soldOnOne = (await db.OutboxMessages.AsNoTracking().SingleAsync(o => o.Type == NepPOS.Contracts.Sync.SyncEventTypes.SaleCompleted)).ToSyncEvent();
    }

    [Fact]
    public async Task A_receipt_from_another_till_is_found_and_counts_returns_made_on_every_till()
    {
        await SellThreeRiceOnOneAsync();
        var lineId = (await new NepPosDbContext(Options(_one)).SaleLineItems.SingleAsync()).Id;
        _returnedElsewhere = new() { new(lineId, "STORE-001", "REG-001", 1) };   // one came back at REG-001

        await using var db = new NepPosDbContext(Options(_two));
        var found = await ReturnsOnTwo(db).FindAsync("RT001-1");

        Assert.NotNull(found);
        Assert.Equal(("STORE-001", "REG-001", 1L), (found!.Sale.StoreId, found.Sale.RegisterId, found.Sale.InvoiceNumber));
        var line = Assert.Single(found.Lines);
        Assert.Equal(lineId, line.Line.Id);
        Assert.Equal(2, line.Returnable);
        Assert.Equal((await db.Products.SingleAsync()).Id, line.Line.ProductId);   // this till's own rice, so it goes back on stock here
        Assert.Equal(TenderType.Cash, Assert.Single(found.Sale.Payments).TenderType);
    }

    [Fact]
    public async Task Returning_it_here_puts_stock_back_here_and_the_next_look_counts_it()
    {
        await SellThreeRiceOnOneAsync();
        await using (var db = new NepPosDbContext(Options(_two)))
        {
            var found = (await ReturnsOnTwo(db).FindAsync("RT001-1"))!;
            var original = found.Lines[0].Line;
            var refund = new SaleTransaction("STORE-001", "REG-002", 2, "Sita");
            refund.AddLineItem(new SaleLineItem(original.Sku, original.ProductName, -2, original.UnitPriceIncGst, original.GstRate,
                productId: original.ProductId, returnOfLineId: original.Id, returnReason: "Changed mind"));
            refund.MarkAsReturnOf(found.Sale.Id, 1);
            refund.RecordPayments(new[] { new SalePayment(TenderType.Cash, -32m, -32m, 0m) }, 0m);
            refund.Complete(1);
            await new SaleTransactionRepository(db).AddAsync(refund);
        }

        await using var check = new NepPosDbContext(Options(_two));
        Assert.Equal(12m, (await check.Products.SingleAsync()).StockOnHand);
        Assert.Equal(1, (await ReturnsOnTwo(check).FindAsync("RT001-1"))!.Lines[0].Returnable);
        var sent = (await check.OutboxMessages.AsNoTracking().SingleAsync(o => o.Type == NepPOS.Contracts.Sync.SyncEventTypes.SaleCompleted)).ToSyncEvent();
        var payload = sent.Payload.Deserialize<NepPOS.Contracts.Sync.SaleCompletedV1>(NepPOS.Contracts.Sync.SyncJson.Options)!;
        Assert.NotNull(payload.ReturnOfSaleId);
        Assert.NotNull(payload.Lines[0].ReturnOfLineId);
    }

    [Fact]
    public async Task Offline_a_receipt_from_another_till_says_to_connect()
    {
        await SellThreeRiceOnOneAsync();
        await using var db = new NepPosDbContext(Options(_two));

        var problem = await Assert.ThrowsAsync<InvalidOperationException>(() => ReturnsOnTwo(db, connected: false).FindAsync("RT001-1"));
        Assert.Contains("Connect this till to Head Office", problem.Message);
    }
}
