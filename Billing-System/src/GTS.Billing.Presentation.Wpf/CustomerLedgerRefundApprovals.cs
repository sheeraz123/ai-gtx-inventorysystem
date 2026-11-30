using System.Windows;
using System.Windows.Controls;
using GTS.Billing.Application;
using static GTS.Billing.Application.RefundRequestStatus;

namespace GTS.Billing.Presentation.Wpf;

public partial class CustomerLedgerView
{
    private RefundRequestRow[] refundRequests=[];
    private RefundDecisionInput? refundAttempt;
    private CustomerLedgerAction? refundAttemptAction;

    private bool CanRefund(string permission)=>access.CanNavigate("customer-ledger") &&
        access.Allows("CustomerRefund.View") && access.Allows("CustomerRefund."+permission);

    private void InitializeRefundApprovals()
    {
        RefundStatusFilter.ItemsSource=new[]{"All",Pending,Authorized,Approved,Rejected,Cancelled,"Posted"};
        RefundStatusFilter.SelectedItem=Pending;
    }

    private void ClearRefundRequests()
    {
        refundRequests=[];
        RefundRequestsGrid.ItemsSource=null;
        RefundDecisionsGrid.ItemsSource=null;
        refundAttempt=null;
        refundAttemptAction=null;
        ApplyRefundDecisionAccess();
    }

    private void ApplyRefundDecisionAccess()
    {
        RefundApprovalRequestsTab.Visibility=CanRefund("View")?Visibility.Visible:Visibility.Collapsed;
        ApplyAdjustmentAccess();
        OutgoingAccounts.Visibility=access.IsSuperAdmin?Visibility.Visible:Visibility.Collapsed;
        var state=(RefundRequestsGrid.SelectedItem as RefundRequestRow)?.State;
        RefundApprove.Visibility=CanRefund("Approve")?Visibility.Visible:Visibility.Collapsed;
        RefundReject.Visibility=CanRefund("Reject")?Visibility.Visible:Visibility.Collapsed;
        RefundCancel.Visibility=CanRefund("Cancel")?Visibility.Visible:Visibility.Collapsed;
        RefundDecisionHistory.Visibility=CanRefund("ViewDecisions")?Visibility.Visible:Visibility.Collapsed;
        RefundApprove.IsEnabled=RefundReject.IsEnabled=state==Pending;
        RefundCancel.IsEnabled=state is Pending or Approved or Authorized;
        RefundDecisionHistory.IsEnabled=state is not null;
        RefundPayments.Visibility=CanRefund("ViewPaymentDetails") || CanRefund("ViewPosted") || CanRefund("Approve")
            ?Visibility.Visible:Visibility.Collapsed;
        RefundPayments.IsEnabled=state is Approved or Authorized || state=="Posted" && CanRefund("ViewPosted");
    }

    private void UpdateRefundSubmit()=>RefundSubmit.IsEnabled=loadedRefund is not null && CanRefund("Submit");

