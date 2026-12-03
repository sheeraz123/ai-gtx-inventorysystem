using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GTS.Billing.Infrastructure.Migrations;

[DbContext(typeof(BillingDbContext))]
[Migration(CustomerImportSchema.MigrationId)]
public sealed class CustomerImportHistory : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql($"""
        INSERT INTO Modules(Code,Name) VALUES ('customer-import','Customer Import');

        CREATE TABLE CustomerImportBatches (
            CompanyId TEXT NOT NULL,
            Id TEXT NOT NULL PRIMARY KEY,
            ImportType TEXT NOT NULL,
            SourceSystem TEXT NOT NULL,
            FileFingerprint TEXT NOT NULL,
            SourceFileName TEXT NULL,
            Worksheet TEXT NULL,
            MappingFingerprint TEXT NOT NULL,
            PreviewFingerprint TEXT NOT NULL,
            OperationId TEXT NOT NULL,
            RuleVersion TEXT NOT NULL,
            ActorId TEXT NOT NULL,
            CreatedUtc TEXT NOT NULL,
            CompletedUtc TEXT NULL,
            Status TEXT NOT NULL,
            SourceRowCount INTEGER NOT NULL,
            SourceIdentityCount INTEGER NOT NULL,
            Inserted INTEGER NOT NULL,
            Updated INTEGER NOT NULL,
            Unchanged INTEGER NOT NULL,
            Skipped INTEGER NOT NULL,
            Invalid INTEGER NOT NULL,
            Blocked INTEGER NOT NULL,
            Rejected INTEGER NOT NULL,
            Failed INTEGER NOT NULL,
            FailureCode TEXT NULL,
            AuditEventId TEXT NULL,
            InvalidIdentityRowCount INTEGER NOT NULL,
            UNIQUE(CompanyId,Id),
            FOREIGN KEY(CompanyId) REFERENCES Companies(Id) ON DELETE RESTRICT,
            FOREIGN KEY(ActorId) REFERENCES Users(Id) ON DELETE RESTRICT,
            FOREIGN KEY(AuditEventId) REFERENCES AuditEvents(Id) ON DELETE RESTRICT,
            CONSTRAINT CK_CustomerImportBatch CHECK ({CustomerImportSchema.CustomerImportBatchCheck})
        );
        CREATE UNIQUE INDEX UX_ImportBatch_Operation ON CustomerImportBatches(CompanyId,OperationId);
        CREATE INDEX IX_ImportBatch_History ON CustomerImportBatches(CompanyId,CreatedUtc,Id);
        CREATE INDEX IX_ImportBatch_Actor ON CustomerImportBatches(ActorId);
        CREATE UNIQUE INDEX UX_ImportBatch_Audit ON CustomerImportBatches(AuditEventId) WHERE AuditEventId IS NOT NULL;

        CREATE TABLE CustomerImportOutcomes (
            CompanyId TEXT NOT NULL,
            Id TEXT NOT NULL PRIMARY KEY,
            BatchId TEXT NOT NULL,
            SourceSystem TEXT NOT NULL,
            LegacyCompanyCode TEXT NULL,
            LegacyCustomerCode TEXT NULL,
            SourceYear INTEGER NULL,
            SourceRowsJson TEXT NOT NULL,
            CandidateFingerprint TEXT NOT NULL,
            CustomerId TEXT NULL,
            ProposedAction TEXT NOT NULL,
            Outcome TEXT NOT NULL,
            ChangedFieldsJson TEXT NOT NULL,
            ResolutionCategory TEXT NULL,
            ResolutionReason TEXT NULL,
            EvidenceFingerprint TEXT NOT NULL,
            AuditEventId TEXT NULL,
            NormalizedSourceFingerprint TEXT NOT NULL,
            UNIQUE(CompanyId,BatchId,Id),
            FOREIGN KEY(CompanyId,BatchId) REFERENCES CustomerImportBatches(CompanyId,Id) ON DELETE RESTRICT,
            FOREIGN KEY(CompanyId,CustomerId) REFERENCES Customers(CompanyId,Id) ON DELETE RESTRICT,
            FOREIGN KEY(AuditEventId) REFERENCES AuditEvents(Id) ON DELETE RESTRICT,
            CONSTRAINT CK_CustomerImportOutcome CHECK ({CustomerImportSchema.CustomerImportOutcomeCheck})
        );
        CREATE UNIQUE INDEX UX_ImportOutcome_Identity ON CustomerImportOutcomes(CompanyId,BatchId,SourceSystem,LegacyCompanyCode,LegacyCustomerCode) WHERE LegacyCompanyCode IS NOT NULL AND LegacyCustomerCode IS NOT NULL;
        CREATE UNIQUE INDEX UX_ImportOutcome_InvalidSource ON CustomerImportOutcomes(CompanyId,BatchId,SourceRowsJson) WHERE LegacyCompanyCode IS NULL OR LegacyCustomerCode IS NULL;
        CREATE INDEX IX_ImportOutcome_Customer ON CustomerImportOutcomes(CompanyId,CustomerId);
        CREATE UNIQUE INDEX UX_ImportOutcome_SuccessfulCustomer ON CustomerImportOutcomes(CompanyId,BatchId,CustomerId)
            WHERE Outcome IN ('Inserted','Updated','Unchanged');
        CREATE UNIQUE INDEX UX_ImportOutcome_Audit ON CustomerImportOutcomes(AuditEventId) WHERE AuditEventId IS NOT NULL;

        CREATE TABLE LegacyCustomerIdentityMaps (
            CompanyId TEXT NOT NULL,
            Id TEXT NOT NULL PRIMARY KEY,
            SourceSystem TEXT NOT NULL,
            LegacyCompanyCode TEXT NOT NULL,
            LegacyCustomerCode TEXT NOT NULL,
            CustomerId TEXT NOT NULL,
            LastAcceptedYear INTEGER NOT NULL,
            LastAcceptedFingerprint TEXT NOT NULL,
            BatchId TEXT NOT NULL,
            OutcomeId TEXT NOT NULL,
            AcceptedUtc TEXT NOT NULL,
            Status TEXT NOT NULL,
            Version INTEGER NOT NULL,
            UNIQUE(CompanyId,Id),
            FOREIGN KEY(CompanyId,CustomerId) REFERENCES Customers(CompanyId,Id) ON DELETE RESTRICT,
            FOREIGN KEY(CompanyId,BatchId,OutcomeId) REFERENCES CustomerImportOutcomes(CompanyId,BatchId,Id) ON DELETE RESTRICT,
            CONSTRAINT CK_LegacyCustomerIdentityMap CHECK ({CustomerImportSchema.LegacyCustomerIdentityMapCheck})
        );
        CREATE UNIQUE INDEX UX_ImportMap_Identity ON LegacyCustomerIdentityMaps(CompanyId,SourceSystem,LegacyCompanyCode,LegacyCustomerCode);
        CREATE UNIQUE INDEX UX_ImportMap_Customer ON LegacyCustomerIdentityMaps(CompanyId,CustomerId);
        CREATE INDEX IX_ImportMap_AcceptedOutcome ON LegacyCustomerIdentityMaps(CompanyId,BatchId,OutcomeId);

        CREATE TABLE LegacyCustomerFieldBaselines (
            CompanyId TEXT NOT NULL,
            Id TEXT NOT NULL PRIMARY KEY,
            MappingId TEXT NOT NULL,
            BatchId TEXT NOT NULL,
            OutcomeId TEXT NOT NULL,
            CustomerId TEXT NOT NULL,
            SourceYear INTEGER NOT NULL,
            FieldKey TEXT NOT NULL,
            RuleVersion TEXT NOT NULL,
            AddressId TEXT NULL,
            ContactId TEXT NULL,
            SourceValueFingerprint TEXT NOT NULL,
            DestinationValueFingerprint TEXT NOT NULL,
            FOREIGN KEY(CompanyId,MappingId) REFERENCES LegacyCustomerIdentityMaps(CompanyId,Id) ON DELETE RESTRICT,
            FOREIGN KEY(CompanyId,BatchId,OutcomeId) REFERENCES CustomerImportOutcomes(CompanyId,BatchId,Id) ON DELETE RESTRICT,
            FOREIGN KEY(CompanyId,CustomerId,AddressId) REFERENCES CustomerAddresses(CompanyId,CustomerId,Id) ON DELETE RESTRICT,
            FOREIGN KEY(CompanyId,CustomerId,ContactId) REFERENCES CustomerContacts(CompanyId,CustomerId,Id) ON DELETE RESTRICT,
            CONSTRAINT CK_LegacyCustomerFieldBaseline CHECK ({CustomerImportSchema.LegacyCustomerFieldBaselineCheck})
        );
        CREATE UNIQUE INDEX UX_ImportBaseline_Field ON LegacyCustomerFieldBaselines(CompanyId,MappingId,BatchId,FieldKey);
        CREATE INDEX IX_ImportBaseline_Outcome ON LegacyCustomerFieldBaselines(CompanyId,BatchId,OutcomeId);
        CREATE INDEX IX_ImportBaseline_Address ON LegacyCustomerFieldBaselines(CompanyId,CustomerId,AddressId);
        CREATE INDEX IX_ImportBaseline_Contact ON LegacyCustomerFieldBaselines(CompanyId,CustomerId,ContactId);

        CREATE TRIGGER ImportBatch_Insert BEFORE INSERT ON CustomerImportBatches
        WHEN NEW.Status<>'Pending' OR EXISTS (
            SELECT 1 FROM CustomerImportBatches b WHERE b.Id=NEW.Id OR
                (b.CompanyId=NEW.CompanyId AND b.OperationId=NEW.OperationId))
        BEGIN SELECT RAISE(ABORT,'Create a new pending import batch'); END;

        CREATE TRIGGER ImportBatch_Update BEFORE UPDATE ON CustomerImportBatches
        WHEN OLD.Status<>'Pending' OR NEW.Status='Pending'
          OR NEW.Id IS NOT OLD.Id
          OR NEW.CompanyId IS NOT OLD.CompanyId
          OR NEW.ImportType IS NOT OLD.ImportType
          OR NEW.SourceSystem IS NOT OLD.SourceSystem
          OR NEW.FileFingerprint IS NOT OLD.FileFingerprint
          OR NEW.SourceFileName IS NOT OLD.SourceFileName
          OR NEW.Worksheet IS NOT OLD.Worksheet
          OR NEW.MappingFingerprint IS NOT OLD.MappingFingerprint
          OR NEW.PreviewFingerprint IS NOT OLD.PreviewFingerprint
          OR NEW.OperationId IS NOT OLD.OperationId
          OR NEW.RuleVersion IS NOT OLD.RuleVersion
          OR NEW.ActorId IS NOT OLD.ActorId
          OR NEW.CreatedUtc IS NOT OLD.CreatedUtc
          OR NEW.SourceRowCount IS NOT OLD.SourceRowCount
          OR NEW.SourceIdentityCount IS NOT OLD.SourceIdentityCount
          OR NEW.InvalidIdentityRowCount IS NOT OLD.InvalidIdentityRowCount
          OR NOT EXISTS (SELECT 1 FROM AuditEvents a WHERE a.Id=NEW.AuditEventId AND a.CompanyId=NEW.CompanyId
              AND a.ActorUserId=NEW.ActorId AND a.RecordType='CustomerImportBatch' AND lower(a.RecordId)=lower(NEW.Id))
          OR EXISTS (SELECT 1 FROM CustomerImportBatches b WHERE b.Id<>OLD.Id AND b.AuditEventId=NEW.AuditEventId)
          OR NEW.Inserted<>(SELECT count(*) FROM CustomerImportOutcomes WHERE CompanyId=NEW.CompanyId AND BatchId=NEW.Id AND Outcome='Inserted')
          OR NEW.Updated<>(SELECT count(*) FROM CustomerImportOutcomes WHERE CompanyId=NEW.CompanyId AND BatchId=NEW.Id AND Outcome='Updated')
          OR NEW.Unchanged<>(SELECT count(*) FROM CustomerImportOutcomes WHERE CompanyId=NEW.CompanyId AND BatchId=NEW.Id AND Outcome='Unchanged')
          OR NEW.Skipped<>(SELECT count(*) FROM CustomerImportOutcomes WHERE CompanyId=NEW.CompanyId AND BatchId=NEW.Id AND Outcome='Skipped')
          OR NEW.Invalid<>(SELECT count(*) FROM CustomerImportOutcomes WHERE CompanyId=NEW.CompanyId AND BatchId=NEW.Id AND Outcome='Invalid')
          OR NEW.Blocked<>(SELECT count(*) FROM CustomerImportOutcomes WHERE CompanyId=NEW.CompanyId AND BatchId=NEW.Id AND Outcome='Blocked')
          OR NEW.Rejected<>(SELECT count(*) FROM CustomerImportOutcomes WHERE CompanyId=NEW.CompanyId AND BatchId=NEW.Id AND Outcome='Rejected')
          OR NEW.Failed<>(SELECT count(*) FROM CustomerImportOutcomes WHERE CompanyId=NEW.CompanyId AND BatchId=NEW.Id AND Outcome='Failed')
          OR (NEW.Status='Completed' AND (
                NEW.InvalidIdentityRowCount<>(SELECT count(*) FROM CustomerImportOutcomes WHERE CompanyId=NEW.CompanyId AND BatchId=NEW.Id
                    AND (LegacyCompanyCode IS NULL OR LegacyCustomerCode IS NULL))))
        BEGIN SELECT RAISE(ABORT,'Import batch completion evidence does not agree'); END;

        CREATE TRIGGER ImportBatch_NoDelete BEFORE DELETE ON CustomerImportBatches
        BEGIN SELECT RAISE(ABORT,'Import batches are retained'); END;

        CREATE TRIGGER ImportOutcome_Insert BEFORE INSERT ON CustomerImportOutcomes
        WHEN NOT EXISTS (SELECT 1 FROM CustomerImportBatches b WHERE b.CompanyId=NEW.CompanyId AND b.Id=NEW.BatchId
              AND b.SourceSystem=NEW.SourceSystem AND b.Status='Pending')
          OR (NEW.AuditEventId IS NOT NULL AND NOT EXISTS (
              SELECT 1 FROM AuditEvents a JOIN CustomerImportBatches b ON b.CompanyId=a.CompanyId
              WHERE a.Id=NEW.AuditEventId AND b.Id=NEW.BatchId AND b.CompanyId=NEW.CompanyId AND a.ActorUserId=b.ActorId
                AND a.RecordType='CustomerImportOutcome' AND lower(a.RecordId)=lower(NEW.Id)))
          OR EXISTS (SELECT 1 FROM CustomerImportOutcomes o WHERE o.Id=NEW.Id OR o.AuditEventId=NEW.AuditEventId OR
              (o.CompanyId=NEW.CompanyId AND o.BatchId=NEW.BatchId AND
               ((NEW.Outcome IN ('Inserted','Updated','Unchanged') AND o.Outcome IN ('Inserted','Updated','Unchanged')
                 AND o.CustomerId=NEW.CustomerId)
                OR (NEW.LegacyCompanyCode IS NOT NULL AND NEW.LegacyCustomerCode IS NOT NULL
                 AND o.SourceSystem=NEW.SourceSystem AND o.LegacyCompanyCode=NEW.LegacyCompanyCode AND o.LegacyCustomerCode=NEW.LegacyCustomerCode)
                OR ((NEW.LegacyCompanyCode IS NULL OR NEW.LegacyCustomerCode IS NULL)
                 AND (o.LegacyCompanyCode IS NULL OR o.LegacyCustomerCode IS NULL) AND o.SourceRowsJson=NEW.SourceRowsJson))))
        BEGIN SELECT RAISE(ABORT,'Import outcome requires a pending batch and unused source identity'); END;

        CREATE TRIGGER ImportOutcome_NoUpdate BEFORE UPDATE ON CustomerImportOutcomes
        BEGIN SELECT RAISE(ABORT,'Import outcomes are immutable'); END;

        CREATE TRIGGER ImportOutcome_NoDelete BEFORE DELETE ON CustomerImportOutcomes
        BEGIN SELECT RAISE(ABORT,'Import outcomes are retained'); END;

        CREATE TRIGGER ImportMap_Insert BEFORE INSERT ON LegacyCustomerIdentityMaps
        WHEN NEW.Version<>1 OR NOT EXISTS (
            SELECT 1 FROM CustomerImportOutcomes o JOIN CustomerImportBatches b ON b.CompanyId=o.CompanyId AND b.Id=o.BatchId
            WHERE o.CompanyId=NEW.CompanyId AND o.BatchId=NEW.BatchId AND o.Id=NEW.OutcomeId AND b.Status='Completed'
              AND o.SourceSystem=NEW.SourceSystem AND o.LegacyCompanyCode=NEW.LegacyCompanyCode
              AND o.LegacyCustomerCode=NEW.LegacyCustomerCode AND o.CustomerId=NEW.CustomerId
              AND o.SourceYear=NEW.LastAcceptedYear AND o.NormalizedSourceFingerprint=NEW.LastAcceptedFingerprint
              AND o.Outcome IN ('Inserted','Updated','Unchanged')
              AND datetime(NEW.AcceptedUtc)>=datetime(b.CompletedUtc))
          OR EXISTS (SELECT 1 FROM LegacyCustomerIdentityMaps m WHERE m.Id=NEW.Id OR
              (m.CompanyId=NEW.CompanyId AND (m.CustomerId=NEW.CustomerId OR
                (m.SourceSystem=NEW.SourceSystem AND m.LegacyCompanyCode=NEW.LegacyCompanyCode AND m.LegacyCustomerCode=NEW.LegacyCustomerCode))))
        BEGIN SELECT RAISE(ABORT,'Legacy mapping requires an unused identity and completed import evidence'); END;

        CREATE TRIGGER ImportMap_Update BEFORE UPDATE ON LegacyCustomerIdentityMaps
        WHEN NEW.Id<>OLD.Id OR NEW.CompanyId<>OLD.CompanyId OR NEW.SourceSystem<>OLD.SourceSystem
          OR NEW.LegacyCompanyCode<>OLD.LegacyCompanyCode OR NEW.LegacyCustomerCode<>OLD.LegacyCustomerCode
          OR NEW.CustomerId<>OLD.CustomerId OR NEW.Version<>OLD.Version+1
          OR NEW.LastAcceptedYear<OLD.LastAcceptedYear OR datetime(NEW.AcceptedUtc)<datetime(OLD.AcceptedUtc)
          OR NEW.BatchId=OLD.BatchId OR NOT EXISTS (
            SELECT 1 FROM CustomerImportOutcomes o JOIN CustomerImportBatches b ON b.CompanyId=o.CompanyId AND b.Id=o.BatchId
            WHERE o.CompanyId=NEW.CompanyId AND o.BatchId=NEW.BatchId AND o.Id=NEW.OutcomeId AND b.Status='Completed'
              AND o.SourceSystem=NEW.SourceSystem AND o.LegacyCompanyCode=NEW.LegacyCompanyCode
              AND o.LegacyCustomerCode=NEW.LegacyCustomerCode AND o.CustomerId=NEW.CustomerId
              AND o.SourceYear=NEW.LastAcceptedYear AND o.NormalizedSourceFingerprint=NEW.LastAcceptedFingerprint
              AND o.Outcome IN ('Inserted','Updated','Unchanged')
              AND datetime(NEW.AcceptedUtc)>=datetime(b.CompletedUtc))
          OR EXISTS (SELECT 1 FROM LegacyCustomerFieldBaselines f WHERE f.CompanyId=NEW.CompanyId AND f.MappingId=NEW.Id AND f.BatchId=NEW.BatchId)
          OR (NEW.LastAcceptedYear=OLD.LastAcceptedYear AND NEW.LastAcceptedFingerprint<>OLD.LastAcceptedFingerprint
              AND NOT EXISTS (SELECT 1 FROM CustomerImportOutcomes o WHERE o.Id=NEW.OutcomeId AND o.ResolutionReason IS NOT NULL))
        BEGIN SELECT RAISE(ABORT,'Legacy mapping identity and accepted source history are protected'); END;

        CREATE TRIGGER ImportMap_NoDelete BEFORE DELETE ON LegacyCustomerIdentityMaps
        BEGIN SELECT RAISE(ABORT,'Legacy mappings are retained'); END;

        CREATE TRIGGER ImportBaseline_Insert BEFORE INSERT ON LegacyCustomerFieldBaselines
        WHEN NOT EXISTS (SELECT 1 FROM LegacyCustomerIdentityMaps m WHERE m.CompanyId=NEW.CompanyId AND m.Id=NEW.MappingId
               AND m.CustomerId=NEW.CustomerId AND m.BatchId=NEW.BatchId AND m.OutcomeId=NEW.OutcomeId AND m.LastAcceptedYear=NEW.SourceYear)
          OR EXISTS (SELECT 1 FROM LegacyCustomerFieldBaselines f WHERE f.Id=NEW.Id OR
               (f.CompanyId=NEW.CompanyId AND f.MappingId=NEW.MappingId AND f.BatchId=NEW.BatchId AND f.FieldKey=NEW.FieldKey))
        BEGIN SELECT RAISE(ABORT,'Field baseline requires the matching accepted import and unused field key'); END;

        CREATE TRIGGER ImportBaseline_NoUpdate BEFORE UPDATE ON LegacyCustomerFieldBaselines
        BEGIN SELECT RAISE(ABORT,'Accepted field baselines are immutable'); END;

        CREATE TRIGGER ImportBaseline_NoDelete BEFORE DELETE ON LegacyCustomerFieldBaselines
        BEGIN SELECT RAISE(ABORT,'Accepted field baselines are retained'); END;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Customer import history downgrades require a separately authorized recovery.");
}
