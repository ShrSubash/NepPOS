namespace NepPOS.Contracts.Support;

/// <summary>
/// Version 1 of <c>support.ticket</c>: a problem reported from a register (❓ Help → Report a problem). It travels in
/// the outbox like a sale, so it's sent even if the internet was down when it was written. Head Office keeps it for
/// NepPOS support, who answer in the Portal; the register reads the answers back (GET /api/v1/sync/support).
/// <paramref name="Details"/> is filled in by the register (version, edition, recent errors), never by the user,
/// and never holds card numbers, PINs or passwords.
/// </summary>
public sealed record SupportTicketV1(
    Guid TicketId,
    string Subject,
    string Message,
    string Category,
    string? ContactName,
    string? ContactPhone,
    string Details,
    DateTime CreatedUtc)
{
    public const int Version = 1;
    public const int MaxSubject = 120;
    public const int MaxMessage = 4000;
    public const int MaxDetails = 8000;
}

public static class SupportCategories
{
    public static readonly IReadOnlyList<string> All = new[] { "Something isn't working", "How do I…?", "Printer or hardware", "EFTPOS or payments", "Website or app", "Other" };
}

public static class SupportStatus
{
    public const string Open = "Open";
    public const string Answered = "Answered";
    public const string Closed = "Closed";
}

/// <summary>One message on a ticket: from the shop (register) or from NepPOS support (the Portal).</summary>
public sealed record SupportReplyRow(Guid Id, bool FromSupport, string Author, string Text, DateTime AtUtc);

/// <summary>A ticket as the register and the Portal see it, with its replies, oldest first.</summary>
public sealed record SupportTicketRow(
    Guid Id,
    Guid BusinessId,
    string BusinessName,
    string StoreCode,
    string RegisterCode,
    string Subject,
    string Message,
    string Category,
    string? ContactName,
    string? ContactPhone,
    string Details,
    string Status,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    IReadOnlyList<SupportReplyRow> Replies);

/// <summary>POST a reply: from the register (the shop adding more) or the Portal (support answering).</summary>
public sealed record SupportReplyRequest(string Text, string? Author = null);

/// <summary>POST from the Portal: Open, Answered or Closed.</summary>
public sealed record SupportStatusRequest(string Status);
