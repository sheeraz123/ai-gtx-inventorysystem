using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using GTS.Billing.Application;
using System.IO;

namespace GTS.Billing.Presentation.Wpf;

public sealed partial class CustomerImportView : UserControl
{
    private static readonly string[] Stages=["Upload","Mapping","Validate and resolve source conflicts",
        "Destination preview and review","Final approval and import","Result"];
    private const int PageSize=50;
    private const int BatchLimit=100;
    private readonly DockPanel shell=new();
    private readonly StackPanel header=new(), body=new(), footer=new();
    private readonly ComboBox company=new() {DisplayMemberPath="Company.Name",MinWidth=220};
    private readonly TextBlock status=Label("");
    private readonly TextBlock heading=Label("");
    private readonly TextBlock progress=Label("");
    private CustomerImportWorkspaceService? workspace;
    private CustomerImportPreviewService? matcher;
    private CustomerImportExecutionService? executor;
    private CustomerImportHistoryService? history;
    private IImportSourceReader? reader;
    private CancellationToken lifetime;
    private CancellationTokenSource? work;
    private AccessSnapshot access=AccessSnapshot.Denied;
    private bool busy, submitting, changingCompany;
    private int generation, stage, sourcePage=1, destinationPage=1, historyPage=1;
    private string destination="customer-import", sourceSystem="", sourceQuery="", destinationQuery="";
    private LegacySourceStatus? sourceFilter;
    private ImportProposalAction? destinationFilter;
    private string? path, worksheet, historyOutcome;
    private ImportReadResult? parsed;
    private LegacyCustomerNormalization? normalized;
    private LegacySourcePreview? source;
    private ImportDestinationPreview? preview;
    private CustomerImportReceipt? receipt;
    private Guid? operation, historyBatch, historyOperation;
    private Guid? wizardCompany, historyCompany, templateCompany;
    private bool uncertain;
    private readonly Dictionary<LegacyCustomerField,string> mapping=[];
    private readonly List<LegacySourceResolution> sourceDecisions=[];
    private readonly List<ImportDestinationDecision> destinationDecisions=[];
    private readonly HashSet<LegacyCustomerIdentity> selected=[], excluded=[], completed=[];
    private readonly HashSet<LegacySourceRowRef> invalidExcluded=[];
    private readonly Dictionary<LegacyCustomerIdentity,(string Reason,string Evidence)> sameYear=[];
    private readonly List<CustomerImportReceipt> completedBatches=[];
    private readonly Dictionary<Guid,HashSet<LegacyCustomerIdentity>> completedByCompany=[];
    private CustomerImportScope? Scope=>company.SelectedItem as CustomerImportScope;

