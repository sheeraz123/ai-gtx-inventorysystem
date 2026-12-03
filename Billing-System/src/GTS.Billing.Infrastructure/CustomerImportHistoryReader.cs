using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GTS.Billing.Infrastructure;

public sealed class CustomerImportHistoryReader(DevelopmentDatabase database,ILogger<CustomerImportHistoryReader>? logger=null) : ICustomerImportHistoryReader
{
    public Task<CustomerImportHistoryResult> ReadAsync(CustomerImportHistoryRequest request,AuthenticatedIdentity actor,CancellationToken ct)
    {
        CustomerImportHistoryResult Reject(CustomerImportExecutionStatus status)=>new(status,[],[],0,request.Page,request.PageSize);
        if(request.CompanyId==Guid.Empty || request.Page is <1 or >1_000_000 || request.PageSize is <1 or >100)
            return Task.FromResult(Reject(CustomerImportExecutionStatus.InvalidInput));
        return ReadScope(request.CompanyId,actor,ct,false,Reject,async db=>
        {
            var batches=db.Set<CustomerImportBatch>().AsNoTracking().Where(b=>b.CompanyId==request.CompanyId &&
                (request.BatchId==null || b.Id==request.BatchId) && (request.OperationId==null || b.OperationId==request.OperationId));
            if(request.BatchId is null)
            {
                var count=await batches.CountAsync(ct);
                var page=count==0?[]:await ProjectBatches(batches.OrderByDescending(b=>b.CreatedUtc).ThenBy(b=>b.Id)
                    .Skip((request.Page-1)*request.PageSize).Take(request.PageSize)).ToArrayAsync(ct);
                return new(CustomerImportExecutionStatus.Completed,page,[],count,request.Page,request.PageSize);
            }
            var summary=await ProjectBatches(batches).SingleOrDefaultAsync(ct);
            if(summary is null) return Reject(CustomerImportExecutionStatus.Blocked);
            var rows=db.Set<CustomerImportOutcome>().AsNoTracking()
                .Where(r=>r.CompanyId==request.CompanyId && r.BatchId==request.BatchId &&
                    (request.Outcome==null || r.Outcome==request.Outcome));
            var total=await rows.CountAsync(ct);
            var items=total==0?[]:await rows.OrderBy(r=>r.LegacyCompanyCode).ThenBy(r=>r.LegacyCustomerCode).ThenBy(r=>r.Id)
                .Skip((request.Page-1)*request.PageSize).Take(request.PageSize)
                .Select(r=>new CustomerImportOutcomeHistory(r.Id,r.BatchId,r.LegacyCompanyCode,r.LegacyCustomerCode,
                    r.SourceYear,r.SourceRowsJson,r.CustomerId,r.ProposedAction,r.Outcome,r.ChangedFieldsJson,
                    r.ResolutionCategory,r.EvidenceFingerprint)).ToArrayAsync(ct);
            return new(CustomerImportExecutionStatus.Completed,[summary],items,total,request.Page,request.PageSize);
        });
    }

    private static IQueryable<CustomerImportBatchHistory> ProjectBatches(IQueryable<CustomerImportBatch> batches) =>
        batches.Select(b=>new CustomerImportBatchHistory(b.Id,b.OperationId,b.SourceSystem,b.SourceFileName,
                b.Worksheet,b.FileFingerprint,b.PreviewFingerprint,b.Status,b.ActorId,b.CreatedUtc,b.CompletedUtc,b.SourceRowCount,
                b.SourceIdentityCount,b.InvalidIdentityRowCount,b.Inserted,b.Updated,b.Unchanged,b.Skipped,b.Invalid,b.Blocked,b.Rejected,
                b.Failed,b.FailureCode));

    public Task<CustomerImportValidationReport> ExportAsync(CustomerImportValidationExportRequest request,
        AuthenticatedIdentity actor,CancellationToken ct)
    {
        CustomerImportValidationReport Reject(CustomerImportExecutionStatus status)=>new(status,[]);
        if(request.CompanyId==Guid.Empty || request.BatchId==Guid.Empty || request.OutcomeIds.Count is <1 or >1000 ||
            request.OutcomeIds.Distinct().Count()!=request.OutcomeIds.Count)
            return Task.FromResult(Reject(CustomerImportExecutionStatus.InvalidInput));
        return ReadScope(request.CompanyId,actor,ct,true,Reject,async db=>
        {
            var ids=request.OutcomeIds.ToArray();
            var rows=await db.Set<CustomerImportOutcome>().AsNoTracking().Where(r=>r.CompanyId==request.CompanyId &&
                r.BatchId==request.BatchId && ids.Contains(r.Id)).OrderBy(r=>r.LegacyCompanyCode)
                .ThenBy(r=>r.LegacyCustomerCode).ThenBy(r=>r.Id)
                .Select(r=>new {r.LegacyCompanyCode,r.LegacyCustomerCode,r.SourceYear,r.SourceRowsJson,
                    r.ProposedAction,r.Outcome,r.ResolutionCategory}).ToArrayAsync(ct);
            if(rows.Length!=ids.Length) return Reject(CustomerImportExecutionStatus.Blocked);
            var lines=new List<string>(rows.Length+1)
            {
                "Legacy company,Legacy customer,Source year,Source references,Proposed action,Actual outcome,Review category"
            };
            foreach(var row in rows)
            {
                ct.ThrowIfCancellationRequested();
                lines.Add(string.Join(",",new[]{row.LegacyCompanyCode,row.LegacyCustomerCode,
                    row.SourceYear?.ToString(System.Globalization.CultureInfo.InvariantCulture),row.SourceRowsJson,
                    row.ProposedAction,row.Outcome,row.ResolutionCategory}.Select(Csv)));
            }
            return new(CustomerImportExecutionStatus.Completed,lines);
        });
    }

    private async Task<T> ReadScope<T>(Guid company,AuthenticatedIdentity actor,CancellationToken ct,bool export,
        Func<CustomerImportExecutionStatus,T> rejected,Func<BillingDbContext,Task<T>> read)
    {
        try
        {
            await using var db=database.OpenExistingReadOnly();
            await db.Database.OpenConnectionAsync(ct);
            await using var transaction=((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred:true);
            await using var enlisted=await db.Database.UseTransactionAsync(transaction,ct);
            var permissions=await CustomerImportExecutor.Authorize(db,database.ExpectedInstallationId(),company,actor,ct);
            return permissions.History && (!export || permissions.Export)
                ?await read(db):rejected(CustomerImportExecutionStatus.Forbidden);
        }
        catch(CustomerImportExecutor.Stopped error){return rejected(error.Status);}
        catch(DatabaseStartupException)
        {
            logger?.LogWarning(new EventId(7401),"Customer Import history installation readiness check failed.");
            return rejected(CustomerImportExecutionStatus.SchemaUnavailable);
        }
        catch(SqliteException)
        {
            logger?.LogWarning(new EventId(7402),"Customer Import history SQLite operation failed.");
            return rejected(CustomerImportExecutionStatus.Failed);
        }
        catch(InvalidOperationException)
        {
            logger?.LogWarning(new EventId(7403),"Customer Import history query or transaction failed.");
            return rejected(CustomerImportExecutionStatus.Failed);
        }
    }

    private static string Csv(string? value)
    {
        var text=value??"";
        var trimmed=text.TrimStart();
        if(text.StartsWith('\t') || text.StartsWith('\r') || text.StartsWith('\n') ||
            (trimmed.Length>0 && trimmed[0] is '=' or '+' or '-' or '@'))
            text="'"+text;
        return "\"" + text.Replace("\"","\"\"") + "\"";
    }
}
