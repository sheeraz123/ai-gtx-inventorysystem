using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using GTS.Billing.Application;

namespace GTS.Billing.Presentation.Wpf;

public partial class CustomerLedgerView
{
    private sealed class RefundPaymentEditorRow
    {
        public Guid Id { get; init; }=Guid.NewGuid();
        public string Mode { get; set; }="Cash";
        public string Amount { get; set; }="";
        public string Date { get; set; }=DateTime.Today.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        public string Account { get; set; }="";
        public string Reference { get; set; }="";
        public string Remarks { get; set; }="";
        public string ChequeNumber { get; set; }="";
        public string ChequeDate { get; set; }="";
        public OutgoingRefundIdentityInput? Identity { get; set; }
        public string? IdentityMode { get; set; }
    }

    private async void RefundPaymentsClicked(object sender,RoutedEventArgs e)
    {
        if(RefundRequestsGrid.SelectedItem is not RefundRequestRow row ||
            Request(CustomerLedgerAction.RefundPaymentDetails,customerRequired:false) is not {} request) return;
        var command=new RefundPaymentCommand(row.Id,row.Version,0);
        var result=await ExecuteAsync(request with {RefundPayment=command},write:true);
        if(result is not null) Show(result);
        if(result?.RefundPayment is not {} view) return;
        var posted=view.OfficialNumber is not null;
        var seeLines=CanRefund("ViewPaymentDetails");
        var edit=!posted && seeLines && CanRefund("PreparePayment");
        var canPost=!posted && seeLines && CanRefund("PostPayment");
        var dialog=new MeasureEditorDialog(posted?"Posted refund":"Refund payment details",!edit)
        {Owner=Window.GetWindow(this),Width=1050};
        dialog.Text("Internal request",view.DraftId.ToString(),42,true);
        dialog.Text("Status",view.State,100,true);
        dialog.Text("Authorized amount",FormattableString.Invariant($"₹{view.AuthorizedMinor/100m:N2}"),40,true);
        var policy=dialog.Text("Approval policy",view.PolicyStatus,200,true);
        if(posted) dialog.Text("Official refund number",view.OfficialNumber,24,true);
        if(view.PostedBy is not null)
            dialog.Text("Posting audit", $"{view.PostedBy} · {view.PostedUtc:u}",160,true);
        if(view.Funding is { } sources)
        {
            var funding=new ListBox {MaxHeight=130,ItemsSource=sources.Select(x=>
                $"{x.ReceiptNumber} · {x.EffectiveDate:dd MMM yyyy} · ₹{x.Amount:N2} · {x.RecognitionId}").ToArray()};
            dialog.AddField(posted?"Original receipt funding":"Reserved receipt funding",funding,null);
        }
        var items=new ObservableCollection<RefundPaymentEditorRow>((view.Payments??[]).Select(x=>new RefundPaymentEditorRow
        {
            Id=x.Id,Mode=x.Mode,Amount=(x.AmountMinor/100m).ToString("0.00",CultureInfo.CurrentCulture),
            Date=x.EffectiveDate.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),Account=x.Account,Reference=x.Reference,Remarks=x.Remarks,
            ChequeNumber=x.ChequeNumber,ChequeDate=x.ChequeDate?.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)??"",Identity=x.Identity,IdentityMode=x.Mode
        }));
        var paymentVersion=view.PreparationVersion;
        var approvalOperation=Guid.NewGuid();
        var grid=new DataGrid {ItemsSource=items,AutoGenerateColumns=false,CanUserAddRows=false,CanUserDeleteRows=false,
            IsReadOnly=!edit,MaxHeight=240,MinHeight=95};
        if(seeLines)
        {
            grid.Columns.Add(new DataGridComboBoxColumn {Header="Payment mode",ItemsSource=RefundDisbursementModes.All,
                ElementStyle=(Style)FindResource("BillingGridComboBoxDisplay"),EditingElementStyle=(Style)FindResource("BillingComboBox"),
                SelectedItemBinding=new Binding(nameof(RefundPaymentEditorRow.Mode))});
            (string Header,string Member)[] columns=[("Amount (₹)",nameof(RefundPaymentEditorRow.Amount)),
                ("Effective date (yyyy-MM-dd)",nameof(RefundPaymentEditorRow.Date)),
                ("Descriptive reference",nameof(RefundPaymentEditorRow.Reference)),("Remarks",nameof(RefundPaymentEditorRow.Remarks))];
            foreach(var (header,member) in columns) grid.Columns.Add(new DataGridTextColumn {Header=header,Binding=new Binding(member)});
            dialog.AddField("Disbursement lines",grid,null);
            if(posted && view.PostedIdentities is {Count:>0} identities)
                dialog.AddField("Masked payment identities",new ListBox {MaxHeight=150,ItemsSource=identities.Select(x=>
                    $"Line {x.Line} · {x.Provenance} · Account {x.Account} · Instrument {x.ExternalIdentity} · Original {x.OriginalReference} · Reference {x.DescriptiveReference}").ToArray()},null);
        }
        var totals=dialog.Text("Payment summary","",240,true);
        if(!seeLines) totals.Text="Payment details require separate permission.";
        string failure="";
        IReadOnlyList<RefundPaymentInput>? Input()
        {
            var current=new List<RefundPaymentInput>();
            foreach(var item in items)
            {
                if(!ParseRefundMinor(item.Amount,out var minor) || minor<=0 ||
                    !DateOnly.TryParseExact(item.Date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))
                {failure="Each line needs a positive exact amount and an effective date in yyyy-MM-dd format.";return null;}
                var hasChequeDate=item.Mode=="Cheque" && !string.IsNullOrWhiteSpace(item.ChequeDate);
                if(item.Mode!="Cash" && (item.Identity is null || item.IdentityMode!=item.Mode || item.Mode=="Cheque" && (!hasChequeDate || item.ChequeNumber.Length==0) ||
                    item.Mode!="Cheque" && item.Identity.TransactionId.Length==0 ||
                    item.Mode=="Card Refund" && item.Identity.OriginalPaymentReference.Length==0))
                {failure="Select each noncash line and use Edit payment identity to complete its account, instrument and references.";return null;}
                var chequeDate=default(DateOnly);
                if(hasChequeDate && !DateOnly.TryParseExact(item.ChequeDate,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out chequeDate))
                {failure="Cheque dates must use yyyy-MM-dd format.";return null;}
                current.Add(new(item.Id,item.Mode,minor,date,item.Account,item.Reference,item.Remarks,
                    item.Mode=="Cheque"?item.ChequeNumber:"",hasChequeDate?chequeDate:null,
                    item.Mode=="Cash"?null:item.Identity));
            }
            return current;
        }
        void UpdateTotals()
        {
            if(!seeLines) return;
            var current=Input();
            if(current is null){totals.Text=failure;return;}
            var total=current.Sum(x=>x.AmountMinor/100m);
            var pending=current.Where(x=>x.Mode=="Cheque").Sum(x=>x.AmountMinor/100m);
            var future=current.Where(x=>x.Mode!="Cheque" && x.EffectiveDate>DateOnly.FromDateTime(DateTime.Today)).Sum(x=>x.AmountMinor/100m);
            totals.Text=$"Total ₹{total:N2} · Difference ₹{view.AuthorizedMinor/100m-total:N2} · Effective if posted ₹{total-future-pending:N2} · Future effective ₹{future:N2} · Pending cheque ₹{pending:N2}";
        }
        grid.CellEditEnding+=(_,_)=>Dispatcher.BeginInvoke(new Action(UpdateTotals));
        items.CollectionChanged+=(_,_)=>UpdateTotals();
        if(posted && view.Statuses is {} statuses)
            AddPostedRefundStatuses(dialog,statuses,totals);
        else UpdateTotals();
        if(edit)
        {
            dialog.ActionButton("Add payment line").Click+=(_,_)=>{if(items.Count<50) items.Add(new());};
            dialog.ActionButton("Remove selected line").Click+=(_,_)=>{if(grid.SelectedItem is RefundPaymentEditorRow line) items.Remove(line);};
        }
        if(!posted) dialog.Text("Payment recording","Record an actual outgoing instrument and its supporting reference. GTS does not independently verify payment evidence. Ambiguous matches stay blocked.",240,true);
        var savedInput=view.Payments;
        Button? post=null;
        Button? reapprove=null;
        var working=false;
        if(edit)
        {
            var editIdentity=dialog.ActionButton("Edit payment identity");
            editIdentity.Click+=async (_,_) =>
            {
                if(working) return;
                grid.CommitEdit(DataGridEditingUnit.Cell,true);
                grid.CommitEdit(DataGridEditingUnit.Row,true);
                if(grid.SelectedItem is not RefundPaymentEditorRow selected || selected.Mode=="Cash")
                {dialog.ShowMessage("Select a noncash payment line. Cash needs no external identity.");return;}
                working=true;editIdentity.IsEnabled=false;ApplyButtons();
                try { await EditOutgoingPaymentAsync(dialog,selected); }
                finally {working=false;editIdentity.IsEnabled=true;UpdateTotals();ApplyButtons();}
            };
        }
        var canApprove=!posted && CanRefund("Approve");
        async Task RefreshAsync()
        {
            var refreshed=await ExecuteAsync(request with {RefundPayment=command},write:true);
            if(refreshed?.RefundPayment is not {} next)
            {dialog.ShowMessage(refreshed?.Message??"The refund is no longer available.");return;}
            view=next;
            paymentVersion=next.PreparationVersion;
            savedInput=next.Payments;
            policy.Text=next.PolicyStatus;
        }
        void ApplyButtons()
        {
            if(post is not null) post.IsEnabled=!working && view.PostingOperationId!=Guid.Empty && paymentVersion>0 && !view.ReapprovalRequired &&
                Input() is {} lines && savedInput is not null && lines.SequenceEqual(savedInput);
            if(reapprove is not null) reapprove.IsEnabled=!working && view.ReapprovalRequired;
        }
        if(edit)
        {
            var save=dialog.ActionButton("Save payment details");
            save.Click+=async (_,_) =>
            {
                if(working) return;
                grid.CommitEdit(DataGridEditingUnit.Cell,true);grid.CommitEdit(DataGridEditingUnit.Row,true);
                if(Input() is not {} input){dialog.ShowMessage(failure);return;}
                working=true;save.IsEnabled=false;ApplyButtons();
                try
                {
                    var saved=await ExecuteAsync(request with {Action=CustomerLedgerAction.SaveRefundPayment,
                        RefundPayment=command with {PreparationVersion=paymentVersion,Payments=input}},write:true);
                    if(saved?.Outcome==CompanyOutcome.Success) await RefreshAsync();
                    dialog.ShowMessage(saved?.Message??"Payment details could not be saved.");
                }
                finally {working=false;save.IsEnabled=true;ApplyButtons();}
            };
        }
        if(canApprove)
        {
            reapprove=dialog.ActionButton("Record independent approval");
            reapprove.Click+=async (_,_) =>
            {
                if(working || MessageBox.Show(dialog,"Approve this refund under the current policy?","Independent refund approval",
                    MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                working=true;ApplyButtons();
                try
                {
                    var decision=await ExecuteAsync(request with {Action=CustomerLedgerAction.ReapproveRefundPayment,
                        RefundPayment=command with {OperationId=approvalOperation}},write:true);
                    if(decision?.Outcome==CompanyOutcome.Success) await RefreshAsync();
                    dialog.ShowMessage(decision?.Message??"The approval could not be recorded.");
                }
                finally {working=false;ApplyButtons();}
            };
        }
        if(canPost)
        {
            var checkPosting=dialog.ActionButton("Check posting status");
            checkPosting.Click+=async (_,_) =>
            {
                if(working) return;
                working=true;ApplyButtons();
                try
                {
                    var state=await ExecuteAsync(request with {RefundPayment=command},write:true);
                    if(state?.RefundPayment?.OfficialNumber is {} number)
                    {
                        Notice.Text="Refund already recorded as "+number+".";
                        dialog.Close();
                        await LoadRefundRequestsAsync();
                        Notice.Text="Refund already recorded as "+number+".";
                    }
                    else dialog.ShowMessage(state?.Outcome==CompanyOutcome.Success?
                        "No posted number is visible. You can retry the same saved operation.":"Posting status could not be confirmed.");
                }
                finally {working=false;ApplyButtons();}
            };
            post=dialog.ActionButton("Post refund");
            post.Click+=async (_,_) =>
            {
                if(working) return;
                grid.CommitEdit(DataGridEditingUnit.Cell,true);grid.CommitEdit(DataGridEditingUnit.Row,true);
                if(Input() is not {} input || savedInput is null || !input.SequenceEqual(savedInput))
                {dialog.ShowMessage("Save the complete payment details before posting.");return;}
                if(MessageBox.Show(dialog,"Post the entire saved refund plan and issue its official number?",
                    "Confirm refund posting",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                working=true;ApplyButtons();
                try
                {
                    var payout=await ExecuteAsync(request with {Action=CustomerLedgerAction.PostRefundPayment,
                        RefundPayment=command with {PreparationVersion=paymentVersion,OperationId=view.PostingOperationId}},write:true);
                    if(payout?.RefundPayment?.OfficialNumber is {} number)
                    {
                        Notice.Text="Refund recorded as "+number+".";
                        dialog.Close();
                        RefundStatusFilter.SelectedItem="All";
                        await LoadRefundRequestsAsync();
                        Notice.Text="Refund recorded as "+number+".";
                    }
                    else dialog.ShowMessage(payout?.Message??"Refund posting could not complete.");
                }
                finally {working=false;ApplyButtons();}
            };
        }
        grid.CellEditEnding+=(_,_)=>Dispatcher.BeginInvoke(new Action(ApplyButtons));
        items.CollectionChanged+=(_,_)=>ApplyButtons();
        ApplyButtons();
        dialog.ShowDialog();
    }
}
