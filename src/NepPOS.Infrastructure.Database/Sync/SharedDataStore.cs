using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NepPOS.Application.Abstractions;
using NepPOS.Application.Sync;
using NepPOS.Contracts.Orders;
using NepPOS.Contracts.Sync;
using NepPOS.Domain.Entities;
using NepPOS.Domain.Enums;

namespace NepPOS.Infrastructure.Database.Sync;

/// <summary>
/// Applies what the owner's other registers shared through Head Office: customers (the newest edit wins),
/// account lines and gift card movements (added once each, by their event id), and from this store's other
/// registers products (the latest change wins), stock movements (added) and staff (the newest edit wins).
/// Everything in a batch and the cursor are saved together, so a batch is either fully applied or will simply be
/// fetched again. Nothing applied here goes back into this register's outbox, so changes never echo.
/// </summary>
public sealed class SharedDataStore : ISharedDataStore
{
    public const string CursorName = "shared";
    public const string WebsiteCursorName = "shared-web";

    private readonly NepPosDbContext _db;
    private readonly RegisterTerminal? _terminal;

    /// <param name="terminal">This register's store, so website orders and transfers for other stores are left alone.</param>
    private readonly NepPOS.Application.Catalog.IWebsiteCategoryStore? _websiteCategories;
    private readonly WorkforceDbContext? _workforce;

    /// <summary>This register's products by sync id, loaded once per batch when the first product or stock event arrives.</summary>
    private Dictionary<Guid, Product>? _products;

    public SharedDataStore(NepPosDbContext db, RegisterTerminal? terminal = null,
        NepPOS.Application.Catalog.IWebsiteCategoryStore? websiteCategories = null,
        WorkforceDbContext? workforce = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _terminal = terminal;
        _websiteCategories = websiteCategories;
        _workforce = workforce;
    }

    public async Task<SharedCursor> GetCursorAsync(CancellationToken cancellationToken = default)
    {
        var cursors = await _db.SyncCursors.AsNoTracking()
            .Where(c => c.Name == CursorName || c.Name == WebsiteCursorName)
            .ToDictionaryAsync(c => c.Name, c => c.Value, cancellationToken);
        return new SharedCursor(cursors.GetValueOrDefault(CursorName), cursors.GetValueOrDefault(WebsiteCursorName));
    }

