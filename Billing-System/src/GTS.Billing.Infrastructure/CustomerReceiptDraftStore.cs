using System.Text.Json;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

internal static class CustomerReceiptDraftStore
{
    private sealed record Payment(string Mode,long AmountMinor,DateOnly EffectiveDate,string Reference,
        string Account,string ChequeNumber,DateOnly? ChequeDate,string Notes);

    internal static async Task<CustomerLedgerResult> ExecuteAsync(BillingDbContext db,Guid company,Guid actor,
        Customer customer,FinancialYear year,CustomerLedgerRequest request,bool canCreate,bool canEdit,bool canViewPosted,CancellationToken ct)
    {
        var drafts=db.Set<CustomerReceiptDraft>().Where(x=>x.CompanyId==company &&
            x.CustomerId==customer.Id && x.FinancialYearId==year.Id);
        if(request.Action==CustomerLedgerAction.ReceiptDrafts)
        {
            var issued=db.Set<CustomerReceipt>().Where(x=>x.CompanyId==company);
            var rows=await drafts.Where(x=>canViewPosted || !issued.Any(r=>r.DraftId==x.Id))
                .OrderByDescending(x=>x.UpdatedUtc).ThenBy(x=>x.Id).Take(100)
                .Select(x=>new {x.Id,x.Version,x.Date,x.Reference,x.TotalMinor,
                    Number=issued.Where(r=>r.DraftId==x.Id).Select(r=>r.Number).SingleOrDefault()}).ToArrayAsync(ct);
            return new(CompanyOutcome.Success,ReceiptDrafts:rows.Select(x=>
                new ReceiptDraftRow(x.Id,x.Version,x.Date,x.Reference,x.TotalMinor/100m,x.Number)).ToArray());
        }
        if(request.Receipt is not {Id:var id} input || id==Guid.Empty)
            return Invalid("Select or create a receipt draft.");
        var draft=await drafts.SingleOrDefaultAsync(x=>x.Id==id,ct);
        var posted=draft is null?null:await db.Set<CustomerReceipt>().SingleOrDefaultAsync(x=>x.DraftId==id && x.CompanyId==company,ct);
        if(posted is not null)
        {
            if(request.Action!=CustomerLedgerAction.GetReceiptDraft)
                return Invalid("Posted receipts cannot be edited.");
            if(!canViewPosted) return new(CompanyOutcome.Forbidden,"You do not have permission to view posted receipts.");
            return await CustomerReceiptPosting.DescribeAsync(db,posted,ct);
        }
        if(request.Action==CustomerLedgerAction.GetReceiptDraft)
            return draft is null?new(CompanyOutcome.NotFound,"This receipt draft is unavailable."):
                new(CompanyOutcome.Success,Receipt:Read(draft));

        var creating=draft is null;
        if(creating?!canCreate:!canEdit)
            return new(CompanyOutcome.Forbidden,"You do not have permission to save this receipt draft.");
        if(creating && input.Version!=0 || draft is not null && draft.Version!=input.Version)
            return new(CompanyOutcome.Conflict,"The receipt draft changed. Reopen it before saving.");
        if(creating && await db.Set<CustomerReceiptDraft>().AnyAsync(x=>x.Id==id,ct))
            return new(CompanyOutcome.Conflict,"The draft identity is already in use.");
        if(year.Status!="Open" || input.Date<year.Start || input.Date>year.End)
            return Invalid("Choose an open financial year containing the receipt date.");
        if(!Plain(input.Reference,120) || !Plain(input.Notes,500) || input.Payments.Count is <1 or >50)
            return Invalid("Enter 1–50 payments and keep the receipt reference and notes within their limits.");

        var payments=new List<Payment>(input.Payments.Count);
        var settings=await SettingsStore.ReadCompanyAsync(db,company,ct);
        long total=0;
        foreach(var line in input.Payments)
        {
            var row=payments.Count+1;
            if(ValidatePayment(line,row) is { } error) return Invalid(error);
            if(!settings.Get(SettingsRegistry.ReceiptModes[line.Mode]))
                return Invalid($"Payment {row}: this mode is disabled in company receipt settings.");
            var minor=CustomerLedgerPosting.ToMinor(line.Amount);
            total=checked(total+minor);
            payments.Add(new(line.Mode,minor,line.EffectiveDate,line.Reference.Trim(),line.Account.Trim(),
                line.ChequeNumber.Trim(),line.ChequeDate,line.Notes.Trim()));
        }
        var now=DateTime.UtcNow;
        draft??=new CustomerReceiptDraft {Id=id,Version=1,CompanyId=company,CustomerId=customer.Id,FinancialYearId=year.Id,
            CreatedBy=actor,CreatedUtc=now};
        draft.Date=input.Date;
        draft.Reference=input.Reference.Trim();
        draft.Notes=input.Notes.Trim();
        draft.TotalMinor=total;
        draft.PaymentsJson=JsonSerializer.Serialize(payments);
        draft.UpdatedBy=actor;
        draft.UpdatedUtc=now;
        if(creating) db.Add(draft);
        db.Add(new AuditEvent {CompanyId=company,ActorUserId=actor,ActorKind="User",
            Action=creating?"CustomerReceiptDraftCreated":"CustomerReceiptDraftUpdated",
            RecordType="CustomerReceiptDraft",RecordId=id.ToString(),ChangesJson="{}"});
        await db.SaveChangesAsync(ct);
        return new(CompanyOutcome.Success,"Success — Receipt draft saved.",Receipt:Read(draft));
    }

