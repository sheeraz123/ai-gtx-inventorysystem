namespace GTS.Billing.Application;

public static class RefundRequestStatus
{
    public const string Pending="Pending Approval", Authorized="Authorized Without Separate Approval",
        Approved="Approved", Rejected="Rejected", Cancelled="Cancelled";
}

public sealed record RefundDecisionInput(Guid DraftId,long Version,Guid OperationId,string Reason="");
public sealed record RefundRequestRow(Guid Id,Guid CustomerId,string Customer,DateOnly Date,long AmountMinor,long Version,string State,
    string Reason,string Reference,string Policy,long ThresholdMinor,bool SelfApproval)
{
    public decimal Amount=>AmountMinor/100m;
}
public sealed record RefundDecisionRow(string Decision,string State,string Reason,string Actor,DateTime PostedUtc);

public sealed record RefundFundingChoice(Guid RecognitionId,long AmountMinor);
public sealed record RefundDraftInput(Guid Id,long Version,DateOnly Date,long AmountMinor,string Reason,
    string Reference,string Remarks,IReadOnlyList<RefundFundingChoice> Funding);
public sealed record RefundDraftOption(Guid Id,DateOnly Date,long AmountMinor,string Reason)
{
    public string Label=>$"{Date:dd MMM yyyy} · ₹{AmountMinor/100m:N2} · {Reason}";
}
public sealed record RefundFundingSource(Guid RecognitionId,string ReceiptNumber,string Mode,DateOnly EffectiveDate,
    long RecognizedMinor,long ReversedMinor,long AllocatedMinor,long HistoricalFreeMinor,long ReservedMinor,long AvailableMinor);
public sealed record RefundDraftView(IReadOnlyList<RefundDraftOption>? Drafts=null,
    IReadOnlyList<RefundFundingSource>? Sources=null,RefundDraftInput? Draft=null,RefundAdvancePosition? Position=null);
public sealed record RefundAdvancePosition(long RecognizedMinor,long ReversedMinor,long AllocatedMinor,
    long HistoricalFreeMinor,long? ReservedMinor,long AvailableMinor);
