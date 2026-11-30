using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using GTS.Billing.Application;
using static GTS.Billing.Application.RefundRequestStatus;

namespace GTS.Billing.Presentation.Wpf;

public partial class CustomerLedgerView
{
    private IReadOnlyList<AdjustmentReversalRow> reversalApprovals=[];

    private bool MayReverseAdjustment(string action)=>access.Allows("CustomerAdjustmentReversal.View") &&
        access.Allows("CustomerAdjustmentReversal."+action);

    private async void RefreshReversalApprovalsClicked(object sender,RoutedEventArgs e)=>await RefreshReversalApprovalsAsync();

    private async Task RefreshReversalApprovalsAsync()
    {
        if(Request(CustomerLedgerAction.AdjustmentReversalList,customerRequired:false) is not {} request) return;
        var result=await ExecuteAsync(request,write:true);
        if(result is null) return;
        Show(result);
        reversalApprovals=result.AdjustmentReversals??[];
        FilterReversalApprovals(this,null);
    }

    private void FilterReversalApprovals(object sender,SelectionChangedEventArgs? e)
    {
        if(ReversalApprovalGrid is null) return;
        var filter=(ReversalApprovalDirection.SelectedItem as ComboBoxItem)?.Tag as string;
        ReversalApprovalGrid.ItemsSource=reversalApprovals.Where(x=>filter is null or "" || x.Direction==filter).ToArray();
    }

    private async void OpenReversalApprovalClicked(object sender,RoutedEventArgs e)
    {
        if(ReversalApprovalGrid.SelectedItem is not AdjustmentReversalRow row ||
            Request(CustomerLedgerAction.AdjustmentReversalDetails,customerRequired:false) is not {} request) return;
        if(await ReviewReversalAsync(request,row,Window.GetWindow(this))) await RefreshReversalApprovalsAsync();
    }

    private void ShowAdjustmentReversals(CustomerLedgerRequest request,AdjustmentDetails detail,Window owner)
    {
        var original=detail.Input;
        request=request with {Action=CustomerLedgerAction.AdjustmentReversalList,OriginalAdjustmentId=original.Id,CustomerId=original.CustomerId};
        var browser=new MeasureEditorDialog("Adjustment reversals",true){Owner=owner,Width=880};
        var summary=browser.Text("Original adjustment",detail.Number,120,true);
        var grid=new DataGrid {IsReadOnly=true,CanUserAddRows=false,AutoGenerateColumns=true,Height=190,
            SelectionMode=DataGridSelectionMode.Single};
        grid.AutoGeneratingColumn+=(_,e)=>e.Cancel=e.PropertyName is nameof(AdjustmentReversalRow.Id) or
            nameof(AdjustmentReversalRow.AdjustmentId) or nameof(AdjustmentReversalRow.CustomerId) or
            nameof(AdjustmentReversalRow.YearId) or nameof(AdjustmentReversalRow.Version) or
            nameof(AdjustmentReversalRow.AmountMinor);
        browser.AddField("Reversal requests",grid,null);
        AdjustmentReversalPosition? position=null;
        var review=browser.ActionButton("View selected reversal");
        review.Click+=async (_,_) =>
        {
            if(grid.SelectedItem is AdjustmentReversalRow row && await ReviewReversalAsync(request,row,browser)) await LoadAsync();
        };
        if(MayReverseAdjustment("Prepare"))
            browser.ActionButton("New reversal draft").Click+=async (_,_) =>
            {
                if(position is not {AvailableMinor:>0}) {browser.ShowMessage("There is no remaining reversible capacity.");return;}
                if(EditReversal(request,original.Id,original.Direction,position,browser,null)) await LoadAsync();
            };
        browser.Loaded+=async (_,_)=>await LoadAsync();
        browser.ShowDialog();

        async Task LoadAsync()
        {
            var result=await ExecuteAsync(request,write:true);
            position=result?.AdjustmentReversalPosition;
            grid.ItemsSource=result?.AdjustmentReversals;
            if(position is null) browser.ShowMessage(result?.Message??"Reversals are unavailable.");
            else summary.Text=$"{detail.Number} · {original.Direction} · "+PositionLabel(position);
        }
    }

