using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using GTS.Billing.Application;

namespace GTS.Billing.Presentation.Wpf;

public partial class CustomerLedgerView : UserControl
{
    private CustomerLedgerService? service;
    private CancellationToken lifetime;
    private readonly MasterSearch search=new();
    private AccessSnapshot access=AccessSnapshot.Denied;
    private CustomerLedgerOption? selected;
    private bool open,busy;
    private int generation;
    private int workspaceRevision;
    private int positionRequest;
    private Guid operation=Guid.NewGuid();
    internal event Action? SectionSelected;
    internal Action? OpenFinancialYearClosing {get;set;}
    internal bool NavigationBusy=>busy;
    internal bool ConfirmLeavingForClosing() => !busy && (!open ||
        MessageBox.Show(Window.GetWindow(this),
            "Opening Financial Year Closing leaves the Customer Ledger workspace and clears any unsaved inputs. Continue?",
            "Open Financial Year Closing",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes);

    internal IEnumerable<(string Caption,string Icon,CustomerLedgerAction Action,TabItem Section)> Destinations()
    {
        yield return ("Dashboard","\uE80F",CustomerLedgerAction.Dashboard,DashboardTab);
        yield return ("Statement","\uE8EF",CustomerLedgerAction.Statement,StatementTab);
        yield return ("Opening Balances","\uE823",CustomerLedgerAction.PostOpening,OpeningTab);
        yield return ("Posting History","\uE81C",CustomerLedgerAction.History,HistoryTab);
        yield return ("Receipts","\uE8A5",CustomerLedgerAction.ReceiptDrafts,ReceiptTab);
        yield return ("Cheque Management","\uE8C7",CustomerLedgerAction.Cheques,ChequeTab);
        yield return ("Payment Allocation","\uE8AB",CustomerLedgerAction.AllocationOptions,AllocationTab);
        yield return ("Receipt History","\uE81C",CustomerLedgerAction.ReceiptHistory,ReceiptHistoryTab);
        yield return ("Advance Refunds","\uE7A7",CustomerLedgerAction.RefundDrafts,RefundTab);
        yield return ("Debit/Credit Adjustments","\uE8AB",CustomerLedgerAction.Adjustments,AdjustmentTab);
        yield return ("Pending Approvals","\uE73A",CustomerLedgerAction.RefundRequests,RefundApprovalsTab);
        yield return ("Refund & Adjustment History","\uE81C",CustomerLedgerAction.FinancialHistory,FinancialHistoryTab);
        yield return ("Outstanding & Ageing","\uE9D9",CustomerLedgerAction.Outstanding,OutstandingTab);
    }

    internal void RefreshWorkspaceNavigation()
    {
        WorkspaceDestinations.Items.Clear();
        foreach(var destination in Destinations().Where(item=>item.Section.Visibility==Visibility.Visible))
        {
            var item=new MenuItem {Header=destination.Caption,IsCheckable=true,IsChecked=SelectedSection==destination.Action};
            item.Click+=(_,_)=>SelectSection(destination.Action);
            WorkspaceDestinations.Items.Add(item);
        }
        if(OpenFinancialYearClosing is not null)
        {
            var item=new MenuItem {Header="Financial Year Closing"};
            item.Click+=(_,_)=>OpenFinancialYearClosing?.Invoke();
            WorkspaceDestinations.Items.Add(item);
        }
        WorkspaceDestinations.IsEnabled=WorkspaceDestinations.HasItems;
        UpdateWorkspaceHeader();
    }

    internal void ShowWorkspaceMenu(bool show)=>WorkspaceMenu.Visibility=show?Visibility.Visible:Visibility.Collapsed;

    private void UpdateWorkspaceHeader()
    {
        if(WorkspaceTitle is null || Sections is null) return;
        var caption=Destinations().FirstOrDefault(item=>ReferenceEquals(item.Section,Sections.SelectedItem)).Caption;
        WorkspaceBreadcrumb.Text=caption is null?"Customer Ledger":$"Customer Ledger / {caption}";
        WorkspaceTitle.Text=caption=="Dashboard"?"Customer Ledger Dashboard":caption??"Customer Ledger";
        var scope=ReceiptCompanyCaption?.Invoke();
        WorkspaceScope.Text=Year?.SelectedItem is CustomerLedgerOption year?$"{scope}  •  {year.Label}":scope??"";
    }

    internal CustomerLedgerAction SelectedSection=>Sections.SelectedItem==DashboardTab?CustomerLedgerAction.Dashboard:
        Sections.SelectedItem==OpeningTab?CustomerLedgerAction.PostOpening:
        Sections.SelectedItem==RefundTab?CustomerLedgerAction.RefundDrafts:
        Sections.SelectedItem==AdjustmentTab?CustomerLedgerAction.Adjustments:
        Sections.SelectedItem==RefundApprovalsTab?CustomerLedgerAction.RefundRequests:
        Sections.SelectedItem==StatementTab?CustomerLedgerAction.Statement:
        Sections.SelectedItem==ChequeTab?CustomerLedgerAction.Cheques:
        Sections.SelectedItem==AllocationTab?CustomerLedgerAction.AllocationOptions:
        Sections.SelectedItem==FinancialHistoryTab?CustomerLedgerAction.FinancialHistory:
        Sections.SelectedItem==OutstandingTab?CustomerLedgerAction.Outstanding:
        Sections.SelectedItem==ReceiptHistoryTab?CustomerLedgerAction.ReceiptHistory:
        Sections.SelectedItem==ReceiptTab?CustomerLedgerAction.ReceiptDrafts:CustomerLedgerAction.History;

    public CustomerLedgerView()
    {
        InitializeComponent();
        InitializeAdjustments();
        InitializeFinancialHistory();
        InitializeOutstanding();
        RefundChequeStatus.ItemsSource=new[]{"All","Pending clearance","Effective","Bounced","Cancelled unpaid","Returned"};
        RefundChequeStatus.SelectedIndex=0;
        ClearRefundDraft();
        InitializeRefundApprovals();
        ReceiptModeColumn.ItemsSource=new[]{"Cash","Bank Transfer","UPI","Cheque","Card"};
        ReceiptPayments.ItemsSource=receiptPayments;
        BuildReceiptHistory();
        InitializeDashboard();
        AllocationDate.SelectedDate=DateTime.Today;
        receiptPayments.CollectionChanged+=(_,_)=>UpdateReceiptTotal();
        DependencyPropertyDescriptor.FromProperty(SearchableComboBox.SearchQueryProperty,typeof(SearchableComboBox))
            .AddValueChanged(Customer,(_,_)=>SearchCustomers());
    }

    internal void Configure(CustomerLedgerService? ledger,CancellationToken token)
    {service=ledger;lifetime=token;}

    internal void SetAccess(AccessSnapshot next)
    {
        if(access.EquivalentTo(next)) return;
        access=next;
        Reset();
        ApplyPermissions();
        LoadDashboardOnEntry();
        if(open) _=LoadYearsAsync();
    }

    internal void SetOpen(bool value)
    {
        if(open==value) return;
        open=value;
        Reset();
        ApplyPermissions();
        LoadDashboardOnEntry();
        if(open)
        {
            var preferences=SettingsDisplay.Current;
            AllocationMethod.SelectedIndex=preferences.Get(SettingsRegistry.ReceiptManual) &&
                preferences.Get(SettingsRegistry.ReceiptAllocationMethod)=="Manual"?1:0;
        }
        if(open) _=LoadYearsAsync();
    }

    private void Reset()
    {
        generation++;
        ClearDashboard();
        ResetOutstanding();
        search.Cancel();
        selected=null;Customer.SearchItemsSource=null;Customer.SearchQuery="";
        Year.ItemsSource=null;Notice.Text="";
        ClearOpeningInput();
        ClearResults();
        ClearReceiptContext();
        ClearRefundDraft();
        ClearRefundRequests();
        ClearAdjustments();
        RefundChequeGrid.ItemsSource=null;
    }

    private void ApplyPermissions()
    {
        bool Can(string permission)=>access.CanNavigate("customer-ledger") && access.Allows("CustomerLedger."+permission);
        OpeningTab.Visibility=Can("ManageOpeningBalance")?Visibility.Visible:Visibility.Collapsed;
        PositionPanel.Visibility=Can("ViewFinancials")?Visibility.Visible:Visibility.Collapsed;
        StatementTab.Visibility=Can("ViewFinancials")?Visibility.Visible:Visibility.Collapsed;
        DashboardTab.Visibility=Can("ViewFinancials")?Visibility.Visible:Visibility.Collapsed;
        OutstandingTab.Visibility=Can("ViewFinancials")?Visibility.Visible:Visibility.Collapsed;
        ApplyOutstandingPermissions();
        HistoryTab.Visibility=Can("ViewOpeningHistory") || Can("ViewPostingHistory")?Visibility.Visible:Visibility.Collapsed;
        ReceiptTab.Visibility=access.CanNavigate("customer-ledger") && access.Allows("CustomerReceipt.View")?
            Visibility.Visible:Visibility.Collapsed;
        ApplyOutgoingChequeAccess();
        AllocationTab.Visibility=MayUseAllocation?Visibility.Visible:Visibility.Collapsed;
        ApplyRefundAccess();
        ApplyRefundDecisionAccess();
        ApplyReceiptHistoryAccess();
        ClearFinancialHistory();
        LoadAllocationButton.Visibility=PreviewAllocationButton.Visibility=MayReadAllocation?
            Visibility.Visible:Visibility.Collapsed;
        AllocationHistoryButton.Visibility=MayAllocate("ViewHistory")?Visibility.Visible:Visibility.Collapsed;
        UpdateChequeActions();
        ApplyReceiptEditability();
        ReverseButton.Visibility=Can("ManageOpeningBalance") && Can("ViewOpeningHistory")?Visibility.Visible:Visibility.Collapsed;
        if(Sections.SelectedItem is not TabItem {Visibility:Visibility.Visible})
            Sections.SelectedItem=Destinations().FirstOrDefault(x=>x.Section.Visibility==Visibility.Visible).Section;
        ApplyDashboardLinks();
        RefreshWorkspaceNavigation();
    }

    private async Task LoadYearsAsync()
    {
        if(access.CurrentCompanyId is not Guid company || !access.CanNavigate("customer-ledger")) return;
        var result=await ExecuteAsync(new(company,CustomerLedgerAction.Options));
        if(result is null) return;
        if(result.Outcome==CompanyOutcome.Success)
        {
            Year.ItemsSource=result.Options;
            SetOutstandingYears(result.Options);
        }
        else Show(result);
    }

    private void SearchCustomers()
    {
        search.Cancel();
        if(!open || service is not { } ledger || access.CurrentCompanyId is not Guid company) return;
        var query=Customer.SearchQuery;
        if(query.Length<3)
        {
            Customer.SearchItemsSource=selected is null?Array.Empty<CustomerLedgerOption>():new[]{selected};
            return;
        }
        var version=generation;
        _=search.ScheduleAsync(false,()=>false,async ct=>
        {
            var result=await Task.Run(()=>ledger.ExecuteAsync(new(company,CustomerLedgerAction.Search,Search:query),ct),ct);
            if(ct.IsCancellationRequested || version!=generation) return;
            var options=result.Options??[];
            Customer.SearchItemsSource=selected is { } current?[current,..options.Where(x=>x.Id!=current.Id)]:options;
            if(result.Outcome!=CompanyOutcome.Success) Show(result);
        });
    }

    private void YearChanged(object sender,SelectionChangedEventArgs e)
    {
        UpdateWorkspaceHeader();
        if(Cutoff is null || AsOf is null) return;
        var year=Year.SelectedItem as CustomerLedgerOption;
        Cutoff.Text=year?.Start?.AddDays(-1).ToString("dd MMM yyyy",CultureInfo.CurrentCulture)??"";
        var today=DateOnly.FromDateTime(DateTime.Today);
        var asOf=year?.Start<=today && year.End>=today?today:year?.End;
        FromDate.SelectedDate=null;
        AsOf.SelectedDate=asOf?.ToDateTime(TimeOnly.MinValue);
        ClearOpeningInput();
        ClearResults();
        ClearReceiptContext();
        _=RefreshPositionAsync();
    }

    private void CustomerChanged(object sender,SelectionChangedEventArgs e)
    {
        if(Customer.SelectedItem is not CustomerLedgerOption option || option==selected) return;
        selected=option;
        DashboardCustomerChanged();
        ClearOutstanding();
        ClearOpeningInput();
        ClearResults();
        ClearReceiptContext();
        _=RefreshPositionAsync();
    }

    private void ClearCustomerClicked(object sender,RoutedEventArgs e)
    {
        search.Cancel();
        selected=null;
        DashboardCustomerChanged();
        ClearOutstanding();
        Customer.SelectedItem=null;
        Customer.SearchQuery="";
        Customer.SearchItemsSource=null;
        ClearOpeningInput();
        ClearResults();
        ClearReceiptContext();
        _=RefreshPositionAsync();
    }

    private void ClearOpeningInput()
    {
        operation=Guid.NewGuid();
        Amount?.Clear();Notes?.Clear();
        if(Direction is not null) Direction.SelectedIndex=-1;
        if(Basis is not null) Basis.SelectedIndex=-1;
    }

    private void ClearResults()
    {
        DisplayLedgerLines(StatementGrid,StatementSource,null);
        DisplayLedgerLines(HistoryGrid,HistorySource,null);
        reversalApprovals=[];
        ReversalApprovalGrid.ItemsSource=null;
        ClearReceiptHistory();
        ClearFinancialHistory();
        ChequeGrid.ItemsSource=null;
        if(AllocationGrid is not null)
        {
            AllocationGrid.ItemsSource=null;
            AllocationSource.ItemsSource=null;
            AllocationAvailable.Text="";
        }
        ShowTotals(null);
    }

    private async Task RefreshPositionAsync()
    {
        var request=++positionRequest;
        PositionContext.Text="Select a customer and financial year.";
        PositionOpening.Text=PositionBalance.Text="—";
        PositionNote.Text="";
        if(!open || PositionPanel.Visibility!=Visibility.Visible || access.CurrentCompanyId is not Guid company ||
            selected is not { } customer || Year.SelectedItem is not CustomerLedgerOption year) return;
        PositionContext.Text=$"{customer.Label}\n{year.Label} · Cutoff {Cutoff.Text}";
        PositionOpening.Text=PositionBalance.Text="Loading…";
        var result=await ExecuteAsync(new(company,CustomerLedgerAction.OpeningPosition,customer.Id,year.Id));
        if(result is null || request!=positionRequest) return;
        PositionOpening.Text=result.Outcome!=CompanyOutcome.Success?"Unavailable":
            result.Opening.HasValue?Balance(result.Opening):"None posted";
        PositionBalance.Text=Balance(result.Balance);
        PositionNote.Text=result.Message??"The posted opening applies from the financial-year start.";
    }

    private CustomerLedgerRequest? Request(CustomerLedgerAction action,bool customerRequired=true)
    {
        if(busy || access.CurrentCompanyId is not Guid company) return null;
        if(Year.SelectedItem is not CustomerLedgerOption year || customerRequired && selected is null)
        {Notice.Text="Select a financial year and, where required, a customer.";return null;}
        return new(company,action,selected?.Id,year.Id,Cutoff:year.Start?.AddDays(-1));
    }

    private async void PostClicked(object sender,RoutedEventArgs e)
    {
        if(Request(CustomerLedgerAction.PostOpening) is not { } request) return;
        if(!decimal.TryParse(Amount.Text,NumberStyles.Number,CultureInfo.CurrentCulture,out var amount) || amount<=0 ||
            Direction.SelectedIndex<0 || Basis.SelectedItem is not ComboBoxItem basis)
        {Notice.Text="Enter a positive amount, select Dr or Cr, and choose a source basis.";return;}
        var direction=Direction.SelectedIndex==0?"Dr":"Cr";
        var year=(CustomerLedgerOption)Year.SelectedItem;
        var confirmation=$"Post opening balance for {selected?.Label}?\n\nFinancial year  {year.Label}\n" +
            $"Cutoff  {request.Cutoff:dd MMM yyyy}\nAmount  ₹{amount:N2} {direction}\nSource  {basis.Content}";
        if(MessageBox.Show(Window.GetWindow(this),confirmation,
            "Post opening balance",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        var result=await ExecuteAsync(request with {OperationId=operation,Opening=Direction.SelectedIndex==0?amount:-amount,
            Basis=(string)basis.Content,Notes=Notes.Text},write:true);
        if(result is null) return;
        Show(result);
        if(result.Outcome==CompanyOutcome.Success)
        {ClearOpeningInput();ClearResults();await RefreshPositionAsync();}
    }

    private async void ReverseClicked(object sender,RoutedEventArgs e)
    {
        if(Request(CustomerLedgerAction.ReverseOpening) is not { } request) return;
        if(HistoryGrid.SelectedItem is not CustomerLedgerLine {Source:"Opening",Reversed:false} row)
        {Notice.Text="Select an unreversed opening for the chosen customer.";return;}
        var dialog=new MeasureEditorDialog("Reverse opening balance",false){Owner=Window.GetWindow(this)};
        var reason=dialog.Text("Reversal reason *","",500);
        dialog.Save(async ()=>
        {
            var result=await ExecuteAsync(request with {OriginalId=row.Id,Notes=reason.Text},write:true);
            if(result?.Outcome!=CompanyOutcome.Success) return result?.Message??"The reversal did not complete.";
            Show(result);ClearResults();await RefreshPositionAsync();return null;
        },"Post reversal",primary:true);
        dialog.ShowDialog();
    }

    private async void StatementClicked(object sender,RoutedEventArgs e)
    {
        if(Request(CustomerLedgerAction.Statement) is not { } request) return;
        var (from,to)=StatementDateRange();
        var result=await ExecuteAsync(request with {From=from,AsOf=to},write:true);
        if(result is null) return;
        Show(result);
        DisplayLedgerLines(StatementGrid,StatementSource,result.Lines);
        ShowTotals(result.Outcome==CompanyOutcome.Success?result:null);
    }

    private void ShowTotals(CustomerLedgerResult? result)
    {
        OpeningTotal.Text=result is null?"—":Balance(result.Opening);
        DebitTotal.Text=result?.Debit is decimal debit?$"₹{debit:N2}":"—";
        CreditTotal.Text=result?.Credit is decimal credit?$"₹{credit:N2}":"—";
        ClosingTotal.Text=result is null?"—":Balance(result.Balance);
        ClosingCaption.Text=result?.AsOf is DateOnly date?$"Closing balance · {date:dd MMM yyyy}":"Closing balance";
    }

    private async void HistoryClicked(object sender,RoutedEventArgs e)
    {
        if(Request(CustomerLedgerAction.History,customerRequired:false) is not { } request) return;
        var result=await ExecuteAsync(request,write:true);
        if(result is null) return;
        Show(result);
        DisplayLedgerLines(HistoryGrid,HistorySource,result.Lines);
    }

    private const string AllLedgerSources="All sources";

    private void FilterLedgerSource(object sender,SelectionChangedEventArgs e)
    {
        if(sender is not ComboBox selector) return;
        var grid=ReferenceEquals(selector,StatementSource)?StatementGrid:HistoryGrid;
        if(grid?.ItemsSource is not {} rows) return;
        var view=System.Windows.Data.CollectionViewSource.GetDefaultView(rows);
        if(view.CanFilter)
        {
            var source=selector.SelectedItem as string;
            view.Filter=source is null or AllLedgerSources?null:item=>item is CustomerLedgerLine row && row.Source==source;
        }
    }

    private static void DisplayLedgerLines(DataGrid grid,ComboBox selector,IReadOnlyList<CustomerLedgerLine>? rows)
    {
        grid.ItemsSource=rows;
        selector.ItemsSource=rows is null?null:new[]{AllLedgerSources}.Concat(rows.Select(x=>x.Source).Distinct().Order()).ToArray();
        selector.SelectedIndex=rows is null?-1:0;
    }

    private static string Balance(decimal? amount)=>amount is not decimal value?"Unavailable":
        $"₹{Math.Abs(value):N2}"+(value>0?" Dr":value<0?" Cr":"");

    private async Task<CustomerLedgerResult?> ExecuteAsync(CustomerLedgerRequest request,bool write=false)
    {
        if(service is not { } ledger) return null;
        var version=generation;
        var workspace=workspaceRevision;
        if(write){busy=true;IsEnabled=false;}
        try
        {
            var result=await Task.Run(()=>ledger.ExecuteAsync(request,lifetime),lifetime);
            return open && version==generation &&
                (write || request.Action==CustomerLedgerAction.Options || workspace==workspaceRevision)?result:null;
        }
        catch(OperationCanceledException){return null;}
        finally {if(write){busy=false;IsEnabled=true;}}
    }

    private void Show(CustomerLedgerResult result)=>Notice.Text=result.Message??
        (result.Outcome==CompanyOutcome.Success?"":"The requested ledger operation could not complete.");

    internal void OpenDashboardSelection(CustomerLedgerAction action,BusinessDashboardSelection? target)
    {
        if(!open || !access.CanNavigate("customer-ledger")) return;
        if(target?.Id is Guid id)
        {
            var option=new CustomerLedgerOption(id,$"{target.Code} — {target.Name}");
            Customer.SearchItemsSource=new[]{option};
            Customer.SelectedItem=option;
        }
        SelectSection(action);
        if(action==CustomerLedgerAction.Cheques && target?.Code is { } number && MayCheque("View"))
        {
            ChequeNumberFilter.Text=number;
            ChequeReceiptFilter.Text=target.Reference??"";
            _=RefreshChequesAsync();
        }
        if(action==CustomerLedgerAction.Outstanding && target?.Id.HasValue==true && OutstandingTab.Visibility==Visibility.Visible)
            outstandingView.SelectedIndex=(int)OutstandingView.Invoices;
    }

    internal void SelectSection(CustomerLedgerAction action)
    {
        if(!open || busy) return;
        var section=action switch
        {
            CustomerLedgerAction.Dashboard=>DashboardTab,
            CustomerLedgerAction.PostOpening=>OpeningTab,
            CustomerLedgerAction.Statement=>StatementTab,
            CustomerLedgerAction.ReceiptDrafts=>ReceiptTab,
            CustomerLedgerAction.Cheques=>ChequeTab,
            CustomerLedgerAction.AllocationOptions=>AllocationTab,
            CustomerLedgerAction.FinancialHistory=>FinancialHistoryTab,
            CustomerLedgerAction.Outstanding=>OutstandingTab,
            CustomerLedgerAction.ReceiptHistory=>ReceiptHistoryTab,
            CustomerLedgerAction.RefundDrafts=>RefundTab,
            CustomerLedgerAction.Adjustments=>AdjustmentTab,
            CustomerLedgerAction.RefundRequests=>RefundApprovalsTab,
            _=>HistoryTab
        };
        if(section.Visibility==Visibility.Visible) Sections.SelectedItem=section;
    }

    private void SectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!ReferenceEquals(e.Source,Sections)) return;
        workspaceRevision++;
        Notice.Text="";
        if(Sections.SelectedItem==DashboardTab) LoadDashboardOnEntry();
        else ClearDashboard();
        if(WorkspaceDestinations is not null) RefreshWorkspaceNavigation();
        SectionSelected?.Invoke();
    }
}
