using System.Windows;
using System.Windows.Controls;
using GTS.Billing.Application;

namespace GTS.Billing.Presentation.Wpf;

public partial class CustomerLedgerView
{
    private bool MayCheque(string permission)=>access.CanNavigate("customer-ledger") && access.Allows("CustomerCheque."+permission);

    private void UpdateChequeActions()
    {
        if(ChequeGrid is null || ChequeHistoryButton is null) return;
        var row=ChequeGrid.SelectedItem as ChequeRow;
        var pending=row?.Status=="Pending";
        ClearChequeButton.Visibility=pending && MayCheque("Clear")?Visibility.Visible:Visibility.Collapsed;
        BounceChequeButton.Visibility=pending && MayCheque("Bounce")?Visibility.Visible:Visibility.Collapsed;
        CancelChequeButton.Visibility=pending && MayCheque("CancelPending")?Visibility.Visible:Visibility.Collapsed;
        ReturnChequeButton.Visibility=row?.Status=="Cleared" && MayCheque("Return")?Visibility.Visible:Visibility.Collapsed;
        ChequeHistoryButton.Visibility=row is not null && MayCheque("ViewHistory")?Visibility.Visible:Visibility.Collapsed;
        ChequeDetails.Text=row is null?"Select a cheque.":
            $"{row.Customer}\nReceipt {row.Receipt}\nCheque {row.Number}\n{row.Bank}\n{row.Date:dd MMM yyyy}\n" +
            $"₹{row.Amount:N2}\n{row.Status}"+(row.StatusDate is DateOnly date?$" · {date:dd MMM yyyy}":"");
    }

    private void ChequeSelectionChanged(object sender,SelectionChangedEventArgs e)=>UpdateChequeActions();
    private async void RefreshChequesClicked(object sender,RoutedEventArgs e)=>await RefreshChequesAsync();

    private async Task RefreshChequesAsync()
    {
        if(busy || !MayCheque("View") || access.CurrentCompanyId is not Guid company) return;
        var status=(ChequeStatus.SelectedItem as ComboBoxItem)?.Content as string;
        var filter=new ChequeFilter(DateValue(ChequeFrom),DateValue(ChequeTo),status=="All"?"":status??"",
            ChequeReceiptFilter.Text,ChequeNumberFilter.Text,ChequeBankFilter.Text);
        var result=await ExecuteAsync(new(company,CustomerLedgerAction.Cheques,CustomerId:selected?.Id,Cheques:filter),write:true);
        if(result is null) return;
        Show(result);
        ChequeGrid.ItemsSource=result.Cheques;
        UpdateChequeActions();
    }

    private async void ChequeHistoryClicked(object sender,RoutedEventArgs e)
    {
        if(!MayCheque("ViewHistory") || access.CurrentCompanyId is not Guid company ||
            ChequeGrid.SelectedItem is not ChequeRow row) return;
        var result=await ExecuteAsync(new(company,CustomerLedgerAction.ChequeHistory,ChequePaymentId:row.PaymentId),write:true);
        if(result?.ChequeHistory is not { } history)
        {
            if(result is not null) Show(result);
            return;
        }
        var dialog=new MeasureEditorDialog($"Cheque {row.Number} — event history",true){Owner=Window.GetWindow(this),Width=660};
        if(history.Count==0) dialog.Text("Status","Pending. No events recorded.",120,true);
        foreach(var entry in history)
        {
            dialog.Text("Event",$"{entry.Kind} · {entry.EffectiveDate:dd MMM yyyy} · {entry.Actor} · {entry.PostedUtc:u}",220,true);
            dialog.Text("Bank reference",entry.BankReference,120,true);
            dialog.Text("Reason",entry.Reason,500,true);
        }
        dialog.ShowDialog();
    }

    private async void ChequeActionClicked(object sender,RoutedEventArgs e)
    {
        if(sender is not Button {Tag:string kind} || ChequeGrid.SelectedItem is not ChequeRow row ||
            access.CurrentCompanyId is not Guid company || busy) return;
        var dialog=new MeasureEditorDialog($"Record cheque event — {kind}",false){Owner=Window.GetWindow(this),Width=650};
        var date=dialog.Date("Effective date *",DateOnly.FromDateTime(DateTime.Today));
        var bank=dialog.Text(kind=="Cleared"?"Bank reference *":"Bank reference","",120);
        var reason=dialog.Text(kind=="Cleared"?"Reason":"Reason *","",500);
        var id=Guid.NewGuid();
        var committed=false;
        dialog.Save(async ()=>
        {
            if(DateValue(date) is not DateOnly effective) return "Select an effective date.";
            if(kind=="Cleared"?string.IsNullOrWhiteSpace(bank.Text):string.IsNullOrWhiteSpace(reason.Text))
                return kind=="Cleared"?"Enter a bank clearance reference.":"Enter the reason.";
            var command=new ChequeCommand(id,row.PaymentId,kind,effective,bank.Text,reason.Text);
            var impact=kind switch {"Cleared"=>"Post a customer ledger credit","Returned"=>"Reverse the clearance with a customer ledger debit",_=>"Record the event with no ledger posting"};
            if(kind=="Returned")
            {
                var preview=await ExecuteAsync(new(company,CustomerLedgerAction.PreviewChequeReturn,Cheque:command),write:true);
                if(preview?.Allocation is not { } release) return preview?.Message??"The release preview is unavailable.";
                command=command with {AllocationConfirmation=release.Confirmation};
                if(release.Lines is {Count:>0} affected)
                {
                    var grouped=affected.GroupBy(x=>x.Invoice).Select(x=>$"{x.Key} · ₹{x.Sum(a=>a.Amount):N2}");
                    impact+=". Release allocations for:\n"+string.Join("\n",grouped);
                }
            }
            var companyName=ReceiptCompanyCaption?.Invoke()??company.ToString();
            var summary=$"{companyName}\n{row.Customer} · Receipt {row.Receipt}\nCheque {row.Number} · {row.Bank}\n" +
                $"₹{row.Amount:N2} · {effective:dd MMM yyyy}\n\n{impact}. Continue?";
            if(MessageBox.Show(dialog,summary,"Confirm cheque event",MessageBoxButton.YesNo,MessageBoxImage.Warning,
               MessageBoxResult.No)!=MessageBoxResult.Yes) return "No changes applied.";
            var result=await ExecuteAsync(new(company,CustomerLedgerAction.RecordChequeEvent,
                Cheque:command),write:true);
            if(result?.Outcome!=CompanyOutcome.Success) return result?.Message??"The cheque event did not complete.";
            committed=true;
            Show(result);
            return null;
        },"Record event",primary:true);
        dialog.ShowDialog();
        if(committed) await RefreshChequesAsync();
    }

    private static DateOnly? DateValue(DatePicker picker)=>
        picker.SelectedDate is DateTime date?DateOnly.FromDateTime(date):null;
}
