using System.Security.Cryptography;
using System.Text.Json;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

internal sealed class CustomerAllocationStore(BillingDbContext db,Guid company,Guid actor)
{
    internal IQueryable<PaymentAllocationEvent> Events=>db.Set<PaymentAllocationEvent>().Where(x=>x.CompanyId==company);
    private IQueryable<CustomerLedgerEntry> Ledger=>db.Set<CustomerLedgerEntry>().Where(x=>x.CompanyId==company);
    internal sealed record Fund(Guid Id,Guid ReceiptId,string Number,string Mode,DateOnly Date,long Gross,long Free,
        long Recognized,long Reversed,long Allocated,long Reserved,long HistoricalFree);
    private sealed record Invoice(Guid Id,string Number,DateOnly Date,DateOnly Due,long Gross,long Free);

    internal async Task<CustomerLedgerResult> RunAsync(CustomerLedgerAction action,Guid customer,AllocationRequest input,CancellationToken ct)
    {
        if(input.Date==DateOnly.MinValue || input.Date>DateOnly.FromDateTime(DateTime.Today))
            return Invalid("Choose a valid effective date on or before today.");
        if(input.InvoiceSearch.Length>120 || input.InvoiceSearch.Any(char.IsControl))
            return Invalid("Review the invoice search.");
        if(action==CustomerLedgerAction.AllocationHistory) return await HistoryAsync(customer,input.Date,ct);
        var writing=action is CustomerLedgerAction.PostAllocation or CustomerLedgerAction.ReverseAllocation;
        var signature=Fingerprint(new {Action=action,Customer=customer,Input=input with {Confirmation=null,OperationId=null}});
        FinancialYear? year=null;
        if(writing)
        {
            if(input.OperationId is not Guid operation || operation==Guid.Empty) return Invalid("An operation ID is required.");
            var prior=await Events.Where(x=>x.OperationId==operation).ToArrayAsync(ct);
            if(prior.Length>0)
                return prior.All(x=>x.CustomerId==customer && x.Signature==signature)?
                    new(CompanyOutcome.Success,"Success — Allocation operation already recorded."):
                    new(CompanyOutcome.Conflict,"This operation ID already belongs to a different allocation.");
            year=await db.Set<FinancialYear>().SingleOrDefaultAsync(x=>x.CompanyId==company && x.Status=="Open" &&
                x.Start<=input.Date && x.End>=input.Date,ct);
            if(year is null) return Invalid("The effective date must be in an open financial year.");
        }
        if(action==CustomerLedgerAction.ReverseAllocation)
            return await ReverseAsync(customer,input,year!.Id,signature,ct);

        var funds=await FundsAsync(customer,input.Date,ct);
        var invoices=await InvoicesAsync(customer,input,ct);
        var available=funds.Sum(x=>x.Free)/100m;
        if(action==CustomerLedgerAction.AllocationOptions)
            return new(CompanyOutcome.Success,Allocation:new(
                Funds:funds.Where(x=>x.Free>0).Select(x=>new AllocationFund(x.Id,x.ReceiptId,x.Number,x.Mode,x.Date,x.Gross/100m,x.Free/100m)).ToArray(),
                Invoices:invoices.Select(x=>new AllocationInvoice(x.Id,x.Number,x.Date,x.Due,x.Gross/100m,x.Free/100m)).ToArray(),
                Available:available,Recognized:funds.Sum(x=>x.Gross)/100m,Allocated:funds.Sum(x=>x.Allocated)/100m));
        funds=funds.Where(x=>x.Free>0 && (input.ReceiptId is null || x.ReceiptId==input.ReceiptId) &&
            (input.RecognitionId is null || x.Id==input.RecognitionId)).ToArray();
        var settings=await SettingsStore.ReadCompanyAsync(db,company,ct);
        if(input.Method=="")
            input=input with {Method=settings.Get(SettingsRegistry.ReceiptManual)?settings.Get(SettingsRegistry.ReceiptAllocationMethod):"FIFO"};
        if(input.Method is not ("FIFO" or "Manual")) return Invalid("Choose FIFO or Manual.");
        if(input.Method=="Manual" && !settings.Get(SettingsRegistry.ReceiptManual))
            return Invalid("Manual allocation is disabled in company receipt settings.");
        var selectedFunds=funds.Sum(x=>x.Free);
        long limit=selectedFunds;
        if(input.Limit is decimal cap && (!Minor(cap,out limit) || limit>selectedFunds))
            return Invalid("The requested amount exceeds the selected available funds or has invalid precision.");
        var targets=new List<(Invoice Invoice,long Amount)>();
        var allowPartial=settings.Get(SettingsRegistry.ReceiptPartial);
        if(input.Method=="Manual")
        {
            if(input.Targets is not {Count:>0 and <=200} picks || picks.Select(x=>x.InvoiceId).Distinct().Count()!=picks.Count)
                return Invalid("Select distinct eligible invoices with positive allocation amounts.");
            foreach(var pick in picks)
            {
                var invoice=invoices.SingleOrDefault(x=>x.Id==pick.InvoiceId);
                if(invoice is null || !Minor(pick.Amount,out var amount) || amount>invoice.Free)
                    return Invalid("An invoice is ineligible or the requested amount exceeds its outstanding amount.");
                targets.Add((invoice,amount));
            }
            if(targets.Sum(x=>x.Amount)>limit) return Invalid("The requested allocation exceeds the available funds.");
        }
        else
        {
            foreach(var invoice in invoices)
            {
                var amount=Math.Min(invoice.Free,limit);
                if(amount==0 || !allowPartial && amount<invoice.Free) break;
                targets.Add((invoice,amount));
                limit-=amount;
            }
        }
        if(!allowPartial && targets.Any(t=>t.Amount<t.Invoice.Free))
            return Invalid("Partial invoice settlement is disabled in company receipt settings.");
        var lines=new List<AllocationLine>();
        var index=0;
        var remaining=funds.Length==0?0:funds[0].Free;
        foreach(var target in targets)
        {
            var amount=target.Amount;
            while(amount>0)
            {
                var fund=funds[index];
                var portion=Math.Min(amount,remaining);
                lines.Add(new(fund.Id,target.Invoice.Id,fund.Number,target.Invoice.Number,portion/100m));
                amount-=portion;remaining-=portion;
                if(remaining==0 && ++index<funds.Length) remaining=funds[index].Free;
            }
        }
        if(lines.Count==0) return Invalid("No eligible invoices and recognized funds are available for this allocation.");
        if(!settings.Get(SettingsRegistry.ReceiptCrossYear))
        {
            var eventYear=year?.Id??await db.Set<FinancialYear>().Where(x=>x.CompanyId==company &&
                x.Status=="Open" && x.Start<=input.Date && x.End>=input.Date).Select(x=>(Guid?)x.Id).SingleOrDefaultAsync(ct);
            var lineFunds=lines.Select(x=>x.RecognitionId).ToArray();
            var lineInvoices=lines.Select(x=>x.InvoiceId).ToArray();
            if(eventYear is null || await Ledger.AnyAsync(x=>lineFunds.Contains(x.Id) && x.FinancialYearId!=eventYear,ct) ||
                await db.Set<SalesInvoice>().AnyAsync(x=>x.CompanyId==company && lineInvoices.Contains(x.Id) &&
                    x.FinancialYearId!=eventYear,ct))
                return Invalid("Cross-year allocation is disabled for this company.");
        }
        var confirmation=Fingerprint(new {Customer=customer,Date=input.Date,input.Method,SelectedFunds=selectedFunds,Lines=lines});
        if(action==CustomerLedgerAction.PreviewAllocation)
            return new(CompanyOutcome.Success,Allocation:new(Lines:lines,Available:selectedFunds/100m-lines.Sum(x=>x.Amount),Confirmation:confirmation));
        if(input.Confirmation!=confirmation) return Invalid("The allocation changed. Review a fresh preview.");
        var recognitionIds=lines.Select(x=>x.RecognitionId).ToArray();
        var invoiceIds=lines.Select(x=>x.InvoiceId).ToArray();
        if(await Events.AnyAsync(x=>x.EffectiveDate>input.Date &&
            (recognitionIds.Contains(x.RecognitionId) || invoiceIds.Contains(x.InvoiceId)),ct))
            return Invalid("Later allocation activity exists for a selected fund or invoice. Use an effective date on or after that activity.");
        if(await Ledger.AnyAsync(x=>x.OriginalId.HasValue && recognitionIds.Contains(x.OriginalId.Value) &&
            x.EffectiveDate>input.Date,ct))
            return Invalid("A selected payment has a later reversal. Use a date on or after that activity.");
        if(await db.Set<SalesInvoice>().AnyAsync(x=>invoiceIds.Contains(x.Id) && x.CompanyId==company &&
            db.Set<DocumentNumberLedger>().Any(n=>n.CompanyId==company && n.Id==x.LedgerId && n.Status!="Issued"),ct))
            return Invalid("A selected invoice is no longer issued.");
        var now=DateTime.UtcNow;
        for(var i=0;i<lines.Count;i++)
        {
            var line=lines[i];
            Stage(new PaymentAllocationEvent {CompanyId=company,CustomerId=customer,RecognitionId=line.RecognitionId,
                InvoiceId=line.InvoiceId,FinancialYearId=year!.Id,OperationId=input.OperationId!.Value,Line=i+1,
                EffectiveDate=input.Date,AmountMinor=CustomerLedgerPosting.ToMinor(line.Amount),Method=input.Method,
                Signature=signature,ActorId=actor,PostedUtc=now});
            await db.SaveChangesAsync(ct);
        }
        return new(CompanyOutcome.Success,"Success — Allocation posted.");
    }

