using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using GTS.Billing.Application;

namespace GTS.Billing.Presentation.Wpf;

public partial class CustomerLedgerView
{
    private readonly ObservableCollection<ReceiptPaymentEditor> receiptPayments=[];
    private Guid receiptId=Guid.NewGuid();
    private long receiptVersion;
    private bool existingReceipt;
    private bool receiptIsPosted;
    private decimal receiptReversibleNonCheque;
    internal Func<string>? ReceiptCompanyCaption { get; set; }

    private bool MayEditReceipt=>!receiptIsPosted && access.Allows("CustomerReceipt.View") &&
        access.Allows(existingReceipt?"CustomerReceipt.EditDraft":"CustomerReceipt.CreateDraft");
    private bool MayPostReceipt=>access.Allows("CustomerReceipt.View") &&
        access.Allows("CustomerReceipt.Post") && access.Allows("CustomerReceipt.ViewPosted");

    private void ApplyReceiptEditability()
    {
        ReceiptPayments.IsReadOnly=!MayEditReceipt;
        ReceiptDate.IsEnabled=MayEditReceipt;
        ReceiptReference.IsReadOnly=ReceiptNotes.IsReadOnly=!MayEditReceipt;
        SaveReceiptButton.IsEnabled=MayEditReceipt;
        PostReceiptButton.Visibility=MayPostReceipt?Visibility.Visible:Visibility.Collapsed;
        PostReceiptButton.IsEnabled=existingReceipt && !receiptIsPosted;
        ReverseReceiptButton.Visibility=receiptIsPosted && receiptReversibleNonCheque>0 && MayReceiptReversal("ReversePayment")?
            Visibility.Visible:Visibility.Collapsed;
        ReceiptReversalHistoryButton.Visibility=receiptIsPosted && MayReceiptReversal("ViewReversalHistory")?
            Visibility.Visible:Visibility.Collapsed;
    }

    private void ClearReceiptContext()
    {
        if(ReceiptDraftList is null) return;
        ReceiptDraftList.ItemsSource=null;
        NewReceipt();
    }

    private void NewReceipt()
    {
        receiptId=Guid.NewGuid();
        receiptVersion=0;
        existingReceipt=false;
        receiptIsPosted=false;
        receiptReversibleNonCheque=0;
        ReceiptStatus.Text="Draft · Number assigned on posting";
        receiptPayments.Clear();
        ReceiptDate.SelectedDate=DateTime.Today;
        ReceiptReference.Clear();
        ReceiptNotes.Clear();
        ApplyReceiptEditability();
    }

    private void NewReceiptClicked(object sender,RoutedEventArgs e)=>NewReceipt();

