namespace GTS.Billing.Domain;

public sealed class PaymentAllocationEvent
{
    public Guid Id {get;set;}=Guid.NewGuid();
    public Guid CompanyId {get;set;}
    public Guid CustomerId {get;set;}
    public Guid RecognitionId {get;set;}
    public Guid InvoiceId {get;set;}
    public Guid FinancialYearId {get;set;}
    public Guid OperationId {get;set;}
    public Guid? OriginalId {get;set;}
    public int Line {get;set;}
    public long AmountMinor {get;set;}
    public DateOnly EffectiveDate {get;set;}
    public string Method {get;set;}="";
    public string Signature {get;set;}="";
    public string Reason {get;set;}="";
    public Guid ActorId {get;set;}
    public DateTime PostedUtc {get;set;}
}
