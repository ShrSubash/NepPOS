using System.Text.Json;
using System.Text.RegularExpressions;
using NepPOS.Application.Abstractions;

namespace NepPOS.Presentation.Register.Services;

/// <summary>
/// Which store and register this PC is (e.g. STORE-001 / REG-002), in %LOCALAPPDATA%\NepPOS\terminal.json.
/// Set on Manage → Head Office before connecting; read once at start-up. STORE-001 / REG-001 until set.
/// </summary>
public static class TerminalIdentityFile
{
    public const string DefaultStore = "STORE-001";
    public const string DefaultRegister = "REG-001";

    private static readonly Regex CodePattern = new("^[A-Z0-9][A-Z0-9-]{0,19}$", RegexOptions.Compiled);

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NepPOS", "terminal.json");

    private sealed record Saved(string StoreId, string RegisterId);

    public static RegisterTerminal Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<Saved>(File.ReadAllText(FilePath)) is { } saved
                && IsValid(saved.StoreId) && IsValid(saved.RegisterId))
                return new RegisterTerminal(saved.StoreId, saved.RegisterId);
        }
        catch (Exception)
        {
            // A damaged file: the default below, and the page lets it be set again.
        }
        return new RegisterTerminal(DefaultStore, DefaultRegister);
    }

    public static void Save(string storeId, string registerId)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(new Saved(Normalise(storeId), Normalise(registerId))));
    }

    /// <summary>"reg-002 " → "REG-002".</summary>
    public static string Normalise(string? code) => (code ?? "").Trim().ToUpperInvariant();

    /// <summary>Letters, numbers and dashes, up to 20: "REG-002", "STORE-001".</summary>
    public static bool IsValid(string? code) => CodePattern.IsMatch(Normalise(code));
}
