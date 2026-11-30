using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

internal sealed class ReceiptHistoryStore(BillingDbContext db,Guid company)
{
    internal const int PageSize=50;
    private IQueryable<CustomerReceipt> Receipts=>db.Set<CustomerReceipt>().AsNoTracking().Where(x=>x.CompanyId==company);
    private IQueryable<CustomerReceiptPayment> Payments=>db.Set<CustomerReceiptPayment>().AsNoTracking().Where(x=>x.CompanyId==company);

    internal async Task<CustomerLedgerResult> DetailAsync(CustomerLedgerRequest request,bool audit,CancellationToken ct)
    {
        var date=request.ReceiptHistory?.AsOf??DateOnly.FromDateTime(DateTime.Today);
        if(date==DateOnly.MinValue || date>DateOnly.FromDateTime(DateTime.Today))
            return new(CompanyOutcome.InvalidInput,"Choose a financial as-of date on or before today.");
        var receipt=await Receipts.SingleOrDefaultAsync(x=>x.DraftId==request.PostedReceiptId && x.Date<=date &&
            (request.CustomerId==null || x.CustomerId==request.CustomerId),ct);
        if(receipt is null) return new(CompanyOutcome.NotFound,"The posted receipt is unavailable for this date.");
        var identity=await db.Set<ReceiptDocumentIdentity>().AsNoTracking()
            .SingleOrDefaultAsync(x=>x.CompanyId==company && x.ReceiptId==receipt.DraftId,ct);
        var companyName=identity?.CompanyName??await db.Set<Company>().Where(x=>x.Id==company).Select(x=>x.LegalName).SingleAsync(ct);
        var customer=identity?.CustomerName??await db.Set<Customer>().Where(x=>x.Id==receipt.CustomerId && x.CompanyId==company)
            .Select(x=>x.LegalName).SingleAsync(ct);
        var year=await db.Set<FinancialYear>().Where(x=>x.Id==receipt.FinancialYearId && x.CompanyId==company).Select(x=>x.Code).SingleAsync(ct);
        var summary=(await SummariesAsync([receipt],date,ct))[receipt.DraftId].Amounts;
        var payments=await Payments.Where(x=>x.ReceiptId==receipt.DraftId).OrderBy(x=>x.Line).ToArrayAsync(ct);
        var timeline=await TimelineAsync(receipt,payments,date,audit,ct);
        var header=new ReceiptHistoryRow(receipt.DraftId,receipt.Number,receipt.Date,year,customer,summary);
        return new(CompanyOutcome.Success,ReceiptHistory:new(Detail:new(header,payments.Select(x=>new ReceiptDraftPayment(
            x.Mode,x.AmountMinor/100m,x.EffectiveDate,x.Reference,x.Account,x.ChequeNumber,x.ChequeDate,x.Notes)).ToArray(),
            timeline,receipt.Notes,companyName,identity?.CustomerCode??"",identity?.CompanyAddress??"",identity?.CustomerAddress??"",
            identity?.Registration??"",identity?.Logo,identity is not null,date)));
    }

