using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GTS.Billing.Application;

namespace GTS.Billing.Presentation.Wpf;

public sealed record PlannedModule(string Code, string Title)
{
    public string Status => Code is "dashboard" or "company" or "customer" or "category" or "product" or "unit" or "brand" or "hsnsac" or "tax" or "taxassignments" or "financialyear" or "documentseries" or "invoice" or "customer-ledger" or "users" or "settings" ? "Available" : "Planned";
    public string Description => Status == "Available" || Code.StartsWith("customer-import",StringComparison.Ordinal) ? Title :
        $"{Title} is planned. No business workflow is implemented for this module.";
    public string Caption=>Code switch
    {
        "financialyear"=>SettingsDisplay.Text("Numbering.YearTitle",Title),
        "documentseries"=>SettingsDisplay.Text("Numbering.SeriesTitle",Title),
        "invoice"=>SettingsDisplay.Text("Sales.Title","Sales Invoice"),
        _=>NavigationCaption
    };
    private string NavigationCaption=>SettingsDisplay.Text("Navigation."+(Code switch
    {
        "company"=>"CompanyMaster","customer"=>"CustomerMaster","category"=>"CategoryMaster","product"=>"ProductMaster","unit"=>"UnitMaster",
        "brand"=>"BrandMaster",
        "hsnsac"=>"HsnSacMaster","taxassignments"=>"TaxAssignments",
        "tax"=>"TaxMaster","price"=>"PriceList","payment"=>"PaymentTerms","users"=>"UserManagement",
        _=>char.ToUpperInvariant(Code[0])+Code[1..]
    }),Title);
}

public sealed record ShellMenuEntry(PlannedModule Module, IRelayCommand<PlannedModule> Navigate)
{
    public string Title => ConfigurationModule.MenuCaption(SettingsDisplay.Current,Module.Code,Module.Caption);
    public string Icon=>Module.Code switch
    {
        "company"=>"\uE821","envelope-printing"=>"\uE715",
        "customer" or "users"=>"\uE716",
        "category"=>"\uE8F1",
        "product"=>"\uE7B8",
        "unit"=>"\uECC6",
        "brand"=>"\uE8EC",
        "hsnsac" or "documentseries"=>"\uE8FD",
        "tax" or "taxassignments" or "price"=>"\uE8EF",
        "financialyear"=>"\uE787",
        "payment"=>"\uE8C7",
        "credit"=>"\uE710",
        "debit"=>"\uE738",
        "backup"=>"\uE8B7",
        "customer-import"=>"\uE8B5","customer-import-template"=>"\uE896","customer-import-history"=>"\uE81C",
        "settings"=>"\uE713",
        _=>"\uE8A5"
    };
}

