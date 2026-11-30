namespace GTS.Billing.Application;

public sealed record ChequeFilter(DateOnly? From=null,DateOnly? To=null,string Status="",string Receipt="",
    string Number="",string Bank="");
public sealed record ChequeCommand(Guid OperationId,Guid PaymentId,string Kind,DateOnly EffectiveDate,
    string BankReference,string Reason,string? AllocationConfirmation=null);
public sealed record ChequeRow(Guid PaymentId,string Customer,string Receipt,string Number,string Bank,DateOnly Date,
    decimal Amount,string Status,DateOnly? StatusDate);
public sealed record ChequeEventRow(string Kind,DateOnly EffectiveDate,string BankReference,string Reason,
    string Actor,DateTime PostedUtc);
