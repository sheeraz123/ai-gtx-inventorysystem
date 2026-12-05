using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using GTS.Billing.Application;

namespace GTS.Billing.Presentation.Wpf;

public partial class CustomerLedgerView
{
    private void AddPostedRefundStatuses(MeasureEditorDialog dialog,IReadOnlyList<RefundPaymentStatus> rows,TextBox summary)
    {
        var gross=rows.Sum(x=>x.EffectiveMinor/100m);
        var reversed=rows.Sum(x=>x.ReversedMinor/100m);
        var pending=rows.Sum(x=>x.PendingMinor/100m);
        var future=rows.Sum(x=>x.FutureMinor/100m);
        var released=rows.Sum(x=>x.ReleasedMinor/100m);
        var total=rows.Sum(x=>x.Amount);
        var status=gross>0 && gross==reversed?"Fully reversed":reversed>0?"Partially reversed":
            gross==total?"Fully effective":gross>0?"Partially effective":pending+future>0?"Posted with pending payments":"No effective refund remaining";
        if(gross>0 && pending+future>0) status+=" with pending payments";
        if(released>0) status+=" · Unpaid funds released";
        summary.Text=$"{status} · Authorized ₹{total:N2} · Gross effective ₹{gross:N2} · Reversed ₹{reversed:N2} · Net ₹{gross-reversed:N2}\n"+
            $"Pending cheque ₹{pending:N2} · Future effective ₹{future:N2} · Released unpaid ₹{released:N2} · Encumbered ₹{pending+future:N2}";
        var picker=new ComboBox {ItemsSource=rows,MinWidth=200};
        picker.ItemTemplate=new DataTemplate(typeof(RefundPaymentStatus))
        {
            VisualTree=RefundPaymentStatusTemplate()
        };
        dialog.AddField("Payment lifecycle",picker,null);
        var reverse=dialog.ActionButton("Reverse effective payment");
        var cancel=dialog.ActionButton("Cancel unexecuted future payment");
        var history=dialog.ActionButton("View payment event history");
        reverse.Visibility=MayRefundInstrument("Reverse")?Visibility.Visible:Visibility.Collapsed;
        cancel.Visibility=MayRefundInstrument("CancelFuture")?Visibility.Visible:Visibility.Collapsed;
        history.Visibility=MayRefundInstrument("ViewAudit")?Visibility.Visible:Visibility.Collapsed;
        void Update()
        {
            var row=picker.SelectedItem as RefundPaymentStatus;
            reverse.IsEnabled=row is not null && row.Mode!="Cheque" && row.Reversible>0;
            cancel.IsEnabled=row is not null && row.Mode!="Cheque" && row.Status=="Future effective";
            history.IsEnabled=row is not null;
        }
        picker.SelectionChanged+=(_,_)=>Update();
        Update();
        reverse.Click+=(_,_)=>Correct("Reverse");
        cancel.Click+=(_,_)=>Correct("CancelFuture");
        history.Click+=async (_,_)=>{if(picker.SelectedItem is RefundPaymentStatus row) await ShowRefundCorrectionHistoryAsync(row,dialog);};
        void Correct(string kind)
        {
            if(picker.SelectedItem is RefundPaymentStatus row && ShowRefundCorrection(row,kind,dialog))
            {dialog.Close();_ = LoadRefundRequestsAsync();}
        }
    }

    private static FrameworkElementFactory RefundPaymentStatusTemplate()
    {
        var row=new FrameworkElementFactory(typeof(TextBlock));
        var binding=new System.Windows.Data.MultiBinding {StringFormat="{}{0} · ₹{1:N2} · {2}"};
        binding.Bindings.Add(new System.Windows.Data.Binding(nameof(RefundPaymentStatus.Mode)));
        binding.Bindings.Add(new System.Windows.Data.Binding(nameof(RefundPaymentStatus.Amount)));
        binding.Bindings.Add(new System.Windows.Data.Binding(nameof(RefundPaymentStatus.Status)));
        row.SetBinding(TextBlock.TextProperty,binding);
        return row;
    }

    private bool MayRefundInstrument(string action)=>access.CanNavigate("customer-ledger") &&
        access.Allows("CustomerRefundInstrument.View") && access.Allows("CustomerRefundInstrument."+action);