public sealed class ShellViewModel : ObservableObject
{
    private AccessSnapshot access=AccessSnapshot.Denied;
    private readonly ShellMenuEntry[] masters;
    private readonly ShellMenuEntry[] transactions;
    private readonly ShellMenuEntry[] printing;
    private readonly ShellMenuEntry[] administration;
    public IReadOnlyList<PlannedModule> Modules=>ModuleCatalog;
    internal static IReadOnlyList<PlannedModule> ModuleCatalog
    {
        get;
    } = Array.AsReadOnly(new[]
    {
        new PlannedModule("dashboard", "Dashboard"), new("company", "Company Master"),
        new("customer", "Customer Master"), new("category", "Product Category Master"),
        new("product", "Product / Item Master"), new("unit", "Unit Master"), new("brand", "Brand Master"),
        new("hsnsac","HSN/SAC Master"), new("tax","GST Rate Master"), new("taxassignments","Classification rate assignments"),
        new("financialyear","Financial Year Master"), new("documentseries","Document Series Master"),
        new("price", "Price List"), new("payment", "Payment Terms"), new("quotation", "Quotation"),
        new("proforma", "Proforma Invoice"), new("invoice", "Sales Invoice"), new("retail", "Retail Invoice"),
        new("credit", "Credit Note"), new("debit", "Debit Note"), new("reports", "Reports"),
        new("users", "User Management"), new("backup", "Backup and Restore"), new("settings", "Settings"),
        new("envelope-printing","Envelope Printing"),new("customer-ledger","Customer Ledger"),
        new("customer-import","Import Customers"),new("customer-import-template","Download Templates"),
        new("customer-import-history","Import History")
    });
    private PlannedModule selectedModule;
    public Func<PlannedModule, bool>? NavigationGuard { get; set; }
    public PlannedModule SelectedModule
    {
        get => selectedModule;
        set
        {
            if (!Modules.Contains(value) || value == selectedModule) return;
            if (!(NavigationGuard?.Invoke(value) ?? true))
            {
                OnPropertyChanged(nameof(SelectedModule));
                return;
            }
            if(SetProperty(ref selectedModule,value))
            {
                OnPropertyChanged(nameof(CurrentHeading));OnPropertyChanged(nameof(CurrentDescription));
            }
        }
    }
    public IRelayCommand<PlannedModule> NavigateCommand
    {
        get;
    }
    public PlannedModule Dashboard => Modules[0];
    public PlannedModule Reports => Modules.Single(module => module.Code == "reports");
    public IReadOnlyList<ShellMenuEntry> MasterMenu => Visible("master",masters);
    public IReadOnlyList<ShellMenuEntry> TransactionMenu => Visible("transactions",transactions);
    public IReadOnlyList<ShellMenuEntry> PrintingMenu => Visible("printing",printing);
    public IReadOnlyList<ShellMenuEntry> ImportMenu=>Visible("customer-import-center",imports);
    public bool HasImports=>ImportMenu.Count>0;
    public bool HasPrinting=>PrintingMenu.Count>0;
    public string PrintingCaption=>ConfigurationModule.MenuCaption(SettingsDisplay.Current,"printing","Printing");
    public IReadOnlyList<ShellMenuEntry> AdministrationMenu => Visible("administration",administration);
    public string MasterCaption=>ConfigurationModule.MenuCaption(SettingsDisplay.Current,"master",SettingsDisplay.Text("Navigation.Master","Master"));
    public string TransactionCaption=>ConfigurationModule.MenuCaption(SettingsDisplay.Current,"transactions",SettingsDisplay.Text("Navigation.Transactions","Transactions"));
    public string AdministrationCaption=>ConfigurationModule.MenuCaption(SettingsDisplay.Current,"administration",SettingsDisplay.Text("Navigation.Administration","Administration"));
    public string ReportsCaption=>ConfigurationModule.MenuCaption(SettingsDisplay.Current,"reports",SettingsDisplay.Text("Navigation.Reports","Reports"));
    public bool HasMasters=>MasterMenu.Count>0;
    public bool HasTransactions=>TransactionMenu.Count>0;
    public bool HasAdministration=>AdministrationMenu.Count>0;
    public bool CanSeeReports=>CanNavigate(Reports);
    public bool CanAccessLedgerSection(string permission)=>access.Allows("CustomerLedger."+permission);
    public bool CanAccessReceiptDrafts=>access.Allows("CustomerReceipt.View");
    public bool CanAccessRefunds=>access.Allows("CustomerRefund.View");
    public bool CanAccessFinancialHistory=>access.Allows("RefundAdjustmentHistory.View");
    public bool CanAccessAdjustments=>access.Allows("CustomerAdjustment.View");
    public bool CanAccessAdjustmentReversalApprovals=>access.Allows("CustomerAdjustmentReversal.View") &&
        access.Allows("CustomerAdjustmentReversal.ViewApprovals");
    public bool CanAccessAdjustmentApprovals=>CanAccessAdjustments && access.Allows("CustomerAdjustment.ViewApprovals");
    public bool CanAccessCheques=>access.Allows("CustomerCheque.View") || access.Allows("CustomerRefundInstrument.View");
    public bool CanAccessReceiptHistory=>access.Allows("CustomerReceipt.ViewHistory") && access.Allows("CustomerReceipt.ViewPosted");
    public bool CanAccessAllocations=>access.Allows("CustomerAllocation.View") &&
        (access.Allows("CustomerAllocation.ViewHistory") ||
         access.Allows("CustomerAllocation.ViewAdvance") && access.Allows("CustomerAllocation.ViewOutstanding"));
    public bool CanNavigate(PlannedModule module)=>access.CanNavigate(module.Code) && MenuVisible(module.Code) &&
        (!masters.Any(entry=>entry.Module==module) || MenuVisible("master")) &&
        (!transactions.Any(entry=>entry.Module==module) || MenuVisible("transactions")) &&
        (!printing.Any(entry=>entry.Module==module) || MenuVisible("printing")) &&
        (!administration.Any(entry=>entry.Module==module) || MenuVisible("administration"));
    private bool MenuVisible(string code)=>access.IsSuperAdmin || ConfigurationModule.MenuVisible(SettingsDisplay.Current,code);
    public string CurrentHeading=>SelectedModule.Code=="dashboard"?SettingsDisplay.Current.Get(SettingsRegistry.HomeHeading):SelectedModule.Caption;
    public string CurrentDescription=>SelectedModule.Code=="dashboard"?SettingsDisplay.Current.Get(SettingsRegistry.Welcome):SelectedModule.Description;
    public void RefreshDisplay()
    {
        OnPropertyChanged(nameof(ImportMenu));OnPropertyChanged(nameof(HasImports));
        OnPropertyChanged(nameof(PrintingMenu));OnPropertyChanged(nameof(HasPrinting));OnPropertyChanged(nameof(PrintingCaption));
        OnPropertyChanged(nameof(MasterMenu));OnPropertyChanged(nameof(TransactionMenu));OnPropertyChanged(nameof(AdministrationMenu));
        OnPropertyChanged(nameof(HasMasters));OnPropertyChanged(nameof(HasTransactions));OnPropertyChanged(nameof(HasAdministration));
        OnPropertyChanged(nameof(CanSeeReports));OnPropertyChanged(nameof(MasterCaption));OnPropertyChanged(nameof(TransactionCaption));
        OnPropertyChanged(nameof(AdministrationCaption));OnPropertyChanged(nameof(ReportsCaption));
        if(!CanNavigate(SelectedModule)) SelectedModule=Dashboard;
        OnPropertyChanged(nameof(CurrentHeading));OnPropertyChanged(nameof(CurrentDescription));
    }

