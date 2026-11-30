namespace GTS.Billing.Domain;

public sealed class CustomerReceiptDraft : CompanyRecord
{
    public Guid CustomerId { get; set; }
    public Guid FinancialYearId { get; set; }
    public DateOnly Date { get; set; }
    public string Reference { get; set; } = "";
    public string Notes { get; set; } = "";
    public string PaymentsJson { get; set; } = "[]";
    public long TotalMinor { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTime CreatedUtc { get; set; }
    public Guid UpdatedBy { get; set; }
    public DateTime UpdatedUtc { get; set; }
}
