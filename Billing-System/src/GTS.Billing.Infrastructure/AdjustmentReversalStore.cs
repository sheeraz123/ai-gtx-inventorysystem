using System.Text.Json;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;
using static GTS.Billing.Application.RefundRequestStatus;

namespace GTS.Billing.Infrastructure;

internal sealed class AdjustmentReversalStore(BillingDbContext db,Guid company,Guid actor,Func<string,bool> can)
{
    private sealed record Policy(string Name,long ThresholdMinor,bool SelfApproval)
    {
        internal bool Requires(long amount)=>Name=="Approval Required for All" ||
            Name=="Approval Required Above Threshold" && amount>ThresholdMinor;
    }
    private sealed record Submission(AdjustmentReversalInput Values,Policy Policy,bool RequiresApproval);
    private sealed record ApprovalEvidence(Guid SubmissionId,Policy EvaluatedPolicy);


    private sealed record Original(Guid Id,Guid CustomerId,Guid LedgerId,string Number,string Direction,DateOnly Date,long Amount);
    private IQueryable<AdjustmentReversalDraft> Drafts=>db.Set<AdjustmentReversalDraft>().Where(x=>x.CompanyId==company);
    private DbSet<AdjustmentReversalDecision> Decisions=>db.Set<AdjustmentReversalDecision>();
    private DbSet<PostedAdjustmentReversal> Posted=>db.Set<PostedAdjustmentReversal>();

    internal static bool IsRead(CustomerLedgerAction action)=>action is CustomerLedgerAction.AdjustmentReversalList or
        CustomerLedgerAction.AdjustmentReversalDetails or CustomerLedgerAction.AdjustmentReversalHistory;

    internal static bool IsWrite(CustomerLedgerAction action)=>action is CustomerLedgerAction.SaveAdjustmentReversal or
        CustomerLedgerAction.SubmitAdjustmentReversal or CustomerLedgerAction.ApproveAdjustmentReversal or
        CustomerLedgerAction.ReapproveAdjustmentReversal or CustomerLedgerAction.RejectAdjustmentReversal or
        CustomerLedgerAction.CancelAdjustmentReversal or CustomerLedgerAction.PostAdjustmentReversal;

    private IQueryable<Original> Originals=>
        from a in db.Set<CustomerAdjustment>()
        join p in db.Set<CustomerPostedAdjustment>() on a.Id equals p.DraftId
        join l in db.Set<CustomerLedgerEntry>() on a.Id equals l.DocumentId
        where a.CompanyId==company && p.CompanyId==company && l.CompanyId==company &&
            l.CustomerId==a.CustomerId && l.FinancialYearId==a.FinancialYearId && l.EffectiveDate==a.EffectiveDate &&
            l.Source==a.Direction+"Adjustment" && l.DebitMinor+l.CreditMinor==a.AmountMinor
        select new Original(a.Id,a.CustomerId,l.Id,p.Number,a.Direction,a.EffectiveDate,a.AmountMinor);

    private async Task<AdjustmentReversalPosition> PositionAsync(Original original,CancellationToken ct)
    {
        var rows=Drafts.Where(x=>x.AdjustmentId==original.Id);
        var posted=await rows.Where(x=>Posted.Any(p=>p.DraftId==x.Id)).SumAsync(x=>x.AmountMinor,ct);
        var committed=await (from row in rows
            where !Posted.Any(p=>p.DraftId==row.Id)
            let state=Decisions.Where(d=>d.DraftId==row.Id).OrderByDescending(d=>d.Version).Select(d=>d.State).FirstOrDefault()
            where state==Pending || state==Authorized || state==Approved
            select row.AmountMinor).SumAsync(ct);
        return new(original.Amount,posted,committed);
    }

