using System.Text.Json;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

internal sealed class CustomerChequeStore(BillingDbContext db,Guid company,Guid actor)
{
    private IQueryable<ChequeEvent> Events=>db.Set<ChequeEvent>().Where(x=>x.CompanyId==company);
    private IQueryable<ChequeEvent> EffectiveEvents(DateOnly date)=>Events.Where(x=>x.EffectiveDate<=date);
    private IQueryable<Instrument> Instruments=>from payment in db.Set<CustomerReceiptPayment>()
        join receipt in db.Set<CustomerReceipt>() on new {payment.CompanyId,Id=payment.ReceiptId}
            equals new {receipt.CompanyId,Id=receipt.DraftId}
        join customer in db.Set<Customer>() on new {receipt.CompanyId,Id=receipt.CustomerId}
            equals new {customer.CompanyId,customer.Id}
        where payment.CompanyId==company && payment.Mode=="Cheque" && payment.RecognitionPolicy=="AfterClearance"
        select new Instrument {Payment=payment,Receipt=receipt,CustomerName=customer.LegalName};
    private IQueryable<Instrument> InstrumentsAt(DateOnly date,Guid? customer)=>Instruments
        .Where(x=>x.Receipt.Date<=date && (customer==null || x.Receipt.CustomerId==customer));
    private sealed class Instrument
    {
        public required CustomerReceiptPayment Payment {get;init;}
        public required CustomerReceipt Receipt {get;init;}
        public required string CustomerName {get;init;}
    }

    internal static string? Permission(string kind)=>kind switch
    {
        "Cleared"=>"Clear","Bounced"=>"Bounce","Cancelled"=>"CancelPending","Returned"=>"Return",_=>null
    };

    internal async Task<CustomerLedgerResult> ListAsync(CustomerLedgerRequest request,CancellationToken ct)
    {
        var filter=request.Cheques??new();
        if(filter.From>filter.To || !Plain(filter.Receipt,120) || !Plain(filter.Number,40) || !Plain(filter.Bank,120) ||
            filter.Status is not ("" or "Pending" or "Cleared" or "Bounced" or "Cancelled" or "Returned"))
            return Invalid("Review the cheque filters.");
        var today=DateOnly.FromDateTime(DateTime.Today);
        var asOf=request.AsOf??today;
        var receipt=filter.Receipt.Trim().ToUpperInvariant();
        var number=filter.Number.Trim().ToUpperInvariant();
        var bank=filter.Bank.Trim().ToUpperInvariant();
        var events=EffectiveEvents(asOf);
        var query=from i in InstrumentsAt(asOf,request.CustomerId)
            where (!filter.From.HasValue || i.Payment.ChequeDate>=filter.From)
                && (!filter.To.HasValue || i.Payment.ChequeDate<=filter.To)
                && (receipt=="" || i.Receipt.Number.ToUpper().Contains(receipt))
                && (number=="" || i.Payment.ChequeNumber.ToUpper().Contains(number))
                && (bank=="" || i.Payment.Account.ToUpper().Contains(bank))
            let status=events.Where(x=>x.PaymentId==i.Payment.Id).OrderByDescending(x=>x.Step)
                .Select(x=>x.Kind).FirstOrDefault()??"Pending"
            where filter.Status=="" || status==filter.Status
            orderby i.Payment.ChequeDate descending,i.Payment.Id
            select new {i.Payment.Id,i.CustomerName,i.Receipt.Number,Cheque=i.Payment.ChequeNumber,
                i.Payment.Account,i.Payment.ChequeDate,i.Payment.AmountMinor,Status=status,
                StatusDate=events.Where(x=>x.PaymentId==i.Payment.Id).OrderByDescending(x=>x.Step)
                    .Select(x=>(DateOnly?)x.EffectiveDate).FirstOrDefault()};
        var download=request.Action==CustomerLedgerAction.DownloadCheques;
        if(download && (filter.From is null || filter.To is null)) return Invalid("Select a cheque download date range.");
        var rows=await query.Take(download?10001:200).ToArrayAsync(ct);
        if(rows.Length>10000) return Invalid("More than 10,000 cheques match. Choose a shorter download date range.");
        if(rows.Any(x=>x.ChequeDate is null))
            return Invalid("A posted cheque is missing its cheque date. Review the receipt details.");
        return new(CompanyOutcome.Success,!download && rows.Length==200?"Showing up to 200 cheques. Refine the filters for more specific results.":null,
            Cheques:rows.Select(x=>new ChequeRow(x.Id,x.CustomerName,x.Number,x.Cheque,x.Account,x.ChequeDate!.Value,
                x.AmountMinor/100m,x.Status,x.StatusDate)).ToArray());
    }

