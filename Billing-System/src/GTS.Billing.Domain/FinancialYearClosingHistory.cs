namespace GTS.Billing.Domain;

public sealed class FinancialYearLifecycleOperation
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Guid FinancialYearId { get; set; }
    public string Kind { get; set; } = "";
    public int? CloseRevision { get; set; }
    public Guid? OriginalCloseId { get; set; }
    public long ExpectedYearVersion { get; set; }
    public long ResultingYearVersion { get; set; }
    public Guid ActorId { get; set; }
    public Guid AuditEventId { get; set; }
    public DateTime PostedUtc { get; set; }
    public DateOnly Cutoff { get; set; }
    public DateOnly BusinessDate { get; set; }
    public string? ReadinessEvidence { get; set; }
    public string? AcknowledgmentEvidence { get; set; }
    public string? ReopenReason { get; set; }
    public long? LedgerBalanceMinor { get; set; }
    public long? DebitBalanceMinor { get; set; }
    public long? CreditBalanceMinor { get; set; }
    public long? InvoiceOutstandingMinor { get; set; }
    public long? OpeningMinor { get; set; }
    public long? AdjustmentMinor { get; set; }
    public long? ReceiptAdvanceMinor { get; set; }
    public long? ReconciliationDifferenceMinor { get; set; }
    public int PositionCount { get; set; }
    public string ResultJson { get; set; } = "";
}

public sealed class FinancialYearClosingPosition
{
    public Guid CompanyId { get; set; }
    public Guid FinancialYearId { get; set; }
    public Guid OperationId { get; set; }
    public Guid CustomerId { get; set; }
    public long LedgerBalanceMinor { get; set; }
    public long InvoiceOutstandingMinor { get; set; }
    public long OpeningMinor { get; set; }
    public long AdjustmentMinor { get; set; }
    public long ReceiptAdvanceMinor { get; set; }
    public long ReconciliationDifferenceMinor { get; set; }
}