    private async Task<CustomerLedgerResult> ReverseAsync(Guid customer,AllocationRequest input,Guid year,string signature,CancellationToken ct)
    {
        if(!Minor(input.Limit??0,out var amount) || string.IsNullOrWhiteSpace(input.Reason) ||
            input.Reason.Length>500 || input.Reason.Any(char.IsControl))
            return Invalid("Enter a positive reversal amount and a single-line reason.");
        var original=await Events.SingleOrDefaultAsync(x=>x.Id==input.ReverseId && x.OriginalId==null && x.CustomerId==customer,ct);
        if(original is null || original.EffectiveDate>input.Date) return Invalid("Select an allocation effective by the reversal date.");
        if(await Events.AnyAsync(x=>x.EffectiveDate>input.Date &&
            (x.RecognitionId==original.RecognitionId || x.InvoiceId==original.InvoiceId),ct))
            return Invalid("Use a date on or after the latest allocation activity for the fund and invoice.");
        var used=await Events.Where(x=>x.OriginalId==original.Id).SumAsync(x=>x.AmountMinor,ct);
        if(amount>original.AmountMinor-used) return Invalid("The reversal exceeds the remaining allocation.");
        StageReversal(original,input.OperationId!.Value,1,year,input.Date,amount,"Reversal",signature,input.Reason.Trim(),DateTime.UtcNow);
        await db.SaveChangesAsync(ct);
        return new(CompanyOutcome.Success,"Success — Allocation reversed.");
    }

