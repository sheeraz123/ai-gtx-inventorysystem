using System.IO;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using GTS.Billing.Application;
using GTS.Billing.Printing;
using Microsoft.Win32;

namespace GTS.Billing.Presentation.Wpf;

public partial class CustomerLedgerView
{
    private DataGrid financialGrid=null!;
    private TextBlock financialTotals=null!,financialPage=null!;
    private DatePicker financialAsOf=null!;
    private FinancialHistoryFilter? financialFilter;
    private int financialCount;
    private bool MayUseHistory(string name)=>access.Allows("RefundAdjustmentHistory.View") && access.Allows("RefundAdjustmentHistory."+name);

    private void ClearFinancialHistory()
    {
        FinancialHistoryTab.Visibility=MayUseHistory("View")?Visibility.Visible:Visibility.Collapsed;
        financialFilter=null;
        financialCount=0;
        financialGrid.ItemsSource=null;
        financialPage.Text="";
        financialTotals.Text="Select filters and refresh to show posted documents.";
        foreach(var control in financialAuditControls) control.Visibility=MayUseHistory("Audit")?Visibility.Visible:Visibility.Collapsed;
        foreach(var control in financialExportControls) control.Visibility=MayUseHistory("Export")?Visibility.Visible:Visibility.Collapsed;
    }

    private readonly List<FrameworkElement> financialAuditControls=[];
    private readonly List<FrameworkElement> financialExportControls=[];

    private void InitializeFinancialHistory()
    {
        var region=new DockPanel{Margin=new Thickness(12)};
        var top=new StackPanel();
        DockPanel.SetDock(top,Dock.Top);
        region.Children.Add(top);
        top.Children.Add(new TextBlock{Text="Refund & Adjustment History",FontSize=21,FontWeight=FontWeights.SemiBold});
        top.Children.Add(new TextBlock{Text="Use the ledger customer and financial year selectors to narrow the results. Effective dates and UTC posting dates are separate.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,8)});
        var filters=new WrapPanel();
        top.Children.Add(filters);
        var from=Field("Document effective from",new DatePicker());
        var to=Field("Document effective to",new DatePicker());
        var asOf=financialAsOf=Field("Financial as of",new DatePicker{SelectedDate=DateTime.Today});
        var postedFrom=Field("Posted from (UTC)",new DatePicker(),financialAuditControls);
        var postedTo=Field("Posted through (UTC)",new DatePicker(),financialAuditControls);
        var type=Choice("Document type","All","Advance Refund","Debit Adjustment","Credit Adjustment");
        var number=Field("Official or request reference",new TextBox{MaxLength=120,MinWidth=155});
        var mode=Choice("Payment mode",new[]{"All"}.Concat(RefundDisbursementModes.All).ToArray());
        var instrument=Field("Payment instrument",new TextBox{MaxLength=120});
        var invoice=Field("Related invoice",new TextBox{MaxLength=120});
        var category=Field("Adjustment category",new TextBox{MaxLength=120});
        var status=Choice("Status","All","Posted","Recognized","Partially recognized","Partially reversed","Fully reversed",
            "Pending clearance","Scheduled","Unpaid funding released");
        var sort=Choice("Sort","Newest","Oldest","Number","Amount");
        var size=Choice("Page size","25","50","100");

        var buttons=new WrapPanel{Margin=new Thickness(0,4,0,6)};
        top.Children.Add(buttons);
        Add("Refresh",async ()=>
        {
            if(asOf.SelectedDate is not DateTime date) {Notice.Text="Choose a financial as-of date.";return;}
            var cutoff=DateOnly.FromDateTime(date);
            var range=LedgerDateRange(Day(from),Day(to),cutoff);
            financialFilter=new(cutoff,range.From,range.To,Utc(postedFrom),Utc(postedTo,true),
                Value(type),number.Text.Trim(),Value(mode),instrument.Text.Trim(),invoice.Text.Trim(),category.Text.Trim(),
                Value(status),Value(sort),0,int.Parse(Value(size),System.Globalization.CultureInfo.InvariantCulture));
            await LoadFinancialHistoryAsync();
        });
        Add("Previous",()=>Move(-1));
        Add("Next",()=>Move(1));
        Add("View document",ViewFinancialDocumentAsync);
        Add("Excel summaries",()=>ExportFinancialHistoryAsync(true,false),financialExportControls);
        Add("CSV summaries",()=>ExportFinancialHistoryAsync(false,false),financialExportControls);
        Add("Excel lifecycle",()=>ExportFinancialHistoryAsync(true,true),financialExportControls);
        Add("CSV lifecycle",()=>ExportFinancialHistoryAsync(false,true),financialExportControls);
        financialPage=new TextBlock{Margin=new Thickness(8,4,0,0)};
        buttons.Children.Add(financialPage);
        financialTotals=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,0,8)};
        top.Children.Add(financialTotals);
        financialGrid=new DataGrid{IsReadOnly=true,CanUserAddRows=false,CanUserSortColumns=true,AutoGenerateColumns=false,SelectionMode=DataGridSelectionMode.Single};
        foreach(var (label,path,format) in new[]{("Type","Type",""),("Number","Number",""),("Customer","Customer",""),("FY","Year",""),
            ("Effective date","EffectiveDate","dd MMM yyyy"),("Posted (UTC)","PostedUtc","u"),
            ("Original (₹)","Original","N2"),("Net effective (₹)","Net","N2"),("Status","Status","")})
            financialGrid.Columns.Add(new DataGridTextColumn{Header=label,SortMemberPath=path,
                CanUserSort=path is "Number" or "EffectiveDate" or "Original",Binding=new Binding(path){StringFormat=format.Length==0?null:format}});
        financialGrid.Sorting+=async (_,e)=>
        {
            e.Handled=true;
            if(financialFilter is not {} filter) return;
            var order=e.Column.SortMemberPath switch
            {
                "Number"=>"Number",
                "Original"=>"Amount",
                _=>filter.Sort=="Newest"?"Oldest":"Newest"
            };
            sort.SelectedItem=order;
            financialFilter=filter with {Sort=order,Page=0};
            await LoadFinancialHistoryAsync();
        };
        financialGrid.MouseDoubleClick+=async (_,e)=>
        {
            if(e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(financialGrid,source) is DataGridRow)
                await ViewFinancialDocumentAsync();
        };
        region.Children.Add(financialGrid);
        FinancialHistoryContent.Content=region;

        T Field<T>(string label,T control,List<FrameworkElement>? restricted=null) where T:FrameworkElement
        {
            var stack=new StackPanel{Margin=new Thickness(0,2,8,4)};
            stack.Children.Add(new Label{Content=label,Target=control,Padding=new Thickness(0,0,0,3)});
            control.MinWidth=Math.Max(115,control.MinWidth);stack.Children.Add(control);filters.Children.Add(stack);
            restricted?.Add(stack);
            return control;
        }

        ComboBox Choice(string label,params string[] choices)=>Field(label,new ComboBox{ItemsSource=choices,SelectedIndex=0});

        void Add(string label,Func<Task> handler,List<FrameworkElement>? restricted=null)
        {
            var b=new Button{Content=label,Margin=new Thickness(0,0,6,4),Padding=new Thickness(7,3,7,3)};
            b.Click+=async (_,_)=>await handler();
            buttons.Children.Add(b);
            restricted?.Add(b);
        }

        async Task Move(int step)
        {
            if(financialFilter is not {} filter) return;
            var page=filter.Page+step;
            if(page<0 || page*filter.PageSize>=financialCount) return;
            financialFilter=filter with {Page=page};
            await LoadFinancialHistoryAsync();
        }

        static string Value(ComboBox combo)=>combo.SelectedItem as string is { } value && value!="All"?value:"";
        static DateOnly? Day(DatePicker picker)=>picker.SelectedDate is DateTime date?DateOnly.FromDateTime(date):null;
        static DateTime? Utc(DatePicker picker,bool exclusive=false)=>picker.SelectedDate is DateTime date
            ?DateTime.SpecifyKind(exclusive?date.Date.AddDays(1):date.Date,DateTimeKind.Utc):null;
    }

