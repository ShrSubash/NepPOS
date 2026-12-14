using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NepPOS.Application.Sync;
using NepPOS.Contracts.Catalog;
using NepPOS.Contracts.Sync;
using NepPOS.Domain.Entities;
using NepPOS.Infrastructure.Database.Sync;
using Xunit;

namespace NepPOS.Infrastructure.Database.Tests;

/// <summary>Pictures chosen on another till arrive here through Head Office (a fake), into their own folder.</summary>
public sealed class ProductPictureSyncTests : IDisposable
{
    private sealed class FakeHeadOffice(List<CatalogImage> pictures, Dictionary<Guid, byte[]> files) : IHeadOfficeClient
    {
        public Task<ActivateResponse> ActivateAsync(string baseUrl, ActivateRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SyncEventsResponse> SendEventsAsync(HeadOfficeConnection connection, IReadOnlyList<SyncEvent> events, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<HeartbeatResponse> HeartbeatAsync(HeadOfficeConnection connection, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CatalogImageChanges> GetPictureChangesAsync(HeadOfficeConnection connection, long after, CancellationToken cancellationToken = default)
        {
            var page = pictures.Where(p => p.ChangeNumber > after).OrderBy(p => p.ChangeNumber).ToList();
            return Task.FromResult(new CatalogImageChanges(page, page.Count > 0 ? page[^1].ChangeNumber : after, false));
        }
        public Task<byte[]?> DownloadPictureAsync(HeadOfficeConnection connection, Guid productId, CancellationToken cancellationToken = default) =>
            Task.FromResult(files.TryGetValue(productId, out var bytes) ? bytes : null);
    }

    private sealed class Connected : IHeadOfficeConnectionStore
    {
        public HeadOfficeConnection? Load() => new("https://ho.example", Guid.NewGuid(), "Nep", Guid.NewGuid(), "STORE-001", "Main", "REG-002", "npk_x", DateTime.UtcNow);
        public void Save(HeadOfficeConnection connection) { }
        public void Clear() { }
    }

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly DbContextOptions<NepPosDbContext> _options;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "neppos-pictures-" + Guid.NewGuid().ToString("N"));
    private readonly string _mine = Path.Combine(Path.GetTempPath(), "neppos-mine-" + Guid.NewGuid().ToString("N") + ".jpg");

    public ProductPictureSyncTests()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<NepPosDbContext>().UseSqlite(_connection).Options;
        using var db = new NepPosDbContext(_options);
        db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _connection.Dispose();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        if (File.Exists(_mine)) File.Delete(_mine);
    }

    [Fact]
    public async Task Pictures_from_other_tills_arrive_once_but_a_picture_chosen_here_stays()
    {
        var (rice, dal, notHere) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await File.WriteAllBytesAsync(_mine, new byte[] { 9, 9, 9 });
        await using (var db = new NepPosDbContext(_options))
        {
            db.Products.Add(new Product { Name = "Rice", Price = 16m, SyncId = rice, ImageUrl = @"C:\Users\Other PC\Pictures\rice.jpg" });   // the other PC's path
            db.Products.Add(new Product { Name = "Dal", Price = 6m, SyncId = dal, ImageUrl = _mine });                                       // chosen here
            await db.SaveChangesAsync();
        }
        var pictures = new List<CatalogImage>
        {
            new(rice, "a1", "image/jpeg", 1), new(dal, "b2", "image/png", 2), new(notHere, "c3", "image/jpeg", 3)
        };
        var files = new Dictionary<Guid, byte[]> { [rice] = new byte[] { 1, 2, 3 }, [dal] = new byte[] { 4, 5 }, [notHere] = new byte[] { 6 } };

        await using (var db = new NepPosDbContext(_options))
        {
            var sync = new ProductPictureSync(db, new FakeHeadOffice(pictures, files), new Connected(), NullLogger<ProductPictureSync>.Instance, _folder);
            Assert.Equal(1, await sync.PullAsync());
            Assert.Equal(0, await sync.PullAsync());   // its place is remembered
        }

        await using var check = new NepPosDbContext(_options);
        var products = await check.Products.AsNoTracking().ToDictionaryAsync(p => p.SyncId);
        Assert.StartsWith(_folder, products[rice].ImageUrl);
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(products[rice].ImageUrl!));
        Assert.Equal(_mine, products[dal].ImageUrl);
    }
}