    internal async Task<Fund[]> FundsAsync(Guid customer,DateOnly date,CancellationToken ct) =>
        (await FundsByCustomerAsync(customer,date,ct)).Select(x=>x.Fund).ToArray();

    internal async Task<(Guid CustomerId, Fund Fund)[]> FundsByCustomerAsync(Guid? customer,DateOnly date,CancellationToken ct)
    {
        var rows=await (from e in Ledger
            join p in db.Set<CustomerReceiptPayment>() on (e.Source=="ReceiptPayment"?e.DocumentId:
                db.Set<ChequeEvent>().Where(x=>x.Id==e.DocumentId && x.CompanyId==company).Select(x=>x.PaymentId).FirstOrDefault()) equals p.Id
            join r in db.Set<CustomerReceipt>() on new {p.CompanyId,Id=p.ReceiptId} equals new {r.CompanyId,Id=r.DraftId}
            where (customer==null || e.CustomerId==customer) && e.EffectiveDate<=date && p.CompanyId==company && r.CustomerId==e.CustomerId &&
                (e.Source=="ReceiptPayment" || e.Source=="ChequeClearance")
            orderby e.EffectiveDate,e.PostedUtc,e.Id
            select new {e.Id,e.CustomerId,p.ReceiptId,r.Number,p.Mode,e.EffectiveDate,e.CreditMinor,
                Reversed=Ledger.Where(x=>x.OriginalId==e.Id && x.EffectiveDate<=date).Sum(x=>x.DebitMinor),
                Used=Events.Where(x=>x.RecognitionId==e.Id && x.EffectiveDate<=date)
                    .Sum(x=>x.OriginalId==null?x.AmountMinor:-x.AmountMinor),
                Consumed=RefundSourceAccounting.RecognizedBy(db,date).Where(f=>f.RecognitionId==e.Id).Sum(f=>f.AmountMinor)
                    -RefundSourceAccounting.FinancialRestoredBy(db,date).Where(f=>f.RecognitionId==e.Id).Sum(f=>f.AmountMinor),
                Restored=RefundSourceAccounting.RestoredBy(db,date).Where(f=>f.RecognitionId==e.Id).Sum(f=>f.AmountMinor),
                Reserved=db.Set<CustomerRefundReservation>().Where(x=>x.RecognitionId==e.Id)
                    .Sum(x=>x.OriginalId==null?x.AmountMinor:-x.AmountMinor)}).ToArrayAsync(ct);
        return rows.Select(x=>
        {
            var net=checked(x.CreditMinor-x.Reversed);
            var historical=checked(net-x.Used-x.Consumed);
            var remaining=checked(x.Reserved-x.Restored-x.Consumed);
            return (x.CustomerId,new Fund(x.Id,x.ReceiptId,x.Number,x.Mode,x.EffectiveDate,net,
                Math.Max(0,checked(historical-remaining)),x.CreditMinor,x.Reversed,x.Used,remaining,historical));
        }).ToArray();
    }