    private async Task<ReceiptTimelineItem[]> TimelineAsync(CustomerReceipt receipt,CustomerReceiptPayment[] payments,DateOnly date,
        bool audit,CancellationToken ct)
    {
        var entries=new List<(Guid Id,Guid Actor,DateTime Utc,ReceiptTimelineItem Event)>();
        void Add(Guid id,Guid actor,string kind,DateOnly effective,long minor,string reference,DateTime utc,string? reason=null,int order=0)
        {
            entries.Add((id,actor,utc,new(kind,effective,minor/100m,reference,audit?utc:null,Reason:audit?reason:null,Order:order)));
        }
        Add(receipt.DraftId,receipt.PostedBy,"Receipt posted",receipt.Date,receipt.TotalMinor,receipt.Number,receipt.PostedUtc);
        var ids=payments.Select(x=>x.Id).ToArray();
        var cheques=await db.Set<ChequeEvent>().Where(x=>x.CompanyId==company && ids.Contains(x.PaymentId) && x.EffectiveDate<=date).ToArrayAsync(ct);
        var clearanceIds=cheques.Where(x=>x.Kind=="Cleared").Select(x=>x.Id).ToArray();
        var ledger=await db.Set<CustomerLedgerEntry>().Where(x=>x.CompanyId==company && x.EffectiveDate<=date &&
            (x.Source=="ReceiptPayment" && ids.Contains(x.DocumentId) || x.Source=="ChequeClearance" && clearanceIds.Contains(x.DocumentId)))
            .ToArrayAsync(ct);
        foreach(var row in ledger.Where(x=>x.Source=="ReceiptPayment"))
            Add(row.Id,row.ActorId,"Payment recognized",row.EffectiveDate,row.CreditMinor,receipt.Number,row.PostedUtc,order:1);
        var instruments=payments.ToDictionary(x=>x.Id);
        foreach(var row in cheques)
            Add(row.Id,row.ActorId,"Cheque "+row.Kind.ToLowerInvariant(),row.EffectiveDate,instruments[row.PaymentId].AmountMinor,
                instruments[row.PaymentId].ChequeNumber,row.PostedUtc,row.Reason,order:row.Step==1?1:3);
        var recognition=ledger.Select(x=>x.Id).ToArray();
        var reversals=await db.Set<ReceiptPaymentReversal>().Where(x=>x.CompanyId==company &&
            recognition.Contains(x.RecognitionId) && x.EffectiveDate<=date).ToArrayAsync(ct);
        foreach(var row in reversals) Add(row.Id,row.ActorId,"Payment reversed",row.EffectiveDate,row.AmountMinor,
            receipt.Number,row.PostedUtc,row.Reason,order:3);
        var allocations=await (from x in db.Set<PaymentAllocationEvent>()
            join i in db.Set<SalesInvoice>() on new {x.CompanyId,Id=x.InvoiceId} equals new {i.CompanyId,i.Id}
            where x.CompanyId==company && recognition.Contains(x.RecognitionId) && x.EffectiveDate<=date
            select new {Event=x,Invoice=i.Number}).ToArrayAsync(ct);
        foreach(var row in allocations)
        {
            var x=row.Event;
            var kind=x.Method=="InvoiceCancellation"?"Allocation released on invoice cancellation":
                x.OriginalId.HasValue?"Allocation released":"Payment allocated";
            Add(x.Id,x.ActorId,kind,x.EffectiveDate,x.AmountMinor,row.Invoice??"",x.PostedUtc,x.Reason,order:2);
        }
        var users=new Dictionary<Guid,string>();
        if(audit)
        {
            var actors=entries.Select(x=>x.Actor).Distinct().ToArray();
            users=await db.Set<User>().Where(x=>actors.Contains(x.Id)).ToDictionaryAsync(x=>x.Id,x=>x.Username,ct);
        }
        return entries.OrderBy(x=>x.Event.Date).ThenBy(x=>x.Utc).ThenBy(x=>x.Event.Order).ThenBy(x=>x.Id)
            .Select(x=>x.Event with {Actor=users.GetValueOrDefault(x.Actor)}).ToArray();
    }

    internal static async Task<ReceiptDocumentIdentity> CaptureIdentityAsync(BillingDbContext db,Company company,CustomerReceipt receipt,
        Guid registrationId,CancellationToken ct)=>
        await CapturePartiesAsync(db,company,receipt.DraftId,receipt.CustomerId,registrationId,ct);

    internal static async Task<ReceiptDocumentIdentity> CapturePartiesAsync(BillingDbContext db,Company company,Guid documentId,
        Guid customerId,Guid registrationId,CancellationToken ct,bool useReceiptLogoPreference=true)
    {
        var customer=await db.Set<Customer>().SingleAsync(x=>x.CompanyId==company.Id && x.Id==customerId,ct);
        var address=await db.Set<CustomerAddress>().Where(x=>x.CompanyId==company.Id && x.CustomerId==customer.Id &&
            x.IsActive && x.IsDefaultBilling).OrderBy(x=>x.Id).FirstOrDefaultAsync(ct);
        var companyAddress=await db.Set<CompanyAddress>().Where(x=>x.CompanyId==company.Id)
            .OrderByDescending(x=>x.IsDefaultBilling).ThenBy(x=>x.Id).FirstOrDefaultAsync(ct);
        var gst=await db.Set<GstRegistration>().Where(x=>x.CompanyId==company.Id && x.Id==registrationId)
            .Select(x=>x.Gstin).SingleOrDefaultAsync(ct);
        var showLogo=!useReceiptLogoPreference || (await SettingsStore.ReadCompanyAsync(db,company.Id,ct)).Get(SettingsRegistry.ReceiptLogo);
        var brand=showLogo?await db.Set<CompanySettings>()
            .Where(x=>x.CompanyId==company.Id && x.ShowPrimaryLogo).Select(x=>x.Logo1AssetId).SingleOrDefaultAsync(ct):null;
        var logo=brand is Guid brandId?await db.Set<BrandingAsset>().Where(x=>x.CompanyId==company.Id && x.Id==brandId)
            .Select(x=>x.Content).SingleOrDefaultAsync(ct):null;
        static string Join(params string?[] parts)=>string.Join(", ",parts.Where(x=>!string.IsNullOrWhiteSpace(x)));
        return new() {ReceiptId=documentId,CompanyId=company.Id,CompanyName=company.DisplayName??company.LegalName,
            Registration=gst??"",CustomerName=customer.LegalName,CustomerCode=customer.Code,Logo=logo,
            CustomerAddress=address is null?"":Join(address.Line1,address.Line2,address.City,address.StateName,address.PostalCode,address.Country),
            CompanyAddress=companyAddress is null?"":Join(companyAddress.Lines,companyAddress.Line2,companyAddress.City,
                companyAddress.StateCode,companyAddress.PostalCode,companyAddress.CountryCode)};
    }