    private void ApplyOutgoingChequeAccess()
    {
        IncomingChequeTab.Visibility=MayCheque("View")?Visibility.Visible:Visibility.Collapsed;
        OutgoingChequeTab.Visibility=MayRefundInstrument("View")?Visibility.Visible:Visibility.Collapsed;
        ChequeTab.Visibility=IncomingChequeTab.Visibility==Visibility.Visible || OutgoingChequeTab.Visibility==Visibility.Visible
            ?Visibility.Visible:Visibility.Collapsed;
        if(ChequeDirection.SelectedItem is not TabItem {Visibility:Visibility.Visible})
            ChequeDirection.SelectedItem=IncomingChequeTab.Visibility==Visibility.Visible?IncomingChequeTab:OutgoingChequeTab;
        var row=RefundChequeGrid.SelectedItem as RefundPaymentStatus;
        foreach(var button in new[]{RefundClearCheque,RefundBounceCheque,RefundCancelCheque,RefundReturnCheque})
        {
            var kind=(string)button.Tag;
            button.Visibility=MayRefundInstrument(kind)?Visibility.Visible:Visibility.Collapsed;
            button.IsEnabled=kind=="Return"?row?.Status=="Effective":row?.Status=="Pending clearance";
        }
        RefundChequeHistory.Visibility=MayRefundInstrument("ViewAudit")?Visibility.Visible:Visibility.Collapsed;
        RefundChequeHistory.IsEnabled=row is not null;
    }

    private async void RefreshOutgoingCheques(object sender,RoutedEventArgs e)=>await LoadOutgoingChequesAsync();

    private async Task LoadOutgoingChequesAsync()
    {
        if(Request(CustomerLedgerAction.RefundCheques,customerRequired:false) is not {} request) return;
        var status=RefundChequeStatus.SelectedItem as string;
        var result=await ExecuteAsync(request with {RefundChequeFilter=new(RefundChequeAccount.Text,RefundChequeNumber.Text,
            RefundChequeRefund.Text,status=="All"?"":status??"",DateValue(RefundChequeFrom),DateValue(RefundChequeTo))},write:true);
        if(result is null) return;
        Show(result);
        RefundChequeGrid.ItemsSource=result.RefundCheques;
        if(result.RefundCheques is {Count:0}) Notice.Text="No outgoing refund cheques match the selected filters.";
    }

    private void OutgoingChequeSelected(object sender,SelectionChangedEventArgs e)
    {
        if(RefundChequeDetails is null) return;
        RefundChequeDetails.Text=RefundChequeGrid.SelectedItem is RefundPaymentStatus row
            ?$"{row.Customer} · {row.RefundNumber} · Cheque {row.Number} · {row.Status} · Funding held ₹{row.Encumbered:N2}"
            :"Select an outgoing cheque.";
        ApplyOutgoingChequeAccess();
    }

    private async void OutgoingChequeAction(object sender,RoutedEventArgs e)
    {
        if(sender is not Button {Tag:string kind} || RefundChequeGrid.SelectedItem is not RefundPaymentStatus row ||
            !MayRefundInstrument(kind)) return;
        if(ShowRefundCorrection(row,kind,Window.GetWindow(this))) await LoadOutgoingChequesAsync();
    }

    private async void OutgoingChequeHistory(object sender,RoutedEventArgs e)
    {
        if(RefundChequeGrid.SelectedItem is RefundPaymentStatus row)
            await ShowRefundCorrectionHistoryAsync(row,Window.GetWindow(this));
    }

    private async Task ShowRefundCorrectionHistoryAsync(RefundPaymentStatus row,Window owner)
    {
        if(Request(CustomerLedgerAction.RefundCorrectionHistory,customerRequired:false) is not {} request) return;
        var result=await ExecuteAsync(request with {RefundCorrection=new(row.Id,row.Version,Guid.Empty,"",DateOnly.MinValue,0,"","")},write:true);
        if(result?.RefundCorrectionHistory is not {} history) {if(result is not null) Show(result);return;}
        var dialog=new MeasureEditorDialog("Refund payment lifecycle",true){Owner=owner,Width=800};
        if(history.Count==0) dialog.Text("History","No lifecycle events recorded.",140,true);
        foreach(var entry in history)
            dialog.Text($"{entry.Kind} · {entry.EffectiveDate:dd MMM yyyy}",$"₹{entry.AmountMinor/100m:N2} · {entry.Actor} · {entry.PostedUtc:u}\n{entry.Reason}\n{entry.Evidence}",1200,true);
        dialog.ShowDialog();
    }

