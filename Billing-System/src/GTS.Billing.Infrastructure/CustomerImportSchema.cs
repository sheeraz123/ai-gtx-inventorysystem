using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

// Shared by migration 20261201000100 and its source-authored model snapshot.
internal static class CustomerImportSchema
{
    internal const string MigrationId="20261201000100_CustomerImportHistory";
    internal const string PermissionModule="customer-import";

    internal static async Task<bool> IsReadyAsync(BillingDbContext db,CancellationToken ct) =>
        (await db.Database.GetAppliedMigrationsAsync(ct)).Contains(MigrationId,StringComparer.Ordinal) &&
        await db.Set<Module>().AsNoTracking().AnyAsync(x=>x.Code==PermissionModule && x.Name=="Customer Import",ct);
    internal const string CustomerImportBatchCheck="""
        ImportType='Customer' AND length(SourceSystem) BETWEEN 1 AND 64 AND SourceSystem NOT GLOB '*[^A-Z0-9._-]*' AND length(FileFingerprint)=64 AND FileFingerprint NOT GLOB '*[^0-9A-F]*' AND length(MappingFingerprint)=64 AND MappingFingerprint NOT GLOB '*[^0-9A-F]*' AND length(PreviewFingerprint)=64 AND PreviewFingerprint NOT GLOB '*[^0-9A-F]*'
        AND length(trim(RuleVersion)) BETWEEN 1 AND 80 AND (SourceFileName IS NULL OR (length(SourceFileName) BETWEEN 1 AND 255 AND instr(SourceFileName,'/')=0 AND instr(SourceFileName,char(92))=0 AND instr(SourceFileName,':')=0))
        AND (Worksheet IS NULL OR length(trim(Worksheet)) BETWEEN 1 AND 128)
        AND typeof(SourceRowCount)='integer' AND typeof(SourceIdentityCount)='integer' AND typeof(InvalidIdentityRowCount)='integer'
        AND SourceRowCount>=0 AND SourceIdentityCount>=0 AND InvalidIdentityRowCount>=0 AND SourceIdentityCount+InvalidIdentityRowCount<=SourceRowCount
        AND typeof(Inserted)='integer' AND typeof(Updated)='integer' AND typeof(Unchanged)='integer' AND typeof(Skipped)='integer'
        AND typeof(Invalid)='integer' AND typeof(Blocked)='integer' AND typeof(Rejected)='integer' AND typeof(Failed)='integer'
        AND Inserted>=0 AND Updated>=0 AND Unchanged>=0 AND Skipped>=0 AND Invalid>=0 AND Blocked>=0 AND Rejected>=0 AND Failed>=0
        AND datetime(CreatedUtc) IS NOT NULL
        AND ((Status='Pending' AND CompletedUtc IS NULL AND AuditEventId IS NULL AND FailureCode IS NULL AND Inserted+Updated+Unchanged+Skipped+Invalid+Blocked+Rejected+Failed=0)
         OR (Status IN ('Completed','Rejected','Interrupted','Failed') AND CompletedUtc IS NOT NULL AND datetime(CompletedUtc)>=datetime(CreatedUtc)
         AND datetime(CompletedUtc) IS NOT NULL AND AuditEventId IS NOT NULL
         AND ((Status='Completed' AND FailureCode IS NULL AND Inserted+Updated+Unchanged+Skipped+Invalid+Blocked+Rejected+Failed=SourceIdentityCount+InvalidIdentityRowCount)
         OR (Status<>'Completed' AND FailureCode IS NOT NULL AND length(FailureCode) BETWEEN 1 AND 80 AND FailureCode NOT GLOB '*[^A-Z0-9._-]*' AND Inserted+Updated+Unchanged=0))))
        """;