    private void AddReceiptPaymentClicked(object sender,RoutedEventArgs e)
    {
        if(MayEditReceipt && receiptPayments.Count<50)
            receiptPayments.Add(new() {EffectiveDate=(ReceiptDate.SelectedDate??DateTime.Today).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)});
    }

    private void RemoveReceiptPaymentClicked(object sender,RoutedEventArgs e)
    {
        if(MayEditReceipt && ReceiptPayments.SelectedItem is ReceiptPaymentEditor line) receiptPayments.Remove(line);
    }

    private void ReceiptPaymentEditEnding(object sender,DataGridCellEditEndingEventArgs e) =>
        Dispatcher.InvokeAsync(UpdateReceiptTotal,System.Windows.Threading.DispatcherPriority.Background);

    private void UpdateReceiptTotal()
    {
        decimal total=0;
        foreach(var line in receiptPayments)
        {
            if(!decimal.TryParse(line.Amount,NumberStyles.Number,CultureInfo.CurrentCulture,out var amount) ||
                amount is <=0 or >999999999999m || decimal.Round(amount,2)!=amount)
            {ReceiptDraftTotal.Text="Draft total · complete all payment amounts";return;}
            total+=amount;
        }
        ReceiptDraftTotal.Text=$"Draft total · ₹{total:N2}";
    }

    private async void LoadReceiptDraftsClicked(object sender,RoutedEventArgs e)
    {
        if(Request(CustomerLedgerAction.ReceiptDrafts) is not { } request) return;
        if(await ExecuteAsync(request,write:true) is not { } result) return;
        Show(result);
        ReceiptDraftList.ItemsSource=result.ReceiptDrafts;
    }

    private async void OpenReceiptDraftClicked(object sender,RoutedEventArgs e)
    {
        if(Request(CustomerLedgerAction.GetReceiptDraft) is not { } request) return;
        if(ReceiptDraftList.SelectedItem is not ReceiptDraftRow row)
        {Notice.Text="Select a receipt draft to open.";return;}
        var result=await ExecuteAsync(request with {Receipt=new(row.Id,row.Version,row.Date,"","",[])},write:true);
        if(result is null) return;
        Show(result);
        if(result.Receipt is not { } receipt) return;
        DisplayReceipt(receipt,result.PostedReceipt);
    }

    private void DisplayReceipt(ReceiptDraftInput receipt,PostedReceipt? posted)
    {
        receiptId=receipt.Id;
        receiptVersion=receipt.Version;
        existingReceipt=true;
        receiptIsPosted=posted is not null;
        receiptReversibleNonCheque=posted?.ReversibleNonCheque??0;
        ReceiptDate.SelectedDate=receipt.Date.ToDateTime(TimeOnly.MinValue);
        ReceiptReference.Text=receipt.Reference;
        ReceiptNotes.Text=receipt.Notes;
        receiptPayments.Clear();
        foreach(var payment in receipt.Payments) receiptPayments.Add(new()
        {
            Mode=payment.Mode,Amount=payment.Amount.ToString(CultureInfo.CurrentCulture),
            EffectiveDate=payment.EffectiveDate.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
            Reference=payment.Reference,Account=payment.Account,ChequeNumber=payment.ChequeNumber,
            ChequeDate=payment.ChequeDate?.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)??"",Notes=payment.Notes
        });
        ApplyReceiptEditability();
        ShowReceiptStatus(posted);
    }

    private async void SaveReceiptClicked(object sender,RoutedEventArgs e)
    {
        if(!MayEditReceipt || Request(CustomerLedgerAction.SaveReceiptDraft) is not { } request) return;
        if(ReceiptDate.SelectedDate is not DateTime date ||
            !ReceiptPayments.CommitEdit(DataGridEditingUnit.Cell,true) || !ReceiptPayments.CommitEdit(DataGridEditingUnit.Row,true))
        {Notice.Text="Enter the receipt date and complete the current payment edit.";return;}
        var payments=new List<ReceiptDraftPayment>();
        foreach(var line in receiptPayments)
        {
            if(!decimal.TryParse(line.Amount,NumberStyles.Number,CultureInfo.CurrentCulture,out var amount) ||
                !TryReceiptDate(line.EffectiveDate,out var effective))
            {Notice.Text=$"Payment {payments.Count+1}: enter an amount and an effective date (yyyy-MM-dd).";return;}
            DateOnly? chequeDate=null;
            if(!string.IsNullOrWhiteSpace(line.ChequeDate))
            {
                if(!TryReceiptDate(line.ChequeDate,out var parsed))
                {Notice.Text=$"Payment {payments.Count+1}: enter the cheque date as yyyy-MM-dd.";return;}
                chequeDate=parsed;
            }
            payments.Add(new(line.Mode,amount,effective,line.Reference,line.Account,line.ChequeNumber,chequeDate,line.Notes));
        }
        var input=new ReceiptDraftInput(receiptId,receiptVersion,DateOnly.FromDateTime(date),
            ReceiptReference.Text,ReceiptNotes.Text,payments);
        var result=await ExecuteAsync(request with {Receipt=input},write:true);
        if(result is null) return;
        Show(result);
        if(result.Receipt is not { } saved) return;
        receiptVersion=saved.Version;
        existingReceipt=true;
        ApplyReceiptEditability();
    }

    private async void PostReceiptClicked(object sender,RoutedEventArgs e)
    {
        if(!MayPostReceipt || !existingReceipt || receiptIsPosted ||
            Request(CustomerLedgerAction.PostReceipt) is not { } request) return;
        var draft=await ExecuteAsync(request with {Action=CustomerLedgerAction.GetReceiptDraft,
            Receipt=new(receiptId,receiptVersion,default,"","",[])},write:true);
        if(draft?.Receipt is not { } saved)
        {
            if(draft is not null) Show(draft);
            return;
        }
        if(draft.PostedReceipt is { } existing)
        {
            DisplayReceipt(saved,existing);return;
        }
        if(saved.Version!=receiptVersion)
        {Notice.Text="The receipt draft changed. Reopen it before posting.";return;}
        var company=ReceiptCompanyCaption?.Invoke()??request.CompanyId.ToString();
        var paymentBreakdown=string.Join(Environment.NewLine,saved.Payments.GroupBy(x=>x.Mode)
            .Select(x=>$"{x.Key} · {x.Count()} payment(s) · ₹{x.Sum(p=>p.Amount):N2}"));
        var summary=$"Post the saved receipt for {selected?.Label}?\n{company} · FY {(Year.SelectedItem as CustomerLedgerOption)?.Label}" +
            $"\nReceipt date {saved.Date:dd MMM yyyy}\n\n{paymentBreakdown}\n\nTotal ₹{saved.Payments.Sum(x=>x.Amount):N2}" +
            "\n\nAny changes made since the last save are excluded.";
        if(MessageBox.Show(Window.GetWindow(this),summary,"Confirm receipt posting",MessageBoxButton.YesNo,
            MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        var result=await ExecuteAsync(request with {ReceiptPost=new(saved.Id,saved.Version)},write:true);
        if(result is null) return;
        Show(result);
        if(result.PostedReceipt is not { } posted) return;
        DisplayReceipt(saved,posted);
        ReceiptDraftList.ItemsSource=null;
    }

    private void ShowReceiptStatus(PostedReceipt? result)
    {
        ReceiptStatus.Text=result is not { } posted?"Draft · Number assigned on posting":
            $"Posted · {posted.Number}   |   Total ₹{posted.Total:N2}   |   Recognized ₹{posted.Recognized:N2}   |   " +
            $"Pending cheque ₹{posted.PendingCheque:N2}   |   Future-effective ₹{posted.Scheduled:N2}   |   " +
            $"Bounced or cancelled ₹{posted.BouncedOrCancelled:N2}   |   Returned ₹{posted.Returned:N2}   |   " +
            $"Reversed ₹{posted.Reversed:N2}   |   Allocated ₹{posted.Allocated:N2}   |   Unallocated ₹{posted.Unallocated:N2}";
    }

    private static bool TryReceiptDate(string text,out DateOnly date)=>
        DateOnly.TryParseExact(text.Trim(),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out date);

    private sealed class ReceiptPaymentEditor
    {
        public string Mode {get;set;}="Cash";
        public string Amount {get;set;}="";
        public string EffectiveDate {get;set;}="";
        public string Reference {get;set;}="";
        public string Account {get;set;}="";
        public string ChequeNumber {get;set;}="";
        public string ChequeDate {get;set;}="";
        public string Notes {get;set;}="";
    }
}