    internal async Task<DashboardPendingCheques> PendingTotalsAsync(DateOnly date,Guid? customer,CancellationToken ct)
    {
        var events=EffectiveEvents(date);
        // Every recorded lifecycle step takes the instrument out of Pending.
        return await InstrumentsAt(date,customer).Where(x=>!events.Any(e=>e.PaymentId==x.Payment.Id))
            .GroupBy(_=>1).Select(g=>new DashboardPendingCheques(g.Count(),g.Sum(x=>x.Payment.AmountMinor)))
            .SingleOrDefaultAsync(ct) ?? new(0,0);
    }

    internal async Task<CustomerLedgerResult> HistoryAsync(Guid? paymentId,CancellationToken ct)
    {
        if(!await Instruments.AnyAsync(x=>x.Payment.Id==paymentId,ct)) return new(CompanyOutcome.NotFound,"Cheque not found.");
        var history=await (from e in Events join u in db.Set<User>() on e.ActorId equals u.Id
            where e.PaymentId==paymentId orderby e.Step
            select new ChequeEventRow(e.Kind,e.EffectiveDate,e.BankReference,e.Reason,u.Username,e.PostedUtc)).ToArrayAsync(ct);
        return new(CompanyOutcome.Success,ChequeHistory:history);
    }

    internal async Task<CustomerLedgerResult> PreviewReturnAsync(ChequeCommand command,CancellationToken ct)
    {
        var recognition=await (from e in Events
            join l in db.Set<CustomerLedgerEntry>() on e.Id equals l.DocumentId
            where e.PaymentId==command.PaymentId && e.Kind=="Cleared" && l.CompanyId==company &&
                l.Source=="ChequeClearance" && l.EffectiveDate<=command.EffectiveDate
            select l.Id).SingleOrDefaultAsync(ct);
        if(recognition==Guid.Empty) return Invalid("No clearance credit is effective by the requested date.");
        var allocations=new CustomerAllocationStore(db,company,actor);
        if(await allocations.ReservedAsync(recognition,command.EffectiveDate,ct)>0)
            return Invalid("This cheque has funds reserved or already used for a refund.");
        var preview=await allocations.PreviewReleaseAsync(recognition,command.EffectiveDate,ct);
        return new(CompanyOutcome.Success,Allocation:preview.Preview);
    }