    private async Task<Invoice[]> InvoicesAsync(Guid customer,AllocationRequest input,CancellationToken ct)
    {
        var term=input.InvoiceSearch.Trim().ToUpperInvariant();
        var rows=await (from i in db.Set<SalesInvoice>()
            join e in Ledger on i.Id equals e.DocumentId
            join number in db.Set<DocumentNumberLedger>() on i.LedgerId equals (Guid?)number.Id
            join snapshot in db.Set<InvoiceSnapshot>() on i.LedgerId equals (Guid?)snapshot.LedgerId
            where i.CompanyId==company && i.CustomerId==customer && e.Source=="Invoice" && e.CustomerId==customer &&
                e.EffectiveDate<=input.Date && number.CompanyId==company && snapshot.CompanyId==company &&
                (input.InvoiceYearId==null || i.FinancialYearId==input.InvoiceYearId) &&
                (term=="" || number.CompleteNumber.ToUpper().Contains(term)) &&
                !Ledger.Any(r=>r.OriginalId==e.Id && r.EffectiveDate<=input.Date) &&
                (number.Status=="Issued" || Ledger.Any(r=>r.OriginalId==e.Id && r.EffectiveDate>input.Date))
            select new {i.Id,number.CompleteNumber,i.Date,snapshot.SnapshotJson,e.DebitMinor,
                Used=Events.Where(x=>x.InvoiceId==i.Id && x.EffectiveDate<=input.Date)
                    .Sum(x=>x.OriginalId==null?x.AmountMinor:-x.AmountMinor)}).ToArrayAsync(ct);
        return rows.Where(x=>x.DebitMinor>x.Used).Select(x=>new Invoice(x.Id,x.CompleteNumber,x.Date,
            JsonSerializer.Deserialize<SalesInvoiceSnapshot>(x.SnapshotJson)?.Draft.DueDate??x.Date,
            x.DebitMinor,x.DebitMinor-x.Used)).OrderBy(x=>x.Due).ThenBy(x=>x.Date).ThenBy(x=>x.Id).ToArray();
    }

    private async Task<CustomerLedgerResult> HistoryAsync(Guid customer,DateOnly date,CancellationToken ct)
    {
        var history=await (from a in Events
            join i in db.Set<SalesInvoice>() on a.InvoiceId equals i.Id
            join e in Ledger on a.RecognitionId equals e.Id
            join u in db.Set<User>() on a.ActorId equals u.Id
            where a.CustomerId==customer && a.EffectiveDate<=date
            orderby a.EffectiveDate descending,a.PostedUtc descending,a.Id
            select new {a,e.Reference,i.Number,u.Username,Reversed=Events.Where(x=>x.OriginalId==a.Id && x.EffectiveDate<=date).Sum(x=>x.AmountMinor)})
            .Take(200).ToArrayAsync(ct);
        return new(CompanyOutcome.Success,Allocation:new(History:history.Select(x=>new AllocationHistory(x.a.Id,x.Reference,
            x.Number??"",x.a.EffectiveDate,x.a.Method,x.a.AmountMinor/100m,x.a.OriginalId.HasValue?0:(x.a.AmountMinor-x.Reversed)/100m,
            x.a.OriginalId,x.a.Reason,x.Username,x.a.PostedUtc)).ToArray()));
    }

    internal Task<long> NetForReceiptAsync(Guid receipt,DateOnly date,CancellationToken ct) =>
        (from a in Events join e in Ledger on a.RecognitionId equals e.Id
         join p in db.Set<CustomerReceiptPayment>() on (e.Source=="ReceiptPayment"?e.DocumentId:
             db.Set<ChequeEvent>().Where(x=>x.Id==e.DocumentId && x.CompanyId==company).Select(x=>x.PaymentId).FirstOrDefault()) equals p.Id
         where p.CompanyId==company && p.ReceiptId==receipt && a.EffectiveDate<=date
         select a.OriginalId==null?a.AmountMinor:-a.AmountMinor).SumAsync(ct);