    internal async Task<CustomerLedgerResult> RunAsync(CustomerLedgerRequest request,FinancialYear year,CancellationToken ct)
    {
        var action=request.Action;
        var scoped=Drafts.Where(x=>x.FinancialYearId==year.Id && (request.CustomerId==null || x.CustomerId==request.CustomerId));
        var originals=Originals.Where(x=>request.CustomerId==null || x.CustomerId==request.CustomerId);
        if(action==CustomerLedgerAction.AdjustmentReversalList)
        {
            if(request.OriginalAdjustmentId is null && !can("ViewApprovals")) return Forbidden();
            var originalId=request.OriginalAdjustmentId;
            var rows=originalId is Guid id?Drafts.Where(x=>x.AdjustmentId==id):scoped;
            var result=await (from d in rows
                join o in originals on d.AdjustmentId equals o.Id
                orderby d.EffectiveDate descending,d.Id
                select new {Draft=d,Original=o,Post=Posted.FirstOrDefault(p=>p.DraftId==d.Id),
                    State=Decisions.Where(e=>e.DraftId==d.Id).OrderByDescending(e=>e.Version).Select(e=>e.State).FirstOrDefault()}).ToArrayAsync(ct);
            var originalRow=originalId is Guid key?await originals.SingleOrDefaultAsync(x=>x.Id==key,ct):null;
            if(originalId is not null && originalRow is null) return Invalid("The original posted adjustment is unavailable.");
            return new(CompanyOutcome.Success,AdjustmentReversals:result.Where(x=>originalId!=null || x.Post is null &&
                x.State is Pending or Authorized or Approved).Select(x=>ToRow(x.Draft,x.Original,x.Post,x.State??"Draft")).ToArray(),
                AdjustmentReversalPosition:originalRow is null?null:await PositionAsync(originalRow,ct));
        }
        if(action==CustomerLedgerAction.SaveAdjustmentReversal)
        {
            if(!can("Prepare")) return Forbidden();
            if(request.AdjustmentReversal is not {} input) return Invalid("Enter the reversal request details.");
            var target=await originals.SingleOrDefaultAsync(x=>x.Id==input.AdjustmentId,ct);
            if(target is null || !Valid(input,target,year)) return Invalid("Enter an eligible date, positive amount, reason and evidence in an open year.");
            var draft=input.Id==Guid.Empty?null:await scoped.SingleOrDefaultAsync(x=>x.Id==input.Id,ct);
            if(input.Id!=Guid.Empty && (draft is null || draft.AdjustmentId!=target.Id || draft.Version!=input.Version ||
                await Decisions.AnyAsync(x=>x.DraftId==input.Id,ct)))
                return new(CompanyOutcome.Conflict,"Open the latest unsubmitted reversal draft before editing.");
            var savedUtc=DateTime.UtcNow;
            if(draft is null)
            {
                draft=new AdjustmentReversalDraft {CompanyId=company,CustomerId=target.CustomerId,FinancialYearId=year.Id,
                    AdjustmentId=target.Id,OriginalLedgerId=target.LedgerId,CreatedBy=actor,CreatedUtc=savedUtc};
                db.Add(draft);
            }
            draft.EffectiveDate=input.EffectiveDate;
            draft.AmountMinor=input.AmountMinor;
            draft.Reason=input.Reason.Trim();
            draft.Evidence=input.Evidence.Trim();
            draft.Remarks=input.Remarks.Trim();
            draft.UpdatedBy=actor;
            draft.UpdatedUtc=savedUtc;
            draft.Version=checked(draft.Version+1);
            Audit(draft.Id,"DraftSaved",Input(draft));
            await db.SaveChangesAsync(ct);
            return new(CompanyOutcome.Success,"Reversal draft saved.",AdjustmentReversal:new(ToRow(draft,target,null,"Draft"),
                Input(draft),await PositionAsync(target,ct),"Not submitted",false,target.Number));
        }

        var command=request.AdjustmentCommand;
        var row=await scoped.SingleOrDefaultAsync(x=>x.Id==(command==null?request.OriginalId:command.Id),ct);
        if(row is null) return new(CompanyOutcome.NotFound,"The reversal request does not exist in this company, year and customer.");
        var original=await originals.SingleOrDefaultAsync(x=>x.Id==row.AdjustmentId && x.LedgerId==row.OriginalLedgerId,ct);
        if(original is null) return Invalid("The original posted adjustment and ledger entry could not be verified.");
        var position=await PositionAsync(original,ct);
        var prior=await Decisions.Where(x=>x.DraftId==row.Id).OrderBy(x=>x.Version).ToArrayAsync(ct);
        var posted=await Posted.SingleOrDefaultAsync(x=>x.DraftId==row.Id && x.CompanyId==company,ct);
        if(action==CustomerLedgerAction.AdjustmentReversalHistory)
        {
            if(!can("ViewAudit")) return Forbidden();
            var timeline=await (from d in Decisions join user in db.Set<User>() on d.ActorId equals user.Id
                where d.DraftId==row.Id orderby d.Version
                select new AdjustmentDecisionRow(d.Kind,d.State,d.Reason,user.Username,d.PostedUtc)).ToListAsync(ct);
            if(posted is not null)
            {
                var user=await db.Set<User>().Where(x=>x.Id==posted.ActorId).Select(x=>x.Username).SingleAsync(ct);
                timeline.Add(new("Post","Posted",row.Reason,user,posted.PostedUtc));
            }
            return new(CompanyOutcome.Success,AdjustmentHistory:timeline);
        }
        var state=prior.LastOrDefault()?.State??"Draft";
        var first=prior.FirstOrDefault(x=>x.Kind=="Submit");
        var frozen=first is null?null:Read<Submission>(first.EvidenceJson);
        var current=await CurrentPolicyAsync(original.Direction,ct);
        var approval=prior.LastOrDefault(x=>x.Kind is "Approve" or "Reapprove");
        var requiresApproval=frozen is not null && (frozen.RequiresApproval || current.Requires(row.AmountMinor));
        var needsReapproval=(state is Authorized or Approved) && requiresApproval &&
            (approval is null || approval.ActorId==first!.ActorId && (!frozen!.Policy.SelfApproval || !current.SelfApproval));
        if(action==CustomerLedgerAction.AdjustmentReversalDetails)
            return new(CompanyOutcome.Success,AdjustmentReversal:new(ToRow(row,original,posted,state),
                Input(row),position,$"Frozen: {frozen?.Policy.Name??"Not submitted"} · Current: {current.Name}"+
                    (needsReapproval && posted is null?" · Independent reapproval required":""),
                posted is null && needsReapproval,original.Number));

        var permission=action switch
        {
            CustomerLedgerAction.SubmitAdjustmentReversal=>"Submit",
            CustomerLedgerAction.ApproveAdjustmentReversal or CustomerLedgerAction.ReapproveAdjustmentReversal=>"Approve"+original.Direction,
            CustomerLedgerAction.RejectAdjustmentReversal=>"Reject",
            CustomerLedgerAction.CancelAdjustmentReversal=>"Cancel",
            CustomerLedgerAction.PostAdjustmentReversal=>"Post"+original.Direction,
            _=>throw new InvalidOperationException("Unsupported adjustment action.")
        };
        if(!can(permission)) return Forbidden();
        if(command is null || command.OperationId==Guid.Empty || !Text(command.Reason,500))
            return Invalid("A stable operation and valid decision reason are required.");
        if(action==CustomerLedgerAction.PostAdjustmentReversal && posted is not null)
            return posted.ActorId==actor && posted.OperationId==command.OperationId && posted.RequestVersion==command.Version &&
                command.Reason.Length==0
                ?new(CompanyOutcome.Success,"Reversal posted as "+posted.InternalReference+".")
                :new(CompanyOutcome.Conflict,"This reversal already has a different posting operation.");

        var kind=action switch
        {
            CustomerLedgerAction.SubmitAdjustmentReversal=>"Submit",CustomerLedgerAction.ApproveAdjustmentReversal=>"Approve",
            CustomerLedgerAction.ReapproveAdjustmentReversal=>"Reapprove",CustomerLedgerAction.RejectAdjustmentReversal=>"Reject",
            CustomerLedgerAction.CancelAdjustmentReversal=>"Cancel",_=>"Post"
        };
        var reason=command.Reason.Trim();
        var replay=await Decisions.SingleOrDefaultAsync(x=>x.Id==command.OperationId,ct);
        if(replay is not null)
            return replay.DraftId==row.Id && replay.ActorId==actor && replay.Kind==kind &&
                replay.Version-1==command.Version && replay.Reason==reason
                ?new(CompanyOutcome.Success,"Reversal status: "+replay.State)
                :new(CompanyOutcome.Conflict,"The operation ID is already used by a different adjustment decision.");
        if(posted is not null) return Invalid("A posted reversal cannot be changed.");
        if(row.Version!=command.Version) return new(CompanyOutcome.Conflict,"The adjustment changed. Refresh before continuing.");
        if((kind is "Cancel" or "Reject") && reason.Length==0) return Invalid("Enter a reason for this decision.");
        if(kind=="Post" && command.Reason.Length!=0) return Invalid("Posting does not accept a decision reason.");
        if(kind is not ("Cancel" or "Reject") && !Valid(Input(row),original,year)) return Invalid("Enter an eligible date, amount, reason and evidence in an open financial year.");
        if(kind=="Reject" && (year.Status!="Open" || row.EffectiveDate<year.Start || row.EffectiveDate>year.End))
            return Invalid("Use cancellation for an unposted request in a closed or changed year.");
        if(kind!="Submit" && (frozen is null || (frozen.Values with {Version=row.Version})!=Input(row)))
            return Invalid("The request does not match its frozen submission.");

        string next;
        string evidence="";
        switch(kind)
        {
            case "Submit" when state=="Draft":
                if(row.AmountMinor>position.AvailableMinor) return Invalid("The amount exceeds the remaining reversible capacity.");
                var needsApproval=current.Requires(row.AmountMinor);
                next=needsApproval?Pending:Authorized;
                evidence=JsonSerializer.Serialize(new Submission(Input(row),current,needsApproval));
                break;
            case "Approve" when state==Pending:
                if(first!.ActorId==actor && (!can("Submit") || !frozen!.Policy.SelfApproval || !current.SelfApproval))
                    return Forbidden("This reversal requires a different approver.");
                next=Approved;
                evidence=JsonSerializer.Serialize(new ApprovalEvidence(first.Id,current));
                break;
            case "Reapprove" when needsReapproval:
                if(first!.ActorId==actor) return Forbidden("An independent approver is required.");
                next=Approved;
                evidence=JsonSerializer.Serialize(new ApprovalEvidence(first.Id,current));
                break;
            case "Reject" when state==Pending:
                next=Rejected;
                break;
            case "Cancel" when state is Pending or Approved or Authorized:
                next=Cancelled;
                break;
            case "Post" when state is Approved or Authorized:
                if(needsReapproval) return Invalid("Record the required independent approval before posting.");
                return await PostAsync(row,original,position,command,first!,approval,current,ct);
            default:
                return Invalid("The current adjustment state does not allow this operation.");
        }
        var now=DateTime.UtcNow;
        row.Version=checked(row.Version+1);
        row.UpdatedUtc=now;
        row.UpdatedBy=actor;
        await db.SaveChangesAsync(ct);
        db.Add(new AdjustmentReversalDecision {Id=command.OperationId,DraftId=row.Id,Version=row.Version,Kind=kind,
            State=next,EvidenceJson=evidence,Reason=reason,ActorId=actor,PostedUtc=now});
        Audit(row.Id,kind,new {next,command.OperationId,row.Version,row.Reason,row.Evidence,DecisionReason=reason,row.AmountMinor,PolicyEvidence=evidence});
        await db.SaveChangesAsync(ct);
        return new(CompanyOutcome.Success,"Reversal status: "+next);
    }


