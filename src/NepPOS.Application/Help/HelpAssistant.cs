using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using NepPOS.Application.Editions;

namespace NepPOS.Application.Help;

/// <summary>
/// One help topic from the NepPOS user guide: the steps to do one thing. <see cref="Href"/> is the Manage page it
/// happens on (a manager can open it from the answer). <see cref="Edition"/>: "notlite" or "hospitality" when the
/// topic is only for those editions; empty = every till.
/// </summary>
public sealed record HelpTopic(string Id, string Title, IReadOnlyList<string> Keywords, IReadOnlyList<string> Steps,
    string? Note = null, string? Href = null, string? Edition = null, string Who = "cashier")
{
    public bool NeedsManager => string.Equals(Who, "manager", StringComparison.OrdinalIgnoreCase);
}

/// <summary>The best topic for a question (null when nothing fits), and others that might be what they meant.</summary>
public sealed record HelpAnswer(HelpTopic? Best, IReadOnlyList<HelpTopic> Related);

/// <summary>
/// Help that works on the till with no internet and no outside service: the user guide's topics are built into
/// NepPOS, and a question is matched to them by its words (titles count most, then keywords, then the steps).
/// </summary>
public static class HelpAssistant
{
    private static readonly Lazy<IReadOnlyList<HelpTopic>> Library = new(Load);

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "i", "me", "my", "we", "our", "you", "your", "it", "is", "are", "am", "be", "do", "does", "did",
        "how", "what", "where", "when", "why", "which", "who", "can", "could", "should", "would", "will", "to", "of",
        "in", "on", "at", "for", "with", "from", "and", "or", "this", "that", "there", "please", "want", "need", "help",
        "neppos", "pos", "till", "way", "get", "make", "use", "using", "about", "if", "not", "dont", "cant", "into"
    };

    // Words people use for the same thing.
    private static readonly Dictionary<string, string> Synonyms = new(StringComparer.OrdinalIgnoreCase)
    {
        ["client"] = "customer", ["member"] = "customer", ["buyer"] = "customer", ["shopper"] = "customer",
        ["employee"] = "staff", ["worker"] = "staff", ["cashier"] = "staff", ["user"] = "staff",
        ["item"] = "product", ["goods"] = "product", ["stock"] = "stock", ["inventory"] = "stock",
        ["refund"] = "return", ["exchange"] = "return", ["cancel"] = "void",
        ["delete"] = "remove", ["erase"] = "remove", ["create"] = "add", ["new"] = "add", ["register"] = "add",
        ["eftpos"] = "card", ["tap"] = "card", ["voucher"] = "gift",
        ["reprint"] = "receipt", ["docket"] = "docket", ["ticket"] = "docket",
        ["laybuy"] = "layby", ["birthdate"] = "birthday", ["dob"] = "birthday"
    };

    public static IReadOnlyList<HelpTopic> Topics => Library.Value;

    /// <summary>Topics this till's edition has, in guide order.</summary>
    public static IReadOnlyList<HelpTopic> TopicsFor(Edition edition) => Topics.Where(t => Applies(t, edition)).ToList();

    public static bool Applies(HelpTopic topic, Edition edition) => (topic.Edition ?? "").ToLowerInvariant() switch
    {
        "hospitality" => EditionRules.HasHospitality(edition),
        "notlite" => edition != Edition.Lite,
        "retail" => edition == Edition.Retail,
        _ => true
    };

    /// <summary>The best matching topic for a question, and up to <paramref name="related"/> others.</summary>
    public static HelpAnswer Ask(string? question, Edition edition, int related = 3) =>
        Ask(question, TopicsFor(edition), related);

    public static HelpAnswer Ask(string? question, IReadOnlyList<HelpTopic> topics, int related = 3)
    {
        ArgumentNullException.ThrowIfNull(topics);
        var text = Normalise(question);
        var words = Words(text).Distinct().ToList();
        if (words.Count == 0 || topics.Count == 0)
            return new HelpAnswer(null, Array.Empty<HelpTopic>());

        var indexed = topics.Select(Index).ToList();
        // A word in every topic ("customer") says little; a rare one ("layby") says a lot.
        var weight = words.ToDictionary(w => w, w =>
        {
            var inTopics = indexed.Count(t => t.All.Contains(w));
            return inTopics == 0 ? 0 : Math.Log(1 + (double)indexed.Count / inTopics);
        });

        var scored = indexed
            .Select(t => (t.Topic, Score: Score(t, text, words, weight)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ToList();
        if (scored.Count == 0 || scored[0].Score < MinimumScore)
            return new HelpAnswer(null, scored.Take(related).Select(x => x.Topic).ToList());

        var best = scored[0];
        // Related: close runners-up only, so the suggestions stay on the subject.
        var others = scored.Skip(1).Where(x => x.Score >= Math.Max(MinimumScore, best.Score / 3)).Take(related).Select(x => x.Topic).ToList();
        return new HelpAnswer(best.Topic, others);
    }

    private const double MinimumScore = 4;

    private sealed record Indexed(HelpTopic Topic, List<string> Title, HashSet<string> Keywords, HashSet<string> Body, HashSet<string> All);

    private static Indexed Index(HelpTopic topic)
    {
        var title = Words(Normalise(topic.Title)).Distinct().ToList();
        var keywords = topic.Keywords.SelectMany(k => Words(Normalise(k))).ToHashSet();
        var body = Words(Normalise(string.Join(" ", topic.Steps) + " " + topic.Note)).ToHashSet();
        return new Indexed(topic, title, keywords, body, title.Concat(keywords).Concat(body).ToHashSet());
    }

    private static double Score(Indexed topic, string question, IReadOnlyList<string> words, IReadOnlyDictionary<string, double> weight)
    {
        var score = 0.0;
        foreach (var w in words)
        {
            var points = (topic.Title.Contains(w) ? 3 : 0) + (topic.Keywords.Contains(w) ? 2 : topic.Body.Contains(w) ? 1 : 0);
            score += points * weight[w];
        }
        // The question covers most of the title: a closer fit than a longer title with the same words.
        if (topic.Title.Count > 0)
            score += 2.0 * topic.Title.Count(words.Contains) / topic.Title.Count;
        // A whole keyword phrase in the question ("end of day", "wrong item") is a strong sign.
        foreach (var phrase in topic.Topic.Keywords.Select(Normalise).Where(p => p.Contains(' ')))
            if ((" " + question + " ").Contains(" " + phrase + " ", StringComparison.Ordinal))
                score += 4;
        return score;
    }

    /// <summary>Lower case, "lay-by"/"lay by" → "layby", punctuation to spaces.</summary>
    private static string Normalise(string? text)
    {
        var t = (text ?? "").ToLowerInvariant();
        t = Regex.Replace(t, @"lay[\s-]?bys?\b", "layby");
        t = Regex.Replace(t, @"\b(\d+)\s*\+", "$1");
        t = Regex.Replace(t, @"[^a-z0-9\s]", " ");
        return Regex.Replace(t, @"\s+", " ").Trim();
    }

    private static List<string> Words(string normalised) =>
        normalised.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !StopWords.Contains(w))
            .Select(w => Synonyms.TryGetValue(w, out var s) ? s : w)
            .Select(Stem)
            .Where(w => !StopWords.Contains(w))
            .Select(w => Synonyms.TryGetValue(w, out var s) ? s : w)
            .Where(w => w.Length > 1 || char.IsDigit(w[0]))
            .ToList();

    /// <summary>Plural and verb endings off, so "customers", "adding" and "added" match "customer" and "add".</summary>
    private static string Stem(string w)
    {
        if (w.Length > 5 && w.EndsWith("ing")) w = w[..^3];
        else if (w.Length > 4 && w.EndsWith("ed")) w = w[..^2];
        else if (w.Length > 4 && w.EndsWith("ies")) w = w[..^3] + "y";
        else if (w.Length > 3 && w.EndsWith('s') && !w.EndsWith("ss")) w = w[..^1];
        // "added" → "add", "printing" → "print"; a doubled last letter is the same word.
        if (w.Length > 3 && w[^1] == w[^2] && w[^1] is 'd' or 't' or 'p' or 'g' or 'n') w = w[..^1];
        return w;
    }

    private static IReadOnlyList<HelpTopic> Load()
    {
        var assembly = typeof(HelpAssistant).Assembly;
        var name = assembly.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("help-topics.json", StringComparison.OrdinalIgnoreCase));
        if (name is null)
            return Array.Empty<HelpTopic>();
        using var stream = assembly.GetManifestResourceStream(name)!;
        return JsonSerializer.Deserialize<List<HelpTopic>>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? new List<HelpTopic>();
    }
}
