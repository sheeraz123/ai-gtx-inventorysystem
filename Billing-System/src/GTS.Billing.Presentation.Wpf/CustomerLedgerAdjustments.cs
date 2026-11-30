using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using GTS.Billing.Application;
using static GTS.Billing.Application.RefundRequestStatus;

namespace GTS.Billing.Presentation.Wpf;

public partial class CustomerLedgerView
{
    private AdjustmentRow[] adjustmentApprovals=[];
    private bool MayAdjust(string action)=>access.CanNavigate("customer-ledger") &&
        access.Allows("CustomerAdjustment.View") && access.Allows("CustomerAdjustment."+action);

    private void InitializeAdjustments()
    {
        foreach(var grid in new[]{AdjustmentsGrid,AdjustmentApprovalGrid})
        {
            (string Label,string Property,string? Format)[] columns=
            [
                ("Customer",nameof(AdjustmentRow.Customer),null),("Direction",nameof(AdjustmentRow.Direction),null),
                ("Effective date",nameof(AdjustmentRow.EffectiveDate),"dd MMM yyyy"),("Amount (₹)",nameof(AdjustmentRow.Amount),"N2"),
                ("Status",nameof(AdjustmentRow.State),null),("Official number",nameof(AdjustmentRow.Number),null),
                ("Frozen policy",nameof(AdjustmentRow.FrozenPolicy),null),("Request ID",nameof(AdjustmentRow.Id),null)
            ];
            foreach(var (label,property,format) in columns)
                grid.Columns.Add(new DataGridTextColumn {Header=label,Binding=new Binding(property){StringFormat=format}});
        }
        AdjustmentApprovalDirection.ItemsSource=new[]{"All","Debit","Credit"};
        AdjustmentApprovalDirection.SelectedIndex=0;
        AdjustmentApprovalStatus.ItemsSource=new[]{"All",Pending,Authorized,Approved,Rejected,Cancelled,"Posted"};
        AdjustmentApprovalStatus.SelectedItem=Pending;
    }

    private void ApplyAdjustmentAccess()
    {
        AdjustmentTab.Visibility=MayAdjust("View")?Visibility.Visible:Visibility.Collapsed;
        AdjustmentApprovalRequestsTab.Visibility=MayAdjust("ViewApprovals")?Visibility.Visible:Visibility.Collapsed;
        AdjustmentReversalApprovalTab.Visibility=MayReverseAdjustment("ViewApprovals")?Visibility.Visible:Visibility.Collapsed;
        NewAdjustment.Visibility=MayAdjust("ManageDebit") || MayAdjust("ManageCredit")?Visibility.Visible:Visibility.Collapsed;
        RefundApprovalsTab.Visibility=CanRefund("View") || MayAdjust("ViewApprovals") || MayReverseAdjustment("ViewApprovals")?Visibility.Visible:Visibility.Collapsed;
        if(ApprovalRequestTypes.SelectedItem is not TabItem {Visibility:Visibility.Visible})
            ApprovalRequestTypes.SelectedItem=ApprovalRequestTypes.Items.OfType<TabItem>().FirstOrDefault(x=>x.Visibility==Visibility.Visible);
    }

    private void ClearAdjustments()
    {
        adjustmentApprovals=[];
        AdjustmentsGrid.ItemsSource=null;
        AdjustmentApprovalGrid.ItemsSource=null;
        ReversalApprovalGrid.ItemsSource=null;
    }

    private async void RefreshAdjustmentsClicked(object sender,RoutedEventArgs e)=>await RefreshAdjustmentsAsync(false);
    private async void RefreshAdjustmentApprovalsClicked(object sender,RoutedEventArgs e)=>await RefreshAdjustmentsAsync(true);
    private void AdjustmentApprovalFilterChanged(object sender,SelectionChangedEventArgs e)=>FilterAdjustmentApprovals();

    private void FilterAdjustmentApprovals()
    {
        if(AdjustmentApprovalGrid is null) return;
        var direction=AdjustmentApprovalDirection?.SelectedItem as string;
        var status=AdjustmentApprovalStatus?.SelectedItem as string;
        AdjustmentApprovalGrid.ItemsSource=adjustmentApprovals.Where(x=>(direction is "All" or null || x.Direction==direction) &&
            (status is "All" or null || x.State==status)).ToArray();
    }

