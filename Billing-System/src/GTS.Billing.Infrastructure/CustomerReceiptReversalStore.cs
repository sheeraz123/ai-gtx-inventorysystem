using System.Text.Json;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

internal sealed class CustomerReceiptReversalStore(BillingDbContext db,Guid company,Guid actor)
{
    private IQueryable<CustomerLedgerEntry> Ledger=>db.Set<CustomerLedgerEntry>().Where(x=>x.CompanyId==company);
    private IQueryable<ReceiptPaymentReversal> Reversals=>db.Set<ReceiptPaymentReversal>().Where(x=>x.CompanyId==company);

    internal async Task<CustomerLedgerResult> RunAsync(CustomerLedgerAction action,Guid customer,ReceiptReversalCommand input,
        bool canRelease,CancellationToken ct)
    {
        var receipt=await db.Set<CustomerReceipt>().SingleOrDefaultAsync(x=>x.CompanyId==company &&
            x.CustomerId==customer && x.DraftId==input.ReceiptId,ct);
        if(receipt is null) return new(CompanyOutcome.NotFound,"Posted receipt not found.");
        var payments=from l in Ledger
            join p in db.Set<CustomerReceiptPayment>() on l.DocumentId equals p.Id
            where l.Source=="ReceiptPayment" && l.CustomerId==customer && p.CompanyId==company && p.ReceiptId==receipt.DraftId
                && p.RecognitionPolicy=="EffectiveDate" && p.Mode!="Cheque"
            select new {Entry=l,p.Mode,p.Reference};
        var today=DateOnly.FromDateTime(DateTime.Today);
        if(action==CustomerLedgerAction.ReceiptReversalHistory)
        {
            var history=await (from r in Reversals join p in payments on r.RecognitionId equals p.Entry.Id
                join u in db.Set<User>() on r.ActorId equals u.Id
                orderby r.EffectiveDate descending,r.PostedUtc descending,r.Id
                select new ReceiptReversalHistory(p.Mode,r.EffectiveDate,r.AmountMinor/100m,r.Reference,r.Reason,u.Username,r.PostedUtc))
                .Take(200).ToArrayAsync(ct);
            return new(CompanyOutcome.Success,ReceiptReversal:new(History:history));
        }
        if(action==CustomerLedgerAction.ReceiptReversalOptions)
        {
            var all=await payments.Where(x=>x.Entry.EffectiveDate<=today).OrderBy(x=>x.Entry.EffectiveDate).ThenBy(x=>x.Entry.Id)
                .Select(x=>new {x.Entry.Id,x.Mode,x.Reference,x.Entry.EffectiveDate,x.Entry.CreditMinor,
                    Reversed=Reversals.Where(r=>r.RecognitionId==x.Entry.Id).Sum(r=>r.AmountMinor)}).ToArrayAsync(ct);
            return new(CompanyOutcome.Success,ReceiptReversal:new(Payments:all.Where(x=>x.CreditMinor>x.Reversed)
                .Select(x=>new ReceiptReversiblePayment(x.Id,x.Mode,x.Reference,x.EffectiveDate,x.CreditMinor/100m,x.Reversed/100m)).ToArray()));
        }
        if(input.Date is not DateOnly date || date>today || !CustomerAllocationStore.Minor(input.Amount??0,out var amount) ||
            !Valid(input.Reason,500) || !Valid(input.Reference,120))
            return Invalid("Enter a positive paise-exact amount, a date on or before today, a reason, and a supporting reference.");
        var original=await payments.Where(x=>x.Entry.Id==input.RecognitionId).Select(x=>x.Entry).SingleOrDefaultAsync(ct);
        if(original is null || date<original.EffectiveDate) return Invalid("Select a non-cheque payment effective by the reversal date.");
        var reason=input.Reason.Trim();
        var reference=input.Reference.Trim();
        var posting=action==CustomerLedgerAction.PostReceiptReversal;
        if(posting)
        {
            if(input.OperationId is not Guid id || id==Guid.Empty) return Invalid("A reversal operation ID is required.");
            if(await db.Set<ReceiptPaymentReversal>().SingleOrDefaultAsync(x=>x.Id==id,ct) is { } saved)
                return saved.CompanyId==company && saved.RecognitionId==original.Id && saved.EffectiveDate==date &&
                    saved.AmountMinor==amount && saved.Reason==reason && saved.Reference==reference
                    ?new(CompanyOutcome.Success,"Success — Payment reversal already posted."):
                    new(CompanyOutcome.Conflict,"This operation ID is already used by another reversal.");
        }
        var year=await db.Set<FinancialYear>().SingleOrDefaultAsync(x=>x.CompanyId==company && x.Status=="Open" &&
            x.Start<=date && x.End>=date,ct);
        if(year is null) return Invalid("The reversal effective date must be in an open year.");
        var allReversals=Ledger.Where(x=>x.OriginalId==original.Id);
        if(await allReversals.AnyAsync(x=>x.EffectiveDate>date,ct)) return Invalid("A later reversal exists for this payment.");
        var reversed=await allReversals.SumAsync(x=>x.DebitMinor,ct);
        if(amount>original.CreditMinor-reversed) return Invalid("The amount exceeds the remaining recognized payment.");
        var engine=new CustomerLedgerPosting(db,company,actor);
        if(await engine.ActiveOpenings.AnyAsync(x=>x.CustomerId==customer && x.EffectiveDate>date,ct))
            return Invalid("The reversal date precedes the customer's active opening cutoff.");
        var allocations=new CustomerAllocationStore(db,company,actor);
        var paymentEvents=allocations.Events.Where(x=>x.RecognitionId==original.Id);
        if(await paymentEvents.AnyAsync(x=>x.EffectiveDate>date,ct)) return Invalid("Later allocation activity exists for this payment.");
        var allocated=await paymentEvents.SumAsync(x=>x.OriginalId==null?x.AmountMinor:-x.AmountMinor,ct);
        var reserved=await allocations.ReservedAsync(original.Id,date,ct);
        if(amount>checked(original.CreditMinor-reversed-reserved))
            return Invalid("This reversal would consume funds reserved or already used for a refund.");
        var free=checked(original.CreditMinor-reversed-allocated-reserved);
        if(free<0) return Invalid("Allocated funds do not reconcile to this payment. Review the payment before reversing.");
        var need=Math.Max(0,amount-free);
        var release=await allocations.PreviewReleaseAsync(original.Id,date,ct,limit:need);
        if(release.Amounts.Sum()!=need) return Invalid("The required allocation release could not be calculated.");
        if(need>0 && !canRelease) return new(CompanyOutcome.Forbidden,"Allocation reversal permission is required.");
        var invoices=release.Active.Select(x=>x.InvoiceId).ToArray();
        if(await allocations.Events.AnyAsync(x=>invoices.Contains(x.InvoiceId) && x.EffectiveDate>date,ct))
            return Invalid("A selected invoice has later allocation activity.");
        var confirmation=CustomerAllocationStore.Fingerprint(new {original.Id,date,amount,reason,reference,reversed,allocated,reserved,release.Preview.Confirmation});
        if(!posting) return new(CompanyOutcome.Success,ReceiptReversal:new(Releases:release.Preview.Lines,
            Original:original.CreditMinor/100m,Reversed:reversed/100m,Unallocated:free/100m,
            Allocated:allocated/100m,Amount:amount/100m,Confirmation:confirmation));
        if(input.Confirmation!=confirmation) return Invalid("The payment or allocation release changed. Review a new preview.");
        var operation=input.OperationId!.Value;
        if(await allocations.Events.AnyAsync(x=>x.OperationId==operation,ct)) return Invalid("The operation ID is already used by an allocation.");
        var now=DateTime.UtcNow;
        db.Add(new ReceiptPaymentReversal {Id=operation,CompanyId=company,RecognitionId=original.Id,FinancialYearId=year.Id,
            AmountMinor=amount,EffectiveDate=date,Reason=reason,Reference=reference,ActorId=actor,PostedUtc=now});
        for(var index=0;index<release.Active.Length;index++)
            allocations.StageReversal(release.Active[index],operation,index+1,year.Id,date,release.Amounts[index],
                "ReceiptReversal",confirmation,reason,now);
        await db.SaveChangesAsync(ct);
        if(await engine.StageAsync(new CustomerLedgerEntry {CompanyId=company,CustomerId=customer,FinancialYearId=year.Id,
            Source="ReceiptPaymentReversal",DocumentId=operation,OriginalId=original.Id,EffectiveDate=date,
            ActorId=actor,PostedUtc=now,DebitMinor=amount,Reference=receipt.Number,Notes=reason},ct) is null)
            throw new InvalidOperationException("A conflicting receipt reversal exists.");
        db.Add(new AuditEvent {CompanyId=company,ActorUserId=actor,ActorKind="User",Action="CustomerReceiptPaymentReversed",
            RecordType="ReceiptPaymentReversal",RecordId=operation.ToString(),
            ChangesJson=JsonSerializer.Serialize(new {ReceiptId=receipt.DraftId,RecognitionId=original.Id,amount,date,reason,reference})});
        await db.SaveChangesAsync(ct);
        return new(CompanyOutcome.Success,"Success — Payment reversal posted.");
    }

    private static bool Valid(string value,int max)=>!string.IsNullOrWhiteSpace(value) && value.Length<=max && !value.Any(char.IsControl);
    private static CustomerLedgerResult Invalid(string message)=>new(CompanyOutcome.InvalidInput,message);
}