    private async Task<CustomerLedgerResult> PostAsync(AdjustmentReversalDraft row,Original original,AdjustmentReversalPosition position,
        AdjustmentCommand command,AdjustmentReversalDecision submission,AdjustmentReversalDecision? approval,Policy current,CancellationToken ct)
    {
        var ledger=new CustomerLedgerPosting(db,company,actor);
        if(row.AmountMinor>position.NetMinor || row.AmountMinor>position.CommittedMinor || position.AvailableMinor<0)
            return Invalid("The reversal commitment no longer fits the original adjustment.");
        if(await ledger.ActiveOpenings.AnyAsync(x=>x.CustomerId==row.CustomerId && x.EffectiveDate>row.EffectiveDate,ct) ||
            await Drafts.AnyAsync(r=>r.AdjustmentId==row.AdjustmentId && r.EffectiveDate>row.EffectiveDate && Posted.Any(p=>p.DraftId==r.Id),ct))
            return Invalid("The reversal cannot be dated before a later active opening or posted reversal.");
        if(await Posted.AnyAsync(x=>x.CompanyId==company && x.OperationId==command.OperationId,ct))
            return new(CompanyOutcome.Conflict,"The posting operation ID is already in use.");

        var debitOriginal=original.Direction=="Debit";
        var reference=$"{original.Number} · RV-{row.Id:N}";
        var now=DateTime.UtcNow;
        var evidence=JsonSerializer.Serialize(new {Submission=submission.Id,Approval=approval?.Id,CurrentPolicy=current});
        var ledgerEntryId=Guid.NewGuid();
        db.Add(new PostedAdjustmentReversal {LedgerEntryId=ledgerEntryId,DraftId=row.Id,CompanyId=company,OperationId=command.OperationId,
            RequestVersion=row.Version,InternalReference=reference,PolicyEvidence=evidence,ActorId=actor,PostedUtc=now});
        await db.SaveChangesAsync(ct);
        if(await ledger.StageAsync(new CustomerLedgerEntry {Id=ledgerEntryId,CompanyId=company,CustomerId=row.CustomerId,
            FinancialYearId=row.FinancialYearId,Source=original.Direction+"AdjustmentReversal",DocumentId=row.Id,OriginalId=original.LedgerId,
            EffectiveDate=row.EffectiveDate,DebitMinor=debitOriginal?0:row.AmountMinor,CreditMinor=debitOriginal?row.AmountMinor:0,
            ActorId=actor,PostedUtc=now,Reference=reference,Notes=row.Reason},ct) is null)
            throw new InvalidOperationException("A different ledger entry already uses this reversal.");
        Audit(row.Id,"Posted",new {reference,row.AdjustmentId,row.OriginalLedgerId,row.AmountMinor,row.EffectiveDate,
            command.OperationId,row.Reason,row.Evidence,PolicyEvidence=evidence});
        await db.SaveChangesAsync(ct);
        return new(CompanyOutcome.Success,"Reversal posted as "+reference+".");
    }

