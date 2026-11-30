namespace GTS.Billing.Application;

public sealed record ReceiptHistoryFilter(DateOnly AsOf,DateOnly? From=null,DateOnly? To=null,Guid? YearId=null,
    string Number="",string Mode="",string Reference="",string Recognition="",string Cheque="",string Allocation="",
    string Reversal="",string Sort="Newest",int Page=0);
public sealed record ReceiptHistoryRow(Guid Id,string Number,DateOnly Date,string Year,string Customer,PostedReceipt Amounts)
{
    public decimal Total=>Amounts.Total;
    public decimal GrossRecognized=>Amounts.Recognized+Amounts.Reversed+Amounts.Returned;
    public decimal NetRecognized=>Amounts.Recognized;
    public decimal Pending=>Amounts.PendingCheque;
    public decimal Allocated=>Amounts.Allocated;
    public decimal Advance=>Amounts.Unallocated;
}
public sealed record ReceiptTimelineItem(string Event,DateOnly Date,decimal Amount,string Reference,
    DateTime? PostedUtc=null,string? Actor=null,string? Reason=null,int Order=0);
public sealed record ReceiptHistoryDetail(ReceiptHistoryRow Header,IReadOnlyList<ReceiptDraftPayment> Payments,
    IReadOnlyList<ReceiptTimelineItem> Timeline,string Notes,string Company,string CustomerCode,
    string CompanyAddress="",string CustomerAddress="",string Registration="",byte[]? Logo=null,
    bool FrozenIdentity=false,DateOnly? AsOf=null);
public sealed record ReceiptHistoryView(IReadOnlyList<ReceiptHistoryRow>? Rows=null,int Count=0,
    PostedReceipt? Totals=null,ReceiptHistoryDetail? Detail=null);
