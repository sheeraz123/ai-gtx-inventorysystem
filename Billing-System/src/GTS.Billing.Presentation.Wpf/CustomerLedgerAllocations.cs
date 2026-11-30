using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using GTS.Billing.Application;

namespace GTS.Billing.Presentation.Wpf;

public partial class CustomerLedgerView
{
    private bool MayAllocate(string permission)=>access.CanNavigate("customer-ledger") &&
        access.Allows("CustomerAllocation."+permission);
    private bool MayReadAllocation=>MayAllocate("ViewAdvance") && MayAllocate("ViewOutstanding");
    private bool MayUseAllocation=>MayAllocate("View") && (MayReadAllocation || MayAllocate("ViewHistory"));

    private sealed record AllocationSourceChoice(string Label,Guid? ReceiptId=null,Guid? RecognitionId=null);
    private sealed class AllocationEditor(AllocationInvoice invoice)
    {
        public AllocationInvoice Invoice {get;}=invoice;
        public string Amount {get;set;}="";
    }

    private CustomerLedgerRequest? AllocationContext(CustomerLedgerAction action)
    {
        if(busy || access.CurrentCompanyId is not Guid company) return null;
        if(selected is null || DateValue(AllocationDate) is not DateOnly date)
        {Notice.Text="Select a customer and effective date.";return null;}
        if(FilterAllocationYear.IsChecked==true && Year.SelectedItem is not CustomerLedgerOption)
        {Notice.Text="Select an invoice financial year or clear its filter.";return null;}
        return new(company,action,CustomerId:selected.Id,Allocation:new(date,
            InvoiceYearId:FilterAllocationYear.IsChecked==true?(Year.SelectedItem as CustomerLedgerOption)?.Id:null,
            InvoiceSearch:AllocationInvoiceSearch.Text));
    }

    private async void LoadAllocationClicked(object sender,RoutedEventArgs e)=>await LoadAllocationAsync();
    private async Task LoadAllocationAsync()
    {
        if(!MayReadAllocation || AllocationContext(CustomerLedgerAction.AllocationOptions) is not { } request) return;
        var result=await ExecuteAsync(request,write:true);
        if(result is null) return;
        Show(result);
        AllocationGrid.ItemsSource=result.Allocation?.Invoices?.Select(x=>new AllocationEditor(x)).ToArray();
        var sources=new List<AllocationSourceChoice> {new("All available advance")};
        if(result.Allocation?.Funds is { } funds)
        {
            sources.AddRange(funds.GroupBy(x=>new {x.ReceiptId,x.Receipt}).Select(x=>
                new AllocationSourceChoice($"{x.Key.Receipt} · ₹{x.Sum(line=>line.Available):N2} available",x.Key.ReceiptId)));
            sources.AddRange(funds.Select(x=>new AllocationSourceChoice(x.Label,x.ReceiptId,x.RecognitionId)));
        }
        AllocationSource.ItemsSource=sources;
        AllocationSource.SelectedIndex=0;
        AllocationAvailable.Text=result.Allocation is { } view?
            $"Recognized ₹{view.Recognized:N2}   |   Allocated ₹{view.Allocated:N2}   |   Known available advance ₹{view.Available:N2}":"";
    }