    private bool EditReversal(CustomerLedgerRequest request,Guid originalId,string direction,AdjustmentReversalPosition position,
        Window owner,AdjustmentReversalInput? original)
    {
        var dialog=new MeasureEditorDialog("Save reversal draft",false){Owner=owner,Width=820};
        var years=Year.ItemsSource?.OfType<CustomerLedgerOption>().ToArray()??[];
        var year=dialog.Choice("Reversal financial year *",years,years.FirstOrDefault(x=>x.Id==(original?.YearId??request.YearId)),
            nameof(CustomerLedgerOption.Label),locked:original is not null);
        var mode=dialog.Choice("Reversal amount",new[]{"Full remaining capacity","Partial"},"Partial");
        var date=dialog.Date("Effective date *",original?.EffectiveDate??DateOnly.FromDateTime(DateTime.Today));
        var amount=dialog.Text("Amount (₹) *",original is null?"":(original.AmountMinor/100m).ToString("0.00",CultureInfo.CurrentCulture),32);
        var reason=dialog.Text("Reason *",original?.Reason,500);
        var evidence=dialog.Text("Evidence or supporting reference *",original?.Evidence,500);
        var remarks=dialog.Text("Remarks",original?.Remarks,500);
        dialog.Text("Reversal position",PositionLabel(position),300,true);
        var impact=dialog.Text("Financial impact",Preview(),300,true);
        mode.SelectionChanged+=(_,_) =>
        {
            amount.IsReadOnly=(string?)mode.SelectedItem=="Full remaining capacity";
            if(amount.IsReadOnly) amount.Text=(position.AvailableMinor/100m).ToString("0.00",CultureInfo.CurrentCulture);
        };
        amount.TextChanged+=(_,_)=>impact.Text=Preview();
        dialog.Save(async ()=>
        {
            if(year.SelectedItem is not CustomerLedgerOption selectedYear || date.SelectedDate is not DateTime selectedDate ||
                !ParseRefundMinor(amount.Text,out var minor) || minor<=0 || string.IsNullOrWhiteSpace(reason.Text) ||
                string.IsNullOrWhiteSpace(evidence.Text)) return "Enter a financial year, date, positive amount, reason and evidence.";
            var input=new AdjustmentReversalInput(original?.Id??Guid.Empty,original?.Version??0,originalId,selectedYear.Id,
                DateOnly.FromDateTime(selectedDate),minor,reason.Text,evidence.Text,remarks.Text);
            var result=await ExecuteAsync(request with {Action=CustomerLedgerAction.SaveAdjustmentReversal,YearId=selectedYear.Id,
                AdjustmentReversal=input},write:true);
            if(result?.Outcome!=CompanyOutcome.Success) return result?.Message??"The draft could not be saved.";
            Show(result);
            return null;
        },"Save reversal draft",primary:true);
        return dialog.ShowDialog()==true;

        string Preview()=>!ParseRefundMinor(amount.Text,out var minor) || minor<=0 || minor>position.NetMinor
            ?"Enter an amount within the original adjustment’s remaining value."
            :$"Ledger {(direction=="Debit"?"credit":"debit")} ₹{minor/100m:N2} · Expected net adjustment ₹{(position.NetMinor-minor)/100m:N2}"
                +(minor>position.AvailableMinor?" · Exceeds available capacity for submission.":"");
    }

