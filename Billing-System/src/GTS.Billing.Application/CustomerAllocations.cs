namespace GTS.Billing.Application;

public sealed record AllocationTarget(Guid InvoiceId,decimal Amount);
public sealed record AllocationRequest(DateOnly Date,string Method="",Guid? ReceiptId=null,
    Guid? RecognitionId=null,decimal? Limit=null,IReadOnlyList<AllocationTarget>? Targets=null,
    Guid? OperationId=null,string? Confirmation=null,Guid? ReverseId=null,string Reason="",
    Guid? InvoiceYearId=null,string InvoiceSearch="");
public sealed record AllocationFund(Guid RecognitionId,Guid ReceiptId,string Receipt,string Mode,
    DateOnly Date,decimal Recognized,decimal Available)
{
    public string Label=>$"{Receipt} · {Mode} · ₹{Available:N2} available";
}
public sealed record AllocationInvoice(Guid Id,string Number,DateOnly Date,DateOnly DueDate,decimal Total,decimal Outstanding);
public sealed record AllocationLine(Guid RecognitionId,Guid InvoiceId,string Receipt,string Invoice,decimal Amount);
public sealed record AllocationHistory(Guid Id,string Receipt,string Invoice,DateOnly Date,string Method,
    decimal Amount,decimal Reversible,Guid? OriginalId,string Reason,string? Actor,DateTime? PostedUtc);
public sealed record AllocationView(IReadOnlyList<AllocationFund>? Funds=null,
    IReadOnlyList<AllocationInvoice>? Invoices=null,IReadOnlyList<AllocationLine>? Lines=null,
    IReadOnlyList<AllocationHistory>? History=null,decimal Available=0,string? Confirmation=null,
    decimal Recognized=0,decimal Allocated=0);
