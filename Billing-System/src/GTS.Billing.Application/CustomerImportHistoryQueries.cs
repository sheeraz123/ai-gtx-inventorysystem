namespace GTS.Billing.Application;

public sealed record CustomerImportHistoryRequest(Guid CompanyId,Guid? BatchId=null,Guid? OperationId=null,
    string? Outcome=null,int Page=1,int PageSize=50);
public sealed record CustomerImportBatchHistory(Guid Id,Guid OperationId,string SourceSystem,string? FileName,string? Worksheet,
    string FileFingerprint,string PreviewFingerprint,string Status,Guid ActorId,DateTime CreatedUtc,DateTime? CompletedUtc,
    int SourceRows,int SourceIdentities,int InvalidIdentityRows,int Inserted,int Updated,int Unchanged,
    int Skipped,int Invalid,int Blocked,int Rejected,int Failed,string? FailureCode);
public sealed record CustomerImportOutcomeHistory(Guid Id,Guid BatchId,string? LegacyCompanyCode,string? LegacyCustomerCode,
    int? SourceYear,string SourceRowsJson,Guid? CustomerId,string ProposedAction,string Outcome,string ChangedFieldsJson,
    string? ResolutionCategory,string EvidenceFingerprint);
public sealed record CustomerImportHistoryResult(CustomerImportExecutionStatus Status,IReadOnlyList<CustomerImportBatchHistory> Batches,
    IReadOnlyList<CustomerImportOutcomeHistory> Outcomes,int Total,int Page,int PageSize);
public sealed record CustomerImportValidationExportRequest(Guid CompanyId,Guid BatchId,IReadOnlyList<Guid> OutcomeIds);
public sealed record CustomerImportValidationReport(CustomerImportExecutionStatus Status,IReadOnlyList<string> CsvLines);
public interface ICustomerImportHistoryReader
{
    Task<CustomerImportHistoryResult> ReadAsync(CustomerImportHistoryRequest request,AuthenticatedIdentity actor,CancellationToken ct);
    Task<CustomerImportValidationReport> ExportAsync(CustomerImportValidationExportRequest request,AuthenticatedIdentity actor,CancellationToken ct);
}
public sealed class CustomerImportHistoryService(AuthenticationService authentication,IApplicationOperationCoordinator operations,
    ICustomerImportHistoryReader reader)
{
    public async Task<CustomerImportHistoryResult> ReadAsync(CustomerImportHistoryRequest request,CancellationToken ct=default)
    {
        CustomerImportHistoryResult Rejected(CustomerImportExecutionStatus status)=>new(status,[],[],0,request.Page,request.PageSize);
        if(request.CompanyId==Guid.Empty || request.Page is <1 or >1_000_000 || request.PageSize is <1 or >100 ||
            request.Outcome is not (null or "Inserted" or "Updated" or "Unchanged" or "Skipped" or "Invalid" or "Blocked" or "Rejected" or "Failed") ||
            request.Outcome is not null && request.BatchId is null)
            return Rejected(CustomerImportExecutionStatus.InvalidInput);
        return await Run(actor=>reader.ReadAsync(request,actor.Identity,actor.Token),Rejected,ct);
    }

    public async Task<CustomerImportValidationReport> ExportAsync(CustomerImportValidationExportRequest request,CancellationToken ct=default)
    {
        CustomerImportValidationReport Rejected(CustomerImportExecutionStatus status)=>new(status,[]);
        if(request.CompanyId==Guid.Empty || request.BatchId==Guid.Empty ||
            request.OutcomeIds.Count is <1 or >1000 || request.OutcomeIds.Distinct().Count()!=request.OutcomeIds.Count)
            return Rejected(CustomerImportExecutionStatus.InvalidInput);
        return await Run(actor=>reader.ExportAsync(request,actor.Identity,actor.Token),Rejected,ct);
    }

    private async Task<T> Run<T>(Func<(AuthenticatedIdentity Identity,CancellationToken Token),Task<T>> read,
        Func<CustomerImportExecutionStatus,T> rejected,CancellationToken ct)
    {
        var result=rejected(CustomerImportExecutionStatus.Failed);
        try
        {
            await operations.RunAsync(async token=>
            {
                result=await authentication.RunAuthenticatedAsync(actor=>read((actor,token)),token);
            },ct);
        }
        catch(UnauthorizedAccessException){return rejected(CustomerImportExecutionStatus.SessionRequired);}
        catch(Exception ex) when(ex is System.Data.Common.DbException or IOException or InvalidOperationException)
        {return rejected(CustomerImportExecutionStatus.Failed);}
        return result;
    }
}
