using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using NepPOS.Application.Sms;

namespace NepPOS.Infrastructure.Adapters.Sms;

/// <summary>
/// SMS settings in %LOCALAPPDATA%\NepPOS\sms-settings.json. The API key is encrypted with Windows DPAPI for the
/// signed-in Windows user, like the email password, so the file is useless on another PC.
/// </summary>
public sealed class JsonSmsSettingsStore : ISmsSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("NepPOS.Sms.v1");

    private readonly string _path;
    private readonly ILogger<JsonSmsSettingsStore> _logger;
    private readonly object _lock = new();

    public JsonSmsSettingsStore(ILogger<JsonSmsSettingsStore> logger, string? folder = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _path = Path.Combine(folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NepPOS"),
            "sms-settings.json");
    }

    public SmsSettings Load()
    {
        lock (_lock)
        {
            if (!File.Exists(_path))
                return new SmsSettings();
            try
            {
                var stored = JsonSerializer.Deserialize<StoredSettings>(File.ReadAllText(_path), JsonOptions);
                return stored is null ? new SmsSettings() : stored.Settings with { ApiKey = Unprotect(stored.ProtectedKey) };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SMS settings file {Path} could not be read - using defaults", _path);
                return new SmsSettings();
            }
        }
    }

    public void Save(SmsSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var stored = new StoredSettings(settings with { ApiKey = "" }, Protect(settings.ApiKey));
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(stored, JsonOptions));
            File.Move(temp, _path, overwrite: true);
        }
    }

    private static string Protect(string key)
    {
        if (string.IsNullOrEmpty(key)) return "";
        var bytes = Encoding.UTF8.GetBytes(key);
        return OperatingSystem.IsWindows()
            ? Convert.ToBase64String(ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser))
            : Convert.ToBase64String(bytes); // tests on other systems only; registers are Windows
    }

    private string Unprotect(string protectedKey)
    {
        if (string.IsNullOrEmpty(protectedKey)) return "";
        try
        {
            var bytes = Convert.FromBase64String(protectedKey);
            return Encoding.UTF8.GetString(OperatingSystem.IsWindows()
                ? ProtectedData.Unprotect(bytes, Entropy, DataProtectionScope.CurrentUser)
                : bytes);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            _logger.LogWarning(ex, "Saved SMS key could not be decrypted on this PC");
            return "";
        }
    }

    private sealed record StoredSettings(SmsSettings Settings, string ProtectedKey);
}
