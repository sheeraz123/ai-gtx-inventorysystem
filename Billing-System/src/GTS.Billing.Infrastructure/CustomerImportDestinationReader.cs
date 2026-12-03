using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

/// <summary>Company-scoped read projection. It does not read or change CompanySelection.</summary>
public sealed class CustomerImportDestinationReader(DevelopmentDatabase database) : IImportDestinationReader
{
    public async Task<ImportDestinationRead> ReadAsync(Guid companyId,IReadOnlyCollection<ImportMappingKey> keys,
        AuthenticatedIdentity actor,CancellationToken ct)
    {
        if(companyId==Guid.Empty || keys.Any(k=>k.CompanyId!=companyId)) return new(CustomerOutcome.InvalidInput);
        await using var db=database.OpenExistingReadOnly();
        await db.Database.OpenConnectionAsync(ct);
        await using var transaction=((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred:true);
        await using var enlisted=await db.Database.UseTransactionAsync(transaction,ct);
        return await ReadInTransactionAsync(db,database.ExpectedInstallationId(),companyId,keys,actor,ct);
    }

    internal static async Task<ImportDestinationRead> ReadInTransactionAsync(BillingDbContext db,Guid installation,
        Guid companyId,IReadOnlyCollection<ImportMappingKey> keys,AuthenticatedIdentity actor,CancellationToken ct)
    {
        var verified=await ScopedAccess.VerifyAsync(db,installation,actor,ct);
        if(verified!=CompanyOutcome.Success)
            return new(verified==CompanyOutcome.SessionRequired?CustomerOutcome.SessionRequired:CustomerOutcome.Unavailable);

        var admin=await ScopedAccess.IsSuperAdminAsync(db,actor.UserId,ct);
        var grants=admin?null:await ScopedAccess.ResolveAsync(db,actor.UserId,companyId,ct);
        bool Can(string capability)=>admin || grants!.Contains(capability);
        if(!Can("Customer.View")) return new(CustomerOutcome.Forbidden);
        var company=await db.Set<Company>().AsNoTracking().Where(x=>x.Id==companyId && x.IsActive)
            .Select(x=>new CustomerCompanyContext(x.Id,x.Code,x.LegalName)).SingleOrDefaultAsync(ct);
        if(company is null) return new(CustomerOutcome.NoCompany);
        if(!await CustomerImportSchema.IsReadyAsync(db,ct))
            return new(CustomerOutcome.Unavailable,MappingState:ImportMappingState.SchemaUnavailable);
        if(!Can("CustomerImport.View")) return new(CustomerOutcome.Forbidden);

        var observed=DateTime.UtcNow;
        var customers=await db.Set<Customer>().AsNoTracking().Where(x=>x.CompanyId==companyId)
            .Select(x=>new {x.Id,x.Version,x.Code,x.LegalName,x.Status,x.RegistrationType,x.Gstin,x.Pan,x.Mobile,x.GstStateCode})
            .ToArrayAsync(ct);
        var addresses=(await db.Set<CustomerAddress>().AsNoTracking().Where(x=>x.CompanyId==companyId)
            .Select(x=>new {x.CustomerId,Address=new CustomerAddressDraft
            {
                Id=x.Id,Version=x.Version,Label=x.Label,AddressType=x.AddressType,RecipientName=x.RecipientName,
                Line1=x.Line1,Line2=x.Line2,City=x.City,StateCode=x.StateCode,StateName=x.StateName,
                PostalCode=x.PostalCode,Country=x.Country,IsActive=x.IsActive,IsDefaultBilling=x.IsDefaultBilling,
                IsDefaultShipping=x.IsDefaultShipping
            }}).ToArrayAsync(ct)).ToLookup(x=>x.CustomerId,x=>x.Address);
        var contacts=(await db.Set<CustomerContact>().AsNoTracking().Where(x=>x.CompanyId==companyId)
            .Select(x=>new {x.CustomerId,Contact=new CustomerContactDraft
            {
                Id=x.Id,Version=x.Version,Name=x.Name,Mobile=x.Mobile,AlternatePhone=x.AlternatePhone,
                IsActive=x.IsActive,IsPrimary=x.IsPrimary
            }}).ToArrayAsync(ct)).ToLookup(x=>x.CustomerId,x=>x.Contact);
        var projected=new List<ImportDestinationCustomer>(customers.Length);
        foreach(var customer in customers)
        {
            ct.ThrowIfCancellationRequested();
            projected.Add(new(customer.Id,customer.Version,customer.Code,customer.LegalName,customer.Status,
                customer.RegistrationType,customer.Gstin,customer.Pan,customer.Mobile,customer.GstStateCode,
                addresses[customer.Id].ToArray(),contacts[customer.Id].ToArray()));
        }
        IReadOnlyDictionary<ImportMappingKey,ImportMappingLookup> mappings;
        IReadOnlySet<Guid> mappedCustomers;
        try { (mappings,mappedCustomers)=await ReadMappings(db,companyId,keys,ct); }
        catch(SqliteException error) when(error.SqliteErrorCode==1)
        { return new(CustomerOutcome.Unavailable,MappingState:ImportMappingState.SchemaUnavailable); }
        catch(SqliteException)
        { return new(CustomerOutcome.Unavailable,MappingState:ImportMappingState.Unavailable); }
        return new(CustomerOutcome.Success,new(company,observed,
            Can("Customer.Create") && Can("CustomerImport.Insert"),
            Can("Customer.Edit") && Can("CustomerImport.Update"),Can("Customer.View"),
            Can("CustomerImport.Resolve"),projected,mappings,mappedCustomers));
    }

    private static async Task<(IReadOnlyDictionary<ImportMappingKey,ImportMappingLookup> Mappings,IReadOnlySet<Guid> MappedCustomers)> ReadMappings(
        BillingDbContext db,Guid company,IReadOnlyCollection<ImportMappingKey> keys,CancellationToken ct)
    {
        var results=keys.Distinct().ToDictionary(k=>k,_=>new ImportMappingLookup(ImportMappingState.NoMapping));
        var mappings=db.Set<LegacyCustomerIdentityMap>().AsNoTracking().Where(m=>m.CompanyId==company);
        var accepted=(await (from baseline in db.Set<LegacyCustomerFieldBaseline>().AsNoTracking()
            join map in mappings on new {baseline.CompanyId,Id=baseline.MappingId,baseline.BatchId,baseline.OutcomeId}
                equals new {map.CompanyId,map.Id,map.BatchId,map.OutcomeId}
            select baseline).ToArrayAsync(ct)).ToLookup(b=>b.MappingId);
        var records=await (from map in mappings
            join outcome in db.Set<CustomerImportOutcome>().AsNoTracking()
                on new {map.CompanyId,map.BatchId,Id=map.OutcomeId} equals new {outcome.CompanyId,outcome.BatchId,outcome.Id}
                into outcomes
            from outcome in outcomes.DefaultIfEmpty()
            join batch in db.Set<CustomerImportBatch>().AsNoTracking()
                on new {map.CompanyId,Id=map.BatchId} equals new {batch.CompanyId,batch.Id} into batches
            from batch in batches.DefaultIfEmpty()
            select new {Map=map,Outcome=outcome,Batch=batch}).ToArrayAsync(ct);
        foreach(var record in records)
        {
            ct.ThrowIfCancellationRequested();
            var m=record.Map;
            var key=new ImportMappingKey(company,new(m.SourceSystem,m.LegacyCompanyCode,m.LegacyCustomerCode));
            if(!results.ContainsKey(key)) continue;
            var fields=new Dictionary<string,ImportAcceptedField>(StringComparer.Ordinal);
            var valid=results[key].State==ImportMappingState.NoMapping && m.Status=="Accepted" &&
                m.Version>=1 && m.LastAcceptedYear is >=1000 and <=9998 &&
                record.Batch is {Status:"Completed",CompletedUtc:{ } completed} && completed<=m.AcceptedUtc &&
                record.Outcome is {Outcome:"Inserted" or "Updated" or "Unchanged"} o && o.CustomerId==m.CustomerId &&
                o.SourceSystem==m.SourceSystem && o.LegacyCompanyCode==m.LegacyCompanyCode &&
                o.LegacyCustomerCode==m.LegacyCustomerCode && o.SourceYear==m.LastAcceptedYear &&
                o.NormalizedSourceFingerprint==m.LastAcceptedFingerprint;
            foreach(var f in accepted[m.Id])
            {
                var fieldKey=CustomerImportFieldEvidence.Key(f.FieldKey,f.AddressId??f.ContactId);
                valid&=f.CustomerId==m.CustomerId && f.SourceYear==m.LastAcceptedYear &&
                    f.RuleVersion==CustomerImportFieldEvidence.RuleVersion &&
                    fields.TryAdd(fieldKey,new(f.FieldKey,f.RuleVersion,f.AddressId,f.ContactId,
                        f.SourceValueFingerprint,f.DestinationValueFingerprint));
            }
            results[key]=valid && fields.ContainsKey("Legal name")?new(ImportMappingState.Found,
                new(key,m.CustomerId,new(m.LastAcceptedYear),m.LastAcceptedFingerprint,m.Version,
                    m.BatchId,m.OutcomeId,m.AcceptedUtc,fields)):new(ImportMappingState.Inconsistent);
        }
        return (results,records.Select(r=>r.Map.CustomerId).ToHashSet());
    }
}