    private CustomerLedgerRequest? HistoryRequest(CustomerLedgerAction action,Guid? id=null,Guid? eventId=null)
    {
        if(busy || access.CurrentCompanyId is not Guid company || financialFilter is not {} filter) return null;
        return new(company,action,selected?.Id,(Year.SelectedItem as CustomerLedgerOption)?.Id,
            FinancialHistory:filter,FinancialDocumentId:id,FinancialEventId:eventId);
    }

    private async Task LoadFinancialHistoryAsync()
    {
        if(HistoryRequest(CustomerLedgerAction.FinancialHistory) is not {} request) return;
        var result=await ExecuteAsync(request,write:true);
        if(result is null) return;
        Show(result);
        financialGrid.ItemsSource=result.FinancialHistory?.Rows;
        financialCount=result.FinancialHistory?.Count??0;
        var filter=request.FinancialHistory!;
        financialPage.Text=financialCount==0?"No matching posted documents":
            $"Page {filter.Page+1} of {(financialCount+filter.PageSize-1)/filter.PageSize} · {financialCount} documents";
        financialTotals.Text=result.FinancialHistory?.Totals is {} totals
            ?string.Join(Environment.NewLine,totals.OrderBy(x=>x.Key).Select(x=>TotalsLabel(x.Key,x.Value))):"";
    }

