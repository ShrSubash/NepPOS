using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.LifecycleEvents;
using Serilog;
using Serilog.Events;
using NepPOS.Application.Authentication;
using NepPOS.Application.Catalog;
using NepPOS.Application.Email;
using NepPOS.Application.Scanning;
using NepPOS.Application.Sync;
using NepPOS.Application.Abstractions;
using NepPOS.Application.Hardware;
using NepPOS.Application.Payments;
using NepPOS.Application.Reports;
using NepPOS.Infrastructure.Adapters.Email;
using NepPOS.Infrastructure.Adapters.Hardware;
using NepPOS.Infrastructure.Adapters.Payments;
using NepPOS.Infrastructure.Adapters.Sync;
using NepPOS.Infrastructure.Adapters.Reports;
using NepPOS.Infrastructure.Database;
using NepPOS.Infrastructure.Database.Authentication;
using NepPOS.Infrastructure.Database.Catalog;
using NepPOS.Infrastructure.Database.Scanning;
using NepPOS.Infrastructure.Database.Seeding;
using NepPOS.Infrastructure.Integration.HeadOffice;
using NepPOS.Presentation.Register.Services;

namespace NepPOS.Presentation.Register;

public static class MauiProgram
{
    /// <summary>Each start-up step goes in Logs\\startup.log, so a till that never opens shows where it stopped.</summary>
    private static void Step(string step)
    {
#if WINDOWS
        NepPOS.Presentation.Register.WinUI.StartupLog.Write("  " + step);
#endif
    }

    /// <summary>
    /// EF Core 9 locks the database while it updates it (a row in __EFMigrationsLock) and waits for that lock on
    /// every start. If NepPOS is ended during an update (End task, power cut, a crash), the row stays and every
    /// later start waits for ever with no window. Only one NepPOS runs per till, so a lock at start-up is left over.
    /// </summary>
    private static void ClearStaleMigrationLock(DbContext db, string name, Microsoft.Extensions.Logging.ILogger logger)
    {
        try
        {
            var cleared = db.Database.ExecuteSqlRaw("DELETE FROM \"__EFMigrationsLock\"");
            if (cleared > 0)
            {
                logger.LogWarning("Cleared a database update lock left on the {Database} database by an earlier NepPOS", name);
                Step($"cleared a leftover update lock on the {name} database");
            }
        }
        catch (Exception)
        {
            // No lock table yet (a new till, or no update has run): nothing to clear.
        }
    }