    internal async Task<CustomerLedgerResult> RecordAsync(ChequeCommand command,bool canReleaseAllocations,CancellationToken ct)
    {
        if(command.OperationId==Guid.Empty || !Plain(command.BankReference,120) || !Plain(command.Reason,500) ||
            (command.Kind=="Cleared"?string.IsNullOrWhiteSpace(command.BankReference):string.IsNullOrWhiteSpace(command.Reason)))
            return Invalid("Enter the required bank reference or reason.");
        var instrument=await Instruments.SingleOrDefaultAsync(x=>x.Payment.Id==command.PaymentId,ct);
        if(instrument is null) return new(CompanyOutcome.NotFound,"Cheque not found.");
        var reference=command.BankReference.Trim();
        var reason=command.Reason.Trim();
        if(await db.Set<ChequeEvent>().SingleOrDefaultAsync(x=>x.Id==command.OperationId,ct) is { } saved)
            return saved.CompanyId==company && saved.PaymentId==command.PaymentId && saved.Kind==command.Kind &&
                saved.EffectiveDate==command.EffectiveDate && saved.BankReference==reference && saved.Reason==reason
                ?new(CompanyOutcome.Success,$"Success — Cheque {saved.Kind.ToLowerInvariant()}."):
                new(CompanyOutcome.Conflict,"This operation ID already belongs to another cheque event.");
        var first=await Events.SingleOrDefaultAsync(x=>x.PaymentId==command.PaymentId && x.Step==1,ct);
        var returned=command.Kind=="Returned";
        if(returned?first is not {Kind:"Cleared"} || await Events.AnyAsync(x=>x.PaymentId==command.PaymentId && x.Step==2,ct):first is not null)
            return Invalid("The cheque status changed. Refresh it before recording another event.");
        var payment=instrument.Payment;
        var receipt=instrument.Receipt;
        var date=command.EffectiveDate;
        if(date>DateOnly.FromDateTime(DateTime.Today) || date<receipt.Date ||
            (command.Kind=="Cleared" && (date<payment.ChequeDate || date<payment.EffectiveDate)) ||
            (returned && date<first!.EffectiveDate))
            return Invalid("Use a valid effective date on or before today and in the required event order.");
        var year=await db.Set<FinancialYear>().SingleOrDefaultAsync(x=>x.CompanyId==company && x.Status=="Open" &&
            x.Start<=date && x.End>=date,ct);
        if(year is null) return Invalid("The event date must be in an open financial year.");
        var ledger=new CustomerLedgerPosting(db,company,actor);
        var financial=returned || command.Kind=="Cleared";
        if(financial && await ledger.ActiveOpenings.AnyAsync(x=>x.CustomerId==receipt.CustomerId && x.EffectiveDate>date,ct))
            return Invalid("The event date precedes an active customer opening balance cutoff.");
        CustomerLedgerEntry? original=null;
        if(returned)
        {
            // Phase 2D must release allocations here before allowing a return against allocated funds.
            original=await ledger.Entries.SingleOrDefaultAsync(x=>x.Source=="ChequeClearance" && x.DocumentId==first!.Id,ct);
            if(original is null || original.CreditMinor!=payment.AmountMinor ||
                await ledger.Entries.AnyAsync(x=>x.OriginalId==original.Id,ct))
                return Invalid("No unreversed matching clearance credit is available.");
        }
        var now=DateTime.UtcNow;
        if(original is not null)
        {
            var allocations=new CustomerAllocationStore(db,company,actor);
            if(await allocations.ReservedAsync(original.Id,date,ct)>0)
                return Invalid("This cheque has funds reserved or already used for a refund.");
            var release=await allocations.PreviewReleaseAsync(original.Id,date,ct);
            if(release.Active.Length>0 && !canReleaseAllocations)
                return new(CompanyOutcome.Forbidden,"Allocation reversal permission is required to return this cheque.");
            if(release.Active.Length>0 && command.AllocationConfirmation!=release.Preview.Confirmation)
                return Invalid("The affected allocations changed. Review the release preview again.");
            var invoices=release.Active.Select(x=>x.InvoiceId).ToArray();
            if(await allocations.Events.AnyAsync(x=>x.EffectiveDate>date &&
                (x.RecognitionId==original.Id || invoices.Contains(x.InvoiceId)),ct))
                return Invalid("Later allocation activity exists. Use a return date on or after that activity.");
            if(await allocations.Events.AnyAsync(x=>x.OperationId==command.OperationId,ct))
                return Invalid("This operation ID is already in use by an allocation.");
            for(var index=0;index<release.Active.Length;index++)
                allocations.StageReversal(release.Active[index],command.OperationId,index+1,year.Id,date,
                    release.Amounts[index],"ChequeReturn",release.Preview.Confirmation!,reason,now);
            await db.SaveChangesAsync(ct);
        }
        db.Add(new ChequeEvent {Id=command.OperationId,CompanyId=company,PaymentId=payment.Id,FinancialYearId=year.Id,
            Step=returned?2:1,Kind=command.Kind,EffectiveDate=date,BankReference=reference,Reason=reason,ActorId=actor,PostedUtc=now});
        await db.SaveChangesAsync(ct);
        if(financial && await ledger.StageAsync(new CustomerLedgerEntry {CompanyId=company,CustomerId=receipt.CustomerId,
            FinancialYearId=year.Id,Source=returned?"ChequeReturn":"ChequeClearance",DocumentId=command.OperationId,
            OriginalId=original?.Id,EffectiveDate=date,ActorId=actor,PostedUtc=now,Reference=receipt.Number,
            CreditMinor=returned?0:payment.AmountMinor,DebitMinor=returned?payment.AmountMinor:0},ct) is null)
            throw new InvalidOperationException("A conflicting cheque ledger entry exists.");
        db.Add(new AuditEvent {CompanyId=company,ActorUserId=actor,ActorKind="User",Action="CustomerCheque"+command.Kind,
            RecordType="ChequeEvent",RecordId=command.OperationId.ToString(),
            ChangesJson=JsonSerializer.Serialize(new {PaymentId=payment.Id,ReceiptId=receipt.DraftId})});
        await db.SaveChangesAsync(ct);
        return new(CompanyOutcome.Success,$"Success — Cheque {command.Kind.ToLowerInvariant()}.");
    }

    private static bool Plain(string value,int max)=>value.Length<=max && !value.Any(char.IsControl);
    private static CustomerLedgerResult Invalid(string message)=>new(CompanyOutcome.InvalidInput,message);
}
