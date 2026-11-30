using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using GTS.Billing.Application;

namespace GTS.Billing.Presentation.Wpf;

public partial class CustomerLedgerView
{
    private sealed class RefundFundingRow(RefundFundingSource source)
    {
        public RefundFundingSource Source { get; }=source;
        public decimal Recognized=>Source.RecognizedMinor/100m;
        public decimal Reversed=>Source.ReversedMinor/100m;
        public decimal Allocated=>Source.AllocatedMinor/100m;
        public decimal Reserved=>Source.ReservedMinor/100m;
        public decimal Available=>Source.AvailableMinor/100m;
        public string Amount { get; set; }="";
    }

    private RefundDraftInput? loadedRefund;
    private Guid? refundCustomer,refundYear;
    private DateOnly? refundFundingDate;
    private RefundFundingRow[] refundRows=[];

    private void ApplyRefundAccess()
    {
        var view=access.CanNavigate("customer-ledger") && access.Allows("CustomerRefund.View");
        var edit=view && access.Allows("CustomerRefund.ManageDrafts");
        RefundTab.Visibility=view?Visibility.Visible:Visibility.Collapsed;
        RefundSave.IsEnabled=RefundAuto.IsEnabled=edit;
        RefundSubmit.Visibility=CanRefund("Submit")?Visibility.Visible:Visibility.Collapsed;
        UpdateRefundSubmit();
        RefundFundingGrid.IsReadOnly=!edit;
        RefundAmount.IsReadOnly=RefundReason.IsReadOnly=RefundReference.IsReadOnly=RefundRemarks.IsReadOnly=!edit;
        RefundReservedColumn.Visibility=access.Allows("CustomerRefund.ViewReservations")?Visibility.Visible:Visibility.Collapsed;
    }

    private void ClearRefundDraft()
    {
        loadedRefund=null;
        UpdateRefundSubmit();
        refundCustomer=refundYear=null;
        refundFundingDate=null;
        RefundDate.SelectedDate=DateTime.Today;
        RefundAmount.Text=RefundReason.Text=RefundReference.Text=RefundRemarks.Text="";
        RefundDraftPicker.ItemsSource=null;
        RefundFundingGrid.ItemsSource=refundRows=[];
        RefundPosition.Text="";
        ShowRefundTotal();
    }

    private async void LoadRefundClicked(object sender,RoutedEventArgs e)=>await LoadRefundAsync();
    private void NewRefundClicked(object sender,RoutedEventArgs e)=>ClearRefundDraft();

    private async Task LoadRefundAsync()
    {
        if(Request(CustomerLedgerAction.RefundDrafts) is not { } request || RefundDate.SelectedDate is not DateTime date) return;
        if(loadedRefund is not null && (refundCustomer!=request.CustomerId || refundYear!=request.YearId))
        {Notice.Text="Open a draft in this scope or choose New draft.";return;}
        var result=await ExecuteAsync(request with {AsOf=DateOnly.FromDateTime(date)},write:true);
        if(result is not null) Show(result);
        if(result?.Refund is not {Sources:{ } sources,Position:{ } position}) return;
        var selectedFunding=loadedRefund?.Funding.ToDictionary(x=>x.RecognitionId,x=>x.AmountMinor);
        refundRows=sources.Select(source=>new RefundFundingRow(source)
        {
            Amount=selectedFunding?.GetValueOrDefault(source.RecognitionId) is long value && value>0
                ?(value/100m).ToString("0.00",CultureInfo.CurrentCulture):""
        }).ToArray();
        RefundFundingGrid.ItemsSource=refundRows;
        RefundDraftPicker.ItemsSource=result.Refund.Drafts;
        refundCustomer=request.CustomerId;
        refundYear=request.YearId;
        refundFundingDate=DateOnly.FromDateTime(date);
        var reserved=position.ReservedMinor is long reservedMinor?$" · Currently reserved ₹{reservedMinor/100m:N2}":"";
        RefundPosition.Text=$"Effective receipt credits ₹{position.RecognizedMinor/100m:N2} · Reversed ₹{position.ReversedMinor/100m:N2} · Net allocated ₹{position.AllocatedMinor/100m:N2} · Unallocated as of request date ₹{position.HistoricalFreeMinor/100m:N2}{reserved} · Available for refund ₹{position.AvailableMinor/100m:N2}. This is receipt-specific advance; overall balances may be unavailable when legacy history is incomplete.";
        if(selectedFunding is not null && selectedFunding.Keys.Except(sources.Select(x=>x.RecognitionId)).Any())
            Notice.Text="Some saved funding is no longer eligible. Review the selections before saving.";
        ShowRefundTotal();
    }

