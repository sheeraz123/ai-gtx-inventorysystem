using System.Security.Cryptography;
using System.Text.Json;
using GTS.Billing.Domain;

namespace GTS.Billing.Application;

public sealed record ImportMappingKey(Guid CompanyId,LegacyCustomerIdentity Source);
public enum ImportMappingState { SchemaUnavailable, Unavailable, NoMapping, Found, Inconsistent }
public sealed record ImportAcceptedField(string FieldKey,string RuleVersion,Guid? AddressId,Guid? ContactId,
    string SourceValueFingerprint,string DestinationValueFingerprint);
public sealed record ImportMapping(ImportMappingKey Key,Guid CustomerId,LegacyFinancialYear LastAcceptedYear,
    string LastAcceptedFingerprint,long Version,Guid BatchId,Guid OutcomeId,DateTime AcceptedUtc,
    IReadOnlyDictionary<string,ImportAcceptedField> AcceptedFields);
public sealed record ImportMappingLookup(ImportMappingState State,ImportMapping? Mapping=null);
public static class CustomerImportFieldEvidence
{
    public const string RuleVersion="customer-import-field-v1";
    public static string Key(string field,Guid? child)=>child is Guid id?$"{field}/{id:D}":field;
    public static string Fingerprint(ImportMappingKey identity,string fieldKey,string? value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            RuleVersion,identity,fieldKey,
            Value=string.IsNullOrWhiteSpace(value)?null:value.Trim().ToUpperInvariant()
        })));
}

public sealed record ImportDestinationCustomer(Guid Id,long Version,string Code,string LegalName,string Status,string RegistrationType,
    string? Gstin,string? Pan,string? Mobile,string? GstStateCode,
    IReadOnlyList<CustomerAddressDraft> Addresses,IReadOnlyList<CustomerContactDraft> Contacts);
public sealed record ImportDestinationSnapshot(CustomerCompanyContext Company,DateTime ObservedUtc,bool CanCreate,bool CanEdit,
    bool CanSearchGstin,bool CanResolve,IReadOnlyList<ImportDestinationCustomer> Customers,
    IReadOnlyDictionary<ImportMappingKey,ImportMappingLookup> Mappings,
    IReadOnlySet<Guid>? MappedCustomerIds=null);
public sealed record ImportDestinationRead(CustomerOutcome Outcome,ImportDestinationSnapshot? Snapshot=null,
    ImportMappingState? MappingState=null);
public interface IImportDestinationReader
{
    Task<ImportDestinationRead> ReadAsync(Guid companyId,IReadOnlyCollection<ImportMappingKey> keys,
        AuthenticatedIdentity actor,CancellationToken ct);
}

public enum ImportProposalAction { Insert, Update, Unchanged, ReviewRequired, Invalid, Blocked, Skipped }
public enum ImportDestinationIssue { Mapping, AmbiguousGstin, IdentityDisagreement, SecondaryEvidence, ManyToOne, CodeCollision,
    BillingAddress, Contact, FieldChange, Validation, Permission, StaleDecision }
public enum ImportDestinationDecisionKind { SelectCustomer, RejectMatch, SelectBillingAddress, SelectContact, AcceptField, PreserveField, Skip, ConfirmRegistrationType }
public enum ImportFieldComparison { NoChange, SourceOnly, DestinationOnly, IdenticalConcurrentChange, ConflictingChanges, BaselineUnavailable }
public sealed record ImportDestinationDecision(Guid CompanyId,string SourceFileFingerprint,string CandidateFingerprint,
    string EvidenceFingerprint,string ConflictId,ImportDestinationDecisionKind Kind,Guid? CustomerId=null,Guid? ChildId=null,string? Reason=null,
    string? RegistrationType=null);
public sealed record ImportDestinationConflict(string Id,ImportDestinationIssue Issue,string Scope,string Message,
    IReadOnlyList<Guid> Choices,bool RequiresResolution=true,IReadOnlyDictionary<Guid,string>? ChoiceLabels=null,
    string? ReasonCode=null,IReadOnlyList<string>? ValidationFields=null);
public sealed record ImportMatchOption(Guid CustomerId,string Code,string LegalName,string Status,long Version);
public sealed record ImportFieldChange(string Field,string? Existing,string? Proposed,LegacySourceRowRef? Source,
    ImportFieldComparison Comparison,bool ReviewRequired,string Validation,Guid? ChildId=null,string? Incoming=null);
public sealed record ImportDestinationRow(LegacyCustomerConsolidated Source,ImportProposalAction Action,Guid? CustomerId,
    string? CustomerCode,string? CustomerStatus,long? CustomerVersion,ImportMappingState MappingState,string EvidenceFingerprint,
    IReadOnlyList<ImportFieldChange> Changes,IReadOnlyList<ImportDestinationConflict> Conflicts,
    IReadOnlyList<ImportDestinationDecision> AcceptedDecisions,IReadOnlyList<ImportMatchOption> MatchOptions,
    Guid? BillingAddressId=null,Guid? ContactId=null,bool RequiresSameYearSourceReview=false,string? MatchMethod=null,
    int ExactGstinCandidates=0,int ExactCodeCandidates=0);