    public void ApplyLandingPage(string page)
    {
        var code=page switch
        {
            "Company Master"=>"company","Customer Master"=>"customer","Product Category Master"=>"category",
            "Product Master"=>"product","Settings"=>"settings",_=>"dashboard"
        };
        var target=Modules.Single(x=>x.Code==code);
        if(CanNavigate(target)) SelectedModule=target;
    }

    public void SetAccess(AccessSnapshot value)
    {
        access=value;
        OnPropertyChanged(nameof(ImportMenu));OnPropertyChanged(nameof(HasImports));
        OnPropertyChanged(nameof(PrintingMenu));OnPropertyChanged(nameof(HasPrinting));
        OnPropertyChanged(nameof(MasterMenu));OnPropertyChanged(nameof(TransactionMenu));OnPropertyChanged(nameof(AdministrationMenu));
        OnPropertyChanged(nameof(HasMasters));OnPropertyChanged(nameof(HasTransactions));OnPropertyChanged(nameof(HasAdministration));
        OnPropertyChanged(nameof(CanSeeReports));
        if(!CanNavigate(SelectedModule))
        {
            selectedModule=Dashboard;
            OnPropertyChanged(nameof(SelectedModule));
            OnPropertyChanged(nameof(CurrentHeading));OnPropertyChanged(nameof(CurrentDescription));
        }
    }
    public string DevelopmentWarning => "UNENCRYPTED DEVELOPMENT DATABASE — synthetic data only. Invoicing, accounting and encryption remain planned.";
    public string DatabaseStatus
    {
        get;
    }
    private readonly ShellMenuEntry[] imports;
    public ShellViewModel(string databaseStatus = "No database configured. Explicit development initialization is required.")
    {
        selectedModule = Modules[0];
        DatabaseStatus = databaseStatus;
        NavigateCommand = new RelayCommand<PlannedModule>(module => { if (module is not null && CanNavigate(module)) SelectedModule = module; });
        masters = MenuEntries("company", "customer", "category", "product", "unit", "brand", "hsnsac", "tax", "taxassignments", "financialyear", "documentseries", "price", "payment");
        transactions = MenuEntries("quotation", "proforma", "invoice", "customer-ledger", "retail", "credit", "debit");
        printing = MenuEntries("envelope-printing");
        imports = MenuEntries("customer-import","customer-import-template","customer-import-history");
        administration = MenuEntries("users", "backup", "settings");
    }

    private ShellMenuEntry[] MenuEntries(params string[] codes) =>
        codes.Select(code => new ShellMenuEntry(Modules.Single(module => module.Code == code), NavigateCommand)).ToArray();
    private ShellMenuEntry[] Visible(string group,ShellMenuEntry[] entries)=>MenuVisible(group)?
        entries.Where(x=>CanNavigate(x.Module)).ToArray():[];
}
