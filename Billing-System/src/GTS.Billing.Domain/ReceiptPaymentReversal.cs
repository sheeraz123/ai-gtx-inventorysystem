namespace GTS.Billing.Domain;

public sealed class ReceiptPaymentReversal
{
    public Guid Id {get;set;}
    public Guid CompanyId {get;set;}
    public Guid RecognitionId {get;set;}
    public Guid FinancialYearId {get;set;}
    public long AmountMinor {get;set;}
    public DateOnly EffectiveDate {get;set;}
    public string Reason {get;set;}="";
    public string Reference {get;set;}="";
    public Guid ActorId {get;set;}
    public DateTime PostedUtc {get;set;}
}