    private static bool Valid(AdjustmentReversalInput input,Original original,FinancialYear year)=>
        input.YearId==year.Id && year.Status=="Open" && input.EffectiveDate>=original.Date &&
        input.EffectiveDate>=year.Start && input.EffectiveDate<=year.End && input.EffectiveDate<=DateOnly.FromDateTime(DateTime.Today) &&
        input.AmountMinor>0 && input.AmountMinor<=original.Amount && !string.IsNullOrWhiteSpace(input.Reason) &&
        !string.IsNullOrWhiteSpace(input.Evidence) && Text(input.Reason,500) && Text(input.Evidence,500) && Text(input.Remarks,500);

    private async Task<Policy> CurrentPolicyAsync(string direction,CancellationToken ct)
    {
        var settings=await SettingsStore.ReadCompanyAsync(db,company,ct);
        return direction=="Debit"
            ? new(settings.Get(SettingsRegistry.DebitReversalApproval),settings.Get(SettingsRegistry.DebitReversalThreshold),
                settings.Get(SettingsRegistry.DebitReversalSelfApproval))
            : new(settings.Get(SettingsRegistry.CreditReversalApproval),settings.Get(SettingsRegistry.CreditReversalThreshold),
                settings.Get(SettingsRegistry.CreditReversalSelfApproval));
    }

