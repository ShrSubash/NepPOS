namespace NepPOS.Application.Sms;

/// <summary>Which SMS company sends the texts (the shop opens its own account with them).</summary>
public enum SmsProvider
{
    None = 0,

    /// <summary>ClickSend (Australia): username + API key from the ClickSend dashboard → API Credentials.</summary>
    ClickSend = 1,

    /// <summary>Sparrow SMS (Nepal): token + an approved sender identity.</summary>
    Sparrow = 2
}

/// <summary>SMS offers (Manage → SMS offers). The key is kept encrypted on this PC, never in a settings file as text.</summary>
public sealed record SmsSettings
{
    public SmsProvider Provider { get; init; }

    /// <summary>ClickSend: the account username. Sparrow: not used.</summary>
    public string Username { get; init; } = "";

    /// <summary>ClickSend: the API key. Sparrow: the token. Secret.</summary>
    public string ApiKey { get; init; } = "";

    /// <summary>
    /// Who the text is from. ClickSend: leave empty to use ClickSend's number, so customers can reply STOP.
    /// Sparrow: the identity Sparrow approved for the shop.
    /// </summary>
    public string From { get; init; } = "";

    /// <summary>The country code for numbers typed without one ("61" Australia, "977" Nepal).</summary>
    public string DialCode { get; init; } = "61";

    public bool IsReady => Provider != SmsProvider.None && ApiKey.Length > 0 && (Provider != SmsProvider.ClickSend || Username.Length > 0)
                           && (Provider != SmsProvider.Sparrow || From.Length > 0);
}

public interface ISmsSettingsStore
{
    SmsSettings Load();
    void Save(SmsSettings settings);
}

/// <summary>What happened to a send: how many went, how many didn't, and why (null when all went).</summary>
public sealed record SmsResult(int Sent, int Failed, string? Problem);

public interface ISmsSender
{
    /// <summary>Sends one text to each number (+61412345678 form). Never throws for a provider problem; says so instead.</summary>
    Task<SmsResult> SendAsync(SmsSettings settings, IReadOnlyList<string> numbers, string text, CancellationToken cancellationToken = default);
}

/// <summary>Numbers and the message itself: kept apart so they're easy to test.</summary>
public static class SmsText
{
    /// <summary>
    /// A customer's phone as +CCNNN…, or null when it isn't a mobile. Australia: 04… mobiles only. Nepal: 97…/98…
    /// (10 digits). Numbers with a + keep their own country.
    /// </summary>
    public static string? Mobile(string? phone, string dialCode)
    {
        if (string.IsNullOrWhiteSpace(phone)) return null;
        var trimmed = phone.Trim();
        var digits = new string(trimmed.Where(char.IsDigit).ToArray());
        if (trimmed.StartsWith('+') || trimmed.StartsWith("00"))
        {
            if (trimmed.StartsWith("00")) digits = digits[2..];
            return digits.Length is >= 8 and <= 15 ? "+" + digits : null;
        }
        return dialCode switch
        {
            "61" when digits.Length == 10 && digits.StartsWith("04") => "+61" + digits[1..],
            "61" when digits.Length == 9 && digits.StartsWith('4') => "+61" + digits,
            "977" when digits.Length == 10 && (digits.StartsWith("98") || digits.StartsWith("97")) => "+977" + digits,
            _ => null
        };
    }

    /// <summary>
    /// The text as sent: the shop's name first (the law in Australia says who it's from), and for ClickSend
    /// "Reply STOP to opt out" at the end.
    /// </summary>
    public static string Compose(string message, string businessName, SmsProvider provider)
    {
        var text = message.Trim();
        var name = businessName.Trim();
        if (name.Length > 0 && !text.StartsWith(name, StringComparison.OrdinalIgnoreCase))
            text = $"{name}: {text}";
        if (provider == SmsProvider.ClickSend && !text.Contains("STOP", StringComparison.Ordinal))
            text += " Reply STOP to opt out";
        return text;
    }

    /// <summary>
    /// How many SMS parts one text costs: 160 letters (153 per part when longer) in plain English; 70 (67) when it has
    /// other characters, such as Nepali.
    /// </summary>
    public static int Parts(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var plain = text.All(c => c < 128);
        var (single, multi) = plain ? (160, 153) : (70, 67);
        return text.Length <= single ? 1 : (int)Math.Ceiling(text.Length / (double)multi);
    }
}
