using NepPOS.Application.Abstractions;
using NepPOS.Application.Support;
using NepPOS.Application.Sync;
using NepPOS.Contracts.Support;
using NepPOS.Infrastructure.Database.Outbox;

namespace NepPOS.Infrastructure.Database.Support;

/// <summary>Problem reports go in the outbox (sent like sales); answers are read from Head Office when asked.</summary>
public sealed class SupportService : ISupportService
{
    private readonly NepPosDbContext _db;
    private readonly RegisterTerminal _terminal;
    private readonly IHeadOfficeClient _client;
    private readonly IHeadOfficeConnectionStore _connections;

    public SupportService(NepPosDbContext db, RegisterTerminal terminal, IHeadOfficeClient client, IHeadOfficeConnectionStore connections)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _terminal = terminal ?? throw new ArgumentNullException(nameof(terminal));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
    }

    public async Task<Guid> ReportAsync(SupportReport report, string details, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (SupportRules.Problem(report) is { } problem)
            throw new InvalidOperationException(problem);

        var payload = new SupportTicketV1(Guid.NewGuid(), Cut(report.Subject, SupportTicketV1.MaxSubject), Cut(report.Message, SupportTicketV1.MaxMessage),
            Cut(report.Category, 60), Blank(report.ContactName), Blank(report.ContactPhone), Cut(details, SupportTicketV1.MaxDetails), DateTime.UtcNow);
        _db.OutboxMessages.Add(OutboxMessage.SupportTicket(payload, _terminal.StoreId, _terminal.RegisterId));
        await _db.SaveChangesAsync(cancellationToken);
        return payload.TicketId;
    }

    public async Task<IReadOnlyList<SupportTicketRow>?> MyTicketsAsync(CancellationToken cancellationToken = default)
    {
        if (_connections.Load() is not { } connection)
            return null;
        try { return await _client.GetSupportTicketsAsync(connection, cancellationToken); }
        catch (HeadOfficeException) { return null; }
    }

    public async Task ReplyAsync(Guid ticketId, string text, string? author, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException("Type your message first.");
        var connection = _connections.Load()
            ?? throw new InvalidOperationException("This till isn't connected to Head Office (Manage → Head Office).");
        try { await _client.ReplyToSupportAsync(connection, ticketId, text.Trim(), author, cancellationToken); }
        catch (HeadOfficeException ex) { throw new InvalidOperationException(ex.Message, ex); }
    }

    private static string Cut(string? value, int max)
    {
        var v = (value ?? "").Trim();
        return v.Length <= max ? v : v[..max];
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : Cut(value, 100);
}
