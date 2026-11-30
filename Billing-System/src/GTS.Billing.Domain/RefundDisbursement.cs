namespace GTS.Billing.Domain;

public sealed class RefundPaymentPreparation
{
    public Guid DraftId { get; set; }
    public long Version { get; set; }
    public Guid? PostingOperationId { get; set; }
    public long? PostingRequestVersion { get; set; }
    public string PaymentJson { get; set; }="";
    public Guid ActorId { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public sealed class CustomerPostedRefund
{
    public Guid DraftId { get; set; }
    public Guid CompanyId { get; set; }
    public Guid NumberLedgerId { get; set; }
    public Guid OperationId { get; set; }
    public Guid ActorId { get; set; }
    public long RequestVersion { get; set; }
    public long PreparationVersion { get; set; }
    public string Number { get; set; }="";
    public string PolicyEvidence { get; set; }="";
    public DateTime PostedUtc { get; set; }
}

public sealed class RefundPaymentLine
{
    public Guid Id { get; set; }
    public Guid DraftId { get; set; }
    public Guid CompanyId { get; set; }
    public int Line { get; set; }
    public long AmountMinor { get; set; }
    public DateOnly EffectiveDate { get; set; }
    public string Mode { get; set; }="";
    public string Account { get; set; }="";
    public string Reference { get; set; }="";
    public string Remarks { get; set; }="";
    public Guid? OutgoingAccountId { get; set; }
    public string? IdentityNamespace { get; set; }
    public string? ExternalIdentity { get; set; }
    public string? EvidenceReference { get; set; }
    public string? OriginalPaymentReference { get; set; }
    public string? DuplicateKey { get; set; }
    public string ChequeNumber { get; set; }="";
    public DateOnly? ChequeDate { get; set; }
}

public sealed class RefundPaymentFunding
{
    public Guid PaymentId { get; set; }
    public Guid DraftId { get; set; }
    public Guid RecognitionId { get; set; }
    public long AmountMinor { get; set; }
}

public sealed class RefundPaymentReapproval
{
    public Guid Id { get; set; }
    public Guid DraftId { get; set; }
    public Guid ActorId { get; set; }
    public long RequestVersion { get; set; }
    public string PolicyEvidence { get; set; }="";
    public DateTime PostedUtc { get; set; }
}