    private static AdjustmentReversalInput Input(AdjustmentReversalDraft row)=>new(row.Id,row.Version,row.AdjustmentId,
        row.FinancialYearId,row.EffectiveDate,row.AmountMinor,row.Reason,row.Evidence,row.Remarks);
    private static AdjustmentReversalRow ToRow(AdjustmentReversalDraft row,Original original,PostedAdjustmentReversal? posted,string state)=>
        new(row.Id,row.AdjustmentId,row.CustomerId,row.FinancialYearId,row.Version,original.Number,original.Direction,
            row.EffectiveDate,row.AmountMinor,posted is null?state:"Posted",posted?.InternalReference);
    private static T Read<T>(string json)=>JsonSerializer.Deserialize<T>(json) ??
        throw new InvalidOperationException("Adjustment policy evidence is unreadable.");
    private static bool Text(string value,int max)=>value.Length<=max && !value.Any(char.IsControl);
    private static CustomerLedgerResult Invalid(string message)=>new(CompanyOutcome.InvalidInput,message);
    private static CustomerLedgerResult Forbidden(string message="You do not have permission for this adjustment reversal action.")=>new(CompanyOutcome.Forbidden,message);
    private void Audit(Guid id,string action,object details)=>db.Add(new AuditEvent {CompanyId=company,ActorUserId=actor,
        ActorKind="User",Action="CustomerAdjustmentReversal"+action,RecordType="AdjustmentReversal",RecordId=id.ToString(),ChangesJson=JsonSerializer.Serialize(details)});
}
