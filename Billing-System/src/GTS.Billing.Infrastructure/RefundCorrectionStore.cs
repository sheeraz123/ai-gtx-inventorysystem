using System.Text.Json;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

internal sealed class RefundCorrectionStore(BillingDbContext db,Guid company,Guid actor)
{
    private DbSet<RefundPaymentEvent> Events=>db.Set<RefundPaymentEvent>();
    private DbSet<RefundFundingRestoration> Restorations=>db.Set<RefundFundingRestoration>();
    private IQueryable<CustomerLedgerEntry> Ledger=>db.Set<CustomerLedgerEntry>().Where(x=>x.CompanyId==company);

    internal static string? Permission(string kind)=>kind switch
    {
        "Clear"=>"Clear","Bounce"=>"Bounce","CancelCheque"=>"CancelCheque","Return"=>"Return",
        "Reverse"=>"Reverse","CancelFuture"=>"CancelFuture",_=>null
    };

    internal async Task<RefundPaymentStatus[]> StatusesAsync(Guid? year,Guid? customer,Guid? draft,
        RefundChequeFilter? filter,CancellationToken ct)
    {
        var account=filter?.Account.Trim().ToUpperInvariant()??"";
        var number=filter?.Number.Trim().ToUpperInvariant()??"";
        var refund=filter?.Refund.Trim().ToUpperInvariant()??"";
        var dateFrom=filter?.From;
        var dateTo=filter?.To;
        var rows=await (from p in db.Set<RefundPaymentLine>()
            join posted in db.Set<CustomerPostedRefund>() on p.DraftId equals posted.DraftId
            join request in db.Set<CustomerRefundDraft>() on p.DraftId equals request.Id
            join c in db.Set<Customer>() on request.CustomerId equals c.Id
            where p.CompanyId==company && posted.CompanyId==company && request.CompanyId==company && c.CompanyId==company &&
                (year==null || year==request.FinancialYearId) && (customer==null || customer==c.Id) &&
                (draft==null || draft==request.Id) && (filter==null || p.Mode=="Cheque") &&
                (dateFrom==null || p.ChequeDate>=dateFrom) && (dateTo==null || p.ChequeDate<=dateTo) &&
                (account=="" || p.Account.ToUpper().Contains(account)) &&
                (number=="" || p.ChequeNumber.ToUpper().Contains(number)) &&
                (refund=="" || posted.Number.ToUpper().Contains(refund))
            orderby p.EffectiveDate descending,p.Id
            select new {p,posted.Number,CustomerId=c.Id,Customer=c.LegalName,
                Recognized=Ledger.Where(e=>e.Source=="RefundPayment" && e.DocumentId==p.Id).Select(e=>(DateOnly?)e.EffectiveDate).FirstOrDefault()})
            .ToArrayAsync(ct);
        var ids=rows.Select(x=>x.p.Id).ToArray();
        var events=(await Events.Where(x=>ids.Contains(x.PaymentId)).OrderBy(x=>x.Version).ToArrayAsync(ct)).ToLookup(x=>x.PaymentId);
        var today=DateOnly.FromDateTime(DateTime.Today);
        return rows.Select(x=>
        {
            var history=events[x.p.Id].ToArray();
            var latest=history.LastOrDefault();
            var unpaid=latest?.Kind is "Bounce" or "CancelCheque" or "CancelFuture";
            var effective=!unpaid && x.Recognized is DateOnly day && day<=today?x.p.AmountMinor:0;
            var reversed=history.Where(e=>e.Kind is "Reverse" or "Return" && e.EffectiveDate<=today).Sum(e=>e.AmountMinor);
            var pending=!unpaid && x.p.Mode=="Cheque" && x.Recognized==null?x.p.AmountMinor:0;
            var future=!unpaid && x.Recognized>today?x.p.AmountMinor:0;
            var state=latest?.Kind switch
            {
                "Bounce"=>"Bounced","CancelCheque" or "CancelFuture"=>"Cancelled unpaid","Return"=>"Returned",
                _ when pending>0=>"Pending clearance",_ when future>0=>"Future effective",
                _ when reversed>0 && reversed==effective=>"Fully reversed",
                _ when reversed>0=>"Partially reversed",_ when effective>0=>"Effective",_=>"No effective refund"
            };
            return new RefundPaymentStatus(x.p.Id,x.p.DraftId,x.CustomerId,x.Customer,x.Number,x.p.Mode,x.p.Account,x.p.ChequeNumber,
                x.p.ChequeDate,x.p.EffectiveDate,x.Recognized,x.p.AmountMinor,latest?.Version??0,state,effective,reversed,pending,
                future,unpaid?x.p.AmountMinor:0,checked(pending+future));
        }).Where(x=>string.IsNullOrWhiteSpace(filter?.Status) || x.Status==filter.Status).ToArray();
    }

