using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using GTS.Billing.Application;
using GTS.Billing.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GTS.Billing.Presentation.Wpf;

public partial class App : System.Windows.Application
{
    private IHost? host;
    private readonly string[]? startupArguments;
    internal bool? TestAllowExplicitOverrides { get; init; }
    internal string? TestSmokeEvidenceDirectory { get; init; }
    private readonly ApplicationLifetime lifetime = new();
    internal bool ShutdownFinished => lifetime.IsStopped;
    private int exitCode;

    public App(string[]? arguments = null)
    {
        startupArguments = arguments;
        lifetime.HostCleanup = async () =>
        {
            if (host is not null)
            {
                await host.StopAsync(CancellationToken.None);
                host.Dispose();
                host = null;
            }
        };
        lifetime.ShutdownCompleted += () => Shutdown(exitCode);
        SessionEnding += (_, ending) =>
        {
            ending.Cancel = true;
            _ = RequestShutdownAsync(0);
        };
    }

    private async Task RequestShutdownAsync(int code)
    {
        exitCode = code;
        try { await lifetime.ShutdownAsync(); }
        catch
        {
            MessageBox.Show("GTS Billing could not finish shutdown safely. Exclusive ownership is retained. Check active operations before closing the process.",
                "GTS Billing", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        EventManager.RegisterClassHandler(typeof(Window),System.Windows.Input.Keyboard.KeyDownEvent,
            new System.Windows.Input.KeyEventHandler((sender,args)=>
            {
                if(args.Key!=System.Windows.Input.Key.Escape || sender is not Window {Owner:not null} owned) return;
                args.Handled=true;
                owned.Close();
            }));
        var args = startupArguments ?? e.Args;
        var startupStage = "configuration";
        DispatcherUnhandledException += OnDispatcherFailure;
        AppDomain.CurrentDomain.UnhandledException += (_, _) => Environment.FailFast("Unrecoverable Billing runtime failure.");
        try
        {
            if (args.Length == 2 && args[0] == "--export-schema")
            {
                await lifetime.RunAsync(async token =>
                {
                    using var db = DevelopmentDatabase.CreateContext(":memory:", true);
                    await File.WriteAllTextAsync(args[1], db.Database.GenerateCreateScript(), token);
                });
                await RequestShutdownAsync(0);
                return;
            }
            var initialize = args.Contains("--initialize-development-database");
            var scheduledBackup=args is ["--run-scheduled-backup","--installation-id",_];
            var ownerBackup=args is ["--backup-now-as-installation-owner","--installation-id",_,"--destination",_];
            var smoke = args.Contains("--smoke-test");
            var recovery = args is ["--complete-unit-brand-recovery", _] ? args[1] : null;
            string? path = null;
            DevelopmentUpgradeTarget? receiptUpgrade = null;
            string? phase3Recovery = null;
            if (args is ["--restore-customer-refund-adjustments", "--expected-database", var restorePath, "--installation-id", var restoreId, "--backup-folder", var folder] &&
                Path.IsPathFullyQualified(restorePath) && Guid.TryParseExact(restoreId, "D", out var recoverId))
            {
                phase3Recovery = folder;
                receiptUpgrade = new(restorePath, recoverId, RefundAdjustments:true);
            }
            if (args is ["--upgrade-customer-receipts" or "--upgrade-customer-refund-adjustments" or "--upgrade-outgoing-refund-identity" or "--upgrade-financial-year-closing" or "--upgrade-customer-import", "--expected-database", var databasePath, "--installation-id", var installationId] &&
                Path.IsPathFullyQualified(databasePath) && Guid.TryParseExact(installationId, "D", out var id) && id != Guid.Empty)
            {
                receiptUpgrade = new(databasePath, id, RefundAdjustments: args[0] == "--upgrade-customer-refund-adjustments",
                    OutgoingRefundIdentity: args[0] == "--upgrade-outgoing-refund-identity",
                    FinancialYearClosing: args[0] == "--upgrade-financial-year-closing",
                    CustomerImport: args[0] == "--upgrade-customer-import");
            }
            for (var i = 0; !scheduledBackup && !ownerBackup && receiptUpgrade is null && recovery is null && i < args.Length; i++)
            {
                if (args[i] == "--database" && i + 1 < args.Length)
                    path = args[++i];
                else if (args[i] is not ("--initialize-development-database" or "--smoke-test"))
                    throw new InvalidOperationException("Unknown startup arguments.");
            }
            var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
            {
                DisableDefaults = true,
                ContentRootPath = AppContext.BaseDirectory
            });
            builder.Configuration.AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false);
            var optInText = builder.Configuration["DevelopmentDatabase:AllowExplicitOverrides"];
            var allowOverrides = optInText is null ? false :
                bool.TryParse(optInText, out var parsedOptIn) ? parsedOptIn :
                throw new InvalidOperationException("Invalid protected development policy.");
            var selectedPath = DatabasePathPolicy.Select(builder.Configuration["DevelopmentDatabase:Path"], path,
                TestAllowExplicitOverrides ?? allowOverrides, initialize);
            if (receiptUpgrade is not null && string.IsNullOrWhiteSpace(selectedPath))
                throw new InvalidOperationException("A protected development database configuration is required for controlled maintenance.");
            // Dedicated maintenance owns only the database service and the tracked operation lifetime.
            var maintenanceLocation = new ConfiguredDatabaseLocation(selectedPath);
            if(scheduledBackup || ownerBackup)
            {
                var code=0;
                try
                {
                    if(!Guid.TryParseExact(args[2],"D",out var expected) || expected==Guid.Empty)
                        throw new ArgumentException("An installation ID is required.");
                    var backup=new DatabaseBackups(maintenanceLocation,new DevelopmentDatabase(maintenanceLocation));
                    BackupRun? result=null;
                    await lifetime.RunAsync(token=>Task.Run(async ()=>result=ownerBackup
                        ?await backup.RunOwnerBackupAsync(expected,args[4],token)
                        :await backup.RunScheduledAsync(expected,token),token));
                    if(result is {Status:not "Succeeded"}) code=2;
                    SafeDiagnostics.Record(result is null?"backup-no-occurrence":code==0?"backup-verified":"backup-failed",
                        code==0?"Information":"Error");
                }
                catch(Exception error) when(error is IOException or InvalidOperationException or UnauthorizedAccessException
                    or ArgumentException or System.Data.Common.DbException or JsonException)
                {
                    code=3;
                    SafeDiagnostics.Record("backup-worker-unavailable","Error");
                }
                catch(Exception)
                {
                    code=4;
                    SafeDiagnostics.Record("backup-worker-failed","Error");
                }
                await RequestShutdownAsync(code);
                return;
            }
            if (receiptUpgrade is not null)
            {
                startupStage = "database verification";
                var maintenance = new DevelopmentDatabaseMaintenance(new DevelopmentDatabase(maintenanceLocation), maintenanceLocation);
                if (phase3Recovery is not null)
                {
                    await lifetime.RunAsync(token => Task.Run(() => maintenance.InspectPhase3RecoveryAsync(receiptUpgrade, phase3Recovery, token), token));
                    var restore = MessageBox.Show($"{receiptUpgrade.DatabasePath}\nInstallation ID: {receiptUpgrade.InstallationId:D}\nVerified backup: {phase3Recovery}\n\nRestore the original 23-migration baseline? The partial installation will be preserved first.",
                        "GTS Phase 3 Backup Restoration", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                    if (restore == MessageBoxResult.Yes && !lifetime.IsStopping)
                    {
                        startupStage = "database recovery";
                        string? evidence = null;
                        await lifetime.RunAsync(async token => evidence = await Task.Run(() => maintenance.RestorePhase3BackupAsync(receiptUpgrade, phase3Recovery, token), token));
                        if (!lifetime.IsStopping)
                            MessageBox.Show($"Restoration verified.\nEvidence: {evidence}", "GTS Phase 3 Backup Restoration", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                    await RequestShutdownAsync(0);
                    return;
                }
                IReadOnlyList<string> pending = [];
                await lifetime.RunAsync(token => Task.Run(async () =>
                    pending = await maintenance.GetReviewedPendingAsync(token, receiptUpgrade), token));
                SafeDiagnostics.Record("database-upgrade-required", "Information");
                var targetDetails = $"{receiptUpgrade.DatabasePath}\nInstallation ID: {receiptUpgrade.InstallationId:D}\n\n";
                const string customerImportTitle = "GTS Customer Import Upgrade";
                var approved = receiptUpgrade.CustomerImport
                    ? MessageBox.Show(targetDetails + "Current baseline: 32 migrations. Expected final count: 33.\n" +
                        string.Join("\n",pending) + "\n\nThis schema-only upgrade requires a verified database and installation-marker backup. " +
                        "All existing records must be preserved. A failure can require separately authorized recovery. Proceed?",
                        customerImportTitle,MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes
                    : receiptUpgrade.FinancialYearClosing
                    ? MessageBox.Show(targetDetails + "Current baseline: 31 migrations. Expected final count: 32.\n" +
                        string.Join("\n", pending) + "\n\nThis schema-only upgrade requires a verified database and installation-marker backup. " +
                        "Existing records must be preserved. A failure can require separately authorized recovery. Proceed?",
                        "GTS Financial Year Closing Upgrade", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes
                    : receiptUpgrade.OutgoingRefundIdentity
                    ? MessageBox.Show(targetDetails + "Current baseline: 30 migrations. Expected final count: 31.\n" +
                        string.Join("\n", pending) + "\n\nA verified database and installation-marker backup is required. " +
                        "Existing financial records must be preserved. A failure can require separately authorized recovery. Proceed?",
                        "GTS Outgoing Refund Identity Upgrade", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes
                    : receiptUpgrade.RefundAdjustments
                    ? MessageBox.Show(targetDetails + "Current baseline: 20261124000800_ReceiptDocumentIdentity (23 migrations).\n" +
                        string.Join("\n", pending) + "\n\nExpected final count: 30. A verified database and installation-marker backup is required. " +
                        "Existing financial records must be preserved. A failure can require authorized recovery. Proceed?",
                        "GTS Customer Ledger Phase 3 Upgrade", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes
                    : ConfirmDatabaseUpgrade(pending, targetDetails);
                if (lifetime.IsStopping) return;
                if (approved)
                {
                    startupStage = "database update";
                    SafeDiagnostics.Record("database-upgrade-started", "Information");
                    DevelopmentUpgradeReceipt? completed = null;
                    await lifetime.RunAsync(async token =>
                        completed = await Task.Run(() => maintenance.ApplyReviewedAsync(pending, token, receiptUpgrade), token));
                    SafeDiagnostics.Record("database-upgrade-completed", "Information");
                    if ((receiptUpgrade.RefundAdjustments || receiptUpgrade.OutgoingRefundIdentity || receiptUpgrade.FinancialYearClosing || receiptUpgrade.CustomerImport) &&
                        completed is not null && !lifetime.IsStopping)
                        MessageBox.Show($"Upgrade verified.\nBackup: {completed.BackupPath}\nReceipt: {completed.EvidencePath}",
                            receiptUpgrade.CustomerImport ? customerImportTitle :
                            receiptUpgrade.FinancialYearClosing ? "GTS Financial Year Closing Upgrade" : "GTS Customer Ledger Phase 3 Upgrade",
                            MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                    SafeDiagnostics.Record("database-upgrade-cancelled", "Information");

                await RequestShutdownAsync(0);
                return;
            }
            if (recovery is not null)
            {
                startupStage = "database update";
                var maintenance = new DevelopmentDatabaseMaintenance(new DevelopmentDatabase(maintenanceLocation), maintenanceLocation);
                await lifetime.RunAsync(token => Task.Run(() => maintenance.CompleteUnitBrandRecoveryAsync(recovery, token), token));
                SafeDiagnostics.Record("database-upgrade-completed", "Information");
                await RequestShutdownAsync(0);
                return;
            }
            builder.Logging.ClearProviders();
            builder.Logging.AddConfiguration(builder.Configuration.GetSection("Logging"));
            builder.Logging.AddProvider(new SafeDiagnostics());
            builder.Services.AddSingleton<IDatabaseLocation>(maintenanceLocation);
            builder.Services.AddSingleton(lifetime);
            builder.Services.AddSingleton<IApplicationOperationCoordinator>(sp => sp.GetRequiredService<ApplicationLifetime>());
            builder.Services.AddSingleton<DevelopmentDatabase>();
            builder.Services.AddSingleton<DatabaseBackups>();
            builder.Services.AddSingleton<BackupManagementService>();
            builder.Services.AddSingleton<BusinessDashboardService>();
            builder.Services.AddSingleton<DevelopmentDatabaseMaintenance>();
            builder.Services.AddSingleton<IDevelopmentDatabase>(sp => sp.GetRequiredService<DevelopmentDatabase>());
            builder.Services.AddSingleton<IPasswordHasher, Argon2PasswordHasher>();
            builder.Services.AddSingleton<IAuthenticationStore, AuthenticationStore>();
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddSingleton<AuthenticationService>();
            builder.Services.AddSingleton<IApplicationSession>(sp => sp.GetRequiredService<AuthenticationService>());
            builder.Services.AddSingleton<ICompanyStore, CompanyStore>();
            builder.Services.AddSingleton<CompanyService>();
            builder.Services.AddSingleton<ICompanyPresentationStore, CompanyPresentationStore>();
            builder.Services.AddSingleton<ICompanyImageProcessor, CompanyImageProcessor>();
            builder.Services.AddSingleton<CompanyPresentationService>();
            builder.Services.AddSingleton<CompanyViewModel>();
            builder.Services.AddSingleton<ICustomerStore, CustomerStore>();
            builder.Services.AddSingleton<ICustomerFinancialSource>(services=>services.GetRequiredService<CustomerLedgerStore>());
            builder.Services.AddSingleton<CustomerService>();
            builder.Services.AddSingleton<CustomerViewModel>();
            builder.Services.AddSingleton<IProductCatalogStore, ProductCatalogStore>();
            builder.Services.AddSingleton<ProductCatalogService>();
            builder.Services.AddSingleton<IProductVariantStore,ProductVariantStore>();
            builder.Services.AddSingleton<ProductVariantService>();
            builder.Services.AddSingleton<CatalogViewModel>();
            builder.Services.AddSingleton<IUnitBrandStore, UnitBrandStore>();
            builder.Services.AddSingleton<UnitBrandService>();
            builder.Services.AddSingleton<UnitBrandViewModel>();
            builder.Services.AddSingleton<ITaxCatalogStore, TaxCatalogStore>();
            builder.Services.AddSingleton<TaxCatalogService>();
            builder.Services.AddSingleton<TaxViewModel>();
            builder.Services.AddSingleton<INumberingStore, NumberingStore>();
            builder.Services.AddSingleton<NumberingService>();
            builder.Services.AddSingleton<NumberingViewModel>();
            builder.Services.AddSingleton<ISalesInvoiceStore,SalesInvoiceStore>();
            builder.Services.AddSingleton<SalesInvoiceService>();
            builder.Services.AddSingleton<IDocumentNumberFinalizer>(sp=>sp.GetRequiredService<SalesInvoiceService>());
            builder.Services.AddSingleton<SalesInvoiceViewModel>();
            builder.Services.AddSingleton<IEnvelopePrintingStore,EnvelopePrintingStore>();
            builder.Services.AddSingleton<EnvelopePrintingService>();
            builder.Services.AddSingleton<GTS.Billing.Printing.EnvelopePrintService>();
            builder.Services.AddSingleton<EnvelopePrintingViewModel>();
            builder.Services.AddSingleton<CustomerLedgerStore>();
            builder.Services.AddSingleton<ICustomerLedgerStore>(services=>services.GetRequiredService<CustomerLedgerStore>());
            builder.Services.AddSingleton<CustomerLedgerService>();
            builder.Services.AddSingleton<ISecurityAdministrationStore, SecurityAdministrationStore>();
            builder.Services.AddSingleton<SecurityAdministrationService>();
            builder.Services.AddSingleton<SecurityAdministrationViewModel>();
            builder.Services.AddSingleton<SettingsStore>();
            builder.Services.AddSingleton<ISettingsStore>(sp=>sp.GetRequiredService<SettingsStore>());
            builder.Services.AddSingleton<ApplicationSettingsService>();
            builder.Services.AddSingleton<SettingsViewModel>();
            builder.Services.AddSingleton<AuthenticationViewModel>();
            var configured = !string.IsNullOrWhiteSpace(selectedPath);
            const string status = "Existing plaintext DEVELOPMENT database verified. Synthetic data only.";
            builder.Services.AddSingleton(new ShellViewModel(status));
            builder.Services.AddSingleton<MainWindow>();
            builder.Services.AddSingleton<IImportSourceReader,ImportSourceReader>();
            builder.Services.AddSingleton<ProductImportExecutor>();
            builder.Services.AddSingleton<IImportDestinationReader,CustomerImportDestinationReader>();
            builder.Services.AddSingleton<ICustomerImportExecutor,CustomerImportExecutor>();
            builder.Services.AddSingleton<ICustomerImportHistoryReader,CustomerImportHistoryReader>();
            builder.Services.AddSingleton<ICustomerImportWorkspaceReader,CustomerImportWorkspaceReader>();
            builder.Services.AddSingleton<CustomerImportWorkspaceService>();
            builder.Services.AddSingleton<CustomerImportPreviewService>();
            builder.Services.AddSingleton<CustomerImportExecutionService>();
            builder.Services.AddSingleton<CustomerImportHistoryService>();
            host = builder.Build();
            await lifetime.RunAsync(token => host.StartAsync(token));
            if (initialize || configured)
            {
                startupStage = "database verification";
                var database = host.Services.GetRequiredService<IDevelopmentDatabase>();
                try
                {
                await lifetime.RunAsync(token => Task.Run(async () =>
                {
                    if (initialize) await database.InitializeAsync(token);
                    await database.VerifyExistingAsync(token);
                }, token));
                }
                catch (DatabaseStartupException problem) when (problem.Problem == DatabaseStartupProblem.UpgradeRequired && !initialize && !smoke)
                {
                    var maintenance = host.Services.GetRequiredService<DevelopmentDatabaseMaintenance>();
                    IReadOnlyList<string> pending = [];
                    await lifetime.RunAsync(token => Task.Run(async () => pending = await maintenance.GetReviewedPendingAsync(token), token));
                    if (pending.Count > 0)
                    {
                        SafeDiagnostics.Record("database-upgrade-required", "Information");
                        var approved = ConfirmDatabaseUpgrade(pending);
                        if (lifetime.IsStopping) return;
                        if (!approved) { await RequestShutdownAsync(0); return; }
                        startupStage = "database update";
                        SafeDiagnostics.Record("database-upgrade-started", "Information");
                        await lifetime.RunAsync(token => Task.Run(() => maintenance.ApplyReviewedAsync(pending, token), token));
                        SafeDiagnostics.Record("database-upgrade-completed", "Information");
                    }
                    await lifetime.RunAsync(token => Task.Run(() => database.VerifyExistingAsync(token), token));
                }
                if (initialize)
                {
                    SafeDiagnostics.Record("development-initialized", "Information");
                    await RequestShutdownAsync(0);
                    return;
                }
            }
            startupStage = "authentication startup";
            var auth = host.Services.GetRequiredService<AuthenticationViewModel>();
            SettingsDisplay.Instance.Apply(ResolvedSettings.Empty);
            await auth.StartAsync(configured);
            var window = host.Services.GetRequiredService<MainWindow>();
            MainWindow = window;
            if(configured) await window.ConfigureLoginAsync(host.Services.GetRequiredService<SettingsStore>());
            if(configured && !smoke)
            {
                var backups=host.Services.GetRequiredService<DatabaseBackups>();
                backups.Finished+=window.NotifyBackupFinished;
                _=lifetime.RunAsync(token=>Task.Run(async ()=>
                {
                    try {await backups.RunLoopAsync(token);}
                    catch(OperationCanceledException) when(token.IsCancellationRequested) { }
                    catch(Exception) {SafeDiagnostics.Record("backup-scheduler-unavailable","Warning");}
                },token));
            }
            if (smoke)
                window.ContentRendered += (_, _) => Dispatcher.BeginInvoke(new Action(() => RunSmoke(window, auth)), DispatcherPriority.ApplicationIdle);
            window.Show();
            SafeDiagnostics.Record("shell-started", "Information");
        }
        catch (Exception error)
        {
            var notice = StartupFailurePresentation.Describe(error, startupStage);
            SafeDiagnostics.Record(notice.Code, "Error");
            if (!lifetime.IsStopping && args.Contains("--initialize-development-database"))
                MessageBox.Show(
                    $"Development database setup stopped during {startupStage}.\n\n" +
                    $"{error.GetBaseException().Message}\n\n" +
                    "Keep any database and installation files created by this attempt for diagnosis.",
                    "GTS Billing — development setup stopped", MessageBoxButton.OK, MessageBoxImage.Error);
            else if (!lifetime.IsStopping && !args.Contains("--smoke-test") && !args.Contains("--export-schema"))
                MessageBox.Show(notice.Message +
                    (SafeDiagnostics.LastOutcome == DiagnosticWriteResult.Written ? "" : "\nDiagnostics are unavailable."),
                    "GTS Billing — startup stopped", MessageBoxButton.OK, MessageBoxImage.Error);
            await RequestShutdownAsync(1);
        }
    }

    private static bool ConfirmDatabaseUpgrade(IReadOnlyList<string> pending, string targetDetails = "") =>
        MessageBox.Show("A reviewed development database update is required:\n\n" + targetDetails +
            string.Join("\n", pending) + "\n\nGTS will first create and verify a safety backup, then check that your existing accounts and records are preserved.\n\nKeep the application open until verification finishes. Update now?",
            "GTS Billing — database update required", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private async void RunSmoke(MainWindow window, AuthenticationViewModel auth)
    {
        try
        {
            var vm = (ShellViewModel)window.DataContext;
            foreach (var module in vm.Modules)
                vm.NavigateCommand.Execute(module);
            if (!window.IsVisible || window.IsBillingShellVisible || auth.Page == AuthenticationPage.Shell ||
                vm.SelectedModule != vm.Modules[^1] || vm.Modules.Any(x => x.Status != (x.Code == "company" ? "Available" : "Planned")))
                throw new InvalidOperationException();
            var evidenceDirectory = TestSmokeEvidenceDirectory ?? SafeDiagnostics.OperationalDirectory;
            // Smoke evidence is mandatory. Missing/unwritable storage explicitly fails verification.
            File.WriteAllText(Path.Combine(evidenceDirectory, "smoke.json"),
                JsonSerializer.Serialize(new
                {
                    windowLoaded = window.IsLoaded,
                    windowVisible = window.IsVisible,
                    modulesNavigated = vm.Modules.Count,
                    allOtherModulesPlanned = true,
                    companyMasterAvailable = true,
                    shellLocked = true,
                    authenticationPage = auth.Page.ToString(),
                    timestampUtc = DateTime.UtcNow
                }));
            await RequestShutdownAsync(0);
        }
        catch { SafeDiagnostics.Record("smoke-failed", "Error"); await RequestShutdownAsync(1); }
    }
    private void OnDispatcherFailure(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Environment.FailFast("Unrecoverable Billing dispatcher failure.");
    }
    protected override void OnExit(ExitEventArgs e)
    {
        if (!lifetime.IsStopped) Environment.FailFast("WPF exited before tracked work drained.");
        base.OnExit(e);
    }
}
