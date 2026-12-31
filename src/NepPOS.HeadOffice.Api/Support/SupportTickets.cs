using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NepPOS.Contracts.Support;
using NepPOS.Contracts.Sync;
using NepPOS.HeadOffice.Api.Data;
using NepPOS.HeadOffice.Api.Security;

namespace NepPOS.HeadOffice.Api.Support;

/// <summary>A problem reported from a register (❓ Help → Report a problem), for NepPOS support in the Portal.</summary>
public sealed class SupportTicket
{
    /// <summary>The register's own id for it (in the <c>support.ticket</c> event), so a resent event is the same ticket.</summary>
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid StoreId { get; set; }
    public Guid RegisterId { get; set; }
    public string StoreCode { get; set; } = "";
    public string RegisterCode { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Message { get; set; } = "";
    public string Category { get; set; } = "";
    public string? ContactName { get; set; }
    public string? ContactPhone { get; set; }

    /// <summary>Filled in by the register: version, edition, recent errors.</summary>
    public string Details { get; set; } = "";

    public string Status { get; set; } = SupportStatus.Open;
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>One message on a ticket after the first: the shop adding more, or support answering.</summary>
public sealed class SupportReply
{
    public Guid Id { get; set; }
    public Guid TicketId { get; set; }
    public bool FromSupport { get; set; }
    public string Author { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTime AtUtc { get; set; }
}

/// <summary>
/// Support tickets: made from <c>support.ticket</c> events as they arrive, read and answered by the register and
/// the Portal.
/// </summary>
public static class SupportTickets
{
    private const int MaxReply = 4000;

    /// <summary>Why a <c>support.ticket</c> event can't be kept, or null (also null for every other event).</summary>
    public static string? Check(SyncEvent e, out SupportTicketV1? ticket)
    {
        ticket = null;
        if (e.Type != SyncEventTypes.SupportTicket)
            return null;
        try { ticket = e.Payload.Deserialize<SupportTicketV1>(SyncJson.Options); }
        catch (JsonException ex) { return $"Support ticket can't be read: {ex.Message}"; }
        if (ticket is null || ticket.TicketId == Guid.Empty)
            return "A support ticket needs a ticketId.";
        if (string.IsNullOrWhiteSpace(ticket.Subject) && string.IsNullOrWhiteSpace(ticket.Message))
            return "A support ticket needs a subject or a message.";
        return null;
    }

    /// <summary>Adds the ticket (once: a resent event finds it already there).</summary>
    public static async Task AddAsync(HeadOfficeDbContext db, RegisterIdentity caller, SupportTicketV1 t, CancellationToken ct)
    {
        if (db.SupportTickets.Local.Any(x => x.Id == t.TicketId) || await db.SupportTickets.AnyAsync(x => x.Id == t.TicketId, ct))
            return;
        var created = DateTime.SpecifyKind(t.CreatedUtc, DateTimeKind.Utc);
        db.SupportTickets.Add(new SupportTicket
        {
            Id = t.TicketId,
            TenantId = caller.TenantId,
            StoreId = caller.StoreId,
            RegisterId = caller.RegisterId,
            StoreCode = caller.StoreCode,
            RegisterCode = caller.RegisterCode,
            Subject = Cut(t.Subject, SupportTicketV1.MaxSubject) ?? "(no subject)",
            Message = Cut(t.Message, SupportTicketV1.MaxMessage) ?? "",
            Category = Cut(t.Category, 60) ?? "Other",
            ContactName = Cut(t.ContactName, 100),
            ContactPhone = Cut(t.ContactPhone, 30),
            Details = Cut(t.Details, SupportTicketV1.MaxDetails) ?? "",
            Status = SupportStatus.Open,
            CreatedUtc = created,
            UpdatedUtc = created
        });
    }

    public static void MapSupportEndpoints(this IEndpointRouteBuilder app)
    {
        // The register: its own tickets and their answers, and adding more to one.
        var register = app.MapGroup("/api/v1/sync/support").RequireAuthorization().WithTags("Registers");
        register.MapGet("", async (HttpContext http, HeadOfficeDbContext db, CancellationToken ct) =>
        {
            var caller = RegisterIdentity.From(http.User);
            var since = DateTime.UtcNow.AddDays(-120);
            var tickets = await db.SupportTickets.AsNoTracking()
                .Where(t => t.StoreId == caller.StoreId && t.CreatedUtc >= since)
                .OrderByDescending(t => t.UpdatedUtc).Take(50).ToListAsync(ct);
            return Results.Ok(await RowsAsync(db, tickets, ct));
        });
        register.MapPost("/{id:guid}/reply", async (Guid id, SupportReplyRequest request, HttpContext http, HeadOfficeDbContext db, CancellationToken ct) =>
        {
            var caller = RegisterIdentity.From(http.User);
            var ticket = await db.SupportTickets.FirstOrDefaultAsync(t => t.Id == id && t.StoreId == caller.StoreId, ct);
            if (ticket is null)
                return Results.NotFound();
            return await ReplyAsync(db, ticket, request, fromSupport: false, author: request.Author ?? $"{caller.StoreCode} / {caller.RegisterCode}", ct);
        });

        // The Portal: every ticket, one business's tickets, answering and closing.
        var admin = app.MapGroup("/api/v1/admin/support").AddEndpointFilter<AdminKeyFilter>().WithTags("Portal");
        admin.MapGet("", async (string? status, Guid? tenantId, HeadOfficeDbContext db, CancellationToken ct) =>
        {
            var query = db.SupportTickets.AsNoTracking();
            if (tenantId is { } tenant)
                query = query.Where(t => t.TenantId == tenant);
            if (string.Equals(status, "open", StringComparison.OrdinalIgnoreCase))
                query = query.Where(t => t.Status != SupportStatus.Closed);
            var tickets = await query.OrderByDescending(t => t.UpdatedUtc).Take(200).ToListAsync(ct);
            return Results.Ok(await RowsAsync(db, tickets, ct));
        });
        admin.MapPost("/{id:guid}/reply", async (Guid id, SupportReplyRequest request, HttpContext http, HeadOfficeDbContext db, CancellationToken ct) =>
        {
            var ticket = await db.SupportTickets.FirstOrDefaultAsync(t => t.Id == id, ct);
            if (ticket is null)
                return Results.NotFound();
            var author = request.Author is { Length: > 0 } a ? a : "NepPOS support";
            var result = await ReplyAsync(db, ticket, request, fromSupport: true, author, ct, http);
            return result;
        });
        admin.MapPost("/{id:guid}/status", async (Guid id, SupportStatusRequest request, HttpContext http, HeadOfficeDbContext db, CancellationToken ct) =>
        {
            var status = new[] { SupportStatus.Open, SupportStatus.Answered, SupportStatus.Closed }
                .FirstOrDefault(s => string.Equals(s, request.Status, StringComparison.OrdinalIgnoreCase));
            if (status is null)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = new[] { "Open, Answered or Closed." } });
            var ticket = await db.SupportTickets.FirstOrDefaultAsync(t => t.Id == id, ct);
            if (ticket is null)
                return Results.NotFound();
            ticket.Status = status;
            ticket.UpdatedUtc = DateTime.UtcNow;
            Audit.Add(db, http, "support.status", ticket.TenantId, $"Ticket \"{ticket.Subject}\" ({ticket.StoreCode} / {ticket.RegisterCode}) marked {status}");
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    private static async Task<IResult> ReplyAsync(HeadOfficeDbContext db, SupportTicket ticket, SupportReplyRequest request, bool fromSupport,
        string author, CancellationToken ct, HttpContext? http = null)
    {
        var text = (request.Text ?? "").Trim();
        if (text.Length == 0)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["text"] = new[] { "Type a reply." } });
        var now = DateTime.UtcNow;
        db.SupportReplies.Add(new SupportReply
        {
            Id = Guid.NewGuid(), TicketId = ticket.Id, FromSupport = fromSupport,
            Author = Cut(author, 100) ?? "", Text = Cut(text, MaxReply)!, AtUtc = now
        });
        // Support answering marks it Answered; the shop adding more opens it again.
        ticket.Status = fromSupport ? SupportStatus.Answered : SupportStatus.Open;
        ticket.UpdatedUtc = now;
        if (fromSupport && http is not null)
            Audit.Add(db, http, "support.replied", ticket.TenantId, $"Replied to \"{ticket.Subject}\" ({ticket.StoreCode} / {ticket.RegisterCode})");
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<List<SupportTicketRow>> RowsAsync(HeadOfficeDbContext db, List<SupportTicket> tickets, CancellationToken ct)
    {
        var ids = tickets.Select(t => t.Id).ToList();
        var tenantIds = tickets.Select(t => t.TenantId).Distinct().ToList();
        var names = await db.Tenants.AsNoTracking().Where(t => tenantIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var replies = (await db.SupportReplies.AsNoTracking().Where(r => ids.Contains(r.TicketId)).ToListAsync(ct))
            .GroupBy(r => r.TicketId).ToDictionary(g => g.Key, g => g.OrderBy(r => r.AtUtc).ToList());
        return tickets.Select(t => new SupportTicketRow(t.Id, t.TenantId, names.GetValueOrDefault(t.TenantId, ""), t.StoreCode, t.RegisterCode,
                t.Subject, t.Message, t.Category, t.ContactName, t.ContactPhone, t.Details, t.Status,
                DateTime.SpecifyKind(t.CreatedUtc, DateTimeKind.Utc), DateTime.SpecifyKind(t.UpdatedUtc, DateTimeKind.Utc),
                (replies.GetValueOrDefault(t.Id) ?? new List<SupportReply>())
                    .Select(r => new SupportReplyRow(r.Id, r.FromSupport, r.Author, r.Text, DateTime.SpecifyKind(r.AtUtc, DateTimeKind.Utc))).ToList()))
            .ToList();
    }

    private static string? Cut(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var v = value.Trim();
        return v.Length <= max ? v : v[..max];
    }
}
