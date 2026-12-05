using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using GTS.Billing.Application;
using GTS.Billing.Domain;

namespace GTS.Billing.Presentation.Wpf;

internal sealed class SalesInvoiceAddressCards
{
    private readonly MeasureEditorDialog owner;
    private readonly ComboBox customer;
    private readonly ComboBox bill;
    private readonly ComboBox ship;
    private readonly CheckBox sameAddress=new() {Content="Shipping address same as billing",
        VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(8,5,0,5)};
    private readonly StackPanel shippingSection=new();
    private readonly TextBlock billText=new() {TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock shipText=new() {TextWrapping=TextWrapping.Wrap};
    private readonly StackPanel billEditor=new(),shipEditor=new();
    private readonly Dictionary<bool,(Guid? Id,Control[] Fields)> inlineEditors=new();
    private bool? editingBilling;
    internal bool IsEditing=>editingBilling.HasValue;
    private bool customerWasEnabled;
    private readonly NoticeBanner notice=new() {Margin=new Thickness(0,6,0,0)};
    private readonly Button billEdit=new() {Content="Edit Address",HorizontalAlignment=HorizontalAlignment.Left};
    private readonly Button shipEdit=new() {Content="Edit Address",HorizontalAlignment=HorizontalAlignment.Left};
    private readonly MasterSearch loading=new();
    private readonly Func<Guid,CancellationToken,Task<SalesResult>> load;
    private readonly Func<Guid,long,CustomerAddressDraft,Guid?,CancellationToken,Task<CustomerResult>> save;
    private readonly bool canEdit;
    private readonly SalesFormConfiguration form;
    private SalesCustomerAddresses? current;

    internal Guid? BillingId=>(bill.SelectedItem as SalesChoice)?.Id;
    internal bool ShippingSameAsBilling=>sameAddress.IsChecked==true;
    internal Guid? ShippingId=>ShippingSameAsBilling?BillingId:(ship.SelectedItem as SalesChoice)?.Id;
    internal Control BillingField=>bill;
    internal Control ShippingField=>ship;
    internal Panel Section {get;}
    internal bool IsLoading {get;private set;}
    internal event Action? Changed;

    internal SalesInvoiceAddressCards(MeasureEditorDialog owner,ComboBox customer,Guid? savedBill,Guid? savedShip,
        Func<Guid,CancellationToken,Task<SalesResult>> load,
        Func<Guid,long,CustomerAddressDraft,Guid?,CancellationToken,Task<CustomerResult>> save,bool canEdit,SalesFormConfiguration form,
        bool shippingSameAsBilling)
    {
        this.owner=owner;this.customer=customer;this.load=load;this.save=save;this.canEdit=canEdit;this.form=form;
        var billingSelection=new WrapPanel();
        var billingSection=new StackPanel();
        sameAddress.IsChecked=shippingSameAsBilling;
        bill=owner.Choice<SalesChoice>("Saved billing address",[],null,nameof(SalesChoice.Label),billingSelection,searchable:true);
        bill.Width=300;
        shippingSection.Children.Add(Heading(form.Field("ShippingDetails").Label));
        ship=owner.Choice<SalesChoice>("Saved shipping address",[],null,nameof(SalesChoice.Label),shippingSection,searchable:true);
        ship.MaxWidth=300;
        ship.HorizontalAlignment=HorizontalAlignment.Left;
        ship.MinWidth=220;
        owner.ConfigureField(bill,form.Field("BillingAddressId"),form.Rules.ContainsKey("BillingAddressId"));
        owner.ConfigureField(ship,form.Field("ShippingAddressId"),form.Rules.ContainsKey("ShippingAddressId"));
        owner.UseHorizontalLabel(bill,136);
        owner.UseHorizontalLabel(ship,136);
        billingSelection.Children.Add(sameAddress);
        billingSection.Children.Add(Heading(form.Field("BillingDetails").Label));
        billingSection.Children.Add(billText);
        billingSection.Children.Add(billEdit);
        billingSection.Children.Add(billEditor);
        shippingSection.Children.Add(shipText);
        shippingSection.Children.Add(shipEdit);
        shippingSection.Children.Add(shipEditor);
        foreach(var button in new[]{billEdit,shipEdit}) button.Margin=new Thickness(0,7,7,0);
        billEdit.Visibility=form.Field("EditBilling").Visible?Visibility.Visible:Visibility.Collapsed;
        shipEdit.Visibility=form.Field("EditShipping").Visible?Visibility.Visible:Visibility.Collapsed;
        Section=new StackPanel {Children={billingSelection,billingSection,shippingSection,notice}};
        customer.SelectionChanged+=(_,_)=>Reload(null,null);
        bill.SelectionChanged+=(_,_)=>{Render();if(!IsLoading) Changed?.Invoke();};
        ship.SelectionChanged+=(_,_)=>{Render();if(!IsLoading) Changed?.Invoke();};
        sameAddress.Checked+=(_,_)=>ToggleShipping();
        sameAddress.Unchecked+=(_,_)=>ToggleShipping();
        billEdit.Click+=(_,_)=>Edit(true);
        shipEdit.Click+=(_,_)=>Edit(false);
        owner.Loaded+=(_,_)=>Reload(savedBill,savedShip);
        owner.Closed+=(_,_)=>loading.Cancel();
        Render();
    }

    private void ToggleShipping()
    {
        owner.MarkChanged();
        Render();
        Changed?.Invoke();
    }

    private static Border Heading(string title)
    {
        var heading=new Border {Child=new TextBlock {Text=title,FontWeight=FontWeights.SemiBold},
            BorderThickness=new Thickness(0,0,0,1),Padding=new Thickness(0,4,0,4),Margin=new Thickness(0,2,0,5)};
        heading.SetResourceReference(Border.BorderBrushProperty,"Palette.GridLine");
        return heading;
    }

    private void Reload(Guid? preferredBill,Guid? preferredShip,string? savedMessage=null)
    {
        loading.Cancel();
        current=null;
        var customerId=(customer.SelectedItem as SalesChoice)?.Id;
        IsLoading=customerId.HasValue;
        SearchableComboBox.SetSource(bill,Array.Empty<SalesChoice>());
        SearchableComboBox.SetSource(ship,Array.Empty<SalesChoice>());
        notice.Text="";
        Render();
        if(customerId is not Guid id){Changed?.Invoke();return;}
        _=loading.ScheduleAsync(false,()=>false,async ct=>
        {
            var result=await load(id,ct);
            if(ct.IsCancellationRequested || (customer.SelectedItem as SalesChoice)?.Id!=id) return;
            current=result.CustomerAddresses;
            if(current is null)
            {
                notice.Kind=NoticeKind.Error;
                notice.Text=savedMessage is null?SalesInvoiceViewModel.Error(result):savedMessage+" Reload the customer to see it.";
            }
            else
            {
                Select(bill,true,preferredBill);
                Select(ship,false,ShippingSameAsBilling?null:preferredShip);
                if(savedMessage is not null){notice.Kind=NoticeKind.Success;notice.Text=savedMessage;}
            }
            IsLoading=false;
            Render();
            Changed?.Invoke();
        });
    }

    private void Select(ComboBox combo,bool billing,Guid? preferred)
    {
        var available=current!.Addresses.Where(a=>a.AddressType=="Both" || a.AddressType==(billing?"Billing":"Shipping")).ToArray();
        var choices=available.Select(a=>new SalesChoice(a.Id!.Value,a.Label+" · "+a.City)).ToArray();
        SearchableComboBox.SetSource(combo,choices);
        var selected=available.FirstOrDefault(x=>x.Id==preferred && preferred.HasValue)??
            available.FirstOrDefault(x=>billing?x.IsDefaultBilling:x.IsDefaultShipping)??
            (available.Length==1?available[0]:null);
        combo.SelectedItem=choices.FirstOrDefault(x=>x.Id==selected?.Id);
    }

    private CustomerAddressDraft? Address(bool billing)=>
        current?.Addresses.FirstOrDefault(a=>a.Id==(billing?BillingId:(ship.SelectedItem as SalesChoice)?.Id));

    private void Render()
    {
        var billing=Address(true);var shipping=Address(false);
        RenderInline(true,billing);
        if(ShippingSameAsBilling) ClearEditor(false); else RenderInline(false,shipping);
        shippingSection.Visibility=ShippingSameAsBilling?Visibility.Collapsed:Visibility.Visible;
        sameAddress.IsEnabled=!IsEditing;
        billText.Text=Describe(billing,"billing");
        shipText.Text=Describe(shipping,"shipping");
        bill.IsEnabled=ship.IsEnabled=current is not null && !IsLoading && !IsEditing;
        billEdit.IsEnabled=shipEdit.IsEnabled=canEdit && current is not null && !IsLoading && !IsEditing;
        billEdit.Content=billing is null?"Add Address":form.Caption("EditBilling","Edit Address");
        shipEdit.Content=shipping is null?"Add Address":form.Caption("EditShipping","Edit Address");
        billEdit.Visibility=billing is null && form.Field("EditBilling").Visible?Visibility.Visible:Visibility.Collapsed;
        shipEdit.Visibility=shipping is null && form.Field("EditShipping").Visible?Visibility.Visible:Visibility.Collapsed;
        billEditor.IsEnabled=editingBilling!=false;
        shipEditor.IsEnabled=editingBilling!=true;
    }

    private void RenderInline(bool billing,CustomerAddressDraft? address)
    {
        if(IsEditing) return;
        var summary=billing?billText:shipText;
        var show=canEdit && address is not null && !IsLoading &&
            form.Field(billing?"EditBilling":"EditShipping").Visible;
        if(inlineEditors.TryGetValue(billing,out var existing) && (!show || existing.Id!=address?.Id))
            ClearEditor(billing);
        summary.Visibility=show?Visibility.Collapsed:Visibility.Visible;
        if(show && !inlineEditors.ContainsKey(billing)) Edit(billing,inline:true);
    }

    private void ClearEditor(bool billing)
    {
        if(inlineEditors.Remove(billing,out var prior)) owner.RemoveEditorFields(prior.Fields);
        (billing?billEditor:shipEditor).Children.Clear();
    }

    private string Describe(CustomerAddressDraft? address,string side)
    {
        if(IsLoading) return "Loading saved addresses…";
        if(current is null) return "Select a customer to see saved addresses.";
        if(address is null) return "Select or add a "+side+" address.";
        var state=address.StateName??(address.StateCode is { } code?CompanyRules.States.GetValueOrDefault(code,code):null);
        return string.Join(Environment.NewLine,new[]{address.RecipientName,address.Line1,
            address.City,state,address.StateCode,address.PostalCode,
            address.Mobile is {Length:>0} mobile?"Mobile: "+mobile:null,
            current.Pan is {Length:>0} pan?"PAN: "+pan:null,
            form.Field("CustomerGstin").Visible && current.Gstin is {Length:>0} gstin?
                form.Field("CustomerGstin").Label+": "+gstin:null}.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct());
    }

    private void Edit(bool billing,bool inline=false)
    {
        if(!canEdit || IsLoading || IsEditing || current is not { } selected) return;
        var existing=Address(billing);
        var side=billing?"Billing":"Shipping";
        var dedicated=existing?.AddressType==side?existing:null;
        var input=(existing??new CustomerAddressDraft {RecipientName=selected.Name,Label=side}) with
        {
            Id=dedicated?.Id,Version=dedicated?.Version??0,AddressType=side,
            Label=dedicated?.Label??side,
            IsDefaultBilling=false,IsDefaultShipping=false
        };
        var editor=billing?billEditor:shipEditor;
        var summary=billing?billText:shipText;
        Guid? savedBilling=null,savedShipping=null;
        ClearEditor(billing);
        if(!inline) BeginEdit();
        summary.Visibility=Visibility.Collapsed;
        if(existing is {AddressType:"Both"})
            editor.Children.Add(new TextBlock {Text="Saving creates a separate address for this side.",
                TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,8)});
        var fields=new Dictionary<string,Control>();
        var compact=new UniformGrid {Columns=2};
        editor.Children.Add(compact);
        TextBox Field(string property,string label,string? text,int limit)
        {
            var field=owner.Text(label,text,limit,panel:compact);
            fields.Add(property,field);
            return field;
        }
        var recipient=Field(nameof(input.RecipientName),"Recipient name *",input.RecipientName,160);
        var line1=Field(nameof(input.Line1),"Address line 1 *",input.Line1,250);
        var city=Field(nameof(input.City),"City *",input.City,120);
        var states=CompanyRules.States.Select(x=>new SalesChoice(Guid.Empty,x.Value,Code:x.Key)).OrderBy(x=>x.Label).ToArray();
        var state=owner.Choice("Indian state / UT",states,states.FirstOrDefault(x=>x.Code==input.StateCode),
            nameof(SalesChoice.Label),panel:compact,searchable:true);
        fields.Add(nameof(input.StateCode),state);
        var stateCode=owner.Text("State code",input.StateCode,2,locked:true,panel:compact);
        fields.Add("DisplayedStateCode",stateCode);
        fields.Add("DisplayedGstin",owner.Text("GSTIN",selected.Gstin,15,locked:true,panel:compact));
        var postal=Field(nameof(input.PostalCode),"PIN / postal code",input.PostalCode,20);
        fields.Add("DisplayedPan",owner.Text("PAN number",selected.Pan,10,locked:true,panel:compact));
        var mobile=Field(nameof(input.Mobile),"Mobile",input.Mobile,50);
        foreach(var field in fields.Values) owner.UseHorizontalLabel(field);
        var editorActions=new WrapPanel();
        editor.Children.Add(editorActions);
        inlineEditors[billing]=(existing?.Id,fields.Values.ToArray());
        var refreshAfterConflict=false;
        var saveButton=owner.Save(async ()=>
        {
            var proposal=input with {RecipientName=recipient.Text,Line1=line1.Text,City=city.Text,
                StateCode=(state.SelectedItem as SalesChoice)?.Code,
                PostalCode=postal.Text,Mobile=mobile.Text};
            var validated=CustomerRules.ValidateAddress(proposal);
            ApplyErrors(validated.Errors);
            if(validated.Errors.Count>0) return "Correct the highlighted address fields.";
            var verb=proposal.Id.HasValue?"Update":"Add";
            if(MessageBox.Show(owner,$"{verb} this {side.ToLowerInvariant()} address in Customer Master? This saves it immediately.",
                "Confirm customer address",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)
                return "Address was not saved.";
            var result=await save(selected.CustomerId,selected.Version,validated.Value,
                existing is {AddressType:"Both"}?existing.Id:null,CancellationToken.None);
            if(result.Outcome==CustomerOutcome.Success && result.AddressId is Guid id)
            {
                CloseEditor();
                Reload(billing?id:savedBilling,billing?savedShipping:id,side+" address saved to Customer Master.");
                return null;
            }
            refreshAfterConflict=result.Outcome==CustomerOutcome.Conflict;
            if(result.Errors is {Count:>0} errors)
            {
                ApplyErrors(errors);
                return errors.Values.First();
            }
            return result.Outcome switch
            {
                CustomerOutcome.Conflict=>"The customer or address changed. Cancel address edit to reload before trying again.",
                CustomerOutcome.Forbidden=>"Customer View and Edit permissions are required to change the address.",
                CustomerOutcome.SessionRequired=>"Your session expired. Sign in again.",
                CustomerOutcome.CompanyChanged=>"The active company changed. Reopen the invoice.",
                _=>"The address could not be saved."
            };
        },"Save to Customer Master",panel:editorActions);

        void ApplyErrors(IReadOnlyDictionary<string,string> errors)
        {
            Control? first=null;
            foreach(var (key,field) in fields)
            {
                errors.TryGetValue(key,out var error);
                owner.SetFieldError(field,error);
                if(error is not null) first??=field;
            }
            if(first is not null) owner.FocusInvalidField(first);
        }
        var cancel=new Button {Content="Cancel address edit",Margin=new Thickness(4),Padding=new Thickness(9,4,9,4)};
        editorActions.Children.Add(cancel);
        cancel.IsEnabled=!inline;
        if(saveButton is not null) saveButton.IsEnabled=!inline;
        cancel.Click+=(_,_) =>
        {
            if(MessageBox.Show(owner,"Discard changes to this address?","Cancel address edit",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            CloseEditor();
            if(refreshAfterConflict) Reload(savedBilling,savedShipping);
        };
        foreach(var field in fields.Values.OfType<TextBox>().Where(x=>!x.IsReadOnly)) field.TextChanged+=(_,_)=>Edited(field);
        state.SelectionChanged+=(_,_)=>{stateCode.Text=(state.SelectedItem as SalesChoice)?.Code??"";Edited(state);};
        if(!inline){Render();owner.FocusInvalidField(line1);}

        void Edited(Control field)
        {
            owner.SetFieldError(field,null);
            if(!IsEditing) BeginEdit();
            cancel.IsEnabled=true;
            if(saveButton is not null) saveButton.IsEnabled=true;
            Render();
        }

        void BeginEdit()
        {
            customerWasEnabled=customer.IsEnabled;
            savedBilling=BillingId;
            savedShipping=ShippingId;
            editingBilling=billing;
            customer.IsEnabled=false;
        }

        void CloseEditor()
        {
            ClearEditor(billing);
            summary.Visibility=Visibility.Visible;
            customer.IsEnabled=customerWasEnabled;
            editingBilling=null;
            owner.ShowMessage("");
            Render();
            Changed?.Invoke();
        }
    }
}
