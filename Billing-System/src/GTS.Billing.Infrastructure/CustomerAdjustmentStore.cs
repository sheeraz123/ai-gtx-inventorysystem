using System.Text.Json;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;
using static GTS.Billing.Application.RefundRequestStatus;

namespace GTS.Billing.Infrastructure;

internal sealed class CustomerAdjustmentStore(BillingDbContext db,Company company,Guid actor,Func<string,bool> can)
{
    private sealed record Policy(string Name,long ThresholdMinor,bool SelfApproval)
    {
        internal bool Requires(long amount)=>Name=="Approval Required for All" ||
            Name=="Approval Required Above Threshold" && amount>ThresholdMinor;
    }
    private sealed record Submission(AdjustmentInput Values,Policy Policy,bool RequiresApproval);
    private sealed record ApprovalEvidence(Guid SubmissionId,Policy EvaluatedPolicy);

    private IQueryable<CustomerAdjustment> Drafts=>db.Set<CustomerAdjustment>().Where(x=>x.CompanyId==company.Id);
    private DbSet<CustomerAdjustmentDecision> Decisions=>db.Set<CustomerAdjustmentDecision>();
    private DbSet<CustomerPostedAdjustment> Posted=>db.Set<CustomerPostedAdjustment>();

    internal static bool Handles(CustomerLedgerAction action)=>action is CustomerLedgerAction.Adjustments or
        CustomerLedgerAction.AdjustmentApprovals or CustomerLedgerAction.AdjustmentDetails or CustomerLedgerAction.AdjustmentInvoices or
        CustomerLedgerAction.AdjustmentHistory or CustomerLedgerAction.SaveAdjustment or CustomerLedgerAction.SubmitAdjustment or
        CustomerLedgerAction.ApproveAdjustment or CustomerLedgerAction.RejectAdjustment or CustomerLedgerAction.CancelAdjustment or
        CustomerLedgerAction.ReapproveAdjustment or CustomerLedgerAction.PostAdjustment;

