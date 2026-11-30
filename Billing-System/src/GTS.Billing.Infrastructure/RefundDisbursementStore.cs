using System.Text.Json;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;
using static GTS.Billing.Application.RefundRequestStatus;

namespace GTS.Billing.Infrastructure;

internal sealed class RefundDisbursementStore(BillingDbContext db,Company company,Guid actor)
{
    internal static bool Handles(CustomerLedgerAction action)=>action is CustomerLedgerAction.RefundPaymentDetails or
        CustomerLedgerAction.SaveRefundPayment or CustomerLedgerAction.PostRefundPayment or CustomerLedgerAction.ReapproveRefundPayment or
        CustomerLedgerAction.ReviewOutgoingRefundIdentity or CustomerLedgerAction.AssessOutgoingRefundIdentity;

    internal async Task<CustomerLedgerResult> RunAsync(CustomerLedgerRequest request,FinancialYear year,
        bool viewPosted,bool viewLines,bool viewAudit,CancellationToken ct)
    {
        var cmd=request.RefundPayment;
        var row=await db.Set<CustomerRefundDraft>().SingleOrDefaultAsync(x=>x.CompanyId==company.Id &&
            x.FinancialYearId==year.Id && x.Id==cmd!.DraftId &&
            (request.CustomerId==null || x.CustomerId==request.CustomerId),ct);
        if(row is null) return Invalid("Select a refund request in the active company and year.");
        if(request.Action==CustomerLedgerAction.PostRefundPayment && (cmd!.OperationId==Guid.Empty || cmd.Payments is not null))
            return Invalid("Posting requires an operation ID and the saved preparation version. Save payment changes before posting.");
        var prep=await db.Set<RefundPaymentPreparation>().SingleOrDefaultAsync(x=>x.DraftId==row.Id,ct);
        var posted=await db.Set<CustomerPostedRefund>().SingleOrDefaultAsync(x=>x.DraftId==row.Id,ct);
        if(posted is not null)
        {
            if(request.Action==CustomerLedgerAction.PostRefundPayment)
            {
                if(posted.OperationId!=cmd!.OperationId || posted.RequestVersion!=cmd.RequestVersion ||
                    posted.PreparationVersion!=cmd.PreparationVersion || posted.ActorId!=actor)
                    return new(CompanyOutcome.Conflict,"This refund already has a different posted operation.");
            }
            else if(request.Action!=CustomerLedgerAction.RefundPaymentDetails)
                return Invalid("The refund has already been posted.");
            if(!viewPosted && request.Action==CustomerLedgerAction.RefundPaymentDetails)
                return new(CompanyOutcome.Forbidden,"Posted refund visibility is required.");
            var records=viewLines?await db.Set<RefundPaymentLine>().AsNoTracking()
                .Where(x=>x.CompanyId==company.Id && x.DraftId==row.Id).OrderBy(x=>x.Line).ToArrayAsync(ct):[];
            var postedLines=records.Select(x=>new RefundPaymentInput(x.Id,x.Mode,x.AmountMinor,x.EffectiveDate,
                ChequeDate:x.ChequeDate)).ToArray();
            var postedIdentities=records.Select(x=>new PostedRefundIdentity(x.Line,
                RefundAdjustmentIdentity.Mask(x.Account),
                RefundAdjustmentIdentity.Mask(x.Mode=="Cheque"?x.ChequeNumber:x.ExternalIdentity??""),
                RefundAdjustmentIdentity.Mask(x.OriginalPaymentReference??""),RefundAdjustmentIdentity.Mask(x.Reference),
                x.Mode=="Cash"?"Not applicable":x.ExternalIdentity is null?"Legacy identity unavailable":"Operator-attested")).ToArray();
            var by=viewAudit?await db.Set<User>().Where(x=>x.Id==posted.ActorId).Select(x=>x.Username).SingleAsync(ct):null;
            return new(CompanyOutcome.Success,"Refund recorded as "+posted.Number+".",
                RefundPayment:new(row.Id,row.Version,posted.PreparationVersion,row.AmountMinor,"Posted","Posting complete.",false,
                    posted.Number,postedLines,viewLines?await FundingViewAsync(row.Id,ct):null,viewAudit?posted.PostedUtc:null,by,
                    viewLines?await new RefundCorrectionStore(db,company.Id,actor).StatusesAsync(null,row.CustomerId,row.Id,null,ct):null,
                     PostingOperationId:posted.ActorId==actor?posted.OperationId:Guid.Empty,PostedIdentities:postedIdentities));
        }

        var decisions=await db.Set<CustomerRefundDecision>().Where(x=>x.DraftId==row.Id).OrderBy(x=>x.Version).ToArrayAsync(ct);
        if(row.State!="Reserved" || decisions.FirstOrDefault() is not {Action:"Submit"} submitted ||
            decisions[^1].State is not (Approved or Authorized))
            return Invalid("Only approved or authorized unpaid requests can be prepared or posted.");
        if(year.Status!="Open" || row.RequestDate<year.Start || row.RequestDate>year.End ||
            !await db.Set<Customer>().AnyAsync(x=>x.CompanyId==company.Id && x.Id==row.CustomerId && x.Status=="Active",ct))
            return Invalid("Choose an active customer and a refund in an open financial year.");
        var frozen=CustomerRefundWorkflow.Read(submitted.SnapshotJson);
        var funding=await db.Set<CustomerRefundFunding>().Where(x=>x.DraftId==row.Id).OrderBy(x=>x.RecognitionId)
            .Select(x=>new RefundFundingChoice(x.RecognitionId,x.AmountMinor)).ToArrayAsync(ct);
        if(frozen.Id!=row.Id || frozen.Company!=company.Id || frozen.Customer!=row.CustomerId || frozen.Year!=year.Id ||
            frozen.Date!=row.RequestDate || frozen.AmountMinor!=row.AmountMinor || frozen.Reason!=row.Reason ||
            frozen.Reference!=row.Reference || frozen.Remarks!=row.Remarks || !frozen.Funding.SequenceEqual(funding) ||
            funding.Sum(x=>x.AmountMinor)!=row.AmountMinor)
            return Invalid("The request no longer matches its frozen funding and details.");
        var hold=await db.Set<CustomerRefundReservation>().Where(x=>x.DraftId==row.Id)
            .GroupBy(x=>x.RecognitionId).Select(x=>new {Id=x.Key,Amount=x.Sum(y=>y.OriginalId==null?y.AmountMinor:-y.AmountMinor)})
            .ToDictionaryAsync(x=>x.Id,x=>x.Amount,ct);
        var allocation=new CustomerAllocationStore(db,company.Id,actor);
        var current=(await allocation.FundsAsync(row.CustomerId,DateOnly.FromDateTime(DateTime.Today),ct)).ToDictionary(x=>x.Id);
        if(hold.Count!=funding.Length || funding.Any(x=>hold.GetValueOrDefault(x.RecognitionId)!=x.AmountMinor ||
            !current.TryGetValue(x.RecognitionId,out var available) || available.HistoricalFree<available.Reserved))
            return Invalid("The refund no longer has complete, available source reservations.");

        var settings=await SettingsStore.ReadCompanyAsync(db,company.Id,ct);
        var currentPolicy=settings.Get(SettingsRegistry.RefundApproval);
        var threshold=settings.Get(SettingsRegistry.RefundThreshold);
        var selfAllowed=settings.Get(SettingsRegistry.RefundSelfApproval);
        var approval=decisions.LastOrDefault(x=>x.Action=="Approve");
        var independentNeeded=(frozen.RequiresApproval || currentPolicy==SettingsRegistry.RefundPolicyAll ||
             currentPolicy==SettingsRegistry.RefundPolicyThreshold && row.AmountMinor>threshold) &&
             (approval is null || approval.ActorId==submitted.ActorId && (!frozen.SelfApproval || !selfAllowed));
        var evidence=JsonSerializer.Serialize(new {Frozen=submitted.Id,Approval=approval?.Id,Current=currentPolicy,
            ThresholdMinor=threshold,SelfApproval=selfAllowed,row.Version,IndependentRequired=independentNeeded});
        var reapproval=await db.Set<RefundPaymentReapproval>().Where(x=>x.DraftId==row.Id && x.RequestVersion==row.Version &&
            x.PolicyEvidence==evidence && x.ActorId!=submitted.ActorId).OrderBy(x=>x.PostedUtc).ThenBy(x=>x.Id).FirstOrDefaultAsync(ct);
        var needsReapproval=independentNeeded && reapproval is null;
        var policyStatus=needsReapproval?"Independent approval is required under the applicable policies.":"Approval requirements are satisfied.";
        if(request.Action==CustomerLedgerAction.RefundPaymentDetails)
        {
            var lines=viewLines && prep is not null ? Read(prep.PaymentJson):null;
            return new(CompanyOutcome.Success,RefundPayment:new(row.Id,row.Version,prep?.Version??0,row.AmountMinor,
                decisions[^1].State,policyStatus,needsReapproval,Payments:lines,Funding:viewLines?await FundingViewAsync(row.Id,ct):null,
                PostingOperationId:viewLines && prep?.PostingRequestVersion==row.Version?prep?.PostingOperationId??Guid.Empty:Guid.Empty));
        }
        if(row.Version!=cmd!.RequestVersion)
            return new(CompanyOutcome.Conflict,"The refund request changed. Reopen it before continuing.");
        if(request.Action==CustomerLedgerAction.ReapproveRefundPayment)
        {
            var existing=await db.Set<RefundPaymentReapproval>().SingleOrDefaultAsync(x=>x.Id==cmd.OperationId,ct);
            if(existing is not null)
                return existing.DraftId==row.Id && existing.RequestVersion==row.Version && existing.ActorId==actor && existing.PolicyEvidence==evidence
                    ?new(CompanyOutcome.Success,"Independent approval was already recorded.")
                    :new(CompanyOutcome.Conflict,"The approval operation ID is already in use.");
            if(!needsReapproval || actor==submitted.ActorId || cmd.OperationId==Guid.Empty)
                return Invalid("An independent approver is required for this policy change.");
            db.Add(new RefundPaymentReapproval {Id=cmd.OperationId,DraftId=row.Id,RequestVersion=row.Version,
                PolicyEvidence=evidence,ActorId=actor,PostedUtc=DateTime.UtcNow});
            Audit(row.Id,"CustomerRefundPaymentReapproved",new {cmd.OperationId,Policy=evidence});
            await db.SaveChangesAsync(ct);
            return new(CompanyOutcome.Success,"Independent approval recorded.");
        }
        if((prep?.Version??0)!=cmd.PreparationVersion)
            return new(CompanyOutcome.Conflict,"The payment preparation changed. Reopen it before continuing.");
        var saving=request.Action==CustomerLedgerAction.SaveRefundPayment;
        if(request.Action==CustomerLedgerAction.PostRefundPayment && (needsReapproval || prep is null || cmd.OperationId==Guid.Empty))
            return Invalid(needsReapproval?policyStatus:"Save the complete payment plan before posting.");
        var reviewing=request.Action==CustomerLedgerAction.ReviewOutgoingRefundIdentity;
        var assessing=request.Action==CustomerLedgerAction.AssessOutgoingRefundIdentity;
        if(!saving && !reviewing && !assessing && (prep!.PostingRequestVersion!=row.Version || prep.PostingOperationId!=cmd.OperationId))
            return new(CompanyOutcome.Conflict,"Reload the saved posting operation, or resave a preparation created before the upgrade.");
        if((reviewing || assessing) && (cmd.Payments is not null || prep?.PostingOperationId is null || prep.PostingRequestVersion!=row.Version ||
            request.OutgoingDecision is not {AlternateIdentity:null}))
            return Invalid("Choose an exact saved preparation and payment to review.");
        var identities=new OutgoingRefundIdentityStore(db,company.Id,actor);
        var inputs=saving?cmd.Payments:Read(prep!.PaymentJson);
        if(inputs is not {Count:>0 and <=50} || inputs.Any(x=>x.Id==Guid.Empty) ||
            inputs.Select(x=>x.Id).Distinct().Count()!=inputs.Count)
            return Invalid("Enter up to 50 distinct refund payment lines.");
        var ledger=new CustomerLedgerPosting(db,company.Id,actor);
        var cutoff=await ledger.ActiveOpenings.Where(x=>x.CustomerId==row.CustomerId).Select(x=>(DateOnly?)x.EffectiveDate).MaxAsync(ct);
        CustomerLedgerResult AssessmentResult(OutgoingRefundReviewAssessment assessment)=>
            new(CompanyOutcome.Success,assessment.Message,RefundPayment:new(row.Id,row.Version,prep!.Version,
                row.AmountMinor,decisions[^1].State,policyStatus,needsReapproval,IdentityAssessment:assessment));
        var payments=new List<RefundPaymentLine>();
        long total=0;
        foreach(var input in inputs)
        {
            if(!RefundDisbursementModes.All.Contains(input.Mode) || input.AmountMinor<=0 ||
                input.AmountMinor>row.AmountMinor-total || input.EffectiveDate<row.RequestDate || input.EffectiveDate>year.End ||
                input.EffectiveDate<cutoff || !Valid(input.Account,120) || !Valid(input.Reference,120) || !Valid(input.Remarks,500) ||
                !Valid(input.ChequeNumber,80))
                return Invalid("Check payment modes, exact amounts, effective dates and the customer opening cutoff.");
            if(input.Mode=="Cheque"
                ?input.ChequeDate is not DateOnly chequeDate || chequeDate<row.RequestDate || chequeDate>input.EffectiveDate
                :input.ChequeNumber.Length!=0 || input.ChequeDate is not null)
                return Invalid("Cheque payments require a cheque number and a date between the request and intended payment date.");
            var identity=input.Mode=="Cash"?null:await identities.ResolveAsync(input.Mode,input.Identity,input.ChequeNumber,ct);
            if(input.Mode=="Cash" ? input.Identity is not null : identity is null)
                return Invalid("For noncash payments select a canonical outgoing account and supply the actual instrument identity and evidence.");
            if(identity is not null)
            {
                if(input.Mode!="Cheque" && string.Equals(identity.Value,input.Reference.Trim(),StringComparison.Ordinal))
                    return Invalid("Keep the outgoing transaction identity separate from the descriptive reference.");
                var target=(reviewing || assessing) && request.OutgoingDecision!.PaymentId==input.Id;
                var repeated=inputs.Any(other=>other.Id!=input.Id &&
                    (input.Mode!="Cheque" && other.Mode is not ("Cash" or "Cheque") &&
                        other.Identity?.TransactionId==identity.Value)) ||
                    payments.Any(x=>x.IdentityNamespace==identity.Namespace && x.ExternalIdentity==identity.Value);
                if(repeated || await identities.ClaimedAsync(identity,ct))
                {
                    var message=repeated?"This outgoing identity is repeated in the same payment preparation.":
                        await identities.ClaimedInNamespaceAsync(identity,ct)
                            ?"This outgoing identity is already recorded."
                            :"Another issuer namespace already contains this electronic ID. GTS blocks the collision until the namespaces can be verified.";
                    if(assessing && target) return AssessmentResult(new("HardConflict",null,[],null,message));
                    return new(CompanyOutcome.Conflict,message);
                }
                if(!saving || input.Mode=="Cheque")
                {
                    var matches=await identities.MatchesAsync(input,identity,inputs,ct);
                    if(matches.Any(x=>x.Category=="UnresolvedHistoricalCheque"))
                    {
                        const string message="A historical cheque with that number needs reconciliation before this instrument can be recorded.";
                        if(assessing && target) return AssessmentResult(new("Blocked",null,matches,null,message));
                        return Invalid(message);
                    }
                    var key=saving?null:OutgoingRefundIdentityStore.ReviewKey(row,prep!,input,identity,inputs,matches);
                    if(assessing && target)
                        return AssessmentResult(await identities.AssessmentAsync(row.Id,input.Id,prep!.ActorId,key!,matches,ct));
                    if(reviewing && target)
                    {
                        if(matches.Length==0 || request.OutgoingDecision!.AssessmentFingerprint!=key)
                            return new(CompanyOutcome.Conflict,"The assessment changed. Refresh it and review the current matches before recording a decision.");
                        return await identities.ReviewAsync(row.Id,key!,prep!.ActorId,input.Id,matches,
                            request.OutgoingDecision.Reason,ct);
                    }
                    if(!reviewing && !assessing && matches.Length>0)
                    {
                        var assessment=await identities.AssessmentAsync(row.Id,input.Id,prep!.ActorId,key!,matches,ct);
                        if(assessment.Status!="Current") return new(CompanyOutcome.Conflict,assessment.Message);
                    }
                }
            }
            payments.Add(new RefundPaymentLine {Id=input.Id,DraftId=row.Id,CompanyId=company.Id,Line=payments.Count+1,
                AmountMinor=input.AmountMinor,EffectiveDate=input.EffectiveDate,Mode=input.Mode,Account=identity?.Account.MaskedLabel??input.Account.Trim(),
                Reference=input.Reference.Trim(),Remarks=input.Remarks.Trim(),DuplicateKey=identity?.Key,
                OutgoingAccountId=identity?.Account.Id,IdentityNamespace=identity?.Namespace,ExternalIdentity=identity?.Value,
                EvidenceReference=identity?.Evidence,OriginalPaymentReference=identity?.Original,
                ChequeNumber=input.ChequeNumber,ChequeDate=input.ChequeDate});
            total=checked(total+input.AmountMinor);
        }
        if(total!=row.AmountMinor) return Invalid("The payment total must equal the authorized refund amount.");
        if(reviewing || assessing)
            return Invalid("Select a saved noncash payment line to assess.");
        if(saving)
        {
            if(prep is null) {prep=new RefundPaymentPreparation {DraftId=row.Id};db.Add(prep);}
            prep.Version=checked(prep.Version+1);
            prep.PaymentJson=JsonSerializer.Serialize(inputs);
            prep.PostingOperationId=Guid.NewGuid();
            prep.PostingRequestVersion=row.Version;
            prep.ActorId=actor;
            prep.UpdatedUtc=DateTime.UtcNow;
            Audit(row.Id,"CustomerRefundPaymentPrepared",new {prep.Version,TotalMinor=total,Lines=payments.Count});
            await db.SaveChangesAsync(ct);
            return new(CompanyOutcome.Success,"Refund payment details saved.");
        }
        if(await db.Set<CustomerPostedRefund>().AnyAsync(x=>x.CompanyId==company.Id && x.OperationId==cmd.OperationId,ct))
            return new(CompanyOutcome.Conflict,"The posting operation ID is already in use.");
        var series=await db.Set<DocumentNumberingSeries>().Where(x=>x.CompanyId==company.Id && x.FinancialYearId==year.Id &&
            x.DocumentType==DocumentTypes.CustomerAdvanceRefund && x.IsActive && x.IsDefault &&
            db.Set<GstRegistration>().Any(r=>r.CompanyId==company.Id && r.Id==x.GstRegistrationId && r.IsActive))
            .Take(2).ToArrayAsync(ct);
        if(series.Length!=1) return Invalid("Configure exactly one active default Customer Advance Refund series for this company and year.");
        var selected=series[0];
        var counter=await db.Set<NumberCounter>().SingleOrDefaultAsync(x=>x.CompanyId==company.Id && x.SeriesId==selected.Id &&
            x.FinancialYearId==year.Id,ct);
        var sequence=counter?.NextNumber??selected.StartingNumber;
        var format=DocumentNumberFormat.Create(new(Code:selected.Code,Prefix:selected.Prefix,Suffix:selected.Suffix,
            Separator:selected.Separator,Padding:selected.Padding),company.Code,year.Code);
        if(format is null || sequence<1 || sequence>format.Maximum) return Invalid("The refund series cannot issue another number.");
        var official=format.Render(sequence);
        var now=DateTime.UtcNow;
        var issued=new DocumentNumberLedger {CompanyId=company.Id,SeriesId=selected.Id,FinancialYearId=year.Id,
            GstRegistrationId=selected.GstRegistrationId,Sequence=sequence,CompleteNumber=official,RecordedUtc=now};
        if(counter is null) db.Add(new NumberCounter {CompanyId=company.Id,SeriesId=selected.Id,FinancialYearId=year.Id,NextNumber=checked(sequence+1)});
        else counter.NextNumber=checked(sequence+1);
        db.Add(issued);
        await db.SaveChangesAsync(ct);
        var postedEvidence=JsonSerializer.Serialize(new {Policy=evidence,ReapprovalId=reapproval?.Id});
        db.Add(new CustomerPostedRefund {DraftId=row.Id,CompanyId=company.Id,NumberLedgerId=issued.Id,OperationId=cmd.OperationId,
            RequestVersion=row.Version,PreparationVersion=prep!.Version,ActorId=actor,Number=official,PolicyEvidence=postedEvidence,PostedUtc=now});
        await db.SaveChangesAsync(ct);
        db.AddRange(payments);
        await db.SaveChangesAsync(ct);
        var sources=funding.OrderBy(x=>current[x.RecognitionId].Date)
            .ThenBy(x=>x.RecognitionId).ToArray();
        var availableMinor=sources.Select(x=>x.AmountMinor).ToArray();
        var assignments=new List<RefundPaymentFunding>();
        var index=0;
        foreach(var payment in payments.OrderBy(x=>x.EffectiveDate).ThenBy(x=>x.Line))
        {
            var remaining=payment.AmountMinor;
            while(remaining>0)
            {
                var assigned=Math.Min(remaining,availableMinor[index]);
                assignments.Add(new RefundPaymentFunding {DraftId=row.Id,PaymentId=payment.Id,
                    RecognitionId=sources[index].RecognitionId,AmountMinor=assigned});
                remaining=checked(remaining-assigned);
                availableMinor[index]=checked(availableMinor[index]-assigned);
                if(availableMinor[index]==0) index++;
            }
        }
        db.AddRange(assignments);
        await db.SaveChangesAsync(ct);
        foreach(var payment in payments.Where(x=>x.Mode!="Cheque"))
        {
            if(await ledger.StageAsync(new CustomerLedgerEntry {CompanyId=company.Id,CustomerId=row.CustomerId,FinancialYearId=year.Id,
                Source="RefundPayment",DocumentId=payment.Id,DebitMinor=payment.AmountMinor,EffectiveDate=payment.EffectiveDate,
                ActorId=actor,PostedUtc=now,Reference=official},ct) is null)
                throw new InvalidOperationException("A conflicting refund debit exists.");
        }
        await RefundAdjustmentIdentity.StageAsync(db,company,row.Id,row.CustomerId,issued,new
        {
            Version=1,Type="Advance Refund",Number=official,Year=year.Code,EffectiveDate=row.RequestDate,PostedUtc=now,
            row.AmountMinor,row.Reason,row.Remarks,
            Payments=payments.Select(p=>new {p.Line,p.Mode,p.AmountMinor,p.EffectiveDate,
                Reference=RefundAdjustmentIdentity.Mask(p.Mode=="Cheque"?p.ChequeNumber:p.Reference),
                Status=p.Mode=="Cheque"?"Pending clearance":p.EffectiveDate>DateOnly.FromDateTime(DateTime.Today)?"Scheduled":"Recognized"}),
            Funding=sources.Select(x=>new {x.RecognitionId,x.AmountMinor,Reference=current[x.RecognitionId].Number}),Assignments=assignments
        },ct);
        Audit(row.Id,"CustomerRefundPosted",new {official,cmd.OperationId,Policy=postedEvidence,Funding=assignments,
            Payments=payments.Select(x=>new {x.Id,x.EffectiveDate,x.AmountMinor})});
        await db.SaveChangesAsync(ct);
        return new(CompanyOutcome.Success,"Refund recorded as "+official+".",RefundPayment:
            new(row.Id,row.Version,prep.Version,row.AmountMinor,"Posted","Posting complete.",false,official));
    }

