namespace GTS.Billing.Domain;

public sealed class CustomerReceipt
{
    public Guid DraftId { get; set; }
    public Guid CompanyId { get; set; }
    public Guid CustomerId { get; set; }
    public Guid FinancialYearId { get; set; }
    public Guid NumberLedgerId { get; set; }
    public Guid OperationId { get; set; }
    public long DraftVersion { get; set; }
    public DateOnly Date { get; set; }
    public string Number { get; set; }="";
    public long TotalMinor { get; set; }
    public string Reference { get; set; }="";
    public string Notes { get; set; }="";
    public Guid PostedBy { get; set; }
    public DateTime PostedUtc { get; set; }
}

public sealed class CustomerReceiptPayment
{
    public Guid Id { get; set; }=Guid.NewGuid();
    public Guid CompanyId { get; set; }
    public Guid ReceiptId { get; set; }
    public int Line { get; set; }
    public string Mode { get; set; }="";
    public long AmountMinor { get; set; }
    public DateOnly EffectiveDate { get; set; }
    public string Reference { get; set; }="";
    public string Account { get; set; }="";
    public string ChequeNumber { get; set; }="";
    public DateOnly? ChequeDate { get; set; }
    public string Notes { get; set; }="";
    public string RecognitionPolicy { get; set; }="";
    public string? DuplicateKey { get; set; }
}
