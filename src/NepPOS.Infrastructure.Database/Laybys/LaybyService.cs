using Microsoft.EntityFrameworkCore;
using NepPOS.Application.Abstractions;
using NepPOS.Application.Laybys;
using NepPOS.Domain.Entities;
using NepPOS.Infrastructure.Database.Outbox;

namespace NepPOS.Infrastructure.Database.Laybys;

/// <summary>
/// Lay-bys on this register. Payments, collection and refunds are written with the sale that took them
/// (see <see cref="LaybyLedger"/>); every change goes in the outbox for the store's other registers.
/// </summary>
public sealed class LaybyService : ILaybyService
{
    private readonly NepPosDbContext _db;
    private readonly RegisterTerminal _terminal;

    public LaybyService(NepPosDbContext db, RegisterTerminal terminal)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _terminal = terminal ?? throw new ArgumentNullException(nameof(terminal));
    }

    public async Task<Layby> CreateAsync(LaybyDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var name = (draft.CustomerName ?? "").Trim();
        if (name.Length == 0)
            throw new InvalidOperationException("Put the customer on the sale first: a lay-by needs a name and phone.");
        if (draft.Lines.Count == 0)
            throw new InvalidOperationException("Put the items on the sale first.");

        var number = LaybyRules.NewNumber();
        while (await _db.Laybys.AnyAsync(l => l.Number == number, cancellationToken))
            number = LaybyRules.NewNumber();

        var now = DateTime.UtcNow;
        var layby = new Layby
        {
            Id = Guid.NewGuid(),
            Number = number,
            CustomerId = draft.CustomerId,
            CustomerName = name.Length > 200 ? name[..200] : name,
            Phone = string.IsNullOrWhiteSpace(draft.Phone) ? null : draft.Phone.Trim(),
            LinesJson = LaybyRules.WriteLines(draft.Lines),
            Total = LaybyRules.Total(draft.Lines),
            DueDate = draft.DueDate,
            Status = LaybyStatus.Open,
            Note = string.IsNullOrWhiteSpace(draft.Note) ? null : draft.Note.Trim(),
            EmployeeName = draft.EmployeeName,
            CreatedUtc = now,
            UpdatedUtc = now
        };
        _db.Laybys.Add(layby);
        _db.OutboxMessages.Add(OutboxMessage.LaybyChanged(layby, Array.Empty<LaybyPayment>(), _terminal.StoreId, _terminal.RegisterId));
        await _db.SaveChangesAsync(cancellationToken);
        return layby;
    }

    public async Task<IReadOnlyList<Layby>> SearchAsync(string? term, bool openOnly, int take = 100, CancellationToken cancellationToken = default)
    {
        var query = _db.Laybys.AsNoTracking();
        if (openOnly)
            query = query.Where(l => l.Status == LaybyStatus.Open);
        var t = (term ?? "").Trim();
        if (t.Length > 0)
        {
            var like = $"%{t}%";
            query = query.Where(l => EF.Functions.Like(l.Number, like) || EF.Functions.Like(l.CustomerName, like) ||
                                     (l.Phone != null && EF.Functions.Like(l.Phone, like)));
        }
        var found = await query.OrderByDescending(l => l.UpdatedUtc).Take(Math.Clamp(take, 1, 500)).ToListAsync(cancellationToken);
        return found.OrderBy(l => l.Status).ThenByDescending(l => l.UpdatedUtc).ToList();
    }

    public async Task<LaybyView?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var layby = await _db.Laybys.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (layby is null)
            return null;
        var payments = await _db.LaybyPayments.AsNoTracking().Where(p => p.LaybyId == id).ToListAsync(cancellationToken);
        return new LaybyView(layby, LaybyRules.ReadLines(layby.LinesJson), payments.OrderByDescending(p => p.AtUtc).ToList());
    }

    public async Task CancelWithoutRefundAsync(Guid id, string? employeeName, CancellationToken cancellationToken = default)
    {
        var layby = await _db.Laybys.FirstOrDefaultAsync(l => l.Id == id, cancellationToken)
            ?? throw new InvalidOperationException("That lay-by isn't on this register.");
        if (layby.Status != LaybyStatus.Open)
            throw new InvalidOperationException($"{layby.Number} is already {layby.Status.ToString().ToLowerInvariant()}.");
        layby.Status = LaybyStatus.Cancelled;
        layby.Note = string.Join(" · ", new[] { layby.Note, $"Cancelled by {employeeName}" }.Where(n => !string.IsNullOrWhiteSpace(n)));
        layby.UpdatedUtc = DateTime.UtcNow;
        var payments = await _db.LaybyPayments.AsNoTracking().Where(p => p.LaybyId == id).ToListAsync(cancellationToken);
        _db.OutboxMessages.Add(OutboxMessage.LaybyChanged(layby, payments, _terminal.StoreId, _terminal.RegisterId));
        await _db.SaveChangesAsync(cancellationToken);
    }
}
