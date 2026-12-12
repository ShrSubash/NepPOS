using System.Runtime.InteropServices;

namespace NepPOS.Presentation.Register.WinUI;

/// <summary>
/// A plain log of each start-up in %LOCALAPPDATA%\NepPOS\Logs\startup.log, written before anything else
/// (the main log only starts once the app is up). If NepPOS can't start, it says why there and in a message box,
/// so a till that "just doesn't open" can be diagnosed. Never throws.
/// </summary>
internal static class StartupLog
{
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NepPOS", "Logs");

    public static string FilePath => Path.Combine(Folder, "startup.log");

    public static void Write(string message)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            // Kept small: the last ~500 KB is plenty to see recent starts.
            var file = new FileInfo(FilePath);
            if (file.Exists && file.Length > 512_000)
                File.Move(FilePath, Path.Combine(Folder, "startup.old.log"), overwrite: true);
            File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch
        {
            // Nowhere to log to: nothing more we can do.
        }
    }

    public static void Starting()
    {
        var version = typeof(StartupLog).Assembly.GetName().Version;
        Write($"---- NepPOS {version} starting: Windows {Environment.OSVersion.Version}, " +
              $"{(Environment.Is64BitOperatingSystem ? "64" : "32")}-bit, user {Environment.UserName}, " +
              $"from {AppContext.BaseDirectory}, WebView2 {WebView2Version()}");
    }

    /// <summary>Logs it, shows it, and returns so the caller can stop.</summary>
    public static void Failed(string step, Exception exception)
    {
        Write($"FAILED at {step}: {exception}");
        var hint = exception.GetType().Name.Contains("WebView2", StringComparison.OrdinalIgnoreCase) || WebView2Version() == "missing"
            ? "\n\nMicrosoft Edge WebView2 Runtime is missing on this PC. Install it from https://go.microsoft.com/fwlink/p/?LinkId=2124703 and open NepPOS again."
            : "";
        ShowMessage($"NepPOS couldn't start ({step}).\n\n{exception.Message}{hint}\n\nDetails are saved in:\n{FilePath}");
    }

    /// <summary>The installed WebView2 Runtime (NepPOS's screens run in it), or "missing".</summary>
    public static string WebView2Version()
    {
        try
        {
            return Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString() ?? "missing";
        }
        catch (Exception)
        {
            return "missing";
        }
    }

    private static void ShowMessage(string text)
    {
        try
        {
            MessageBoxW(IntPtr.Zero, text, "NepPOS", 0x10 /* MB_ICONERROR */);
        }
        catch
        {
            // No desktop to show it on: the log has it.
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
