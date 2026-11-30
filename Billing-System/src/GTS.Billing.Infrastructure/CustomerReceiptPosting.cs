using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

internal static class CustomerReceiptPosting
{
    internal static async Task<CustomerLedgerResult> PostAsync(BillingDbContext db,Company company,Guid actor,
        CustomerReceiptDraft draft,FinancialYear year,long version,CancellationToken ct)
    {
        var posted=await db.Set<CustomerReceipt>().SingleOrDefaultAsync(x=>x.CompanyId==company.Id && x.DraftId==draft.Id,ct);
        if(posted is not null)
            return posted.DraftVersion==version?await DescribeAsync(db,posted,ct):
                new(CompanyOutcome.Conflict,"This receipt was posted from a different draft version.");
        if(draft.Version!=version)
            return new(CompanyOutcome.Conflict,"The receipt draft changed. Reopen it before posting.");
        if(!await db.Set<Customer>().AnyAsync(x=>x.CompanyId==company.Id && x.Id==draft.CustomerId && x.Status=="Active",ct))
            return Invalid("The receipt customer must be active when a new receipt is posted.");
        var today=DateOnly.FromDateTime(DateTime.Today);
        if(year.Status!="Open" || draft.Date<year.Start || draft.Date>year.End || draft.Date>today)
            return Invalid("The receipt date must be within the selected open financial year and on or before today.");
        var lines=CustomerReceiptDraftStore.Read(draft).Payments;
        if(lines.Count is <1 or >50) return Invalid("A receipt requires one or more valid payment lines.");
        var settings=await SettingsStore.ReadCompanyAsync(db,company.Id,ct);
        if(lines.Any(x=>!SettingsRegistry.ReceiptModes.TryGetValue(x.Mode,out var key) || !settings.Get(key)))
            return Invalid("A payment mode is disabled in company receipt settings.");

        var series=await db.Set<DocumentNumberingSeries>().Where(x=>x.CompanyId==company.Id &&
            x.FinancialYearId==year.Id && x.DocumentType==DocumentTypes.CustomerReceipt && x.IsActive && x.IsDefault &&
            db.Set<GstRegistration>().Any(r=>r.CompanyId==company.Id && r.Id==x.GstRegistrationId && r.IsActive))
            .Take(2).ToArrayAsync(ct);
        if(series.Length!=1)
            return Invalid("Configure exactly one active default Customer Receipt series for this company and financial year.");
        var selected=series[0];
        var format=DocumentNumberFormat.Create(new(Code:selected.Code,Prefix:selected.Prefix,Suffix:selected.Suffix,
            Separator:selected.Separator,Padding:selected.Padding),company.Code,year.Code);
        var counter=await db.Set<NumberCounter>().SingleOrDefaultAsync(x=>x.CompanyId==company.Id && x.SeriesId==selected.Id &&
            x.FinancialYearId==year.Id,ct);
        var sequence=counter?.NextNumber??selected.StartingNumber;
        if(format is null || sequence<1 || sequence>format.Maximum)
            return Invalid("The receipt numbering series cannot issue another number.");
        var number=format.Render(sequence);
        if(await db.Set<CustomerReceipt>().AnyAsync(x=>x.CompanyId==company.Id &&
            x.FinancialYearId==year.Id && x.Number==number,ct))
            return Invalid("This receipt number already exists for the company and year. Review the default series.");
        var payments=new List<CustomerReceiptPayment>(lines.Count);
        var ledger=new CustomerLedgerPosting(db,company.Id,actor);
        var opening=await ledger.ActiveOpenings.Where(x=>x.CustomerId==draft.CustomerId)
            .Select(x=>(DateOnly?)x.EffectiveDate).MaxAsync(ct);
        foreach(var line in lines)
        {
            if(CustomerReceiptDraftStore.ValidatePayment(line,payments.Count+1) is { } error) return Invalid(error);
            if(line.EffectiveDate<draft.Date || line.EffectiveDate>year.End ||
                line.Mode=="Cheque" && (line.ChequeDate is not DateOnly chequeDate || line.EffectiveDate<chequeDate))
                return Invalid($"Payment {payments.Count+1}: use an effective date within the receipt year, on or after the receipt and any cheque date.");
            if(line.Mode!="Cheque" && opening is DateOnly boundary && line.EffectiveDate<boundary)
                return Invalid("A payment effective date precedes the customer's posted opening cutoff.");
            var key=DuplicateKey(line);
            if(key is not null)
            {
                if(payments.Any(x=>x.DuplicateKey==key)) return Invalid($"Payment {payments.Count+1}: this instrument is repeated in the draft.");
                var match=await (from p in db.Set<CustomerReceiptPayment>()
                    join r in db.Set<CustomerReceipt>() on new {p.CompanyId,Id=p.ReceiptId} equals new {r.CompanyId,Id=r.DraftId}
                    where p.CompanyId==company.Id && p.DuplicateKey==key select r.Number).SingleOrDefaultAsync(ct);
                if(match is not null) return Invalid($"Payment {payments.Count+1}: a matching instrument is already recorded on receipt {match}.");
            }
            payments.Add(new()
            {
                CompanyId=company.Id,ReceiptId=draft.Id,Line=payments.Count+1,Mode=line.Mode,
                AmountMinor=CustomerLedgerPosting.ToMinor(line.Amount),EffectiveDate=line.EffectiveDate,
                Reference=line.Reference,Account=line.Account,ChequeNumber=line.ChequeNumber,ChequeDate=line.ChequeDate,
                Notes=line.Notes,RecognitionPolicy=line.Mode=="Cheque"?"AfterClearance":"EffectiveDate",DuplicateKey=key
            });
        }
        if(payments.Sum(x=>x.AmountMinor)!=draft.TotalMinor) return Invalid("The payment amounts do not match the saved draft total.");
        var now=DateTime.UtcNow;
        var issued=new DocumentNumberLedger {CompanyId=company.Id,SeriesId=selected.Id,FinancialYearId=year.Id,
            GstRegistrationId=selected.GstRegistrationId,Sequence=sequence,CompleteNumber=number,RecordedUtc=now};
        if(counter is null) db.Add(new NumberCounter {CompanyId=company.Id,SeriesId=selected.Id,FinancialYearId=year.Id,NextNumber=sequence+1});
        else counter.NextNumber=sequence+1;
        db.Add(issued);
        await db.SaveChangesAsync(ct);
        var receipt=new CustomerReceipt {DraftId=draft.Id,CompanyId=company.Id,CustomerId=draft.CustomerId,
            FinancialYearId=year.Id,NumberLedgerId=issued.Id,OperationId=draft.Id,DraftVersion=draft.Version,Date=draft.Date,
            Number=number,TotalMinor=draft.TotalMinor,Reference=draft.Reference,Notes=draft.Notes,PostedBy=actor,PostedUtc=now};
        db.Add(receipt);
        await db.SaveChangesAsync(ct);
        db.Add(await ReceiptHistoryStore.CaptureIdentityAsync(db,company,receipt,selected.GstRegistrationId,ct));
        db.AddRange(payments);
        await db.SaveChangesAsync(ct);
        foreach(var payment in payments.Where(x=>x.RecognitionPolicy=="EffectiveDate"))
        {
            if(await ledger.StageAsync(new CustomerLedgerEntry {CompanyId=company.Id,CustomerId=draft.CustomerId,
                FinancialYearId=year.Id,Source="ReceiptPayment",DocumentId=payment.Id,EffectiveDate=payment.EffectiveDate,
                PostedUtc=now,ActorId=actor,CreditMinor=payment.AmountMinor,Reference=number},ct) is null)
                throw new InvalidOperationException("A conflicting receipt recognition already exists.");
        }
        db.Add(new AuditEvent {CompanyId=company.Id,ActorUserId=actor,ActorKind="User",Action="CustomerReceiptPosted",
            RecordType="CustomerReceipt",RecordId=draft.Id.ToString(),
            ChangesJson=JsonSerializer.Serialize(new {receipt.OperationId,receipt.NumberLedgerId})});
        await db.SaveChangesAsync(ct);
        return new(CompanyOutcome.Success,"Success — Receipt posted.",PostedReceipt:Summary(receipt,payments,today));
    }

