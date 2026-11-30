using System.Text.Json;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

internal sealed class CustomerRefundStore(BillingDbContext db,Guid company,Guid actor)
{
    internal async Task<CustomerLedgerResult> RunAsync(CustomerLedgerRequest request,Customer customer,FinancialYear year,
        bool showReservations,CancellationToken ct)
    {
        var drafts=db.Set<CustomerRefundDraft>().Where(x=>x.CompanyId==company && x.CustomerId==customer.Id &&
            x.FinancialYearId==year.Id);
        var today=DateOnly.FromDateTime(DateTime.Today);
        var date=request.AsOf??request.Refund?.Date??today;
        if(date>today) return Invalid("The refund request date cannot be in the future.");
        var availability=new CustomerAllocationStore(db,company,actor);
        var currentRows=await availability.FundsAsync(customer.Id,today,ct);
        var current=currentRows.ToDictionary(x=>x.Id);
        var historical=date==today?currentRows:await availability.FundsAsync(customer.Id,date,ct);
        var sources=historical.Where(x=>x.Gross>0 || current[x.Id].Reserved>0)
            .Select(x=>new RefundFundingSource(x.Id,x.Number,x.Mode,x.Date,x.Recognized,x.Reversed,x.Allocated,
                x.HistoricalFree,showReservations?current[x.Id].Reserved:0,Math.Min(x.Free,current[x.Id].Free))).ToArray();
        if(request.Action==CustomerLedgerAction.RefundDrafts)
            return new(CompanyOutcome.Success,Refund:new(Drafts:await drafts.Where(x=>x.State=="Draft").OrderByDescending(x=>x.RequestDate)
                .ThenBy(x=>x.Id).Select(x=>new RefundDraftOption(x.Id,x.RequestDate,x.AmountMinor,x.Reason)).ToArrayAsync(ct),
                Sources:sources,Position:new(historical.Sum(x=>x.Recognized),historical.Sum(x=>x.Reversed),
                    historical.Sum(x=>x.Allocated),historical.Sum(x=>x.HistoricalFree),
                    showReservations?current.Values.Sum(x=>x.Reserved):null,sources.Sum(x=>x.AvailableMinor))));

        var input=request.Refund;
        var key=request.Action==CustomerLedgerAction.GetRefundDraft?request.OriginalId:input?.Id;
        var row=key is Guid id && id!=Guid.Empty?await drafts.SingleOrDefaultAsync(x=>x.Id==id,ct):null;
        if(key!=Guid.Empty && row is not {State:"Draft"}) return new(CompanyOutcome.NotFound,"The editable refund draft is unavailable in this scope.");
        var existing=row is null?[]:await db.Set<CustomerRefundFunding>().Where(x=>x.DraftId==row.Id).ToArrayAsync(ct);
        if(request.Action==CustomerLedgerAction.GetRefundDraft && row is not null)
            return new(CompanyOutcome.Success,Refund:new(Draft:new(row.Id,row.Version,row.RequestDate,row.AmountMinor,
                row.Reason,row.Reference,row.Remarks,existing.Select(x=>new RefundFundingChoice(x.RecognitionId,x.AmountMinor)).ToArray())));
        if(input is null || customer.Status!="Active" || year.Status!="Open" || input.Date<year.Start || input.Date>year.End ||
            input.Date!=date || input.AmountMinor<=0 || string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length>250 ||
            input.Reference.Length>120 || input.Remarks.Length>500 || input.Funding.Count is <1 or >200)
            return Invalid("Select an active customer and open financial year, then provide a valid date, amount, reason and funding.");
        if(row is not null && (row.State!="Draft" || row.Version!=input.Version ||
            await db.Set<CustomerRefundReservation>().AnyAsync(x=>x.DraftId==row.Id,ct)))
            return new(CompanyOutcome.Conflict,"This draft changed or has reservation activity. Reopen it before editing.");
        var byId=sources.ToDictionary(x=>x.RecognitionId);
        var selected=new Dictionary<Guid,long>();
        long total=0;
        foreach(var choice in input.Funding)
        {
            if(choice.AmountMinor<=0 || !byId.TryGetValue(choice.RecognitionId,out var source) ||
                choice.AmountMinor>source.AvailableMinor || !selected.TryAdd(choice.RecognitionId,choice.AmountMinor) ||
                choice.AmountMinor>input.AmountMinor-total)
                return Invalid("Choose distinct eligible funding sources within their available amounts and the refund total.");
            total=checked(total+choice.AmountMinor);
        }
        if(total!=input.AmountMinor) return Invalid("Selected funding must equal the refund amount.");

        var creating=row is null;
        var now=DateTime.UtcNow;
        if(row is null)
        {
            row=new CustomerRefundDraft {CompanyId=company,CustomerId=customer.Id,FinancialYearId=year.Id,
                CreatedBy=actor,CreatedUtc=now,Version=0};
            db.Add(row);
        }
        row.Version=checked(row.Version+1);
        row.RequestDate=input.Date;
        row.AmountMinor=input.AmountMinor;
        row.Reason=input.Reason.Trim();
        row.Reference=input.Reference.Trim();
        row.Remarks=input.Remarks.Trim();
        row.UpdatedBy=actor;
        row.UpdatedUtc=now;
        foreach(var item in existing)
        {
            if(selected.Remove(item.RecognitionId,out var amount)) item.AmountMinor=amount;
            else db.Remove(item);
        }
        foreach(var (recognition,amount) in selected)
            db.Add(new CustomerRefundFunding {DraftId=row.Id,RecognitionId=recognition,AmountMinor=amount});
        db.Add(new AuditEvent {CompanyId=company,ActorUserId=actor,ActorKind="User",
            Action=creating?"CustomerRefundDraftCreated":"CustomerRefundDraftUpdated",RecordType="CustomerRefundDraft",
            RecordId=row.Id.ToString(),ChangesJson=JsonSerializer.Serialize(new {row.AmountMinor,row.RequestDate,row.Version})});
        await db.SaveChangesAsync(ct);
        return new(CompanyOutcome.Success,"Refund draft saved. No funds were reserved.",Refund:new(Draft:input with {Id=row.Id,Version=row.Version}));
    }

