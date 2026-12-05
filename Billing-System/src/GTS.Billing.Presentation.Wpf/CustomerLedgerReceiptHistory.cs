using System.IO;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using GTS.Billing.Application;
using GTS.Billing.Printing;
using Microsoft.Win32;

namespace GTS.Billing.Presentation.Wpf;

public partial class CustomerLedgerView
{
    private readonly DatePicker historyFrom=new(),historyTo=new(),historyAsOf=new();
    private readonly TextBox historyNumber=new(){MaxLength=120,Width=115},historyReference=new(){MaxLength=120,Width=115};
    private readonly ComboBox historyMode=new(),historyRecognition=new(),historyCheque=new(),historyAllocation=new(),
        historyReversal=new(),historySort=new();
    private readonly CheckBox historyYear=new(){Content="Only selected FY",VerticalAlignment=VerticalAlignment.Center};
    private readonly TextBlock historyTotal=new(){TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.SemiBold},historyPage=new();
    private readonly DataGrid historyReceipts=new(){IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,CanUserSortColumns=false};
    private Button? historyCsv,historyXlsx,historyPrevious,historyNext;
    private ReceiptHistoryFilter? loadedHistoryFilter;
    private int historyPageIndex;

    private bool MayReceiptDocument(string permission)=>access.CanNavigate("customer-ledger") &&
        access.Allows("CustomerReceipt.ViewPosted") && access.Allows("CustomerReceipt.ViewHistory") &&
        access.Allows("CustomerReceipt."+permission);

    private void ApplyReceiptHistoryAccess()
    {
        ReceiptHistoryTab.Visibility=MayReceiptDocument("ViewHistory")?Visibility.Visible:Visibility.Collapsed;
        if(historyCsv is not null) historyCsv.Visibility=MayReceiptDocument("Export")?Visibility.Visible:Visibility.Collapsed;
        if(historyXlsx is not null) historyXlsx.Visibility=MayReceiptDocument("Export")?Visibility.Visible:Visibility.Collapsed;
    }