    private static string TotalsLabel(string type,FinancialHistoryAmounts a)=>
        $"{type} · Original ₹{a.Original/100m:N2} · Gross effective ₹{a.Gross/100m:N2} · Reversed ₹{a.Reversed/100m:N2} · Net ₹{a.Net/100m:N2}"+
        (type=="Advance Refund"
            ?$" · Pending cheque ₹{a.Pending/100m:N2} · Scheduled ₹{a.Scheduled/100m:N2} · Released ₹{a.Released/100m:N2} · Encumbered now ₹{a.Encumbered/100m:N2}"
            :$" · Committed now ₹{a.Committed/100m:N2} · Reversible now ₹{a.Reversible/100m:N2}");

    private async Task ViewFinancialDocumentAsync()
    {
        if(financialGrid.SelectedItem is not FinancialHistoryRow row ||
            HistoryRequest(CustomerLedgerAction.FinancialHistoryDetails,row.Id) is not {} request) return;
        var result=await ExecuteAsync(request,write:true);
        if(result?.FinancialHistory?.Detail is not {} detail)
        {if(result is not null) Show(result);return;}
        var window=new MeasureEditorDialog("Refund & Adjustment History",true){Owner=Window.GetWindow(this),Width=980};
        window.Text(row.Type,row.Number+" · "+row.Customer,300,true);
        window.Text("Financial position",TotalsLabel(row.Type,row.Amounts),500,true);
        window.Text("Posting identity",detail.Identity is null?"Posting-time snapshot unavailable.":"Captured at original posting.",160,true);
        if(detail.Identity is { } identity)
        {
            window.Text("Posting-time company",identity.Company,240,true);
            window.Text("Posting-time customer",identity.Customer+" · "+identity.CustomerCode,240,true);
            using var snapshot=System.Text.Json.JsonDocument.Parse(identity.DocumentJson);
            foreach(var key in new[]{"Category","Reason","ExternalReference","InvoiceNumber","Remarks"})
                if(snapshot.RootElement.TryGetProperty(key,out var field) && field.ValueKind==System.Text.Json.JsonValueKind.String &&
                    field.GetString() is {Length:>0} text) window.Text(key,text,500,true);
        }
        var timeline=new DataGrid{IsReadOnly=true,CanUserAddRows=false,Height=220,ItemsSource=detail.Events};
        timeline.AutoGeneratingColumn+=(_,e)=>e.Cancel=!MayUseHistory("Audit") && e.PropertyName is "PostedUtc" or "Reason" or "Evidence";
        window.AddField("Lifecycle timeline",timeline,null);
        var copy=window.Choice("Copy",new[]{"Original Posting Copy","Current Status Copy"},"Original Posting Copy",
            locked:false);
        // The surrounding detail window is read-only. Copy selection only affects the output.
        copy.IsEnabled=true;
        if(MayUseHistory(row.Type=="Advance Refund"?"PrintRefund":"PrintAdjustment"))
        {
            Action("Preview",()=>Render(false,false,null));
            Action("Print",()=>Render(true,false,null));
            Action("Save PDF",()=>Render(true,true,null));
        }
        if(MayUseHistory("Reversal") && MayUseHistory("PrintReversal"))
        {
            Action("Preview acknowledgement",()=>Acknowledgement(false));
            Action("Print acknowledgement",()=>Acknowledgement(true));
            Action("Save acknowledgement PDF",()=>Acknowledgement(true,true));
        }
        if(MayUseHistory("Share"))
        {
            Action("Prepare email",()=>Share("email"));
            Action("Prepare WhatsApp",()=>Share("WhatsApp"));
        }
        window.ShowDialog();

        void Action(string caption,Func<Task> run)=>window.ActionButton(caption).Click+=async (_,_)=>await run();

        Task Acknowledgement(bool print,bool pdf=false)
        {
            if(timeline.SelectedItem is FinancialHistoryEvent e &&
                e.Kind is "Reverse" or "Return" or "CancelFuture" or "DebitAdjustmentReversal" or "CreditAdjustmentReversal")
                return Render(print,pdf,e.Id);
            window.ShowMessage("Select an eligible reversal or cancellation event.");
            return Task.CompletedTask;
        }

        async Task Render(bool print,bool pdf,Guid? eventId)
        {
            if(busy) return;
            var response=await ExecuteAsync(request with {Action=print?CustomerLedgerAction.PrintFinancialDocument:
                CustomerLedgerAction.PreviewFinancialDocument,FinancialEventId=eventId},write:true);
            if(response?.FinancialHistory?.Detail is not {} authorized)
            {window.ShowMessage(response?.Message??"Document unavailable.");return;}
            try
            {
                var doc=RefundAdjustmentDocumentRenderer.Render(authorized,copy.SelectedIndex==1,eventId);
                if(!print)
                {
                    new Window{Title=row.Number,Owner=window,Width=875,Height=720,
                        Content=new FlowDocumentPageViewer{Document=doc}}.ShowDialog();
                    return;
                }
                var printer=new PrintDialog{PrintTicket=new PrintTicket{PageMediaSize=new PageMediaSize(PageMediaSizeName.ISOA4),
                    PageOrientation=PageOrientation.Portrait}};
                if(printer.ShowDialog()!=true) return;
                if(pdf && printer.PrintQueue?.Name.Contains("PDF",StringComparison.OrdinalIgnoreCase)!=true)
                {window.ShowMessage("Choose a Windows PDF printer to save a PDF.");return;}
                printer.PrintDocument(new FinancialDocumentPaginator(((IDocumentPaginatorSource)doc).DocumentPaginator,row.Number),row.Number);
                window.ShowMessage("Document submitted to the selected Windows print queue.");
            }
            catch(Exception e) when(e is PrintSystemException or IOException or InvalidOperationException or NotSupportedException or
                System.Text.Json.JsonException or FormatException)
            {window.ShowMessage("Windows could not prepare this document.");}
        }

        async Task Share(string channel)
        {
            if(busy) return;
            var response=await ExecuteAsync(request with {Action=CustomerLedgerAction.PrepareFinancialShare},write:true);
            if(response?.FinancialHistory?.Detail is not {} authorized)
            {window.ShowMessage(response?.Message??"Message preparation unavailable.");return;}
            var header=authorized.Header;
            var mode=copy.SelectedIndex==1?$"current-status copy as of {authorized.AsOf:dd MMM yyyy}":"original posting copy";
            var message=$"Hello {header.Customer}, please find the {mode} of {header.Type} {header.Number} attached. Original amount ₹{header.Original:N2}.";
            var share=new MeasureEditorDialog($"Prepare {channel} message",false){Owner=window};
            share.Text("Message",message,1000,true);
            share.Text("Next step","Verify the recipient, attach the document and send it from your own app.",180,true);
            share.Save(()=>
            {
                try {Clipboard.SetText(message);return Task.FromResult<string?>(null);}
                catch(System.Runtime.InteropServices.ExternalException) {return Task.FromResult<string?>("The clipboard is busy.");}
            },"Copy message");
            share.ShowDialog();
        }
    }