    internal const string CustomerImportOutcomeCheck="""
        length(SourceSystem) BETWEEN 1 AND 64 AND SourceSystem NOT GLOB '*[^A-Z0-9._-]*' AND length(CandidateFingerprint)=64 AND CandidateFingerprint NOT GLOB '*[^0-9A-F]*' AND length(NormalizedSourceFingerprint)=64 AND NormalizedSourceFingerprint NOT GLOB '*[^0-9A-F]*' AND length(EvidenceFingerprint)=64 AND EvidenceFingerprint NOT GLOB '*[^0-9A-F]*'
        AND (LegacyCompanyCode IS NULL OR (length(LegacyCompanyCode) BETWEEN 1 AND 40 AND LegacyCompanyCode NOT GLOB '*[^A-Z0-9/_-]*'))
        AND (LegacyCustomerCode IS NULL OR (length(LegacyCustomerCode) BETWEEN 1 AND 40 AND LegacyCustomerCode NOT GLOB '*[^A-Z0-9/_-]*'))
        AND (SourceYear IS NULL OR (typeof(SourceYear)='integer' AND SourceYear BETWEEN 1000 AND 9998))
        AND (CASE WHEN json_valid(SourceRowsJson) THEN json_type(SourceRowsJson)='array' AND json_array_length(SourceRowsJson)>0 ELSE 0 END)
        AND (CASE WHEN json_valid(ChangedFieldsJson) THEN json_type(ChangedFieldsJson)='array' ELSE 0 END)
        AND (ResolutionReason IS NULL OR (ResolutionCategory IS NOT NULL AND length(trim(ResolutionReason)) BETWEEN 1 AND 500))
        AND (ResolutionCategory IS NULL OR length(ResolutionCategory) BETWEEN 1 AND 80 AND ResolutionCategory NOT GLOB '*[^A-Z0-9._-]*')
        AND ProposedAction IN ('Insert','Update','Unchanged','ReviewRequired','Invalid','Blocked','Skipped')
        AND Outcome IN ('Inserted','Updated','Unchanged','Skipped','Invalid','Blocked','Rejected','Failed')
        AND (Outcome NOT IN ('Inserted','Updated','Unchanged') OR (AuditEventId IS NOT NULL AND CustomerId IS NOT NULL AND SourceYear IS NOT NULL AND LegacyCompanyCode IS NOT NULL AND LegacyCustomerCode IS NOT NULL
         AND ((Outcome='Inserted' AND ProposedAction='Insert') OR (Outcome='Updated' AND ProposedAction='Update') OR (Outcome='Unchanged' AND ProposedAction='Unchanged'))))
        AND ((LegacyCompanyCode IS NOT NULL AND LegacyCustomerCode IS NOT NULL) OR (Outcome IN ('Invalid','Blocked','Skipped','Rejected','Failed') AND CustomerId IS NULL))
        """;

    internal const string LegacyCustomerIdentityMapCheck="""
        length(SourceSystem) BETWEEN 1 AND 64 AND SourceSystem NOT GLOB '*[^A-Z0-9._-]*' AND length(LegacyCompanyCode) BETWEEN 1 AND 40 AND LegacyCompanyCode NOT GLOB '*[^A-Z0-9/_-]*'
        AND length(LegacyCustomerCode) BETWEEN 1 AND 40 AND LegacyCustomerCode NOT GLOB '*[^A-Z0-9/_-]*'
        AND typeof(LastAcceptedYear)='integer' AND typeof(Version)='integer'
        AND LastAcceptedYear BETWEEN 1000 AND 9998 AND Version>=1 AND length(LastAcceptedFingerprint)=64 AND LastAcceptedFingerprint NOT GLOB '*[^0-9A-F]*'
        AND Status='Accepted' AND datetime(AcceptedUtc) IS NOT NULL
        """;

    internal const string LegacyCustomerFieldBaselineCheck="""
        typeof(SourceYear)='integer' AND SourceYear BETWEEN 1000 AND 9998 AND length(trim(RuleVersion)) BETWEEN 1 AND 80
        AND ((FieldKey IN ('Legal name','GSTIN','PAN','Mobile') AND AddressId IS NULL AND ContactId IS NULL)
          OR (FieldKey IN ('Billing address line','Billing city','Billing PIN','Billing state') AND AddressId IS NOT NULL AND ContactId IS NULL)
          OR (FieldKey='Contact alternate telephone' AND ContactId IS NOT NULL AND AddressId IS NULL))
        AND length(SourceValueFingerprint)=64 AND SourceValueFingerprint NOT GLOB '*[^0-9A-F]*' AND length(DestinationValueFingerprint)=64 AND DestinationValueFingerprint NOT GLOB '*[^0-9A-F]*'
        """;

    internal static void ConfigureV1(ModelBuilder model,bool runtime)
    {
        const string domain="GTS.Billing.Domain.";
        if(runtime)
        {
            model.Entity<CustomerImportBatch>();
            model.Entity<CustomerImportOutcome>();
            model.Entity<LegacyCustomerIdentityMap>();
            model.Entity<LegacyCustomerFieldBaseline>();
        }
        ConfigureCustomerImportBatch(model,domain);
        ConfigureCustomerImportOutcome(model,domain);
        ConfigureLegacyCustomerIdentityMap(model,domain);
        ConfigureLegacyCustomerFieldBaseline(model,domain);
    }

