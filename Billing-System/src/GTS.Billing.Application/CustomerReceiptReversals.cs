namespace GTS.Billing.Application;

public sealed record ReceiptReversalCommand(Guid ReceiptId,Guid? RecognitionId=null,DateOnly? Date=null,decimal? Amount=null,
    string Reason="",string Reference="",Guid? OperationId=null,string? Confirmation=null);
public sealed record ReceiptReversiblePayment(Guid Id,string Mode,string Reference,DateOnly Date,decimal Original,decimal Reversed)
{
    public decimal Remaining=>Original-Reversed;
    public string Label=>$"{Mode} · {Date:dd MMM yyyy} · {Reference} · ₹{Remaining:N2} reversible";
}
public sealed record ReceiptReversalHistory(string Mode,DateOnly Date,decimal Amount,string Reference,string Reason,string Actor,DateTime PostedUtc);
public sealed record ReceiptReversalView(IReadOnlyList<ReceiptReversiblePayment>? Payments=null,
    IReadOnlyList<ReceiptReversalHistory>? History=null,IReadOnlyList<AllocationLine>? Releases=null,
    decimal Original=0,decimal Reversed=0,decimal Unallocated=0,decimal Allocated=0,decimal Amount=0,string? Confirmation=null);