    internal async Task<CustomerLedgerResult> ListAsync(CustomerLedgerRequest request,CancellationToken ct)
    {
        if(request.ReceiptHistory is not { } filter || filter.AsOf==DateOnly.MinValue ||
            filter.AsOf>DateOnly.FromDateTime(DateTime.Today) || filter.From>filter.To ||
            filter.Page is <0 or >100000 || new[]{filter.Number,filter.Reference}.Any(x=>x.Length>120 || x.Any(char.IsControl)) ||
            filter.Sort is not ("Newest" or "Oldest" or "Number") ||
            filter.Mode is not ("" or "Cash" or "Bank Transfer" or "UPI" or "Cheque" or "Card") ||
            filter.Recognition is not ("" or "Recognized" or "Pending" or "Scheduled" or "Unrecognized") ||
            filter.Cheque is not ("" or "Pending" or "Cleared" or "Bounced" or "Cancelled" or "Returned") ||
            filter.Allocation is not ("" or "Allocated" or "Unallocated") ||
            filter.Reversal is not ("" or "Reversed" or "Returned" or "None"))
            return new(CompanyOutcome.InvalidInput,"Review the receipt history dates and filters.");
        var number=filter.Number.Trim().ToUpperInvariant();
        var reference=filter.Reference.Trim().ToUpperInvariant();
        var history=from r in Receipts
            join c in db.Set<Customer>() on new {r.CompanyId,Id=r.CustomerId} equals new {c.CompanyId,c.Id}
            join y in db.Set<FinancialYear>() on new {r.CompanyId,Id=r.FinancialYearId} equals new {y.CompanyId,y.Id}
            where (request.CustomerId==null || r.CustomerId==request.CustomerId) &&
                (filter.YearId==null || r.FinancialYearId==filter.YearId) &&
                (!filter.From.HasValue || r.Date>=filter.From) && (!filter.To.HasValue || r.Date<=filter.To) &&
                r.Date<=filter.AsOf && (number=="" || r.Number.ToUpper().Contains(number)) &&
                ((filter.Mode=="" && reference=="") || Payments.Any(p=>p.ReceiptId==r.DraftId &&
                   (filter.Mode=="" || p.Mode==filter.Mode) && (reference=="" ||
                    p.Reference.ToUpper().Contains(reference) || p.ChequeNumber.ToUpper().Contains(reference))))
            select new {Receipt=r,Customer=c.LegalName,Year=y.Code};
        var ordered=filter.Sort switch
        {
            "Oldest"=>history.OrderBy(x=>x.Receipt.Date).ThenBy(x=>x.Receipt.DraftId),
            "Number"=>history.OrderBy(x=>x.Receipt.Number).ThenBy(x=>x.Receipt.DraftId),
            _=>history.OrderByDescending(x=>x.Receipt.Date).ThenBy(x=>x.Receipt.DraftId)
        };
        var export=request.Action==CustomerLedgerAction.ExportReceiptHistory;
        var rows=new List<ReceiptHistoryRow>();
        var count=0;
        var totals=new PostedReceipt("",0,0,0,0,OperationalAdvance:
            filter.AsOf==DateOnly.FromDateTime(DateTime.Today)?0m:null);
        for(var offset=0;;offset+=200)
        {
            var batch=await ordered.Skip(offset).Take(200).ToArrayAsync(ct);
            if(batch.Length==0) break;
            var summaries=await SummariesAsync(batch.Select(x=>x.Receipt).ToArray(),filter.AsOf,ct);
            foreach(var item in batch)
            {
                var summary=summaries[item.Receipt.DraftId];
                var a=summary.Amounts;
                if(!Matches(filter,a,summary.Statuses)) continue;
                if(export || count>=filter.Page*PageSize && rows.Count<PageSize)
                    rows.Add(new(item.Receipt.DraftId,item.Receipt.Number,item.Receipt.Date,item.Year,item.Customer,a));
                count++;
                totals=totals with {Total=totals.Total+a.Total,Recognized=totals.Recognized+a.Recognized,
                    PendingCheque=totals.PendingCheque+a.PendingCheque,Scheduled=totals.Scheduled+a.Scheduled,
                    BouncedOrCancelled=totals.BouncedOrCancelled+a.BouncedOrCancelled,Returned=totals.Returned+a.Returned,
                    Allocated=totals.Allocated+a.Allocated,Unallocated=totals.Unallocated+a.Unallocated,Reversed=totals.Reversed+a.Reversed,
                    OperationalAdvance=totals.OperationalAdvance+a.OperationalAdvance};
            }
            if(batch.Length<200) break;
        }
        return new(CompanyOutcome.Success,ReceiptHistory:new(rows,count,totals));
    }

