using System.Windows;
using System.Windows.Controls;
using GTS.Billing.Application;

namespace GTS.Billing.Presentation.Wpf;

public partial class CustomerLedgerView
{
    private async void OutgoingAccountsClicked(object sender,RoutedEventArgs e)
    {
        if(!access.IsSuperAdmin || access.CurrentCompanyId is not Guid company) return;
        var request=new CustomerLedgerRequest(company,CustomerLedgerAction.OutgoingRefundAccountOptions);
        var response=await ExecuteAsync(request,write:true);
        if(response?.OutgoingAccounts is not {} options)
        {
            if(response is not null) Show(response);
            return;
        }

        var dialog=new MeasureEditorDialog("Outgoing payment accounts",true){Owner=Window.GetWindow(this),Width=880};
        dialog.Text("Company scope",company.ToString(),40,true);
        var accounts=new DataGrid {AutoGenerateColumns=true,IsReadOnly=true,CanUserAddRows=false,MaxHeight=330,
            ItemsSource=options.Accounts};
        accounts.AutoGeneratingColumn+=(_,args)=>args.Cancel=args.PropertyName=="Label";
        dialog.AddField("Canonical accounts and aliases",accounts,null);
        dialog.Text("Account management","Account identity is permanent. Add alternate labels as aliases of the same account.",160,true);
        var enroll=dialog.ActionButton("Enroll account");
        var addAlias=dialog.ActionButton("Add alias");
        async Task RefreshAsync()
        {
            var refreshed=await ExecuteAsync(request,write:true);
            if(refreshed?.OutgoingAccounts is not {} updated)
            {dialog.ShowMessage(refreshed?.Message??"Accounts could not be reloaded.");return;}
            options=updated;
            accounts.ItemsSource=updated.Accounts;
        }
        enroll.Click+=(_,_) =>
        {
            var editor=new MeasureEditorDialog("Enroll outgoing payment account",false){Owner=dialog};
            var issuer=editor.Text("Issuer or provider code",null,80);
            var token=editor.Text("Canonical provider account token",null,120);
            var label=editor.Text("Masked display label",null,80);
            var alias=editor.Text("Initial account alias",null,120);
            var bank=new ComboBox {ItemsSource=options.BankAccounts,DisplayMemberPath=nameof(CustomerLedgerOption.Label)};
            editor.AddField("Existing company bank account (required for transfer or cheque)",bank,null);
            var issuerWide=new CheckBox {Content="Documented issuer-wide transaction identifiers"};
            editor.AddField("Identifier scope",issuerWide,null);
            editor.Text("Provider accounts","Use the existing provider account identifier. Bank-linked accounts use the identity from Company Bank Account.",160,true);
            var save=editor.ActionButton("Enroll");
            save.Click+=async (_,_) =>
            {
                var linked=bank.SelectedItem as CustomerLedgerOption;
                var identityToken=linked is null?token.Text.Trim():"Bank-linked";
                if(string.IsNullOrWhiteSpace(issuer.Text) || string.IsNullOrWhiteSpace(identityToken) ||
                    string.IsNullOrWhiteSpace(label.Text) || string.IsNullOrWhiteSpace(alias.Text))
                {editor.ShowMessage("Enter the issuer, account identity, masked label and initial alias.");return;}
                save.IsEnabled=false;
                try
                {
                    var result=await ExecuteAsync(request with {Action=CustomerLedgerAction.EnrollOutgoingRefundAccount,
                        OutgoingAccount=new(issuer.Text.Trim(),identityToken,label.Text.Trim(),alias.Text.Trim(),
                            issuerWide.IsChecked==true,linked?.Id)},write:true);
                    if(result?.Outcome!=CompanyOutcome.Success)
                    {editor.ShowMessage(result?.Message??"Account enrollment could not complete.");return;}
                    editor.Close();
                    await RefreshAsync();
                    dialog.ShowMessage(result.Message??"Account enrolled.");
                }
                finally {save.IsEnabled=true;}
            };
            editor.ShowDialog();
        };
        addAlias.Click+=(_,_) =>
        {
            if(accounts.SelectedItem is not OutgoingRefundAccountChoice selected)
            {dialog.ShowMessage("Select the canonical account that owns the new alias.");return;}
            var editor=new MeasureEditorDialog("Add outgoing account alias",false){Owner=dialog};
            editor.Text("Canonical account",selected.Label,180,true);
            var alias=editor.Text("New alias",null,120);
            var save=editor.ActionButton("Add alias");
            save.Click+=async (_,_) =>
            {
                if(string.IsNullOrWhiteSpace(alias.Text)){editor.ShowMessage("Enter an alias.");return;}
                save.IsEnabled=false;
                try
                {
                    var result=await ExecuteAsync(request with {Action=CustomerLedgerAction.AddOutgoingRefundAccountAlias,
                        OutgoingAlias=new(selected.Id,alias.Text.Trim())},write:true);
                    if(result?.Outcome!=CompanyOutcome.Success)
                    {editor.ShowMessage(result?.Message??"The alias could not be saved.");return;}
                    editor.Close();
                    await RefreshAsync();
                    dialog.ShowMessage(result.Message??"Alias added.");
                }
                finally {save.IsEnabled=true;}
            };
            editor.ShowDialog();
        };
        dialog.ShowDialog();
    }