    internal async Task<CustomerLedgerResult> RunAsync(CustomerLedgerRequest request,FinancialYear year,CancellationToken ct)
    {
        var action=request.Action;
        var scoped=Drafts.Where(x=>x.FinancialYearId==year.Id && (request.CustomerId==null || x.CustomerId==request.CustomerId));
        if(action==CustomerLedgerAction.AdjustmentInvoices)
        {
            if(request.CustomerId is not Guid customer) return Invalid("Choose the customer before searching for an invoice.");
            var term=request.Search.Trim().ToUpperInvariant();
            if(term.Length is <3 or >80) return new(CompanyOutcome.Success,Options:[]);
            return new(CompanyOutcome.Success,Options:await InvoiceReferences(customer).Where(x=>x.Number!=null && x.Number.ToUpper().Contains(term))
                .OrderBy(x=>x.Number).Take(50).Select(x=>new CustomerLedgerOption(x.Id,x.Number!,x.Date,null)).ToArrayAsync(ct));
        }
        if(action is CustomerLedgerAction.Adjustments or CustomerLedgerAction.AdjustmentApprovals)
        {
            var showPosted=can("ViewPosted");
            var onlyRequests=action==CustomerLedgerAction.AdjustmentApprovals;
            var rows=await (from d in scoped
                join c in db.Set<Customer>() on new {d.CompanyId,Id=d.CustomerId} equals new {c.CompanyId,c.Id}
                where (showPosted || !Posted.Any(p=>p.DraftId==d.Id)) && (!onlyRequests || Decisions.Any(e=>e.DraftId==d.Id))
                orderby d.EffectiveDate descending,d.Id
                select new {d,Customer=c.Code+" — "+c.LegalName,
                    Number=Posted.Where(p=>p.DraftId==d.Id).Select(p=>p.Number).FirstOrDefault(),
                    State=Decisions.Where(e=>e.DraftId==d.Id).OrderByDescending(e=>e.Version).Select(e=>e.State).FirstOrDefault(),
                    Frozen=Decisions.Where(e=>e.DraftId==d.Id && e.Kind=="Submit").Select(e=>e.EvidenceJson).FirstOrDefault()})
                .ToArrayAsync(ct);
            return new(CompanyOutcome.Success,Adjustments:rows.Select(x=>new AdjustmentRow(x.d.Id,x.d.Version,x.d.CustomerId,x.Customer,
                x.d.Direction,x.d.EffectiveDate,x.d.AmountMinor,x.Number is not null?"Posted":x.State??"Draft",x.Number,
                x.Frozen is null?null:Read<Submission>(x.Frozen).Policy.Name)).ToArray());
        }
        if(action==CustomerLedgerAction.SaveAdjustment)
            return await SaveAsync(request,scoped,year,ct);

        var command=request.AdjustmentCommand;
        var id=command?.Id??request.OriginalId;
        var row=await scoped.SingleOrDefaultAsync(x=>x.Id==id,ct);
        if(row is null) return new(CompanyOutcome.NotFound,"The adjustment does not exist in the selected company, year and customer scope.");
        var prior=await Decisions.Where(x=>x.DraftId==row.Id).OrderBy(x=>x.Version).ToArrayAsync(ct);
        var posted=await Posted.SingleOrDefaultAsync(x=>x.DraftId==row.Id && x.CompanyId==company.Id,ct);
        if(action is CustomerLedgerAction.AdjustmentDetails or CustomerLedgerAction.AdjustmentHistory && posted is not null && !can("ViewPosted"))
            return Forbidden();
        if(action==CustomerLedgerAction.AdjustmentHistory)
        {
            var timeline=await (from d in Decisions join user in db.Set<User>() on d.ActorId equals user.Id
                where d.DraftId==row.Id orderby d.Version
                select new AdjustmentDecisionRow(d.Kind,d.State,d.Reason,user.Username,d.PostedUtc)).ToListAsync(ct);
            if(posted is not null)
            {
                var user=await db.Set<User>().Where(x=>x.Id==posted.ActorId).Select(x=>x.Username).SingleAsync(ct);
                timeline.Add(new("Post","Posted","",user,posted.PostedUtc));
            }
            return new(CompanyOutcome.Success,AdjustmentHistory:timeline);
        }

        var state=prior.LastOrDefault()?.State??"Draft";
        var first=prior.FirstOrDefault(x=>x.Kind=="Submit");
        var frozen=first is null?null:Read<Submission>(first.EvidenceJson);
        var current=await CurrentPolicyAsync(row.Direction,ct);
        var approval=prior.LastOrDefault(x=>x.Kind is "Approve" or "Reapprove");
        var requiresApproval=frozen is not null && (frozen.RequiresApproval || current.Requires(row.AmountMinor));
        var needsReapproval=(state is Authorized or Approved) && requiresApproval &&
            (approval is null || approval.ActorId==first!.ActorId && (!frozen!.Policy.SelfApproval || !current.SelfApproval));
        if(action==CustomerLedgerAction.AdjustmentDetails)
        {
            var date=row.EffectiveDate;
            var legacy=await db.Set<SalesInvoice>().AnyAsync(x=>x.CompanyId==company.Id && x.CustomerId==row.CustomerId &&
                x.Date<=date && x.LedgerId!=null && !db.Set<CustomerLedgerEntry>().Any(e=>e.CompanyId==company.Id &&
                    e.Source=="Invoice" && e.DocumentId==x.Id),ct);
            var invoice=row.InvoiceId is Guid invoiceId?await db.Set<SalesInvoice>().Where(x=>x.CompanyId==company.Id &&
                x.CustomerId==row.CustomerId && x.Id==invoiceId).Select(x=>x.Number).SingleOrDefaultAsync(ct):null;
            var actorName=posted is not null && can("ViewAudit")?await db.Set<User>().Where(x=>x.Id==posted.ActorId)
                .Select(x=>x.Username).SingleAsync(ct):null;
            return new(CompanyOutcome.Success,Adjustment:new(Input(row),posted is null?state:"Posted",posted?.Number,
                $"Frozen: {frozen?.Policy.Name??"Not submitted"} · Current: {current.Name}"+(needsReapproval?" · Independent reapproval required":""),
                posted is null && needsReapproval,legacy,invoice,actorName is null?null:posted?.PostedUtc,actorName));
        }

        var permission=action switch
        {
            CustomerLedgerAction.SubmitAdjustment=>"Submit",
            CustomerLedgerAction.ApproveAdjustment or CustomerLedgerAction.ReapproveAdjustment=>"Approve"+row.Direction,
            CustomerLedgerAction.RejectAdjustment=>"Reject",
            CustomerLedgerAction.CancelAdjustment=>"Cancel",
            CustomerLedgerAction.PostAdjustment=>"Post"+row.Direction,
            _=>throw new InvalidOperationException("Unsupported adjustment action.")
        };
        if(!can(permission)) return Forbidden();
        if(command is null || command.OperationId==Guid.Empty || !Text(command.Reason,500))
            return Invalid("A stable operation and valid decision reason are required.");
        if(action==CustomerLedgerAction.PostAdjustment && posted is not null)
            return posted.ActorId==actor && posted.OperationId==command.OperationId && posted.RequestVersion==command.Version &&
                command.Reason.Length==0
                ?new(CompanyOutcome.Success,"Adjustment recorded as "+posted.Number+".")
                :new(CompanyOutcome.Conflict,"This adjustment already has a different posting operation.");

        var kind=action switch
        {
            CustomerLedgerAction.SubmitAdjustment=>"Submit",CustomerLedgerAction.ApproveAdjustment=>"Approve",
            CustomerLedgerAction.ReapproveAdjustment=>"Reapprove",CustomerLedgerAction.RejectAdjustment=>"Reject",
            CustomerLedgerAction.CancelAdjustment=>"Cancel",_=>"Post"
        };
        var reason=command.Reason.Trim();
        var replay=await Decisions.SingleOrDefaultAsync(x=>x.Id==command.OperationId,ct);
        if(replay is not null)
            return replay.DraftId==row.Id && replay.ActorId==actor && replay.Kind==kind &&
                replay.Version-1==command.Version && replay.Reason==reason
                ?new(CompanyOutcome.Success,"Adjustment status: "+replay.State)
                :new(CompanyOutcome.Conflict,"The operation ID is already used by a different adjustment decision.");
        if(posted is not null) return Invalid("A posted adjustment cannot be changed.");
        if(row.Version!=command.Version) return new(CompanyOutcome.Conflict,"The adjustment changed. Refresh before continuing.");
        if((kind is "Cancel" or "Reject") && reason.Length==0) return Invalid("Enter a reason for this decision.");
        if(kind=="Post" && command.Reason.Length!=0) return Invalid("Posting does not accept a decision reason.");
        if(kind is not ("Cancel" or "Reject") && await ValidateAsync(Input(row),year,ct) is {} invalid) return invalid;
        if(kind=="Reject" && (year.Status!="Open" || row.EffectiveDate<year.Start || row.EffectiveDate>year.End))
            return Invalid("Use cancellation for an unposted request in a closed or changed year.");
        if(kind!="Submit" && (frozen is null || (frozen.Values with {Version=row.Version})!=Input(row)))
            return Invalid("The request does not match its frozen submission.");

        string next;
        string evidence="";
        switch(kind)
        {
            case "Submit" when state=="Draft":
                var needsApproval=current.Requires(row.AmountMinor);
                next=needsApproval?Pending:Authorized;
                evidence=JsonSerializer.Serialize(new Submission(Input(row),current,needsApproval));
                break;
            case "Approve" when state==Pending:
                if(first!.ActorId==actor && (!can("Submit") || !frozen!.Policy.SelfApproval || !current.SelfApproval))
                    return Forbidden("This adjustment requires a different approver.");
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
                return await PostAsync(row,year,command,first!,approval,current,ct);
            default:
                return Invalid("The current adjustment state does not allow this operation.");
        }
        var now=DateTime.UtcNow;
        row.Version=checked(row.Version+1);
        row.UpdatedUtc=now;
        row.UpdatedBy=actor;
        await db.SaveChangesAsync(ct);
        db.Add(new CustomerAdjustmentDecision {Id=command.OperationId,DraftId=row.Id,Version=row.Version,Kind=kind,
            State=next,EvidenceJson=evidence,Reason=reason,ActorId=actor,PostedUtc=now});
        Audit(row.Id,"CustomerAdjustment"+kind,new {next,command.OperationId,row.Version});
        await db.SaveChangesAsync(ct);
        return new(CompanyOutcome.Success,"Adjustment status: "+next);
    }

