using System.Security.Cryptography;
using System.Text.Json;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;
using static GTS.Billing.Application.RefundRequestStatus;

namespace GTS.Billing.Infrastructure;

internal sealed class CustomerRefundWorkflow(BillingDbContext db,Guid company,Guid actor)
{
    internal sealed record Submission(Guid Id,Guid Company,Guid Customer,Guid Year,DateOnly Date,long AmountMinor,
        string Reason,string Reference,string Remarks,RefundFundingChoice[] Funding,string Policy,long ThresholdMinor,
        bool SelfApproval,bool RequiresApproval);

    private IQueryable<CustomerRefundDraft> Drafts=>db.Set<CustomerRefundDraft>().Where(x=>x.CompanyId==company);
    private DbSet<CustomerRefundDecision> Decisions=>db.Set<CustomerRefundDecision>();
    private DbSet<CustomerRefundReservation> Reservations=>db.Set<CustomerRefundReservation>();

    internal static bool IsAction(CustomerLedgerAction action)=>action is CustomerLedgerAction.SubmitRefund or
        CustomerLedgerAction.RefundRequests or CustomerLedgerAction.RefundDecisions or CustomerLedgerAction.ApproveRefund or
        CustomerLedgerAction.RejectRefund or CustomerLedgerAction.CancelRefund;