    private async Task EditOutgoingPaymentAsync(Window owner,RefundPaymentEditorRow line)
    {
        if(access.CurrentCompanyId is not Guid company) return;
        var options=await ExecuteAsync(new(company,CustomerLedgerAction.OutgoingRefundAccountOptions),write:true);
        var cheque=line.Mode=="Cheque";
        var bankRequired=cheque || line.Mode=="Bank Transfer";
        var choices=options?.OutgoingAccounts?.Accounts.Where(x=>!bankRequired || x.BankLinked)
            .GroupBy(x=>x.Id).Select(group=>group.FirstOrDefault(x=>x.Alias==line.Identity?.AccountAlias)??group.First())
            .ToArray()??[];
        if(choices.Length==0)
        {
            if(owner is MeasureEditorDialog host)
                host.ShowMessage(options?.Outcome==CompanyOutcome.Success
                    ?"No eligible canonical account is enrolled for this payment mode. Ask a Super Admin to open Outgoing payment accounts."
                    :options?.Message??"Canonical accounts could not be loaded.");
            return;
        }
        var dialog=new MeasureEditorDialog(line.Mode+" payment identity",false){Owner=owner};
        var picker=new ComboBox {ItemsSource=choices,DisplayMemberPath=nameof(OutgoingRefundAccountChoice.Label),
            SelectedItem=choices.FirstOrDefault(x=>x.Alias==line.Identity?.AccountAlias)};
        dialog.AddField(cheque?"Canonical issuing account":"Canonical outgoing account",picker,null);
        var transaction=dialog.Text(line.Mode switch
        {
            "Cheque"=>"Cheque number",
            "UPI"=>"Outgoing UPI refund transaction ID",
            "Card Refund"=>"Processor refund transaction ID",
            _=>"Outgoing bank transaction ID"
        },cheque?line.ChequeNumber:line.Identity?.TransactionId,cheque?80:120);
        var chequeDate=cheque?dialog.Text("Cheque date (yyyy-MM-dd)",line.ChequeDate,10):null;
        var original=cheque?null:dialog.Text(line.Mode=="Card Refund"?"Original card payment reference":"Original payment reference (optional)",
            line.Identity?.OriginalPaymentReference,120);
        var evidence=dialog.Text("Supporting record reference",line.Identity?.EvidenceReference,120);
        dialog.Text("Attestation","Enter the reference to the actual outgoing record. Manual entries are operator-attested. Ambiguous matches cannot be cleared here.",180,true);
        var apply=dialog.ActionButton("Apply identity");
        apply.Click+=(_,_) =>
        {
            if(picker.SelectedItem is not OutgoingRefundAccountChoice account || string.IsNullOrWhiteSpace(transaction.Text) ||
                string.IsNullOrWhiteSpace(evidence.Text) || cheque && string.IsNullOrWhiteSpace(chequeDate?.Text) ||
                line.Mode=="Card Refund" && string.IsNullOrWhiteSpace(original?.Text))
            {dialog.ShowMessage("Select a canonical account and complete the instrument, supporting reference and required fields.");return;}
            line.Identity=new(account.Alias,cheque?"":transaction.Text.Trim(),evidence.Text.Trim(),original?.Text.Trim()??"");
            line.IdentityMode=line.Mode;
            line.ChequeNumber=cheque?transaction.Text.Trim():"";
            line.ChequeDate=chequeDate?.Text.Trim()??"";
            dialog.Close();
        };
        dialog.ShowDialog();
    }
}