    private async Task<CustomerLedgerResult> SaveAsync(CustomerLedgerRequest request,IQueryable<CustomerAdjustment> scoped,
        FinancialYear year,CancellationToken ct)
    {
        if(request.Adjustment is not {} input || request.CustomerId!=input.CustomerId) return Invalid("Choose the adjustment customer.");
        if(input.Direction is not ("Debit" or "Credit")) return Invalid("Select the adjustment direction.");
        if(!can("Manage"+input.Direction)) return Forbidden();
        if(await ValidateAsync(input,year,ct) is {} failure) return failure;
        var row=input.Id==Guid.Empty?null:await scoped.SingleOrDefaultAsync(x=>x.Id==input.Id,ct);
        if(input.Id!=Guid.Empty && row is null) return new(CompanyOutcome.NotFound,"The adjustment draft is no longer available.");
        if(row is not null && (row.Version!=input.Version || row.Direction!=input.Direction ||
            await Decisions.AnyAsync(x=>x.DraftId==row.Id,ct)))
            return new(CompanyOutcome.Conflict,"Reopen a current draft with the same direction before editing.");
        var now=DateTime.UtcNow;
        var creating=row is null;
        if(row is null)
        {
            row=new CustomerAdjustment {CompanyId=company.Id,CustomerId=input.CustomerId,FinancialYearId=year.Id,
                Direction=input.Direction,CreatedBy=actor,CreatedUtc=now};
            db.Add(row);
        }
        row.EffectiveDate=input.EffectiveDate;
        row.AmountMinor=input.AmountMinor;
        row.Category=input.Category;
        row.Reason=input.Reason.Trim();
        row.NonGstConfirmed=input.NonGstConfirmed;
        row.ExternalReference=input.ExternalReference.Trim();
        row.InvoiceId=input.InvoiceId;
        row.Remarks=input.Remarks.Trim();
        row.Version=checked(row.Version+1);
        row.UpdatedUtc=now;
        row.UpdatedBy=actor;
        Audit(row.Id,creating?"CustomerAdjustmentDraftCreated":"CustomerAdjustmentDraftUpdated",
            new {row.Version,row.Direction,row.AmountMinor,row.EffectiveDate});
        await db.SaveChangesAsync(ct);
        return new(CompanyOutcome.Success,"Adjustment draft saved.",Adjustment:new(Input(row),"Draft",null,"Not submitted",false,false));
    }

