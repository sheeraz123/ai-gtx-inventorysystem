using System.Windows;
using System.Windows.Controls;
using GTS.Billing.Application;
using GTS.Billing.Domain;

namespace GTS.Billing.Presentation.Wpf;

internal static class SalesInvoiceCustomerDialog
{
    internal static SalesChoice? Show(Window owner,bool canEditCredit,
        Func<CustomerDraft,bool,Task<CustomerResult>> create)
    {
        var dialog=new MeasureEditorDialog("New customer",false) {Owner=owner,Title="New customer"};
        var fields=new Dictionary<string,Control>();
        TextBox Text(string key,string label,int length,bool locked=false)
        {
            var field=dialog.Text(label,null,length,locked);
            fields.Add(key,field);
            return field;
        }

        var name=Text(nameof(CustomerDraft.LegalName),"Customer name *",160);
        var recipient=Text("Addresses[0].RecipientName","Recipient name",160);
        var address=Text("Addresses[0].Line1","Address line 1 *",250);
        var city=Text("Addresses[0].City","City *",120);
        var states=CompanyRules.States.Select(pair=>new SalesChoice(Guid.Empty,pair.Value,Code:pair.Key))
            .OrderBy(choice=>choice.Label).ToArray();
        var state=dialog.Choice<SalesChoice>("State / UT *",states,null,nameof(SalesChoice.Label),searchable:true);
        fields.Add("Addresses[0].StateCode",state);
        var stateCode=Text("AddressStateCode","State code",2,locked:true);
        state.SelectionChanged+=(_,_)=>stateCode.Text=(state.SelectedItem as SalesChoice)?.Code??"";
        var postal=Text("Addresses[0].PostalCode","PIN code",20);
        var registration=dialog.Choice("GST registration",CustomerRules.Registrations,"Unregistered");
        fields.Add(nameof(CustomerDraft.RegistrationType),registration);
        var gstin=Text(nameof(CustomerDraft.Gstin),"GSTIN",15);
        var pan=Text(nameof(CustomerDraft.Pan),"PAN number",10);
        var mobile=Text(nameof(CustomerDraft.Mobile),"Mobile",50);
        fields.Add("Addresses[0].Mobile",mobile);
        foreach(var field in fields.Values.Distinct()) dialog.UseHorizontalLabel(field,142);

        dialog.AddSection(new StackPanel {Children={new TextBlock
        {
            Text="This address will be saved as the default for both billing and shipping.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)
        }}});
        var defaults=SettingsDisplay.Current;
        var credit=canEditCredit?new CustomerCreditDraft
        {
            PaymentTerms=defaults.Get(SettingsRegistry.PaymentTerms),
            CreditDays=defaults.Get(SettingsRegistry.CreditDays),
            PurchaseOrderRequired=defaults.Get(SettingsRegistry.RequirePo)
        }:new CustomerCreditDraft();
        SalesChoice? saved=null;
        dialog.Save(async ()=>
        {
            foreach(var field in fields.Values.Distinct()) dialog.SetFieldError(field,null);
            var draft=new CustomerDraft
            {
                LegalName=name.Text,
                RegistrationType=registration.SelectedItem as string??"Unregistered",
                Gstin=gstin.Text,Pan=pan.Text,Mobile=mobile.Text,Credit=credit,
                Addresses=[new CustomerAddressDraft
                {
                    Label="Billing and shipping",AddressType="Both",
                    RecipientName=string.IsNullOrWhiteSpace(recipient.Text)?name.Text:recipient.Text,
                    Line1=address.Text,City=city.Text,StateCode=(state.SelectedItem as SalesChoice)?.Code,
                    PostalCode=postal.Text,Mobile=mobile.Text,IsDefaultBilling=true,IsDefaultShipping=true
                }]
            };
            var result=await create(draft,false);
            if(result.Outcome==CustomerOutcome.DuplicateWarning)
            {
                var matches=string.Join(Environment.NewLine,(result.Warnings??[]).Select(match=>
                    $"{match.Code} — {match.Name} ({string.Join(", ",match.Reasons)})"));
                if(MessageBox.Show(dialog,"Possible duplicate customers were found. Save a new customer anyway?"+
                    Environment.NewLine+matches,"Confirm new customer",MessageBoxButton.YesNo,
                    MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)
                    return "Customer creation canceled.";
                result=await create(draft,true);
            }
            if(result.Outcome==CustomerOutcome.Success && result.Detail is { } detail)
            {
                saved=new SalesChoice(detail.Id,$"{detail.Draft.Code} — {detail.Draft.LegalName}",
                    PurchaseOrderRequired:detail.Draft.Credit.PurchaseOrderRequired);
                return null;
            }
            if(result.Errors is {Count:>0} errors)
            {
                foreach(var field in errors.Where(item=>fields.ContainsKey(item.Key)).GroupBy(item=>fields[item.Key]))
                    dialog.SetFieldError(field.Key,string.Join(" ",field.Select(item=>item.Value).Distinct()));
                return errors.Values.First();
            }
            return result.Outcome switch
            {
                CustomerOutcome.Forbidden=>"Customer View and Create permissions are required.",
                CustomerOutcome.CompanyChanged or CustomerOutcome.NoCompany=>"The active company changed. Reopen the invoice.",
                CustomerOutcome.SessionRequired=>"Your session expired. Sign in again.",
                CustomerOutcome.Conflict=>"Customer Master changed while saving. Review the details and try again.",
                _=>"The customer could not be saved."
            };
        },"Save & select",primary:true,icon:"\uE74E");
        dialog.Loaded+=(_,_)=>name.Focus();
        dialog.ShowDialog();
        return saved;
    }
}
