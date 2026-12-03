using System.Security.Cryptography;
using System.Text.Json;

namespace GTS.Billing.Application;

public sealed record CustomerImportExecutionCommand(Guid CompanyId,Guid OperationId,string SourceSystem,
    string SourceFileFingerprint,string Worksheet,IReadOnlyDictionary<LegacyCustomerField,string>? HeaderMapping,
    IReadOnlyList<LegacySourceResolution> SourceDecisions,IReadOnlyList<ImportDestinationDecision> DestinationDecisions,
    string ApprovedPreviewFingerprint,IReadOnlyList<LegacyCustomerIdentity> Selected,IReadOnlyList<LegacyCustomerIdentity> Skipped,
    IReadOnlyList<LegacySourceRowRef> SkippedInvalidRows,IReadOnlyList<CustomerImportSameYearReview> ReviewedSameYearChanges,
    string RuleVersion);
public sealed record CustomerImportSameYearReview(LegacyCustomerIdentity Identity,string ReasonCode);

public enum CustomerImportExecutionStatus { Completed, InvalidInput, Forbidden, SessionRequired, SchemaUnavailable,
    StalePreview, Blocked, OperationConflict, CancelledBeforeCommit, Failed, CommitUnknown }
public sealed record CustomerImportReceipt(Guid BatchId,Guid CompanyId,Guid OperationId,DateTime CompletedUtc,
    int Inserted,int Updated,int Unchanged,int Skipped,int Invalid,int Blocked,int Rejected,int Failed,
    int MappingWrites,int BaselineWrites);
public sealed record CustomerImportExecutionResult(CustomerImportExecutionStatus Status,CustomerImportReceipt? Receipt=null,
    string? Code=null,bool Replayed=false);

public interface ICustomerImportExecutor
{
    Task<CustomerImportExecutionResult> ExecuteAsync(CustomerImportExecutionCommand command,VerifiedCustomerImportSource evidence,
        AuthenticatedIdentity actor,CancellationToken ct);
}

public sealed class VerifiedCustomerImportSource
{
    internal VerifiedCustomerImportSource(ImportDestinationRequest source)=>Source=source;
    public ImportDestinationRequest Source {get;}
}

public sealed class CustomerImportExecutionService(AuthenticationService authentication,IApplicationOperationCoordinator operations,
    IImportSourceReader reader,ICustomerImportExecutor executor)
{
    public async Task<CustomerImportExecutionResult> ExecuteAsync(CustomerImportExecutionCommand command,
        string fileName,Stream file,CancellationToken ct=default)
    {
        var result=new CustomerImportExecutionResult(CustomerImportExecutionStatus.Failed,Code:"ExecutionUnavailable");
        if(command.CompanyId==Guid.Empty || command.OperationId==Guid.Empty || command.Selected.Count is <1 or >100 ||
            command.Worksheet.Length is <1 or >128 ||
            !ValidHash(command.SourceFileFingerprint) || !ValidHash(command.ApprovedPreviewFingerprint) ||
            command.RuleVersion!=CustomerImportDestinationMatching.Rules)
            return new(CustomerImportExecutionStatus.InvalidInput,Code:"InvalidCommand");
        try
        {
            await operations.RunAsync(async token=>
            {
                result=await authentication.RunAuthenticatedAsync(async actor=>
                {
                    var parsed=await reader.ReadAsync(fileName,file,cancellationToken:token);
                    if(parsed.HasStructuralErrors || parsed.Source is not { } info ||
                        !StringComparer.OrdinalIgnoreCase.Equals(info.Sha256,command.SourceFileFingerprint))
                        return new CustomerImportExecutionResult(CustomerImportExecutionStatus.StalePreview,Code:"SourceFileChangedOrUnreadable");
                    var sheet=parsed.Sheets.SingleOrDefault(s=>s.Name==command.Worksheet);
                    if(sheet is null) return new(CustomerImportExecutionStatus.InvalidInput,Code:"WorksheetUnavailable");
                    var normalized=LegacyCustomerSource.Normalize(sheet,command.HeaderMapping,token);
                    if(normalized.Diagnostics.Any(d=>d.Scope==ImportDiagnosticScope.Header && d.Severity==ImportSeverity.Error))
                        return new(CustomerImportExecutionStatus.InvalidInput,Code:"InvalidSourceHeaders");
                    var source=LegacyCustomerConsolidation.Build(info,command.SourceSystem,normalized,command.SourceDecisions,token);
                    if(source.RejectedResolutions.Count>0) return new(CustomerImportExecutionStatus.StalePreview,Code:"StaleSourceDecision");
                    var executed=await executor.ExecuteAsync(command,
                        new VerifiedCustomerImportSource(new(command.CompanyId,info,source,command.DestinationDecisions)),actor,token);
                    if(executed.Status==CustomerImportExecutionStatus.SessionRequired) throw new UnauthorizedAccessException();
                    return executed;
                },token);
            },ct);
        }
        catch(UnauthorizedAccessException){return new(CustomerImportExecutionStatus.SessionRequired);}
        catch(OperationCanceledException)
        {
            if(result.Status is CustomerImportExecutionStatus.Completed or CustomerImportExecutionStatus.CommitUnknown) return result;
            return new(CustomerImportExecutionStatus.CancelledBeforeCommit);
        }
        catch(ArgumentException){return new(CustomerImportExecutionStatus.InvalidInput,Code:"InvalidSourceEvidence");}
        return result;
    }

    public static bool ValidHash(string value)=>value.Length==64 && value.All(Uri.IsHexDigit);
    public static string Hash<T>(T value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
}
