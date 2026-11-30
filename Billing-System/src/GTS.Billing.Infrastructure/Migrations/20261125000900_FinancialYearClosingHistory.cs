using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GTS.Billing.Infrastructure.Migrations;

[DbContext(typeof(BillingDbContext))]
[Migration("20261125000900_FinancialYearClosingHistory")]
public sealed class FinancialYearClosingHistory : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql($"""
        CREATE TABLE FinancialYearLifecycleOperations (
            Id TEXT NOT NULL PRIMARY KEY,
            CompanyId TEXT NOT NULL,
            FinancialYearId TEXT NOT NULL,
            Kind TEXT NOT NULL,
            CloseRevision INTEGER NULL,
            OriginalCloseId TEXT NULL,
            ExpectedYearVersion INTEGER NOT NULL,
            ResultingYearVersion INTEGER NOT NULL,
            ActorId TEXT NOT NULL REFERENCES Users(Id) ON DELETE RESTRICT,
            AuditEventId TEXT NOT NULL REFERENCES AuditEvents(Id) ON DELETE RESTRICT,
            PostedUtc TEXT NOT NULL,
            Cutoff TEXT NOT NULL,
            BusinessDate TEXT NOT NULL,
            ReadinessEvidence TEXT NULL,
            AcknowledgmentEvidence TEXT NULL,
            ReopenReason TEXT NULL,
            LedgerBalanceMinor INTEGER NULL,
            DebitBalanceMinor INTEGER NULL,
            CreditBalanceMinor INTEGER NULL,
            InvoiceOutstandingMinor INTEGER NULL,
            OpeningMinor INTEGER NULL,
            AdjustmentMinor INTEGER NULL,
            ReceiptAdvanceMinor INTEGER NULL,
            ReconciliationDifferenceMinor INTEGER NULL,
            PositionCount INTEGER NOT NULL,
            ResultJson TEXT NOT NULL,
            UNIQUE(CompanyId,FinancialYearId,Id),
            FOREIGN KEY(CompanyId,FinancialYearId) REFERENCES FinancialYears(CompanyId,Id) ON DELETE RESTRICT,
            FOREIGN KEY(CompanyId,FinancialYearId,OriginalCloseId)
                REFERENCES FinancialYearLifecycleOperations(CompanyId,FinancialYearId,Id) ON DELETE RESTRICT,
            CONSTRAINT CK_YearLifecycle_Operation CHECK ({FinancialYearClosingSchema.OperationCheck})
        );
        CREATE UNIQUE INDEX IX_FinancialYearLifecycleOperations_CompanyId_FinancialYearId_CloseRevision
            ON FinancialYearLifecycleOperations(CompanyId,FinancialYearId,CloseRevision) WHERE CloseRevision IS NOT NULL;
        CREATE UNIQUE INDEX IX_FinancialYearLifecycleOperations_OriginalCloseId
            ON FinancialYearLifecycleOperations(OriginalCloseId) WHERE OriginalCloseId IS NOT NULL;
        CREATE UNIQUE INDEX IX_FinancialYearLifecycleOperations_AuditEventId ON FinancialYearLifecycleOperations(AuditEventId);
        CREATE INDEX IX_FinancialYearLifecycleOperations_ActorId ON FinancialYearLifecycleOperations(ActorId);
        CREATE INDEX IX_FinancialYearLifecycleOperations_CompanyId_FinancialYearId_OriginalCloseId
            ON FinancialYearLifecycleOperations(CompanyId,FinancialYearId,OriginalCloseId);
        CREATE INDEX IX_YearLifecycle_History ON FinancialYearLifecycleOperations(CompanyId,FinancialYearId,PostedUtc,Id);

        -- Positions are staged first on the same foreign-key-enabled transaction.
        -- Inserting the operation seals the set. Committing positions without their operation fails the deferred FK.
        CREATE TABLE FinancialYearClosingPositions (
            CompanyId TEXT NOT NULL,
            FinancialYearId TEXT NOT NULL,
            OperationId TEXT NOT NULL,
            CustomerId TEXT NOT NULL,
            LedgerBalanceMinor INTEGER NOT NULL,
            InvoiceOutstandingMinor INTEGER NOT NULL,
            OpeningMinor INTEGER NOT NULL,
            AdjustmentMinor INTEGER NOT NULL,
            ReceiptAdvanceMinor INTEGER NOT NULL,
            ReconciliationDifferenceMinor INTEGER NOT NULL,
            PRIMARY KEY(CompanyId,FinancialYearId,OperationId,CustomerId),
            FOREIGN KEY(CompanyId,CustomerId) REFERENCES Customers(CompanyId,Id) ON DELETE RESTRICT,
            FOREIGN KEY(CompanyId,FinancialYearId,OperationId)
                REFERENCES FinancialYearLifecycleOperations(CompanyId,FinancialYearId,Id)
                ON DELETE RESTRICT DEFERRABLE INITIALLY DEFERRED,
            CONSTRAINT CK_YearClosingPosition_Amounts CHECK ({FinancialYearClosingSchema.PositionCheck})
        );
        CREATE INDEX IX_FinancialYearClosingPositions_CompanyId_CustomerId ON FinancialYearClosingPositions(CompanyId,CustomerId);

        CREATE TRIGGER YearClosingPosition_Insert BEFORE INSERT ON FinancialYearClosingPositions
        WHEN EXISTS (SELECT 1 FROM FinancialYearLifecycleOperations o WHERE o.Id=NEW.OperationId)
          OR EXISTS (SELECT 1 FROM FinancialYearClosingPositions p WHERE p.CompanyId=NEW.CompanyId
              AND p.FinancialYearId=NEW.FinancialYearId AND p.OperationId=NEW.OperationId AND p.CustomerId=NEW.CustomerId)
        BEGIN SELECT RAISE(ABORT,'Closing positions cannot replace rows or extend finalized history'); END;
        CREATE TRIGGER YearClosingPosition_NoUpdate BEFORE UPDATE ON FinancialYearClosingPositions
        BEGIN SELECT RAISE(ABORT,'Closing positions are immutable'); END;
        CREATE TRIGGER YearClosingPosition_NoDelete BEFORE DELETE ON FinancialYearClosingPositions
        BEGIN SELECT RAISE(ABORT,'Closing positions are immutable'); END;

        CREATE TRIGGER YearLifecycle_Insert BEFORE INSERT ON FinancialYearLifecycleOperations
        BEGIN
            SELECT RAISE(ABORT,'Financial year lifecycle history cannot be replaced') WHERE EXISTS (
                SELECT 1 FROM FinancialYearLifecycleOperations o WHERE o.Id=NEW.Id OR o.AuditEventId=NEW.AuditEventId
                    OR o.OriginalCloseId=NEW.OriginalCloseId OR (o.CompanyId=NEW.CompanyId
                        AND o.FinancialYearId=NEW.FinancialYearId AND o.CloseRevision=NEW.CloseRevision));
            SELECT RAISE(ABORT,'Financial year lifecycle scope, state or audit mismatch') WHERE NOT EXISTS (
                SELECT 1 FROM FinancialYears y JOIN AuditEvents a ON a.Id=NEW.AuditEventId
                WHERE y.CompanyId=NEW.CompanyId AND y.Id=NEW.FinancialYearId AND y.End=NEW.Cutoff
                    AND y.Version=NEW.ResultingYearVersion AND y.IsCurrent=0
                    AND y.Status=CASE NEW.Kind WHEN 'Close' THEN 'Closed' ELSE 'Open' END
                    AND a.CompanyId=NEW.CompanyId AND a.ActorUserId=NEW.ActorId AND a.ActorKind='User'
                    AND a.RecordType='FinancialYear' AND lower(a.RecordId)=lower(NEW.FinancialYearId)
                    AND a.Action=CASE NEW.Kind WHEN 'Close' THEN 'FormallyClosed' ELSE 'Reopened' END);
            SELECT RAISE(ABORT,'Reopening must reference the active formal close') WHERE NEW.Kind='Reopen'
                AND NEW.OriginalCloseId IS NOT (
                    SELECT c.Id FROM FinancialYearLifecycleOperations c
                    WHERE c.CompanyId=NEW.CompanyId AND c.FinancialYearId=NEW.FinancialYearId AND c.Kind='Close'
                        AND NOT EXISTS (SELECT 1 FROM FinancialYearLifecycleOperations r WHERE r.OriginalCloseId=c.Id)
                    ORDER BY c.CloseRevision DESC LIMIT 1);
            SELECT RAISE(ABORT,'Formal close revision is invalid') WHERE NEW.Kind='Close' AND (
                NEW.CloseRevision <> 1 + coalesce((SELECT max(c.CloseRevision) FROM FinancialYearLifecycleOperations c
                    WHERE c.CompanyId=NEW.CompanyId AND c.FinancialYearId=NEW.FinancialYearId),0)
                OR EXISTS (SELECT 1 FROM FinancialYearLifecycleOperations c
                    WHERE c.CompanyId=NEW.CompanyId AND c.FinancialYearId=NEW.FinancialYearId AND c.Kind='Close'
                        AND NOT EXISTS (SELECT 1 FROM FinancialYearLifecycleOperations r WHERE r.OriginalCloseId=c.Id)));
            SELECT RAISE(ABORT,'Closing position totals do not match the finalized operation') WHERE NOT EXISTS (
                SELECT count(*) FROM FinancialYearClosingPositions p WHERE p.CompanyId=NEW.CompanyId
                    AND p.FinancialYearId=NEW.FinancialYearId AND p.OperationId=NEW.Id
                HAVING count(*)=NEW.PositionCount AND (NEW.Kind='Reopen' OR (
                    coalesce(sum(p.LedgerBalanceMinor),0)=NEW.LedgerBalanceMinor
                    AND coalesce(sum(CASE WHEN p.LedgerBalanceMinor>0 THEN p.LedgerBalanceMinor ELSE 0 END),0)=NEW.DebitBalanceMinor
                    AND coalesce(sum(CASE WHEN p.LedgerBalanceMinor<0 THEN -p.LedgerBalanceMinor ELSE 0 END),0)=NEW.CreditBalanceMinor
                    AND coalesce(sum(p.InvoiceOutstandingMinor),0)=NEW.InvoiceOutstandingMinor
                    AND coalesce(sum(p.OpeningMinor),0)=NEW.OpeningMinor
                    AND coalesce(sum(p.AdjustmentMinor),0)=NEW.AdjustmentMinor
                    AND coalesce(sum(p.ReceiptAdvanceMinor),0)=NEW.ReceiptAdvanceMinor
                    AND coalesce(sum(p.ReconciliationDifferenceMinor),0)=NEW.ReconciliationDifferenceMinor)));
        END;
        CREATE TRIGGER YearLifecycle_NoUpdate BEFORE UPDATE ON FinancialYearLifecycleOperations
        BEGIN SELECT RAISE(ABORT,'Financial year lifecycle history is immutable'); END;
        CREATE TRIGGER YearLifecycle_NoDelete BEFORE DELETE ON FinancialYearLifecycleOperations
        BEGIN SELECT RAISE(ABORT,'Financial year lifecycle history is immutable'); END;

        CREATE TRIGGER FinancialYear_FormalHistoryUpdate BEFORE UPDATE OF Id,CompanyId,Start,End ON FinancialYears
        WHEN (OLD.Id<>NEW.Id OR OLD.CompanyId<>NEW.CompanyId OR OLD.Start<>NEW.Start OR OLD.End<>NEW.End)
          AND EXISTS (SELECT 1 FROM FinancialYearLifecycleOperations o WHERE o.FinancialYearId=OLD.Id AND o.Kind='Close')
        BEGIN SELECT RAISE(ABORT,'Formal closing history fixes financial year identity and dates'); END;
        CREATE TRIGGER FinancialYear_FormalHistoryDelete BEFORE DELETE ON FinancialYears
        WHEN EXISTS (SELECT 1 FROM FinancialYearLifecycleOperations o WHERE o.FinancialYearId=OLD.Id AND o.Kind='Close')
        BEGIN SELECT RAISE(ABORT,'Financial years with formal closing history cannot be deleted'); END;
        CREATE TRIGGER FinancialYear_FormalHistoryReplace BEFORE INSERT ON FinancialYears
        WHEN EXISTS (SELECT 1 FROM FinancialYears y JOIN FinancialYearLifecycleOperations o ON o.FinancialYearId=y.Id
            WHERE o.Kind='Close' AND (y.Id=NEW.Id OR (y.CompanyId=NEW.CompanyId AND
                (y.Code=NEW.Code OR y.Start=NEW.Start OR (y.IsCurrent=1 AND NEW.IsCurrent=1)))))
        BEGIN SELECT RAISE(ABORT,'Financial years with formal closing history cannot be replaced'); END;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Financial year closing history cannot be removed by downgrade.");
}
