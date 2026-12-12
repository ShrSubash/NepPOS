using Microsoft.UI.Xaml;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace NepPOS.Presentation.Register.WinUI;

/// <summary>
/// Provides application-specific behavior to supplement the default Application class.
/// </summary>
public partial class App : MauiWinUIApplication
{
	/// <summary>
	/// Initializes the singleton application object.  This is the first line of authored code
	/// executed, and as such is the logical equivalent of main() or WinMain().
	/// </summary>
	public App()
	{
		// Before anything else: a crash from here on is written to Logs\startup.log (the main log starts later).
		StartupLog.Starting();
		AppDomain.CurrentDomain.UnhandledException += (_, e) =>
			StartupLog.Write($"UNHANDLED: {e.ExceptionObject}");

		try
		{
			// Installer/updater hooks first (install, uninstall, apply a downloaded update). Quits straight away
			// when Velopack started the app only to run a hook; otherwise does nothing and NepPOS opens as usual.
			Velopack.VelopackApp.Build().Run();
		}
		catch (Exception ex)
		{
			// The updater hooks failing must not stop the till opening.
			StartupLog.Write($"Velopack hooks failed: {ex}");
		}

		try
		{
			this.InitializeComponent();
		}
		catch (Exception ex)
		{
			StartupLog.Failed("loading the window", ex);
			throw;
		}

		// Crashes inside the UI layer don't reach AppDomain.UnhandledException — log them here.
		this.UnhandledException += (_, e) =>
		{
			StartupLog.Write($"UNHANDLED UI: {e.Exception}");
			Serilog.Log.Fatal(e.Exception, "Unhandled UI exception: {Message}", e.Message);
		};
	}

	protected override MauiApp CreateMauiApp()
	{
		try
		{
			var app = MauiProgram.CreateMauiApp();
			StartupLog.Write("Started");
			return app;
		}
		catch (Exception ex)
		{
			// Database, settings or services failed to start: say so instead of closing silently.
			StartupLog.Failed("starting the till", ex);
			throw;
		}
	}
}

