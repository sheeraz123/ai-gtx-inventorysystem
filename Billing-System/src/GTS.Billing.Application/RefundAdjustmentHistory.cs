namespace GTS.Billing.Application;

public sealed record FinancialHistoryFilter(DateOnly AsOf, DateOnly? From=null, DateOnly? To=null,
    DateTime? PostedFromUtc=null, DateTime? PostedToUtc=null, string Type="", string Reference="", string PaymentMode="",
    string Instrument="", string Invoice="", string Category="", string Status="", string Sort="Newest", int Page=0,int PageSize=25);

public sealed record FinancialHistoryAmounts(long Original=0,long Gross=0,long Reversed=0,long Pending=0,
    long Scheduled=0,long Released=0,long Encumbered=0,long Committed=0,long Reversible=0)
{
    public long Net=>checked(Gross-Reversed);
    public static FinancialHistoryAmounts operator +(FinancialHistoryAmounts a,FinancialHistoryAmounts b)=>checked(new(
        a.Original+b.Original,a.Gross+b.Gross,a.Reversed+b.Reversed,a.Pending+b.Pending,a.Scheduled+b.Scheduled,
        a.Released+b.Released,a.Encumbered+b.Encumbered,a.Committed+b.Committed,a.Reversible+b.Reversible));
}

public sealed record FinancialHistoryRow(Guid Id,string Type,string Number,string Customer,string Year,DateOnly EffectiveDate,
    DateTime? PostedUtc,string Status,FinancialHistoryAmounts Amounts)
{
    public decimal Original=>Amounts.Original/100m;
    public decimal Net=>Amounts.Net/100m;
}

public sealed record FinancialHistoryEvent(Guid Id,Guid? OriginalId,string Kind,DateOnly Date,long AmountMinor,
    string Reference,DateTime? PostedUtc=null,string? Reason=null, DateOnly? OffsetDate=null,string? Evidence=null);

public sealed record FinancialHistoryIdentity(string Company,string LegalName,string CompanyAddress,string Registration,
    string Customer,string CustomerCode,string CustomerAddress,string DocumentJson,byte[]? Logo);

public sealed record FinancialHistoryDetail(FinancialHistoryRow Header,DateOnly AsOf,FinancialHistoryIdentity? Identity,
    IReadOnlyList<FinancialHistoryEvent> Events);

public sealed record FinancialHistoryResult(IReadOnlyList<FinancialHistoryRow>? Rows=null,int Count=0,
    IReadOnlyDictionary<string,FinancialHistoryAmounts>? Totals=null,FinancialHistoryDetail? Detail=null,
    IReadOnlyList<FinancialHistoryDetail>? Details=null);
