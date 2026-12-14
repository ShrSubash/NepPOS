using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NepPOS.Application.Abstractions;
using NepPOS.Application.Authentication;
using NepPOS.Contracts.Sync;
using NepPOS.Domain.Entities;
using NepPOS.Domain.Enums;
using NepPOS.Infrastructure.Database.Authentication;
using NepPOS.Infrastructure.Database.Catalog;
using NepPOS.Infrastructure.Database.Sync;
using Xunit;

namespace NepPOS.Infrastructure.Database.Tests;

/// <summary>
/// Two tills of one store (REG-001 and REG-002) sharing products, stock and staff through Head Office, played here by
/// handing one till's outbox to the other, against real in-memory databases.
/// </summary>
public sealed class MultiTillSharingTests : IDisposable
{
    private sealed class Till : IDisposable
    {
        public RegisterTerminal Terminal { get; }
        private readonly SqliteConnection _connection;
        private readonly SqliteConnection _staffConnection;
        public DbContextOptions<NepPosDbContext> Options { get; }
        public DbContextOptions<WorkforceDbContext> Staff { get; }
        public long SentUpTo;

        public Till(RegisterTerminal terminal)
        {
            Terminal = terminal;
            _connection = new SqliteConnection("DataSource=:memory:");
            _connection.Open();
            Options = new DbContextOptionsBuilder<NepPosDbContext>().UseSqlite(_connection).Options;
            _staffConnection = new SqliteConnection("DataSource=:memory:");
            _staffConnection.Open();
            Staff = new DbContextOptionsBuilder<WorkforceDbContext>().UseSqlite(_staffConnection).Options;
            using (var db = new NepPosDbContext(Options))
                db.Database.EnsureCreated();
            using var staff = new WorkforceDbContext(Staff);
            staff.Database.EnsureCreated();
        }

        public void Dispose()
        {
            _connection.Dispose();
            _staffConnection.Dispose();
        }
    }

    private static readonly RegisterTerminal Reg1 = new("STORE-001", "REG-001");
    private static readonly RegisterTerminal Reg2 = new("STORE-001", "REG-002");
    private static readonly RegisterTerminal OtherStore = new("STORE-002", "REG-001");

    private readonly Till _one = new(Reg1);
    private readonly Till _two = new(Reg2);
    private readonly Till _other = new(OtherStore);
    private long _sharedId;

    public void Dispose()
    {
        _one.Dispose();
        _two.Dispose();
        _other.Dispose();
    }

    /// <summary>Queues stock changes, then hands everything new in <paramref name="from"/>'s outbox to the other tills.</summary>
    private async Task SyncAsync(Till from, params Till[] to)
    {
        await using (var db = new NepPosDbContext(from.Options))
            await new StockPublisher(db, from.Terminal).QueueChangesAsync();

        List<SharedEvent> events;
        await using (var db = new NepPosDbContext(from.Options))
        {
            var rows = await db.OutboxMessages.AsNoTracking().Where(o => o.Id > from.SentUpTo).OrderBy(o => o.Id).ToListAsync();
            if (rows.Count == 0)
                return;
            from.SentUpTo = rows[^1].Id;
            events = rows.Select(o => new SharedEvent(++_sharedId, o.ToSyncEvent(), false)).ToList();
        }

        foreach (var till in to)
        {
            await using var db = new NepPosDbContext(till.Options);
            await using var staff = new WorkforceDbContext(till.Staff);
            await new SharedDataStore(db, till.Terminal, workforce: staff).ApplyAsync(events, new SharedCursor(_sharedId, 0));
        }
    }

    private static async Task<Product> ProductAsync(Till till, string barcode)
    {
        await using var db = new NepPosDbContext(till.Options);
        return await db.Products.AsNoTracking().SingleAsync(p => p.Barcode == barcode);
    }

    private static async Task SellAsync(Till till, string barcode, decimal quantity)
    {
        await using var db = new NepPosDbContext(till.Options);
        var product = await db.Products.SingleAsync(p => p.Barcode == barcode);
        db.StockMovements.Add(product.MoveStock(StockMovementType.Sale, -quantity, "INV-1", DateTime.UtcNow));
        await db.SaveChangesAsync();
    }

    private static StaffService StaffOn(Till till, out WorkforceDbContext staff)
    {
        staff = new WorkforceDbContext(till.Staff);
        return new StaffService(staff, NullLogger<StaffService>.Instance, new NepPosDbContext(till.Options), till.Terminal);
    }

