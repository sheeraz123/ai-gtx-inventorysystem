using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using GTS.Billing.Application;

namespace GTS.Billing.Presentation.Wpf;

public partial class CustomerLedgerView
{
    private bool MayReceiptReversal(string permission)=>access.Allows("CustomerReceipt.View") &&
        access.Allows("CustomerReceipt.ViewPosted") && access.Allows("CustomerReceipt.ViewReversals") &&
        access.Allows("CustomerReceipt."+permission);

    private async void ReverseReceiptClicked(object sender,RoutedEventArgs e)
    {
        if(!receiptIsPosted || !MayReceiptReversal("ReversePayment") ||
            Request(CustomerLedgerAction.ReceiptReversalOptions) is not { } request) return;
        var options=await ExecuteAsync(request with {ReceiptReversal=new(receiptId)},write:true);
        if(options?.ReceiptReversal?.Payments is not {Count:>0} payments)
        {
            Notice.Text=options?.Message??"No effective non-cheque amount is available to reverse.";
            return;
        }
        var dialog=new MeasureEditorDialog("Reverse recognized receipt payment",false){Owner=Window.GetWindow(this),Width=750};
        var payment=new ComboBox {ItemsSource=payments,DisplayMemberPath="Label",SelectedIndex=0};
        dialog.AddCard("Recognized payment",payment);
        var full=new CheckBox {Content="Reverse the full remaining amount",Margin=new Thickness(0,5,0,0)};
        dialog.AddCard("Amount selection",full);
        var date=dialog.Date("Effective date *",DateOnly.FromDateTime(DateTime.Today));
        var amount=dialog.Text("Partial amount (₹)","",32);
        full.Checked+=(_,_)=>amount.IsEnabled=false;
        full.Unchecked+=(_,_)=>amount.IsEnabled=true;
        var reason=dialog.Text("Reason *","",500);
        var reference=dialog.Text("Supporting reference *","",120);
        var operation=Guid.NewGuid();
        var committed=false;
        dialog.Save(async ()=>
        {
            if(payment.SelectedItem is not ReceiptReversiblePayment selectedPayment || DateValue(date) is not DateOnly effective)
                return "Select a payment and effective date.";
            decimal reversal=selectedPayment.Remaining;
            if(full.IsChecked!=true && !decimal.TryParse(amount.Text,NumberStyles.Number,CultureInfo.CurrentCulture,out reversal))
                return "Enter the reversal amount.";
            var input=new ReceiptReversalCommand(receiptId,selectedPayment.Id,effective,reversal,reason.Text,reference.Text,operation);
            var preview=await ExecuteAsync(request with {Action=CustomerLedgerAction.PreviewReceiptReversal,ReceiptReversal=input},write:true);
            if(preview?.ReceiptReversal is not { } plan) return preview?.Message??"The reversal preview is unavailable.";
            var previewWindow=new MeasureEditorDialog("Confirm receipt correction",false){Owner=dialog,Width=760};
            previewWindow.Text("Company and customer",$"{ReceiptCompanyCaption?.Invoke()} · {selected?.Label}",250,true);
            previewWindow.Text("Original, previously reversed and remaining",
                $"₹{plan.Original:N2} · ₹{plan.Reversed:N2} · ₹{plan.Original-plan.Reversed:N2}",170,true);
            var release=plan.Releases??[];
            var releaseTotal=release.Sum(x=>x.Amount);
            previewWindow.Text("Correction",$"₹{plan.Amount:N2} · {effective:dd MMM yyyy} · No refund is issued.",140,true);
            previewWindow.Text("Unallocated funds consumed",$"₹{Math.Min(plan.Unallocated,plan.Amount):N2}",100,true);
            previewWindow.Text("Recognized and allocated after correction",
                $"₹{plan.Original-plan.Reversed-plan.Amount:N2} recognized · ₹{plan.Allocated-releaseTotal:N2} allocated",170,true);
            var grid=new DataGrid {ItemsSource=release,AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,Height=170};
            AddAllocationColumn(grid,"Receipt","Receipt");
            AddAllocationColumn(grid,"Invoice","Invoice");
            AddAllocationColumn(grid,"Release (₹)","Amount","N2");
            previewWindow.AddCard("Allocations to release",grid);
            previewWindow.Save(async ()=>
            {
                var posted=await ExecuteAsync(request with {Action=CustomerLedgerAction.PostReceiptReversal,
                    ReceiptReversal=input with {Confirmation=plan.Confirmation}},write:true);
                if(posted?.Outcome!=CompanyOutcome.Success) return posted?.Message??"The reversal did not complete.";
                committed=true;Show(posted);return null;
            },"Post reversal",primary:true);
            previewWindow.ShowDialog();
            return committed?null:"The reversal has not been posted.";
        },"Preview reversal",primary:true);
        dialog.ShowDialog();
        if(!committed) return;
        var current=await ExecuteAsync(request with {Action=CustomerLedgerAction.GetReceiptDraft,
            Receipt=new(receiptId,receiptVersion,default,"","",[])},write:true);
        if(current is {Receipt:{ } saved,PostedReceipt:{ } postedReceipt}) DisplayReceipt(saved,postedReceipt);
    }

    private async void ReceiptReversalHistoryClicked(object sender,RoutedEventArgs e)
    {
        if(!receiptIsPosted || !MayReceiptReversal("ViewReversalHistory") ||
            Request(CustomerLedgerAction.ReceiptReversalHistory) is not { } request) return;
        var result=await ExecuteAsync(request with {ReceiptReversal=new(receiptId)},write:true);
        if(result?.ReceiptReversal?.History is not { } history)
        {if(result is not null) Show(result);return;}
        var dialog=new MeasureEditorDialog("Receipt reversal history",true){Owner=Window.GetWindow(this),Width=980};
        var grid=new DataGrid {ItemsSource=history,AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,Height=300};
        AddAllocationColumn(grid,"Mode","Mode");AddAllocationColumn(grid,"Effective date","Date");
        AddAllocationColumn(grid,"Amount (₹)","Amount","N2");AddAllocationColumn(grid,"Reference","Reference");
        AddAllocationColumn(grid,"Reason","Reason");AddAllocationColumn(grid,"Posted by","Actor");
        AddAllocationColumn(grid,"Posted (UTC)","PostedUtc");
        dialog.AddCard("Receipt payment reversals",grid);
        dialog.ShowDialog();
    }
}