    private async Task RefreshAdjustmentsAsync(bool approvals)
    {
        if(Request(approvals?CustomerLedgerAction.AdjustmentApprovals:CustomerLedgerAction.Adjustments,customerRequired:false) is not {} request) return;
        var result=await ExecuteAsync(request,write:true);
        if(result is null) return;
        Show(result);
        if(result.Adjustments is not {} rows) return;
        if(approvals) {adjustmentApprovals=rows.ToArray();FilterAdjustmentApprovals();}
        else AdjustmentsGrid.ItemsSource=rows;
        if(rows.Count==0) Notice.Text="No adjustments in the selected financial year and customer scope.";
    }

    private async void NewAdjustmentClicked(object sender,RoutedEventArgs e)
    {
        if(Request(CustomerLedgerAction.SaveAdjustment) is not {} request) return;
        if(EditAdjustment(request,null)) await RefreshAdjustmentsAsync(false);
    }

    private async void OpenAdjustmentClicked(object sender,RoutedEventArgs e)
    {
        if(AdjustmentsGrid.SelectedItem is AdjustmentRow row) await ReviewAdjustmentAsync(row,false);
    }

    private async void OpenAdjustmentApprovalClicked(object sender,RoutedEventArgs e)
    {
        if(AdjustmentApprovalGrid.SelectedItem is AdjustmentRow row) await ReviewAdjustmentAsync(row,true);
    }

    private async Task ReviewAdjustmentAsync(AdjustmentRow row,bool approvals)
    {
        if(Request(CustomerLedgerAction.AdjustmentDetails,customerRequired:false) is not {} request) return;
        request=request with {CustomerId=row.CustomerId==request.CustomerId || request.CustomerId is null?row.CustomerId:request.CustomerId,
            OriginalId=row.Id};
        var result=await ExecuteAsync(request,write:true);
        if(result is null) return;
        Show(result);
        if(result.Adjustment is not {} detail) return;
        var changed=detail.State=="Draft" && MayAdjust("Manage"+detail.Input.Direction)
            ?EditAdjustment(request,detail):ViewAdjustment(request,detail);
        if(changed) await RefreshAdjustmentsAsync(approvals);
    }

