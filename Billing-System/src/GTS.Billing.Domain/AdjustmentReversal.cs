namespace GTS.Billing.Domain;

public sealed class AdjustmentReversalDraft : CompanyRecord
{
    public Guid AdjustmentId { get; set; }
    public Guid OriginalLedgerId { get; set; }
    public Guid CustomerId { get; set; }
    public Guid FinancialYearId { get; set; }
    public DateOnly EffectiveDate { get; set; }
    public long AmountMinor { get; set; }
    public string Reason { get; set; }="";
    public string Evidence { get; set; }="";
    public string Remarks { get; set; }="";
    public Guid CreatedBy { get; set; }
    public Guid UpdatedBy { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public sealed class AdjustmentReversalDecision
{
    public Guid Id { get; set; }
    public Guid DraftId { get; set; }
    public long Version { get; set; }
    public string Kind { get; set; }="";
    public string State { get; set; }="";
    public string EvidenceJson { get; set; }="";
    public string Reason { get; set; }="";
    public Guid ActorId { get; set; }
    public DateTime PostedUtc { get; set; }
}

public sealed class PostedAdjustmentReversal
{
    public Guid DraftId { get; set; }
    public Guid CompanyId { get; set; }
    public Guid LedgerEntryId { get; set; }
    public Guid OperationId { get; set; }
    public long RequestVersion { get; set; }
    public string InternalReference { get; set; }="";
    public string PolicyEvidence { get; set; }="";
    public Guid ActorId { get; set; }
    public DateTime PostedUtc { get; set; }
}
