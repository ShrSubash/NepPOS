using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using NepPOS.Application.Abstractions;
using NepPOS.Application.Billing;
using NepPOS.Domain.Entities;
using NepPOS.Infrastructure.Database.Billing;
using Xunit;

namespace NepPOS.Infrastructure.Database.Tests;

/// <summary>Quotes and invoices against a real in-memory database: the customer's account follows every step.</summary>
public class BillingServiceTests : IDisposable
{
    private static readonly RegisterTerminal Terminal = new("STORE-001", "REG-001");
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<NepPosDbContext> _options;
    private readonly Guid _customerId = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 12, 1);

    public BillingServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<NepPosDbContext>().UseSqlite(_connection).Options;
        using var db = new NepPosDbContext(_options);
        db.Database.EnsureCreated();
        db.Customers.Add(new Customer { Id = _customerId, Code = "CUST-10000001", Name = "Ram Shrestha", Company = "Everest Cafe", Email = "ram@example.com", IsAccount = true, TermsDays = 14, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
        db.SaveChanges();
    }

    public void Dispose() => _connection.Dispose();

    private BillingService Service(NepPosDbContext db) => new(db, Terminal);

    private BillingDocument Draft(BillingKind kind) => new()
    {
        Kind = kind,
        CustomerId = _customerId,
        IssueDate = Day,
        DueDate = Day.AddDays(14),
        Lines =
        {
            new BillingLine { Description = "Basmati rice 25kg", Quantity = 4, UnitPrice = 55m, GstRate = 0m },
            new BillingLine { Description = "Delivery", Quantity = 1, UnitPrice = 22m, GstRate = 0.10m }
        }
    };

    [Fact]
    public async Task Invoice_issued_paid_in_two_parts_moves_the_account()
    {
        await using var db = new NepPosDbContext(_options);
        var billing = Service(db);

        var invoice = await billing.SaveAsync(Draft(BillingKind.Invoice));
        Assert.Equal("INV-00001", invoice.Number);
        Assert.Equal(242m, invoice.Total);
        Assert.Equal(2m, invoice.Gst);
        Assert.Equal("Everest Cafe (Ram Shrestha)", invoice.CustomerName);
        Assert.Equal(0m, (await db.Customers.FindAsync(_customerId))!.Balance);   // a draft isn't owed

        invoice = await billing.SendAsync(invoice.Id, "Owner");
        Assert.Equal(BillingStatus.Sent, invoice.Status);
        var charge = await db.CustomerAccountEntries.SingleAsync();
        Assert.Equal(AccountEntryKind.Charge, charge.Kind);
        Assert.Equal(242m, charge.Amount);
        Assert.Equal("INV-00001", charge.Reference);
        Assert.NotNull(charge.DueUtc);
        Assert.Equal(242m, (await db.Customers.FindAsync(_customerId))!.Balance);

        invoice = await billing.RecordPaymentAsync(invoice.Id, 100m, "Bank transfer", Day.AddDays(3), "Owner");
        Assert.Equal(142m, invoice.Outstanding);
        Assert.Equal("Part paid", invoice.StatusText(Day.AddDays(5)));
        Assert.Equal("Overdue", invoice.StatusText(Day.AddDays(20)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => billing.RecordPaymentAsync(invoice.Id, 500m, "Cash", Day, null));

        invoice = await billing.RecordPaymentAsync(invoice.Id, 142m, "Cash", Day.AddDays(4), "Owner");
        Assert.Equal(BillingStatus.Paid, invoice.Status);
        Assert.Equal(0m, (await db.Customers.FindAsync(_customerId))!.Balance);
        Assert.Equal(3, await db.CustomerAccountEntries.CountAsync());
        Assert.Equal(3, await db.OutboxMessages.CountAsync());   // every account line goes to Head Office
    }

    [Fact]
    public async Task Paid_at_the_till_only_marks_the_invoice()
    {
        await using var db = new NepPosDbContext(_options);
        var billing = Service(db);
        var invoice = await billing.SendAsync((await billing.SaveAsync(Draft(BillingKind.Invoice))).Id, null);

        invoice = await billing.RecordPaymentAsync(invoice.Id, 242m, BillingPaymentMethods.PaidAtTill, Day, null);

        Assert.Equal(BillingStatus.Paid, invoice.Status);
        Assert.Equal(1, await db.CustomerAccountEntries.CountAsync());   // only the charge: the till took the payment
    }

    [Fact]
    public async Task Sent_invoices_are_fixed_and_void_puts_the_account_back()
    {
        await using var db = new NepPosDbContext(_options);
        var billing = Service(db);
        var invoice = await billing.SendAsync((await billing.SaveAsync(Draft(BillingKind.Invoice))).Id, null);

        await Assert.ThrowsAsync<InvalidOperationException>(() => billing.SaveAsync(invoice));
        await Assert.ThrowsAsync<InvalidOperationException>(() => billing.DeleteDraftAsync(invoice.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => billing.VoidAsync(invoice.Id, "", null));

        await billing.VoidAsync(invoice.Id, "Wrong customer", "Owner");

        Assert.Equal(BillingStatus.Void, (await billing.GetAsync(invoice.Id))!.Status);
        Assert.Equal(0m, (await db.Customers.FindAsync(_customerId))!.Balance);
    }

    [Fact]
    public async Task Accepted_quote_becomes_a_draft_invoice_due_by_the_customers_terms()
    {
        await using var db = new NepPosDbContext(_options);
        var billing = Service(db);
        var quote = await billing.SaveAsync(Draft(BillingKind.Quote));
        Assert.Equal("QU-00001", quote.Number);
        await billing.SendAsync(quote.Id, null);
        Assert.Equal(0, await db.CustomerAccountEntries.CountAsync());   // quotes never touch the account

        await billing.SetQuoteOutcomeAsync(quote.Id, accepted: true);
        var invoice = await billing.InvoiceQuoteAsync(quote.Id, "Owner");

        Assert.Equal(BillingKind.Invoice, invoice.Kind);
        Assert.Equal(BillingStatus.Draft, invoice.Status);
        Assert.Equal(242m, invoice.Total);
        Assert.Equal(invoice.IssueDate.AddDays(14), invoice.DueDate);
        Assert.Equal(quote.Id, invoice.LinkedId);
        var after = (await billing.GetAsync(quote.Id))!;
        Assert.Equal(BillingStatus.Invoiced, after.Status);
        Assert.Equal(invoice.Id, after.LinkedId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => billing.InvoiceQuoteAsync(quote.Id, null));
    }

    [Fact]
    public async Task Lists_open_and_overdue()
    {
        await using var db = new NepPosDbContext(_options);
        var billing = Service(db);
        var old = Draft(BillingKind.Invoice);
        old.IssueDate = new DateOnly(2020, 1, 1);
        old.DueDate = new DateOnly(2020, 1, 15);
        await billing.SendAsync((await billing.SaveAsync(old)).Id, null);
        await billing.SaveAsync(Draft(BillingKind.Invoice));   // a draft: open, not overdue

        Assert.Equal(2, (await billing.ListAsync(BillingKind.Invoice, BillingFilter.Open)).Count);
        Assert.Single(await billing.ListAsync(BillingKind.Invoice, BillingFilter.Overdue));
        Assert.Empty(await billing.ListAsync(BillingKind.Quote, BillingFilter.All));
        Assert.Single(await billing.ListAsync(BillingKind.Invoice, BillingFilter.All, "INV-00002"));
    }
}