    private void BuildReceiptHistory()
    {
        historyAsOf.SelectedDate=DateTime.Today;
        var layout=new DockPanel{Margin=new Thickness(10)};
        var header=new StackPanel();
        DockPanel.SetDock(header,Dock.Top);
        layout.Children.Add(header);
        var filterBar=new WrapPanel();
        header.Children.Add(new TextBlock{Text="Posted receipt history",FontSize=18,FontWeight=FontWeights.SemiBold});
        header.Children.Add(new TextBlock{Text="Payment mode and reference filters select matching receipts. Totals include every line on those receipts.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,3)});
        header.Children.Add(filterBar);
        void Field(string label,Control control)
        {
            var group=new StackPanel{Margin=new Thickness(0,0,7,5)};
            group.Children.Add(new Label{Content=label,Target=control});
            group.Children.Add(control);
            filterBar.Children.Add(group);
        }
        void Choice(string label,ComboBox control,params string[] items)
        {
            control.ItemsSource=items;control.SelectedIndex=0;Field(label,control);
        }
        Field("Receipt from",historyFrom);Field("Receipt to",historyTo);Field("Financial as of",historyAsOf);
        Field("Receipt number",historyNumber);Field("Instrument / reference",historyReference);
        Choice("Payment mode",historyMode,"All","Cash","Bank Transfer","UPI","Cheque","Card");
        Choice("Recognition",historyRecognition,"All","Recognized","Pending","Scheduled","Unrecognized");
        Choice("Cheque status",historyCheque,"All","Pending","Cleared","Bounced","Cancelled","Returned");
        Choice("Allocation",historyAllocation,"All","Allocated","Unallocated");
        Choice("Reversals",historyReversal,"All","Reversed","Returned","None");
        Choice("Sort",historySort,"Newest","Oldest","Number");
        filterBar.Children.Add(historyYear);
        var buttons=new WrapPanel{Margin=new Thickness(0,6,0,5)};
        header.Children.Add(buttons);
        Button Button(string label,Func<Task> action)
        {
            var button=new Button{Content=label,Margin=new Thickness(0,0,6,0),Padding=new Thickness(8,4,8,4)};
            button.Click+=async (_,_)=>await action();
            buttons.Children.Add(button);
            return button;
        }
        Button("Search",()=>SearchReceiptHistoryAsync(0,true));
        Button("View receipt",OpenHistoryReceiptAsync);
        historyCsv=Button("Export CSV",()=>ExportHistoryAsync(false));
        historyXlsx=Button("Export XLSX",()=>ExportHistoryAsync(true));
        historyPrevious=Button("Previous",()=>SearchReceiptHistoryAsync(historyPageIndex-1,false));
        historyNext=Button("Next",()=>SearchReceiptHistoryAsync(historyPageIndex+1,false));
        buttons.Children.Add(historyPage);
        header.Children.Add(new Border{Style=(Style)FindResource("LedgerSummaryCard"),Child=historyTotal});
        foreach(var (title,property) in new[]{("Receipt","Number"),("Date","Date"),("Customer","Customer"),("FY","Year"),
            ("Original (₹)","Total"),("Gross recognized (₹)","GrossRecognized"),("Net recognized (₹)","NetRecognized"),
            ("Pending (₹)","Pending"),("Allocated (₹)","Allocated"),("Advance (₹)","Advance")})
            AddAllocationColumn(historyReceipts,title,property,title.Contains('₹')?"N2":null);
        historyReceipts.MouseDoubleClick+=async (_,e)=>
        {
            if(e.OriginalSource is DependencyObject origin &&
                ItemsControl.ContainerFromElement(historyReceipts,origin) is DataGridRow) await OpenHistoryReceiptAsync();
        };
        layout.Children.Add(historyReceipts);
        ReceiptHistoryContent.Content=layout;
        ClearReceiptHistory();
    }

    private void ClearReceiptHistory()
    {
        historyReceipts.ItemsSource=null;
        loadedHistoryFilter=null;
        historyPageIndex=0;
        historyPage.Text="";
        historyTotal.Text="Search to view posted receipt activity.";
        if(historyPrevious is not null) historyPrevious.IsEnabled=false;
        if(historyNext is not null) historyNext.IsEnabled=false;
    }

    private ReceiptHistoryFilter? HistoryFilter(int page)
    {
        if(DateValue(historyAsOf) is not DateOnly date ||
            historyYear.IsChecked==true && Year.SelectedItem is not CustomerLedgerOption)
        {Notice.Text="Choose an as-of date and, if filtering by year, select a financial year.";return null;}
        static string Choice(ComboBox box)=>box.SelectedItem is string s && s!="All"?s:"";
        var (from,to)=LedgerDateRange(DateValue(historyFrom),DateValue(historyTo),date);
        return new(date,from,to,
            historyYear.IsChecked==true?(Year.SelectedItem as CustomerLedgerOption)?.Id:null,historyNumber.Text,
            Choice(historyMode),historyReference.Text,Choice(historyRecognition),Choice(historyCheque),
            Choice(historyAllocation),Choice(historyReversal),Choice(historySort),page);
    }

    private async Task SearchReceiptHistoryAsync(int page,bool capture)
    {
        if(busy || page<0 || access.CurrentCompanyId is not Guid company) return;
        var filter=capture?HistoryFilter(page):loadedHistoryFilter is { } existing?existing with {Page=page}:null;
        if(filter is null) return;
        var result=await ExecuteAsync(new(company,CustomerLedgerAction.ReceiptHistory,CustomerId:selected?.Id,ReceiptHistory:filter),write:true);
        if(result is null) return;
        Show(result);
        if(result.ReceiptHistory is not { } history) return;
        loadedHistoryFilter=filter;
        historyPageIndex=page;
        historyReceipts.ItemsSource=history.Rows;
        historyPrevious!.IsEnabled=page>0;
        historyNext!.IsEnabled=(page+1)*50<history.Count;
        historyPage.Text=history.Count==0?"No receipts match.":$"Page {page+1} of {(history.Count+49)/50} · {history.Count} receipts";
        var p=history.Totals!;
        historyTotal.Text=$"As of {filter.AsOf:dd MMM yyyy} · Original ₹{p.Total:N2} · Gross recognized ₹{p.Recognized+p.Reversed+p.Returned:N2} · " +
            $"Net recognized ₹{p.Recognized:N2} · Pending ₹{p.PendingCheque:N2} · Future-effective ₹{p.Scheduled:N2}\n" +
            $"Bounced/cancelled ₹{p.BouncedOrCancelled:N2} · Returned ₹{p.Returned:N2} · Reversed ₹{p.Reversed:N2} · " +
            $"Allocated ₹{p.Allocated:N2} · Unallocated as of date ₹{p.Unallocated:N2}" +
            (p.OperationalAdvance is decimal available?$" · Available now ₹{available:N2}":"");
    }

    private async Task OpenHistoryReceiptAsync()
    {
        if(busy || historyReceipts.SelectedItem is not ReceiptHistoryRow row ||
            loadedHistoryFilter is not { } filter || access.CurrentCompanyId is not Guid company) return;
        var request=new CustomerLedgerRequest(company,CustomerLedgerAction.ReceiptDetails,PostedReceiptId:row.Id,ReceiptHistory:filter);
        var result=await ExecuteAsync(request,write:true);
        if(result?.ReceiptHistory?.Detail is not { } detail)
        {if(result is not null) Show(result);return;}
        var dialog=new MeasureEditorDialog($"Receipt {row.Number}",true){Owner=Window.GetWindow(this),Width=1030};
        dialog.Text("Receipt",$"{detail.Company} · {row.Customer} · {row.Number} · FY {row.Year}",300,true);
        var a=detail.Header.Amounts;
        dialog.Text("Financial summary",$"Original ₹{a.Total:N2} · Recognized ₹{a.Recognized:N2} · Pending ₹{a.PendingCheque:N2} · Unallocated ₹{a.Unallocated:N2}" +
            (a.OperationalAdvance is decimal available?$" · Available now ₹{available:N2}":""),240,true);
        var payments=new DataGrid{ItemsSource=detail.Payments,AutoGenerateColumns=false,CanUserAddRows=false,IsReadOnly=true,Height=145};
        foreach(var (name,key) in new[]{("Mode","Mode"),("Amount","Amount"),("Effective","EffectiveDate"),("Reference","Reference"),("Cheque","ChequeNumber")})
            AddAllocationColumn(payments,name,key);
        dialog.AddCard("Payment breakdown",payments);
        var events=new DataGrid{ItemsSource=detail.Timeline,AutoGenerateColumns=false,CanUserAddRows=false,IsReadOnly=true,Height=220};
        foreach(var (name,key) in new[]{("Event","Event"),("Effective","Date"),("Amount","Amount"),("Reference","Reference")})
            AddAllocationColumn(events,name,key);
        if(MayReceiptDocument("ViewAudit"))
            foreach(var (name,key) in new[]{("Posted UTC","PostedUtc"),("Actor","Actor"),("Reason","Reason")})
                AddAllocationColumn(events,name,key);
        dialog.AddCard("Effective-date timeline",events);
        var actions=new WrapPanel();
        void Button(string label,Func<Task> run)
        {
            var button=new Button{Content=label,Margin=new Thickness(0,0,6,0),Padding=new Thickness(8,4,8,4)};
            button.Click+=async (_,_)=>await run();actions.Children.Add(button);
        }
        var copy=new CheckBox{Content="Current-status copy",Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center};
        actions.Children.Add(copy);
        Button("Preview",()=>
        {
            var window=new Window{Title=$"Receipt preview — {row.Number}",Owner=dialog,Width=850,Height=700,
                Content=new FlowDocumentScrollViewer{Document=ReceiptDocumentRenderer.Render(detail,copy.IsChecked==true)}};
            window.ShowDialog();
            return Task.CompletedTask;
        });
        if(MayReceiptDocument("Print")) Button("Print",()=>PrintHistoryReceiptAsync(request,dialog,copy.IsChecked==true,false));
        if(MayReceiptDocument("Export")) Button("Save PDF",()=>PrintHistoryReceiptAsync(request,dialog,copy.IsChecked==true,true));
        if(MayReceiptDocument("Share"))
        {
            Button("Prepare email",()=>PrepareHistoryShareAsync(request,dialog,row,"email",copy.IsChecked==true));
            Button("Prepare WhatsApp",()=>PrepareHistoryShareAsync(request,dialog,row,"WhatsApp",copy.IsChecked==true));
        }
        dialog.AddCard("Receipt document",actions);
        dialog.ShowDialog();
    }

    private async Task PrintHistoryReceiptAsync(CustomerLedgerRequest request,Window owner,bool currentStatus,bool pdf)
    {
        if(busy) return;
        try
        {
            var dialog=new PrintDialog {PrintTicket=new PrintTicket{PageMediaSize=new PageMediaSize(PageMediaSizeName.ISOA4),
                PageOrientation=PageOrientation.Portrait}};
            if(dialog.ShowDialog()!=true) return;
            if(pdf && dialog.PrintQueue?.Name.Contains("PDF",StringComparison.OrdinalIgnoreCase)!=true)
            {MessageBox.Show(owner,"Select Microsoft Print to PDF or another PDF queue to choose a save location.");return;}
            var result=await ExecuteAsync(request with {Action=pdf?CustomerLedgerAction.ExportReceiptPdf:CustomerLedgerAction.PrintReceipt},write:true);
            if(result?.ReceiptHistory?.Detail is not { } receipt)
            {MessageBox.Show(owner,result?.Message??"Receipt document unavailable.");return;}
            var source=(IDocumentPaginatorSource)ReceiptDocumentRenderer.Render(receipt,currentStatus);
            dialog.PrintDocument(source.DocumentPaginator,$"Customer receipt {receipt.Header.Number}");
            MessageBox.Show(owner,pdf?"Receipt submitted to the PDF queue. Check the location selected in the printer’s save dialog.":
                "Receipt submitted to the print queue.");
        }
        catch(Exception error) when(error is PrintSystemException or IOException or InvalidOperationException or NotSupportedException)
        {MessageBox.Show(owner,"Windows could not prepare the receipt document. Check the printer and try again.");}
    }

    private async Task PrepareHistoryShareAsync(CustomerLedgerRequest request,Window owner,ReceiptHistoryRow row,string channel,bool currentStatus)
    {
        var dialog=new MeasureEditorDialog($"Prepare {channel} message",false){Owner=owner,Width=690};
        var recipient=dialog.Text("Verify and enter the intended recipient *","",160);
        var message=$"Hello, please find Customer Payment Receipt {row.Number} dated {row.Date:dd MMM yyyy} attached.";
        dialog.Text("Message to copy",message,300,true);
        dialog.Text("Manual sharing",$"Save the {(currentStatus?"current-status":"original")} PDF separately, then attach and send it yourself.",180,true);
        dialog.Save(async ()=>
        {
            if(string.IsNullOrWhiteSpace(recipient.Text)) return "Confirm the intended recipient.";
            if(MessageBox.Show(dialog,$"Prepare the {channel} message for {recipient.Text.Trim()} and receipt {row.Number}?",
                "Confirm recipient and receipt",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return "Message not prepared.";
            var authorized=await ExecuteAsync(request with {Action=CustomerLedgerAction.PrepareReceiptShare},write:true);
            if(authorized?.Outcome!=CompanyOutcome.Success) return authorized?.Message??"Receipt sharing unavailable.";
            try {Clipboard.SetText(message);}
            catch(System.Runtime.InteropServices.ExternalException){return "The clipboard is busy. Copy the message manually.";}
            MessageBox.Show(dialog,"Message copied. Attach the PDF and send it from your own app.");
            return null;
        },"Copy message",primary:true);
        dialog.ShowDialog();
    }

    private async Task ExportHistoryAsync(bool xlsx)
    {
        if(busy || access.CurrentCompanyId is not Guid company || loadedHistoryFilter is not { } filter)
        {Notice.Text="Search receipt history before exporting.";return;}
        var dialog=new SaveFileDialog{FileName="customer-receipts",Filter=xlsx?"Excel workbook|*.xlsx":"CSV file|*.csv"};
        if(dialog.ShowDialog(Window.GetWindow(this))!=true) return;
        var result=await ExecuteAsync(new(company,CustomerLedgerAction.ExportReceiptHistory,CustomerId:selected?.Id,
            ReceiptHistory:filter with {Page=0}),write:true);
        if(result?.ReceiptHistory is not {Rows:{ } rows,Totals:{ } totals})
        {if(result is not null) Show(result);return;}
        try
        {
            await Task.Run(()=>ReceiptHistoryExport.Write(dialog.FileName,filter.AsOf,rows,totals,xlsx));
            Notice.Text="Success — Receipt history exported.";
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {Notice.Text="Error — Could not save the export. Choose a writable file location."; }
    }
}
