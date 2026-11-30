using System.Text.Json;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

internal sealed class CustomerLedgerPosting(BillingDbContext db, Guid company, Guid actor)
{
    internal IQueryable<CustomerLedgerEntry> Entries => db.Set<CustomerLedgerEntry>().Where(x=>x.CompanyId==company);
    internal IQueryable<CustomerLedgerEntry> ActiveOpenings => Entries.Where(x=>x.Source=="Opening" &&
        !Entries.Any(reversal=>reversal.OriginalId==x.Id));

    internal Task<CustomerLedgerEntry?> FindOperationAsync(CustomerLedgerEntry entry,CancellationToken ct) =>
        Entries.SingleOrDefaultAsync(x=>x.Source==entry.Source && x.DocumentId==entry.DocumentId,ct);

    internal async Task<CustomerLedgerEntry?> StageAsync(CustomerLedgerEntry entry,CancellationToken ct)
    {
        if(db.Database.CurrentTransaction is null || entry.CompanyId!=company || entry.ActorId!=actor)
            throw new InvalidOperationException("Ledger posting requires the caller's company transaction.");
        var existing=await FindOperationAsync(entry,ct);
        if(existing is not null)
            return SameOperation(existing,entry)?existing:null;

        db.Add(entry);
        db.Add(new AuditEvent
        {
            CompanyId=company,ActorUserId=actor,ActorKind="User",Action="CustomerLedger"+entry.Source,
            RecordType="CustomerLedgerEntry",RecordId=entry.Id.ToString(),
            ChangesJson=JsonSerializer.Serialize(new {entry.DocumentId,entry.OriginalId,entry.FinancialYearId})
        });
        return entry;
    }

    internal CustomerLedgerEntry Reverse(CustomerLedgerEntry original,DateOnly date,string reason) => new()
    {
        CompanyId=company,CustomerId=original.CustomerId,FinancialYearId=original.FinancialYearId,
        Source=original.Source+"Reversal",DocumentId=original.DocumentId,OriginalId=original.Id,
        EffectiveDate=date,PostedUtc=DateTime.UtcNow,ActorId=actor,Reference=original.Reference,
        DebitMinor=original.CreditMinor,CreditMinor=original.DebitMinor,Notes=reason
    };

    internal static long ToMinor(decimal amount)
    {
        var minor=amount*100m;
        if(minor<0 || decimal.Truncate(minor)!=minor)
            throw new InvalidOperationException("Ledger amounts must be nonnegative and exact to the paise.");
        return checked((long)minor);
    }

    internal static bool SameOperation(CustomerLedgerEntry saved,CustomerLedgerEntry proposed) =>
        saved.CustomerId==proposed.CustomerId && saved.FinancialYearId==proposed.FinancialYearId &&
        saved.OriginalId==proposed.OriginalId && saved.EffectiveDate==proposed.EffectiveDate &&
        saved.CutoffDate==proposed.CutoffDate && saved.DebitMinor==proposed.DebitMinor &&
        saved.CreditMinor==proposed.CreditMinor && saved.Reference==proposed.Reference &&
        saved.Basis==proposed.Basis && saved.Notes==proposed.Notes;
}
