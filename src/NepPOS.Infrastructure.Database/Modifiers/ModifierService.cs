using Microsoft.EntityFrameworkCore;
using NepPOS.Application.Abstractions;
using NepPOS.Application.Modifiers;
using NepPOS.Domain.Entities;
using NepPOS.Infrastructure.Database.Outbox;

namespace NepPOS.Infrastructure.Database.Modifiers;

/// <summary>Modifier groups on this register; each change goes in the outbox for the store's other registers.</summary>
public sealed class ModifierService : IModifierService
{
    private readonly NepPosDbContext _db;
    private readonly RegisterTerminal _terminal;

    public ModifierService(NepPosDbContext db, RegisterTerminal terminal)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _terminal = terminal ?? throw new ArgumentNullException(nameof(terminal));
    }

    public async Task<IReadOnlyList<ModifierSet>> AllAsync(CancellationToken cancellationToken = default) =>
        (await _db.ModifierGroups.AsNoTracking().OrderBy(g => g.SortOrder).ThenBy(g => g.Name).ToListAsync(cancellationToken))
        .Select(ModifierSet.From).ToList();

    public async Task<ModifierSet> SaveAsync(ModifierSet set, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(set);
        var (clean, problem) = ModifierRules.Clean(set);
        if (clean is null)
            throw new InvalidOperationException(problem);

        var id = clean.Id == Guid.Empty ? Guid.NewGuid() : clean.Id;
        clean = clean with { Id = id };
        var group = await _db.ModifierGroups.FirstOrDefaultAsync(g => g.Id == id, cancellationToken);
        if (group is null)
        {
            group = new ModifierGroup { Id = id };
            _db.ModifierGroups.Add(group);
        }
        clean.CopyTo(group);
        group.UpdatedUtc = DateTime.UtcNow;
        _db.OutboxMessages.Add(OutboxMessage.ModifierChanged(clean, group.UpdatedUtc, _terminal.StoreId, _terminal.RegisterId));
        await _db.SaveChangesAsync(cancellationToken);
        return clean;
    }

    public async Task RemoveAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var group = await _db.ModifierGroups.FirstOrDefaultAsync(g => g.Id == id, cancellationToken);
        if (group is null || !group.IsActive)
            return;
        group.IsActive = false;
        group.UpdatedUtc = DateTime.UtcNow;
        _db.OutboxMessages.Add(OutboxMessage.ModifierChanged(ModifierSet.From(group), group.UpdatedUtc, _terminal.StoreId, _terminal.RegisterId));
        await _db.SaveChangesAsync(cancellationToken);
    }
}