    private static bool Matches(ReceiptHistoryFilter f,PostedReceipt s,IReadOnlySet<string> statuses)=>
        (f.Recognition switch {"Recognized"=>s.Recognized>0,"Pending"=>s.PendingCheque>0,"Scheduled"=>s.Scheduled>0,
            "Unrecognized"=>s.Recognized==0,_=>true}) &&
        (f.Cheque=="" || statuses.Contains(f.Cheque)) &&
        (f.Allocation switch {"Allocated"=>s.Allocated>0,"Unallocated"=>s.Unallocated>0,_=>true}) &&
        (f.Reversal switch {"Reversed"=>s.Reversed>0,"Returned"=>s.Returned>0,"None"=>s.Reversed==0 && s.Returned==0,_=>true});

    internal sealed record ReceiptSummary(PostedReceipt Amounts,IReadOnlySet<string> Statuses);
    internal async Task<Dictionary<Guid,ReceiptSummary>> SummariesAsync(IReadOnlyList<CustomerReceipt> receipts,DateOnly date,CancellationToken ct)
    {
        var ids=receipts.Select(x=>x.DraftId).ToArray();
        var payments=await Payments.Where(x=>ids.Contains(x.ReceiptId)).ToArrayAsync(ct);
        var paymentIds=payments.Select(x=>x.Id).ToArray();
        var events=await db.Set<ChequeEvent>().AsNoTracking().Where(x=>x.CompanyId==company &&
            paymentIds.Contains(x.PaymentId) && x.EffectiveDate<=date).ToArrayAsync(ct);
        var clearanceIds=events.Where(x=>x.Kind=="Cleared").Select(x=>x.Id).ToArray();
        var recognition=await db.Set<CustomerLedgerEntry>().AsNoTracking().Where(x=>x.CompanyId==company &&
            (x.Source=="ReceiptPayment" && paymentIds.Contains(x.DocumentId) ||
             x.Source=="ChequeClearance" && clearanceIds.Contains(x.DocumentId))).Select(x=>new {x.Id,x.DocumentId,x.Source}).ToArrayAsync(ct);
        var recognitionIds=recognition.Select(x=>x.Id).ToArray();
        var reversed=await db.Set<ReceiptPaymentReversal>().Where(x=>x.CompanyId==company && recognitionIds.Contains(x.RecognitionId) &&
            x.EffectiveDate<=date).GroupBy(x=>x.RecognitionId).Select(x=>new {Id=x.Key,Total=x.Sum(y=>y.AmountMinor)}).ToArrayAsync(ct);
        var allocated=await db.Set<PaymentAllocationEvent>().Where(x=>x.CompanyId==company && recognitionIds.Contains(x.RecognitionId) &&
            x.EffectiveDate<=date).GroupBy(x=>x.RecognitionId).Select(x=>new {Id=x.Key,Total=x.Sum(y=>y.OriginalId==null?y.AmountMinor:-y.AmountMinor)}).ToArrayAsync(ct);
        var clearance=events.Where(x=>x.Kind=="Cleared").ToDictionary(x=>x.Id,x=>x.PaymentId);
        var byPayment=recognition.ToLookup(x=>x.Source=="ChequeClearance"?clearance[x.DocumentId]:x.DocumentId,x=>x.Id);
        var byReceipt=payments.ToLookup(x=>x.ReceiptId);
        var byCheque=events.ToLookup(x=>x.PaymentId);
        var reversedById=reversed.ToDictionary(x=>x.Id,x=>x.Total);
        var allocatedById=allocated.ToDictionary(x=>x.Id,x=>x.Total);
        var current=date==DateOnly.FromDateTime(DateTime.Today);
        var refundedById=await (from funding in RefundSourceAccounting.RecognizedBy(db,date)
            where recognitionIds.Contains(funding.RecognitionId)
            group funding by funding.RecognitionId into items
            select new {Id=items.Key,Total=items.Sum(x=>x.AmountMinor)}).ToDictionaryAsync(x=>x.Id,x=>x.Total,ct);
        var financialRestoredById=await RefundSourceAccounting.FinancialRestoredBy(db,date).Where(x=>recognitionIds.Contains(x.RecognitionId))
            .GroupBy(x=>x.RecognitionId).Select(x=>new {Id=x.Key,Total=x.Sum(y=>y.AmountMinor)})
            .ToDictionaryAsync(x=>x.Id,x=>x.Total,ct);
        var restoredById=current?await RefundSourceAccounting.RestoredBy(db,date).Where(x=>recognitionIds.Contains(x.RecognitionId))
            .GroupBy(x=>x.RecognitionId).Select(x=>new {Id=x.Key,Total=x.Sum(y=>y.AmountMinor)})
            .ToDictionaryAsync(x=>x.Id,x=>x.Total,ct):new Dictionary<Guid,long>();
        var reservedById=current?await db.Set<CustomerRefundReservation>().Where(x=>recognitionIds.Contains(x.RecognitionId))
            .GroupBy(x=>x.RecognitionId).Select(x=>new {Id=x.Key,Total=x.Sum(y=>y.OriginalId==null?y.AmountMinor:-y.AmountMinor)})
            .ToDictionaryAsync(x=>x.Id,x=>x.Total,ct):new Dictionary<Guid,long>();
        return receipts.ToDictionary(r=>r.DraftId,r=>
        {
            var lines=byReceipt[r.DraftId].ToArray();
            var chequeEvents=lines.SelectMany(x=>byCheque[x.Id]).ToArray();
            var lineRecognition=lines.SelectMany(x=>byPayment[x.Id]).ToArray();
            var reversedTotal=lineRecognition.Sum(x=>reversedById.GetValueOrDefault(x))/100m;
            var allocatedTotal=lineRecognition.Sum(x=>allocatedById.GetValueOrDefault(x))/100m;
            var original=CustomerReceiptPosting.Summary(r,lines,date,chequeEvents);
            var net=original.Recognized-reversedTotal;
            var nonChequeRecognition=lines.Where(x=>x.Mode!="Cheque" && x.EffectiveDate<=date).SelectMany(x=>byPayment[x.Id]);
            var protectedNonCheque=nonChequeRecognition.Sum(x=>current?checked(reservedById.GetValueOrDefault(x)-restoredById.GetValueOrDefault(x)):
                checked(refundedById.GetValueOrDefault(x)-financialRestoredById.GetValueOrDefault(x)))/100m;
            return new ReceiptSummary(original with {Recognized=net,Allocated=allocatedTotal,Reversed=reversedTotal,
                Unallocated=net-allocatedTotal-lineRecognition.Sum(x=>checked(refundedById.GetValueOrDefault(x)-financialRestoredById.GetValueOrDefault(x)))/100m,
                ReversibleNonCheque=Math.Max(0,original.ReversibleNonCheque-reversedTotal-protectedNonCheque),
                OperationalAdvance=current?Math.Max(0,net-allocatedTotal-lineRecognition.Sum(x=>checked(reservedById.GetValueOrDefault(x)-restoredById.GetValueOrDefault(x)))/100m):null},
                lines.Where(x=>x.Mode=="Cheque").Select(x=>byCheque[x.Id].MaxBy(e=>e.Step)?.Kind??"Pending").ToHashSet());
        });
    }
}