    private async Task<CustomerLedgerResult> PostAsync(CustomerAdjustment row,FinancialYear year,AdjustmentCommand command,
        CustomerAdjustmentDecision submission,CustomerAdjustmentDecision? approval,Policy current,CancellationToken ct)
    {
        var ledger=new CustomerLedgerPosting(db,company.Id,actor);
        if(await ledger.ActiveOpenings.AnyAsync(x=>x.CustomerId==row.CustomerId && x.EffectiveDate>row.EffectiveDate,ct))
            return Invalid("The adjustment date precedes the customer's active opening cutoff.");
        if(await Posted.AnyAsync(x=>x.CompanyId==company.Id && x.OperationId==command.OperationId,ct))
            return new(CompanyOutcome.Conflict,"The posting operation ID is already in use.");
        var debit=row.Direction=="Debit";
        var type=debit?DocumentTypes.CustomerDebitAdjustment:DocumentTypes.CustomerCreditAdjustment;
        var series=await db.Set<DocumentNumberingSeries>().Where(x=>x.CompanyId==company.Id && x.FinancialYearId==year.Id &&
            x.DocumentType==type && x.IsActive && x.IsDefault &&
            db.Set<GstRegistration>().Any(r=>r.CompanyId==company.Id && r.Id==x.GstRegistrationId && r.IsActive))
            .Take(2).ToArrayAsync(ct);
        if(series.Length!=1)
            return Invalid("Configure exactly one active default "+DocumentTypes.Label(type)+" series for this company and year.");
        var selected=series[0];
        var counter=await db.Set<NumberCounter>().SingleOrDefaultAsync(x=>x.CompanyId==company.Id && x.SeriesId==selected.Id &&
            x.FinancialYearId==year.Id,ct);
        var sequence=counter?.NextNumber??selected.StartingNumber;
        var format=DocumentNumberFormat.Create(new(Code:selected.Code,Prefix:selected.Prefix,Suffix:selected.Suffix,
            Separator:selected.Separator,Padding:selected.Padding),company.Code,year.Code);
        if(format is null || sequence<1 || sequence>format.Maximum) return Invalid("This adjustment series cannot issue another number.");
        var official=format.Render(sequence);
        var now=DateTime.UtcNow;
        var issued=new DocumentNumberLedger {CompanyId=company.Id,SeriesId=selected.Id,FinancialYearId=year.Id,
            GstRegistrationId=selected.GstRegistrationId,Sequence=sequence,CompleteNumber=official,RecordedUtc=now};
        if(counter is null) db.Add(new NumberCounter {CompanyId=company.Id,SeriesId=selected.Id,FinancialYearId=year.Id,NextNumber=checked(sequence+1)});
        else counter.NextNumber=checked(sequence+1);
        db.Add(issued);
        await db.SaveChangesAsync(ct);
        var evidence=JsonSerializer.Serialize(new {Submission=submission.Id,Approval=approval?.Id,CurrentPolicy=current});
        db.Add(new CustomerPostedAdjustment {DraftId=row.Id,CompanyId=company.Id,NumberLedgerId=issued.Id,OperationId=command.OperationId,
            RequestVersion=row.Version,Number=official,PolicyEvidence=evidence,ActorId=actor,PostedUtc=now});
        await db.SaveChangesAsync(ct);
        if(await ledger.StageAsync(new CustomerLedgerEntry {CompanyId=company.Id,CustomerId=row.CustomerId,FinancialYearId=year.Id,
            Source=debit?"DebitAdjustment":"CreditAdjustment",DocumentId=row.Id,EffectiveDate=row.EffectiveDate,
            DebitMinor=debit?row.AmountMinor:0,CreditMinor=debit?0:row.AmountMinor,ActorId=actor,PostedUtc=now,
            Reference=official,Notes=row.Reason},ct) is null)
            throw new InvalidOperationException("A different ledger event already uses this adjustment.");
        var invoiceNumber=row.InvoiceId is Guid invoiceId
            ?await InvoiceReferences(row.CustomerId).Where(x=>x.Id==invoiceId).Select(x=>x.Number).SingleOrDefaultAsync(ct)
            :null;
        await RefundAdjustmentIdentity.StageAsync(db,company,row.Id,row.CustomerId,issued,new
        {
            Version=1,Type=row.Direction+" Adjustment",Number=official,Year=year.Code,row.EffectiveDate,PostedUtc=now,
            row.AmountMinor,row.Category,row.Reason,row.ExternalReference,row.NonGstConfirmed,row.Remarks,InvoiceNumber=invoiceNumber
        },ct);
        Audit(row.Id,"CustomerAdjustmentPosted",new {number=official,row.Direction,row.AmountMinor,row.EffectiveDate,command.OperationId});
        await db.SaveChangesAsync(ct);
        return new(CompanyOutcome.Success,"Adjustment recorded as "+official+".");
    }