    private bool EditAdjustment(CustomerLedgerRequest request,AdjustmentDetails? detail)
    {
        var original=detail?.Input;
        var dialog=new MeasureEditorDialog(original is null?"New customer adjustment":"Edit customer adjustment",false)
        {Owner=Window.GetWindow(this),Width=820};
        if(detail?.LegacyHistoryIncomplete==true)
            dialog.Text("Customer balances","Authoritative balances are unavailable because legacy history is incomplete.",250,true);
        var directions=new[]{"Debit","Credit"}.Where(x=>MayAdjust("Manage"+x)).ToArray();
        var direction=dialog.Choice("Direction *",directions,original?.Direction??directions.FirstOrDefault(),locked:original is not null);
        var date=dialog.Date("Effective date *",original?.EffectiveDate??DateOnly.FromDateTime(DateTime.Today));
        var amount=dialog.Text("Amount (₹) *",original is null?"":(original.AmountMinor/100m).ToString("0.00",CultureInfo.CurrentCulture),28);
        var category=dialog.Choice("Non-tax category *",AdjustmentCategories.For((string?)direction.SelectedItem??""),
            original?.Category);
        direction.SelectionChanged+=(_,_)=>category.ItemsSource=AdjustmentCategories.For((string?)direction.SelectedItem??"");
        var reason=dialog.Text("Reason *",original?.Reason,500);
        var confirmation=new CheckBox {IsChecked=original?.NonGstConfirmed??false,
            Content="I confirm this internal adjustment is non-GST and requires no statutory invoice correction."};
        dialog.AddField("Operator confirmation *",confirmation,null);
        var external=dialog.Text("External reference",original?.ExternalReference,120);
        var remarks=dialog.Text("Remarks",original?.Remarks,500);
        var impact=dialog.Text("Financial impact preview","",240,true);
        void UpdateImpact()=>
            impact.Text=(direction.SelectedItem as string)=="Debit"
                ?$"Increase receivable by ₹{amount.Text}. This is the adjustment impact only."
                :$"Decrease receivable by ₹{amount.Text}. This is the adjustment impact only.";
        direction.SelectionChanged+=(_,_)=>UpdateImpact();
        amount.TextChanged+=(_,_)=>UpdateImpact();
        UpdateImpact();
        var referenceSearch=dialog.Text("Optional informational invoice lookup","",80);
        var priorInvoice=original?.InvoiceId is Guid old?[new CustomerLedgerOption(old,detail?.InvoiceNumber??old.ToString())]:Array.Empty<CustomerLedgerOption>();
        var invoice=dialog.Choice("Related invoice (informational only)",priorInvoice,priorInvoice.FirstOrDefault(),nameof(CustomerLedgerOption.Label));
        var find=dialog.ActionButton("Find finalized invoice");
        find.Click+=async (_,_) =>
        {
            if(referenceSearch.Text.Trim().Length<3){dialog.ShowMessage("Enter at least three invoice-number characters.");return;}
            find.IsEnabled=false;
            try
            {
                var lookup=await ExecuteAsync(request with {Action=CustomerLedgerAction.AdjustmentInvoices,Search=referenceSearch.Text},write:true);
                if(lookup?.Options is not {} options)
                {dialog.ShowMessage(lookup?.Message??"The invoice search could not complete.");return;}
                invoice.ItemsSource=options;
                if(options.Count==1) invoice.SelectedIndex=0;
                if(options.Count==0) dialog.ShowMessage("No eligible finalized and reconciled invoice matched.");
            }
            finally {find.IsEnabled=true;}
        };
        dialog.ActionButton("Clear invoice reference").Click+=(_,_)=>invoice.SelectedItem=null;
        dialog.Save(async ()=>
        {
            if(direction.SelectedItem is not string kind || category.SelectedItem is not string group ||
                date.SelectedDate is not DateTime effective || !ParseRefundMinor(amount.Text,out var minor) || minor<=0 ||
                confirmation.IsChecked!=true || string.IsNullOrWhiteSpace(reason.Text))
                return "Choose a category and date, enter a positive amount and reason, and confirm the non-GST treatment.";
            var input=new AdjustmentInput(original?.Id??Guid.Empty,original?.Version??0,request.CustomerId!.Value,request.YearId!.Value,
                kind,DateOnly.FromDateTime(effective),minor,group,reason.Text,confirmation.IsChecked==true,external.Text,
                (invoice.SelectedItem as CustomerLedgerOption)?.Id,remarks.Text);
            var result=await ExecuteAsync(request with {Action=CustomerLedgerAction.SaveAdjustment,Adjustment=input},write:true);
            if(result?.Outcome!=CompanyOutcome.Success) return result?.Message??"The adjustment could not be saved.";
            Show(result);
            return null;
        },"Save draft",primary:true);
        if(original is not null && MayAdjust("Submit"))
            dialog.ActionButton("Submit previously saved draft").Click+=async (_,_) =>
            {
                if(MessageBox.Show(dialog,"Submit the saved values for this adjustment? Save any changes first.",
                    "Submit adjustment",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                if(await SendAdjustmentAsync(request,original,CustomerLedgerAction.SubmitAdjustment,Guid.NewGuid(),"",dialog))
                    dialog.DialogResult=true;
            };
        return dialog.ShowDialog()==true;
    }

    private bool ViewAdjustment(CustomerLedgerRequest request,AdjustmentDetails detail)
    {
        var input=detail.Input;
        var dialog=new MeasureEditorDialog("Customer adjustment",true){Owner=Window.GetWindow(this),Width=820};
        dialog.Text("Request",input.Id.ToString(),42,true);
        dialog.Text("Status",detail.State,100,true);
        if(detail.Number is not null) dialog.Text("Official number",detail.Number,24,true);
        dialog.Text("Known financial impact",$"{input.Direction} · ₹{input.AmountMinor/100m:N2} on {input.EffectiveDate:dd MMM yyyy}",160,true);
        if(detail.LegacyHistoryIncomplete)
            dialog.Text("Customer balances","Authoritative opening, running and closing balances are unavailable because legacy history is incomplete.",250,true);
        dialog.Text("Category",input.Category,180,true);
        dialog.Text("Reason",input.Reason,500,true);
        dialog.Text("Non-GST confirmation",input.NonGstConfirmed?"Confirmed by operator":"Missing",180,true);
        dialog.Text("Informational invoice",detail.InvoiceNumber,100,true);
        dialog.Text("Reference",input.ExternalReference,120,true);
        dialog.Text("Remarks",input.Remarks,500,true);
        dialog.Text("Approval policy",detail.PolicyStatus,320,true);
        if(detail.PostedBy is not null) dialog.Text("Posting audit",$"{detail.PostedBy} · {detail.PostedUtc:u}",150,true);
        if(MayAdjust("ViewAudit"))
            dialog.ActionButton("Decision history").Click+=async (_,_) =>
            {
                var result=await ExecuteAsync(request with {Action=CustomerLedgerAction.AdjustmentHistory},write:true);
                if(result?.AdjustmentHistory is not {} history){dialog.ShowMessage(result?.Message??"History is unavailable.");return;}
                var timeline=new MeasureEditorDialog("Adjustment decision history",true){Owner=dialog,Width=720};
                if(history.Count==0) timeline.Text("History","No decisions have been recorded.",100,true);
                foreach(var item in history) timeline.Text($"{item.Kind} · {item.State}",$"{item.Actor} · {item.PostedUtc:u} · {item.Reason}",600,true);
                timeline.ShowDialog();
            };
        if(detail.State=="Posted" && MayReverseAdjustment("View"))
            dialog.ActionButton("Adjustment reversals").Click+=(_,_)=>ShowAdjustmentReversals(request,detail,dialog);
        if(detail.State=="Draft" && MayAdjust("Submit")) Action("Submit request",CustomerLedgerAction.SubmitAdjustment);
        if(detail.State==Pending && MayAdjust("Approve"+input.Direction)) Action("Approve",CustomerLedgerAction.ApproveAdjustment);
        if(detail.State==Pending && MayAdjust("Reject")) Reason("Reject request",CustomerLedgerAction.RejectAdjustment);
        if(detail.State is Authorized or Approved or Pending && MayAdjust("Cancel")) Reason("Cancel unposted request",CustomerLedgerAction.CancelAdjustment);
        if(detail.State is Authorized or Approved)
        {
            if(detail.NeedsReapproval && MayAdjust("Approve"+input.Direction))
                Action("Record independent approval",CustomerLedgerAction.ReapproveAdjustment);
            if(!detail.NeedsReapproval && MayAdjust("Post"+input.Direction))
                Action("Post adjustment",CustomerLedgerAction.PostAdjustment);
        }
        return dialog.ShowDialog()==true;

        void Action(string caption,CustomerLedgerAction action)
        {
            var operation=Guid.NewGuid();
            var button=dialog.ActionButton(caption);
            button.Click+=async (_,_) =>
            {
                if(MessageBox.Show(dialog,$"{caption} for ₹{input.AmountMinor/100m:N2}?",caption,
                    MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                button.IsEnabled=false;
                try {if(await SendAdjustmentAsync(request,input,action,operation,"",dialog)) dialog.DialogResult=true;}
                finally {button.IsEnabled=true;}
            };
        }
        void Reason(string caption,CustomerLedgerAction action)
        {
            dialog.ActionButton(caption).Click+=(_,_) =>
            {
                var editor=new MeasureEditorDialog(caption,false){Owner=dialog};
                var reason=editor.Text("Decision reason *","",500);
                var operation=Guid.NewGuid();
                editor.Save(async ()=>
                {
                    if(string.IsNullOrWhiteSpace(reason.Text)) return "Enter a reason.";
                    return await SendAdjustmentAsync(request,input,action,operation,reason.Text.Trim(),editor)?null:"The decision could not be recorded.";
                });
                if(editor.ShowDialog()==true) dialog.DialogResult=true;
            };
        }
    }

    private async Task<bool> SendAdjustmentAsync(CustomerLedgerRequest request,AdjustmentInput input,CustomerLedgerAction action,
        Guid operation,string reason,MeasureEditorDialog dialog)
    {
        var result=await ExecuteAsync(request with {Action=action,AdjustmentCommand=new(input.Id,input.Version,operation,reason)},write:true);
        if(result?.Outcome!=CompanyOutcome.Success)
        {
            dialog.ShowMessage(result?.Message??"The adjustment command did not complete.");
            return false;
        }
        Show(result);
        if(action==CustomerLedgerAction.PostAdjustment)
            MessageBox.Show(dialog,result.Message??"Adjustment posted.","Adjustment posted",MessageBoxButton.OK,MessageBoxImage.Information);
        return true;
    }
}
