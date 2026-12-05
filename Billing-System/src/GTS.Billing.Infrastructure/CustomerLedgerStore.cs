using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

public sealed class CustomerLedgerStore(DevelopmentDatabase database) : ICustomerLedgerStore,ICustomerFinancialSource
{
    public async Task<CustomerFinancialAvailability> GetAvailabilityAsync(Guid companyId,Guid customerId,
        AuthenticatedIdentity actor,CancellationToken ct)
    {
        var result=await ExecuteAsync(new(companyId,CustomerLedgerAction.Statement,customerId,
            AsOf:DateOnly.FromDateTime(DateTime.Today)),actor,ct);
        return result.Balance is decimal balance?new(true,balance,"Customer ledger balance as of today."):
            new(false,null,result.Message??"Customer ledger information is unavailable.");
    }

    public Task<CustomerLedgerResult> ExecuteAsync(CustomerLedgerRequest request,AuthenticatedIdentity actor,CancellationToken ct) =>
        ExecuteCoreAsync(request,actor,ct,retry:true);

    private async Task<CustomerLedgerResult> ExecuteCoreAsync(CustomerLedgerRequest request,AuthenticatedIdentity actor,
        CancellationToken ct,bool retry)
    {
        try
        {
            var readOnlyReport=request.Action is CustomerLedgerAction.Outstanding or CustomerLedgerAction.OutstandingOutput or CustomerLedgerAction.Dashboard;
            await using var db=readOnlyReport?database.OpenExistingReadOnly():database.OpenExisting();
            if(readOnlyReport) await db.Database.OpenConnectionAsync(ct);
            await using var snapshot=readOnlyReport?((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred:true):null;
            await using var enlisted=snapshot is null?null:await db.Database.UseTransactionAsync(snapshot,ct);
            await using var transaction=readOnlyReport?null:await db.BeginTransactionAsync(ct);
            var verified=await ScopedAccess.VerifyAsync(db,database.ExpectedInstallationId(),actor,ct);
            if(verified!=CompanyOutcome.Success) return new(verified);
            var company=request.CompanyId;
            if(!await db.Set<Company>().AnyAsync(x=>x.Id==company && x.IsActive &&
                db.Set<CompanySelection>().Any(s=>s.CompanyId==x.Id),ct))
                return new(CompanyOutcome.Conflict,"The active company changed. Reopen Customer Ledger.");
            var admin=await ScopedAccess.IsSuperAdminAsync(db,actor.UserId,ct);
            var grants=admin?null:await ScopedAccess.ResolveAsync(db,actor.UserId,company,ct);
            bool Can(string name)=>admin || grants!.Contains("CustomerLedger."+name);
            bool CanReceipt(string name)=>admin || grants!.Contains("CustomerReceipt."+name);
            bool CanCheque(string name)=>admin || grants!.Contains("CustomerCheque."+name);
            bool CanAllocate(string name)=>admin || grants!.Contains("CustomerAllocation."+name);
            bool CanRefund(string name)=>admin || grants!.Contains("CustomerRefund."+name);
            bool CanRefundInstrument(string name)=>admin || grants!.Contains("CustomerRefundInstrument."+name);
            bool CanReversal(string name)=>admin || grants!.Contains("CustomerAdjustmentReversal."+name);
            bool CanAdjustment(string name)=>admin || grants!.Contains("CustomerAdjustment."+name);
            bool CanFinancialHistory(string action)=>admin || grants!.Contains("RefundAdjustmentHistory."+action);
            var allocationRead=CanAllocate("View") && CanAllocate("ViewAdvance") && CanAllocate("ViewOutstanding");
            var allowed=request.Action switch
            {
                var action when RefundAdjustmentHistoryStore.Handles(action)=>CanFinancialHistory("View"),
                CustomerLedgerAction.Options or CustomerLedgerAction.Search=>Can("ViewOpeningHistory") || Can("ViewPostingHistory") ||
                    Can("ManageOpeningBalance") || Can("ViewFinancials") || CanReceipt("View") || CanCheque("View") ||
                    CanAllocate("View") || CanRefund("View") || CanRefundInstrument("View") || CanAdjustment("View") || CanReversal("View") || CanFinancialHistory("View") ||
                    CanReceipt("ViewHistory") && CanReceipt("ViewPosted"),
                var action when AdjustmentReversalStore.IsRead(action) || AdjustmentReversalStore.IsWrite(action)=>CanReversal("View"),
                CustomerLedgerAction.Adjustments or CustomerLedgerAction.AdjustmentDetails or CustomerLedgerAction.AdjustmentInvoices
                    =>CanAdjustment("View"),
                CustomerLedgerAction.AdjustmentApprovals=>CanAdjustment("View") && CanAdjustment("ViewApprovals"),
                CustomerLedgerAction.AdjustmentHistory=>CanAdjustment("View") && CanAdjustment("ViewAudit"),
                CustomerLedgerAction.SaveAdjustment or CustomerLedgerAction.SubmitAdjustment or CustomerLedgerAction.ApproveAdjustment
                    or CustomerLedgerAction.ReapproveAdjustment or CustomerLedgerAction.RejectAdjustment or CustomerLedgerAction.CancelAdjustment
                    or CustomerLedgerAction.PostAdjustment=>CanAdjustment("View"),
                CustomerLedgerAction.RefundCheques=>CanRefundInstrument("View"),
                CustomerLedgerAction.RefundCorrectionHistory=>CanRefundInstrument("View") && CanRefundInstrument("ViewAudit"),
                CustomerLedgerAction.PreviewRefundCorrection or CustomerLedgerAction.RecordRefundCorrection=>
                    CanRefundInstrument("View") && request.RefundCorrection is {} refundCommand &&
                    RefundCorrectionStore.Permission(refundCommand.Kind) is {} refundPermission && CanRefundInstrument(refundPermission) &&
                    (refundCommand.Kind is not ("Reverse" or "CancelFuture") || CanRefund("ViewPosted") && CanRefund("ViewPaymentDetails")),
                CustomerLedgerAction.RefundDrafts or CustomerLedgerAction.GetRefundDraft=>CanRefund("View"),
                CustomerLedgerAction.SaveRefundDraft=>CanRefund("View") && CanRefund("ManageDrafts"),
                CustomerLedgerAction.SubmitRefund=>CanRefund("View") && CanRefund("Submit"),
                CustomerLedgerAction.RefundRequests=>CanRefund("View"),
                CustomerLedgerAction.RefundDecisions=>CanRefund("View") && CanRefund("ViewDecisions"),
                CustomerLedgerAction.ApproveRefund=>CanRefund("View") && CanRefund("Approve"),
                CustomerLedgerAction.RejectRefund=>CanRefund("View") && CanRefund("Reject"),
                CustomerLedgerAction.CancelRefund=>CanRefund("View") && CanRefund("Cancel"),
                CustomerLedgerAction.OutgoingRefundAccountOptions=>admin || CanRefund("View") && CanRefund("PreparePayment") && CanRefund("ViewPaymentDetails"),
                CustomerLedgerAction.EnrollOutgoingRefundAccount or CustomerLedgerAction.AddOutgoingRefundAccountAlias=>admin,
                CustomerLedgerAction.AssessOutgoingRefundIdentity or CustomerLedgerAction.ReviewOutgoingRefundIdentity or CustomerLedgerAction.LinkOutgoingRefundIdentity=>
                    CanRefund("View") && CanRefund("ViewPaymentDetails") &&
                    (admin || grants!.Contains("OutgoingRefundIdentity.Review")),
                CustomerLedgerAction.RefundPaymentDetails=>CanRefund("View") &&
                    (CanRefund("ViewPosted") || CanRefund("ViewPaymentDetails") || CanRefund("Approve")),
                CustomerLedgerAction.SaveRefundPayment=>CanRefund("View") && CanRefund("PreparePayment") && CanRefund("ViewPaymentDetails"),
                CustomerLedgerAction.PostRefundPayment=>CanRefund("View") && CanRefund("PostPayment") && CanRefund("ViewPaymentDetails"),
                CustomerLedgerAction.ReapproveRefundPayment=>CanRefund("View") && CanRefund("Approve"),
                CustomerLedgerAction.AllocationOptions or CustomerLedgerAction.PreviewAllocation=>allocationRead,
                CustomerLedgerAction.PostAllocation=>allocationRead && CanAllocate("Post"),
                CustomerLedgerAction.ReverseAllocation=>CanAllocate("View") && CanAllocate("ViewHistory") && CanAllocate("Reverse"),
                CustomerLedgerAction.AllocationHistory=>CanAllocate("View") && CanAllocate("ViewHistory"),
                CustomerLedgerAction.PreviewChequeReturn=>CanCheque("View") && CanCheque("Return"),
                CustomerLedgerAction.ReceiptReversalOptions or CustomerLedgerAction.PreviewReceiptReversal=>
                    CanReceipt("View") && CanReceipt("ViewPosted") && CanReceipt("ViewReversals"),
                CustomerLedgerAction.PostReceiptReversal=>CanReceipt("View") && CanReceipt("ViewPosted") &&
                    CanReceipt("ViewReversals") && CanReceipt("ReversePayment"),
                CustomerLedgerAction.ReceiptReversalHistory=>CanReceipt("View") && CanReceipt("ViewPosted") &&
                    CanReceipt("ViewReversals") && CanReceipt("ViewReversalHistory"),
                CustomerLedgerAction.ReceiptHistory or CustomerLedgerAction.ReceiptDetails=>
                    CanReceipt("ViewHistory") && CanReceipt("ViewPosted"),
                CustomerLedgerAction.ExportReceiptHistory or CustomerLedgerAction.ExportReceiptPdf=>
                    CanReceipt("ViewHistory") && CanReceipt("ViewPosted") && CanReceipt("Export"),
                CustomerLedgerAction.PrintReceipt=>CanReceipt("ViewHistory") && CanReceipt("ViewPosted") && CanReceipt("Print"),
                CustomerLedgerAction.PrepareReceiptShare=>CanReceipt("ViewHistory") && CanReceipt("ViewPosted") && CanReceipt("Share"),
                CustomerLedgerAction.Cheques or CustomerLedgerAction.DownloadCheques=>CanCheque("View"),
                CustomerLedgerAction.ChequeHistory=>CanCheque("View") && CanCheque("ViewHistory"),
                CustomerLedgerAction.RecordChequeEvent=>CanCheque("View") && request.Cheque is { } command &&
                    CustomerChequeStore.Permission(command.Kind) is { } permission && CanCheque(permission),
                CustomerLedgerAction.ReceiptDrafts or CustomerLedgerAction.GetReceiptDraft or CustomerLedgerAction.SaveReceiptDraft=>CanReceipt("View"),
                CustomerLedgerAction.PostReceipt=>CanReceipt("View") && CanReceipt("Post") && CanReceipt("ViewPosted"),
                CustomerLedgerAction.Statement or CustomerLedgerAction.OpeningPosition or CustomerLedgerAction.Outstanding or
                    CustomerLedgerAction.Dashboard=>Can("ViewFinancials"),
                CustomerLedgerAction.OutstandingOutput=>Can("ViewFinancials") && Can("OutputOutstanding"),
                CustomerLedgerAction.History=>Can("ViewOpeningHistory") || Can("ViewPostingHistory"),
                CustomerLedgerAction.PostOpening=>Can("ManageOpeningBalance"),
                CustomerLedgerAction.ReverseOpening=>Can("ManageOpeningBalance") && Can("ViewOpeningHistory"),
                _=>false
            };
            if(!Can("View") || !allowed) return new(CompanyOutcome.Forbidden,"You do not have permission for this ledger action.");
            if(request.Action==CustomerLedgerAction.Dashboard)
                return await new CustomerLedgerDashboardStore(db,company,actor.UserId).ReadAsync(request.CustomerId,
                    new(Can("ViewOpeningHistory"),Can("ViewPostingHistory"),CanReceipt("ViewAudit"),CanCheque("ViewHistory"),
                        CanRefund("ViewPostingAudit"),CanRefundInstrument("ViewAudit"),CanAdjustment("ViewAudit"),CanReversal("ViewAudit")),ct);
            if(readOnlyReport)
                return await new CustomerOutstandingStore(db,company,actor.UserId).ReadAsync(request.Outstanding,
                    admin || grants!.Contains("SalesInvoice.View") && grants.Contains("SalesInvoice.ViewFinancials"),
                    request.Action==CustomerLedgerAction.OutstandingOutput,ct);
            if(RefundAdjustmentHistoryStore.Handles(request.Action))
            {
                var history=await new RefundAdjustmentHistoryStore(db,company,CanFinancialHistory).ReadAsync(request,ct);
                if(history.Outcome==CompanyOutcome.Success && request.Action is not
                    (CustomerLedgerAction.FinancialHistory or CustomerLedgerAction.FinancialHistoryDetails))
                {
                    db.Add(new AuditEvent {CompanyId=company,ActorUserId=actor.UserId,ActorKind="User",
                        Action=request.Action+"Prepared",RecordType="RefundAdjustmentHistory",
                        RecordId=request.FinancialDocumentId?.ToString()??"",
                        ChangesJson=System.Text.Json.JsonSerializer.Serialize(new {request.FinancialEventId,request.FinancialHistory!.AsOf})});
                    await db.SaveChangesAsync(ct);
                    await transaction!.CommitAsync(ct);
                }
                return history;
            }
            if(request.Action is CustomerLedgerAction.ReceiptHistory or CustomerLedgerAction.ExportReceiptHistory)
                return await new ReceiptHistoryStore(db,company).ListAsync(request,ct);
            if(request.Action is CustomerLedgerAction.ReceiptDetails or CustomerLedgerAction.PrintReceipt or
                CustomerLedgerAction.ExportReceiptPdf or CustomerLedgerAction.PrepareReceiptShare)
            {
                var result=await new ReceiptHistoryStore(db,company).DetailAsync(request,
                    request.Action==CustomerLedgerAction.ReceiptDetails && CanReceipt("ViewAudit"),ct);
                if(result.Outcome==CompanyOutcome.Success && request.Action!=CustomerLedgerAction.ReceiptDetails)
                {
                    db.Add(new AuditEvent {CompanyId=company,ActorUserId=actor.UserId,ActorKind="User",
                        Action=request.Action+"Prepared",RecordType="CustomerReceipt",
                        RecordId=request.PostedReceiptId?.ToString()??"",ChangesJson="{}"});
                    await db.SaveChangesAsync(ct);
                    await transaction!.CommitAsync(ct);
                }
                return result;
            }
            if(request.Action is CustomerLedgerAction.ReceiptReversalOptions or CustomerLedgerAction.PreviewReceiptReversal or
                CustomerLedgerAction.PostReceiptReversal or CustomerLedgerAction.ReceiptReversalHistory)
            {
                if(request.CustomerId is not Guid customerId || request.ReceiptReversal is not { } reversal)
                    return Invalid("Select a posted receipt.");
                var result=await new CustomerReceiptReversalStore(db,company,actor.UserId).RunAsync(request.Action,
                    customerId,reversal,CanAllocate("View") && CanAllocate("Reverse"),ct);
                if(result.Outcome==CompanyOutcome.Success && request.Action==CustomerLedgerAction.PostReceiptReversal)
                    await transaction!.CommitAsync(ct);
                return result;
            }
            var cheques=new CustomerChequeStore(db,company,actor.UserId);
            if(request.Action is CustomerLedgerAction.AllocationOptions or CustomerLedgerAction.PreviewAllocation or
                CustomerLedgerAction.PostAllocation or CustomerLedgerAction.ReverseAllocation or CustomerLedgerAction.AllocationHistory)
            {
                if(request.CustomerId is not Guid allocationCustomer || request.Allocation is not { } input ||
                    !await db.Set<Customer>().AnyAsync(x=>x.CompanyId==company && x.Id==allocationCustomer,ct))
                    return Invalid("Select a customer in the active company and an effective date.");
                var result=await new CustomerAllocationStore(db,company,actor.UserId).RunAsync(request.Action,allocationCustomer,input,ct);
                if(result.Outcome==CompanyOutcome.Success && request.Action is CustomerLedgerAction.PostAllocation or CustomerLedgerAction.ReverseAllocation)
                    await transaction!.CommitAsync(ct);
                return result;
            }
            if(request.Action==CustomerLedgerAction.PreviewChequeReturn)
                return request.Cheque is {Kind:"Returned"} proposed
                    ?await cheques.PreviewReturnAsync(proposed,ct):Invalid("Select a cheque to return.");
            if(request.Action is CustomerLedgerAction.Cheques or CustomerLedgerAction.DownloadCheques)
                return await cheques.ListAsync(request,ct);
            if(request.Action==CustomerLedgerAction.ChequeHistory) return await cheques.HistoryAsync(request.ChequePaymentId,ct);
            if(request.Action==CustomerLedgerAction.RecordChequeEvent)
            {
                var result=await cheques.RecordAsync(request.Cheque!,CanAllocate("View") && CanAllocate("Reverse"),ct);
                if(result.Outcome==CompanyOutcome.Success) await transaction!.CommitAsync(ct);
                return result;
            }
            var years=db.Set<FinancialYear>().Where(x=>x.CompanyId==company);
            var customers=db.Set<Customer>().Where(x=>x.CompanyId==company);
            if(request.Action==CustomerLedgerAction.Options)
                return new(CompanyOutcome.Success,Options:await years.OrderByDescending(x=>x.Start)
                    .Select(x=>new CustomerLedgerOption(x.Id,x.Code,x.Start,x.End)).ToArrayAsync(ct));
            if(request.Action==CustomerLedgerAction.Search)
            {
                var term=CustomerRules.NormalizeName(request.Search);
                if(term.Length is <3 or >100) return new(CompanyOutcome.Success,Options:[]);
                return new(CompanyOutcome.Success,Options:await customers.Where(x=>x.Code.Contains(term)||x.NormalizedName.Contains(term))
                    .OrderBy(x=>x.LegalName).ThenBy(x=>x.Code).Take(50)
                    .Select(x=>new CustomerLedgerOption(x.Id,x.Code+" — "+x.LegalName,null,null)).ToArrayAsync(ct));
            }
            if(request.Action==CustomerLedgerAction.OutgoingRefundAccountOptions)
                return await new OutgoingRefundIdentityStore(db,company,actor.UserId).OptionsAsync(admin,ct);
            if(request.Action is CustomerLedgerAction.EnrollOutgoingRefundAccount or CustomerLedgerAction.AddOutgoingRefundAccountAlias)
            {
                var result=await new OutgoingRefundIdentityStore(db,company,actor.UserId).ConfigureAsync(request,ct);
                if(result.Outcome==CompanyOutcome.Success) await transaction!.CommitAsync(ct);
                return result;
            }
            var year=request is {Action:CustomerLedgerAction.Statement,YearId:null,AsOf:DateOnly date}
                ?await years.SingleOrDefaultAsync(x=>x.Start<=date && x.End>=date,ct)
                :await years.SingleOrDefaultAsync(x=>x.Id==request.YearId,ct);
            if(year is null) return Invalid("Select a financial year.");
            if(AdjustmentReversalStore.IsRead(request.Action) || AdjustmentReversalStore.IsWrite(request.Action))
            {
                var reversal=await new AdjustmentReversalStore(db,company,actor.UserId,CanReversal).RunAsync(request,year,ct);
                if(reversal.Outcome==CompanyOutcome.Success && AdjustmentReversalStore.IsWrite(request.Action))
                    await transaction!.CommitAsync(ct);
                return reversal;
            }
            if(CustomerAdjustmentStore.Handles(request.Action))
            {
                var companyRow=await db.Set<Company>().SingleAsync(x=>x.Id==company,ct);
                var adjustment=await new CustomerAdjustmentStore(db,companyRow,actor.UserId,CanAdjustment).RunAsync(request,year,ct);
                if(adjustment.Outcome==CompanyOutcome.Success && request.Action is not (CustomerLedgerAction.Adjustments or
                    CustomerLedgerAction.AdjustmentApprovals or CustomerLedgerAction.AdjustmentDetails or
                    CustomerLedgerAction.AdjustmentInvoices or CustomerLedgerAction.AdjustmentHistory))
                    await transaction!.CommitAsync(ct);
                return adjustment;
            }
            if(request.Action is CustomerLedgerAction.RefundCheques or CustomerLedgerAction.RefundCorrectionHistory or
                CustomerLedgerAction.PreviewRefundCorrection or CustomerLedgerAction.RecordRefundCorrection)
            {
                var result=await new RefundCorrectionStore(db,company,actor.UserId).RunAsync(request,year,ct);
                if(result.Outcome==CompanyOutcome.Success && request.Action==CustomerLedgerAction.RecordRefundCorrection)
                    await transaction!.CommitAsync(ct);
                return result;
            }
            if(request.Action==CustomerLedgerAction.LinkOutgoingRefundIdentity)
            {
                var result=await new OutgoingRefundIdentityStore(db,company,actor.UserId).LinkAsync(request,year.Id,ct);
                if(result.Outcome==CompanyOutcome.Success) await transaction!.CommitAsync(ct);
                return result;
            }
            if(RefundDisbursementStore.Handles(request.Action))
            {
                if(request.RefundPayment is null) return Invalid("Select a refund request.");
                var companyRow=await db.Set<Company>().SingleAsync(x=>x.Id==company,ct);
                var refund=await new RefundDisbursementStore(db,companyRow,actor.UserId).RunAsync(request,year,
                    CanRefund("ViewPosted"),CanRefund("ViewPaymentDetails"),CanRefund("ViewPostingAudit"),ct);
                if(refund.Outcome==CompanyOutcome.Success && request.Action is not (CustomerLedgerAction.RefundPaymentDetails or CustomerLedgerAction.AssessOutgoingRefundIdentity))
                    await transaction!.CommitAsync(ct);
                return refund;
            }
            if(CustomerRefundWorkflow.IsAction(request.Action))
            {
                var refund=await new CustomerRefundWorkflow(db,company,actor.UserId).RunAsync(request,year,CanRefund("Submit"),
                    CanRefund("ViewPosted"),ct);
                if(refund.Outcome==CompanyOutcome.Success &&
                    request.Action is not (CustomerLedgerAction.RefundRequests or CustomerLedgerAction.RefundDecisions))
                    await transaction!.CommitAsync(ct);
                return refund;
            }
            var customer=await customers.SingleOrDefaultAsync(x=>x.Id==request.CustomerId,ct);
            var posting=new CustomerLedgerPosting(db,company,actor.UserId);
            if(request.Action==CustomerLedgerAction.History)
            {
                if(request.CustomerId.HasValue && customer is null) return Invalid("Select a customer in the active company.");
                var history=posting.Entries.Where(x=>x.FinancialYearId==year.Id &&
                    (customer==null || x.CustomerId==request.CustomerId));
                if(!Can("ViewPostingHistory")) history=history.Where(x=>x.Source=="Opening" || x.Source=="OpeningReversal");
                else if(!Can("ViewOpeningHistory")) history=history.Where(x=>x.Source=="Invoice" || x.Source=="InvoiceReversal" ||
                    x.Source=="ReceiptPayment" || x.Source=="ReceiptPaymentReversal" || x.Source=="ChequeClearance" || x.Source=="ChequeReturn" ||
                    x.Source=="RefundPayment" || x.Source=="RefundPaymentReversal" || x.Source=="RefundPaymentCancellation" ||
                    x.Source=="DebitAdjustment" || x.Source=="CreditAdjustment" ||
                    x.Source=="DebitAdjustmentReversal" || x.Source=="CreditAdjustmentReversal");
                return await ReadHistoryAsync(db,history,posting,CanReceipt("ViewAudit"),CanCheque("ViewHistory"),
                    CanRefund("ViewPostingAudit"),CanRefundInstrument("ViewAudit"),CanAdjustment("ViewAudit"),CanReversal("ViewAudit"),ct);
            }
            if(customer is null) return Invalid("Select a customer in the active company.");
            if(request.Action is CustomerLedgerAction.RefundDrafts or CustomerLedgerAction.GetRefundDraft or CustomerLedgerAction.SaveRefundDraft)
            {
                var refund=await new CustomerRefundStore(db,company,actor.UserId).RunAsync(request,customer,year,CanRefund("ViewReservations"),ct);
                if(request.Action==CustomerLedgerAction.SaveRefundDraft && refund.Outcome==CompanyOutcome.Success)
                    await transaction!.CommitAsync(ct);
                return refund;
            }
            if(request.Action==CustomerLedgerAction.PostReceipt)
            {
                if(request.ReceiptPost is not { } input) return Invalid("Save the receipt draft before posting.");
                var draft=await db.Set<CustomerReceiptDraft>().SingleOrDefaultAsync(x=>x.Id==input.DraftId &&
                    x.CompanyId==company && x.CustomerId==customer.Id && x.FinancialYearId==year.Id,ct);
                if(draft is null) return new(CompanyOutcome.NotFound,"The receipt draft is unavailable.");
                var owner=await db.Set<Company>().SingleAsync(x=>x.Id==company,ct);
                var receipt=await CustomerReceiptPosting.PostAsync(db,owner,actor.UserId,draft,year,input.DraftVersion,ct);
                if(receipt.Outcome==CompanyOutcome.Success) await transaction!.CommitAsync(ct);
                return receipt;
            }
            if(request.Action is CustomerLedgerAction.ReceiptDrafts or CustomerLedgerAction.GetReceiptDraft or CustomerLedgerAction.SaveReceiptDraft)
            {
                var receipt=await CustomerReceiptDraftStore.ExecuteAsync(db,company,actor.UserId,customer,year,request,
                    CanReceipt("CreateDraft"),CanReceipt("EditDraft"),CanReceipt("ViewPosted"),ct);
                if(request.Action==CustomerLedgerAction.SaveReceiptDraft && receipt.Outcome==CompanyOutcome.Success)
                    await transaction!.CommitAsync(ct);
                return receipt;
            }
            var legacy=db.Set<SalesInvoice>().Where(x=>x.CompanyId==company && x.CustomerId==customer.Id && x.LedgerId!=null &&
                !posting.Entries.Any(entry=>entry.Source=="Invoice" && entry.DocumentId==x.Id));
            if(request.Action==CustomerLedgerAction.OpeningPosition)
            {
                if(year.Start==DateOnly.MinValue) return Invalid("The selected financial year has no valid cutoff.");
                var cutoff=year.Start.AddDays(-1);
                var opening=await posting.ActiveOpenings.Where(x=>x.CustomerId==customer.Id && x.FinancialYearId==year.Id)
                    .Select(x=>new {x.DebitMinor,x.CreditMinor}).SingleOrDefaultAsync(ct);
                decimal? historical=null;
                if(!await legacy.AnyAsync(x=>x.Date<=cutoff,ct))
                {
                    historical=0m;
                    await foreach(var prior in posting.Entries.Where(x=>x.CustomerId==customer.Id && x.EffectiveDate<=cutoff)
                        .Select(x=>new {x.DebitMinor,x.CreditMinor}).AsAsyncEnumerable().WithCancellation(ct))
                        historical+=prior.DebitMinor/100m-prior.CreditMinor/100m;
                }
                return new(CompanyOutcome.Success,
                    historical is null?"Legacy history through the cutoff is incomplete. The authoritative cutoff balance is unavailable.":null,
                    Opening:opening is null?null:opening.DebitMinor/100m-opening.CreditMinor/100m,
                    Balance:historical,AsOf:cutoff);
            }
            if(request.Action==CustomerLedgerAction.Statement)
            {
                var today=DateOnly.FromDateTime(DateTime.Today);
                var asOf=request.AsOf??(today>=year.Start && today<=year.End?today:year.End);
                var from=request.From??year.Start;
                if(from<year.Start || asOf>year.End || from>asOf)
                    return Invalid("Select an ordered date range within the financial year.");
                var incomplete=await legacy.AnyAsync(x=>x.Date<=asOf,ct);
                var entries=posting.Entries.Where(x=>x.CustomerId==customer.Id && x.EffectiveDate<=asOf);
                return await ReadStatementAsync(db,entries,from,asOf,incomplete,CanReversal("ViewAudit"),CanCheque("View"),
                    CanReceipt("ViewHistory") && CanReceipt("ViewPosted"),
                    CanRefund("View") && CanRefund("ViewPaymentDetails"),ct);
            }
            if(request.Notes.Length>500 || request.Notes.Any(char.IsControl))
                return Invalid("Enter single-line notes of up to 500 characters.");
            CustomerLedgerEntry proposal;
            if(request.Action==CustomerLedgerAction.ReverseOpening)
            {
                var original=await posting.Entries.SingleOrDefaultAsync(x=>x.Id==request.OriginalId && x.Source=="Opening" &&
                    x.CustomerId==customer.Id && x.FinancialYearId==year.Id,ct);
                if(original is null || string.IsNullOrWhiteSpace(request.Notes)) return Invalid("Select a posted opening and enter a reversal reason.");
                // An opening correction replaces the financial-year boundary; actual activity is timestamped separately.
                proposal=posting.Reverse(original,original.EffectiveDate,request.Notes.Trim());
            }
            else
            {
                if(request.OperationId is not Guid operation || operation==Guid.Empty ||
                    request.Cutoff!=year.Start.AddDays(-1) || request.Opening==0 ||
                    request.Opening is < -999999999999m or >999999999999m || decimal.Round(request.Opening,2)!=request.Opening ||
                    request.Basis is not ("Previous books" or "Customer confirmation" or "Reconciliation statement"))
                    return Invalid("Enter a nonzero amount to the paise, a source basis and the cutoff immediately before the financial year.");
                var amount=CustomerLedgerPosting.ToMinor(Math.Abs(request.Opening));
                proposal=new CustomerLedgerEntry {CompanyId=company,CustomerId=customer.Id,FinancialYearId=year.Id,
                    Source="Opening",DocumentId=operation,EffectiveDate=year.Start,CutoffDate=request.Cutoff,
                    PostedUtc=DateTime.UtcNow,ActorId=actor.UserId,DebitMinor=request.Opening>0?amount:0,
                    CreditMinor=request.Opening<0?amount:0,Reference=$"OB-{operation:N}",Basis=request.Basis,Notes=request.Notes.Trim()};
            }
            var success=new CustomerLedgerResult(CompanyOutcome.Success,
                proposal.OriginalId.HasValue?"Opening balance reversed.":"Opening balance posted.");
            if(await posting.FindOperationAsync(proposal,ct) is { } existing)
                return CustomerLedgerPosting.SameOperation(existing,proposal)?success:
                    new(CompanyOutcome.Conflict,"A different posting already uses this operation.");
            if(year.Status!="Open") return Invalid("The financial year is closed.");
            if(proposal.Source=="Opening")
            {
                if(await legacy.AnyAsync(ct))
                    return Invalid("Legacy finalized invoices exist for this customer. Opening conversion requires approved reconciliation.");
                if(await posting.Entries.AnyAsync(x=>x.CustomerId==customer.Id && x.EffectiveDate<year.Start &&
                    (x.Source=="Invoice" || x.Source=="InvoiceReversal" || x.Source=="ReceiptPayment" ||
                     x.Source=="ChequeClearance" || x.Source=="ChequeReturn" || x.Source=="ReceiptPaymentReversal" ||
                     x.Source=="RefundPayment" || x.Source=="DebitAdjustment" || x.Source=="CreditAdjustment" ||
                    x.Source=="DebitAdjustmentReversal" || x.Source=="CreditAdjustmentReversal"),ct) ||
                    await posting.ActiveOpenings.AnyAsync(x=>x.CustomerId==customer.Id && x.EffectiveDate<year.Start,ct))
                    return Invalid("This customer already has earlier ledger activity. Its balance carries forward automatically.");
                if(await posting.ActiveOpenings.AnyAsync(x=>x.CustomerId==customer.Id && x.EffectiveDate>=year.Start,ct))
                    return Invalid("Resolve the existing opening before posting another opening.");
            }
            if(await posting.StageAsync(proposal,ct) is null) return new(CompanyOutcome.Conflict,"A different posting already uses this operation.");
            await db.SaveChangesAsync(ct);
            await transaction!.CommitAsync(ct);
            return success;
        }
        catch(Exception error) when(retry &&
            (AdjustmentReversalStore.IsWrite(request.Action) || request.Action is CustomerLedgerAction.PostOpening or CustomerLedgerAction.ReverseOpening or CustomerLedgerAction.PostReceipt
                or CustomerLedgerAction.RecordChequeEvent or CustomerLedgerAction.PostAllocation or CustomerLedgerAction.ReverseAllocation
                or CustomerLedgerAction.PostReceiptReversal or CustomerLedgerAction.SubmitRefund or CustomerLedgerAction.ApproveRefund
                or CustomerLedgerAction.RejectRefund or CustomerLedgerAction.CancelRefund or CustomerLedgerAction.PostRefundPayment
                or CustomerLedgerAction.ReapproveRefundPayment or CustomerLedgerAction.RecordRefundCorrection
                or CustomerLedgerAction.SubmitAdjustment or CustomerLedgerAction.ApproveAdjustment or CustomerLedgerAction.ReapproveAdjustment
                or CustomerLedgerAction.RejectAdjustment or CustomerLedgerAction.CancelAdjustment or CustomerLedgerAction.PostAdjustment)
                && IsWriteCollision(error))
        {
            // The previous transaction has been disposed. Re-enter authorization and check the same operation identity.
            return await ExecuteCoreAsync(request,actor,ct,retry:false);
        }
        catch(Exception error) when(request.Action==CustomerLedgerAction.PostRefundPayment && IsWriteCollision(error))
        { return new(CompanyOutcome.Conflict,"Posting could not acquire a unique payment claim. Reload the refund and retry the saved operation."); }
        catch(DbUpdateConcurrencyException)
        { return new(CompanyOutcome.Conflict,"The record changed. Reopen it before saving."); }
        catch(Exception error) when(error is SqliteException or DbUpdateException or InvalidOperationException or OverflowException or System.Text.Json.JsonException)
        { return new(CompanyOutcome.Unavailable,"The ledger operation could not complete. Refresh before retrying."); }
    }

    private static bool IsWriteCollision(Exception error)
    {
        var sqlite=error as SqliteException ?? (error as DbUpdateException)?.InnerException as SqliteException;
        return sqlite is not null && (sqlite.SqliteErrorCode is 5 or 6 || sqlite.SqliteExtendedErrorCode is 1555 or 2067 ||
            sqlite.SqliteExtendedErrorCode==1811 &&
            (sqlite.Message.Contains("A posted customer ledger entry cannot be replaced",StringComparison.Ordinal) ||
             sqlite.Message.Contains("Outgoing refund identity is already claimed",StringComparison.Ordinal) ||
             sqlite.Message.Contains("Invalid cheque event or transition",StringComparison.Ordinal) ||
             sqlite.Message.Contains("Invalid receipt payment reversal or duplicate operation",StringComparison.Ordinal) ||
             sqlite.Message.Contains("Invalid, duplicate or excessive adjustment reversal",StringComparison.Ordinal)));
    }

    private static CustomerLedgerResult Invalid(string message)=>new(CompanyOutcome.InvalidInput,message);

    private static async Task<CustomerLedgerResult> ReadHistoryAsync(BillingDbContext db,IQueryable<CustomerLedgerEntry> query,
        CustomerLedgerPosting posting,bool receiptAudit,bool chequeAudit,bool refundAudit,bool correctionAudit,bool adjustmentAudit,bool reversalAudit,CancellationToken ct)
    {
        var rows=await (from entry in query
            join customer in db.Set<Customer>() on new {entry.CompanyId,Id=entry.CustomerId} equals new {customer.CompanyId,customer.Id}
            join user in db.Set<User>() on entry.ActorId equals user.Id
            orderby entry.EffectiveDate, entry.PostedUtc, entry.Id
            select new {entry,Customer=customer.Code+" — "+customer.LegalName,user.Username,
                Reversed=posting.Entries.Any(x=>x.OriginalId==entry.Id)}).ToArrayAsync(ct);
        return new(CompanyOutcome.Success,Lines:rows.Select(row=>
        {
            var showAudit=row.entry.Source switch
            {
                "ReceiptPayment" or "ReceiptPaymentReversal"=>receiptAudit,
                "ChequeClearance" or "ChequeReturn"=>chequeAudit,
                "RefundPayment"=>refundAudit,
                "RefundPaymentReversal" or "RefundPaymentCancellation"=>correctionAudit,
                "DebitAdjustment" or "CreditAdjustment"=>adjustmentAudit,
                "DebitAdjustmentReversal" or "CreditAdjustmentReversal"=>reversalAudit,
                _=>true
            };
            return new CustomerLedgerLine(row.entry.Id,row.entry.EffectiveDate,
                row.Customer,row.entry.Reference,row.entry.Source,row.entry.DebitMinor/100m,row.entry.CreditMinor/100m,null,
                showAudit?row.entry.PostedUtc:null,showAudit?row.Username:null,row.entry.CutoffDate,row.entry.Basis,
                showAudit?row.entry.Notes:null,row.entry.OriginalId,row.Reversed);
        }).ToArray());
    }

    private static async Task<CustomerLedgerResult> ReadStatementAsync(BillingDbContext db,IQueryable<CustomerLedgerEntry> entries,
        DateOnly from,DateOnly asOf,bool incomplete,bool reversalAudit,bool viewCheques,bool viewReceiptModes,
        bool viewRefundModes,CancellationToken ct)
    {
        decimal opening=0,debit=0,credit=0;
        if(!incomplete)
        {
            // Stream only amounts from prior dates. Decimal accumulation also avoids SQLite's integer SUM overflow.
            await foreach(var prior in entries.Where(x=>x.EffectiveDate<from)
                .Select(x=>new {x.DebitMinor,x.CreditMinor}).AsAsyncEnumerable().WithCancellation(ct))
                opening+=prior.DebitMinor/100m-prior.CreditMinor/100m;
        }
        var lines=new List<CustomerLedgerLine>();
        var running=opening;
        var originals=db.Set<CustomerLedgerEntry>();
        await foreach(var row in entries.Where(x=>x.EffectiveDate>=from)
            .OrderBy(x=>x.EffectiveDate).ThenBy(x=>x.PostedUtc).ThenBy(x=>x.Id)
            .Select(x=>new {Entry=x,PaymentDocumentId=x.OriginalId==null?(Guid?)x.DocumentId:
                originals.Where(original=>original.Id==x.OriginalId && original.CompanyId==x.CompanyId &&
                    original.CustomerId==x.CustomerId && original.Source==(x.Source=="ReceiptPaymentReversal"?"ReceiptPayment":"RefundPayment"))
                    .Select(original=>(Guid?)original.DocumentId).FirstOrDefault()})
            .Select(row=>new
            {
                x=row.Entry,
                PaymentMode=(row.Entry.Source=="ChequeClearance" || row.Entry.Source=="ChequeReturn")?"Cheque":
                    viewReceiptModes && (row.Entry.Source=="ReceiptPayment" || row.Entry.Source=="ReceiptPaymentReversal")
                    ?(from payment in db.Set<CustomerReceiptPayment>()
                      join receipt in db.Set<CustomerReceipt>() on new {payment.CompanyId,Id=payment.ReceiptId}
                          equals new {receipt.CompanyId,Id=receipt.DraftId}
                      where payment.CompanyId==row.Entry.CompanyId && payment.Id==row.PaymentDocumentId &&
                            receipt.CustomerId==row.Entry.CustomerId
                      select payment.Mode).FirstOrDefault():
                    viewRefundModes && (row.Entry.Source=="RefundPayment" || row.Entry.Source=="RefundPaymentReversal" ||
                        row.Entry.Source=="RefundPaymentCancellation")
                    ?(from payment in db.Set<RefundPaymentLine>()
                      join refund in db.Set<CustomerRefundDraft>() on new {payment.CompanyId,Id=payment.DraftId}
                          equals new {refund.CompanyId,refund.Id}
                      where payment.CompanyId==row.Entry.CompanyId && payment.Id==row.PaymentDocumentId &&
                            refund.CustomerId==row.Entry.CustomerId
                      select payment.Mode).FirstOrDefault():null
            })
            .Select(row=>new {row.x.Id,row.x.EffectiveDate,row.x.Reference,row.x.Source,row.x.DebitMinor,row.x.CreditMinor,
                row.x.OriginalId,row.x.PostedUtc,row.PaymentMode,
                ChequeNumber=viewCheques && (row.x.Source=="ChequeClearance" || row.x.Source=="ChequeReturn")
                    ?(from chequeEvent in db.Set<ChequeEvent>()
                      join payment in db.Set<CustomerReceiptPayment>() on new {chequeEvent.CompanyId,Id=chequeEvent.PaymentId}
                          equals new {payment.CompanyId,payment.Id}
                      join receipt in db.Set<CustomerReceipt>() on new {payment.CompanyId,Id=payment.ReceiptId}
                          equals new {receipt.CompanyId,Id=receipt.DraftId}
                      where chequeEvent.CompanyId==row.x.CompanyId && chequeEvent.Id==row.x.DocumentId &&
                            receipt.CustomerId==row.x.CustomerId && payment.Mode=="Cheque"
                      select payment.ChequeNumber).FirstOrDefault():null,
                Offset=row.x.Source=="RefundPaymentCancellation" || row.x.Source=="RefundPayment" &&
                    entries.Any(c=>c.Source=="RefundPaymentCancellation" && c.OriginalId==row.x.Id && c.EffectiveDate==row.x.EffectiveDate)})
            .AsAsyncEnumerable().WithCancellation(ct))
        {
            var dr=row.DebitMinor/100m;
            var cr=row.CreditMinor/100m;
            debit+=dr;credit+=cr;
            if(!row.Offset) running+=dr-cr;
            lines.Add(new(row.Id,row.EffectiveDate,"",row.Reference,row.Source,dr,cr,incomplete?null:running,
                reversalAudit && (row.Source is "DebitAdjustmentReversal" or "CreditAdjustmentReversal")?row.PostedUtc:null,
                OriginalId:row.OriginalId,ChequeNumber:row.ChequeNumber,PaymentMode:row.PaymentMode));
        }
        return new(CompanyOutcome.Success,incomplete?"Legacy finalized invoices are missing ledger postings. Authoritative balances are unavailable.":null,
            Lines:lines,Opening:incomplete?null:opening,Debit:debit,Credit:credit,Balance:incomplete?null:opening+debit-credit,AsOf:asOf);
    }
}