    [Fact]
    public async Task A_new_product_reaches_the_other_till_with_its_GST_cost_and_stock_but_not_another_store()
    {
        await using (var db = new NepPosDbContext(_one.Options))
            await new ProductManagementService(db, Reg1).CreateAsync(new Product
            {
                Name = "Fresh Milk 2L", Price = 4.20m, CostPrice = 2.90m, Barcode = "9300000000028", Category = "Dairy",
                IsGstFree = true, StockOnHand = 24
            });

        await SyncAsync(_one, _two, _other);

        var milk = await ProductAsync(_two, "9300000000028");
        Assert.Equal(("Fresh Milk 2L", 4.20m, 2.90m, true, 24m), (milk.Name, milk.Price, milk.CostPrice, milk.IsGstFree, milk.StockOnHand));
        await using var other = new NepPosDbContext(_other.Options);
        Assert.False(await other.Products.AnyAsync());
    }

    [Fact]
    public async Task Both_tills_selling_the_same_product_end_up_with_the_same_stock()
    {
        await using (var db = new NepPosDbContext(_one.Options))
            await new ProductManagementService(db, Reg1).CreateAsync(new Product { Name = "Coke 600ml", Price = 4.50m, Barcode = "9300000000035", StockOnHand = 48 });
        await SyncAsync(_one, _two);
        await SyncAsync(_two, _one);   // the new till has nothing of its own to send back yet

        // Both sell before either hears from the other.
        await SellAsync(_one, "9300000000035", 2);
        await SellAsync(_two, "9300000000035", 5);
        await SyncAsync(_one, _two);
        await SyncAsync(_two, _one);
        // Nothing echoes back: another round changes nothing.
        await SyncAsync(_one, _two);
        await SyncAsync(_two, _one);

        Assert.Equal(41m, (await ProductAsync(_one, "9300000000035")).StockOnHand);
        Assert.Equal(41m, (await ProductAsync(_two, "9300000000035")).StockOnHand);
    }

    [Fact]
    public async Task A_price_change_reaches_the_other_till_and_a_till_never_duplicates_a_barcode_it_has()
    {
        await using (var db = new NepPosDbContext(_one.Options))
            await new ProductManagementService(db, Reg1).CreateAsync(new Product { Name = "Rice 5kg", Price = 16m, Barcode = "9300000000042" });
        await using (var db = new NepPosDbContext(_two.Options))
        {
            // Typed in on the new till before it was linked: same barcode, its own id.
            db.Products.Add(new Product { Name = "Rice", Price = 15m, Barcode = "9300000000042" });
            await db.SaveChangesAsync();
        }

        await SyncAsync(_one, _two);
        await using (var db = new NepPosDbContext(_two.Options))
            Assert.Equal(1, await db.Products.CountAsync(p => p.Barcode == "9300000000042"));

        await using (var db = new NepPosDbContext(_one.Options))
        {
            await new ProductManagementService(db, Reg1).CreateAsync(new Product { Name = "Dal 1kg", Price = 6m, Barcode = "9300000000059" });
        }
        await SyncAsync(_one, _two);
        await using (var db = new NepPosDbContext(_one.Options))
        {
            var dal = await db.Products.AsNoTracking().SingleAsync(p => p.Barcode == "9300000000059");
            dal.Price = 6.50m;
            await new ProductManagementService(db, Reg1).UpdateAsync(dal);
        }
        await SyncAsync(_one, _two);

        Assert.Equal(6.50m, (await ProductAsync(_two, "9300000000059")).Price);
    }