    private async Task<bool> ReviewReversalAsync(CustomerLedgerRequest request,AdjustmentReversalRow row,Window owner)
    {
        request=request with {Action=CustomerLedgerAction.AdjustmentReversalDetails,OriginalId=row.Id,YearId=row.YearId,CustomerId=row.CustomerId};
        var result=await ExecuteAsync(request,write:true);
        if(result?.AdjustmentReversal is not {} detail)
        {
            if(result is not null) Show(result);
            return false;
        }
        row=detail.Row;
        var input=detail.Input;
        var dialog=new MeasureEditorDialog("Adjustment reversal",true){Owner=owner,Width=820};
        dialog.Text("Original adjustment",$"{row.OriginalNumber} · Original ledger {row.Direction}",160,true);
        dialog.Text("Position",PositionLabel(detail.Position),300,true);
        dialog.Text("Request",$"{row.State} · ₹{row.Amount:N2} {(row.Direction=="Debit"?"Cr":"Dr")} · {row.EffectiveDate:dd MMM yyyy}",190,true);
        if(row.InternalReference is not null) dialog.Text("Posted reference",row.InternalReference,120,true);
        dialog.Text("Reason",input.Reason,500,true);
        dialog.Text("Evidence",input.Evidence,500,true);
        dialog.Text("Remarks",input.Remarks,500,true);
        dialog.Text("Approval policy",detail.PolicyStatus,250,true);
        if(MayReverseAdjustment("ViewAudit"))
            dialog.ActionButton("Decision history").Click+=async (_,_) =>
            {
                var history=await ExecuteAsync(request with {Action=CustomerLedgerAction.AdjustmentReversalHistory},write:true);
                if(history?.AdjustmentHistory is not {} rows) {dialog.ShowMessage(history?.Message??"History is unavailable.");return;}
                var timeline=new MeasureEditorDialog("Reversal decision history",true){Owner=dialog,Width=700};
                if(rows.Count==0) timeline.Text("History","No decisions recorded.",80,true);
                foreach(var item in rows) timeline.Text($"{item.Kind} · {item.State}",$"{item.Actor} · {item.PostedUtc:u} · {item.Reason}",600,true);
                timeline.ShowDialog();
            };
        if(row.State=="Draft" && MayReverseAdjustment("Prepare"))
            dialog.ActionButton("Edit draft").Click+=(_,_) =>
            {
                if(EditReversal(request,row.AdjustmentId,row.Direction,detail.Position,dialog,input)) dialog.DialogResult=true;
            };
        if(row.State=="Draft" && MayReverseAdjustment("Submit")) Action("Submit reversal request",CustomerLedgerAction.SubmitAdjustmentReversal);
        if(row.State==Pending && MayReverseAdjustment("Approve"+row.Direction)) Action("Approve reversal",CustomerLedgerAction.ApproveAdjustmentReversal);
        if(row.State==Pending && MayReverseAdjustment("Reject")) Action("Reject reversal",CustomerLedgerAction.RejectAdjustmentReversal,true);
        if(row.State is Pending or Approved or Authorized && MayReverseAdjustment("Cancel"))
            Action("Cancel unposted reversal",CustomerLedgerAction.CancelAdjustmentReversal,true);
        if(row.State is Approved or Authorized)
        {
            if(detail.NeedsReapproval && MayReverseAdjustment("Approve"+row.Direction))
                Action("Record independent approval",CustomerLedgerAction.ReapproveAdjustmentReversal);
            if(!detail.NeedsReapproval && MayReverseAdjustment("Post"+row.Direction))
                Action("Post reversal",CustomerLedgerAction.PostAdjustmentReversal);
        }
        return dialog.ShowDialog()==true;

        void Action(string label,CustomerLedgerAction action,bool requiresReason=false)
        {
            var button=dialog.ActionButton(label);
            var operation=Guid.NewGuid();
            button.Click+=async (_,_) =>
            {
                if(requiresReason)
                {
                    var reasonDialog=new MeasureEditorDialog(label,false){Owner=dialog};
                    var reason=reasonDialog.Text("Decision reason *","",500);
                    reasonDialog.Save(async ()=>string.IsNullOrWhiteSpace(reason.Text)?"Enter a reason.":
                        await SendAsync(action,operation,reason.Text)?null:"The decision could not be recorded.");
                    if(reasonDialog.ShowDialog()==true) dialog.DialogResult=true;
                    return;
                }
                if(MessageBox.Show(dialog,$"{label} for ₹{row.Amount:N2} against {row.OriginalNumber}?",label,
                    MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                button.IsEnabled=false;
                try {if(await SendAsync(action,operation,"")) dialog.DialogResult=true;}
                finally {button.IsEnabled=true;}
            };
        }

        async Task<bool> SendAsync(CustomerLedgerAction action,Guid operation,string reason)
        {
            var outcome=await ExecuteAsync(request with {Action=action,AdjustmentCommand=new(row.Id,row.Version,operation,reason)},write:true);
            if(outcome?.Outcome!=CompanyOutcome.Success)
            {
                dialog.ShowMessage(outcome?.Message??"The reversal operation did not complete.");
                return false;
            }
            Show(outcome);
            if(action==CustomerLedgerAction.PostAdjustmentReversal)
                MessageBox.Show(dialog,outcome.Message,"Reversal posted",MessageBoxButton.OK,MessageBoxImage.Information);
            return true;
        }
    }

    private static string PositionLabel(AdjustmentReversalPosition value)=>
        $"{value.Status} · Original ₹{value.OriginalMinor/100m:N2} · Reversed ₹{value.PostedMinor/100m:N2} · "+
        $"Net ₹{value.NetMinor/100m:N2} · Committed ₹{value.CommittedMinor/100m:N2} · Available ₹{value.AvailableMinor/100m:N2}";
}