    private static void ConfigureCustomerImportBatch(ModelBuilder model,string domain)
    {
        var entity=model.Entity(domain+nameof(CustomerImportBatch));
        entity.Property<Guid>("CompanyId").HasColumnType("TEXT");
        entity.Property<Guid>("Id").HasColumnType("TEXT");
        entity.Property<string>("ImportType").HasColumnType("TEXT").IsRequired(true);
        entity.Property<string>("SourceSystem").HasColumnType("TEXT").IsRequired(true);
        entity.Property<string>("FileFingerprint").HasColumnType("TEXT").IsRequired(true);
        entity.Property<string>("SourceFileName").HasColumnType("TEXT").IsRequired(false);
        entity.Property<string>("Worksheet").HasColumnType("TEXT").IsRequired(false);
        entity.Property<string>("MappingFingerprint").HasColumnType("TEXT").IsRequired(true);
        entity.Property<string>("PreviewFingerprint").HasColumnType("TEXT").IsRequired(true);
        entity.Property<Guid>("OperationId").HasColumnType("TEXT");
        entity.Property<string>("RuleVersion").HasColumnType("TEXT").IsRequired(true);
        entity.Property<Guid>("ActorId").HasColumnType("TEXT");
        entity.Property<DateTime>("CreatedUtc").HasColumnType("TEXT");
        entity.Property<DateTime?>("CompletedUtc").HasColumnType("TEXT");
        entity.Property<string>("Status").HasColumnType("TEXT").IsRequired(true);
        entity.Property<int>("SourceRowCount").HasColumnType("INTEGER");
        entity.Property<int>("SourceIdentityCount").HasColumnType("INTEGER");
        entity.Property<int>("Inserted").HasColumnType("INTEGER");
        entity.Property<int>("Updated").HasColumnType("INTEGER");
        entity.Property<int>("Unchanged").HasColumnType("INTEGER");
        entity.Property<int>("Skipped").HasColumnType("INTEGER");
        entity.Property<int>("Invalid").HasColumnType("INTEGER");
        entity.Property<int>("Blocked").HasColumnType("INTEGER");
        entity.Property<int>("Rejected").HasColumnType("INTEGER");
        entity.Property<int>("Failed").HasColumnType("INTEGER");
        entity.Property<string>("FailureCode").HasColumnType("TEXT").IsRequired(false);
        entity.Property<Guid?>("AuditEventId").HasColumnType("TEXT");
        entity.Property<int>("InvalidIdentityRowCount").HasColumnType("INTEGER");
        entity.HasKey("Id");
        entity.HasAlternateKey("CompanyId", "Id");
        entity.HasIndex("CompanyId", "OperationId").HasDatabaseName("UX_ImportBatch_Operation").IsUnique();
        entity.HasIndex("CompanyId", "CreatedUtc", "Id").HasDatabaseName("IX_ImportBatch_History");
        entity.HasIndex("ActorId").HasDatabaseName("IX_ImportBatch_Actor");
        entity.HasIndex("AuditEventId").HasDatabaseName("UX_ImportBatch_Audit").IsUnique().HasFilter("AuditEventId IS NOT NULL");
        entity.HasOne(domain+nameof(Company),null).WithMany().HasForeignKey("CompanyId")
            .HasPrincipalKey("Id").OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(domain+nameof(User),null).WithMany().HasForeignKey("ActorId")
            .HasPrincipalKey("Id").OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(domain+nameof(AuditEvent),null).WithMany().HasForeignKey("AuditEventId")
            .HasPrincipalKey("Id").OnDelete(DeleteBehavior.Restrict);
        entity.ToTable("CustomerImportBatches",table=>
        {
            table.HasCheckConstraint("CK_CustomerImportBatch",CustomerImportBatchCheck);
            table.HasTrigger("ImportBatch_Insert");
            table.HasTrigger("ImportBatch_Update");
            table.HasTrigger("ImportBatch_NoDelete");
        });
    }