    internal Task<long> NetForInvoiceAsync(Guid invoice,CancellationToken ct) =>
        Events.Where(x=>x.InvoiceId==invoice).SumAsync(x=>x.OriginalId==null?x.AmountMinor:-x.AmountMinor,ct);

    internal async Task<decimal> AvailableAsync(Guid customer,DateOnly date,CancellationToken ct) =>
        (await FundsAsync(customer,date,ct)).Sum(x=>x.Free)/100m;

    internal async Task<long> ReservedAsync(Guid recognition,DateOnly date,CancellationToken ct) =>
        checked(await db.Set<CustomerRefundReservation>().Where(x=>x.RecognitionId==recognition)
            .SumAsync(x=>x.OriginalId==null?x.AmountMinor:-x.AmountMinor,ct)
            -await RefundSourceAccounting.RestoredBy(db,date).Where(x=>x.RecognitionId==recognition)
                .SumAsync(x=>x.AmountMinor,ct));

    internal async Task<(AllocationView Preview,PaymentAllocationEvent[] Active,long[] Amounts)> PreviewReleaseAsync(
        Guid? recognition,DateOnly date,CancellationToken ct,Guid? invoice=null,long limit=long.MaxValue)
    {
        var rows=await (from a in Events
            join i in db.Set<SalesInvoice>() on a.InvoiceId equals i.Id
            join e in Ledger on a.RecognitionId equals e.Id
            where (recognition==null || a.RecognitionId==recognition) && (invoice==null || a.InvoiceId==invoice) && a.OriginalId==null
            orderby a.EffectiveDate descending,a.PostedUtc descending,a.Id
            select new {a,i.Number,e.Reference,Remaining=a.AmountMinor-Events.Where(x=>x.OriginalId==a.Id).Sum(x=>x.AmountMinor)})
            .ToArrayAsync(ct);
        var active=new List<PaymentAllocationEvent>();
        var amounts=new List<long>();
        var lines=new List<AllocationLine>();
        foreach(var row in rows.Where(x=>x.Remaining>0))
        {
            if(limit==0) break;
            var amount=Math.Min(limit,row.Remaining);
            active.Add(row.a);amounts.Add(amount);
            lines.Add(new(row.a.RecognitionId,row.a.InvoiceId,row.Reference,row.Number??"",amount/100m));
            limit-=amount;
        }
        return (new(Lines:lines,Confirmation:Fingerprint(new {Recognition=recognition,Invoice=invoice,Date=date,
            Release=active.Select((entry,index)=>new {entry.Id,Amount=amounts[index]}).ToArray()})),active.ToArray(),amounts.ToArray());
    }

    internal void StageReversal(PaymentAllocationEvent original,Guid operation,int line,Guid year,DateOnly date,
        long amount,string method,string signature,string reason,DateTime now)=>
        Stage(new PaymentAllocationEvent {CompanyId=company,CustomerId=original.CustomerId,RecognitionId=original.RecognitionId,
            InvoiceId=original.InvoiceId,FinancialYearId=year,OperationId=operation,OriginalId=original.Id,Line=line,
            EffectiveDate=date,AmountMinor=amount,Method=method,Signature=signature,Reason=reason,ActorId=actor,PostedUtc=now});

    private void Stage(PaymentAllocationEvent entry)
    {
        if(db.Database.CurrentTransaction is null) throw new InvalidOperationException("An allocation requires the caller transaction.");
        db.Add(entry);
        db.Add(new AuditEvent{CompanyId=company,ActorUserId=actor,ActorKind="User",RecordType="PaymentAllocation",
            RecordId=entry.Id.ToString(),Action=entry.OriginalId.HasValue?"CustomerAllocationReversed":"CustomerAllocationPosted",
            ChangesJson=JsonSerializer.Serialize(new {entry.OperationId,entry.OriginalId,entry.InvoiceId,entry.RecognitionId})});
    }

    internal static string Fingerprint<T>(T value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    internal static bool Minor(decimal value,out long minor)
    {
        minor=0;
        if(value is <=0 or >999999999999m || decimal.Round(value,2)!=value) return false;
        minor=CustomerLedgerPosting.ToMinor(value);return true;
    }
    private static CustomerLedgerResult Invalid(string message)=>new(CompanyOutcome.InvalidInput,message);
}
