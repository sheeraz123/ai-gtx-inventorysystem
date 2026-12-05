using System.IO;
using System.Windows;
using System.Windows.Controls;
using GTS.Billing.Application;
using Microsoft.Win32;

namespace GTS.Billing.Presentation.Wpf;

public partial class CustomerLedgerView
{
    private static (DateOnly From,DateOnly To) LedgerDateRange(DateOnly? from,DateOnly? to,DateOnly defaultTo)
    {
        var through=to??defaultTo;
        var days=SettingsDisplay.Current.Get(SettingsRegistry.LedgerDownloadDays)-1;
        return (from??through.AddDays(-Math.Min(through.DayNumber,days)),through);
    }

    private (DateOnly From,DateOnly To) StatementDateRange()
    {
        var year=Year.SelectedItem as CustomerLedgerOption;
        var today=DateOnly.FromDateTime(DateTime.Today);
        var defaultTo=year?.End is DateOnly end && end<today?end:today;
        if(year?.Start is DateOnly futureStart && defaultTo<futureStart) defaultTo=futureStart;
        var explicitFrom=DateValue(FromDate);
        var range=LedgerDateRange(explicitFrom,DateValue(AsOf),defaultTo);
        return explicitFrom is null && year?.Start is DateOnly start && range.From<start?(start,range.To):range;
    }

    private async void DownloadStatementClicked(object sender,RoutedEventArgs e)
    {
        if(busy || Request(CustomerLedgerAction.Statement) is not { } request) return;
        var (from,to)=StatementDateRange();
        var source=StatementSource.SelectedItem as string;
        var customer=selected?.Label??"";
        var result=await ExecuteAsync(request with {From=from,AsOf=to},write:true);
        if(result is null) return;
        if(result.Outcome!=CompanyOutcome.Success || result.Lines is null){Show(result);return;}
        var rows=result.Lines.Where(line=>source is null or AllLedgerSources || line.Source==source)
            .Select(line=>new object[] {line.Date,line.Reference,line.PaymentMode??"",line.ChequeNumber??"",line.Source,
                line.Debit,line.Credit,line.BalanceDisplay.Length==0?"Unavailable":line.BalanceDisplay});
        await SaveLedgerDownload("customer-statement","Customer statement",from,to,
            ["Effective date","Reference","Payment mode","Cheque no.","Source","Debit (INR)","Credit (INR)","Balance (INR)"],rows,
            [["Customer",customer],["Source filter",source??AllLedgerSources],
             ["Opening balance",Balance(result.Opening)],["Closing balance",Balance(result.Balance)],
             ["Statement warning",result.Message??""]]);
    }

    private async void DownloadIncomingChequesClicked(object sender,RoutedEventArgs e)
    {
        if(busy || !MayCheque("View") || access.CurrentCompanyId is not Guid company) return;
        var (from,to)=LedgerDateRange(DateValue(ChequeFrom),DateValue(ChequeTo),DateOnly.FromDateTime(DateTime.Today));
        var status=(ChequeStatus.SelectedItem as ComboBoxItem)?.Content as string;
        var result=await ExecuteAsync(new(company,CustomerLedgerAction.DownloadCheques,CustomerId:selected?.Id,
            Cheques:new(from,to,status is null or "All"?"":status,ChequeReceiptFilter.Text,ChequeNumberFilter.Text,ChequeBankFilter.Text)),
            write:true);
        if(result is null) return;
        if(result.Outcome!=CompanyOutcome.Success || result.Cheques is null){Show(result);return;}
        await SaveLedgerDownload("incoming-cheques","Incoming cheques",from,to,
            ["Cheque date","Cheque no.","Customer","Receipt no.","Amount (INR)","Status","Status date"],
            result.Cheques.Select(row=>new object[] {row.Date,row.Number,row.Customer,row.Receipt,row.Amount,row.Status,(object?)row.StatusDate??""}));
    }

    private async void DownloadOutgoingChequesClicked(object sender,RoutedEventArgs e)
    {
        if(busy || !MayRefundInstrument("View") ||
            Request(CustomerLedgerAction.RefundCheques,customerRequired:false) is not { } request) return;
        var (from,to)=LedgerDateRange(DateValue(RefundChequeFrom),DateValue(RefundChequeTo),DateOnly.FromDateTime(DateTime.Today));
        var status=RefundChequeStatus.SelectedItem as string;
        var result=await ExecuteAsync(request with {RefundChequeFilter=new(RefundChequeAccount.Text,RefundChequeNumber.Text,
            RefundChequeRefund.Text,status is null or "All"?"":status,from,to)},write:true);
        if(result is null) return;
        if(result.Outcome!=CompanyOutcome.Success || result.RefundCheques is null){Show(result);return;}
        await SaveLedgerDownload("outgoing-cheques","Outgoing cheques",from,to,
            ["Cheque date","Cheque no.","Customer","Refund no.","Amount (INR)","Status","Recognition date"],
            result.RefundCheques.Select(row=>new object[] {(object?)row.ChequeDate??"",row.Number,row.Customer,row.RefundNumber,
                row.Amount,row.Status,(object?)row.RecognizedDate??""}));
    }

    private async Task SaveLedgerDownload(string name,string title,DateOnly from,DateOnly to,object[] headers,
        IEnumerable<object[]> rows,IReadOnlyList<object[]>? metadata=null)
    {
        var dialog=new SaveFileDialog {FileName=$"{name}-{from:yyyy-MM-dd}-to-{to:yyyy-MM-dd}",
            Filter="Excel workbook (*.xlsx)|*.xlsx|CSV file (*.csv)|*.csv",AddExtension=true};
        if(dialog.ShowDialog(Window.GetWindow(this))!=true) return;
        var company=ReceiptCompanyCaption?.Invoke()??"";
        List<object[]> records=[["Company",company],["From",from],["Through",to]];
        if(metadata is not null) records.AddRange(metadata);
        records.Add(headers);
        try
        {
            var xlsx=dialog.FilterIndex==1;
            await Task.Run(()=>ReceiptHistoryExport.WriteTable(dialog.FileName,title,records.Concat(rows),xlsx));
            Notice.Text="Success — Download saved.";
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException)
        {Notice.Text="Error — Could not save the download. Choose a writable file location.";}
    }
}