    internal sealed record ReservationChange(Guid EventId,Guid RecognitionId,Guid? OriginalId,long AmountMinor);

    // Future lifecycle handlers must authorize the decision before calling this method and own the transaction.
    internal async Task<CustomerLedgerResult> TransitionReservationsAsync(Guid customer,Guid draftId,long version,bool release,
        IReadOnlyList<ReservationChange> changes,CancellationToken ct)
    {
        if(db.Database.CurrentTransaction is null) throw new InvalidOperationException("A reservation transaction is required.");
        var draft=await db.Set<CustomerRefundDraft>().SingleOrDefaultAsync(x=>x.CompanyId==company &&
            x.CustomerId==customer && x.Id==draftId,ct);
        if(draft is null || changes.Count==0 || changes.Any(x=>x.EventId==Guid.Empty || x.AmountMinor<=0 ||
            x.OriginalId.HasValue!=release) || changes.Select(x=>x.EventId).Distinct().Count()!=changes.Count ||
            changes.Select(x=>x.RecognitionId).Distinct().Count()!=changes.Count)
            return Invalid("A valid scoped draft and distinct reservation events are required.");

        var ids=changes.Select(x=>x.EventId).ToArray();
        var events=db.Set<CustomerRefundReservation>();
        var replay=await events.Where(x=>ids.Contains(x.Id)).ToArrayAsync(ct);
        var next=release?"Released":"Reserved";
        if(replay.Length>0)
        {
            var exact=replay.Length==changes.Count && replay.All(x=>x.DraftId==draftId && x.ActorId==actor &&
                changes.Any(c=>c.EventId==x.Id && c.RecognitionId==x.RecognitionId &&
                    c.OriginalId==x.OriginalId && c.AmountMinor==x.AmountMinor));
            return exact?new(CompanyOutcome.Success):new(CompanyOutcome.Conflict,"A reservation event ID is already in use.");
        }
        if(draft.Version!=version || draft.State!=(release?"Reserved":"Draft"))
            return new(CompanyOutcome.Conflict,"The refund draft changed before this reservation transition.");

        if(release)
        {
            var active=await events.Where(x=>x.DraftId==draftId && x.OriginalId==null)
                .Select(x=>new { x.Id,x.RecognitionId,Remaining=x.AmountMinor-events.Where(r=>r.OriginalId==x.Id).Sum(r=>r.AmountMinor) })
                .Where(x=>x.Remaining>0).ToArrayAsync(ct);
            if(active.Length!=changes.Count || active.Any(x=>!changes.Any(c=>c.OriginalId==x.Id &&
                c.RecognitionId==x.RecognitionId && c.AmountMinor==x.Remaining)))
                return Invalid("Release the exact outstanding reservations for this draft.");
        }
        else
        {
            var sources=await db.Set<CustomerRefundFunding>().Where(x=>x.DraftId==draftId).ToArrayAsync(ct);
            if(sources.Length!=changes.Count || sources.Sum(x=>x.AmountMinor)!=draft.AmountMinor ||
                sources.Any(x=>!changes.Any(c=>c.RecognitionId==x.RecognitionId && c.AmountMinor==x.AmountMinor)))
                return Invalid("Reservations must cover the draft's exact funding selections.");
            var today=DateOnly.FromDateTime(DateTime.Today);
            if(draft.RequestDate>today) return Invalid("The refund request date cannot be in the future.");
            var funds=new CustomerAllocationStore(db,company,actor);
            var current=(await funds.FundsAsync(customer,today,ct)).ToDictionary(x=>x.Id);
            var dated=(await funds.FundsAsync(customer,draft.RequestDate,ct)).ToDictionary(x=>x.Id);
            if(changes.Any(x=>!current.TryGetValue(x.RecognitionId,out var now) ||
                !dated.TryGetValue(x.RecognitionId,out var then) || x.AmountMinor>Math.Min(now.Free,then.Free)))
                return Invalid("Refund funding is no longer available.");
        }
        var utc=DateTime.UtcNow;
        foreach(var change in changes)
            db.Add(new CustomerRefundReservation {Id=change.EventId,DraftId=draftId,RecognitionId=change.RecognitionId,
                OriginalId=change.OriginalId,AmountMinor=change.AmountMinor,ActorId=actor,PostedUtc=utc});
        draft.State=next;
        draft.Version=checked(draft.Version+1);
        draft.UpdatedBy=actor;
        draft.UpdatedUtc=utc;
        db.Add(new AuditEvent {CompanyId=company,ActorUserId=actor,ActorKind="User",
            Action=release?"CustomerRefundReservationReleased":"CustomerRefundReservationCreated",
            RecordType="CustomerRefundDraft",RecordId=draftId.ToString(),
            ChangesJson=JsonSerializer.Serialize(new {draft.State,EventIds=ids})});
        await db.SaveChangesAsync(ct);
        return new(CompanyOutcome.Success);
    }

    private static CustomerLedgerResult Invalid(string message)=>new(CompanyOutcome.InvalidInput,message);
}