    public async Task<int> ApplyAsync(IReadOnlyList<SharedEvent> events, SharedCursor next, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(events);
        var changed = 0;

        foreach (var shared in events)
        {
            var e = shared.Event;
            var where = shared.FromWebsite ? "Website" : $"{e.StoreId} / {e.RegisterId}";
            // Products, stock and staff belong to one store: another store's are left alone.
            if (SyncEventTypes.SameStoreOnly.Contains(e.Type) && (shared.FromWebsite || !IsThisStore(e.StoreId)))
                continue;
            try
            {
                changed += e.Type switch
                {
                    SyncEventTypes.CustomerChanged => await ApplyCustomerAsync(Read<CustomerChangedV1>(e), cancellationToken) ? 1 : 0,
                    SyncEventTypes.AccountEntry => await ApplyAccountEntryAsync(Read<AccountEntryV1>(e), where, cancellationToken) ? 1 : 0,
                    SyncEventTypes.GiftCardMoved => await ApplyGiftCardAsync(e.EventId, Read<GiftCardMovedV1>(e), where, cancellationToken) ? 1 : 0,
                    SyncEventTypes.PointsMoved => await ApplyPointsAsync(e.EventId, Read<PointsMovedV1>(e), where, cancellationToken) ? 1 : 0,
                    SyncEventTypes.OrderPlaced => await ApplyOrderPlacedAsync(Read<WebOrderPlacedV1>(e), cancellationToken) ? 1 : 0,
                    SyncEventTypes.TableOrder => await ApplyTableOrderAsync(Read<TableOrderPlacedV1>(e), cancellationToken) ? 1 : 0,
                    SyncEventTypes.OrderStatus => await ApplyOrderStatusAsync(Read<WebOrderStatusV1>(e), cancellationToken) ? 1 : 0,
                    SyncEventTypes.TransferSent => await ApplyTransferSentAsync(Read<TransferSentV1>(e), cancellationToken) ? 1 : 0,
                    SyncEventTypes.TransferReceived => await ApplyTransferReceivedAsync(Read<TransferReceivedV1>(e), cancellationToken) ? 1 : 0,
                    SyncEventTypes.CategoriesChanged when shared.FromWebsite => ApplyWebsiteCategories(Read<CategoriesChangedV1>(e)) ? 1 : 0,
                    SyncEventTypes.ProductChanged => await ApplyProductAsync(Read<ProductChangedV1>(e), where, cancellationToken) ? 1 : 0,
                    SyncEventTypes.StockChanged => await ApplyStockAsync(Read<StockChangedV1>(e), where, e.OccurredAtUtc, cancellationToken) ? 1 : 0,
                    SyncEventTypes.StaffChanged => await ApplyStaffAsync(Read<StaffChangedV1>(e), cancellationToken) ? 1 : 0,
                    SyncEventTypes.ModifierChanged => await ApplyModifierAsync(Read<ModifierChangedV1>(e), cancellationToken) ? 1 : 0,
                    SyncEventTypes.LaybyChanged => await ApplyLaybyAsync(Read<LaybyChangedV1>(e), cancellationToken) ? 1 : 0,
                    _ => 0   // a newer kind of event this version doesn't know: skip it
                };
            }
            catch (JsonException)
            {
                // A payload this version can't read: skip it rather than block everything after it.
            }
        }

        await MoveCursorAsync(CursorName, next.Registers, cancellationToken);
        await MoveCursorAsync(WebsiteCursorName, next.Website, cancellationToken);

        // Staff live in their own database: saved first, and safe to apply again if the save below fails
        // (the newest edit wins, so a repeat changes nothing).
        if (_workforce is not null && _workforce.ChangeTracker.HasChanges())
            await _workforce.SaveChangesAsync(cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        return changed;
    }

    // ---- products, stock and staff from this store's other registers ----

    private async Task<Dictionary<Guid, Product>> ProductsAsync(CancellationToken cancellationToken) =>
        _products ??= (await _db.Products.ToListAsync(cancellationToken))
            .Where(p => p.SyncId != Guid.Empty)
            .GroupBy(p => p.SyncId)
            .ToDictionary(g => g.Key, g => g.First());

    /// <summary>
    /// Another register added or changed a product: the same here. A product this register doesn't know, whose
    /// barcode or PLU it already has on a product of its own, is skipped (no two products with one barcode).
    /// </summary>
    private async Task<bool> ApplyProductAsync(ProductChangedV1 p, string where, CancellationToken cancellationToken)
    {
        if (p.ProductId == Guid.Empty || string.IsNullOrWhiteSpace(p.Name))
            return false;

        var products = await ProductsAsync(cancellationToken);
        if (!products.TryGetValue(p.ProductId, out var product))
        {
            var barcode = Cut(p.Barcode, 50);
            var plu = Cut(p.Plu, 50);
            if ((barcode is not null && products.Values.Any(x => string.Equals(x.Barcode, barcode, StringComparison.OrdinalIgnoreCase))) ||
                (plu is not null && products.Values.Any(x => string.Equals(x.Plu, plu, StringComparison.OrdinalIgnoreCase))))
                return false;

            // New here. Its stock arrives with the next stock events; 0 until then, and nothing to send back.
            product = new Product { SyncId = p.ProductId, StockOnHand = 0, StockSent = 0 };
            _db.Products.Add(product);
            products[p.ProductId] = product;
        }

        product.Name = p.Name.Trim();
        product.Category = (p.Category ?? "").Trim();
        product.Price = p.Price;
        product.Barcode = Cut(p.Barcode, 50);
        product.Plu = Cut(p.Plu, 50);
        product.EnableOnWebsite = p.EnableOnWebsite;
        product.IsActive = p.IsActive;
        // Older registers don't send these: keep what's here.
        if (p.IsGstFree is { } gstFree) product.IsGstFree = gstFree;
        if (p.CostPrice is not null) product.CostPrice = p.CostPrice;
        if (p.LastCost is not null) product.LastCost = p.LastCost;
        if (p.PointsPerUnit is { } points) product.PointsPerUnit = points;
        if (p.ReorderPoint is not null) product.ReorderPoint = p.ReorderPoint;
        if (p.ReorderQuantity is not null) product.ReorderQuantity = p.ReorderQuantity;
        if (p.AgeRestricted is { } restricted) product.AgeRestricted = restricted;
        // Sent by newer registers only, always (null = no trade price), so a removed trade price is removed here too.
        if (p.AgeRestricted is not null) product.TradePrice = p.TradePrice is > 0 ? p.TradePrice : null;
        // A web address is the same everywhere; a file path is the other PC's file (its picture comes from Head Office instead).
        if (p.ImageUrl is { } url && (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            product.ImageUrl = Cut(url, 500);

        await ApplyPacksAsync(product, p, cancellationToken);
        return true;
    }

    /// <summary>
    /// Pack sizes are matched by type and size ("Pack x6"). One the other register no longer has is turned off here
    /// rather than deleted, because past sales may point at it.
    /// </summary>
    private async Task ApplyPacksAsync(Product product, ProductChangedV1 p, CancellationToken cancellationToken)
    {
        var local = product.Id == 0
            ? new List<ProductVariant>()
            : await _db.ProductVariants.Where(v => v.ProductId == product.Id).ToListAsync(cancellationToken);
        var incoming = p.Variants ?? Array.Empty<ProductVariantV1>();
        var byKey = new Dictionary<string, ProductVariant>();

        foreach (var v in incoming)
        {
            if (!Enum.TryParse<PackType>(v.PackType, ignoreCase: true, out var type))
                continue;
            var key = ProductPackKey.For(type.ToString(), v.UnitQuantity);
            var variant = local.FirstOrDefault(x => ProductPackKey.For(x.PackType.ToString(), x.UnitQuantity) == key);
            if (variant is null)
            {
                variant = new ProductVariant { Product = product, PackType = type, UnitQuantity = v.UnitQuantity };
                _db.ProductVariants.Add(variant);
                local.Add(variant);
            }
            variant.Name = Cut(v.Name, 100);
            variant.Barcode = Cut(v.Barcode, 50);
            variant.Plu = Cut(v.Plu, 50);
            variant.Price = v.Price;
            variant.IsActive = v.IsActive;
            byKey[key] = variant;
        }
        foreach (var gone in local.Where(x => !byKey.ContainsValue(x)))
            gone.IsActive = false;

        // Extra barcodes: only when the other register sent its list (null = keep this register's).
        if (p.ExtraBarcodes is null && p.PackBarcodes is null)
            return;
        var wanted = (p.ExtraBarcodes ?? Array.Empty<string>()).Select(code => (Code: code, Variant: (ProductVariant?)null))
            .Concat((p.PackBarcodes ?? Array.Empty<PackBarcodeV1>())
                .Where(b => b.Pack is not null && byKey.ContainsKey(b.Pack))
                .Select(b => (b.Code, Variant: (ProductVariant?)byKey[b.Pack!])))
            .Where(b => !string.IsNullOrWhiteSpace(b.Code))
            .ToList();

        var mine = product.Id == 0
            ? new List<ProductBarcode>()
            : await _db.ProductBarcodes.Where(b => b.ProductId == product.Id).ToListAsync(cancellationToken);
        var wantedKeys = wanted.Select(w => ProductBarcode.KeyFor(w.Code)).ToHashSet();
        _db.ProductBarcodes.RemoveRange(mine.Where(b => !wantedKeys.Contains(b.LookupKey)));
        foreach (var (code, variant) in wanted)
        {
            var key = ProductBarcode.KeyFor(code);
            if (mine.Any(b => b.LookupKey == key) || _db.ProductBarcodes.Local.Any(b => b.LookupKey == key && b.Product != product))
                continue;
            // The same barcode on another product here: leave it there rather than break the unique index.
            if (await _db.ProductBarcodes.AnyAsync(b => b.LookupKey == key && b.ProductId != product.Id, cancellationToken))
                continue;
            var added = new ProductBarcode { Product = product, Variant = variant, Code = code.Trim(), LookupKey = key };
            _db.ProductBarcodes.Add(added);
            mine.Add(added);
        }
    }

    /// <summary>
    /// Stock moved on another register of this store (a sale, a delivery, a count): the same movement here, so both
    /// tills count it. The first level from a register (no delta) is taken as the starting level, keeping any
    /// movement here that hasn't been sent yet.
    /// </summary>
    private async Task<bool> ApplyStockAsync(StockChangedV1 s, string where, DateTime occurredUtc, CancellationToken cancellationToken)
    {
        var products = await ProductsAsync(cancellationToken);
        if (!products.TryGetValue(s.ProductId, out var product))
            return false;

        var at = DateTime.SpecifyKind(occurredUtc, DateTimeKind.Utc);
        if (s.Delta is { } delta)
        {
            if (delta == 0)
                return false;
            _db.StockMovements.Add(product.MoveStock(StockMovementType.OtherRegister, delta, where, at));
            // Moved here by the other register, so not this register's to send.
            if (product.StockSent is { } sent)
                product.StockSent = sent + delta;
            return true;
        }

        var notSentHere = product.StockOnHand - (product.StockSent ?? product.StockOnHand);
        var change = s.StockOnHand + notSentHere - product.StockOnHand;
        if (change != 0)
            _db.StockMovements.Add(product.MoveStock(StockMovementType.OtherRegister, change, where, at));
        product.StockSent = s.StockOnHand;
        return change != 0;
    }

    /// <summary>
    /// A staff member added or changed on another register of this store (the newest edit wins). The same person set up on
    /// two tills before they were linked (same name) becomes one: both keep the lower of the two ids, so they agree.
    /// </summary>
    private async Task<bool> ApplyStaffAsync(StaffChangedV1 s, CancellationToken cancellationToken)
    {
        if (_workforce is null || s.StaffId == Guid.Empty || string.IsNullOrWhiteSpace(s.FullName) ||
            string.IsNullOrEmpty(s.PinHash) || string.IsNullOrEmpty(s.PinSalt) ||
            !Enum.TryParse<EmployeeRole>(s.Role, ignoreCase: true, out var role) || !Enum.IsDefined(role))
            return false;

        var name = s.FullName.Trim();
        // Everyone here, including a person added by an earlier event in this same batch (not saved yet).
        await _workforce.Employees.LoadAsync(cancellationToken);
        var staff = _workforce.Employees.Local.ToList();
        var employee = staff.FirstOrDefault(e => e.SyncId == s.StaffId)
                       ?? staff.FirstOrDefault(e => string.Equals(e.FullName.Trim(), name, StringComparison.OrdinalIgnoreCase));
        var updated = DateTime.SpecifyKind(s.UpdatedUtc, DateTimeKind.Utc);

        if (employee is null)
        {
            employee = new Employee { SyncId = s.StaffId };
            _workforce.Employees.Add(employee);
        }
        else if (employee.SyncId != s.StaffId)
        {
            // One person, two ids: keep the lower, so this register and the other end up with the same one.
            if (employee.SyncId == Guid.Empty || s.StaffId.CompareTo(employee.SyncId) < 0)
                employee.SyncId = s.StaffId;
            if (employee.UpdatedUtc >= updated)
                return true;
        }
        else if (employee.UpdatedUtc >= updated)
        {
            return false;   // this register already has the same or a newer edit
        }

        employee.FullName = name.Length > 200 ? name[..200] : name;
        employee.PinHash = s.PinHash;
        employee.PinSalt = s.PinSalt;
        employee.Role = role;
        employee.IsActive = s.IsActive;
        employee.Phone = Cut(s.Phone, 40);
        employee.Email = Cut(s.Email, 200);
        employee.StartDate = s.StartDate;
        employee.HourlyRate = s.HourlyRate;
        employee.Avatar = Cut(s.Avatar, 16);
        if (s.CardHash is not null)
            employee.CardHash = s.CardHash.Length == 64 && s.CardHash.All(Uri.IsHexDigit) ? s.CardHash.ToUpperInvariant() : null;
        employee.UpdatedUtc = updated;
        return true;
    }

    /// <summary>The website's category list (the newest replaces the last), for the product editor.</summary>
    private bool ApplyWebsiteCategories(CategoriesChangedV1 c)
    {
        if (_websiteCategories is null)
            return false;
        _websiteCategories.Save(CategoriesChangedV1.Clean(c.Names));
        return true;
    }

    private async Task MoveCursorAsync(string name, long value, CancellationToken cancellationToken)
    {
        var cursor = await _db.SyncCursors.FirstOrDefaultAsync(c => c.Name == name, cancellationToken);
        if (cursor is null)
            _db.SyncCursors.Add(new SyncCursor { Name = name, Value = value });
        else if (value > cursor.Value)
            cursor.Value = value;
    }

    private async Task<bool> ApplyCustomerAsync(CustomerChangedV1 c, CancellationToken cancellationToken)
    {
        var customer = await FindCustomerAsync(c.CustomerId, cancellationToken);
        var updated = DateTime.SpecifyKind(c.UpdatedUtc, DateTimeKind.Utc);
        if (customer is not null && customer.UpdatedUtc >= updated)
            return false;   // this register already has the same or a newer edit

        if (customer is null)
        {
            customer = new Customer { Id = c.CustomerId, CreatedUtc = DateTime.SpecifyKind(c.CreatedUtc, DateTimeKind.Utc) };
            _db.Customers.Add(customer);
        }

        // Two stores could (very rarely) give different customers the same number: keep both, renumber this copy.
        var code = c.Code.Trim().ToUpperInvariant();
        var id = c.CustomerId;
        if (_db.Customers.Local.Any(x => x.Code == code && x.Id != id) ||
            await _db.Customers.AnyAsync(x => x.Code == code && x.Id != id, cancellationToken))
            code = "CUST-" + id.ToString("N")[..8].ToUpperInvariant();
        customer.Code = code;
        customer.Name = c.Name;
        customer.Phone = c.Phone;
        customer.Email = c.Email;
        customer.Company = c.Company;
        customer.Abn = c.Abn;
        customer.Address = c.Address;
        customer.Notes = c.Notes;
        customer.IsAccount = c.IsAccount;
        customer.CreditLimit = c.CreditLimit;
        customer.TermsDays = c.TermsDays;
        customer.IsActive = c.IsActive;
        if (c.SmsOffers is { } sms)
            customer.SmsOffers = sms;   // null: a website sign-up or an older register, which doesn't say
        if (c.DiscountPercent is { } percent)
            customer.DiscountPercent = NepPOS.Application.Customers.CustomerDiscount.Clamp(percent);
        if (c.Birthday is { } birthday)
            customer.Birthday = birthday;
        if (c.TradePrices is { } trade)
            customer.TradePrices = trade;
        customer.UpdatedUtc = updated;
        return true;
    }

    /// <summary>
    /// A lay-by from another register of this store: its details if this change is newer, and any payment not here
    /// yet (payments are only ever added, so none is lost when two registers take one at once).
    /// </summary>
    private async Task<bool> ApplyLaybyAsync(LaybyChangedV1 l, CancellationToken cancellationToken)
    {
        if (l.Id == Guid.Empty || !NepPOS.Application.Laybys.LaybyRules.Looks(l.Number))
            return false;
        var updated = DateTime.SpecifyKind(l.UpdatedUtc, DateTimeKind.Utc);
        var layby = _db.Laybys.Local.FirstOrDefault(x => x.Id == l.Id)
                    ?? await _db.Laybys.FirstOrDefaultAsync(x => x.Id == l.Id, cancellationToken);
        var changed = false;
        if (layby is null)
        {
            layby = new Layby { Id = l.Id, CreatedUtc = DateTime.SpecifyKind(l.CreatedUtc, DateTimeKind.Utc) };
            _db.Laybys.Add(layby);
        }
        if (layby.UpdatedUtc < updated)
        {
            layby.Number = l.Number.Trim().ToUpperInvariant();
            layby.CustomerId = l.CustomerId;
            layby.CustomerName = Cut(l.CustomerName, 200) ?? "";
            layby.Phone = Cut(l.Phone, 30);
            layby.LinesJson = l.LinesJson ?? "[]";
            layby.Total = l.Total;
            layby.DueDate = l.DueDate;
            layby.Status = Enum.TryParse<LaybyStatus>(l.Status, true, out var status) ? status : LaybyStatus.Open;
            layby.Note = Cut(l.Note, 500);
            layby.EmployeeName = Cut(l.EmployeeName, 100);
            layby.CompletedSaleId = l.CompletedSaleId;
            layby.UpdatedUtc = updated;
            changed = true;
        }

        var known = await _db.LaybyPayments.Where(p => p.LaybyId == l.Id).Select(p => p.Id).ToListAsync(cancellationToken);
        known.AddRange(_db.LaybyPayments.Local.Where(p => p.LaybyId == l.Id).Select(p => p.Id));
        foreach (var p in l.Payments ?? Array.Empty<LaybyPaymentV1>())
        {
            if (p.Id == Guid.Empty || known.Contains(p.Id))
                continue;
            _db.LaybyPayments.Add(new LaybyPayment
            {
                Id = p.Id, LaybyId = l.Id, Amount = p.Amount, AtUtc = DateTime.SpecifyKind(p.AtUtc, DateTimeKind.Utc),
                SaleId = p.SaleId, InvoiceNumber = p.InvoiceNumber, EmployeeName = Cut(p.EmployeeName, 100), Where = Cut(p.Where, 100) ?? ""
            });
            known.Add(p.Id);
            layby.Paid += p.Amount;
            changed = true;
        }
        return changed;
    }

    /// <summary>A modifier group from another register of this store: added, or changed if this one is newer.</summary>
    private async Task<bool> ApplyModifierAsync(ModifierChangedV1 m, CancellationToken cancellationToken)
    {
        if (m.Id == Guid.Empty || string.IsNullOrWhiteSpace(m.Name))
            return false;
        var updated = DateTime.SpecifyKind(m.UpdatedUtc, DateTimeKind.Utc);
        var group = _db.ModifierGroups.Local.FirstOrDefault(g => g.Id == m.Id)
                    ?? await _db.ModifierGroups.FirstOrDefaultAsync(g => g.Id == m.Id, cancellationToken);
        if (group is not null && group.UpdatedUtc >= updated)
            return false;
        if (group is null)
        {
            group = new ModifierGroup { Id = m.Id };
            _db.ModifierGroups.Add(group);
        }
        new NepPOS.Application.Modifiers.ModifierSet(m.Id, m.Name.Length > 40 ? m.Name[..40] : m.Name, m.Required, m.MultiSelect, m.SortOrder,
                m.Departments, m.Options.Select(o => new NepPOS.Application.Modifiers.ModifierOption(o.Name, o.Price)).ToList(), m.IsActive)
            .CopyTo(group);
        group.UpdatedUtc = updated;
        return true;
    }

    /// <summary>
    /// A change to a customer's points from another register or the website. Applied once (by the event's id); a
    /// customer this register doesn't know yet is skipped, as their points arrive again with the next change.
    /// </summary>
    private async Task<bool> ApplyPointsAsync(Guid eventId, PointsMovedV1 p, string where, CancellationToken cancellationToken)
    {
        if (_db.LoyaltyMovements.Local.Any(m => m.Id == eventId) ||
            await _db.LoyaltyMovements.AnyAsync(m => m.Id == eventId, cancellationToken))
            return false;
        var customer = await FindCustomerAsync(p.CustomerId, cancellationToken);
        if (customer is null)
            return false;

        _db.LoyaltyMovements.Add(new LoyaltyMovement
        {
            Id = eventId,
            CustomerId = p.CustomerId,
            Points = p.Points,
            Kind = p.Kind.Length > 20 ? p.Kind[..20] : p.Kind,
            SaleId = p.SaleId,
            InvoiceNumber = p.InvoiceNumber,
            AtUtc = DateTime.SpecifyKind(p.AtUtc, DateTimeKind.Utc),
            Note = p.Note.Length > 200 ? p.Note[..200] : p.Note,
            Where = where.Length > 100 ? where[..100] : where
        });
        customer.LoyaltyPoints += p.Points;
        return true;
    }

    private async Task<bool> ApplyAccountEntryAsync(AccountEntryV1 a, string where, CancellationToken cancellationToken)
    {
        if (_db.CustomerAccountEntries.Local.Any(x => x.Id == a.EntryId) ||
            await _db.CustomerAccountEntries.AnyAsync(x => x.Id == a.EntryId, cancellationToken))
            return false;

        // The customer normally arrives first; if not, keep the line on a placeholder until they do.
        var customer = await FindCustomerAsync(a.CustomerId, cancellationToken);
        if (customer is null)
        {
            customer = new Customer
            {
                Id = a.CustomerId,
                Code = "CUST-" + a.CustomerId.ToString("N")[..8].ToUpperInvariant(),
                Name = "Customer from " + where,
                IsAccount = true,
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc)   // any real edit replaces this
            };
            _db.Customers.Add(customer);
        }

        _db.CustomerAccountEntries.Add(new CustomerAccountEntry
        {
            Id = a.EntryId,
            CustomerId = a.CustomerId,
            Kind = Enum.TryParse<AccountEntryKind>(a.Kind, out var kind) ? kind : AccountEntryKind.Adjustment,
            Amount = a.Amount,
            SaleId = a.SaleId,
            InvoiceNumber = a.InvoiceNumber,
            Where = where.Length > 100 ? where[..100] : where,
            AtUtc = DateTime.SpecifyKind(a.AtUtc, DateTimeKind.Utc),
            DueUtc = a.DueUtc is { } due ? DateTime.SpecifyKind(due, DateTimeKind.Utc) : null,
            Reference = a.Reference,
            Note = a.Note
        });
        customer.Balance += a.Amount;
        return true;
    }

    private async Task<bool> ApplyGiftCardAsync(Guid eventId, GiftCardMovedV1 g, string where, CancellationToken cancellationToken)
    {
        if (_db.GiftCardMovements.Local.Any(m => m.EventId == eventId) ||
            await _db.GiftCardMovements.AnyAsync(m => m.EventId == eventId, cancellationToken))
            return false;

        var code = g.Code.Trim().ToUpperInvariant();
        var card = _db.GiftCards.Local.FirstOrDefault(c => c.Code == code)
                   ?? await _db.GiftCards.FirstOrDefaultAsync(c => c.Code == code, cancellationToken);
        var at = DateTime.SpecifyKind(g.AtUtc, DateTimeKind.Utc);
        if (card is null)
        {
            card = new GiftCard
            {
                Code = code,
                Kind = Enum.TryParse<GiftCardKind>(g.Kind, out var kind) ? kind : GiftCardKind.GiftCard,
                IssuedUtc = at
            };
            _db.GiftCards.Add(card);
        }

        // Another store's movement is applied even if it takes the card below zero (two stores spent it while
        // offline): the balance then shows what's really owed, and the card can't be spent again here.
        card.Balance += g.Amount;
        if (g.Cancelled)
            card.IsActive = false;
        if (card.LastUsedUtc is null || at > card.LastUsedUtc)
            card.LastUsedUtc = at;
        card.Movements.Add(new GiftCardMovement
        {
            EventId = eventId,
            Amount = g.Amount,
            SaleId = g.SaleId,
            InvoiceNumber = g.InvoiceNumber,
            AtUtc = at,
            Note = g.Note.Length > 200 ? g.Note[..200] : g.Note,
            Where = where.Length > 100 ? where[..100] : where
        });
        return true;
    }

    private bool IsThisStore(string? storeCode) =>
        _terminal is not null && string.Equals(storeCode?.Trim(), _terminal.StoreId, StringComparison.OrdinalIgnoreCase);

    /// <summary>A website order for this store arrives once; for another store it's ignored.</summary>
    /// <summary>An order from a table's QR code at this store: kept until the QR till prints it and adds it to the table.</summary>
    private async Task<bool> ApplyTableOrderAsync(TableOrderPlacedV1 o, CancellationToken cancellationToken)
    {
        if (!IsThisStore(o.StoreCode) || o.OrderId == Guid.Empty || o.Lines is not { Count: > 0 } || string.IsNullOrWhiteSpace(o.Table))
            return false;
        if (_db.QrTableOrders.Local.Any(q => q.Id == o.OrderId) || await _db.QrTableOrders.AnyAsync(q => q.Id == o.OrderId, cancellationToken))
            return false;
        _db.QrTableOrders.Add(new QrTableOrder
        {
            Id = o.OrderId,
            Table = Cut(o.Table, 60)!,
            Number = Math.Max(0, o.Number),
            CustomerName = Cut(o.CustomerName, 60),
            Note = Cut(o.Note, 200),
            LinesJson = NepPOS.Application.Hospitality.QrMenuBuilder.WriteLines(o.Lines),
            Total = o.Total,
            PlacedUtc = DateTime.SpecifyKind(o.PlacedUtc, DateTimeKind.Utc)
        });
        return true;
    }

    private async Task<bool> ApplyOrderPlacedAsync(WebOrderPlacedV1 o, CancellationToken cancellationToken)
    {
        if (!IsThisStore(o.StoreCode) || o.OrderId == Guid.Empty || o.Lines is not { Count: > 0 })
            return false;
        if (_db.WebOrders.Local.Any(w => w.Id == o.OrderId) || await _db.WebOrders.AnyAsync(w => w.Id == o.OrderId, cancellationToken))
            return false;

        var order = new WebOrder
        {
            Id = o.OrderId,
            Reference = Cut(o.Reference, 50) ?? o.OrderId.ToString("N")[..8],
            CustomerName = Cut(o.CustomerName, 200) ?? "Website customer",
            Phone = Cut(o.Phone, 50),
            Email = Cut(o.Email, 200),
            CustomerId = o.CustomerId,
            Fulfilment = string.Equals(o.Fulfilment, Fulfilment.Delivery, StringComparison.OrdinalIgnoreCase) ? Fulfilment.Delivery : Fulfilment.Pickup,
            Address = Cut(o.Address, 500),
            Note = Cut(o.Note, 1000),
            PlacedUtc = DateTime.SpecifyKind(o.PlacedUtc, DateTimeKind.Utc),
            WantedUtc = o.WantedUtc is { } w ? DateTime.SpecifyKind(w, DateTimeKind.Utc) : null,
            Total = o.Total,
            Prepaid = Math.Max(0, o.Prepaid),
            OnAccount = Math.Max(0, o.OnAccount),
            Status = WebOrderStatus.Placed,
            UpdatedUtc = DateTime.UtcNow
        };
        for (var i = 0; i < o.Lines.Count; i++)
        {
            var line = o.Lines[i];
            order.Lines.Add(new WebOrderLine
            {
                LineNumber = i,
                ProductSyncId = line.ProductId,
                Name = Cut(line.Name, 200) ?? "Item",
                Sku = Cut(line.Sku, 50),
                Quantity = Math.Max(0, line.Quantity),
                UnitPrice = line.UnitPrice
            });
        }
        _db.WebOrders.Add(order);
        return true;
    }

    public async Task<IReadOnlyList<Guid>> OpenOrderIdsAsync(CancellationToken cancellationToken = default) =>
        await _db.WebOrders.AsNoTracking()
            .Where(o => o.Status == WebOrderStatus.Placed || o.Status == WebOrderStatus.Picking || o.Status == WebOrderStatus.Ready)
            .OrderBy(o => o.PlacedUtc)
            .Select(o => o.Id)
            .Take(NepPOS.Contracts.Orders.OrderStatusesRequest.MaxOrders)
            .ToListAsync(cancellationToken);

    public async Task<int> CatchUpOrdersAsync(IReadOnlyList<WebOrderStatusV1> statuses, CancellationToken cancellationToken = default)
    {
        var changed = 0;
        foreach (var status in statuses ?? Array.Empty<WebOrderStatusV1>())
        {
            // Placed → Completed directly (picked and finished elsewhere) is fine: it just isn't open here any more.
            // Delivered only follows Completed, so a delivered order is first marked Completed.
            if (status.Status == WebOrderStatuses.Delivered && await ApplyOrderStatusAsync(status with { Status = WebOrderStatuses.Completed }, cancellationToken))
                changed++;
            if (await ApplyOrderStatusAsync(status, cancellationToken))
                changed++;
        }
        if (changed > 0)
            await _db.SaveChangesAsync(cancellationToken);
        return changed;
    }

    /// <summary>Another register (or the website, for a cancel) moved an order on. A finished order never reopens.</summary>
    private async Task<bool> ApplyOrderStatusAsync(WebOrderStatusV1 s, CancellationToken cancellationToken)
    {
        var order = _db.WebOrders.Local.FirstOrDefault(w => w.Id == s.OrderId)
                    ?? await _db.WebOrders.Include(w => w.Lines).FirstOrDefaultAsync(w => w.Id == s.OrderId, cancellationToken);
        if (order is null || !Enum.TryParse<WebOrderStatus>(s.Status, ignoreCase: true, out var status) || status == order.Status)
            return false;
        // An open order moves on; a sent-out delivery can still become Delivered; nothing else reopens.
        if (!(order.IsOpen || status == WebOrderStatus.Delivered && order.Status == WebOrderStatus.Completed))
            return false;
        if (status == WebOrderStatus.Delivered && order.Status != WebOrderStatus.Completed)
            return false;

        order.Status = status;
        order.UpdatedUtc = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(s.By) && status is WebOrderStatus.Picking or WebOrderStatus.Ready)
            order.PickedBy = Cut(s.By, 200);
        if (status == WebOrderStatus.Cancelled)
            order.CancelReason = Cut(s.Note, 500);
        if (status == WebOrderStatus.Completed)
            (order.FinalTotal, order.RefundDue, order.InvoiceNumber) = (s.FinalTotal, s.RefundDue, s.InvoiceNumber);
        foreach (var picked in s.Picked ?? Array.Empty<WebOrderPickedV1>())
            if (order.Lines.FirstOrDefault(l => l.LineNumber == picked.Line) is { } line)
                line.Picked = Math.Clamp(picked.Quantity, 0, line.Quantity);
        return true;
    }

    /// <summary>Stock on its way to this store: waits here to be counted in.</summary>
    private async Task<bool> ApplyTransferSentAsync(TransferSentV1 t, CancellationToken cancellationToken)
    {
        if (!IsThisStore(t.ToStore) || t.TransferId == Guid.Empty || t.Lines is not { Count: > 0 })
            return false;
        if (_db.StockTransfers.Local.Any(x => x.Id == t.TransferId) || await _db.StockTransfers.AnyAsync(x => x.Id == t.TransferId, cancellationToken))
            return false;

        var transfer = new StockTransfer
        {
            Id = t.TransferId,
            Number = Cut(t.Number, 50) ?? "TR",
            FromStore = Cut(t.FromStore, 50) ?? "?",
            ToStore = Cut(t.ToStore, 50)!,
            Outgoing = false,
            SentUtc = DateTime.SpecifyKind(t.SentUtc, DateTimeKind.Utc),
            SentBy = Cut(t.By, 200),
            Note = Cut(t.Note, 500)
        };
        for (var i = 0; i < t.Lines.Count; i++)
        {
            var line = t.Lines[i];
            transfer.Lines.Add(new StockTransferLine
            {
                LineNumber = i,
                ProductSyncId = line.ProductId,
                ProductName = Cut(line.Name, 200) ?? "Item",
                Barcode = Cut(line.Barcode, 50),
                Sku = Cut(line.Sku, 50),
                Quantity = line.Quantity,
                UnitCost = line.UnitCost
            });
        }
        _db.StockTransfers.Add(transfer);
        return true;
    }

    /// <summary>
    /// The other store counted a transfer in: the sender sees what arrived; another register of the receiving
    /// store just stops showing it as waiting.
    /// </summary>
    private async Task<bool> ApplyTransferReceivedAsync(TransferReceivedV1 r, CancellationToken cancellationToken)
    {
        var transfer = _db.StockTransfers.Local.FirstOrDefault(x => x.Id == r.TransferId)
                       ?? await _db.StockTransfers.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == r.TransferId, cancellationToken);
        if (transfer is null || transfer.Status == StockTransferStatus.Received)
            return false;

        transfer.Status = StockTransferStatus.Received;
        transfer.ReceivedUtc = DateTime.SpecifyKind(r.ReceivedUtc, DateTimeKind.Utc);
        transfer.ReceivedBy = Cut(r.By, 200);
        foreach (var line in transfer.Lines)
            line.Received = r.Lines?.FirstOrDefault(l => l.Line == line.LineNumber)?.Quantity ?? 0m;
        return true;
    }

    private static string? Cut(string? value, int max)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed.Length > max ? trimmed[..max] : trimmed;
    }

    private async Task<Customer?> FindCustomerAsync(Guid id, CancellationToken cancellationToken) =>
        _db.Customers.Local.FirstOrDefault(c => c.Id == id)
        ?? await _db.Customers.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

    private static T Read<T>(SyncEvent e) =>
        e.Payload.Deserialize<T>(SyncJson.Options) ?? throw new JsonException("Empty payload.");
}
