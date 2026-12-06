using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using GTS.Billing.Application;
using GTS.Billing.Infrastructure;
using Microsoft.Win32;

namespace GTS.Billing.Presentation.Wpf;

internal sealed record BusinessDashboardSelection(Guid? Id=null,string? Code=null,string? Name=null,string? Reference=null);

internal sealed class BusinessDashboardView : UserControl
{
    private static readonly CultureInfo Indian=CultureInfo.GetCultureInfo("en-IN");
    private readonly ComboBox company=new() {DisplayMemberPath=nameof(BusinessCompany.Name),MinWidth=165};
    private readonly ComboBox year=new() {DisplayMemberPath=nameof(SalesChoice.Label),MinWidth=100};
    private readonly ComboBox period=new() {ItemsSource=SettingsRegistry.DashboardPeriods,MinWidth=150};
    private readonly DatePicker from=new(),to=new();
    private readonly TextBlock status=new() {TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,6)};
    private readonly NoticeBanner notice=new();
    private readonly WrapPanel cards=new();
    private readonly TabControl details=new();
    private readonly StackPanel backup=new() {Margin=new Thickness(0,7,0,7)};
    private readonly DispatcherTimer timer=new();
    private readonly Button export=new() {Content="Export dashboard",IsEnabled=false};
    private CancellationTokenSource? pending;
    private BusinessDashboardService? service;
    private BackupManagementService? backups;
    private AccessSnapshot access=AccessSnapshot.Denied;
    private BusinessDashboardData? current;
    private bool active,initializing;
    private string? selectedCompanyPeriod;
    private int chequeCategory;
    private bool quantityRanking;
    internal Action<string,BusinessDashboardData?,BusinessDashboardSelection?>? OpenDestination {get;set;}
    private void Open(string action,BusinessDashboardSelection? selected=null)=>OpenDestination?.Invoke(action,current,selected);

    public BusinessDashboardView()
    {
        Visibility=Visibility.Collapsed;
        var shell=new DockPanel {Margin=new Thickness(14)};
        var header=new StackPanel();
        DockPanel.SetDock(header,Dock.Top);
        shell.Children.Add(header);
        header.Children.Add(new TextBlock {Text="Business Dashboard",FontSize=23,FontWeight=FontWeights.SemiBold});
        var filters=new WrapPanel();
        header.Children.Add(filters);
        AddField(filters,"Company",company);AddField(filters,"Financial year",year);AddField(filters,"Analysis period",period);
        AddField(filters,"From",from);AddField(filters,"Through",to);
        AddButton(filters,"Refresh",()=>_ = RefreshAsync());
        AddButton(filters,"Dashboard Settings",()=>Open("settings"));
        export.Margin=new Thickness(0,7,7,0);export.Click+=async (_,_)=>await ExportAsync();filters.Children.Add(export);
        header.Children.Add(status);header.Children.Add(notice);
        var body=new StackPanel {Children={cards,backup,details}};
        shell.Children.Add(new ScrollViewer {Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Content=shell;
        company.SelectionChanged+=(_,_) =>
        {
            if(initializing) return;
            initializing=true;
            year.ItemsSource=null;
            period.SelectedItem=company.SelectedItem is BusinessCompany chosen && chosen.Id==access.CurrentCompanyId
                ?SettingsDisplay.Current.Get(SettingsRegistry.DashboardPeriod):SettingsRegistry.DashboardPeriods[0];
            selectedCompanyPeriod=null;
            initializing=false;
            _=RefreshAsync();
        };
        year.SelectionChanged+=(_,_)=>{if(!initializing)_=RefreshAsync();};
        period.SelectionChanged+=(_,_) =>
        {
            from.IsEnabled=to.IsEnabled=Equals(period.SelectedItem,"Custom");
            if(!initializing && !from.IsEnabled)_=RefreshAsync();
        };
        from.IsEnabled=to.IsEnabled=false;
        timer.Tick+=(_,_)=>{if(pending is null)_=RefreshAsync();};
        Unloaded+=(_,_)=>Close();
    }

    internal void Configure(BusinessDashboardService? analytics,BackupManagementService? backupService)
    {service=analytics;backups=backupService;}

    internal void SetAccess(AccessSnapshot value)
    {
        if(access.EquivalentTo(value)) return;
        access=value;
        if(active) _=OpenAsync();
    }

    internal async Task OpenAsync()
    {
        Close();
        if(service is null || !access.Allows("BusinessDashboard.View")) return;
        active=true;
        Visibility=Visibility.Visible;
        status.Text="Loading authorized companies…";
        using var request=new CancellationTokenSource();
        pending=request;
        try
        {
            var scope=await service.ScopeAsync(request.Token);
            if(!active || request.IsCancellationRequested || pending!=request) return;
            initializing=true;
            company.ItemsSource=scope.Companies;
            company.SelectedItem=scope.Companies.FirstOrDefault(item=>item.Id==scope.CurrentCompany)??scope.Companies.FirstOrDefault();
            year.ItemsSource=null;
            period.SelectedItem=SettingsDisplay.Current.Get(SettingsRegistry.DashboardPeriod);
            selectedCompanyPeriod=null;
            initializing=false;
        }
        catch(OperationCanceledException) {return;}
        catch(Exception error) when(Expected(error)) {ShowError("The dashboard company list could not be loaded.");return;}
        finally {if(pending==request) pending=null;}
        if(active && !request.IsCancellationRequested) await RefreshAsync();
    }

    internal void Close()
    {
        active=false;
        pending?.Cancel();
        pending=null;
        timer.Stop();
        selectedCompanyPeriod=null;
        current=null;
        Visibility=Visibility.Collapsed;
        ClearDisplay();
    }

    private BusinessDashboardFilter? Filter()=>company.SelectedItem is BusinessCompany selected?
        new(selected.Id,(year.SelectedItem as SalesChoice)?.Id,period.SelectedItem as string??"",
            Date(from),Date(to)):null;

    private async Task RefreshAsync()
    {
        if(!active || service is null || Filter() is not {} filter) return;
        pending?.Cancel();
        using var request=new CancellationTokenSource();
        pending=request;
        var token=request.Token;
        var selectedTab=(details.SelectedItem as TabItem)?.Header;
        ClearDisplay();
        status.Text="Refreshing dashboard…";
        try
        {
            var data=await service.LoadAsync(filter,false,token);
            if(!active || token.IsCancellationRequested || pending!=request) return;
            current=data;
            initializing=true;
            year.ItemsSource=data.Years;
            year.SelectedItem=data.Years.FirstOrDefault(item=>item.Id==data.YearId);
            initializing=false;
            selectedCompanyPeriod=data.Company;
            Render(data,selectedTab);
            export.IsEnabled=data.CanExport;
            timer.Interval=TimeSpan.FromMinutes(data.RefreshMinutes);
            timer.Start();
            await RenderBackupAsync(token);
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
        catch(ArgumentException error) {if(pending==request)ShowError(error.Message);}
        catch(Exception error) when(Expected(error)) {if(pending==request)ShowError("Dashboard information is unavailable. Refresh or check your access.");}
        finally {if(pending==request) pending=null;}
    }

    private void Render(BusinessDashboardData data,object? selectedTab)
    {
        status.Text=$"{data.Company} · Sales {data.From:dd MMM yyyy}–{data.To:dd MMM yyyy} · Business date {data.Today:dd MMM yyyy} · Refreshed {data.Refreshed.LocalDateTime:HH:mm:ss}";
        notice.Kind=NoticeKind.Warning;notice.Text=string.Join(Environment.NewLine,data.Warnings);
        foreach(var metric in data.Metrics)
        {
            var text=new StackPanel {Children={LabelText(metric.Label),LabelText(metric.Amount is decimal amount?Money(amount):
                metric.Count?.ToString(Indian)??"Unavailable",true)}};
            if(metric.Count.HasValue && metric.Amount.HasValue) text.Children.Add(LabelText($"{metric.Count} records"));
            if(metric.Note is { } note) text.Children.Add(LabelText(note));
            if(metric.Target is { } target)
                AddButton(text,"Open",()=>Navigate(target));
            var card=new Border {Width=218,MinHeight=82,Padding=new Thickness(9),Margin=new Thickness(0,0,7,7),
                CornerRadius=new CornerRadius(5),BorderThickness=new Thickness(1),Child=text};
            card.SetResourceReference(Border.BackgroundProperty,"Palette.Surface");
            card.SetResourceReference(Border.BorderBrushProperty,"Palette.GridLine");cards.Children.Add(card);
        }
        var actions=new StackPanel {Margin=new Thickness(8)};
        if(data.Advice.Count==0)actions.Children.Add(LabelText("No recommendations from the available data."));
        foreach(var item in data.Advice)
        {
            var row=new StackPanel {Margin=new Thickness(0,0,0,8)};
            row.Children.Add(LabelText($"{item.Severity} · {item.Title}",true));
            row.Children.Add(LabelText(item.Reason));
            AddButton(row,item.Action,()=>Navigate(item.Target));
            actions.Children.Add(row);
        }
        AddTab("Action required",actions);
        if(data.Metrics.Any(metric=>metric.Target=="cheques"))
        {
            var pane=new DockPanel();
            var toolbar=new WrapPanel();DockPanel.SetDock(toolbar,Dock.Top);pane.Children.Add(toolbar);
            var list=GridFor(ChequeColumns());
            AddButton(toolbar,"Open Incoming Cheques",()=>Open("cheques",list.SelectedItem is object[] selected
                ?new(Code:selected[2] as string,Reference:selected[8] as string):null));
            var category=new ComboBox {ItemsSource=new[]{"All pending","Upcoming","Overdue"},SelectedIndex=chequeCategory,MinWidth=120};
            toolbar.Children.Add(category);
            void Display()=>list.ItemsSource=(category.SelectedIndex switch
            {1=>data.Cheques.Where(row=>row.Days>=0 && row.Days<=data.ChequeDays),2=>data.Cheques.Where(row=>row.Days<0),_=>data.Cheques})
                .Select(ChequeRow).ToArray();
            category.SelectionChanged+=(_,_)=>{chequeCategory=category.SelectedIndex;Display();};Display();
            pane.Children.Add(list);
            AddTab("Incoming cheques",pane);
        }
        if(data.Metrics.Any(metric=>metric.Target=="follow-up"))
        {
            var list=Table(data.FollowUp.Select(FollowRow),FollowColumns());
            BusinessDashboardSelection? Selection()=>list.SelectedItem is object[] selected &&
                data.FollowUp.FirstOrDefault(row=>Equals(row.Code,selected[0])) is {} customer
                    ?new(customer.Id,customer.Code,customer.Customer):null;
            AddTab("Payment follow-up",WithActions(list,
                ("View Customer",()=>Open("customers",Selection())),
                ("Open Customer Ledger",()=>Open("ledger",Selection())),
                ("View Outstanding Invoices",()=>Open("outstanding",Selection())),
                ("View Receipt History",()=>Open("receipts",Selection()))));
        }
        if(data.Ageing.Count>0) AddTab("Ageing",WithLink(Table(data.Ageing.Select(MetricRow),MetricColumns()),
            "Open Outstanding & Ageing",()=>Open("outstanding")));
        if(data.Metrics.Any(metric=>metric.Target=="sales"))
        {
            AddTab("Sales trend",WithLink(Trend(data),"Open Sales Invoices",()=>Open("sales")));
            var products=new DockPanel();
            var modes=new ComboBox {ItemsSource=new[]{"Net taxable sales value","Quantity within each unit"},SelectedIndex=quantityRanking?1:0,
                MinWidth=160,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(4)};
            DockPanel.SetDock(modes,Dock.Top);products.Children.Add(modes);
            var grid=GridFor(ProductColumns());
            void ShowProducts()=>grid.ItemsSource=(modes.SelectedIndex==1?data.QuantityProducts:data.Products).Select(ProductRow).ToArray();
            modes.SelectionChanged+=(_,_)=>{quantityRanking=modes.SelectedIndex==1;ShowProducts();};
            ShowProducts();products.Children.Add(grid);
            AddTab("Top products",WithLink(products,"Open Product Master",()=>Open("catalog",
                ProductSelection(grid,data.Products.Concat(data.QuantityProducts)))));
            var buyers=Table(data.Buyers.Select(BuyerRow),BuyerColumns());
            BusinessDashboardSelection? BuyerSelection()=>buyers.SelectedItem is object[] selected &&
                data.Buyers.FirstOrDefault(row=>Equals(row.Code,selected[0]) && Equals(row.Customer,selected[1])) is {} customer
                    ?new(customer.Id,customer.Code,customer.Customer):null;
            AddTab("Top buyers",WithActions(buyers,("View Customer",()=>Open("customers",BuyerSelection())),
                ("View Sales History",()=>Open("sales",BuyerSelection())),("Open Customer Ledger",()=>Open("ledger",BuyerSelection()))));
            var inactive=Table(data.Inactive.Select(ProductRow),ProductColumns());
            AddTab("Inactive products",WithLink(inactive,"Open Product Master",()=>Open("catalog",ProductSelection(inactive,data.Inactive))));
        }
        if(selectedTab is not null)
            details.SelectedItem=details.Items.OfType<TabItem>().FirstOrDefault(tab=>Equals(tab.Header,selectedTab))??details.Items[0];
    }

    private async Task RenderBackupAsync(CancellationToken token)
    {
        if(backups is null) return;
        if(!access.IsSuperAdmin && !access.Allows("DatabaseBackup.View")) return;
        try
        {
            var result=await backups.DashboardAsync(token);
            var latest=await Task.Run(()=>result.History.FirstOrDefault(row=>row.Status=="Succeeded" &&
                BackupManagementService.Available(row)),token);
            if(token.IsCancellationRequested || !active) return;
            backup.Children.Add(LabelText(latest is null?"Backup · No available verified backup":
                $"Backup · Verified {latest.CompletedUtc?.LocalDateTime:dd MMM yyyy HH:mm} · "+
                (result.Options.Enabled?$"Next {result.Next?.LocalDateTime:dd MMM yyyy HH:mm}":"Automatic backup disabled"),true));
            if(result.DestinationWarning is { } warning)backup.Children.Add(LabelText(warning));
            if(result.Due.HasValue)backup.Children.Add(LabelText("A backup occurrence is due or missed."));
            if(result.History.FirstOrDefault(row=>row.Type=="Automatic") is {Status:not "Succeeded"} failed)
                backup.Children.Add(LabelText(failed.Failure??"The latest automatic attempt did not complete."));
            AddButton(backup,"Open Backup Management",()=>Open("backup"));
            if(access.Allows("DatabaseBackup.Create"))
                AddButton(backup,"Backup Now",()=>_ = BackupNowAsync(result.Options.Destination));
        }
        catch(UnauthorizedAccessException) { }
        catch(Exception error) when(Expected(error) && !token.IsCancellationRequested)
        {backup.Children.Add(LabelText("Backup status is unavailable."));}
    }

    private async Task BackupNowAsync(string destination)
    {
        if(backups is null || !access.Allows("DatabaseBackup.Create") || pending is not null) return;
        if(string.IsNullOrWhiteSpace(destination))
        {
            var browse=new OpenFolderDialog {Title="Choose a destination for this backup"};
            if(browse.ShowDialog(Window.GetWindow(this))!=true) return;
            destination=browse.FolderName;
        }
        using var request=new CancellationTokenSource();
        pending=request;
        try
        {
            var result=await backups.CreateAsync(destination,new Progress<string>(value=>notice.Text=value),request.Token);
            if(pending!=request || !active) return;
            backup.Children.Clear();
            await RenderBackupAsync(request.Token);
            notice.Kind=result.Status=="Succeeded"?NoticeKind.Success:NoticeKind.Warning;
            notice.Text=result.Status=="Succeeded"?$"Verified backup saved to {result.FilePath}":result.Failure??"Backup did not complete.";
        }
        catch(OperationCanceledException) { }
        catch(Exception error) when(Expected(error))
        {if(pending==request && active)ShowError(BackupManagementService.Error(error));}
        finally {if(pending==request)pending=null;}
    }

    private async Task ExportAsync()
    {
        if(service is null || current is not {CanExport:true} || Filter() is not {} filter || pending is not null) return;
        var section=(details.SelectedItem as TabItem)?.Header?.ToString()??"Action required";
        var popup=new SaveFileDialog {Filter="Excel workbook (*.xlsx)|*.xlsx|CSV file (*.csv)|*.csv",
            FileName="business-dashboard",AddExtension=true};
        if(popup.ShowDialog(Window.GetWindow(this))!=true) return;
        using var request=new CancellationTokenSource();pending=request;export.IsEnabled=false;
        try
        {
            var data=await service.LoadAsync(filter,true,request.Token);
            if(request.IsCancellationRequested || pending!=request) return;
            var (headers,rows)=section switch
            {
                "Incoming cheques"=>(ChequeColumns(),data.Cheques.Where(row=>chequeCategory switch
                    {1=>row.Days>=0 && row.Days<=data.ChequeDays,2=>row.Days<0,_=>true}).Select(ChequeRow)),
                "Payment follow-up"=>(FollowColumns(),data.FollowUp.Select(FollowRow)),
                "Ageing"=>(MetricColumns(),data.Ageing.Select(MetricRow)),
                "Top products"=>(ProductColumns(),(quantityRanking?data.QuantityProducts:data.Products).Select(ProductRow)),
                "Inactive products"=>(ProductColumns(),data.Inactive.Select(ProductRow)),
                "Top buyers"=>(BuyerColumns(),data.Buyers.Select(BuyerRow)),
                "Sales trend"=>(new[]{"Day","Net taxable sales","Net effective collections"},data.Daily.Select(row=>new object[]{row.Period,row.NetSales,Value(row.Collections)})),
                _=>(new[]{"Severity","Recommendation","Reason","Action"},data.Advice.Select(row=>new object[]{row.Severity,row.Title,row.Reason,row.Action}))
            };
            if(section=="Incoming cheques" && data.Cheques.Count>10000)
            {ShowError("More than 10,000 pending cheques match. Use the existing date-filtered cheque export.");return;}
            List<object[]> metadata=[["Company",data.Company],["Analysis from",data.From],["Analysis through",data.To],
                ["Business date",data.Today],["Generated UTC",data.Refreshed.UtcDateTime],["Cheque alert days",data.ChequeDays],
                ["Inactivity months",data.InactiveMonths],["Minimum outstanding (INR)",(decimal)data.MinimumRupees],
                ["Completeness",data.Warnings.Count==0?"No issues reported":string.Join(" ",data.Warnings)],headers];
            await Task.Run(()=>ReceiptHistoryExport.WriteTable(popup.FileName,"Business dashboard",metadata.Concat(rows),popup.FilterIndex==1),request.Token);
            notice.Kind=NoticeKind.Success;notice.Text="Dashboard export saved.";
        }
        catch(OperationCanceledException) { }
        catch(Exception error) when(Expected(error)) {ShowError("The dashboard export could not be saved.");}
        finally {if(pending==request){pending=null;export.IsEnabled=current?.CanExport==true;}}
    }

    private void Navigate(string target)
    {
        var selected=target switch
        {
            "cheques"=>"Incoming cheques","follow-up"=>"Payment follow-up","products"=>"Top products","buyers"=>"Top buyers",
            "inactive"=>"Inactive products","outstanding"=>"Ageing",_=>null
        };
        if(selected is not null && details.Items.OfType<TabItem>().FirstOrDefault(tab=>Equals(tab.Header,selected)) is {} tab)
            details.SelectedItem=tab;
        else Open(target);
    }
    private void ClearDisplay(){cards.Children.Clear();details.Items.Clear();backup.Children.Clear();notice.Text="";export.IsEnabled=false;current=null;}
    private void ShowError(string message){status.Text=selectedCompanyPeriod??"";notice.Kind=NoticeKind.Error;notice.Text=message;}
    private void AddTab(string title,UIElement content)=>details.Items.Add(new TabItem {Header=title,Content=content});
    private static BusinessDashboardSelection? ProductSelection(DataGrid grid,IEnumerable<BusinessProduct> products)=>
        grid.SelectedItem is object[] selected && products.FirstOrDefault(row=>Equals(row.Code,selected[0])) is {} product
            ?new(product.Id,product.Code,product.Product):null;
    private static UIElement WithLink(UIElement content,string label,Action open)=>WithActions(content,(label,open));
    private static UIElement WithActions(UIElement content,params (string Label,Action Open)[] actions)
    {
        var panel=new DockPanel();
        var toolbar=new WrapPanel();DockPanel.SetDock(toolbar,Dock.Top);panel.Children.Add(toolbar);
        foreach(var (label,open) in actions) AddButton(toolbar,label,open);
        panel.Children.Add(content);return panel;
    }
    private static UIElement Trend(BusinessDashboardData data)
    {
        var stack=new StackPanel {Margin=new Thickness(8)};
        var max=data.Monthly.Select(row=>row.NetSales).DefaultIfEmpty().Max();
        foreach(var month in data.Monthly.TakeLast(24))
        {
            var row=new DockPanel {Margin=new Thickness(0,2,0,2)};
            var name=LabelText(month.Period);name.Width=70;DockPanel.SetDock(name,Dock.Left);row.Children.Add(name);
            var bar=new ProgressBar {Minimum=0,Maximum=(double)Math.Max(1,max),Value=(double)Math.Max(0,month.NetSales),
                Height=14,ToolTip=Money(month.NetSales)};
            row.Children.Add(bar);stack.Children.Add(row);
        }
        stack.Children.Add(Table(data.Daily.Select(row=>new object[]{row.Period,row.NetSales,Value(row.Collections)}),
            ["Day","Net taxable sales","Net effective collections"]));
        return stack;
    }
    private static DataGrid Table(IEnumerable<object[]> rows,string[] columns)
    {var table=GridFor(columns);table.ItemsSource=rows.ToArray();return table;}
    private static DataGrid GridFor(string[] columns)
    {
        var grid=new DataGrid {IsReadOnly=true,CanUserAddRows=false,AutoGenerateColumns=false,MaxHeight=410,
            MinHeight=90,SelectionMode=DataGridSelectionMode.Single};
        grid.SetResourceReference(StyleProperty,"BillingGrid");
        for(var index=0;index<columns.Length;index++)
            grid.Columns.Add(new DataGridTextColumn {Header=columns[index],Binding=new Binding($"[{index}]"),
                MinWidth=index==0?100:94});
        return grid;
    }
    private static void AddField(Panel container,string label,Control control)
    {
        var field=new StackPanel {Margin=new Thickness(0,4,8,0)};
        field.Children.Add(new Label {Content=label,Target=control});field.Children.Add(control);container.Children.Add(field);
    }
    private static void AddButton(Panel container,string label,Action action)
    {
        var button=new Button {Content=label,Margin=new Thickness(0,5,8,0),VerticalAlignment=VerticalAlignment.Bottom,
            HorizontalAlignment=HorizontalAlignment.Left};
        button.Click+=(_,_)=>action();container.Children.Add(button);
    }
    private static TextBlock LabelText(string text,bool bold=false)=>new()
        {Text=text,TextWrapping=TextWrapping.Wrap,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal};
    private static DateOnly? Date(DatePicker field)=>field.SelectedDate is DateTime date?DateOnly.FromDateTime(date):null;
    private static string Money(decimal value)=>"₹"+value.ToString("N2",Indian);
    private static bool Expected(Exception error)=>error is InvalidOperationException or IOException or UnauthorizedAccessException
        or System.Data.Common.DbException or OverflowException;
    private static object Value(decimal? amount)=>amount is decimal value?value:"Unavailable";
    private static object Day(DateOnly? date,string fallback="Unavailable")=>date is DateOnly value?value:fallback;
    private static string[] ChequeColumns()=>["Customer code","Customer","Cheque no.","Bank","Cheque date","Amount (INR)","Status","Days to cheque date","Receipt","Alert"];
    private static object[] ChequeRow(BusinessCheque row)=>[row.CustomerCode,row.Customer,row.Number,row.Bank,row.Date,row.Amount,row.Status,row.Days,row.Receipt,row.Alert];
    private static string[] FollowColumns()=>["Customer code","Customer","Mobile","City","Balance (INR)","Overdue (INR)","Last payment","Payment amount",
        "Days inactive","Last invoice","Oldest open invoice","Pending cheque","Available advance","Priority"];
    private static object[] FollowRow(BusinessFollowUp row)=>[row.Code,row.Customer,row.Mobile??"",row.City??"",row.Balance,Value(row.Overdue),
        Day(row.LastPayment,"Never received"),Value(row.PaymentAmount),row.Days,Day(row.LastInvoice),Day(row.OldestInvoice),Value(row.Pending),Value(row.Advance),row.Priority];
    private static string[] ProductColumns()=>["Code","Product","Category","Unit","Quantity","Net sales (INR)","Invoices","Buyers",
        "Average price","Contribution","Previous sales","Growth","Last sale"];
    private static object[] ProductRow(BusinessProduct row)=>[row.Code,row.Product,row.Category??"",row.Unit,row.Quantity,row.Value,row.Invoices,row.Buyers,
        Value(row.AveragePrice),row.Contribution?.ToString("P1")??"—",row.Previous,row.Growth?.ToString("P1")??"—",Day(row.LastSale,"Never recorded")];
    private static string[] BuyerColumns()=>["Code","Customer","Invoices","Net purchase (INR)","Gross billed (INR)","Retained payments","Outstanding",
        "Overdue","Last purchase","Last payment","Contribution","Previous net sales"];
    private static object[] BuyerRow(BusinessBuyer row)=>[row.Code,row.Customer,row.Invoices,row.Net,row.Gross,Value(row.Payments),Value(row.Outstanding),
        Value(row.Overdue),row.LastInvoice,Day(row.LastPayment),row.Contribution?.ToString("P1")??"—",row.Previous];
    private static string[] MetricColumns()=>["Measure","Known amount (INR)","Count"];
    private static object[] MetricRow(BusinessMetric row)=>[row.Label,Value(row.Amount),row.Count?.ToString(Indian)??""];
}
