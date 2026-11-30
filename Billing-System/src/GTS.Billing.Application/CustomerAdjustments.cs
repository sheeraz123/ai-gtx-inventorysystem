namespace GTS.Billing.Application;

public static class AdjustmentCategories
{
    public const string Balance="Non-tax financial balance correction";
    public const string Charge="Authorized non-tax financial charge";
    public const string WriteOff="Bad debt write-off";
    public const string Concession="Authorized non-tax financial concession";
    public const string Other="Other non-tax financial adjustment";

    public static bool Allows(string direction,string category)=>direction switch
    {
        "Debit"=>category is Balance or Charge or Other,
        "Credit"=>category is Balance or WriteOff or Concession or Other,
        _=>false
    };
    public static IReadOnlyList<string> For(string direction)=>
        new[]{Balance,Charge,WriteOff,Concession,Other}.Where(x=>Allows(direction,x)).ToArray();
}

public sealed record AdjustmentInput(Guid Id,long Version,Guid CustomerId,Guid YearId,string Direction,DateOnly EffectiveDate,
    long AmountMinor,string Category,string Reason,bool NonGstConfirmed,string ExternalReference="",Guid? InvoiceId=null,string Remarks="");
public sealed record AdjustmentCommand(Guid Id,long Version,Guid OperationId,string Reason="");
public sealed record AdjustmentRow(Guid Id,long Version,Guid CustomerId,string Customer,string Direction,DateOnly EffectiveDate,
    long AmountMinor,string State,string? Number,string? FrozenPolicy)
{
    public decimal Amount=>AmountMinor/100m;
}
public sealed record AdjustmentDetails(AdjustmentInput Input,string State,string? Number,string PolicyStatus,bool NeedsReapproval,
    bool LegacyHistoryIncomplete,string? InvoiceNumber=null,DateTime? PostedUtc=null,string? PostedBy=null);
public sealed record AdjustmentDecisionRow(string Kind,string State,string Reason,string Actor,DateTime PostedUtc);
