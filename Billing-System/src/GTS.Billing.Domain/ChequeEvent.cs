namespace GTS.Billing.Domain;

public sealed class ChequeEvent
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Guid PaymentId { get; set; }
    public Guid FinancialYearId { get; set; }
    public int Step { get; set; }
    public string Kind { get; set; }="";
    public DateOnly EffectiveDate { get; set; }
    public string BankReference { get; set; }="";
    public string Reason { get; set; }="";
    public Guid ActorId { get; set; }
    public DateTime PostedUtc { get; set; }
}