    private async void OpenRefundClicked(object sender,RoutedEventArgs e)
    {
        if(Request(CustomerLedgerAction.GetRefundDraft) is not { } request ||
            RefundDraftPicker.SelectedItem is not RefundDraftOption draft) return;
        var result=await ExecuteAsync(request with {OriginalId=draft.Id},write:true);
        if(result is not null) Show(result);
        if(result?.Refund?.Draft is not { } saved) return;
        loadedRefund=saved;
        UpdateRefundSubmit();
        refundCustomer=request.CustomerId;
        refundYear=request.YearId;
        RefundDate.SelectedDate=saved.Date.ToDateTime(TimeOnly.MinValue);
        RefundAmount.Text=(saved.AmountMinor/100m).ToString("0.00",CultureInfo.CurrentCulture);
        RefundReason.Text=saved.Reason;
        RefundReference.Text=saved.Reference;
        RefundRemarks.Text=saved.Remarks;
        await LoadRefundAsync();
    }

    private bool RefundScopeMatches(CustomerLedgerRequest request,DateOnly date)=>
        request.CustomerId==refundCustomer && request.YearId==refundYear && date==refundFundingDate;

    private void AutoRefundClicked(object sender,RoutedEventArgs e)
    {
        if(Request(CustomerLedgerAction.RefundDrafts) is not { } request || RefundDate.SelectedDate is not DateTime date ||
            !RefundScopeMatches(request,DateOnly.FromDateTime(date)) || !ParseRefundMinor(RefundAmount.Text,out var remaining) || remaining==0)
        {Notice.Text="Enter a positive refund amount and load funding for this customer, year and date.";return;}
        foreach(var row in refundRows)
        {
            var use=Math.Min(remaining,row.Source.AvailableMinor);
            row.Amount=use==0?"":(use/100m).ToString("0.00",CultureInfo.CurrentCulture);
            remaining-=use;
        }
        RefundFundingGrid.Items.Refresh();
        ShowRefundTotal();
        if(remaining>0) Notice.Text="Eligible funding is insufficient for the requested amount.";
    }

    private async void SaveRefundClicked(object sender,RoutedEventArgs e)
    {
        if(Request(CustomerLedgerAction.SaveRefundDraft) is not { } request || RefundDate.SelectedDate is not DateTime date ||
            !RefundScopeMatches(request,DateOnly.FromDateTime(date)) || !ParseRefundMinor(RefundAmount.Text,out var amount) || amount==0)
        {Notice.Text="Enter a positive refund amount and load funding for this customer, year and date.";return;}
        RefundFundingGrid.CommitEdit(DataGridEditingUnit.Cell,true);
        RefundFundingGrid.CommitEdit(DataGridEditingUnit.Row,true);
        var choices=new List<RefundFundingChoice>();
        foreach(var row in refundRows.Where(x=>!string.IsNullOrWhiteSpace(x.Amount)))
        {
            if(!ParseRefundMinor(row.Amount,out var minor))
            {Notice.Text="Enter funding amounts with at most two decimal places.";return;}
            if(minor>0) choices.Add(new(row.Source.RecognitionId,minor));
        }
        var input=new RefundDraftInput(loadedRefund?.Id??Guid.Empty,loadedRefund?.Version??0,
            DateOnly.FromDateTime(date),amount,RefundReason.Text,RefundReference.Text,RefundRemarks.Text,choices);
        var result=await ExecuteAsync(request with {Refund=input},write:true);
        if(result is not null) Show(result);
        if(result?.Refund?.Draft is { } saved)
        {
            loadedRefund=saved;
            UpdateRefundSubmit();
            await LoadRefundAsync();
            Notice.Text=result.Message??"Refund draft saved.";
        }
    }

    private void RefundFundingEdited(object sender,DataGridCellEditEndingEventArgs e)=>
        Dispatcher.BeginInvoke(new Action(ShowRefundTotal));

    private void ShowRefundTotal()
    {
        if(RefundSelectedTotal is null) return;
        var total=refundRows.Sum(x=>ParseRefundMinor(x.Amount,out var minor)?minor/100m:0m);
        RefundSelectedTotal.Text=$"Selected sources · ₹{total:N2}";
    }

    private static bool ParseRefundMinor(string text,out long value)
    {
        value=0;
        if(!decimal.TryParse(text,NumberStyles.Number,CultureInfo.CurrentCulture,out var amount) ||
            amount<0 || amount>long.MaxValue/100m || decimal.Round(amount,2)!=amount) return false;
        value=(long)(amount*100m);
        return true;
    }
}