    private async Task<RefundDisbursementFunding[]> FundingViewAsync(Guid draft,CancellationToken ct)=>
        await (from item in db.Set<CustomerRefundFunding>()
               join entry in db.Set<CustomerLedgerEntry>() on item.RecognitionId equals entry.Id
               where item.DraftId==draft && entry.CompanyId==company.Id
               orderby entry.EffectiveDate,entry.PostedUtc,entry.Id
               select new RefundDisbursementFunding(item.RecognitionId,entry.Reference,entry.EffectiveDate,item.AmountMinor)).ToArrayAsync(ct);

    private static RefundPaymentInput[] Read(string json)=>JsonSerializer.Deserialize<RefundPaymentInput[]>(json) ??
        throw new InvalidOperationException("Refund payment preparation could not be loaded.");
    private static bool Valid(string text,int limit)=>text.Length<=limit && !text.Any(char.IsControl);
    private static CustomerLedgerResult Invalid(string message)=>new(CompanyOutcome.InvalidInput,message);
    private void Audit(Guid id,string action,object details)=>db.Add(new AuditEvent {CompanyId=company.Id,
        ActorUserId=actor,ActorKind="User",Action=action,RecordType="CustomerRefundDraft",RecordId=id.ToString(),
        ChangesJson=JsonSerializer.Serialize(details)});
}