    private async void PreviewAllocationClicked(object sender,RoutedEventArgs e)
    {
        if(!MayReadAllocation || AllocationContext(CustomerLedgerAction.PreviewAllocation) is not { } request) return;
        if(!AllocationGrid.CommitEdit(DataGridEditingUnit.Cell,true) || !AllocationGrid.CommitEdit(DataGridEditingUnit.Row,true)) return;
        var method=(AllocationMethod.SelectedItem as ComboBoxItem)?.Content as string??"FIFO";
        var source=AllocationSource.SelectedItem as AllocationSourceChoice;
        decimal? cap=null;
        if(!string.IsNullOrWhiteSpace(AllocationLimit.Text))
        {
            if(!decimal.TryParse(AllocationLimit.Text,NumberStyles.Number,CultureInfo.CurrentCulture,out var value))
            {Notice.Text="Enter a valid amount limit.";return;}
            cap=value;
        }
        var targets=new List<AllocationTarget>();
        if(method=="Manual")
        {
            foreach(var row in AllocationGrid.Items.OfType<AllocationEditor>().Where(x=>!string.IsNullOrWhiteSpace(x.Amount)))
            {
                if(!decimal.TryParse(row.Amount,NumberStyles.Number,CultureInfo.CurrentCulture,out var amount) || amount<=0)
                {Notice.Text=$"Enter a positive amount for invoice {row.Invoice.Number}, or clear its amount.";return;}
                targets.Add(new(row.Invoice.Id,amount));
            }
        }
        var input=request.Allocation! with {Method=method,Limit=cap,Targets=targets,ReceiptId=source?.ReceiptId,
            RecognitionId=source?.RecognitionId};
        var result=await ExecuteAsync(request with {Allocation=input},write:true);
        if(result?.Allocation?.Lines is not { } lines)
        {if(result is not null) Show(result);return;}
        var canPost=MayAllocate("Post");
        var dialog=new MeasureEditorDialog("Payment allocation preview",!canPost){Owner=Window.GetWindow(this),Width=760};
        dialog.Text("Company and customer",$"{ReceiptCompanyCaption?.Invoke()} · {selected?.Label}",250,true);
        dialog.Text("Effective date and method",$"{input.Date:dd MMM yyyy} · {input.Method}",100,true);
        dialog.Text("Totals",$"Allocate ₹{lines.Sum(x=>x.Amount):N2} · Remaining selected advance ₹{result.Allocation.Available:N2}",160,true);
        var grid=new DataGrid {ItemsSource=lines,AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,Height=260};
        AddAllocationColumn(grid,"Receipt","Receipt");AddAllocationColumn(grid,"Invoice","Invoice");
        AddAllocationColumn(grid,"Allocate (₹)","Amount","N2");
        dialog.AddCard("Allocation by receipt and invoice",grid);
        var committed=false;
        var operation=Guid.NewGuid();
        if(canPost) dialog.Save(async ()=>
        {
            var posted=await ExecuteAsync(request with {Action=CustomerLedgerAction.PostAllocation,
                Allocation=input with {OperationId=operation,Confirmation=result.Allocation.Confirmation}},write:true);
            if(posted?.Outcome!=CompanyOutcome.Success) return posted?.Message??"The allocation did not complete.";
            committed=true;Show(posted);return null;
        },"Post allocation",primary:true);
        dialog.ShowDialog();
        if(committed) await LoadAllocationAsync();
    }

    private async void AllocationHistoryClicked(object sender,RoutedEventArgs e)
    {
        if(!MayAllocate("ViewHistory") || AllocationContext(CustomerLedgerAction.AllocationHistory) is not { } request) return;
        var response=await ExecuteAsync(request,write:true);
        if(response?.Allocation?.History is not { } entries)
        {if(response is not null) Show(response);return;}
        var canReverse=MayAllocate("Reverse");
        var dialog=new MeasureEditorDialog("Allocation history",!canReverse){Owner=Window.GetWindow(this),Width=960};
        var grid=new DataGrid {ItemsSource=entries,AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,Height=260};
        AddAllocationColumn(grid,"Receipt","Receipt");AddAllocationColumn(grid,"Invoice","Invoice");
        AddAllocationColumn(grid,"Effective","Date");AddAllocationColumn(grid,"Method","Method");
        AddAllocationColumn(grid,"Amount (₹)","Amount","N2");AddAllocationColumn(grid,"Reversible (₹)","Reversible","N2");
        AddAllocationColumn(grid,"Reason","Reason");AddAllocationColumn(grid,"Posted by","Actor");
        AddAllocationColumn(grid,"Posted (UTC)","PostedUtc");
        dialog.AddCard("Posted allocations and reversals",grid);
        if(canReverse)
        {
            var date=dialog.Date("Reversal effective date *",DateValue(AllocationDate));
            var amount=dialog.Text("Reversal amount (₹) *","",32);
            var reason=dialog.Text("Reason *","",500);
            var operation=Guid.NewGuid();
            dialog.Save(async ()=>
            {
                if(grid.SelectedItem is not AllocationHistory {Reversible:>0} original ||
                    DateValue(date) is not DateOnly effective ||
                    !decimal.TryParse(amount.Text,NumberStyles.Number,CultureInfo.CurrentCulture,out var value))
                    return "Select an allocation, enter a reversal amount, and choose the effective date.";
                if(MessageBox.Show(dialog,$"Reverse ₹{value:N2} from {original.Receipt} to {original.Invoice} effective {effective:dd MMM yyyy}?",
                    "Confirm allocation reversal",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)
                    return "No reversal was posted.";
                var posted=await ExecuteAsync(request with {Action=CustomerLedgerAction.ReverseAllocation,
                    Allocation=new(effective,Limit:value,OperationId:operation,ReverseId:original.Id,Reason:reason.Text)},write:true);
                if(posted?.Outcome!=CompanyOutcome.Success) return posted?.Message??"The reversal did not complete.";
                Show(posted);return null;
            },"Reverse selected allocation",primary:true);
        }
        dialog.ShowDialog();
        if(canReverse && MayReadAllocation) await LoadAllocationAsync();
    }

    private static void AddAllocationColumn(DataGrid grid,string title,string binding,string? format=null) =>
        grid.Columns.Add(new DataGridTextColumn {Header=title,Binding=new Binding(binding){StringFormat=format}});
}