    private static bool Plain(string text,int maximum)=>text.Length<=maximum && !text.Any(char.IsControl);
    private static CustomerLedgerResult Invalid(string message)=>new(CompanyOutcome.InvalidInput,message);

    internal static string? ValidatePayment(ReceiptDraftPayment line,int row)
    {
        if(line.Mode is not ("Cash" or "Bank Transfer" or "UPI" or "Cheque" or "Card"))
            return $"Payment {row}: select a supported payment mode.";
        if(line.Amount is <=0 or >999999999999m || decimal.Round(line.Amount,2)!=line.Amount)
            return $"Payment {row}: enter a positive amount to the paise.";
        if(line.EffectiveDate==DateOnly.MinValue || !Plain(line.Reference,120) || !Plain(line.Account,120) ||
            !Plain(line.ChequeNumber,40) || !Plain(line.Notes,500))
            return $"Payment {row}: review its effective date and field lengths.";
        if(line.Mode is "Bank Transfer" or "UPI" or "Card" &&
            (!line.Reference.Any(char.IsLetterOrDigit) || !line.Account.Any(char.IsLetterOrDigit)))
            return $"Payment {row}: enter the transaction reference and account label.";
        if(line.Mode=="Cheque" && (!line.Account.Any(char.IsLetterOrDigit) ||
            !line.ChequeNumber.Any(char.IsLetterOrDigit) || line.ChequeDate is null))
            return $"Payment {row}: enter the bank, cheque number, and cheque date.";
        if(line.Mode!="Cheque" && (!string.IsNullOrWhiteSpace(line.ChequeNumber) || line.ChequeDate.HasValue))
            return $"Payment {row}: clear the cheque details or select Cheque.";
        return null;
    }

    internal static ReceiptDraftInput Read(CustomerReceiptDraft draft)
    {
        var payments=JsonSerializer.Deserialize<Payment[]>(draft.PaymentsJson) ??
            throw new InvalidOperationException("Receipt draft payment data is invalid.");
        return new(draft.Id,draft.Version,draft.Date,draft.Reference,draft.Notes,payments.Select(x=>
            new ReceiptDraftPayment(x.Mode,x.AmountMinor/100m,x.EffectiveDate,x.Reference,x.Account,x.ChequeNumber,
                x.ChequeDate,x.Notes)).ToArray());
    }
}
