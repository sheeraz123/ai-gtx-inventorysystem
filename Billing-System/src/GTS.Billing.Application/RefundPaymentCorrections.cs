namespace GTS.Billing.Application;

public sealed record RefundCorrectionCommand(Guid PaymentId,int Version,Guid OperationId,string Kind,DateOnly EffectiveDate,
    long AmountMinor,string Reason,string Evidence,string? Confirmation=null);
public sealed record RefundChequeFilter(string Account="",string Number="",string Refund="",string Status="",
    DateOnly? From=null,DateOnly? To=null);
public sealed record RefundPaymentStatus(Guid Id,Guid DraftId,Guid CustomerId,string Customer,string RefundNumber,string Mode,
    string Account,string Number,DateOnly? ChequeDate,DateOnly PlannedDate,DateOnly? RecognizedDate,long AmountMinor,int Version,
    string Status,long EffectiveMinor,long ReversedMinor,long PendingMinor,long FutureMinor,long ReleasedMinor,long EncumberedMinor)
{
    public decimal Amount=>AmountMinor/100m;
    public decimal Reversible=>Math.Max(0,EffectiveMinor-ReversedMinor)/100m;
    public decimal Encumbered=>EncumberedMinor/100m;
}
public sealed record RefundCorrectionEvidence(string Kind,long AmountMinor,DateOnly EffectiveDate,DateTime PostedUtc,string Actor,
    string Reason,string Evidence);
public sealed record RefundRestorationLine(Guid RecognitionId,string ReceiptNumber,long AmountMinor);
public sealed record RefundCorrectionPreview(string Confirmation,IReadOnlyList<RefundRestorationLine> Restored);
