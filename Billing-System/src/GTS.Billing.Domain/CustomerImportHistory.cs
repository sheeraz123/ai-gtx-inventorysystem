namespace GTS.Billing.Domain;

public sealed class CustomerImportBatch
{
    public Guid CompanyId {get;set;}
    public Guid Id {get;set;}
    public string ImportType {get;set;}="";
    public string SourceSystem {get;set;}="";
    public string FileFingerprint {get;set;}="";
    public string? SourceFileName {get;set;}
    public string? Worksheet {get;set;}
    public string MappingFingerprint {get;set;}="";
    public string PreviewFingerprint {get;set;}="";
    public Guid OperationId {get;set;}
    public string RuleVersion {get;set;}="";
    public Guid ActorId {get;set;}
    public DateTime CreatedUtc {get;set;}
    public DateTime? CompletedUtc {get;set;}
    public string Status {get;set;}="";
    public int SourceRowCount {get;set;}
    public int SourceIdentityCount {get;set;}
    public int InvalidIdentityRowCount {get;set;}
    public int Inserted {get;set;}
    public int Updated {get;set;}
    public int Unchanged {get;set;}
    public int Skipped {get;set;}
    public int Invalid {get;set;}
    public int Blocked {get;set;}
    public int Rejected {get;set;}
    public int Failed {get;set;}
    public string? FailureCode {get;set;}
    public Guid? AuditEventId {get;set;}
}

public sealed class CustomerImportOutcome
{
    public Guid CompanyId {get;set;}
    public Guid Id {get;set;}
    public Guid BatchId {get;set;}
    public string SourceSystem {get;set;}="";
    public string? LegacyCompanyCode {get;set;}
    public string? LegacyCustomerCode {get;set;}
    public int? SourceYear {get;set;}
    public string SourceRowsJson {get;set;}="";
    public string CandidateFingerprint {get;set;}="";
    public string NormalizedSourceFingerprint {get;set;}="";
    public Guid? CustomerId {get;set;}
    public string ProposedAction {get;set;}="";
    public string Outcome {get;set;}="";
    public string ChangedFieldsJson {get;set;}="";
    public string? ResolutionCategory {get;set;}
    public string? ResolutionReason {get;set;}
    public string EvidenceFingerprint {get;set;}="";
    public Guid? AuditEventId {get;set;}
}

public sealed class LegacyCustomerIdentityMap
{
    public Guid CompanyId {get;set;}
    public Guid Id {get;set;}
    public string SourceSystem {get;set;}="";
    public string LegacyCompanyCode {get;set;}="";
    public string LegacyCustomerCode {get;set;}="";
    public Guid CustomerId {get;set;}
    public int LastAcceptedYear {get;set;}
    public string LastAcceptedFingerprint {get;set;}="";
    public Guid BatchId {get;set;}
    public Guid OutcomeId {get;set;}
    public DateTime AcceptedUtc {get;set;}
    public string Status {get;set;}="";
    public long Version {get;set;}
}

public sealed class LegacyCustomerFieldBaseline
{
    public Guid CompanyId {get;set;}
    public Guid Id {get;set;}
    public Guid MappingId {get;set;}
    public Guid BatchId {get;set;}
    public Guid OutcomeId {get;set;}
    public Guid CustomerId {get;set;}
    public int SourceYear {get;set;}
    public string FieldKey {get;set;}="";
    public string RuleVersion {get;set;}="";
    public Guid? AddressId {get;set;}
    public Guid? ContactId {get;set;}
    public string SourceValueFingerprint {get;set;}="";
    public string DestinationValueFingerprint {get;set;}="";
}
