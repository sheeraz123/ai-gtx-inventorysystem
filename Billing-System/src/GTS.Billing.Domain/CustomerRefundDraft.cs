namespace GTS.Billing.Domain;

public sealed class CustomerRefundDraft : CompanyRecord
{
    public Guid CustomerId { get; set; }
    public Guid FinancialYearId { get; set; }
    public DateOnly RequestDate { get; set; }
    public long AmountMinor { get; set; }
    public string Reason { get; set; } = "";
    public string Reference { get; set; } = "";
    public string Remarks { get; set; } = "";
    public string State { get; set; } = "Draft";
    public Guid CreatedBy { get; set; }
    public Guid UpdatedBy { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public sealed class CustomerRefundFunding
{
    public Guid DraftId { get; set; }
    public Guid RecognitionId { get; set; }
    public long AmountMinor { get; set; }
}

public sealed class CustomerRefundReservation
{
    public Guid Id { get; set; }
    public Guid DraftId { get; set; }
    public Guid RecognitionId { get; set; }
    public Guid? OriginalId { get; set; }
    public long AmountMinor { get; set; }
    public Guid ActorId { get; set; }
    public DateTime PostedUtc { get; set; }
}
