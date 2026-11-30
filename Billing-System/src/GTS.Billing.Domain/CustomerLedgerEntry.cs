namespace GTS.Billing.Domain;

public sealed class CustomerLedgerEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CompanyId { get; set; }
    public Guid CustomerId { get; set; }
    public Guid FinancialYearId { get; set; }
    public string Source { get; set; } = "";
    public Guid DocumentId { get; set; }
    public Guid? OriginalId { get; set; }
    public DateOnly EffectiveDate { get; set; }
    public DateOnly? CutoffDate { get; set; }
    public DateTime PostedUtc { get; set; }
    public Guid ActorId { get; set; }
    public long DebitMinor { get; set; }
    public long CreditMinor { get; set; }
    public string Reference { get; set; } = "";
    public string Basis { get; set; } = "";
    public string Notes { get; set; } = "";
}
