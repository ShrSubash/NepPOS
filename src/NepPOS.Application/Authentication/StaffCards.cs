using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using NepPOS.Application.Hardware;

namespace NepPOS.Application.Authentication;

/// <summary>
/// Staff cards: a barcode a person scans to sign in, or a manager scans to approve something for a cashier. The code is
/// "EMP" and 10 random digits; the till keeps only its hash, so a code can't be read back, only checked. A lost card is
/// replaced with a new code, and the old one stops working.
/// </summary>
public static partial class StaffCards
{
    public const string Prefix = "EMP";

    /// <summary>A new, unguessable card code (10 random digits: 10 billion possibilities).</summary>
    public static string NewCode()
    {
        var digits = new StringBuilder(Prefix, 13);
        for (var i = 0; i < 10; i++)
            digits.Append((char)('0' + RandomNumberGenerator.GetInt32(10)));
        return digits.ToString();
    }

    /// <summary>"emp 0123456789" scanned or typed → "EMP0123456789", or null when it isn't a staff card.</summary>
    public static string? Normalise(string? code)
    {
        var text = (code ?? "").Replace(" ", "", StringComparison.Ordinal).Trim().ToUpperInvariant();
        return Pattern().IsMatch(text) ? text : null;
    }

    public static bool Looks(string? code) => Normalise(code) is not null;

    /// <summary>What the till stores: SHA-256 of the code, hex. Null when it isn't a staff card.</summary>
    public static string? Hash(string? code) =>
        Normalise(code) is { } normal ? Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(normal))) : null;

    /// <summary>The card as a receipt-printer slip: business, name, role and the barcode to scan.</summary>
    public static ReceiptDocument Slip(string code, string fullName, string role, string businessName, int lineWidth)
    {
        var dashes = new string('-', Math.Max(16, lineWidth));
        return new ReceiptDocument(lineWidth, new[]
        {
            new ReceiptLine(string.IsNullOrWhiteSpace(businessName) ? "NepPOS" : businessName, ReceiptAlign.Center, Bold: true),
            new ReceiptLine("STAFF CARD", ReceiptAlign.Center, Bold: true, Large: true),
            new ReceiptLine(dashes, ReceiptAlign.Center),
            new ReceiptLine(fullName, ReceiptAlign.Center, Bold: true, Large: true),
            new ReceiptLine(role, ReceiptAlign.Center),
            new ReceiptLine("", ReceiptAlign.Center),
            new ReceiptLine(code, ReceiptAlign.Center, Barcode: true),
            new ReceiptLine("", ReceiptAlign.Center),
            new ReceiptLine("Scan at sign-in. Keep it safe:", ReceiptAlign.Center),
            new ReceiptLine("it works like your PIN.", ReceiptAlign.Center),
            new ReceiptLine("Lost? A manager issues a new one", ReceiptAlign.Center),
            new ReceiptLine("and this one stops working.", ReceiptAlign.Center),
            new ReceiptLine(dashes, ReceiptAlign.Center)
        });
    }

    [GeneratedRegex(@"^EMP\d{10}$")]
    private static partial Regex Pattern();
}
