namespace GTS.Billing.Domain;

public sealed class RefundPaymentEvent
{
    public Guid Id { get; set; }
    public Guid PaymentId { get; set; }
    public Guid? OriginalLedgerId { get; set; }
    public Guid FinancialYearId { get; set; }
    public Guid ActorId { get; set; }
    public int Version { get; set; }
    public string Kind { get; set; }="";
    public long AmountMinor { get; set; }
    public DateOnly EffectiveDate { get; set; }
    public DateTime PostedUtc { get; set; }
    public string Reason { get; set; }="";
    public string Evidence { get; set; }="";
}

public sealed class RefundFundingRestoration
{
    public Guid EventId { get; set; }
    public Guid PaymentId { get; set; }
    public Guid RecognitionId { get; set; }
    public long AmountMinor { get; set; }
}

public sealed class RefundFundingPosition
{
    public Guid PaymentId { get; set; }
    public Guid DraftId { get; set; }
    public Guid RecognitionId { get; set; }
    public long AmountMinor { get; set; }
    public DateOnly PlannedDate { get; set; }
    public DateOnly? RecognizedDate { get; set; }
}