    public static MauiApp CreateMauiApp()
    {
        Step("creating the app");
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .ConfigureLifecycleEvents(events => events.AddWindows(windows =>
                windows.OnWindowCreated(ScreenMode.Apply)))
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
            });

        builder.Services.AddMauiBlazorWebView();

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

        // ---- Logging: daily files in %LOCALAPPDATA%\NepPOS\Logs, kept 30 days ----
        // Every ILogger call in the app (and Blazor/EF errors) lands here, so problems
        // in a store can be diagnosed after the fact.
        var logFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NepPOS", "Logs");

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)   // framework noise: warnings and errors only
            .Enrich.FromLogContext()
            .WriteTo.File(
                Path.Combine(logFolder, "neppos-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 30,
                fileSizeLimitBytes: 20_000_000,
                rollOnFileSizeLimit: true,
                shared: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}")
            .CreateLogger();

        builder.Logging.AddSerilog(dispose: true);
        GlobalExceptionLogging.Register();

        Log.Information("NepPOS register starting. Version {Version}",
            typeof(MauiProgram).Assembly.GetName().Version);

        // SQLite file lives in the app's local data directory —
        // survives app updates, isolated per-device, matches the
        // Slave Register offline-first design.
        var appDataFolder = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "NepPOS");

        Directory.CreateDirectory(appDataFolder);

        var dbPath = Path.Combine(appDataFolder, "neppos-register.db");
        var connectionString = $"Data Source={dbPath}";
        System.Diagnostics.Debug.WriteLine($">>> NEPPOS DB PATH: {dbPath}");

        builder.Services.AddRegisterDatabase(connectionString);

        // Daily backup of the register (Manage → Backups & updates) and automatic updates.
        builder.Services.AddSingleton<NepPOS.Application.Maintenance.IRegisterBackupService>(sp =>
            new NepPOS.Infrastructure.Database.Maintenance.SqliteRegisterBackupService(
                connectionString, appDataFolder, sp.GetRequiredService<IRegisterSettingsStore>(),
                sp.GetRequiredService<ILogger<NepPOS.Infrastructure.Database.Maintenance.SqliteRegisterBackupService>>()));
        builder.Services.AddSingleton<NepPOS.Infrastructure.Database.Maintenance.BackupWorker>();
        builder.Services.AddSingleton<AppUpdateService>();

        // Session + auth wiring for the login flow
        builder.Services.AddSingleton<CurrentUserSession>();
        builder.Services.AddSingleton<CustomerDisplayState>();
        builder.Services.AddSingleton<TableStatusStore>();
        builder.Services.AddScoped<QrMenuPublisher>();
        builder.Services.AddSingleton<ICurrentOperator>(sp => sp.GetRequiredService<CurrentUserSession>());
        builder.Services.AddScoped<IAuthenticationService, PinAuthenticationService>();
        builder.Services.AddScoped<IStaffService, StaffService>();
        builder.Services.AddScoped<IShiftService, ShiftService>();
        builder.Services.AddScoped<IProductCatalogService, ProductCatalogService>();
        builder.Services.AddSingleton<OnScreenKeyboardService>();
        builder.Services.AddScoped<IScanResolver, NepPOS.Infrastructure.Database.Scanning.PriceBarcodeScanResolver>();
        builder.Services.AddScoped<IScanResolver, ProductScanResolver>();
        builder.Services.AddScoped<IScanResolver, VoucherScanResolver>();
        builder.Services.AddScoped<IScanResolver, ReceiptScanResolver>();
        builder.Services.AddScoped<IScanResolver, CustomerScanResolver>();
        builder.Services.AddScoped<ScanResolutionService>();
        builder.Services.AddScoped<IProductManagementService, ProductManagementService>();
        builder.Services.AddScoped<NepPOS.Application.Stock.IStockReceivingService, NepPOS.Infrastructure.Database.Stock.StockReceivingService>();

        // Checkout: this register's identity, saving paid sales, and the EFTPOS terminal.
        // Which store and register this PC is: set on Manage → Head Office before connecting (terminal.json).
        builder.Services.AddSingleton(NepPOS.Presentation.Register.Services.TerminalIdentityFile.Load());
        builder.Services.AddScoped<ICheckoutService, CheckoutService>();

        // Returns (scan the receipt) and gift cards / store credit (balances kept on this register).
        builder.Services.AddScoped<NepPOS.Application.Sales.IReturnsService, NepPOS.Infrastructure.Database.Sales.ReturnsService>();
        builder.Services.AddScoped<NepPOS.Application.Customers.ICustomerHistoryService, NepPOS.Infrastructure.Database.Customers.CustomerHistoryService>();
        builder.Services.AddScoped<NepPOS.Application.Sales.IGiftCardService, NepPOS.Infrastructure.Database.Sales.GiftCardService>();
        builder.Services.AddScoped<NepPOS.Application.Customers.ICustomerService, NepPOS.Infrastructure.Database.Customers.CustomerService>();
        builder.Services.AddScoped<NepPOS.Application.Modifiers.IModifierService, NepPOS.Infrastructure.Database.Modifiers.ModifierService>();
        builder.Services.AddScoped<NepPOS.Application.Laybys.ILaybyService, NepPOS.Infrastructure.Database.Laybys.LaybyService>();
        builder.Services.AddScoped<NepPOS.Application.Support.ISupportService, NepPOS.Infrastructure.Database.Support.SupportService>();
        builder.Services.AddScoped<NepPOS.Application.Hospitality.IQrOrderService, NepPOS.Infrastructure.Database.Hospitality.QrOrderService>();
        builder.Services.AddScoped<NepPOS.Application.Suppliers.ISupplierAccountService, NepPOS.Infrastructure.Database.Suppliers.SupplierAccountService>();
        builder.Services.AddScoped<NepPOS.Application.Stock.IWastageService, NepPOS.Infrastructure.Database.Stock.WastageService>();
        builder.Services.AddScoped<NepPOS.Application.Stock.IStocktakeService, NepPOS.Infrastructure.Database.Stock.StocktakeService>();
        builder.Services.AddScoped<NepPOS.Application.Stock.IPurchaseOrderService, NepPOS.Infrastructure.Database.Stock.PurchaseOrderService>();
        builder.Services.AddScoped<NepPOS.Application.Billing.IBillingService, NepPOS.Infrastructure.Database.Billing.BillingService>();
        builder.Services.AddScoped<NepPOS.Application.Promotions.IPromotionService, NepPOS.Infrastructure.Database.Promotions.PromotionService>();
        builder.Services.AddScoped<NepPOS.Application.Sales.IHeldSaleService, NepPOS.Infrastructure.Database.Sales.HeldSaleService>();
        builder.Services.AddScoped<IStockPublisher, NepPOS.Infrastructure.Database.Sync.StockPublisher>();
        builder.Services.AddScoped<ITillSharingStarter, NepPOS.Infrastructure.Database.Sync.TillSharingStarter>();
        builder.Services.AddScoped<IProductPictureSync>(sp => new NepPOS.Infrastructure.Database.Sync.ProductPictureSync(
            sp.GetRequiredService<NepPOS.Infrastructure.Database.NepPosDbContext>(), sp.GetRequiredService<IHeadOfficeClient>(),
            sp.GetRequiredService<IHeadOfficeConnectionStore>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<NepPOS.Infrastructure.Database.Sync.ProductPictureSync>>()));
        builder.Services.AddScoped<NepPOS.Application.Orders.IWebOrderService, NepPOS.Infrastructure.Database.Orders.WebOrderService>();
        builder.Services.AddScoped<NepPOS.Application.Orders.IStockTransferService, NepPOS.Infrastructure.Database.Orders.StockTransferService>();
        // EFTPOS: mx51 Spice running on this PC.
        // No terminal handy? Swap SpicePaymentGateway for SimulatedPaymentGateway on the line below.
        builder.Services.AddSingleton(new SpiceOptions(Host: "localhost", Port: 8282, PosId: ""));
        builder.Services.AddSingleton<IPaymentGateway, SpicePaymentGateway>();

        // Receipt & printer settings (per register) and the installed-printer list.
        builder.Services.AddSingleton<IRegisterSettingsStore, JsonRegisterSettingsStore>();
        builder.Services.AddSingleton<NepPOS.Application.Catalog.IWebsiteCategoryStore>(_ => new NepPOS.Infrastructure.Adapters.Hardware.JsonWebsiteCategoryStore());
        builder.Services.AddSingleton<IPrinterDirectory, WindowsPrinterDirectory>();
        builder.Services.AddSingleton<ILocalHardwareService, LocalHardwareService>();

        // Saved report files (PDF / CSV) - Manage → Reports & End of Day.
        builder.Services.AddSingleton<IReportFileStore, LocalReportFileStore>();

        // Email (Manage → Email): settings with the password encrypted, and an outbox that sends in the background.
        builder.Services.AddSingleton<IEmailSettingsStore, JsonEmailSettingsStore>();
        builder.Services.AddSingleton<NepPOS.Application.Sms.ISmsSettingsStore>(sp =>
            new NepPOS.Infrastructure.Adapters.Sms.JsonSmsSettingsStore(
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<NepPOS.Infrastructure.Adapters.Sms.JsonSmsSettingsStore>>()));
        builder.Services.AddSingleton<NepPOS.Application.Sms.ISmsSender>(sp =>
            new NepPOS.Infrastructure.Adapters.Sms.HttpSmsSender(new HttpClient { Timeout = TimeSpan.FromSeconds(30) },
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<NepPOS.Infrastructure.Adapters.Sms.HttpSmsSender>>()));
        builder.Services.AddSingleton<FileEmailOutbox>();
        builder.Services.AddSingleton<IEmailOutbox>(sp => sp.GetRequiredService<FileEmailOutbox>());

        // Head Office (Manage → Head Office): the connection with its key encrypted, the HTTP client,
        // and the background loop that sends the outbox and a heartbeat.
        builder.Services.AddSingleton<IHeadOfficeConnectionStore, JsonHeadOfficeConnectionStore>();
        builder.Services.AddSingleton<IHeadOfficeClient>(_ => new HeadOfficeClient(HeadOfficeClient.CreateDefaultHttpClient()));
        builder.Services.AddSingleton<NepPOS.Presentation.Register.Services.ProductPictureUploader>();
        builder.Services.AddScoped<ISharedDataStore, NepPOS.Infrastructure.Database.Sync.SharedDataStore>();
        builder.Services.AddScoped<SyncService>();
        builder.Services.AddSingleton<SyncWorker>();

        // Licence: the signed copy from Head Office, checked offline. Stops new sales when it lapses.
        builder.Services.AddSingleton<NepPOS.Application.Licensing.ILicenceStore, NepPOS.Infrastructure.Adapters.Licensing.JsonLicenceStore>();
        builder.Services.AddSingleton<NepPOS.Application.Licensing.LicenceGuard>();

        Step("building services");
        var app = builder.Build();
        Step("services built");

        // Sends anything left in the email outbox (e.g. a Z emailed while the internet was down).
        app.Services.GetRequiredService<FileEmailOutbox>().Start();

        // Sends anything waiting in the outbox once this register is connected to Head Office.
        Step("starting email outbox done; starting Head Office sync");
        app.Services.GetRequiredService<SyncWorker>().Start();

        // Backs up once a day while NepPOS runs; looks for updates every few hours.
        app.Services.GetRequiredService<NepPOS.Infrastructure.Database.Maintenance.BackupWorker>().Start();
        Step("starting backups and updates");
        app.Services.GetRequiredService<AppUpdateService>().Start();
        Step("opening the databases");

        // Apply pending migrations and seed test data on startup.
        // CreateMauiApp() is synchronous, so block on the async work here
        // rather than changing the method signature the MAUI host expects.
        using (var scope = app.Services.CreateScope())
        {
            var workforceDb = scope.ServiceProvider.GetRequiredService<WorkforceDbContext>();
            var registerDb = scope.ServiceProvider.GetRequiredService<NepPosDbContext>();
            var logger = scope.ServiceProvider.GetRequiredService<ILogger<App>>();

            try
            {
                // A lock left by a NepPOS that was closed mid-update makes Migrate wait for ever (EF Core 9).
                ClearStaleMigrationLock(registerDb, "till", logger);
                ClearStaleMigrationLock(workforceDb, "staff", logger);
                registerDb.Database.Migrate();
                Step("till database ready");
                workforceDb.Database.Migrate();
                Step("staff database ready");
#if DEBUG
                // Dev-only test logins. Release builds must create the owner via first-run setup.
                WorkforceDbSeeder.SeedAsync(workforceDb, logger).GetAwaiter().GetResult();
                RegisterDbSeeder.SeedAsync(registerDb, logger).GetAwaiter().GetResult();
#endif
            }
            catch (Exception ex)
            {
                logger.LogCritical(ex, "Database migration/seed failed at startup.");
                Step($"database FAILED: {ex.GetType().Name}: {ex.Message}");
                // Deliberately not rethrowing — a register terminal should still
                // launch and show a clear error state rather than crash silently.
            }
        }

        return app;
    }
}