    internal async Task<CustomerLedgerResult> RunAsync(CustomerLedgerRequest request,FinancialYear year,bool maySubmit,bool viewPosted,CancellationToken ct)
    {
        var scoped=Drafts.Where(x=>x.FinancialYearId==year.Id && (request.CustomerId==null || x.CustomerId==request.CustomerId));
        if(request.Action==CustomerLedgerAction.RefundRequests)
        {
            var rows=await (from draft in scoped
                join customer in db.Set<Customer>() on new {draft.CompanyId,Id=draft.CustomerId} equals new {customer.CompanyId,customer.Id}
                join submission in Decisions on draft.Id equals submission.DraftId
                where submission.Action=="Submit" && (viewPosted || !db.Set<CustomerPostedRefund>().Any(x=>x.DraftId==draft.Id))
                orderby submission.PostedUtc descending,draft.Id
                select new {draft,customer.LegalName,submission.SnapshotJson,
                    State=db.Set<CustomerPostedRefund>().Any(p=>p.DraftId==draft.Id)?"Posted":
                        Decisions.Where(x=>x.DraftId==draft.Id).OrderByDescending(x=>x.Version).Select(x=>x.State).First()})
                .ToArrayAsync(ct);
            return new(CompanyOutcome.Success,RefundRequests:rows.Select(x=>
            {
                var snapshot=Read(x.SnapshotJson);
                return new RefundRequestRow(x.draft.Id,x.draft.CustomerId,x.LegalName,x.draft.RequestDate,x.draft.AmountMinor,
                    x.draft.Version,x.State,x.draft.Reason,x.draft.Reference,snapshot.Policy,snapshot.ThresholdMinor,snapshot.SelfApproval);
            }).ToArray());
        }
        var input=request.RefundDecision;
        var draftId=request.Action==CustomerLedgerAction.RefundDecisions?request.OriginalId:input?.DraftId;
        var row=await scoped.SingleOrDefaultAsync(x=>x.Id==draftId,ct);
        if(row is null) return new(CompanyOutcome.NotFound,"Choose a refund request in this company and financial year.");
        if(request.Action==CustomerLedgerAction.RefundDecisions)
        {
            var history=await (from decision in Decisions
                join user in db.Set<User>() on decision.ActorId equals user.Id
                where decision.DraftId==row.Id orderby decision.Version
                select new RefundDecisionRow(decision.Action,decision.State,decision.Reason,user.Username,decision.PostedUtc)).ToArrayAsync(ct);
            var reapprovals=await (from approval in db.Set<RefundPaymentReapproval>()
                join user in db.Set<User>() on approval.ActorId equals user.Id
                where approval.DraftId==row.Id
                select new RefundDecisionRow("Independent reapproval","Approved for current policy","",user.Username,approval.PostedUtc))
                .ToArrayAsync(ct);
            return new(CompanyOutcome.Success,RefundDecisions:history.Concat(reapprovals).OrderBy(x=>x.PostedUtc).ToArray());
        }
        if(input is null || input.OperationId==Guid.Empty || input.Reason.Length>500 || input.Reason.Any(char.IsControl))
            return Invalid("Provide a valid operation ID and a single-line reason of up to 500 characters.");
        var action=request.Action switch
        {
            CustomerLedgerAction.SubmitRefund=>"Submit",
            CustomerLedgerAction.ApproveRefund=>"Approve",
            CustomerLedgerAction.RejectRefund=>"Reject",
            CustomerLedgerAction.CancelRefund=>"Cancel",
            _=>throw new InvalidOperationException("Unknown refund decision.")
        };
        var reason=input.Reason.Trim();
        var replay=await Decisions.SingleOrDefaultAsync(x=>x.Id==input.OperationId,ct);
        if(replay is not null)
            return replay.DraftId==row.Id && replay.ActorId==actor && replay.Version-1==input.Version &&
                replay.Action==action && replay.Reason==reason
                ?new(CompanyOutcome.Success,"Refund request status: "+replay.State)
                :new(CompanyOutcome.Conflict,"The operation ID already belongs to another decision.");
        if(row.Version!=input.Version) return new(CompanyOutcome.Conflict,"The refund request changed. Refresh before retrying.");
        if(await db.Set<CustomerPostedRefund>().AnyAsync(x=>x.DraftId==row.Id,ct))
            return Invalid("A posted refund cannot be changed or cancelled.");
        if(year.Status!="Open" || row.RequestDate<year.Start || row.RequestDate>year.End || row.RequestDate>DateOnly.FromDateTime(DateTime.Today))
            return Invalid("The refund request must belong to an open financial year and have a valid date.");
        if((action is "Reject" or "Cancel") && reason.Length==0) return Invalid("Enter a reason for this decision.");
        var historyRows=await Decisions.Where(x=>x.DraftId==row.Id).OrderBy(x=>x.Version).ToArrayAsync(ct);
        var settings=await SettingsStore.ReadCompanyAsync(db,company,ct);
        var frozen="";
        string state;
        var reservationStore=new CustomerRefundStore(db,company,actor);
        var funding=await db.Set<CustomerRefundFunding>().Where(x=>x.DraftId==row.Id).OrderBy(x=>x.RecognitionId)
            .Select(x=>new RefundFundingChoice(x.RecognitionId,x.AmountMinor)).ToArrayAsync(ct);
        if(action=="Submit")
        {
            if(historyRows.Length!=0 || row.State!="Draft" || request.CustomerId!=row.CustomerId ||
                row.AmountMinor<=0 || string.IsNullOrWhiteSpace(row.Reason) ||
                !await db.Set<Customer>().AnyAsync(x=>x.CompanyId==company && x.Id==row.CustomerId && x.Status=="Active",ct))
                return Invalid("Only a valid draft for the selected active customer can be submitted.");
            var policy=settings.Get(SettingsRegistry.RefundApproval);
            var threshold=settings.Get(SettingsRegistry.RefundThreshold);
            var needsApproval=policy==SettingsRegistry.RefundPolicyAll ||
                policy==SettingsRegistry.RefundPolicyThreshold && row.AmountMinor>threshold;
            frozen=JsonSerializer.Serialize(new Submission(row.Id,company,row.CustomerId,year.Id,row.RequestDate,row.AmountMinor,
                row.Reason,row.Reference,row.Remarks,funding,policy,threshold,settings.Get(SettingsRegistry.RefundSelfApproval),needsApproval));
            var changes=funding.Select(x=>new CustomerRefundStore.ReservationChange(EventId(input.OperationId,x.RecognitionId),
                x.RecognitionId,null,x.AmountMinor)).ToArray();
            var held=await reservationStore.TransitionReservationsAsync(row.CustomerId,row.Id,row.Version,false,changes,ct);
            if(held.Outcome!=CompanyOutcome.Success) return held;
            state=needsApproval?Pending:Authorized;
        }
        else
        {
            if(row.State!="Reserved" || historyRows.FirstOrDefault() is not {Action:"Submit"} submission)
                return Invalid("This request has no active submission.");
            var current=historyRows[^1].State;
            if(action=="Cancel"?current is not (Pending or Approved or Authorized):current!=Pending)
                return Invalid("The current refund state does not allow that decision.");
            var snapshot=Read(submission.SnapshotJson);
            if(snapshot.Id!=row.Id || snapshot.Company!=company || snapshot.Customer!=row.CustomerId || snapshot.Year!=year.Id ||
                snapshot.Date!=row.RequestDate || snapshot.AmountMinor!=row.AmountMinor || snapshot.Reason!=row.Reason ||
                snapshot.Reference!=row.Reference || snapshot.Remarks!=row.Remarks || !snapshot.Funding.SequenceEqual(funding))
                return Invalid("The submitted request does not match its frozen snapshot.");
            var active=await Reservations.Where(x=>x.DraftId==row.Id && x.OriginalId==null)
                .Select(x=>new {x.Id,x.RecognitionId,Remaining=x.AmountMinor-Reservations.Where(r=>r.OriginalId==x.Id).Sum(r=>r.AmountMinor)})
                .Where(x=>x.Remaining>0).ToArrayAsync(ct);
            if(action=="Approve")
            {
                if(submission.ActorId==actor && (!maySubmit || !snapshot.SelfApproval || !settings.Get(SettingsRegistry.RefundSelfApproval)))
                    return new(CompanyOutcome.Forbidden,"This request requires a different approver.");
                if(active.Length!=funding.Length || active.Sum(x=>x.Remaining)!=row.AmountMinor ||
                    funding.Any(x=>!active.Any(a=>a.RecognitionId==x.RecognitionId && a.Remaining==x.AmountMinor)) ||
                    !await db.Set<Customer>().AnyAsync(x=>x.CompanyId==company && x.Id==row.CustomerId && x.Status=="Active",ct))
                    return Invalid("Approval requires an active customer and complete reservation funding.");
                row.Version=checked(row.Version+1);
                row.UpdatedBy=actor;
                row.UpdatedUtc=DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
                state=Approved;
            }
            else
            {
                var changes=active.Select(x=>new CustomerRefundStore.ReservationChange(EventId(input.OperationId,x.RecognitionId),
                    x.RecognitionId,x.Id,x.Remaining)).ToArray();
                var released=await reservationStore.TransitionReservationsAsync(row.CustomerId,row.Id,row.Version,true,changes,ct);
                if(released.Outcome!=CompanyOutcome.Success) return released;
                state=action=="Reject"?Rejected:Cancelled;
            }
        }
        db.Add(new CustomerRefundDecision {Id=input.OperationId,DraftId=row.Id,Version=row.Version,Action=action,State=state,
            SnapshotJson=frozen,Reason=reason,ActorId=actor,PostedUtc=DateTime.UtcNow});
        db.Add(new AuditEvent {CompanyId=company,ActorUserId=actor,ActorKind="User",Action="CustomerRefund"+action,
            RecordType="CustomerRefundDraft",RecordId=row.Id.ToString(),ChangesJson=JsonSerializer.Serialize(new {state,row.Version,input.OperationId})});
        await db.SaveChangesAsync(ct);
        return new(CompanyOutcome.Success,"Refund request status: "+state);
    }

    internal static Submission Read(string json)=>JsonSerializer.Deserialize<Submission>(json) ??
        throw new InvalidOperationException("The submitted refund snapshot is missing.");

    internal static Guid EventId(Guid operation,Guid source)
    {
        Span<byte> key=stackalloc byte[32];
        operation.TryWriteBytes(key[..16]);
        source.TryWriteBytes(key[16..]);
        return new Guid(SHA256.HashData(key).AsSpan(0,16));
    }

    private static CustomerLedgerResult Invalid(string message)=>new(CompanyOutcome.InvalidInput,message);
}