    [Fact]
    public async Task Staff_added_on_one_till_sign_in_on_the_other_and_one_person_on_both_becomes_one()
    {
        var one = StaffOn(_one, out var oneDb);
        Assert.True((await one.CreateFirstOwnerAsync("Ram Shrestha", "2580")).Succeeded);
        var owner = await oneDb.Employees.SingleAsync();
        Assert.True((await one.AddAsync(new StaffActor(owner.Id, EmployeeRole.Owner), new StaffProfile("Sita Rai", EmployeeRole.Cashier), "4711")).Succeeded);

        // The second till was set up by the same owner before it was linked (a moment later, so its edit is the newest).
        await Task.Delay(30);
        var two = StaffOn(_two, out var twoDb);
        Assert.True((await two.CreateFirstOwnerAsync("ram shrestha", "9137")).Succeeded);

        await SyncAsync(_one, _two);
        await SyncAsync(_two, _one);

        await using var check1 = new WorkforceDbContext(_one.Staff);
        await using var check2 = new WorkforceDbContext(_two.Staff);
        var staff1 = await check1.Employees.AsNoTracking().OrderBy(e => e.FullName).ToListAsync();
        var staff2 = await check2.Employees.AsNoTracking().OrderBy(e => e.FullName).ToListAsync();
        Assert.Equal(2, staff1.Count);
        Assert.Equal(2, staff2.Count);
        Assert.Equal(staff1.Select(e => e.SyncId), staff2.Select(e => e.SyncId));

        // Sita's PIN works on the second till; the owner's newest PIN (set on the second till) works on both.
        var signIn2 = new PinAuthenticationService(check2, NullLogger<PinAuthenticationService>.Instance);
        Assert.Equal("Sita Rai", (await signIn2.AuthenticateByPinAsync("4711")).Employee?.FullName);
        var signIn1 = new PinAuthenticationService(check1, NullLogger<PinAuthenticationService>.Instance);
        Assert.True((await signIn1.AuthenticateByPinAsync("9137")).Succeeded);

        await oneDb.DisposeAsync();
        await twoDb.DisposeAsync();
    }

    [Fact]
    public async Task A_till_updated_after_its_products_were_made_sends_them_once_with_their_stock()
    {
        // Made and counted before this version: stock already sent to the website, so nothing would move on its own.
        await using (var db = new NepPosDbContext(_one.Options))
        {
            db.Products.Add(new Product { Name = "Wai Wai 5 Pack", Price = 3.50m, Barcode = "9300000000066", StockOnHand = 30, StockSent = 30 });
            await db.SaveChangesAsync();
            await using var staff = new WorkforceDbContext(_one.Staff);
            var starter = new TillSharingStarter(db, Reg1, new StaffService(staff, NullLogger<StaffService>.Instance, db, Reg1));
            Assert.True(await starter.SendEverythingOnceAsync());
            Assert.False(await starter.SendEverythingOnceAsync());   // only once
        }

        await SyncAsync(_one, _two);
        await SyncAsync(_two, _one);

        Assert.Equal(30m, (await ProductAsync(_two, "9300000000066")).StockOnHand);
        Assert.Equal(30m, (await ProductAsync(_one, "9300000000066")).StockOnHand);
    }

    [Fact]
    public async Task A_staff_card_signs_in_on_both_tills_and_a_replaced_card_stops_working_on_both()
    {
        var one = StaffOn(_one, out var oneDb);
        Assert.True((await one.CreateFirstOwnerAsync("Ram Shrestha", "2580")).Succeeded);
        var owner = await oneDb.Employees.SingleAsync();
        var (issued, firstCard) = await one.IssueCardAsync(new StaffActor(owner.Id, EmployeeRole.Owner), owner.Id);
        Assert.True(issued.Succeeded);
        await SyncAsync(_one, _two);

        await using (var check2 = new WorkforceDbContext(_two.Staff))
        {
            var signIn = await new PinAuthenticationService(check2, NullLogger<PinAuthenticationService>.Instance).AuthenticateByCardAsync(firstCard!);
            Assert.Equal("Ram Shrestha", signIn.Employee?.FullName);
            Assert.DoesNotContain(firstCard!, (await check2.Employees.SingleAsync()).CardHash);   // only the hash is kept
        }

        // Lost: a new card. The old one stops working on both tills; the new one works on both.
        await Task.Delay(30);
        var (_, secondCard) = await one.IssueCardAsync(new StaffActor(owner.Id, EmployeeRole.Owner), owner.Id);
        await SyncAsync(_one, _two);
        foreach (var till in new[] { _one, _two })
        {
            await using var staff = new WorkforceDbContext(till.Staff);
            var auth = new PinAuthenticationService(staff, NullLogger<PinAuthenticationService>.Instance);
            Assert.False((await auth.AuthenticateByCardAsync(firstCard!)).Succeeded);
            Assert.True((await auth.AuthenticateByCardAsync(secondCard!)).Succeeded);
        }

        await oneDb.DisposeAsync();
    }
}
