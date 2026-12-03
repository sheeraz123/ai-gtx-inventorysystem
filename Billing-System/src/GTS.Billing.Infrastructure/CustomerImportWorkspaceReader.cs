using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

public sealed class CustomerImportWorkspaceReader(DevelopmentDatabase database) : ICustomerImportWorkspaceReader
{
    public Task<IReadOnlyList<CustomerImportScope>> ScopesAsync(AuthenticatedIdentity actor,CancellationToken ct) =>
        ReadAsync<IReadOnlyList<CustomerImportScope>>(async db=>
        {
            if(await ScopedAccess.VerifyAsync(db,database.ExpectedInstallationId(),actor,ct)!=CompanyOutcome.Success)
                return [];
            var admin=await ScopedAccess.IsSuperAdminAsync(db,actor.UserId,ct);
            var companies=db.Set<Company>().AsNoTracking().Where(c=>c.IsActive);
            if(!admin) companies=companies.Where(c=>ScopedAccess.CompanyIds(db,actor.UserId).Contains(c.Id));
            var candidates=await companies.OrderBy(c=>c.LegalName).ThenBy(c=>c.Code)
                .Select(c=>new CustomerCompanyContext(c.Id,c.Code,c.LegalName)).ToArrayAsync(ct);
            var ready=await CustomerImportSchema.IsReadyAsync(db,ct);
            var scopes=new List<CustomerImportScope>();
            foreach(var company in candidates)
            {
                var grants=admin?null:await ScopedAccess.ResolveAsync(db,actor.UserId,company.CompanyId,ct);
                bool Can(string capability)=>admin || grants!.Contains(capability);
                if(!Can("Customer.View") || !Can("CustomerImport.View")) continue;
                scopes.Add(new(company,ready,Can("Customer.Create") && Can("CustomerImport.Insert"),
                    Can("Customer.Edit") && Can("CustomerImport.Update"),Can("CustomerImport.Resolve"),
                    Can("CustomerImport.ViewHistory"),Can("CustomerImport.ExportValidation")));
            }
            return scopes;
        },ct);

    public async Task<CustomerImportExecutionResult> LookupAsync(Guid company,Guid operation,AuthenticatedIdentity actor,CancellationToken ct)
    {
        if(company==Guid.Empty || operation==Guid.Empty) return new(CustomerImportExecutionStatus.InvalidInput);
        try
        {
            return await ReadAsync(async db=>
            {
                var access=await CustomerImportExecutor.Authorize(db,database.ExpectedInstallationId(),company,actor,ct);
                var batch=await db.Set<CustomerImportBatch>().AsNoTracking().SingleOrDefaultAsync(b=>
                    b.CompanyId==company && b.OperationId==operation && b.ActorId==actor.UserId,ct);
                return batch is null
                    ?new CustomerImportExecutionResult(CustomerImportExecutionStatus.CommitUnknown,Code:"NoCommittedResultVisible")
                    :await CustomerImportExecutor.ReadCommittedReceipt(db,batch,actor,access,null,ct);
            },ct);
        }
        catch(CustomerImportExecutor.Stopped error){return new(error.Status,Code:error.Code);}
    }

    private async Task<T> ReadAsync<T>(Func<BillingDbContext,Task<T>> read,CancellationToken ct)
    {
        await using var db=database.OpenExistingReadOnly();
        await db.Database.OpenConnectionAsync(ct);
        await using var tx=((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred:true);
        await using var enlisted=await db.Database.UseTransactionAsync(tx,ct);
        return await read(db);
    }
}