    private async void SubmitRefundClicked(object sender,RoutedEventArgs e)
    {
        if(!CanRefund("Submit") || loadedRefund is not {} draft ||
            Request(CustomerLedgerAction.SubmitRefund) is not {} request ||
            request.CustomerId!=refundCustomer || request.YearId!=refundYear) return;
        if(MessageBox.Show(Window.GetWindow(this),
            $"Submit saved request {draft.Id} for ₹{draft.AmountMinor/100m:N2}? Submission freezes these saved values and reserves funds. Save any edits before proceeding.",
            "Submit refund request",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        var result=await SendRefundDecisionAsync(request,draft.Id,draft.Version,"");
        if(result?.Outcome!=CompanyOutcome.Success) return;
        ClearRefundDraft();
        RefundStatusFilter.SelectedItem="All";
        Sections.SelectedItem=RefundApprovalsTab;
        ApprovalRequestTypes.SelectedItem=RefundApprovalRequestsTab;
        await LoadRefundRequestsAsync();
        Show(result);
    }

    private async void RefreshRefundRequests(object sender,RoutedEventArgs e)=>await LoadRefundRequestsAsync();

    private async Task LoadRefundRequestsAsync()
    {
        if(Request(CustomerLedgerAction.RefundRequests,customerRequired:false) is not {} request) return;
        var result=await ExecuteAsync(request,write:true);
        if(result is null) return;
        Show(result);
        refundRequests=result.RefundRequests?.ToArray()??[];
        FilterRefundRequests();
        if(refundRequests.Length==0 && result.Outcome==CompanyOutcome.Success)
            Notice.Text="No submitted refund requests in the selected financial year and customer filter.";
    }

    private void RefundStatusChanged(object sender,SelectionChangedEventArgs e)=>FilterRefundRequests();

    private void FilterRefundRequests()
    {
        if(RefundRequestsGrid is null) return;
        var state=RefundStatusFilter.SelectedItem as string;
        RefundRequestsGrid.ItemsSource=refundRequests.Where(x=>state is "All" or null || x.State==state).ToArray();
    }

    private void RefundRequestSelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(RefundDecisionsGrid is null || RefundApprovalDetails is null) return;
        RefundDecisionsGrid.ItemsSource=null;
        RefundApprovalDetails.Text=RefundRequestsGrid.SelectedItem is RefundRequestRow x
            ?$"{x.Policy} · Threshold ₹{x.ThresholdMinor/100m:N2} · Frozen self-approval {(x.SelfApproval?"allowed":"disabled")}"
            :"";
        ApplyRefundDecisionAccess();
    }

    private async void RefundDecisionHistoryClicked(object sender,RoutedEventArgs e)
    {
        if(RefundRequestsGrid.SelectedItem is not RefundRequestRow row ||
            Request(CustomerLedgerAction.RefundDecisions,customerRequired:false) is not {} request) return;
        var result=await ExecuteAsync(request with {OriginalId=row.Id},write:true);
        if(result is null) return;
        Show(result);
        RefundDecisionsGrid.ItemsSource=result.RefundDecisions;
    }

    private async void ApproveRefundClicked(object sender,RoutedEventArgs e)
    {
        if(RefundRequestsGrid.SelectedItem is not RefundRequestRow row ||
            Request(CustomerLedgerAction.ApproveRefund,customerRequired:false) is not {} request) return;
        if(MessageBox.Show(Window.GetWindow(this),$"Approve the ₹{row.Amount:N2} refund request for {row.Customer}?",
            "Approve refund",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        await FinishRefundDecisionAsync(request,row,"");
    }

    private void RejectRefundClicked(object sender,RoutedEventArgs e)=>ReleaseRefund(CustomerLedgerAction.RejectRefund,"Reject refund request");
    private void CancelRefundClicked(object sender,RoutedEventArgs e)=>ReleaseRefund(CustomerLedgerAction.CancelRefund,"Cancel unpaid refund");

    private void ReleaseRefund(CustomerLedgerAction action,string title)
    {
        if(RefundRequestsGrid.SelectedItem is not RefundRequestRow row ||
            Request(action,customerRequired:false) is not {} request) return;
        var editor=new MeasureEditorDialog(title,false){Owner=Window.GetWindow(this)};
        editor.Text("Selected request",$"{row.Customer} · ₹{row.Amount:N2} · {row.Id}",120,true);
        var reason=editor.Text("Reason *","",500);
        editor.Save(async ()=>
        {
            if(string.IsNullOrWhiteSpace(reason.Text)) return "Enter a reason before releasing the reservation.";
            var result=await FinishRefundDecisionAsync(request,row,reason.Text.Trim());
            return result?.Outcome==CompanyOutcome.Success?null:result?.Message??"The decision could not complete.";
        });
        editor.ShowDialog();
    }

    private async Task<CustomerLedgerResult?> FinishRefundDecisionAsync(CustomerLedgerRequest request,RefundRequestRow row,string reason)
    {
        var result=await SendRefundDecisionAsync(request,row.Id,row.Version,reason);
        if(result?.Outcome==CompanyOutcome.Success)
        {
            await LoadRefundRequestsAsync();
            Show(result);
        }
        return result;
    }

    private async Task<CustomerLedgerResult?> SendRefundDecisionAsync(CustomerLedgerRequest request,Guid id,long version,string reason)
    {
        if(refundAttemptAction!=request.Action || refundAttempt is not {} prior ||
            prior.DraftId!=id || prior.Version!=version || prior.Reason!=reason)
            refundAttempt=new(id,version,Guid.NewGuid(),reason);
        refundAttemptAction=request.Action;
        var result=await ExecuteAsync(request with {RefundDecision=refundAttempt},write:true);
        if(result is not null)
        {
            Show(result);
            if(result.Outcome!=CompanyOutcome.Unavailable) refundAttempt=null;
        }
        return result;
    }
}