    private async Task<CustomerLedgerResult?> ValidateAsync(AdjustmentInput input,FinancialYear year,CancellationToken ct)
    {
        if(input.YearId!=year.Id || year.Status!="Open" || input.EffectiveDate> DateOnly.FromDateTime(DateTime.Today) ||
            input.EffectiveDate<year.Start || input.EffectiveDate>year.End || input.AmountMinor<=0 ||
            !input.NonGstConfirmed || !AdjustmentCategories.Allows(input.Direction,input.Category) || string.IsNullOrWhiteSpace(input.Reason) ||
            !Text(input.Reason,500) || !Text(input.ExternalReference,120) || !Text(input.Remarks,500))
            return Invalid("Confirm the non-GST adjustment, select an allowed category, and enter a reason, positive amount and date in an open year.");
        if(!await db.Set<Customer>().AnyAsync(x=>x.CompanyId==company.Id && x.Id==input.CustomerId && x.Status=="Active",ct))
            return Invalid("Choose an active customer in the current company.");
        if(input.InvoiceId is Guid invoice && !await InvoiceReferences(input.CustomerId).AnyAsync(x=>x.Id==invoice &&
                x.Date<=input.EffectiveDate,ct))
            return Invalid("Choose a finalized, issued and ledger-reconciled invoice for this customer dated on or before the adjustment.");
        return null;
    }