    private static void ConfigureCustomerImportOutcome(ModelBuilder model,string domain)
    {
        var entity=model.Entity(domain+nameof(CustomerImportOutcome));
        entity.Property<Guid>("CompanyId").HasColumnType("TEXT");
        entity.Property<Guid>("Id").HasColumnType("TEXT");
        entity.Property<Guid>("BatchId").HasColumnType("TEXT");
        entity.Property<string>("SourceSystem").HasColumnType("TEXT").IsRequired(true);
        entity.Property<string>("LegacyCompanyCode").HasColumnType("TEXT").IsRequired(false);
        entity.Property<string>("LegacyCustomerCode").HasColumnType("TEXT").IsRequired(false);
        entity.Property<int?>("SourceYear").HasColumnType("INTEGER");
        entity.Property<string>("SourceRowsJson").HasColumnType("TEXT").IsRequired(true);
        entity.Property<string>("CandidateFingerprint").HasColumnType("TEXT").IsRequired(true);
        entity.Property<Guid?>("CustomerId").HasColumnType("TEXT");
        entity.Property<string>("ProposedAction").HasColumnType("TEXT").IsRequired(true);
        entity.Property<string>("Outcome").HasColumnType("TEXT").IsRequired(true);
        entity.Property<string>("ChangedFieldsJson").HasColumnType("TEXT").IsRequired(true);
        entity.Property<string>("ResolutionCategory").HasColumnType("TEXT").IsRequired(false);
        entity.Property<string>("ResolutionReason").HasColumnType("TEXT").IsRequired(false);
        entity.Property<string>("EvidenceFingerprint").HasColumnType("TEXT").IsRequired(true);
        entity.Property<Guid?>("AuditEventId").HasColumnType("TEXT");
        entity.Property<string>("NormalizedSourceFingerprint").HasColumnType("TEXT").IsRequired(true);
        entity.HasKey("Id");
        entity.HasAlternateKey("CompanyId", "BatchId", "Id");
        entity.HasIndex("CompanyId", "BatchId", "SourceSystem", "LegacyCompanyCode", "LegacyCustomerCode").HasDatabaseName("UX_ImportOutcome_Identity").IsUnique().HasFilter("LegacyCompanyCode IS NOT NULL AND LegacyCustomerCode IS NOT NULL");
        entity.HasIndex("CompanyId", "BatchId", "SourceRowsJson").HasDatabaseName("UX_ImportOutcome_InvalidSource").IsUnique().HasFilter("LegacyCompanyCode IS NULL OR LegacyCustomerCode IS NULL");
        entity.HasIndex("CompanyId", "CustomerId").HasDatabaseName("IX_ImportOutcome_Customer");
        entity.HasIndex("CompanyId", "BatchId", "CustomerId").HasDatabaseName("UX_ImportOutcome_SuccessfulCustomer")
            .IsUnique().HasFilter("Outcome IN ('Inserted','Updated','Unchanged')");
        entity.HasIndex("AuditEventId").HasDatabaseName("UX_ImportOutcome_Audit").IsUnique().HasFilter("AuditEventId IS NOT NULL");
        entity.HasOne(domain+nameof(CustomerImportBatch),null).WithMany().HasForeignKey("CompanyId", "BatchId")
            .HasPrincipalKey("CompanyId", "Id").OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(domain+nameof(Customer),null).WithMany().HasForeignKey("CompanyId", "CustomerId")
            .HasPrincipalKey("CompanyId", "Id").OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(domain+nameof(AuditEvent),null).WithMany().HasForeignKey("AuditEventId")
            .HasPrincipalKey("Id").OnDelete(DeleteBehavior.Restrict);
        entity.ToTable("CustomerImportOutcomes",table=>
        {
            table.HasCheckConstraint("CK_CustomerImportOutcome",CustomerImportOutcomeCheck);
            table.HasTrigger("ImportOutcome_Insert");
            table.HasTrigger("ImportOutcome_NoUpdate");
            table.HasTrigger("ImportOutcome_NoDelete");
        });
    }

    private static void ConfigureLegacyCustomerIdentityMap(ModelBuilder model,string domain)
    {
        var entity=model.Entity(domain+nameof(LegacyCustomerIdentityMap));
        entity.Property<Guid>("CompanyId").HasColumnType("TEXT");
        entity.Property<Guid>("Id").HasColumnType("TEXT");
        entity.Property<string>("SourceSystem").HasColumnType("TEXT").IsRequired(true);
        entity.Property<string>("LegacyCompanyCode").HasColumnType("TEXT").IsRequired(true);
        entity.Property<string>("LegacyCustomerCode").HasColumnType("TEXT").IsRequired(true);
        entity.Property<Guid>("CustomerId").HasColumnType("TEXT");
        entity.Property<int>("LastAcceptedYear").HasColumnType("INTEGER");
        entity.Property<string>("LastAcceptedFingerprint").HasColumnType("TEXT").IsRequired(true);
        entity.Property<Guid>("BatchId").HasColumnType("TEXT");
        entity.Property<Guid>("OutcomeId").HasColumnType("TEXT");
        entity.Property<DateTime>("AcceptedUtc").HasColumnType("TEXT");
        entity.Property<string>("Status").HasColumnType("TEXT").IsRequired(true);
        entity.Property<long>("Version").HasColumnType("INTEGER").IsConcurrencyToken();
        entity.HasKey("Id");
        entity.HasAlternateKey("CompanyId", "Id");
        entity.HasIndex("CompanyId", "SourceSystem", "LegacyCompanyCode", "LegacyCustomerCode").HasDatabaseName("UX_ImportMap_Identity").IsUnique();
        entity.HasIndex("CompanyId", "CustomerId").HasDatabaseName("UX_ImportMap_Customer").IsUnique();
        entity.HasIndex("CompanyId", "BatchId", "OutcomeId").HasDatabaseName("IX_ImportMap_AcceptedOutcome");
        entity.HasOne(domain+nameof(Customer),null).WithMany().HasForeignKey("CompanyId", "CustomerId")
            .HasPrincipalKey("CompanyId", "Id").OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(domain+nameof(CustomerImportOutcome),null).WithMany().HasForeignKey("CompanyId", "BatchId", "OutcomeId")
            .HasPrincipalKey("CompanyId", "BatchId", "Id").OnDelete(DeleteBehavior.Restrict);
        entity.ToTable("LegacyCustomerIdentityMaps",table=>
        {
            table.HasCheckConstraint("CK_LegacyCustomerIdentityMap",LegacyCustomerIdentityMapCheck);
            table.HasTrigger("ImportMap_Insert");
            table.HasTrigger("ImportMap_Update");
            table.HasTrigger("ImportMap_NoDelete");
        });
    }

