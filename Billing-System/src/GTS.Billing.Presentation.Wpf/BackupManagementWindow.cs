using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using GTS.Billing.Infrastructure;
using Microsoft.Win32;

namespace GTS.Billing.Presentation.Wpf;

internal sealed class BackupManagementWindow : Window
{
    private readonly BackupManagementService service;
    private readonly IReadOnlySet<string> permissions;
    private readonly TabControl tabs=new();
    private readonly TextBlock notice=new() {TextWrapping=TextWrapping.Wrap,Margin=new Thickness(8)};
    private readonly TextBlock overview=new() {TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};
    private readonly WrapPanel summaryCards=new();
    private readonly TextBox destination=new() {MinWidth=420};
    private readonly TextBox time=new(),retention=new(),retry=new(),retries=new();
    private readonly CheckBox automatic=new() {Content="Enable automatic daily backup"};
    private readonly CheckBox catchUp=new() {Content="Catch up after a missed backup"};
    private readonly CheckBox compress=new() {Content="Compress verified backup into ZIP"};
    private readonly TextBlock next=new() {TextWrapping=TextWrapping.Wrap};
    private readonly DataGrid history=new() {IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false};
    private readonly DatePicker from=new(),through=new();
    private readonly ComboBox type=new() {ItemsSource=new[]{"All","Automatic","Manual"},SelectedIndex=0};
    private readonly ComboBox status=new() {ItemsSource=new[]{"All","Succeeded","Failed","Incomplete","Missing or inaccessible","Retention-deleted"},SelectedIndex=0};
    private readonly TextBlock pagination=new() {VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6)};
    private readonly Button cancelWork=new() {Content="Cancel backup",Visibility=Visibility.Collapsed};
    private readonly CancellationTokenSource closed=new();
    private CancellationTokenSource? running;
    private BackupOptions? saved;
    private string? lastBackupFolder;
    private HistoryRow[] rows=[];
    private int page;
    private const int PageSize=25;

    internal BackupManagementWindow(Window owner,BackupManagementService service,IReadOnlySet<string> permissions)
    {
        this.service=service;this.permissions=permissions;
        Owner=owner;Title="Database Backup Management";Width=1080;Height=680;
        MinWidth=660;MinHeight=450;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var layout=new DockPanel {Margin=new Thickness(12)};
        var footer=new DockPanel();
        DockPanel.SetDock(footer,Dock.Bottom);
        DockPanel.SetDock(cancelWork,Dock.Right);
        footer.Children.Add(cancelWork);footer.Children.Add(notice);
        layout.Children.Add(footer);layout.Children.Add(tabs);
        Content=layout;
        cancelWork.Click+=(_,_)=>running?.Cancel();
        if(Can("View") || Can("Create")) tabs.Items.Add(new TabItem {Header="Backup Dashboard",Content=Dashboard()});
        if(Can("Settings") || Can("Retention")) tabs.Items.Add(new TabItem {Header="Backup Settings",Content=Settings()});
        if(Can("History") || Can("Export") || Can("Verify")) tabs.Items.Add(new TabItem {Header="Backup History",Content=History()});
        Loaded+=async (_,_)=>await Execute(RefreshAsync);
        Closing+=(_,args)=>args.Cancel=running is not null;
        Closed+=(_,_)=>{closed.Cancel();closed.Dispose();};
    }

    private bool Can(string permission)=>permissions.Contains(permission);

    private Panel Dashboard()
    {
        var panel=new StackPanel {Margin=new Thickness(12)};
        var actions=new WrapPanel();
        if(Can("Create"))
        {
            Add(actions,"Backup Now",token=>ManualAsync(null,token),primary:true);
            Add(actions,"Back up to another folder",token=>Browse() is { } folder?ManualAsync(folder,token):Task.CompletedTask);
        }
        if(Can("View") || Can("Create")) Add(actions,"Open Backup Folder",_=>
            OpenFolder(lastBackupFolder??saved?.Destination));
        Add(actions,"Refresh",RefreshAsync);
        if(Can("Settings") || Can("Retention")) Add(actions,"Backup Settings",_=>SelectTab("Backup Settings"));
        if(Can("History")) Add(actions,"View Backup History",_=>SelectTab("Backup History"));
        panel.Children.Add(actions);
        panel.Children.Add(summaryCards);
        panel.Children.Add(overview);
        panel.Children.Add(new TextBlock {Text="Development backups contain plaintext business data. Use a folder restricted to authorized Windows accounts.",
            TextWrapping=TextWrapping.Wrap});
        return panel;
    }

    private UIElement Settings()
    {
        var panel=new StackPanel {Margin=new Thickness(12)};
        if(Can("Settings"))
        {
            panel.Children.Add(automatic);
            Field(panel,"Backup destination",destination);
            var folderActions=new WrapPanel();
            Add(folderActions,"Browse Folder",_=>{if(Browse() is {} folder) destination.Text=folder;return Task.CompletedTask;});
            Add(folderActions,"Validate Location",async token=>
                notice.Text=$"Destination is writable. Free space: {Size(await service.ValidateAsync(destination.Text.Trim(),token))}.");
            Add(folderActions,"Open Backup Folder",_=>OpenFolder(destination.Text.Trim()));
            panel.Children.Add(folderActions);
            Field(panel,"Daily backup time (24-hour HH:mm)",time);
            Field(panel,"Retention days (7, 15, 30, 60, 90 or custom; 0 keeps all)",retention);
            panel.Children.Add(catchUp);
            Field(panel,"Retry interval in minutes",retry);
            Field(panel,"Maximum automatic retries",retries);
            panel.Children.Add(compress);
            panel.Children.Add(new TextBlock {Text="SQLite integrity and foreign-key verification are required."});
            panel.Children.Add(next);
            var actions=new WrapPanel();
            Add(actions,"Save Settings",SaveSettingsAsync,primary:true);
            Add(actions,"Cancel Changes",_=>{if(saved is {} baseline) Populate(baseline);return Task.CompletedTask;});
            panel.Children.Add(actions);
        }
        if(Can("Retention")) Add(panel,"Preview retention",async token=>
        {
            var candidates=await service.RetentionAsync(token);
            notice.Text=$"{candidates.Count} eligible automatic backups · {Size(candidates.Sum(row=>row.Size))}. Deletion is disabled.";
            if(candidates.Count>0)
            {
                var dialog=new MeasureEditorDialog("Retention preview",true){Owner=this};
                foreach(var row in candidates) dialog.Text(Local(row.CompletedUtc),row.FilePath,1024,true);
                dialog.ShowDialog();
            }
        });
        return new ScrollViewer {Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    }

    private UIElement History()
    {
        var container=new DockPanel {Margin=new Thickness(12)};
        var filters=new WrapPanel();
        Field(filters,"From",from);Field(filters,"Through",through);Field(filters,"Type",type);Field(filters,"Status",status);
        if(Can("History")) Add(filters,"Apply filters",LoadHistoryAsync);
        if(Can("Export")) Add(filters,"Export Backup History",ExportAsync);
        DockPanel.SetDock(filters,Dock.Top);container.Children.Add(filters);
        var actions=new WrapPanel();
        Add(actions,"Previous",_=>{page=Math.Max(0,page-1);ShowPage();return Task.CompletedTask;});
        actions.Children.Add(pagination);
        Add(actions,"Next",_=>{if((page+1)*PageSize<rows.Length)page++;ShowPage();return Task.CompletedTask;});
        if(Can("History"))
        {
            Add(actions,"View Backup Details",_=>ShowDetails());
            Add(actions,"Open File Location",_=>OpenFolder((history.SelectedItem as HistoryRow)?.Run.Package));
        }
        if(Can("Verify")) Add(actions,"Verify Existing Backup",async token=>
        {
            if(history.SelectedItem is not HistoryRow row) {notice.Text="Select a backup to verify.";return;}
            await service.VerifyAsync(row.Run.Id,token);
            notice.Text="Backup verification passed.";
        });
        DockPanel.SetDock(actions,Dock.Bottom);container.Children.Add(actions);
        foreach(var (caption,property) in new (string,string)[]
        {
            ("Started (local)","Started"),("Type","Run.Type"),("Filename","Run.FileName"),("Size","SizeText"),
            ("Destination","Run.Destination"),("Duration","Duration"),("Verification","Verification"),
            ("Status","Status"),("Created by","Run.Operator"),("Failure reason","Run.Failure")
        }) history.Columns.Add(new DataGridTextColumn {Header=caption,Binding=new Binding(property),MinWidth=80});
        container.Children.Add(history);
        return container;
    }

    private async Task RefreshAsync(CancellationToken token)
    {
        if(Can("View"))
        {
            var data=await service.DashboardAsync(token);
            saved=data.Options;
            var available=await Task.Run(()=>data.History.Where(row=>row.Status=="Succeeded" && BackupManagementService.Available(row)).ToArray(),token);
            var latest=available.FirstOrDefault();
            var lastAutomatic=data.History.FirstOrDefault(row=>row.Type=="Automatic");
            lastBackupFolder=latest?.Package;
            summaryCards.Children.Clear();
            Card("Last successful backup",Local(data.History.FirstOrDefault(row=>row.Status=="Succeeded")?.CompletedUtc));
            Card("Next scheduled backup",Local(data.Next));
            Card("Automatic backup",data.Options.Enabled?"Enabled":"Disabled");
            Card("Available verified backups",available.Length.ToString(CultureInfo.CurrentCulture));
            Card("Latest backup size",latest is null?"—":Size(latest.Size));
            Card("Destination free space",data.FreeBytes is long free?Size(free):"Unavailable");
            Card("Latest verification",latest is null?"Unavailable":"Integrity ok · FK 0");
            Card("Pending or missed occurrence",Local(data.Due));
            overview.Text=string.Join(Environment.NewLine,new[]{
                $"Destination  {(data.Options.Destination.Length==0?"Not configured":data.Options.Destination)}",
                latest is null?"No available verified backup exists.":data.Options.RetentionDays>0 &&
                    latest.CompletedUtc<DateTimeOffset.UtcNow.AddDays(-data.Options.RetentionDays)?"The latest available backup is older than the retention period.":"",
                lastAutomatic is {Status:not "Succeeded"}?lastAutomatic.Failure??"The latest automatic backup was interrupted.":"",
                data.DestinationWarning??""}.Where(text=>text.Length>0));
        }
        if(Can("Settings"))
        {
            var data=await service.SettingsAsync(token);
            saved=data.Options;Populate(data.Options);
            next.Text=$"Next scheduled backup  {Local(data.Next)}";
        }
        if(Can("History")) await LoadHistoryAsync(token);
    }

    private void Populate(BackupOptions options)
    {
        automatic.IsChecked=options.Enabled || options.Destination.Length==0;
        destination.Text=options.Destination;
        time.Text=$"{options.Hour:00}:{options.Minute:00}";
        retention.Text=options.RetentionDays.ToString(CultureInfo.InvariantCulture);
        catchUp.IsChecked=options.CatchUp;
        retry.Text=options.RetryMinutes.ToString(CultureInfo.InvariantCulture);
        retries.Text=options.Retries.ToString(CultureInfo.InvariantCulture);
        compress.IsChecked=options.Compress;
    }

    private async Task SaveSettingsAsync(CancellationToken token)
    {
        if(saved is null || !TimeOnly.TryParseExact(time.Text,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var at) ||
            !int.TryParse(retention.Text,out var days) || !int.TryParse(retry.Text,out var interval) || !int.TryParse(retries.Text,out var attempts))
        {notice.Text="Enter a valid time and whole-number settings.";return;}
        await service.SaveAsync(saved with {Destination=destination.Text,Enabled=automatic.IsChecked==true,Hour=at.Hour,
            Minute=at.Minute,RetentionDays=days,CatchUp=catchUp.IsChecked==true,RetryMinutes=interval,Retries=attempts,
            Compress=compress.IsChecked==true},token);
        await RefreshAsync(token);
        notice.Text="Backup settings saved.";
    }

    private async Task ManualAsync(string? folder,CancellationToken token)
    {
        var target=folder??saved?.Destination;
        if(string.IsNullOrWhiteSpace(target)) target=Browse();
        if(string.IsNullOrWhiteSpace(target)) return;
        cancelWork.Visibility=Visibility.Visible;
        try
        {
            var run=await service.CreateAsync(target,new Progress<string>(value=>notice.Text=value),token);
            await RefreshAsync(closed.Token);
            if(run.Status=="Succeeded") lastBackupFolder=run.Package;
            notice.Text=run.Status=="Succeeded"?$"Verified backup saved to {run.FilePath}":run.Failure??"Backup interrupted.";
        }
        finally {cancelWork.Visibility=Visibility.Collapsed;}
    }

    private async Task<HistoryRow[]> FilteredAsync(bool export,CancellationToken token)
    {
        var begin=from.SelectedDate;
        var end=through.SelectedDate;
        if(begin>end) throw new ArgumentException("Select an ordered date range.");
        var kind=type.SelectedItem as string;
        var state=status.SelectedItem as string;
        var all=await service.HistoryAsync(export,token);
        return await Task.Run(()=>all.Where(run=>(kind=="All" || kind==run.Type) &&
                (!begin.HasValue || run.StartedUtc.LocalDateTime.Date>=begin) &&
                (!end.HasValue || run.StartedUtc.LocalDateTime.Date<=end))
            .Select(run=>new HistoryRow(run,run.Status=="Succeeded" && !BackupManagementService.Available(run)
                ?"Missing or inaccessible":run.Status))
            .Where(row=>state=="All" || row.Status==state || row.Run.Status==state).ToArray(),token);
    }

    private async Task LoadHistoryAsync(CancellationToken token)
    {rows=await FilteredAsync(false,token);page=0;ShowPage();}
    private void ShowPage()
    {
        history.ItemsSource=rows.Skip(page*PageSize).Take(PageSize).ToArray();
        pagination.Text=$"Page {page+1} of {Math.Max(1,(rows.Length+PageSize-1)/PageSize)} · {rows.Length} backups";
    }
    private async Task ExportAsync(CancellationToken token)
    {
        var filtered=await FilteredAsync(true,token);
        var picker=new SaveFileDialog {FileName="database-backup-history",Filter="Excel workbook (*.xlsx)|*.xlsx|CSV file (*.csv)|*.csv"};
        if(picker.ShowDialog(this)!=true) return;
        var output=new List<object[]> {new object[] {"Started UTC","Type","Filename","Bytes","Destination","Duration","Verification","Status","Created by","Failure"}};
        output.AddRange(filtered.Select(row=>new object[] {row.Run.StartedUtc.UtcDateTime,row.Run.Type,row.Run.FileName??"",
            (decimal)row.Run.Size,row.Run.Destination,row.Duration,row.Verification,row.Status,row.Run.Operator,row.Run.Failure??""}));
        await Task.Run(()=>ReceiptHistoryExport.WriteTable(picker.FileName,"Backup history",output,picker.FilterIndex==1),token);
        notice.Text="Backup history exported.";
    }
    private Task ShowDetails()
    {
        if(history.SelectedItem is not HistoryRow row) {notice.Text="Select a backup.";return Task.CompletedTask;}
        var window=new MeasureEditorDialog("Backup details",true){Owner=this};
        window.Text("Status",row.Status,120,true);
        window.Text("Backup ID",row.Run.Id.ToString(),50,true);
        window.Text("Installation ID",row.Run.InstallationId.ToString(),50,true);
        window.Text("File",row.Run.FilePath,1024,true);
        window.Text("Manifest",row.Run.ManifestPath,1024,true);
        window.Text("Created by",row.Run.Operator,150,true);
        window.Text("Protection",row.Run.Protection,120,true);
        window.Text("Latest migration",row.Run.Migrations?.LastOrDefault(),150,true);
        window.Text("SHA-256",row.Run.Sha256,80,true);
        window.Text("Verification",row.Verification,150,true);
        window.Text("Failure reason",row.Run.Failure,500,true);
        window.ShowDialog();
        return Task.CompletedTask;
    }

    private async Task Execute(Func<CancellationToken,Task> action)
    {
        if(running is not null) return;
        using var operation=CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
        running=operation;tabs.IsEnabled=false;notice.Text="";
        try {await action(operation.Token);}
        catch(OperationCanceledException) {notice.Text="Operation canceled.";}
        catch(Exception error) {notice.Text=BackupManagementService.Error(error);}
        finally {running=null;tabs.IsEnabled=true;}
    }
    private void Add(Panel panel,string caption,Func<CancellationToken,Task> action,bool primary=false)
    {
        var button=new Button {Content=caption,Padding=new Thickness(9,4,9,4),Margin=new Thickness(0,4,7,4),
            HorizontalAlignment=HorizontalAlignment.Left};
        if(primary) button.SetResourceReference(StyleProperty,"PrimaryBillingButton");
        button.Click+=async (_,_)=>await Execute(action);
        panel.Children.Add(button);
    }
    private static void Field(Panel panel,string label,Control control)
    {
        var field=new StackPanel {Margin=new Thickness(0,4,8,4),HorizontalAlignment=HorizontalAlignment.Left};
        field.Children.Add(new Label {Content=label,Target=control});
        control.MinWidth=Math.Max(120,control.MinWidth);
        control.MinHeight=26;
        field.Children.Add(control);panel.Children.Add(field);
    }
    private void Card(string label,string value)
    {
        var card=new Border {Width=224,MinHeight=62,Margin=new Thickness(0,5,8,0),Padding=new Thickness(10),
            BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(5)};
        card.SetResourceReference(Border.BackgroundProperty,"Palette.Surface");
        card.SetResourceReference(Border.BorderBrushProperty,"Palette.GridLine");
        card.Child=new StackPanel {Children={
            new TextBlock {Text=label,TextWrapping=TextWrapping.Wrap},
            new TextBlock {Text=value,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,4,0,0),TextWrapping=TextWrapping.Wrap}
        }};
        summaryCards.Children.Add(card);
    }
    private string? Browse()
    {
        var picker=new OpenFolderDialog {Title="Select a backup destination"};
        return picker.ShowDialog(this)==true?picker.FolderName:null;
    }
    private Task OpenFolder(string? path)
    {
        if(string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) notice.Text="The backup folder is unavailable.";
        else Process.Start(new ProcessStartInfo(path){UseShellExecute=true});
        return Task.CompletedTask;
    }
    private Task SelectTab(string name)
    {
        tabs.SelectedItem=tabs.Items.OfType<TabItem>().FirstOrDefault(tab=>Equals(tab.Header,name));
        return Task.CompletedTask;
    }
    private static string Local(DateTimeOffset? date)=>date?.LocalDateTime.ToString("dd MMM yyyy HH:mm",CultureInfo.CurrentCulture)??"—";
    private static string Size(long bytes)=>$"{bytes/1048576m:N2} MB";
    private sealed record HistoryRow(BackupRun Run,string Status)
    {
        public string Started=>Local(Run.StartedUtc);
        public string SizeText=>Run.Size>0?Size(Run.Size):"—";
        public string Duration=>Run.CompletedUtc is {} end?(end-Run.StartedUtc).ToString("g"):"—";
        public string Verification=>Run.Integrity=="ok"?"Integrity ok · FK 0":"—";
    }
}