    public CustomerImportView()
    {
        Margin=new Thickness(14);
        heading.FontSize=24;
        heading.FontWeight=FontWeights.SemiBold;
        header.Children.Add(heading);
        var scopeLine=Row(Label("Destination company"),company);
        header.Children.Add(scopeLine);
        scopeLine.Children.Add(Label("Import module"));
        scopeLine.Children.Add(importModule);
        importModule.SelectionChanged+=(_,_)=>{ResetSession();Render();};
        header.Children.Add(progress);
        status.SetResourceReference(BackgroundProperty,"Palette.InvoiceHeading");
        status.Padding=new Thickness(8);
        header.Children.Add(status);
        DockPanel.SetDock(header,Dock.Top);
        DockPanel.SetDock(footer,Dock.Bottom);
        shell.Children.Add(header);
        shell.Children.Add(footer);
        shell.Children.Add(new ScrollViewer {Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Content=shell;
        company.SelectionChanged+=(_,_)=>ChangeCompany();
        System.Windows.Automation.AutomationProperties.SetName(company,"Destination company");
    }

    internal void Configure(CustomerImportWorkspaceService scopeService,CustomerImportPreviewService previewService,
        CustomerImportExecutionService executionService,CustomerImportHistoryService historyService,IImportSourceReader sourceReader,
        CancellationToken token)
    {
        workspace=scopeService; matcher=previewService; executor=executionService; history=historyService;
        reader=sourceReader; lifetime=token;
    }

    internal void SetAccess(AccessSnapshot value)
    {
        if(access.EquivalentTo(value)) return;
        access=value;
        generation++;
        work?.Cancel();
        ResetSession();
        wizardCompany=null;
        historyCompany=null;
        templateCompany=null;
        changingCompany=true;
        company.ItemsSource=null;
        changingCompany=false;
        Say("Company authorization changed. The previous in-memory review was cleared.");
        Render();
        if(IsVisible && Available(destination)) _=OpenAsync(destination);
    }

    private bool Available(string code)=>access.CanNavigate(code);
    internal async Task OpenAsync(string code)
    {
        destination=code;
        historyPage=1;
        historyBatch=null;
        historyOutcome=null;
        historyOperation=null;
        historyResult=null;
        Render();
        if(workspace is null || !Available(code)) return;
        var previous=code switch
        {
            "customer-import-history"=>historyCompany??wizardCompany,
            "customer-import-template"=>templateCompany??wizardCompany,
            _=>wizardCompany
        };
        await RunAsync("Checking company access and deployment readiness…",async (ct,version)=>
        {
            var scopes=await workspace.ScopesAsync(ct);
            if(!Current(version,ct)) return;
            changingCompany=true;
            try
            {
                var allowed=scopes.Where(s=>code!="customer-import-history" || s.History).ToArray();
                company.ItemsSource=allowed;
                company.SelectedItem=allowed.FirstOrDefault(x=>x.Company.CompanyId==previous);
            }
            finally{changingCompany=false;}
            if(code=="customer-import" && Scope is null && previous is not null)
            {
                ResetSession();
                wizardCompany=null;
                Say("Company access is unavailable. The previous in-memory review was cleared.");
                return;
            }
            Say(Scope switch
            {
                {Ready:false} when code!="customer-import-template"=>"Unavailable — deploy the approved Customer Import migration first.",
                not null=>"Destination scope confirmed.",
                _ when company.Items.Count==0=>"No companies are available under your import permissions.",
                _=>"Select the destination company to continue."
            });
        });
        if(destination=="customer-import-history" && Scope is {Ready:true}) await LoadHistoryAsync();
    }

    private void ChangeCompany()
    {
        if(changingCompany) return;
        if(destination=="customer-import" && IsProductImport)
        {
            wizardCompany=Scope?.Company.CompanyId;
            ResetSession();
            Say("Choose a product workbook for the selected company.");
            Render();
            return;
        }
        if(destination!="customer-import")
        {
            if(destination=="customer-import-history")
            {
                historyCompany=Scope?.Company.CompanyId;
                historyBatch=null; historyOperation=null; historyOutcome=null; historyPage=1;
                historyResult=null; recoveredReceipt=null;
                Say(Scope is {Ready:false}?"Unavailable — the Customer Import migration is required.":"History company changed.");
                Render();
                if(Scope is {Ready:true}) _=LoadHistoryAsync();
            }
            else
            {
                templateCompany=Scope?.Company.CompanyId;
                Say(Scope is null?"Select the destination company to continue.":"Destination scope confirmed.");
                Render();
            }
            return;
        }
        if((selected.Count+excluded.Count+invalidExcluded.Count+destinationDecisions.Count+sameYear.Count>0) &&
            !Confirm("Changing the destination clears its pending decisions, selection and approval. Source review is retained. Continue?"))
        {
            changingCompany=true;
            company.SelectedItem=company.Items.Cast<CustomerImportScope>().FirstOrDefault(s=>s.Company.CompanyId==wizardCompany);
            changingCompany=false;
            return;
        }
        generation++;
        work?.Cancel();
        wizardCompany=Scope?.Company.CompanyId;
        ClearDestination();
        completed.Clear();
        if(wizardCompany is Guid id && completedByCompany.TryGetValue(id,out var prior)) completed.UnionWith(prior);
        receipt=null;
        operation=null;
        uncertain=false;
        stage=Math.Min(stage,2);
        historyBatch=null;
        historyOperation=null;
        historyOutcome=null;
        historyPage=1;
        historyResult=null;
        recoveredReceipt=null;
        Say(Scope is {Ready:false}?"Unavailable — the Customer Import migration is required.":"Destination review cleared. Source evidence is retained.");
        Render();
        if(destination=="customer-import-history" && Scope is {Ready:true}) _=LoadHistoryAsync();
    }

    private bool Current(int version,CancellationToken ct)=>generation==version && !ct.IsCancellationRequested;

    private async Task RunAsync(string message,Func<CancellationToken,int,Task> action,bool isSubmission=false)
    {
        if(busy) return;
        var version=++generation;
        using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        work=cancellation;
        busy=true;
        submitting=isSubmission;
        Say(message);
        Render();
        try { await action(cancellation.Token,version); }
        catch(OperationCanceledException)
        {
            if(version==generation) Say(uncertain?"Import outcome is uncertain. Use operation lookup.":"Cancelled.");
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
            or System.Data.Common.DbException or System.Security.SecurityException)
        {
            if(version==generation) Say(uncertain?"Import outcome is uncertain. Use operation lookup.":"Operation unavailable. Check permissions, file access and deployment readiness.");
        }
        finally
        {
            busy=false;
            submitting=false;
            work=null;
            Render();
        }
    }

    private void Render()
    {
        body.Children.Clear();
        footer.Children.Clear();
        heading.Text=destination switch
        {
            "customer-import-template"=>"Download Templates",
            "customer-import-history"=>"Import History",
            _=>"Import Customers"
        };
        company.IsEnabled=!busy && !uncertain;
        importModule.IsEnabled=!busy && !uncertain;
        importModule.Visibility=destination=="customer-import"?Visibility.Visible:Visibility.Collapsed;
        progress.Text=destination=="customer-import"
            ?string.Join("   ›   ",Stages.Select((title,i)=>i==stage?$"[{i+1}. {title}]":$"{i+1}. {title}")):"";
        if(busy)
        {
            if(!submitting) footer.Children.Add(Row(Button("Cancel operation",()=>work?.Cancel())));
            else footer.Children.Add(Row(Button("Request cancellation",()=>work?.Cancel())));
            return;
        }
        if(!Available(destination)) return;
        if(destination=="customer-import-template"){RenderTemplate();return;}
        if(Scope is not {Ready:true})
        {
            body.Children.Add(Label(Scope is null?"Choose an authorized destination company.":"Customer Import is unavailable until the approved schema is deployed."));
            footer.Children.Add(Row(Button("Refresh access and readiness",()=>OpenAsync(destination))));
            return;
        }
        if(destination=="customer-import-history"){RenderHistory();return;}
        if(IsProductImport){RenderProductImport();return;}
        if(uncertain){RenderRecovery();return;}
        switch(stage)
        {
            case 0: RenderUpload();break;
            case 1: RenderMapping();break;
            case 2: RenderSource();break;
            case 3: RenderDestination();break;
            case 4: RenderApproval();break;
            case 5: RenderResult();break;
        }
        if(stage is >0 and <5) footer.Children.Add(Row(Button("Back",()=>{stage--;Render();})));
        if(stage is >0 and <5) footer.Children.Add(Row(Button("Cancel import session",StartNew)));
    }

    private void StartNew()
    {
        if(!Confirm("Discard this import session and its review decisions? Saved batches remain in Import History.")) return;
        ResetSession();
        Say("Choose the source system and file.");
        Render();
    }

    private void ResetSession()
    {
        parsed=null; normalized=null; source=null; path=null; worksheet=null; sourceSystem="";
        productPreview=null;productResult=null;productReportFolder=null;
        mapping.Clear(); sourceDecisions.Clear(); completed.Clear(); completedBatches.Clear();
        completedByCompany.Clear();
        receipt=null; operation=null; uncertain=false; stage=0;
        historyResult=null;
        recoveredReceipt=null;
        ClearDestination();
    }

    private void ClearDestination()
    {
        telephoneReview.Clear();
        destinationReason=null;
        preview=null; destinationDecisions.Clear(); selected.Clear(); excluded.Clear(); invalidExcluded.Clear(); sameYear.Clear();
        destinationPage=1;
    }

    private void Say(string message)=>status.Text=message;
    private bool Confirm(string message)=>MessageBox.Show(Window.GetWindow(this),message,"Customer Import",
        MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    internal bool CanLeave()
    {
        if(uncertain && !busy) Say($"Resolve the uncertain import through operation lookup before leaving this workspace. Operation {operation:D}.");
        return !busy && !uncertain;
    }
    internal bool CanEndSession()=>!busy && (parsed is null && !uncertain ||
        Confirm(uncertain?$"End this session? Keep operation ID {operation:D} for read-only lookup.":
            "End this session and discard in-memory import review decisions?"));

    private static TextBlock Label(string text)=>new() {Text=text,TextWrapping=TextWrapping.Wrap,
        Margin=new Thickness(0,4,8,4),VerticalAlignment=VerticalAlignment.Center};
    private static WrapPanel Row(params UIElement[] children)
    {
        var row=new WrapPanel {Margin=new Thickness(0,4,0,4)};
        foreach(var child in children) row.Children.Add(child);
        return row;
    }
    private static Button Button(string caption,Action action)
    {
        var button=new Button {Content=caption,Margin=new Thickness(0,2,8,2),Padding=new Thickness(10,5,10,5)};
        button.SetResourceReference(StyleProperty,"BillingButton");
        button.Click+=(_,_)=>action();
        return button;
    }
    private static Button Button(string caption,Func<Task> action)
    {
        var button=Button(caption,()=>{});
        button.Click+=async (_,_)=>await action();
        return button;
    }
    private static DataGrid Table<T>(IEnumerable<T> items,params (string Caption,string Path)[] columns)
    {
        var table=new DataGrid {AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,MinHeight=90,MaxHeight=330,
            EnableRowVirtualization=true,EnableColumnVirtualization=true,SelectionMode=DataGridSelectionMode.Single,
            ItemsSource=items,Margin=new Thickness(0,5,0,5)};
        foreach(var (caption,path) in columns)
            table.Columns.Add(new DataGridTextColumn {Header=caption,Binding=new Binding(path),
                Width=new DataGridLength(1,DataGridLengthUnitType.Star),MinWidth=85});
        return table;
    }
    private static ComboBox Choices<T>(IEnumerable<T> items,int width=180)=>new(){ItemsSource=items,MinWidth=width,
        Margin=new Thickness(0,2,8,2)};
    private static TextBox Input(string value,int max=100,int width=200)=>new(){Text=value,MaxLength=max,MinWidth=width,
        Margin=new Thickness(0,2,8,2)};
    private static void Replace<T>(List<T> items,T value,Func<T,bool> replace)
    {
        items.RemoveAll(x=>replace(x));
        items.Add(value);
    }
}