    private IQueryable<SalesInvoice> InvoiceReferences(Guid customer)=>
        from invoice in db.Set<SalesInvoice>()
        join number in db.Set<DocumentNumberLedger>() on invoice.LedgerId equals (Guid?)number.Id
        where invoice.CompanyId==company.Id && invoice.CustomerId==customer && invoice.FinalizedUtc!=null &&
            number.CompanyId==company.Id && number.Status=="Issued" &&
            db.Set<InvoiceSnapshot>().Any(x=>x.CompanyId==company.Id && x.LedgerId==number.Id) &&
            db.Set<CustomerLedgerEntry>().Any(x=>x.CompanyId==company.Id && x.CustomerId==customer &&
                x.Source=="Invoice" && x.DocumentId==invoice.Id)
        select invoice;

    private async Task<Policy> CurrentPolicyAsync(string direction,CancellationToken ct)
    {
        var settings=await SettingsStore.ReadCompanyAsync(db,company.Id,ct);
        return direction=="Debit"
            ? new(settings.Get(SettingsRegistry.DebitAdjustmentApproval),settings.Get(SettingsRegistry.DebitAdjustmentThreshold),
                settings.Get(SettingsRegistry.DebitAdjustmentSelfApproval))
            : new(settings.Get(SettingsRegistry.CreditAdjustmentApproval),settings.Get(SettingsRegistry.CreditAdjustmentThreshold),
                settings.Get(SettingsRegistry.CreditAdjustmentSelfApproval));
    }

    private static AdjustmentInput Input(CustomerAdjustment row)=>new(row.Id,row.Version,row.CustomerId,row.FinancialYearId,
        row.Direction,row.EffectiveDate,row.AmountMinor,row.Category,row.Reason,row.NonGstConfirmed,row.ExternalReference,row.InvoiceId,row.Remarks);
    private static T Read<T>(string json)=>JsonSerializer.Deserialize<T>(json) ??
        throw new InvalidOperationException("Adjustment policy evidence is unreadable.");
    private static bool Text(string value,int max)=>value.Length<=max && !value.Any(char.IsControl);
    private static CustomerLedgerResult Invalid(string message)=>new(CompanyOutcome.InvalidInput,message);
    private static CustomerLedgerResult Forbidden(string message="You do not have permission for this adjustment action.")=>new(CompanyOutcome.Forbidden,message);
    private void Audit(Guid id,string action,object details)=>db.Add(new AuditEvent {CompanyId=company.Id,ActorUserId=actor,
        ActorKind="User",Action=action,RecordType="CustomerAdjustment",RecordId=id.ToString(),ChangesJson=JsonSerializer.Serialize(details)});
}
