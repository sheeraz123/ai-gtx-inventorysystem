using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GTS.Billing.Infrastructure.Migrations;

[DbContext(typeof(BillingDbContext))]
[Migration("20261124000200_CustomerLedger")]
public sealed class CustomerLedger : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO Modules (Code,Name) VALUES ('customer-ledger','Customer Ledger');
        CREATE TABLE CustomerLedgerEntries (
            Id TEXT NOT NULL PRIMARY KEY,
            CompanyId TEXT NOT NULL, CustomerId TEXT NOT NULL, FinancialYearId TEXT NOT NULL,
            Source TEXT NOT NULL, DocumentId TEXT NOT NULL, OriginalId TEXT,
            EffectiveDate TEXT NOT NULL, CutoffDate TEXT, PostedUtc TEXT NOT NULL, ActorId TEXT NOT NULL,
            DebitMinor INTEGER NOT NULL, CreditMinor INTEGER NOT NULL,
            Reference TEXT NOT NULL, Basis TEXT NOT NULL, Notes TEXT NOT NULL,
            FOREIGN KEY (CompanyId, CustomerId) REFERENCES Customers (CompanyId, Id) ON DELETE RESTRICT,
            FOREIGN KEY (CompanyId, FinancialYearId) REFERENCES FinancialYears (CompanyId, Id) ON DELETE RESTRICT,
            FOREIGN KEY (ActorId) REFERENCES Users (Id) ON DELETE RESTRICT,
            FOREIGN KEY (OriginalId) REFERENCES CustomerLedgerEntries (Id) ON DELETE RESTRICT,
            CONSTRAINT CK_CustomerLedger_Amounts CHECK (typeof(DebitMinor)='integer' AND typeof(CreditMinor)='integer' AND
                   DebitMinor>=0 AND CreditMinor>=0 AND (DebitMinor=0 OR CreditMinor=0)),
            CONSTRAINT CK_CustomerLedger_Source CHECK ((Source='Opening' AND OriginalId IS NULL AND CutoffDate IS NOT NULL AND
                    length(Basis)>0 AND (DebitMinor>0 OR CreditMinor>0)) OR
                   (Source='Invoice' AND OriginalId IS NULL AND CutoffDate IS NULL AND CreditMinor=0) OR
                   (Source IN ('InvoiceReversal','OpeningReversal') AND OriginalId IS NOT NULL AND CutoffDate IS NULL))
        );
        CREATE UNIQUE INDEX UX_CustomerLedger_Event ON CustomerLedgerEntries (CompanyId, Source, DocumentId);
        CREATE UNIQUE INDEX UX_CustomerLedger_Reversal ON CustomerLedgerEntries (OriginalId) WHERE OriginalId IS NOT NULL;
        CREATE INDEX IX_CustomerLedger_Chronology ON CustomerLedgerEntries
            (CompanyId, CustomerId, EffectiveDate, PostedUtc, Id);
        CREATE INDEX IX_CustomerLedgerEntries_ActorId ON CustomerLedgerEntries (ActorId);
        CREATE INDEX IX_CustomerLedgerEntries_CompanyId_FinancialYearId ON CustomerLedgerEntries (CompanyId, FinancialYearId);
        CREATE TRIGGER CustomerLedger_NoUpdate BEFORE UPDATE ON CustomerLedgerEntries
        BEGIN SELECT RAISE(ABORT, 'Posted customer ledger entries are immutable'); END;
        CREATE TRIGGER CustomerLedger_NoDelete BEFORE DELETE ON CustomerLedgerEntries
        BEGIN SELECT RAISE(ABORT, 'Posted customer ledger entries are immutable'); END;
        CREATE TRIGGER CustomerLedger_FinancialYearBoundaries BEFORE UPDATE OF Start, End ON FinancialYears
        WHEN (OLD.Start<>NEW.Start OR OLD.End<>NEW.End) AND EXISTS (
            SELECT 1 FROM CustomerLedgerEntries entry WHERE entry.CompanyId=OLD.CompanyId AND entry.FinancialYearId=OLD.Id)
        BEGIN SELECT RAISE(ABORT, 'A posted customer ledger fixes the financial year boundaries'); END;
        CREATE TRIGGER CustomerLedger_Validate BEFORE INSERT ON CustomerLedgerEntries
        BEGIN
            SELECT RAISE(ABORT, 'A posted customer ledger entry cannot be replaced')
            WHERE EXISTS (SELECT 1 FROM CustomerLedgerEntries existing
                WHERE existing.Id=NEW.Id OR
                    (existing.CompanyId=NEW.CompanyId AND existing.Source=NEW.Source AND existing.DocumentId=NEW.DocumentId) OR
                    existing.OriginalId=NEW.OriginalId);
            SELECT RAISE(ABORT, 'An open financial year is required')
            WHERE NOT EXISTS (SELECT 1 FROM FinancialYears y WHERE y.CompanyId=NEW.CompanyId
                AND y.Id=NEW.FinancialYearId AND y.Status='Open' AND NEW.EffectiveDate BETWEEN y.Start AND y.End
                AND (NEW.Source<>'Opening' OR
                    (NEW.EffectiveDate=y.Start AND NEW.CutoffDate=date(y.Start,'-1 day'))));
            SELECT RAISE(ABORT, 'An authoritative opening already exists')
            WHERE NEW.Source='Opening' AND EXISTS (
                SELECT 1 FROM CustomerLedgerEntries original WHERE original.CompanyId=NEW.CompanyId
                    AND original.CustomerId=NEW.CustomerId AND original.FinancialYearId=NEW.FinancialYearId
                    AND original.Source='Opening' AND NOT EXISTS (
                        SELECT 1 FROM CustomerLedgerEntries reversal WHERE reversal.OriginalId=original.Id));
            SELECT RAISE(ABORT, 'Posting overlaps an opening balance cutoff')
            WHERE EXISTS (
                SELECT 1 FROM CustomerLedgerEntries prior WHERE prior.CompanyId=NEW.CompanyId
                    AND prior.CustomerId=NEW.CustomerId AND (
                        (NEW.Source='Opening' AND prior.EffectiveDate<NEW.EffectiveDate
                         AND prior.Source IN ('Invoice','InvoiceReversal')) OR
                        (prior.Source='Opening' AND prior.EffectiveDate<>NEW.EffectiveDate
                         AND (NEW.Source='Opening' OR NEW.EffectiveDate<prior.EffectiveDate)
                         AND NOT EXISTS (SELECT 1 FROM CustomerLedgerEntries reversal WHERE reversal.OriginalId=prior.Id))));
            SELECT RAISE(ABORT, 'Invoice source does not match the ledger scope')
            WHERE NEW.Source='Invoice' AND NOT EXISTS (
                SELECT 1 FROM SalesInvoices invoice WHERE invoice.Id=NEW.DocumentId AND invoice.CompanyId=NEW.CompanyId
                    AND invoice.CustomerId=NEW.CustomerId AND invoice.FinancialYearId=NEW.FinancialYearId
                    AND invoice.Date=NEW.EffectiveDate);
            SELECT RAISE(ABORT, 'Invalid reversal')
            WHERE NEW.OriginalId IS NOT NULL AND NOT EXISTS (
                SELECT 1 FROM CustomerLedgerEntries original WHERE original.Id=NEW.OriginalId
                    AND original.CompanyId=NEW.CompanyId AND original.CustomerId=NEW.CustomerId
                    AND original.FinancialYearId=NEW.FinancialYearId AND NEW.DocumentId=original.DocumentId
                    AND NEW.Source=original.Source || 'Reversal' AND NEW.Reference=original.Reference
                    AND NEW.EffectiveDate>=original.EffectiveDate
                    AND (NEW.Source<>'OpeningReversal' OR NEW.EffectiveDate=original.EffectiveDate)
                    AND NEW.DebitMinor=original.CreditMinor AND NEW.CreditMinor=original.DebitMinor);
        END;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Downgrading would discard authoritative customer ledger history.");
}