    internal async Task<CustomerLedgerResult> RunAsync(CustomerLedgerRequest request,FinancialYear year,CancellationToken ct)
    {
        if(request.Action==CustomerLedgerAction.RefundCheques)
        {
            if(request.RefundChequeFilter is { } filter && filter.From>filter.To)
                return Invalid("Select an ordered outgoing cheque date range.");
            return new(CompanyOutcome.Success,RefundCheques:await StatusesAsync(year.Id,request.CustomerId,null,
                request.RefundChequeFilter??new(),ct));
        }
        var input=request.RefundCorrection;
        if(input is null || input.PaymentId==Guid.Empty) return Invalid("Choose a posted refund payment.");
        var line=await (from p in db.Set<RefundPaymentLine>()
            join r in db.Set<CustomerRefundDraft>() on p.DraftId equals r.Id
            join document in db.Set<CustomerPostedRefund>() on r.Id equals document.DraftId
            where p.CompanyId==company && r.CompanyId==company && document.CompanyId==company && p.Id==input.PaymentId &&
                (request.CustomerId==null || r.CustomerId==request.CustomerId)
            select new {p,r.CustomerId,document.Number,r.RequestDate}).SingleOrDefaultAsync(ct);
        if(line is null) return new(CompanyOutcome.NotFound,"The refund payment was not found in this company.");
        var history=await Events.Where(x=>x.PaymentId==line.p.Id).OrderBy(x=>x.Version).ToArrayAsync(ct);
        if(request.Action==CustomerLedgerAction.RefundCorrectionHistory)
        {
            var evidence=await (from e in Events join u in db.Set<User>() on e.ActorId equals u.Id
                where e.PaymentId==line.p.Id orderby e.Version
                select new RefundCorrectionEvidence(e.Kind,e.AmountMinor,e.EffectiveDate,e.PostedUtc,u.Username,e.Reason,e.Evidence))
                .ToArrayAsync(ct);
            return new(CompanyOutcome.Success,RefundCorrectionHistory:evidence);
        }
        var reason=input.Reason.Trim();
        var evidenceText=input.Evidence.Trim();
        var posting=request.Action==CustomerLedgerAction.RecordRefundCorrection;
        if(Permission(input.Kind) is null || input.OperationId==Guid.Empty || input.AmountMinor<=0 ||
            !Valid(input.Reason,500) || !Valid(input.Evidence,500) || evidenceText.Length==0 ||
            input.Kind!="Clear" && reason.Length==0)
            return Invalid("Enter a positive amount, supporting evidence and a reason for corrections.");
        var saved=await Events.SingleOrDefaultAsync(x=>x.Id==input.OperationId,ct);
        if(saved is not null)
            return saved.PaymentId==line.p.Id && saved.ActorId==actor && saved.Version-1==input.Version &&
                saved.FinancialYearId==year.Id && saved.Kind==input.Kind && saved.EffectiveDate==input.EffectiveDate &&
                saved.AmountMinor==input.AmountMinor && saved.Reason==reason && saved.Evidence==evidenceText
                ?new(CompanyOutcome.Success,"The refund event was already recorded."):
                new(CompanyOutcome.Conflict,"The operation ID belongs to a different refund event.");
        var latest=history.LastOrDefault();
        var date=input.EffectiveDate;
        var today=DateOnly.FromDateTime(DateTime.Today);
        if((latest?.Version??0)!=input.Version) return new(CompanyOutcome.Conflict,"The payment changed. Reload and preview again.");
        if(year.Status!="Open" || date<year.Start || date>year.End || date>today || date<line.RequestDate ||
            latest is not null && date<latest.EffectiveDate)
            return Invalid("Use a date on or before today in an open year, on or after the request and previous event.");
        var cheque=line.p.Mode=="Cheque";
        var original=await Ledger.SingleOrDefaultAsync(x=>x.Source=="RefundPayment" && x.DocumentId==line.p.Id,ct);
        var valid=input.Kind switch
        {
            "Clear"=>cheque && latest is null && original is null && date>=line.p.ChequeDate && date>=line.p.EffectiveDate,
            "Bounce" or "CancelCheque"=>cheque && latest is null && original is null && date>=line.p.ChequeDate,
            "Return"=>cheque && latest?.Kind=="Clear" && original is not null && date>=original.EffectiveDate,
            "CancelFuture"=>!cheque && latest is null && original is not null && original.EffectiveDate>today &&
                original.FinancialYearId==year.Id && date<original.EffectiveDate,
            "Reverse"=>!cheque && latest?.Kind!="CancelFuture" && original is not null && date>=original.EffectiveDate,
            _=>false
        };
        if(!valid || input.Kind!="Reverse" && input.AmountMinor!=line.p.AmountMinor ||
            original is not null && (original.CustomerId!=line.CustomerId || original.DebitMinor!=line.p.AmountMinor))
            return Invalid("The payment status, amount or recognition date does not permit this operation.");
        var cutoff=await new CustomerLedgerPosting(db,company,actor).ActiveOpenings.Where(x=>x.CustomerId==line.CustomerId)
            .Select(x=>(DateOnly?)x.EffectiveDate).MaxAsync(ct);
        var ledgerDate=input.Kind=="CancelFuture"?original!.EffectiveDate:date;
        if((input.Kind is "Clear" or "Return" or "Reverse" or "CancelFuture") && ledgerDate<cutoff)
            return Invalid("The event would precede the customer opening cutoff.");
        var assignments=await (from a in db.Set<RefundPaymentFunding>()
            join source in Ledger on a.RecognitionId equals source.Id
            where a.PaymentId==line.p.Id && a.DraftId==line.p.DraftId && source.CustomerId==line.CustomerId
            orderby source.EffectiveDate,source.PostedUtc,source.Id
            select new {a.RecognitionId,a.AmountMinor,source.Reference,
                Restored=Restorations.Where(x=>x.PaymentId==a.PaymentId && x.RecognitionId==a.RecognitionId).Sum(x=>x.AmountMinor)})
            .ToArrayAsync(ct);
        if(assignments.Sum(x=>x.AmountMinor)!=line.p.AmountMinor)
            return Invalid("The posted payment does not have complete original funding.");
        var sourceIds=assignments.Select(x=>x.RecognitionId).ToArray();
        if(date<today && (await db.Set<PaymentAllocationEvent>().AnyAsync(x=>x.CompanyId==company &&
                sourceIds.Contains(x.RecognitionId) && x.EffectiveDate>date,ct) ||
            await Ledger.AnyAsync(x=>x.OriginalId.HasValue && sourceIds.Contains(x.OriginalId.Value) && x.EffectiveDate>date,ct) ||
            await (from r in Restorations join ev in Events on r.EventId equals ev.Id
                   where sourceIds.Contains(r.RecognitionId) && ev.EffectiveDate>date select r).AnyAsync(ct)))
            return Invalid("Later funding activity exists. Use a later effective date.");
        var available=(await new CustomerAllocationStore(db,company,actor).FundsAsync(line.CustomerId,today,ct)).ToDictionary(x=>x.Id);
        if(assignments.Any(x=>!available.TryGetValue(x.RecognitionId,out var fund) || fund.HistoricalFree<fund.Reserved))
            return Invalid("Original receipt funding is no longer reconciled.");
        var amount=input.Kind=="Clear"?0:input.AmountMinor;
        var restored=new List<RefundRestorationLine>();
        foreach(var assignment in assignments)
        {
            var use=Math.Min(amount,checked(assignment.AmountMinor-assignment.Restored));
            if(use>0) restored.Add(new(assignment.RecognitionId,assignment.Reference,use));
            amount=checked(amount-use);
        }
        if(amount!=0) return Invalid("The amount exceeds original funding remaining on the payment.");
        var signature=CustomerAllocationStore.Fingerprint(new {input.PaymentId,input.Version,input.Kind,date,input.AmountMinor,
            Original=original?.Id,reason,evidenceText,Restored=restored});
        if(!posting) return new(CompanyOutcome.Success,RefundCorrection:new(signature,restored));
        if(input.Confirmation!=signature) return Invalid("The refund changed. Preview funding restoration again.");
        var now=DateTime.UtcNow;
        db.Add(new RefundPaymentEvent {Id=input.OperationId,PaymentId=line.p.Id,OriginalLedgerId=original?.Id,
            FinancialYearId=year.Id,ActorId=actor,Version=checked(input.Version+1),Kind=input.Kind,
            AmountMinor=input.AmountMinor,EffectiveDate=date,PostedUtc=now,Reason=reason,Evidence=evidenceText});
        await db.SaveChangesAsync(ct);
        db.AddRange(restored.Select(x=>new RefundFundingRestoration {EventId=input.OperationId,PaymentId=line.p.Id,
            RecognitionId=x.RecognitionId,AmountMinor=x.AmountMinor}));
        await db.SaveChangesAsync(ct);
        if(input.Kind is "Clear" or "Return" or "Reverse" or "CancelFuture")
        {
            var clear=input.Kind=="Clear";
            var source=clear?"RefundPayment":input.Kind=="CancelFuture"?"RefundPaymentCancellation":"RefundPaymentReversal";
            var staged=await new CustomerLedgerPosting(db,company,actor).StageAsync(new CustomerLedgerEntry
            {
                CompanyId=company,CustomerId=line.CustomerId,FinancialYearId=year.Id,ActorId=actor,
                OriginalId=original?.Id,Source=source,DocumentId=clear?line.p.Id:input.OperationId,
                DebitMinor=clear?input.AmountMinor:0,CreditMinor=clear?0:input.AmountMinor,EffectiveDate=ledgerDate,
                PostedUtc=now,Reference=line.Number,Notes=clear?"":reason
            },ct);
            if(staged is null) throw new InvalidOperationException("A conflicting ledger event exists.");
        }
        db.Add(new AuditEvent {CompanyId=company,ActorUserId=actor,ActorKind="User",Action="CustomerRefund"+input.Kind,
            RecordType="RefundPaymentEvent",RecordId=input.OperationId.ToString(),
            ChangesJson=JsonSerializer.Serialize(new {input.PaymentId,input.AmountMinor,date,ledgerDate,reason,Evidence=evidenceText,restored})});
        await db.SaveChangesAsync(ct);
        return new(CompanyOutcome.Success,"Refund event recorded.");
    }

    private static bool Valid(string value,int max)=>value.Length<=max && !value.Any(char.IsControl);
    private static CustomerLedgerResult Invalid(string message)=>new(CompanyOutcome.InvalidInput,message);
}