public sealed record ImportDestinationSummary(LegacySourceSummary Source,int Inserts,int Updates,int Unchanged,int ReviewRequired,
    int Invalid,int Blocked,int Skipped,int AmbiguousMatches,int ManyToOne,int InactiveMatches);
public sealed record ImportDestinationFilter(string? Search=null,ImportProposalAction? Action=null,ImportDestinationIssue? Issue=null,
    int Page=1,int PageSize=50,string? ReasonCode=null);
public sealed record ImportDestinationPage(IReadOnlyList<ImportDestinationRow> Rows,int Total,int Page,int PageSize,
    ImportDestinationSummary Summary);

public sealed record ImportDestinationPreview(CustomerCompanyContext Company,DateTime ObservedUtc,string Fingerprint,
    ImportDestinationSummary Summary,IReadOnlyList<ImportDestinationRow> Rows,
    IReadOnlyList<LegacyCustomerSourceRow> InvalidIdentityRows,IReadOnlyList<ImportDiagnostic> Diagnostics,
    IReadOnlyList<LegacySharedGstin> SharedGstinFindings,bool CanSearchGstin,bool MappingPersistenceAvailable,
    IReadOnlyList<ImportDestinationDecision> RejectedDecisions)
{
    public bool CanExecuteImport=>false;

    public ImportDestinationPage Filter(ImportDestinationFilter filter)
    {
        if(filter.Page is <1 or >1_000_000 || filter.PageSize is <1 or >100 || filter.Search?.Length>100)
            throw new ArgumentOutOfRangeException(nameof(filter));
        var term=filter.Search?.Trim()??"";
        bool Match(string? value)=>value?.Contains(term,StringComparison.OrdinalIgnoreCase)==true;
        var rows=Rows.Where(x=>(filter.Action is null || x.Action==filter.Action) &&
            (filter.Issue is null || x.Conflicts.Any(c=>c.RequiresResolution && c.Issue==filter.Issue)) &&
            (filter.ReasonCode is null || CustomerImportReview.Destination(x).Any(r=>r.Code==filter.ReasonCode)) &&
            (term.Length==0 || Match(x.Source.Identity.CustomerCode) || Match(x.Source.Master?.LegalName) ||
                x.Source.SourceEvidence.Any(e=>Match(e.Master.LegalName)) ||
                (CanSearchGstin && (Match(x.Source.Master?.Gstin.Value) ||
                    x.Source.SourceEvidence.Any(e=>Match(e.Master.Gstin.Value)))))).ToArray();
        return new(rows.Skip((filter.Page-1)*filter.PageSize).Take(filter.PageSize).ToArray(),rows.Length,filter.Page,filter.PageSize,Summary);
    }
}

public sealed record ImportDestinationRequest(Guid CompanyId,ImportSourceInfo SourceFile,LegacySourcePreview Source,
    IReadOnlyList<ImportDestinationDecision>? Decisions=null);
public sealed record ImportDestinationResult(CustomerOutcome Outcome,ImportDestinationPreview? Preview=null,ImportMappingState? MappingState=null);

/// <summary>Builds a read-only preview from a projection that revalidates session and scoped access.</summary>
public sealed class CustomerImportPreviewService(AuthenticationService authentication,IApplicationOperationCoordinator operations,
    IImportDestinationReader reader)
{
    public async Task<ImportDestinationResult> PreviewAsync(ImportDestinationRequest request,CancellationToken ct=default)
    {
        if(request.CompanyId==Guid.Empty || request.SourceFile.Sha256.Length!=64 ||
            !request.SourceFile.Sha256.All(Uri.IsHexDigit) ||
            !StringComparer.OrdinalIgnoreCase.Equals(request.SourceFile.Sha256,request.Source.SourceFileFingerprint))
            return new(CustomerOutcome.InvalidInput);
        ImportDestinationResult result=new(CustomerOutcome.Unavailable);
        try
        {
            await operations.RunAsync(async token=>
            {
                result=await authentication.RunAuthenticatedAsync(async actor=>
                {
                    var keys=request.Source.Candidates.Select(c=>new ImportMappingKey(request.CompanyId,c.Identity)).ToArray();
                    var destination=await reader.ReadAsync(request.CompanyId,keys,actor,token);
                    if(destination.Outcome==CustomerOutcome.SessionRequired) throw new UnauthorizedAccessException();
                    if(destination.Outcome!=CustomerOutcome.Success) return new ImportDestinationResult(destination.Outcome,
                        MappingState:destination.MappingState);
                    if(destination.Snapshot is not { } snapshot || snapshot.Company.CompanyId!=request.CompanyId)
                        return new ImportDestinationResult(CustomerOutcome.Unavailable);
                    if(request.Decisions is {Count:>0} && !snapshot.CanResolve)
                        return new ImportDestinationResult(CustomerOutcome.Forbidden);
                    return new ImportDestinationResult(CustomerOutcome.Success,
                        CustomerImportDestinationMatching.Build(request,snapshot,token));
                },token);
            },ct);
        }
        catch(UnauthorizedAccessException){return new(CustomerOutcome.SessionRequired);}
        catch(ArgumentException){return new(CustomerOutcome.InvalidInput);}
        catch(Exception error) when(error is System.Data.Common.DbException or IOException or InvalidOperationException)
        {return new(CustomerOutcome.Unavailable);}
        return result;
    }
}