    internal static async Task<CustomerLedgerResult> DescribeAsync(BillingDbContext db,CustomerReceipt receipt,CancellationToken ct)
    {
        var payments=await db.Set<CustomerReceiptPayment>().AsNoTracking()
            .Where(x=>x.CompanyId==receipt.CompanyId && x.ReceiptId==receipt.DraftId).OrderBy(x=>x.Line).ToArrayAsync(ct);
        var today=DateOnly.FromDateTime(DateTime.Today);
        var summary=(await new ReceiptHistoryStore(db,receipt.CompanyId).SummariesAsync([receipt],today,ct))[receipt.DraftId];
        return new(CompanyOutcome.Success,PostedReceipt:summary.Amounts,
            Receipt:new(receipt.DraftId,receipt.DraftVersion,receipt.Date,receipt.Reference,receipt.Notes,
                payments.Select(x=>new ReceiptDraftPayment(x.Mode,x.AmountMinor/100m,x.EffectiveDate,x.Reference,x.Account,
                    x.ChequeNumber,x.ChequeDate,x.Notes)).ToArray()));
    }

    internal static PostedReceipt Summary(CustomerReceipt receipt,IReadOnlyList<CustomerReceiptPayment> payments,DateOnly today,
        IReadOnlyList<ChequeEvent>? events=null)
    {
        var states=(events??[]).GroupBy(x=>x.PaymentId).ToDictionary(x=>x.Key,x=>x.MaxBy(y=>y.Step)!.Kind);
        long recognized=0,pending=0,scheduled=0,failed=0,returned=0;
        foreach(var payment in payments)
        {
            if(payment.RecognitionPolicy=="EffectiveDate")
            {
                if(payment.EffectiveDate<=today) recognized+=payment.AmountMinor;
                else scheduled+=payment.AmountMinor;
                continue;
            }
            switch(states.GetValueOrDefault(payment.Id))
            {
                case "Cleared": recognized+=payment.AmountMinor; break;
                case "Returned": returned+=payment.AmountMinor; break;
                case "Bounced" or "Cancelled": failed+=payment.AmountMinor; break;
                default: pending+=payment.AmountMinor; break;
            }
        }
        return new(receipt.Number,receipt.TotalMinor/100m,recognized/100m,pending/100m,scheduled/100m,failed/100m,returned/100m,
            Unallocated:recognized/100m,ReversibleNonCheque:payments.Where(p=>p.RecognitionPolicy=="EffectiveDate" &&
                p.EffectiveDate<=today).Sum(p=>p.AmountMinor)/100m);
    }

    private static string? DuplicateKey(ReceiptDraftPayment line)
    {
        if(line.Mode=="Cash") return null;
        static string Normalize(string value)=>string.Concat(value.Normalize(NormalizationForm.FormKC)
            .Where(char.IsLetterOrDigit)).ToUpperInvariant();
        var instrument=line.Mode=="Cheque"?line.ChequeNumber:line.Reference;
        var key=JsonSerializer.Serialize(new[]{line.Mode,Normalize(line.Account),Normalize(instrument)});
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }

    private static CustomerLedgerResult Invalid(string message)=>new(CompanyOutcome.InvalidInput,message);
}
