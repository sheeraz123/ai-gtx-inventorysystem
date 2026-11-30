namespace GTS.Billing.Application;

public sealed record AdjustmentReversalInput(Guid Id,long Version,Guid AdjustmentId,Guid YearId,DateOnly EffectiveDate,
    long AmountMinor,string Reason,string Evidence,string Remarks="");

public sealed record AdjustmentReversalPosition(long OriginalMinor,long PostedMinor,long CommittedMinor)
{
    public long NetMinor=>checked(OriginalMinor-PostedMinor);
    public long AvailableMinor=>checked(NetMinor-CommittedMinor);
    public string Status=>PostedMinor==0?"Posted":NetMinor==0?"Fully Reversed":"Partially Reversed";
}

public sealed record AdjustmentReversalRow(Guid Id,Guid AdjustmentId,Guid CustomerId,Guid YearId,long Version,string OriginalNumber,
    string Direction,DateOnly EffectiveDate,long AmountMinor,string State,string? InternalReference)
{
    public decimal Amount=>AmountMinor/100m;
}

public sealed record AdjustmentReversalDetails(AdjustmentReversalRow Row,AdjustmentReversalInput Input,
    AdjustmentReversalPosition Position,string PolicyStatus,bool NeedsReapproval,string? OriginalLedgerReference=null);
