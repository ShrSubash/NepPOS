using Microsoft.EntityFrameworkCore;
using NepPOS.Application.Abstractions;
using NepPOS.Application.Billing;
using NepPOS.Domain.Entities;
using NepPOS.Infrastructure.Database.Outbox;

namespace NepPOS.Infrastructure.Database.Billing;

/// <inheritdoc cref="IBillingService"/>
public sealed class BillingService : IBillingService
{
    private readonly NepPosDbContext _db;
    private readonly RegisterTerminal _terminal;

    public BillingService(NepPosDbContext db, RegisterTerminal terminal)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _terminal = terminal ?? throw new ArgumentNullException(nameof(terminal));
    }

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    public async Task<IReadOnlyList<BillingDocument>> ListAsync(BillingKind kind, BillingFilter filter, string? search = null,
        CancellationToken cancellationToken = default)
    {
        var query = _db.BillingDocuments.AsNoTracking().Include(d => d.Lines).Where(d => d.Kind == kind);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(d => d.Number.Contains(term) || d.CustomerName.Contains(term) || (d.Reference != null && d.Reference.Contains(term)));
        }
        if (filter != BillingFilter.All)
        {
            // Open: quotes still waiting (or accepted but not invoiced); invoices not paid or void.
            query = kind == BillingKind.Quote
                ? query.Where(d => d.Status == BillingStatus.Draft || d.Status == BillingStatus.Sent || d.Status == BillingStatus.Accepted)
                : query.Where(d => d.Status == BillingStatus.Draft || d.Status == BillingStatus.Sent);
        }

        var documents = await query.OrderByDescending(d => d.Id).Take(500).ToListAsync(cancellationToken);
        if (filter == BillingFilter.Overdue)
            documents = documents.Where(d => d.IsOverdue(Today)).OrderBy(d => d.DueDate).ToList();
        return documents;
    }

    public Task<BillingDocument?> GetAsync(int id, CancellationToken cancellationToken = default) =>
        _db.BillingDocuments.AsNoTracking()
            .Include(d => d.Lines.OrderBy(l => l.SortOrder))
            .Include(d => d.Payments.OrderBy(p => p.PaidOn))
            .FirstOrDefaultAsync(d => d.Id == id, cancellationToken);

    public async Task<BillingDocument> SaveAsync(BillingDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (BillingRules.Problem(document) is { } problem)
            throw new InvalidOperationException(problem);

        var customer = await _db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == document.CustomerId, cancellationToken)
            ?? throw new InvalidOperationException("That customer no longer exists.");

        BillingDocument target;
        if (document.Id == 0)
        {
            var last = await _db.BillingDocuments.Where(d => d.Kind == document.Kind)
                .OrderByDescending(d => d.Id).Select(d => d.Number).FirstOrDefaultAsync(cancellationToken);
            target = new BillingDocument
            {
                Kind = document.Kind,
                Number = BillingRules.NextNumber(document.Kind, last),
                CreatedUtc = DateTime.UtcNow,
                EmployeeName = document.EmployeeName,
                LinkedId = document.LinkedId
            };
            _db.BillingDocuments.Add(target);
        }
        else
        {
            target = await _db.BillingDocuments.Include(d => d.Lines).FirstOrDefaultAsync(d => d.Id == document.Id, cancellationToken)
                ?? throw new InvalidOperationException("That document no longer exists.");
            var editable = target.Status == BillingStatus.Draft || target.Kind == BillingKind.Quote && target.Status == BillingStatus.Sent;
            if (!editable)
                throw new InvalidOperationException(target.Kind == BillingKind.Invoice
                    ? "A sent invoice can't be changed. Void it and make a new one."
                    : "This quote has been answered and can't be changed.");
            _db.BillingLines.RemoveRange(target.Lines);
            target.Lines = new List<BillingLine>();
        }

        target.CustomerId = customer.Id;
        target.CustomerName = Cut(customer.Company is { Length: > 0 } company ? $"{company} ({customer.Name})" : customer.Name, 200)!;
        target.CustomerEmail = Cut(Blank(document.CustomerEmail) ?? Blank(customer.Email), 200);
        target.CustomerAddress = Cut(Blank(document.CustomerAddress) ?? Blank(customer.Address), 300);
        target.CustomerAbn = Cut(Blank(document.CustomerAbn) ?? Blank(customer.Abn), 20);
        target.Reference = Cut(Blank(document.Reference), 100);
        target.IssueDate = document.IssueDate;
        target.DueDate = document.DueDate;
        target.Note = Cut(Blank(document.Note), 2000);

        var order = 0;
        foreach (var line in document.Lines.Where(l => !string.IsNullOrWhiteSpace(l.Description)))
        {
            target.Lines.Add(new BillingLine
            {
                ProductId = line.ProductId,
                Description = Cut(line.Description.Trim(), 300)!,
                Quantity = Math.Round(line.Quantity, 3),
                UnitPrice = Math.Round(line.UnitPrice, 2),
                GstRate = line.GstRate < 0 ? 0 : line.GstRate,
                SortOrder = order++
            });
        }

        await _db.SaveChangesAsync(cancellationToken);
        return (await GetAsync(target.Id, cancellationToken))!;
    }

    public async Task DeleteDraftAsync(int id, CancellationToken cancellationToken = default)
    {
        var document = await _db.BillingDocuments.FirstOrDefaultAsync(d => d.Id == id, cancellationToken);
        if (document == null)
            return;
        if (document.Status != BillingStatus.Draft)
            throw new InvalidOperationException(document.Kind == BillingKind.Invoice
                ? "Only drafts can be deleted. Void a sent invoice instead."
                : "Only drafts can be deleted. Mark a sent quote declined instead.");
        _db.BillingDocuments.Remove(document);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<BillingDocument> SendAsync(int id, string? employeeName, CancellationToken cancellationToken = default)
    {
        var document = await LoadAsync(id, cancellationToken);
        if (document.Status is BillingStatus.Draft)
        {
            document.Status = BillingStatus.Sent;
            if (document.Kind == BillingKind.Invoice)
            {
                // Issued: it's now money the customer owes, on their account like a sale charged to it.
                var customer = await _db.Customers.FirstOrDefaultAsync(c => c.Id == document.CustomerId, cancellationToken)
                    ?? throw new InvalidOperationException("That customer no longer exists.");
                var entry = new CustomerAccountEntry
                {
                    Id = Guid.NewGuid(),
                    CustomerId = customer.Id,
                    Kind = AccountEntryKind.Charge,
                    Amount = document.Total,
                    AtUtc = DateTime.UtcNow,
                    DueUtc = EndOfDayUtc(document.DueDate),
                    Where = $"{_terminal.StoreId} / {_terminal.RegisterId}",
                    Reference = document.Number,
                    Note = Cut($"Invoice {document.Number}{(document.Reference is { } r ? $" (ref {r})" : "")}", 300)
                };
                _db.CustomerAccountEntries.Add(entry);
                customer.Balance += entry.Amount;
                _db.OutboxMessages.Add(OutboxMessage.AccountEntry(entry, _terminal.StoreId, _terminal.RegisterId));
                document.AccountEntryId = entry.Id;
            }
        }
        else if (document.Status != BillingStatus.Sent)
        {
            throw new InvalidOperationException($"This {Word(document)} is {document.Status.ToString().ToLowerInvariant()} and can't be sent.");
        }

        document.SentUtc = DateTime.UtcNow;
        document.EmployeeName ??= employeeName;
        await _db.SaveChangesAsync(cancellationToken);
        return (await GetAsync(id, cancellationToken))!;
    }

    public async Task SetQuoteOutcomeAsync(int id, bool accepted, CancellationToken cancellationToken = default)
    {
        var quote = await LoadAsync(id, cancellationToken);
        if (quote.Kind != BillingKind.Quote)
            throw new InvalidOperationException("Only quotes are accepted or declined.");
        if (quote.Status is not (BillingStatus.Draft or BillingStatus.Sent or BillingStatus.Accepted or BillingStatus.Declined))
            throw new InvalidOperationException("This quote has already been invoiced.");
        quote.Status = accepted ? BillingStatus.Accepted : BillingStatus.Declined;
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<BillingDocument> InvoiceQuoteAsync(int quoteId, string? employeeName, CancellationToken cancellationToken = default)
    {
        var quote = await _db.BillingDocuments.Include(d => d.Lines).FirstOrDefaultAsync(d => d.Id == quoteId, cancellationToken)
            ?? throw new InvalidOperationException("That quote no longer exists.");
        if (quote.Kind != BillingKind.Quote)
            throw new InvalidOperationException("Only quotes are turned into invoices.");
        if (quote.Status is BillingStatus.Invoiced)
            throw new InvalidOperationException("This quote has already been invoiced.");
        if (quote.Status is BillingStatus.Declined)
            throw new InvalidOperationException("This quote was declined. Mark it accepted first if the customer changed their mind.");

        var customer = await _db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == quote.CustomerId, cancellationToken)
            ?? throw new InvalidOperationException("That customer no longer exists.");
        var today = Today;
        var invoice = await SaveAsync(new BillingDocument
        {
            Kind = BillingKind.Invoice,
            CustomerId = quote.CustomerId,
            CustomerEmail = quote.CustomerEmail,
            CustomerAddress = quote.CustomerAddress,
            CustomerAbn = quote.CustomerAbn,
            Reference = quote.Reference ?? quote.Number,
            IssueDate = today,
            DueDate = BillingRules.InvoiceDue(today, customer.TermsDays),
            Note = quote.Note,
            EmployeeName = employeeName,
            LinkedId = quote.Id,
            Lines = quote.Lines.OrderBy(l => l.SortOrder).Select(l => new BillingLine
            {
                ProductId = l.ProductId, Description = l.Description, Quantity = l.Quantity, UnitPrice = l.UnitPrice, GstRate = l.GstRate
            }).ToList()
        }, cancellationToken);

        quote.Status = BillingStatus.Invoiced;
        quote.LinkedId = invoice.Id;
        await _db.SaveChangesAsync(cancellationToken);
        return invoice;
    }

    public async Task<BillingDocument> RecordPaymentAsync(int id, decimal amount, string method, DateOnly paidOn, string? employeeName,
        CancellationToken cancellationToken = default)
    {
        var invoice = await LoadAsync(id, cancellationToken);
        if (invoice.Kind != BillingKind.Invoice || invoice.Status != BillingStatus.Sent)
            throw new InvalidOperationException(invoice.Status == BillingStatus.Draft
                ? "Send the invoice first: a draft isn't owed yet."
                : "Payments are recorded on sent invoices that aren't paid yet.");

        amount = Math.Round(amount, 2);
        var outstanding = invoice.Outstanding;
        if (amount <= 0)
            throw new InvalidOperationException("Enter the amount paid.");
        if (amount > outstanding)
            throw new InvalidOperationException($"That's more than is owing ({outstanding:C}). Record {outstanding:C}, and put the rest on their account as a credit.");
        method = string.IsNullOrWhiteSpace(method) ? "Bank transfer" : method.Trim();

        var payment = new BillingPayment
        {
            DocumentId = invoice.Id,
            PaidOn = paidOn,
            Amount = amount,
            Method = Cut(method, 50)!,
            EmployeeName = Cut(employeeName, 200),
            CreatedUtc = DateTime.UtcNow
        };

        // Paid at the till: the till's "Payment on account" already took it off the account.
        if (method != BillingPaymentMethods.PaidAtTill)
        {
            var customer = await _db.Customers.FirstOrDefaultAsync(c => c.Id == invoice.CustomerId, cancellationToken)
                ?? throw new InvalidOperationException("That customer no longer exists.");
            var entry = new CustomerAccountEntry
            {
                Id = Guid.NewGuid(),
                CustomerId = customer.Id,
                Kind = AccountEntryKind.Payment,
                Amount = -amount,
                AtUtc = DateTime.UtcNow,
                Where = $"{_terminal.StoreId} / {_terminal.RegisterId}",
                Reference = invoice.Number,
                Note = Cut($"{method} for invoice {invoice.Number}", 300)
            };
            _db.CustomerAccountEntries.Add(entry);
            customer.Balance += entry.Amount;
            _db.OutboxMessages.Add(OutboxMessage.AccountEntry(entry, _terminal.StoreId, _terminal.RegisterId));
            payment.AccountEntryId = entry.Id;
        }

        _db.BillingPayments.Add(payment);
        invoice.AmountPaid += amount;
        if (invoice.Total - invoice.AmountPaid <= 0)
            invoice.Status = BillingStatus.Paid;
        await _db.SaveChangesAsync(cancellationToken);
        return (await GetAsync(id, cancellationToken))!;
    }

    public async Task VoidAsync(int id, string reason, string? employeeName, CancellationToken cancellationToken = default)
    {
        reason = (reason ?? "").Trim();
        if (reason.Length == 0)
            throw new InvalidOperationException("Say why the invoice is void.");
        var invoice = await LoadAsync(id, cancellationToken);
        if (invoice.Kind != BillingKind.Invoice || invoice.Status != BillingStatus.Sent)
            throw new InvalidOperationException(invoice.Status == BillingStatus.Draft
                ? "A draft isn't owed: delete it instead."
                : "Only sent invoices can be voided.");
        if (invoice.AmountPaid > 0)
            throw new InvalidOperationException("Money has been paid on this invoice. Give a refund or credit on their account instead.");

        // Undo the charge: a credit for the same amount on their account.
        var customer = await _db.Customers.FirstOrDefaultAsync(c => c.Id == invoice.CustomerId, cancellationToken)
            ?? throw new InvalidOperationException("That customer no longer exists.");
        var entry = new CustomerAccountEntry
        {
            Id = Guid.NewGuid(),
            CustomerId = customer.Id,
            Kind = AccountEntryKind.Credit,
            Amount = -invoice.Total,
            AtUtc = DateTime.UtcNow,
            Where = $"{_terminal.StoreId} / {_terminal.RegisterId}",
            Reference = invoice.Number,
            Note = Cut($"Invoice {invoice.Number} void: {reason}{(string.IsNullOrWhiteSpace(employeeName) ? "" : $" ({employeeName.Trim()})")}", 300)
        };
        _db.CustomerAccountEntries.Add(entry);
        customer.Balance += entry.Amount;
        _db.OutboxMessages.Add(OutboxMessage.AccountEntry(entry, _terminal.StoreId, _terminal.RegisterId));

        invoice.Status = BillingStatus.Void;
        invoice.VoidReason = Cut(reason, 300);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task MarkRemindedAsync(int id, CancellationToken cancellationToken = default)
    {
        var invoice = await LoadAsync(id, cancellationToken);
        invoice.LastReminderUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task<BillingDocument> LoadAsync(int id, CancellationToken cancellationToken) =>
        await _db.BillingDocuments.Include(d => d.Lines).FirstOrDefaultAsync(d => d.Id == id, cancellationToken)
        ?? throw new InvalidOperationException("That document no longer exists.");

    /// <summary>Due on a day = by the end of that day here.</summary>
    private static DateTime EndOfDayUtc(DateOnly day) =>
        DateTime.SpecifyKind(day.ToDateTime(new TimeOnly(23, 59)), DateTimeKind.Local).ToUniversalTime();

    private static string Word(BillingDocument document) => document.Kind == BillingKind.Quote ? "quote" : "invoice";

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Cut(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}