    private bool ShowRefundCorrection(RefundPaymentStatus row,string kind,Window owner)
    {
        if(!MayRefundInstrument(kind) || Request(CustomerLedgerAction.PreviewRefundCorrection,customerRequired:false) is not {} request)
            return false;
        var dialog=new MeasureEditorDialog(kind switch
        {
            "Reverse"=>"Reverse effective refund","CancelFuture"=>"Cancel unexecuted future payment","Clear"=>"Record refund cheque clearance",
            "Bounce"=>"Record outgoing cheque bounce","CancelCheque"=>"Cancel pending outgoing cheque",_=>"Record outgoing cheque return"
        },false){Owner=owner,Width=810};
        dialog.Text("Refund payment",$"{row.RefundNumber} · {row.Customer} · {row.Mode} · ₹{row.Amount:N2}",170,true);
        var years=Year.ItemsSource?.OfType<CustomerLedgerOption>().ToArray()??[];
        var eventYear=dialog.Choice("Event financial year",years,years.FirstOrDefault(x=>x.Id==request.YearId),nameof(CustomerLedgerOption.Label));
        var date=dialog.Date("Effective event date",DateOnly.FromDateTime(DateTime.Today));
        var amount=dialog.Text("Amount (₹)",(kind=="Reverse"?row.Reversible:row.Amount).ToString("0.00",CultureInfo.CurrentCulture),28,kind!="Reverse");
        var reason=dialog.Text(kind=="Clear"?"Reason":"Reason *","",500);
        var evidence=dialog.Text(kind=="CancelFuture"?"Evidence that the disbursement was not executed *":"Supporting evidence *","",500);
        var previewText=dialog.Text("Funding restoration preview","Preview the change before recording it.",9000,true);
        var identity=Guid.NewGuid();
        RefundCorrectionCommand? previewInput=null;
        Guid? previewYear=null;
        string? signature=null;

        RefundCorrectionCommand? Input()
        {
            if(date.SelectedDate is not DateTime selectedDate || !ParseRefundMinor(amount.Text,out var minor) || minor<=0 ||
                string.IsNullOrWhiteSpace(evidence.Text) || kind!="Clear" && string.IsNullOrWhiteSpace(reason.Text)) return null;
            return new(row.Id,row.Version,identity,kind,DateOnly.FromDateTime(selectedDate),minor,reason.Text,evidence.Text);
        }
        var preview=dialog.ActionButton("Preview correction");
        preview.Click+=async (_,_) =>
        {
            if(Input() is not {} input || eventYear.SelectedItem is not CustomerLedgerOption selectedYear)
            {dialog.ShowMessage("Provide an event year, date, amount and required reason and evidence.");return;}
            preview.IsEnabled=false;
            try
            {
                var result=await ExecuteAsync(request with {YearId=selectedYear.Id,RefundCorrection=input},write:true);
                if(result?.RefundCorrection is not {} view)
                {dialog.ShowMessage(result?.Message??"The preview could not be calculated.");return;}
                previewInput=input;
                previewYear=selectedYear.Id;
                signature=view.Confirmation;
                previewText.Text=view.Restored.Count==0?"No funding will be restored. Clearance recognizes the held amount."
                    :string.Join(Environment.NewLine,view.Restored.Select(x=>$"{x.ReceiptNumber} · {x.RecognitionId} · ₹{x.AmountMinor/100m:N2}"));
            }
            finally {preview.IsEnabled=true;}
        };
        dialog.Save(async ()=>
        {
            if(signature is null || Input() is not {} input || input!=previewInput ||
                eventYear.SelectedItem is not CustomerLedgerOption selectedYear || selectedYear.Id!=previewYear)
                return "Preview the exact event and funding restoration before recording.";
            var result=await ExecuteAsync(request with {Action=CustomerLedgerAction.RecordRefundCorrection,YearId=selectedYear.Id,
                RefundCorrection=input with {Confirmation=signature}},write:true);
            if(result?.Outcome==CompanyOutcome.Success){Show(result);return null;}
            return result?.Message??"The refund event could not be recorded.";
        },"Record event",primary:true);
        return dialog.ShowDialog()==true;
    }
}
