using System.Text;
using System.Text.RegularExpressions;
using NepPOS.Contracts.Support;

namespace NepPOS.Application.Support;

/// <summary>What the person types when they report a problem (❓ Help → Report a problem).</summary>
public sealed record SupportReport(string Subject, string Message, string Category, string? ContactName, string? ContactPhone);

/// <summary>
/// Problems reported from the till go to NepPOS support through Head Office (the Portal shows them on the business's
/// page), and support's answers come back here.
/// </summary>
public interface ISupportService
{
    /// <summary>Saves the report in the outbox: it's sent with the next sync, or when the internet is back.</summary>
    Task<Guid> ReportAsync(SupportReport report, string details, CancellationToken cancellationToken = default);

    /// <summary>This store's tickets and their answers. Null when Head Office can't be reached (or isn't set up).</summary>
    Task<IReadOnlyList<SupportTicketRow>?> MyTicketsAsync(CancellationToken cancellationToken = default);

    /// <summary>Adds more to a ticket. Needs the internet; throws with a message a person can act on.</summary>
    Task ReplyAsync(Guid ticketId, string text, string? author, CancellationToken cancellationToken = default);
}

public static class SupportRules
{
    /// <summary>Why the report can't be sent yet, or null.</summary>
    public static string? Problem(SupportReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (string.IsNullOrWhiteSpace(report.Subject))
            return "Say in a few words what's wrong.";
        if (string.IsNullOrWhiteSpace(report.Message) || report.Message.Trim().Length < 10)
            return "Tell us a bit more: what you did, and what happened.";
        return null;
    }

    /// <summary>
    /// The details support needs, written by the till (not the person): where, which version and edition, who, and
    /// the latest warnings and errors from the log, with anything that looks like a card number taken out.
    /// </summary>
    public static string Details(string storeCode, string registerCode, string version, string edition, string? employee,
        string? role, DateTime nowLocal, IEnumerable<string> logLines, int maxProblems = 40)
    {
        var text = new StringBuilder()
            .AppendLine($"Store {storeCode} · Register {registerCode}")
            .AppendLine($"NepPOS {version} · {edition} edition · {Environment.OSVersion}")
            .AppendLine($"Signed in: {employee ?? "nobody"}{(role is null ? "" : $" ({role})")}")
            .AppendLine($"Reported {nowLocal:ddd d MMM yyyy h:mm tt}")
            .AppendLine();
        var problems = RecentProblems(logLines, maxProblems);
        text.AppendLine(problems.Count == 0 ? "No warnings or errors in today's log." : $"Latest {problems.Count} warnings and errors:");
        foreach (var line in problems)
            text.AppendLine(line);
        var result = text.ToString();
        return result.Length <= SupportTicketV1.MaxDetails ? result : result[..SupportTicketV1.MaxDetails];
    }

    /// <summary>The last warnings and errors (with the lines of their exception just under them), newest last.</summary>
    public static IReadOnlyList<string> RecentProblems(IEnumerable<string> logLines, int max = 40)
    {
        var picked = new List<string>();
        var inProblem = false;
        foreach (var raw in logLines)
        {
            var line = raw.TrimEnd();
            if (Regex.IsMatch(line, @"^\d{4}-\d{2}-\d{2} "))
                inProblem = line.Contains("[WRN]") || line.Contains("[ERR]") || line.Contains("[FTL]");
            else if (!inProblem || line.Length == 0)
                continue;
            if (inProblem)
                picked.Add(Clean(line.Length > 300 ? line[..300] : line));
        }
        return picked.Count <= max ? picked : picked.Skip(picked.Count - max).ToList();
    }

    /// <summary>Takes out anything that looks like a card number (13–19 digits, with or without spaces).</summary>
    public static string Clean(string line) => Regex.Replace(line, @"\b(?:\d[ -]?){12,18}\d\b", "[number removed]");
}
