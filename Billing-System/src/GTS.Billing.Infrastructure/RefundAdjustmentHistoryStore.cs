using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

internal sealed class RefundAdjustmentHistoryStore(BillingDbContext db,Guid company,Func<string,bool> can)
{
    internal static bool Handles(CustomerLedgerAction action)=>action is CustomerLedgerAction.FinancialHistory or
        CustomerLedgerAction.FinancialHistoryDetails or CustomerLedgerAction.ExportFinancialHistory or
        CustomerLedgerAction.ExportFinancialHistoryEvents or CustomerLedgerAction.PreviewFinancialDocument or
        CustomerLedgerAction.PrintFinancialDocument or CustomerLedgerAction.PrepareFinancialShare;

    private sealed class Document
    {
        public Guid Id { get; init; }
        public Guid CustomerId { get; init; }
        public Guid YearId { get; init; }
        public Guid NumberId { get; init; }
        public string Type { get; init; }="";
        public string Number { get; init; }="";
        public DateOnly Date { get; init; }
        public DateTime PostedUtc { get; init; }
        public long Amount { get; init; }
        public string Category { get; init; }="";
        public string? Invoice { get; init; }
    }

    internal async Task<CustomerLedgerResult> ReadAsync(CustomerLedgerRequest request,CancellationToken ct)
    {
        var action=request.Action;
        var financeDate=DateOnly.FromDateTime(DateTime.Today);
        var filter=request.FinancialHistory;
        if(filter is null || filter.AsOf==DateOnly.MinValue || filter.AsOf>financeDate || filter.From>filter.To ||
            filter.PostedFromUtc>filter.PostedToUtc || filter.Page is <0 or >100000 || filter.PageSize is not (25 or 50 or 100) ||
            filter.Sort is not ("Newest" or "Oldest" or "Number" or "Amount") ||
            new[]{filter.Reference,filter.PaymentMode,filter.Instrument,filter.Invoice,filter.Category,filter.Status,filter.Type}
                .Any(x=>x.Length>120 || x.Any(char.IsControl)))
            return new(CompanyOutcome.InvalidInput,"Review the history filters and effective as-of date.");
        var audit=can("Audit");
        if(!audit && (filter.PostedFromUtc!=null || filter.PostedToUtc!=null))
            return new(CompanyOutcome.Forbidden,"Posting timestamps require financial history audit access.");
        if((action is CustomerLedgerAction.ExportFinancialHistory or CustomerLedgerAction.ExportFinancialHistoryEvents) && !can("Export") ||
            action==CustomerLedgerAction.PrepareFinancialShare && !can("Share"))
            return new(CompanyOutcome.Forbidden,"You do not have permission for this document action.");

        var detail=action is CustomerLedgerAction.FinancialHistoryDetails or CustomerLedgerAction.PreviewFinancialDocument or
            CustomerLedgerAction.PrintFinancialDocument or CustomerLedgerAction.PrepareFinancialShare;
        if(detail && request.FinancialDocumentId is null)
            return new(CompanyOutcome.InvalidInput,"Select a posted document.");
        var refunds=from p in db.Set<CustomerPostedRefund>()
            join d in db.Set<CustomerRefundDraft>() on p.DraftId equals d.Id
            where p.CompanyId==company && d.CompanyId==company
            select new Document {Id=d.Id,CustomerId=d.CustomerId,YearId=d.FinancialYearId,NumberId=p.NumberLedgerId,
                Type="Advance Refund",Number=p.Number,Date=d.RequestDate,PostedUtc=p.PostedUtc,Amount=d.AmountMinor,Category="",Invoice=null};
        var adjustments=from p in db.Set<CustomerPostedAdjustment>()
            join d in db.Set<CustomerAdjustment>() on p.DraftId equals d.Id
            where p.CompanyId==company && d.CompanyId==company
            select new Document {Id=d.Id,CustomerId=d.CustomerId,YearId=d.FinancialYearId,NumberId=p.NumberLedgerId,
                Type=d.Direction+" Adjustment",Number=p.Number,Date=d.EffectiveDate,PostedUtc=p.PostedUtc,
                Amount=d.AmountMinor,Category=d.Category,Invoice=db.Set<SalesInvoice>().Where(x=>x.Id==d.InvoiceId &&
                    x.CompanyId==company && x.CustomerId==d.CustomerId).Select(x=>x.Number).FirstOrDefault()};
        var documents=new List<Document>();
        if(can("Refund")) documents.AddRange(await Select(refunds).ToArrayAsync(ct));
        if(can("Adjustment")) documents.AddRange(await Select(adjustments).ToArrayAsync(ct));
        if(detail && documents.Count!=1) return new(CompanyOutcome.NotFound,"No authorized posted document matches the selection.");
        if(detail && (action is CustomerLedgerAction.PreviewFinancialDocument or CustomerLedgerAction.PrintFinancialDocument) &&
            !can(request.FinancialEventId.HasValue?"PrintReversal":documents[0].Type=="Advance Refund"?"PrintRefund":"PrintAdjustment"))
            return new(CompanyOutcome.Forbidden,"You do not have permission to render this document.");

        var ids=documents.Select(d=>d.Id).ToArray();
        var refundIds=documents.Where(d=>d.Type=="Advance Refund").Select(d=>d.Id).ToArray();
        var payments=await db.Set<RefundPaymentLine>().Where(x=>x.CompanyId==company && refundIds.Contains(x.DraftId))
            .Select(x=>new {x.Id,x.DraftId,x.Mode,x.AmountMinor,x.EffectiveDate,x.Reference,x.ChequeNumber,x.ExternalIdentity}).ToArrayAsync(ct);
        var paymentIds=payments.Select(x=>x.Id).ToArray();
        var refundEvents=await db.Set<RefundPaymentEvent>().Where(e=>paymentIds.Contains(e.PaymentId)).ToArrayAsync(ct);
        var reversalDrafts=await db.Set<AdjustmentReversalDraft>().Where(x=>x.CompanyId==company && ids.Contains(x.AdjustmentId))
            .Select(x=>new {x.Id,x.AdjustmentId,x.AmountMinor,x.Reason,
                State=db.Set<AdjustmentReversalDecision>().Where(e=>e.DraftId==x.Id).OrderByDescending(e=>e.Version).Select(e=>e.State).FirstOrDefault()})
            .ToArrayAsync(ct);
        var reversalIds=reversalDrafts.Select(x=>x.Id).ToArray();
        var originalLedger=await db.Set<CustomerLedgerEntry>().Where(x=>x.CompanyId==company &&
            (paymentIds.Contains(x.DocumentId) || (ids.Contains(x.DocumentId) && (x.Source=="DebitAdjustment" || x.Source=="CreditAdjustment"))))
            .Select(x=>new {x.Id,x.DocumentId,x.Source,x.Reference,x.EffectiveDate,x.PostedUtc,x.DebitMinor,x.CreditMinor}).ToArrayAsync(ct);
        var originals=originalLedger.ToLookup(x=>x.DocumentId);
        var ledgerIds=originalLedger.Select(x=>x.Id).ToArray();
        var corrections=await db.Set<CustomerLedgerEntry>().Where(x=>x.CompanyId==company && x.OriginalId.HasValue &&
            ledgerIds.Contains(x.OriginalId.Value) && (x.Source=="RefundPaymentReversal" || x.Source=="RefundPaymentCancellation" ||
            x.Source=="DebitAdjustmentReversal" || x.Source=="CreditAdjustmentReversal")).ToArrayAsync(ct);
        var corrected=corrections.ToLookup(x=>x.OriginalId);
        var postedReversals=corrections.Where(x=>reversalIds.Contains(x.DocumentId)).Select(x=>x.DocumentId).ToHashSet();
        var paymentsByDocument=payments.ToLookup(x=>x.DraftId);
        var eventsByPayment=refundEvents.ToLookup(x=>x.PaymentId);
        var adjustmentsByDocument=reversalDrafts.ToLookup(x=>x.AdjustmentId);
        var customerIds=documents.Select(x=>x.CustomerId).Distinct().ToArray();
        var customers=await db.Set<Customer>().Where(x=>x.CompanyId==company && customerIds.Contains(x.Id)).Select(x=>new {x.Id,x.LegalName}).ToDictionaryAsync(x=>x.Id,ct);
        var yearIds=documents.Select(x=>x.YearId).Distinct().ToArray();
        var years=await db.Set<FinancialYear>().Where(x=>x.CompanyId==company && yearIds.Contains(x.Id)).Select(x=>new {x.Id,x.Code}).ToDictionaryAsync(x=>x.Id,ct);
        var numbers=documents.Select(x=>x.NumberId).ToArray();
        var names=await db.Set<RefundAdjustmentDocumentIdentity>().Where(x=>x.CompanyId==company && numbers.Contains(x.NumberLedgerId))
            .Select(x=>new {x.NumberLedgerId,x.CustomerName}).ToDictionaryAsync(x=>x.NumberLedgerId,ct);
        var result=new List<(Document Document,FinancialHistoryRow Row,List<FinancialHistoryEvent> Timeline)>();
        var includeEvents=action!=CustomerLedgerAction.PrepareFinancialShare && (detail || action==CustomerLedgerAction.ExportFinancialHistoryEvents);
        var assignments=includeEvents
            ?await db.Set<RefundPaymentFunding>().Where(x=>paymentIds.Contains(x.PaymentId)).ToArrayAsync(ct):[];
        var assignmentsByPayment=assignments.ToLookup(x=>x.PaymentId);
        var restorations=includeEvents && can("Reversal")
            ?await db.Set<RefundFundingRestoration>().Where(x=>paymentIds.Contains(x.PaymentId)).ToArrayAsync(ct):[];
        var restorationsByEvent=restorations.ToLookup(x=>x.EventId);
        var recognitionIds=assignments.Select(x=>x.RecognitionId).Distinct().ToArray();
        var receiptReferences=await db.Set<CustomerLedgerEntry>().Where(x=>x.CompanyId==company && recognitionIds.Contains(x.Id))
            .Select(x=>new {x.Id,x.Reference}).ToDictionaryAsync(x=>x.Id,x=>x.Reference,ct);
        var reversalEvidence=audit && includeEvents && can("Reversal")
            ?await db.Set<AdjustmentReversalDraft>().Where(x=>x.CompanyId==company && reversalIds.Contains(x.Id))
                .Select(x=>new {x.Id,x.Evidence}).ToDictionaryAsync(x=>x.Id,x=>x.Evidence,ct):[];
        foreach(var doc in documents)
        {
            var paymentRows=paymentsByDocument[doc.Id];
            if((filter.PaymentMode.Length!=0 || filter.Instrument.Length!=0) &&
                !paymentRows.Any(p=>(filter.PaymentMode.Length==0 || p.Mode==filter.PaymentMode) &&
                    (filter.Instrument.Length==0 || can("Refund") &&
                    RefundAdjustmentIdentity.Mask(p.Mode=="Cheque"?p.ChequeNumber:p.ExternalIdentity??p.Reference)
                        .Contains(filter.Instrument,StringComparison.OrdinalIgnoreCase)))) continue;
            var amount=new FinancialHistoryAmounts(Original:doc.Amount);
            var timeline=new List<FinancialHistoryEvent>();
            if(doc.Type=="Advance Refund")
            {
                foreach(var p in paymentRows)
                {
                    var ledger=originals[p.Id].SingleOrDefault(x=>x.Source=="RefundPayment");
                    var lifecycle=eventsByPayment[p.Id];
                    var ended=lifecycle.Any(e=>e.EffectiveDate<=filter.AsOf && e.Kind is "Bounce" or "CancelCheque" or "CancelFuture");
                    var endedNow=lifecycle.Any(e=>e.EffectiveDate<=financeDate && e.Kind is "Bounce" or "CancelCheque" or "CancelFuture");
                    var effective=ledger!=null && ledger.EffectiveDate<=filter.AsOf;
                    var paymentCorrections=ledger is null?[]:corrected[ledger.Id].ToArray();
                    var effectiveReversed=paymentCorrections.Where(x=>x.EffectiveDate<=filter.AsOf).Sum(x=>x.CreditMinor);
                    amount+=new FinancialHistoryAmounts(Gross:effective?p.AmountMinor:0,Reversed:effectiveReversed,
                        Pending:p.Mode=="Cheque" && !effective && !ended?p.AmountMinor:0,
                        Scheduled:p.Mode!="Cheque" && ledger is not null && ledger.EffectiveDate>filter.AsOf && !ended?p.AmountMinor:0,
                        Released:ended?p.AmountMinor:0,
                        Encumbered:!endedNow && (ledger is null || ledger.EffectiveDate>financeDate)?p.AmountMinor:0);
                    if(!includeEvents) continue;
                    timeline.Add(new(p.Id,null,p.Mode,p.EffectiveDate,p.AmountMinor,
                        RefundAdjustmentIdentity.Mask(p.Mode=="Cheque"?p.ChequeNumber:p.ExternalIdentity??p.Reference)));
                    foreach(var assignment in assignmentsByPayment[p.Id])
                        timeline.Add(new(p.Id,assignment.RecognitionId,"Funding assigned",p.EffectiveDate,assignment.AmountMinor,
                            receiptReferences.GetValueOrDefault(assignment.RecognitionId)??""));
                    if(ledger is not null) timeline.Add(new(ledger.Id,p.Id,"Refund payment recognized",ledger.EffectiveDate,
                        ledger.DebitMinor,ledger.Reference,audit?ledger.PostedUtc:null));
                    foreach(var e in lifecycle)
                    {
                        if(!can("Reversal") && (e.Kind is "Return" or "Reverse" or "CancelFuture")) continue;
                        timeline.Add(new(e.Id,e.OriginalLedgerId??p.Id,e.Kind,e.EffectiveDate,e.AmountMinor,
                            doc.Number+" · RF-"+e.Id.ToString("N"),audit?e.PostedUtc:null,audit?e.Reason:null,
                            paymentCorrections.SingleOrDefault(c=>c.DocumentId==e.Id)?.EffectiveDate,audit?e.Evidence:null));
                        foreach(var restoration in restorationsByEvent[e.Id])
                            timeline.Add(new(e.Id,restoration.RecognitionId,"Funding restored",e.EffectiveDate,restoration.AmountMinor,
                                receiptReferences.GetValueOrDefault(restoration.RecognitionId)??""));
                    }
                }
            }
            else
            {
                var ledger=originals[doc.Id].SingleOrDefault();
                var effective=ledger!=null && ledger.EffectiveDate<=filter.AsOf;
                var links=ledger is null?[]:corrected[ledger.Id].ToArray();
                var committed=adjustmentsByDocument[doc.Id].Where(x=>!postedReversals.Contains(x.Id) &&
                    x.State is RefundRequestStatus.Pending or RefundRequestStatus.Approved or RefundRequestStatus.Authorized).Sum(x=>x.AmountMinor);
                amount+=new FinancialHistoryAmounts(Gross:effective?doc.Amount:0,
                    Reversed:links.Where(x=>x.EffectiveDate<=filter.AsOf).Sum(x=>checked(x.DebitMinor+x.CreditMinor)),
                    Committed:committed,Reversible:ledger is null?0:checked(doc.Amount-committed-
                        links.Sum(x=>checked(x.DebitMinor+x.CreditMinor))));

                if(includeEvents && ledger is not null)
                {
                    timeline.Add(new(ledger.Id,null,ledger.Source,ledger.EffectiveDate,doc.Amount,doc.Number,audit?ledger.PostedUtc:null));
                    if(can("Reversal")) timeline.AddRange(links.Select(x=>new FinancialHistoryEvent(x.Id,ledger.Id,x.Source,x.EffectiveDate,
                        checked(x.DebitMinor+x.CreditMinor),x.Reference,audit?x.PostedUtc:null,audit?x.Notes:null,Evidence:reversalEvidence.GetValueOrDefault(x.DocumentId))));
                }
            }
            var status=amount.Reversed>0 && amount.Net==0?"Fully reversed":amount.Reversed>0?"Partially reversed":
                doc.Type!="Advance Refund"?"Posted":amount.Net==doc.Amount?"Recognized":
                amount.Net>0?"Partially recognized":amount.Released==doc.Amount?"Unpaid funding released":
                amount.Pending>0?"Pending clearance":"Scheduled";
            if(filter.Status.Length!=0 && status!=filter.Status) continue;
            result.Add((doc,new(doc.Id,doc.Type,doc.Number,names.GetValueOrDefault(doc.NumberId)?.CustomerName ??
                customers[doc.CustomerId].LegalName,years[doc.YearId].Code,doc.Date,audit?doc.PostedUtc:null,status,amount),timeline));
        }
        if(detail)
        {
            if(result.Count!=1) return new(CompanyOutcome.NotFound,"The document no longer matches the selected filters.");
            if(request.FinancialEventId is Guid eventId)
            {
                var correction=result[0].Timeline.SingleOrDefault(x=>x.Id==eventId && x.Kind is
                    "Reverse" or "Return" or "CancelFuture" or "DebitAdjustmentReversal" or "CreditAdjustmentReversal");
                if(!can("Reversal") || correction is null)
                    return new(CompanyOutcome.NotFound,"The requested reversal acknowledgement is unavailable.");
                var original=result[0];
                original.Timeline.RemoveAll(x=>!ReferenceEquals(x,correction));
            }
            var document=await DetailAsync(result[0],ct);
            if(action is CustomerLedgerAction.PrintFinancialDocument or CustomerLedgerAction.PreviewFinancialDocument && document.Identity is null)
                return new(CompanyOutcome.Unavailable,"The posting-time identity snapshot is unavailable for this document.");
            return Success(new(Detail:document));
        }
        var ordered=(filter.Sort switch
        {
            "Oldest"=>result.OrderBy(x=>x.Row.EffectiveDate),
            "Number"=>result.OrderBy(x=>x.Row.Number,StringComparer.OrdinalIgnoreCase),
            "Amount"=>result.OrderByDescending(x=>x.Row.Amounts.Original),
            _=>result.OrderByDescending(x=>x.Row.EffectiveDate)
        }).ThenBy(x=>x.Document.Type).ThenBy(x=>x.Document.Id).ToArray();
        var totals=result.GroupBy(x=>x.Row.Type).ToDictionary(g=>g.Key,g=>g.Aggregate(new FinancialHistoryAmounts(),(a,x)=>a+x.Row.Amounts));
        var export=action is CustomerLedgerAction.ExportFinancialHistory or CustomerLedgerAction.ExportFinancialHistoryEvents;
        var rows=(export?ordered:ordered.Skip(checked(filter.Page*filter.PageSize)).Take(filter.PageSize)).Select(x=>x.Row).ToArray();
        var eventExport=action==CustomerLedgerAction.ExportFinancialHistoryEvents
            ?ordered.Select(x=>new FinancialHistoryDetail(x.Row,filter.AsOf,null,OrderEvents(x.Timeline))).ToArray():null;
        return Success(new(rows,result.Count,totals,Details:eventExport));

        IQueryable<Document> Select(IQueryable<Document> query)
        {
            var number=filter.Reference.Trim().ToUpperInvariant();
            return query.Where(x=>(!detail || x.Id==request.FinancialDocumentId) &&
                (request.CustomerId==null || x.CustomerId==request.CustomerId) && (request.YearId==null || x.YearId==request.YearId) &&
                (filter.Type=="" || x.Type==filter.Type) && (filter.From==null || x.Date>=filter.From) &&
                (filter.To==null || x.Date<=filter.To) && x.Date<=filter.AsOf &&
                (filter.PostedFromUtc==null || x.PostedUtc>=filter.PostedFromUtc) && (filter.PostedToUtc==null || x.PostedUtc<filter.PostedToUtc) &&
                (filter.Invoice=="" || x.Invoice!=null && x.Invoice.Contains(filter.Invoice)) &&
                (filter.Category=="" || x.Category==filter.Category) &&
                (number=="" || x.Number.ToUpper().Contains(number) || x.Id.ToString().ToUpper().Contains(number)));
        }

        async Task<FinancialHistoryDetail> DetailAsync((Document Document,FinancialHistoryRow Row,List<FinancialHistoryEvent> Timeline) item,
            CancellationToken token)
        {
            var identity=action==CustomerLedgerAction.PrepareFinancialShare?null:await db.Set<RefundAdjustmentDocumentIdentity>()
                .Where(x=>x.CompanyId==company && x.NumberLedgerId==item.Document.NumberId)
                .Select(x=>new FinancialHistoryIdentity(x.CompanyDisplayName,x.CompanyLegalName,x.CompanyAddress,x.Registration,
                    x.CustomerName,x.CustomerCode,x.CustomerAddress,x.DocumentJson,x.Logo)).SingleOrDefaultAsync(token);
            if(audit && action==CustomerLedgerAction.FinancialHistoryDetails)
            {
                if(item.Document.Type=="Advance Refund")
                {
                    var decisions=await db.Set<CustomerRefundDecision>().Where(x=>x.DraftId==item.Document.Id).ToArrayAsync(token);
                    item.Timeline.AddRange(decisions.Select(d=>new FinancialHistoryEvent(d.Id,null,
                        d.Action+" · "+d.State,DateOnly.FromDateTime(d.PostedUtc),0,item.Document.Number,d.PostedUtc,d.Reason)));
                }
                else
                {
                    var decisions=await db.Set<CustomerAdjustmentDecision>().Where(x=>x.DraftId==item.Document.Id).ToArrayAsync(token);
                    item.Timeline.AddRange(decisions.Select(d=>new FinancialHistoryEvent(d.Id,null,
                        d.Kind+" · "+d.State,DateOnly.FromDateTime(d.PostedUtc),0,item.Document.Number,d.PostedUtc,d.Reason)));
                }
            }
            return new(item.Row,filter.AsOf,identity,OrderEvents(item.Timeline));
        }
    }

    private static FinancialHistoryEvent[] OrderEvents(IEnumerable<FinancialHistoryEvent> events)=>
        events.OrderBy(x=>x.Date).ThenBy(x=>x.PostedUtc).ThenBy(x=>x.Id).ToArray();

    private static CustomerLedgerResult Success(FinancialHistoryResult result)=>new(CompanyOutcome.Success,FinancialHistory:result);
}
