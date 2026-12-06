using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.IO;
using GTS.Billing.Application;
using GTS.Billing.Infrastructure;
namespace GTS.Billing.Presentation.Wpf;

public partial class MainWindow : Window
{
    private readonly AuthenticationViewModel authentication;
    private readonly CancellationTokenSource lifetime = new();
    private bool closingRequested;
    private bool wasSignedIn;
    private bool leftNavigationRefreshPending;
    private int accessRequest;
    private int settingsRequest;
    private SettingsStore? loginSettings;
    private LoginPresentation loginPresentation=LoginPresentation.Default;

    internal async Task ConfigureLoginAsync(SettingsStore store)
    {
        loginSettings=store;
        try
        {
            await authentication.Lifetime.RunAsync(async ct=>loginPresentation=await store.ReadLoginAsync(ct),lifetime.Token);
            AuthenticationPanel.ApplyLoginPresentation(loginPresentation);
            ApplyShellLoginColors();
        }
        catch(Exception error) when(error is IOException or InvalidOperationException or System.Data.Common.DbException or OperationCanceledException)
        {
            SafeDiagnostics.Record("login-presentation-unavailable","Warning");
        }
    }
    internal bool IsBillingShellVisible => BillingShell.IsVisible;
    public MainWindow(ShellViewModel viewModel, AuthenticationViewModel authentication, IDatabaseLocation location,
        CompanyViewModel? companies=null,CustomerViewModel? customers=null,CatalogViewModel? catalog=null,
        SecurityAdministrationViewModel? security=null,SecurityAdministrationService? securityService=null,
        SettingsViewModel? settings=null,ApplicationSettingsService? settingsService=null,UnitBrandViewModel? unitBrand=null,
        TaxViewModel? tax=null,NumberingViewModel? numbering=null,SalesInvoiceViewModel? sales=null,
        ProductVariantService? variants=null,EnvelopePrintingViewModel? envelope=null,
        GTS.Billing.Printing.EnvelopePrintService? envelopePrinter=null,CustomerLedgerService? customerLedger=null,
        CustomerImportWorkspaceService? importWorkspace=null,CustomerImportPreviewService? importPreview=null,
        CustomerImportExecutionService? importExecution=null,CustomerImportHistoryService? importHistory=null,
        IImportSourceReader? importReader=null,ProductImportExecutor? productImport=null,IApplicationSession? importSession=null,
        BackupManagementService? backupManagement=null,BusinessDashboardService? businessDashboard=null)
    {
        SettingsDisplay.Instance.Apply(ResolvedSettings.Empty);
        InitializeComponent();
        ApplyShellLoginColors();
        DataContext = viewModel;
        BusinessDashboardPanel.Configure(businessDashboard,backupManagement);
        AccessSnapshot dashboardAccess=AccessSnapshot.Denied;
        (string Target,BusinessDashboardData? Data,BusinessDashboardSelection? Selection)? dashboardNavigation=null;
        BusinessDashboardPanel.OpenDestination=(action,data,selection)=>
        {
            if(action!="backup" && data is not null && data.CompanyId!=dashboardAccess.CurrentCompanyId)
            {
                MessageBox.Show(this,"Switch the active company in Company Master before opening its operational records.","Business Dashboard");
                return;
            }
            var code=action switch
            {
                "sales"=>"invoice","catalog"=>"product","customers"=>"customer","backup"=>"backup","settings"=>"settings",
                _=>"customer-ledger"
            };
            var module=viewModel.Modules.Single(item=>item.Code==code);
            if(!viewModel.CanNavigate(module))
            {MessageBox.Show(this,"Your permissions do not allow this destination.","Business Dashboard");return;}
            dashboardNavigation=(action,data,selection);
            viewModel.NavigateCommand.Execute(module);
            if(viewModel.SelectedModule!=module) dashboardNavigation=null;
        };
        SettingsPanel.DatabaseBackupButton.Click+=OpenBackups;
        OpenBackupManagement.Click+=OpenBackups;
        async void OpenBackups(object sender,RoutedEventArgs args)
        {
            if(backupManagement is null) return;
            try
            {
                var permissions=await backupManagement.PermissionsAsync(lifetime.Token);
                if(permissions.Count==0) {MessageBox.Show(this,"Installation-wide backup permission is required.");return;}
                new BackupManagementWindow(this,backupManagement,permissions).ShowDialog();
            }
            catch(Exception error) when(error is not OperationCanceledException)
            {MessageBox.Show(this,BackupManagementService.Error(error),"Backup Management");}
        }
        CustomerLedgerPanel.Configure(customerLedger,lifetime.Token);
        if(importWorkspace is not null && importPreview is not null && importExecution is not null &&
            importHistory is not null && importReader is not null)
            CustomerImportPanel.Configure(importWorkspace,importPreview,importExecution,importHistory,importReader,lifetime.Token);
        CustomerImportPanel.ConfigureProductImport(productImport,importSession);
        Guid? requestedImportBatch=null;
        CustomerImportPanel.Navigate=(code,batch)=>
        {
            var target=viewModel.Modules.Single(m=>m.Code==code);
            if(!viewModel.CanNavigate(target)) return;
            requestedImportBatch=batch;
            viewModel.NavigateCommand.Execute(target);
            requestedImportBatch=null;
        };
        if(sales is not null) CustomerLedgerPanel.OpenOutstandingInvoice=sales.OpenLedgerInvoiceAsync;
        CustomerLedgerPanel.ReceiptCompanyCaption=()=>CurrentCompanyIndicator.Text;
        CustomerLedgerPanel.SectionSelected+=()=>
        {
            RefreshLedgerMenu(viewModel);
            QueueLeftNavigationRefresh();
        };
        SettingsDisplay.Instance.Changed+=(_,_)=>ApplyNavigationPosition();
        viewModel.PropertyChanged+=(_,e)=>
        {
            if (e.PropertyName is nameof(ShellViewModel.SelectedModule) or nameof(ShellViewModel.MasterMenu)
                or nameof(ShellViewModel.TransactionMenu) or nameof(ShellViewModel.PrintingMenu)
                or nameof(ShellViewModel.AdministrationMenu) or nameof(ShellViewModel.CanSeeReports)
                or nameof(ShellViewModel.ImportMenu))
                QueueLeftNavigationRefresh();
        };
        ApplyNavigationPosition();
        this.authentication = authentication;
        PreviewKeyDown+=(_,eventArgs)=>
        {
            if(!IsBillingShellVisible || !IsEnabled || authentication.Busy || eventArgs.IsRepeat ||
                Keyboard.FocusedElement is TextBoxBase or PasswordBox or ComboBox) return;
            var key=eventArgs.Key==Key.System?eventArgs.SystemKey:eventArgs.Key;
            var gesture=Keyboard.Modifiers switch
            {
                ModifierKeys.None when key is >=Key.F1 and <=Key.F12=>key.ToString(),
                (ModifierKeys.Control|ModifierKeys.Shift) when key is >=Key.A and <=Key.Z=>$"Ctrl+Shift+{key}",
                _=>null
            };
            if(gesture is null) return;
            bool Assigned(string id)=>SettingsDisplay.Current.Text("Configuration.Shortcut."+id,"Disabled")==gesture;
            foreach(var (id,menu) in new[]{("master",MasterMenuHeader),("transactions",TransactionMenuHeader),("printing",PrintingMenuHeader),
                ("administration",AdministrationMenuHeader)})
                if(Assigned(id) && menu.IsVisible && menu.IsEnabled)
                {menu.Focus();menu.IsSubmenuOpen=true;eventArgs.Handled=true;return;}
            var target=ShellViewModel.ModuleCatalog.FirstOrDefault(module=>Assigned(module.Code) && viewModel.CanNavigate(module));
            if(target is null) return;
            viewModel.NavigateCommand.Execute(target);
            eventArgs.Handled=true;
        };
        CompanyPanel.DataContext = companies;
        CustomerPanel.DataContext = customers;
        CatalogPanel.DataContext = catalog;
        CatalogPanel.Variants=variants;
        UnitBrandPanel.DataContext = unitBrand;
        TaxPanel.DataContext=tax;
        NumberingPanel.DataContext=numbering;
        Guid? closingShortcutYear=null;
        Action? CustomerLedgerPanelClosing=null;
        if(numbering is not null)
        {
            numbering.CompanyCaption=()=>CurrentCompanyIndicator.Text;
            void OpenLedgerClosing()
            {
                if(CustomerLedgerPanel.NavigationBusy) return;
                var target=ShellViewModel.ModuleCatalog.FirstOrDefault(m=>m.Code=="financialyear");
                if(target is not null && viewModel.CanNavigate(target) && CustomerLedgerPanel.OpenFinancialYearClosing is not null)
                {
                    if(!CustomerLedgerPanel.ConfirmLeavingForClosing()) return;
                    closingShortcutYear=(CustomerLedgerPanel.Year.SelectedItem as CustomerLedgerOption)?.Id;
                    viewModel.NavigateCommand.Execute(target);
                }
            }
            CustomerLedgerPanelClosing=OpenLedgerClosing;
        }
        SalesPanel.DataContext=sales;
        if(envelope is not null) EnvelopePanel.Configure(envelope,settingsService,envelopePrinter,
            ()=>viewModel.NavigateCommand.Execute(viewModel.Dashboard));
        if(sales is not null) sales.SessionExpired+=async ()=>await authentication.CheckSessionAsync(lifetime.Token);
        if(numbering is not null) numbering.SessionExpired+=async ()=>await authentication.CheckSessionAsync(lifetime.Token);
        SettingsDisplay.Instance.Changed+=(_,_)=>numbering?.RefreshDisplay();
        if(tax is not null) tax.SessionExpired+=async ()=>await authentication.CheckSessionAsync(lifetime.Token);
        SettingsDisplay.Instance.Changed+=(_,_)=>tax?.RefreshDisplay();
        if (unitBrand is not null) unitBrand.SessionExpired += async () => await authentication.CheckSessionAsync(lifetime.Token);
        SettingsDisplay.Instance.Changed += (_,_) => unitBrand?.RefreshDisplay();
        SecurityPanel.DataContext=security;
        SettingsPanel.DataContext=settings;
        if(settings is not null)
        {
            settings.SessionExpired+=async ()=>await authentication.CheckSessionAsync(lifetime.Token);
            settings.Changed+=async (_,_) =>
            {
                await RefreshSettingsAsync();
                if(loginSettings is not null) await ConfigureLoginAsync(loginSettings);
            };
            settings.PreviewLogin=(key,value,image)=>
            {
                var look=loginPresentation with {Text=new(loginPresentation.Text.Values.SetItem(key,value))};
                if(key=="Login.Logo") look=look with {Logo=image};
                if(key=="Login.Background") look=look with {Background=image};
                var preview=new AuthenticationView();
                preview.ShowDesignPreview(look);
                new Window {Title="Login page preview",Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,
                    Width=Math.Min(850,SystemParameters.WorkArea.Width),Height=Math.Min(720,SystemParameters.WorkArea.Height),Content=preview}.ShowDialog();
            };
            settings.OpenCompany=()=>
            {
                viewModel.SelectedModule=viewModel.Modules.Single(x=>x.Code=="company");
                return Task.CompletedTask;
            };
        }
        if (catalog is not null) catalog.SessionExpired += async () => await authentication.CheckSessionAsync(lifetime.Token);
        if (security is not null) security.SessionExpired+=async ()=>await authentication.CheckSessionAsync(lifetime.Token);
        viewModel.NavigationGuard = target =>
            (securityService is null || viewModel.CanNavigate(target)) &&
            (viewModel.SelectedModule.Code.StartsWith("customer-import",StringComparison.Ordinal)==false || CustomerImportPanel.CanLeave()) &&
            (viewModel.SelectedModule.Code != "company" || target.Code == "company" || CompanyPanel.ConfirmDiscard()) &&
            (viewModel.SelectedModule.Code != "customer" || target.Code == "customer" || CustomerPanel.ConfirmDiscard()) &&
            (viewModel.SelectedModule.Code is not ("category" or "product") || CatalogPanel.ConfirmDiscard()) &&
            (viewModel.SelectedModule.Code!="users" || SecurityPanel.CanLeave()) &&
            (viewModel.SelectedModule.Code!="settings" || settings?.CanLeave()!=false);
        if(customers is not null) customers.SessionExpired += async () => await authentication.CheckSessionAsync(lifetime.Token);
        viewModel.PropertyChanged += async (_, e) =>
        {
            if (e.PropertyName != nameof(ShellViewModel.SelectedModule)) return;
            var isCompany = viewModel.SelectedModule.Code == "company";
            var isCustomer = viewModel.SelectedModule.Code == "customer";
            CompanyPanel.Visibility = isCompany ? Visibility.Visible : Visibility.Collapsed;
            CustomerPanel.Visibility = isCustomer ? Visibility.Visible : Visibility.Collapsed;
            var isCatalog = viewModel.SelectedModule.Code is "category" or "product";
            var isUnitBrand = viewModel.SelectedModule.Code is "unit" or "brand";
            var isTax=TaxModule(viewModel.SelectedModule.Code) is not null;
            var isNumbering=NumberingModule(viewModel.SelectedModule.Code) is not null;
            var isSales=viewModel.SelectedModule.Code=="invoice";
            var isEnvelope=viewModel.SelectedModule.Code=="envelope-printing";
            var isLedger=viewModel.SelectedModule.Code=="customer-ledger";
            var isSecurity=viewModel.SelectedModule.Code=="users";
            var isSettings=viewModel.SelectedModule.Code=="settings";
            var isBackup=viewModel.SelectedModule.Code=="backup";
            var isBusiness=viewModel.SelectedModule==viewModel.Dashboard && dashboardAccess.Allows("BusinessDashboard.View") &&
                businessDashboard is not null;
            var dashboardTarget=dashboardNavigation;
            dashboardNavigation=null;
            var importCode=viewModel.SelectedModule.Code;
            var isImport=importCode.StartsWith("customer-import",StringComparison.Ordinal);
            var importBatch=requestedImportBatch;
            requestedImportBatch=null;
            CustomerImportPanel.Visibility=isImport?Visibility.Visible:Visibility.Collapsed;
            CatalogPanel.Visibility = isCatalog ? Visibility.Visible : Visibility.Collapsed;
            UnitBrandPanel.Visibility = isUnitBrand ? Visibility.Visible : Visibility.Collapsed;
            TaxPanel.Visibility=isTax?Visibility.Visible:Visibility.Collapsed;
            NumberingPanel.Visibility=isNumbering?Visibility.Visible:Visibility.Collapsed;
            SalesPanel.Visibility=isSales?Visibility.Visible:Visibility.Collapsed;
            EnvelopePanel.Visibility=isEnvelope?Visibility.Visible:Visibility.Collapsed;
            envelope?.Open(isEnvelope);
            CustomerLedgerPanel.Visibility=isLedger?Visibility.Visible:Visibility.Collapsed;
            CustomerLedgerPanel.SetOpen(isLedger);
            SecurityPanel.Visibility=isSecurity?Visibility.Visible:Visibility.Collapsed;
            SettingsPanel.Visibility=isSettings?Visibility.Visible:Visibility.Collapsed;
            BackupPanel.Visibility=isBackup?Visibility.Visible:Visibility.Collapsed;
            PlannedPanel.Visibility = isCompany || isCustomer || isCatalog || isSecurity || isSettings || isBackup || isBusiness || isUnitBrand || isTax || isNumbering || isSales || isEnvelope || isLedger || isImport ? Visibility.Collapsed : Visibility.Visible;
            if(isBusiness && authentication.Page==AuthenticationPage.Shell) _=BusinessDashboardPanel.OpenAsync();
            else BusinessDashboardPanel.Close();
            if(isSales && authentication.Page==AuthenticationPage.Shell && sales is not null) await sales.OpenAsync();
            else sales?.Clear();
            if(isNumbering && authentication.Page==AuthenticationPage.Shell) await OpenNumberingAsync();
            else numbering?.Clear();
            if(isTax && authentication.Page==AuthenticationPage.Shell) await OpenTaxAsync();
            else tax?.Clear();
            if (!isUnitBrand) unitBrand?.Clear();
            else if (authentication.Page == AuthenticationPage.Shell && unitBrand is not null)
                await unitBrand.OpenAsync(viewModel.SelectedModule.Code == "brand");
            if (!isCatalog) catalog?.Clear();
            else if (authentication.Page == AuthenticationPage.Shell && catalog is not null)
                await catalog.OpenModuleAsync(viewModel.SelectedModule.Code == "product");
            if(isSecurity && authentication.Page==AuthenticationPage.Shell && security is not null) await security.ActivateAsync();
            else if(!isSecurity) security?.Clear();
            if(isSettings && authentication.Page==AuthenticationPage.Shell && settings is not null) await settings.ActivateAsync();
            else if(!isSettings) settings?.Clear();
            if (isCompany && authentication.Page == AuthenticationPage.Shell && companies is not null && !companies.EditorVisible)
                await companies.RefreshAsync();
            if (isCustomer && authentication.Page == AuthenticationPage.Shell && customers is not null && !customers.EditorOpen)
                await customers.RefreshAsync();
            if(isImport && authentication.Page==AuthenticationPage.Shell)
            {
                await CustomerImportPanel.OpenAsync(importCode);
                if(importBatch is Guid batch && viewModel.SelectedModule.Code==importCode)
                    await CustomerImportPanel.OpenHistoryBatchAsync(batch);
            }
            if(dashboardTarget is { } shortcut && authentication.Page==AuthenticationPage.Shell)
            {
                if(isSales && shortcut.Data is {} range && sales is not null && viewModel.SelectedModule.Code=="invoice")
                {
                    sales.From=range.From.ToDateTime(TimeOnly.MinValue);
                    sales.To=range.To.ToDateTime(TimeOnly.MinValue);
                    if(shortcut.Selection?.Id is Guid buyer)
                        sales.Customer=sales.Customers.FirstOrDefault(choice=>choice.Id==buyer);
                }
                if(isCustomer && shortcut.Selection?.Id is Guid customer && customers is not null &&
                    viewModel.SelectedModule.Code=="customer") await customers.OpenDashboardCustomerAsync(customer);
                if(isCatalog && shortcut.Target=="catalog" && shortcut.Selection?.Id is Guid product && catalog is not null &&
                    viewModel.SelectedModule.Code=="product") await catalog.OpenDashboardProductAsync(product);
                if(isSettings && shortcut.Target=="settings" && settings is not null && viewModel.SelectedModule.Code=="settings")
                    settings.Section=settings.Sections.FirstOrDefault(section=>section.Name==SettingsRegistry.BusinessDashboard)??settings.Section;
                if(isLedger && viewModel.SelectedModule.Code=="customer-ledger")
                    CustomerLedgerPanel.OpenDashboardSelection(shortcut.Target switch
                    {
                        "cheques"=>CustomerLedgerAction.Cheques,"outstanding"=>CustomerLedgerAction.Outstanding,
                        "receipts"=>CustomerLedgerAction.ReceiptHistory,"approvals"=>CustomerLedgerAction.RefundRequests,
                        _=>CustomerLedgerAction.Statement
                    },shortcut.Selection);
            }
        };
        if (companies is not null)
        {
            if(settings is not null && sales is not null) settings.PreviewTemplate=sales.PreviewCompanyTemplateAsync;
            companies.PropertyChanged += async (_,e) =>
            {
                if(e.PropertyName==nameof(CompanyViewModel.CurrentCompany) && settings is not null)
                    settings.CompanyLabel=companies.CurrentCompany;
                if(e.PropertyName != nameof(CompanyViewModel.CurrentCompanyId)) return;
                void ClearCompanyViews() { customers?.Clear(); catalog?.Clear(); unitBrand?.Clear(); tax?.Clear(); numbering?.Clear(); sales?.Clear(); }
                if(Dispatcher.CheckAccess()) ClearCompanyViews();else await Dispatcher.InvokeAsync(ClearCompanyViews);
                if(wasSignedIn && authentication.Page==AuthenticationPage.Shell)
                {
                    await RefreshAccessAsync();
                    await RefreshSettingsAsync();
                    if (viewModel.SelectedModule.Code is "unit" or "brand" && unitBrand is not null)
                        await unitBrand.OpenAsync(viewModel.SelectedModule.Code == "brand");
                    await OpenTaxAsync();
                    await OpenNumberingAsync();
                    if(viewModel.SelectedModule.Code=="invoice" && sales is not null) await sales.OpenAsync();
                }
            };
            companies.SessionExpired += async () => await authentication.CheckSessionAsync(lifetime.Token);
            CurrentCompanyIndicator.SetBinding(System.Windows.Controls.TextBlock.TextProperty,
                new System.Windows.Data.Binding(nameof(CompanyViewModel.CurrentCompanyName)) { Source = companies });
            authentication.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(AuthenticationViewModel.Page)) return;
                Dispatcher.BeginInvoke(new Action(async () =>
                {
                if (authentication.Page == AuthenticationPage.Shell && !wasSignedIn)
                {
                    wasSignedIn = true;
                    await RefreshAccessAsync();
                    await RefreshSettingsAsync();
                    await companies.RefreshCurrentAsync();
                    var before=viewModel.SelectedModule;
                    viewModel.ApplyLandingPage(dashboardAccess.Allows("BusinessDashboard.View")?"Dashboard":
                        SettingsDisplay.Current.Get(SettingsRegistry.LandingPage));
                    if(viewModel.SelectedModule==before && before==viewModel.Dashboard &&
                        dashboardAccess.Allows("BusinessDashboard.View") && businessDashboard is not null)
                    {
                        PlannedPanel.Visibility=Visibility.Collapsed;
                        _=BusinessDashboardPanel.OpenAsync();
                    }
                    if(viewModel.SelectedModule!=before) return;
                    if (viewModel.SelectedModule.Code == "company") await companies.RefreshAsync();
                    if (viewModel.SelectedModule.Code == "customer" && customers is not null) await customers.RefreshAsync();
                    if (viewModel.SelectedModule.Code is "category" or "product" && catalog is not null)
                        await catalog.OpenModuleAsync(viewModel.SelectedModule.Code == "product");
                    if (viewModel.SelectedModule.Code=="users" && security is not null) await security.ActivateAsync();
                    if (viewModel.SelectedModule.Code=="settings" && settings is not null) await settings.ActivateAsync();
                }
                else if (authentication.Page != AuthenticationPage.Shell)
                {
                    BusinessDashboardPanel.Close();
                    closingShortcutYear=null;
                    numbering?.EndClosingSession();
                    wasSignedIn = false;
                    accessRequest++;
                    settingsRequest++;
                    ApplyAccess(AccessSnapshot.Denied);
                    SettingsDisplay.Instance.Apply(ResolvedSettings.Empty);
                    viewModel.RefreshDisplay();
                    companies.Clear();
                    customers?.Clear();
                    catalog?.Clear();
                    unitBrand?.Clear();
                    tax?.Clear();
                    numbering?.Clear();
                    sales?.Clear();
                    security?.Clear();
                    settings?.Clear();
                }
                }));
            };
        }
        DiagnosticsStatus.DataContext = authentication;
        authentication.Lifetime.ShutdownStarted += () => IsEnabled = false;
        KeyDown += (_, e) =>
        {
            if(e.Key!=System.Windows.Input.Key.Escape || authentication.Busy || authentication.Lifetime.IsStopping) return;
            if(authentication.Page==AuthenticationPage.Shell && viewModel.SelectedModule!=viewModel.Dashboard)
            {
                e.Handled=true;
                viewModel.NavigateCommand.Execute(viewModel.Dashboard);
            }
            else if(AuthenticationPanel.TryCancelFromKeyboard()) e.Handled=true;
            else if(authentication.Page==AuthenticationPage.Login)
            {
                e.Handled=true;
                if(MessageBox.Show(this,"Exit GTS Billing?","GTS Billing",MessageBoxButton.YesNo,MessageBoxImage.Question,
                    MessageBoxResult.No)==MessageBoxResult.Yes) Close();
            }
        };
        Closing += async (_, e) =>
        {
            if (authentication.Lifetime.IsStopped) return;
            e.Cancel = true;
            if (closingRequested) return;
            if(!CustomerImportPanel.CanEndSession()) return;
            if (companies?.HasUnsavedChanges == true && !companies.Busy && companies.PresentationEditor?.Busy!=true && !CompanyPanel.ConfirmDiscard()) return;
            if (customers?.Dirty == true && !customers.Busy && !CustomerPanel.ConfirmDiscard()) return;
            if (catalog?.Dirty == true && !catalog.Busy && !CatalogPanel.ConfirmDiscard()) return;
            if (security?.Dirty==true && !security.Busy && !SecurityPanel.CanLeave()) return;
            if (settings?.HasUnsavedChanges==true && !settings.Busy && !settings.CanLeave()) return;
            closingRequested = true;
            IsEnabled = false;
            try { await authentication.Lifetime.ShutdownAsync(); }
            catch
            {
                MessageBox.Show("GTS Billing is waiting for active operations. Exclusive ownership is retained.",
                    "GTS Billing", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            if (authentication.Lifetime.IsStopped && IsLoaded) Close();
        };
        AuthenticationPanel.Attach(authentication, location, lifetime.Token);
        authentication.PropertyChanged += (_, _) => RefreshShell();
        Activated += async (_, _) =>
        {
            await authentication.CheckSessionAsync(lifetime.Token);
            if(authentication.Page==AuthenticationPage.Shell) await RefreshAccessAsync();
        };
        Closed += (_, _) =>
        {
            lifetime.Cancel();
            authentication.ForgetCodes();
        };
        RefreshShell();

        void ApplyAccess(AccessSnapshot value)
        {
            dashboardAccess=value;
            BusinessDashboardPanel.SetAccess(value);
            SettingsPanel.DatabaseBackupButton.Visibility=backupManagement is not null && value.CanNavigate("backup")
                ?Visibility.Visible:Visibility.Collapsed;
            companies?.SetAccess(value);
            customers?.SetAccess(value);
            catalog?.SetAccess(value);
            unitBrand?.SetAccess(value);
            tax?.SetAccess(value);
            numbering?.SetAccess(value);
            CustomerLedgerPanel.OpenFinancialYearClosing=numbering is not null &&
                value.Allows("FinancialYear.View") && value.Allows("CustomerLedger.View") &&
                value.Allows("CustomerLedger.ViewFinancials") ? CustomerLedgerPanelClosing : null;
            sales?.SetAccess(value);
            envelope?.SetAccess(value);
            CustomerLedgerPanel.SetAccess(value);
            CustomerLedgerPanel.RefreshWorkspaceNavigation();
            security?.SetAccess(value);
            settings?.SetAccess(value);
            viewModel.SetAccess(value);
            CustomerImportPanel.SetAccess(value);
            RefreshLedgerMenu(viewModel);
        }

        static TaxMaster? TaxModule(string code)=>code switch
        {
            "hsnsac"=>TaxMaster.Classifications,"tax"=>TaxMaster.Rates,"taxassignments"=>TaxMaster.Assignments,_=>null
        };
        static NumberingMaster? NumberingModule(string code)=>code switch
        {
            "financialyear"=>NumberingMaster.Years,"documentseries"=>NumberingMaster.Series,_=>null
        };
        async Task OpenNumberingAsync()
        {
            if(numbering is null || NumberingModule(viewModel.SelectedModule.Code) is not NumberingMaster master) return;
            NumberingPanel.ConfigureColumns(master);
            var shortcut=closingShortcutYear;
            closingShortcutYear=null;
            await numbering.OpenAsync(master);
            if(master==NumberingMaster.Years && shortcut is Guid year && viewModel.SelectedModule.Code=="financialyear")
                await numbering.OpenClosingForYearAsync(year);
        }
        async Task OpenTaxAsync()
        {
            if(tax is null || TaxModule(viewModel.SelectedModule.Code) is not TaxMaster master) return;
            TaxPanel.ConfigureColumns(master);
            await tax.OpenAsync(master);
        }

        async Task RefreshAccessAsync()
        {
            if(securityService is null || authentication.Lifetime.IsStopping || authentication.Page!=AuthenticationPage.Shell) return;
            var version=++accessRequest;
            try
            {
                var result=await Task.Run(()=>securityService.ExecuteAsync(new(SecurityAction.Access),ct:lifetime.Token),lifetime.Token);
                if(version!=accessRequest || authentication.Page!=AuthenticationPage.Shell) return;
                ApplyAccess(result.Access ?? AccessSnapshot.Denied);
                if(result.Outcome==CompanyOutcome.SessionRequired) await authentication.CheckSessionAsync(lifetime.Token);
            }
            catch(OperationCanceledException) { }
        }

        async Task RefreshSettingsAsync()
        {
            if(settingsService is null || authentication.Lifetime.IsStopping || authentication.Page!=AuthenticationPage.Shell) return;
            var request=++settingsRequest;
            try
            {
                var result=await Task.Run(()=>settingsService.ExecuteAsync(new(SettingsAction.Runtime),lifetime.Token),lifetime.Token);
                if(request!=settingsRequest || authentication.Page!=AuthenticationPage.Shell || result.Runtime is null) return;
                SettingsDisplay.Instance.Apply(result.Runtime);
                companies?.RefreshDisplay();
                catalog?.RefreshDisplay();
                viewModel.RefreshDisplay();
            }
            catch(OperationCanceledException) { }
        }
    }

    private void RefreshShell()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(RefreshShell));
            return;
        }
        var signedIn = authentication.Page == AuthenticationPage.Shell && !authentication.Lifetime.IsStopping;
        if(!signedIn || authentication.Busy) AccountMenu.IsSubmenuOpen=false;
        BillingShell.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
        BillingShell.IsEnabled = !authentication.Busy;
        AuthenticationPanel.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;
        Regenerate.Visibility = authentication.CanRegenerate ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void NotifyBackupFinished(BackupRun run)
    {
        if(run.Type!="Automatic") return;
        _=Dispatcher.InvokeAsync(()=>BackupWarning.Text=run.Status=="Succeeded"?"":"Automatic backup needs attention. See Backup Management history.");
    }

    private void OpenNavigationSubmenu(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is System.Windows.Controls.MenuItem { IsEnabled: true, HasItems: true, IsSubmenuOpen: false } item)
            item.SetCurrentValue(System.Windows.Controls.MenuItem.IsSubmenuOpenProperty, true);
    }

    private void PlaceNavigationSubmenu(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item || !ReferenceEquals(e.Source, item) ||
            item.Template?.FindName("PART_Popup", item) is not System.Windows.Controls.Primitives.Popup popup)
            return;

        popup.SetCurrentValue(System.Windows.Controls.Primitives.Popup.PlacementProperty,
            (ReferenceEquals(item,AccountMenu)?Dock.Top:DockPanel.GetDock(NavigationHost)) switch
            {
                Dock.Left => System.Windows.Controls.Primitives.PlacementMode.Right,
                Dock.Right => System.Windows.Controls.Primitives.PlacementMode.Left,
                _ => System.Windows.Controls.Primitives.PlacementMode.Bottom
            });
    }

    private void ApplyNavigationPosition()
    {
        var position=SettingsDisplay.Current.Get(SettingsRegistry.NavigationPosition);
        var dock=position switch {"LEFT_NAVIGATION"=>Dock.Left,"RIGHT_NAVIGATION"=>Dock.Right,_=>Dock.Top};
        var top=dock==Dock.Top;
        NavigationHost.SetResourceReference(Border.BackgroundProperty,top?"Shell.LoginHeader":"Palette.Surface");
        NavigationHost.BorderThickness=top?new Thickness(0):new Thickness(0,0,0,1);
        NavigationHost.Padding=top?new Thickness(4,0,4,3):new Thickness(12,4,12,4);
        NavigationMenu.SetResourceReference(Control.ForegroundProperty,top?"Shell.LoginHeaderText":"Palette.Text");
        DockPanel.SetDock(NavigationHost,dock);
        NavigationHost.Width=dock switch
        {
            Dock.Left=>LeftNavigationScroll.Visibility==Visibility.Visible?236:58,
            Dock.Right=>180,
            _=>double.NaN
        };
        ToggleNavigation.Visibility=dock==Dock.Right?Visibility.Visible:Visibility.Collapsed;
        LeftNavigation.Visibility=dock==Dock.Left?Visibility.Visible:Visibility.Collapsed;
        CustomerLedgerPanel.ShowWorkspaceMenu(dock==Dock.Left && LeftNavigationScroll.Visibility!=Visibility.Visible);
        NavigationMenu.Visibility=dock==Dock.Left?Visibility.Collapsed:Visibility.Visible;
        ToggleNavigation.Content="Hide navigation";
        var panel=new FrameworkElementFactory(top?typeof(WrapPanel):typeof(StackPanel));
        NavigationMenu.ItemsPanel=new ItemsPanelTemplate(panel);
        QueueLeftNavigationRefresh();
    }

    private void ApplyShellLoginColors()
    {
        SetColors("Shell.LoginHeader","Primary",SystemColors.ControlBrush,SystemColors.ControlTextBrush);
        SetColors("Shell.LoginHighlight","Secondary",SystemColors.HighlightBrush,SystemColors.HighlightTextBrush);

        void SetColors(string key,string loginKey,System.Windows.Media.Brush systemFill,System.Windows.Media.Brush systemText)
        {
            var color=(System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(loginPresentation.Get(loginKey));
            Resources[key]=SystemParameters.HighContrast?systemFill:new System.Windows.Media.SolidColorBrush(color);
            Resources[key+"Text"]=SystemParameters.HighContrast?systemText:AuthenticationView.Contrast(color);
        }
    }

    private void ToggleLeftNavigationClicked(object sender,RoutedEventArgs e)
    {
        var expand=LeftNavigationScroll.Visibility!=Visibility.Visible;
        LeftNavigationScroll.Visibility=LeftNavigationCompany.Visibility=expand?Visibility.Visible:Visibility.Collapsed;
        CustomerLedgerPanel.ShowWorkspaceMenu(!expand);
        NavigationHost.Width=expand?236:58;
    }

    private void QueueLeftNavigationRefresh()
    {
        if (LeftNavigation.Visibility!=Visibility.Visible || leftNavigationRefreshPending) return;
        leftNavigationRefreshPending=true;
        Dispatcher.InvokeAsync(()=>
        {
            leftNavigationRefreshPending=false;
            if (LeftNavigation.Visibility==Visibility.Visible && DataContext is ShellViewModel model)
                RefreshLeftNavigation(model);
        });
    }

    private void RefreshLedgerMenu(ShellViewModel model)
    {
        CustomerLedgerMenuHeader.Items.Clear();
        var module=model.TransactionMenu.FirstOrDefault(entry=>entry.Module.Code=="customer-ledger")?.Module;
        if(module is not null && model.CanNavigate(module))
        {
            foreach(var destination in CustomerLedgerPanel.Destinations().Where(item=>item.Section.Visibility==Visibility.Visible))
            {
                var item=new MenuItem {Header=destination.Caption,IsCheckable=true,Style=(Style)Resources["ShellMenuItem"],
                    IsChecked=model.SelectedModule==module && CustomerLedgerPanel.SelectedSection==destination.Action};
                item.Click+=(_,_) =>
                {
                    if(CustomerLedgerPanel.NavigationBusy) return;
                    model.NavigateCommand.Execute(module);
                    if(model.SelectedModule==module) CustomerLedgerPanel.SelectSection(destination.Action);
                };
                CustomerLedgerMenuHeader.Items.Add(item);
            }
            if(CustomerLedgerPanel.OpenFinancialYearClosing is not null)
            {
                var closing=new MenuItem {Header="Financial Year Closing",Style=(Style)Resources["ShellMenuItem"]};
                closing.Click+=(_,_)=>CustomerLedgerPanel.OpenFinancialYearClosing?.Invoke();
                CustomerLedgerMenuHeader.Items.Add(closing);
            }
        }
        CustomerLedgerMenuHeader.Visibility=CustomerLedgerMenuHeader.HasItems?Visibility.Visible:Visibility.Collapsed;
    }

    private void RefreshLeftNavigation(ShellViewModel model)
    {
        var expanded=LeftNavigationItems.Children.OfType<Expander>()
            .Where(section=>section.IsExpanded).Select(section=>section.Tag).ToHashSet();
        var ledgerExpanded=expanded.Contains("customer-ledger");
        Expander? ledgerNavigation=null;
        LeftNavigationItems.Children.Clear();

        Button Page(string title,PlannedModule module,bool nested,bool? selection=null)
        {
            var selected=selection??module==model.SelectedModule;
            var button=new Button
            {
                Content=new TextBlock {Text=selected?$"●  {title}":title,TextWrapping=TextWrapping.Wrap},
                Command=model.NavigateCommand,CommandParameter=module,
                HorizontalContentAlignment=HorizontalAlignment.Left,
                Padding=new Thickness(nested?24:8,5,8,5),
                Margin=new Thickness(0,1,0,1),
                BorderThickness=new Thickness(0),
                FontWeight=selected?FontWeights.SemiBold:FontWeights.Normal
            };
            System.Windows.Automation.AutomationProperties.SetName(button,title);
            button.SetResourceReference(BackgroundProperty,selected?"Palette.InvoiceHeading":"Palette.Surface");
            return button;
        }

        void Section(string key,string title,IReadOnlyList<ShellMenuEntry> entries)
        {
            if (entries.Count==0) return;
            var pages=new StackPanel();
            foreach (var entry in entries)
            {
                if(entry.Module.Code!="customer-ledger")
                {
                    var button=Page(entry.Title,entry.Module,true);
                    if(key=="customer-import-center")
                    {
                        var selected=model.SelectedModule==entry.Module;
                        BillingIcon.Set(button,selected?$"●  {entry.Title}":entry.Title,entry.Icon);
                        if(!SystemParameters.HighContrast)
                        {
                            button.SetResourceReference(BackgroundProperty,selected?"Palette.InvoiceAccent":"Palette.ShellHeader");
                            button.Foreground=System.Windows.Media.Brushes.White;
                        }
                    }
                    pages.Children.Add(button);
                    continue;
                }
                var ledgerPages=new StackPanel();
                var useLedgerColors=!SystemParameters.HighContrast;
                var navy=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(20,37,59));
                var selectedBlue=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(41,76,121));
                void AddLedgerPage(string caption,string icon,CustomerLedgerAction? action)
                {
                    var selected=action is not null && model.SelectedModule==entry.Module && CustomerLedgerPanel.SelectedSection==action;
                    var button=Page(caption,entry.Module,true,selected);
                    BillingIcon.Set(button,caption,icon);
                    if(useLedgerColors)
                    {
                        button.Background=selected?selectedBlue:navy;
                        button.Foreground=System.Windows.Media.Brushes.White;
                    }
                    button.ToolTip=caption;
                    button.Command=null;
                    button.Click+=(_,_)=>
                    {
                        if(CustomerLedgerPanel.NavigationBusy) return;
                        if(action is null)
                        {
                            CustomerLedgerPanel.OpenFinancialYearClosing?.Invoke();
                            return;
                        }
                        model.NavigateCommand.Execute(entry.Module);
                        if(model.SelectedModule==entry.Module) CustomerLedgerPanel.SelectSection(action.Value);
                    };
                    ledgerPages.Children.Add(button);
                    if(selected) button.Loaded+=(_,_)=>button.BringIntoView();
                }
                foreach(var destination in CustomerLedgerPanel.Destinations().Where(item=>item.Section.Visibility==Visibility.Visible))
                    AddLedgerPage(destination.Caption,destination.Icon,destination.Action);
                if(CustomerLedgerPanel.OpenFinancialYearClosing is not null)
                    AddLedgerPage("Financial Year Closing","\uE787",null);
                if(ledgerPages.Children.Count==0) continue;
                var ledgerHeader=new StackPanel {Orientation=Orientation.Horizontal};
                ledgerHeader.Children.Add(new TextBlock {Text="\uE8F1",FontFamily=new System.Windows.Media.FontFamily("Segoe MDL2 Assets"),Margin=new Thickness(0,0,8,0)});
                ledgerHeader.Children.Add(new TextBlock {Text=entry.Title,FontWeight=FontWeights.SemiBold});
                ledgerNavigation=new Expander {Tag="customer-ledger",Header=ledgerHeader,Content=ledgerPages,
                    Margin=new Thickness(0,3,0,3),HorizontalContentAlignment=HorizontalAlignment.Stretch,
                    IsExpanded=ledgerExpanded || model.SelectedModule==entry.Module};
                if(useLedgerColors)
                {
                    ledgerNavigation.Background=navy;
                    ledgerNavigation.Foreground=System.Windows.Media.Brushes.White;
                }
            }
            if(pages.Children.Count==0) return;
            var section=new Expander
            {
                Tag=key,Header=title,Content=pages,HorizontalContentAlignment=HorizontalAlignment.Stretch,
                IsExpanded=expanded.Contains(key) || entries.Any(entry=>entry.Module==model.SelectedModule),
                Margin=new Thickness(0,3,0,3)
            };
            if(key=="customer-import-center" && !SystemParameters.HighContrast)
            {
                section.SetResourceReference(BackgroundProperty,"Palette.ShellHeader");
                section.Foreground=System.Windows.Media.Brushes.White;
            }
            LeftNavigationItems.Children.Add(section);
        }

        LeftNavigationItems.Children.Add(Page(model.Dashboard.Caption,model.Dashboard,false));
        Section("master",model.MasterCaption,model.MasterMenu);
        Section("transactions",model.TransactionCaption,model.TransactionMenu);
        if(ledgerNavigation is not null) LeftNavigationItems.Children.Add(ledgerNavigation);
        if (model.CanSeeReports) LeftNavigationItems.Children.Add(Page(model.ReportsCaption,model.Reports,false));
        Section("printing",model.PrintingCaption,model.PrintingMenu);
        Section("customer-import-center","Data Import & Migration",model.ImportMenu);
        Section("administration",model.AdministrationCaption,model.AdministrationMenu);
    }

    private void ToggleNavigationClicked(object sender,RoutedEventArgs e)
    {
        var expanded=NavigationMenu.Visibility!=Visibility.Visible;
        NavigationMenu.Visibility=expanded?Visibility.Visible:Visibility.Collapsed;
        ToggleNavigation.Content=expanded?"Hide navigation":"☰";
        NavigationHost.Width=expanded?180:58;
    }

    private async void RegenerateClicked(object sender, RoutedEventArgs e)
    {
        if(!CustomerImportPanel.CanEndSession()) return;
        if (!CompanyPanel.ConfirmDiscard()) return;
        if (!CustomerPanel.ConfirmDiscard()) return;
        if (!CatalogPanel.ConfirmDiscard()) return;
        if (!SecurityPanel.CanLeave()) return;
        if (SettingsPanel.DataContext is SettingsViewModel { IsOpen:true } settings && !settings.CanLeave()) return;
        await authentication.BeginRegenerationAsync(lifetime.Token);
    }
    private void ChangePasswordClicked(object sender,RoutedEventArgs e)
    {
        if(!CustomerImportPanel.CanEndSession()) return;
        if(CompanyPanel.ConfirmDiscard() && CustomerPanel.ConfirmDiscard() && CatalogPanel.ConfirmDiscard() && SecurityPanel.CanLeave() &&
            (SettingsPanel.DataContext is not SettingsViewModel { IsOpen:true } settings || settings.CanLeave()))
            authentication.BeginPasswordChange();
    }
    private async void LogoutClicked(object sender, RoutedEventArgs e)
    {
        if(!CustomerImportPanel.CanEndSession()) return;
        if (CompanyPanel.DataContext is CompanyViewModel { HasUnsavedChanges: true, Busy: false } company &&
            company.PresentationEditor?.Busy!=true && !CompanyPanel.ConfirmDiscard()) return;
        if (CustomerPanel.DataContext is CustomerViewModel { Dirty: true, Busy: false } && !CustomerPanel.ConfirmDiscard()) return;
        if (CatalogPanel.DataContext is CatalogViewModel { Dirty: true, Busy: false } && !CatalogPanel.ConfirmDiscard()) return;
        if (SecurityPanel.DataContext is SecurityAdministrationViewModel { Dirty:true, Busy:false } && !SecurityPanel.CanLeave()) return;
        if (SettingsPanel.DataContext is SettingsViewModel { HasUnsavedChanges:true, Busy:false } settings && !settings.CanLeave()) return;
        try { await authentication.LogoutAsync(); }
        catch
        {
            MessageBox.Show("GTS Billing could not finish logout safely. Exclusive ownership is retained.",
                "GTS Billing", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