    private async Task ExportFinancialHistoryAsync(bool xlsx,bool events)
    {
        if(HistoryRequest(events?CustomerLedgerAction.ExportFinancialHistoryEvents:CustomerLedgerAction.ExportFinancialHistory) is not {} request)
            return;
        var save=new SaveFileDialog{Filter=xlsx?"Excel workbook (*.xlsx)|*.xlsx":"CSV (*.csv)|*.csv",
            FileName=events?"refund-adjustment-lifecycle":"refund-adjustment-history"};
        if(save.ShowDialog(Window.GetWindow(this))!=true) return;
        var result=await ExecuteAsync(request,write:true);
        if(result?.FinancialHistory is not {} data)
        {if(result is not null) Show(result);return;}
        try
        {
            await Task.Run(()=>ReceiptHistoryExport.WriteTable(save.FileName,events?"Lifecycle":"Documents",Rows(),xlsx));
            Notice.Text="History exported.";
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException)
        {Notice.Text="Could not save the history export to the selected location.";}

        IEnumerable<object[]> Rows()
        {
            yield return ["Financial as of",request.FinancialHistory!.AsOf];
            if(events)
            {
                yield return ["Document","Type","Event","Effective or operational date","Ledger offset date","Amount","Reference","Entry","Original entry","Posted UTC"];
                foreach(var doc in data.Details??[])
                    foreach(var e in doc.Events)
                        yield return [doc.Header.Number,doc.Header.Type,e.Kind,e.Date,(object?)e.OffsetDate??"",
                            e.AmountMinor/100m,e.Reference,e.Id.ToString(),e.OriginalId?.ToString()??"",(object?)e.PostedUtc??""];
                yield break;
            }
            yield return ["Document","Type","Customer","FY","Effective date","Posted UTC","Status","Original","Gross","Reversed","Net",
                "Pending cheque","Scheduled","Released","Encumbered now","Committed now","Reversible now"];
            foreach(var row in data.Rows??[])
                yield return [row.Number,row.Type,row.Customer,row.Year,row.EffectiveDate,(object?)row.PostedUtc??"",row.Status,..Amounts(row.Amounts)];
            foreach(var total in data.Totals??new Dictionary<string,FinancialHistoryAmounts>())
                yield return ["Filtered total",total.Key,"","","","","",..Amounts(total.Value)];
        }

        static object[] Amounts(FinancialHistoryAmounts a)=>[a.Original/100m,a.Gross/100m,a.Reversed/100m,a.Net/100m,
            a.Pending/100m,a.Scheduled/100m,a.Released/100m,a.Encumbered/100m,a.Committed/100m,a.Reversible/100m];
    }
}