    private static void ConfigureLegacyCustomerFieldBaseline(ModelBuilder model,string domain)
    {
        var entity=model.Entity(domain+nameof(LegacyCustomerFieldBaseline));
        entity.Property<Guid>("CompanyId").HasColumnType("TEXT");
        entity.Property<Guid>("Id").HasColumnType("TEXT");
        entity.Property<Guid>("MappingId").HasColumnType("TEXT");
        entity.Property<Guid>("BatchId").HasColumnType("TEXT");
        entity.Property<Guid>("OutcomeId").HasColumnType("TEXT");
        entity.Property<Guid>("CustomerId").HasColumnType("TEXT");
        entity.Property<int>("SourceYear").HasColumnType("INTEGER");
        entity.Property<string>("FieldKey").HasColumnType("TEXT").IsRequired(true);
        entity.Property<string>("RuleVersion").HasColumnType("TEXT").IsRequired(true);
        entity.Property<Guid?>("AddressId").HasColumnType("TEXT");
        entity.Property<Guid?>("ContactId").HasColumnType("TEXT");
        entity.Property<string>("SourceValueFingerprint").HasColumnType("TEXT").IsRequired(true);
        entity.Property<string>("DestinationValueFingerprint").HasColumnType("TEXT").IsRequired(true);
        entity.HasKey("Id");
        entity.HasIndex("CompanyId", "MappingId", "BatchId", "FieldKey").HasDatabaseName("UX_ImportBaseline_Field").IsUnique();
        entity.HasIndex("CompanyId", "BatchId", "OutcomeId").HasDatabaseName("IX_ImportBaseline_Outcome");
        entity.HasIndex("CompanyId", "CustomerId", "AddressId").HasDatabaseName("IX_ImportBaseline_Address");
        entity.HasIndex("CompanyId", "CustomerId", "ContactId").HasDatabaseName("IX_ImportBaseline_Contact");
        entity.HasOne(domain+nameof(LegacyCustomerIdentityMap),null).WithMany().HasForeignKey("CompanyId", "MappingId")
            .HasPrincipalKey("CompanyId", "Id").OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(domain+nameof(CustomerImportOutcome),null).WithMany().HasForeignKey("CompanyId", "BatchId", "OutcomeId")
            .HasPrincipalKey("CompanyId", "BatchId", "Id").OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(domain+nameof(CustomerAddress),null).WithMany().HasForeignKey("CompanyId", "CustomerId", "AddressId")
            .HasPrincipalKey("CompanyId", "CustomerId", "Id").OnDelete(DeleteBehavior.Restrict);
        entity.HasOne(domain+nameof(CustomerContact),null).WithMany().HasForeignKey("CompanyId", "CustomerId", "ContactId")
            .HasPrincipalKey("CompanyId", "CustomerId", "Id").OnDelete(DeleteBehavior.Restrict);
        entity.ToTable("LegacyCustomerFieldBaselines",table=>
        {
            table.HasCheckConstraint("CK_LegacyCustomerFieldBaseline",LegacyCustomerFieldBaselineCheck);
            table.HasTrigger("ImportBaseline_Insert");
            table.HasTrigger("ImportBaseline_NoUpdate");
            table.HasTrigger("ImportBaseline_NoDelete");
        });
    }
}
