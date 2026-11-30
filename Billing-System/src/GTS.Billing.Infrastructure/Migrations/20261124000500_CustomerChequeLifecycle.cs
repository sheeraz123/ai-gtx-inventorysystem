using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GTS.Billing.Infrastructure.Migrations;

[DbContext(typeof(BillingDbContext))]
[Migration("20261124000500_CustomerChequeLifecycle")]
public sealed class CustomerChequeLifecycle : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO Modules (Code,Name) VALUES ('customer-cheque','Customer Cheques');
        CREATE TABLE CustomerChequeEvents (
            Id TEXT NOT NULL PRIMARY KEY, CompanyId TEXT NOT NULL, PaymentId TEXT NOT NULL, FinancialYearId TEXT NOT NULL,
            Step INTEGER NOT NULL, Kind TEXT NOT NULL, EffectiveDate TEXT NOT NULL, BankReference TEXT NOT NULL,
            Reason TEXT NOT NULL, ActorId TEXT NOT NULL, PostedUtc TEXT NOT NULL,
            FOREIGN KEY (PaymentId) REFERENCES CustomerReceiptPayments(Id) ON DELETE RESTRICT,
            FOREIGN KEY (CompanyId,FinancialYearId) REFERENCES FinancialYears(CompanyId,Id) ON DELETE RESTRICT,
            FOREIGN KEY (ActorId) REFERENCES Users(Id) ON DELETE RESTRICT,
            CONSTRAINT CK_ChequeEvent_Transition CHECK ((Step=1 AND Kind IN ('Cleared','Bounced','Cancelled')) OR (Step=2 AND Kind='Returned')),
            CONSTRAINT CK_ChequeEvent_Evidence CHECK ((Kind='Cleared' AND length(trim(BankReference))>0) OR
                (Kind<>'Cleared' AND length(trim(Reason))>0))
        );
        CREATE UNIQUE INDEX IX_CustomerChequeEvents_CompanyId_PaymentId_Step ON CustomerChequeEvents(CompanyId,PaymentId,Step);
        CREATE INDEX IX_CustomerChequeEvents_PaymentId ON CustomerChequeEvents(PaymentId);
        CREATE INDEX IX_CustomerChequeEvents_CompanyId_FinancialYearId ON CustomerChequeEvents(CompanyId,FinancialYearId);
        CREATE INDEX IX_CustomerChequeEvents_ActorId ON CustomerChequeEvents(ActorId);
        CREATE TRIGGER CustomerChequeEvents_NoUpdate BEFORE UPDATE ON CustomerChequeEvents
        BEGIN SELECT RAISE(ABORT,'Recorded cheque events are immutable'); END;
        CREATE TRIGGER CustomerChequeEvents_NoDelete BEFORE DELETE ON CustomerChequeEvents
        BEGIN SELECT RAISE(ABORT,'Recorded cheque events are retained'); END;
        CREATE TRIGGER CustomerChequeEvents_Validate BEFORE INSERT ON CustomerChequeEvents
        BEGIN
            SELECT RAISE(ABORT,'Invalid cheque event or transition')
            WHERE EXISTS (SELECT 1 FROM CustomerChequeEvents prior WHERE prior.Id=NEW.Id OR
                prior.CompanyId=NEW.CompanyId AND prior.PaymentId=NEW.PaymentId AND prior.Step=NEW.Step)
            OR NOT EXISTS (
                SELECT 1 FROM CustomerReceiptPayments p JOIN CustomerReceipts r
                    ON r.CompanyId=p.CompanyId AND r.DraftId=p.ReceiptId
                JOIN FinancialYears y ON y.CompanyId=p.CompanyId AND y.Id=NEW.FinancialYearId
                WHERE p.Id=NEW.PaymentId AND p.CompanyId=NEW.CompanyId AND p.Mode='Cheque'
                    AND p.RecognitionPolicy='AfterClearance' AND y.Status='Open'
                    AND NEW.EffectiveDate BETWEEN y.Start AND y.End AND NEW.EffectiveDate>=r.Date
                    AND (NEW.Kind<>'Cleared' OR NEW.EffectiveDate>=p.ChequeDate AND NEW.EffectiveDate>=p.EffectiveDate)
                    AND (NEW.Kind<>'Returned' OR EXISTS (
                        SELECT 1 FROM CustomerChequeEvents cleared
                        WHERE cleared.CompanyId=NEW.CompanyId AND cleared.PaymentId=NEW.PaymentId
                            AND cleared.Kind='Cleared' AND cleared.EffectiveDate<=NEW.EffectiveDate)));
        END;
        CREATE TRIGGER CustomerChequeEvents_YearBoundaries BEFORE UPDATE OF Start, End ON FinancialYears
        WHEN (OLD.Start<>NEW.Start OR OLD.End<>NEW.End) AND EXISTS (
            SELECT 1 FROM CustomerChequeEvents e WHERE e.CompanyId=OLD.CompanyId AND e.FinancialYearId=OLD.Id)
        BEGIN SELECT RAISE(ABORT,'A recorded cheque event fixes the financial year boundaries'); END;

        DROP TRIGGER CustomerLedger_FinancialYearBoundaries;
        DROP TRIGGER CustomerLedger_Validate;
        DROP TRIGGER CustomerLedger_NoDelete;
        DROP TRIGGER CustomerLedger_NoUpdate;
        DROP INDEX UX_CustomerLedger_Event;
        DROP INDEX UX_CustomerLedger_Reversal;
        DROP INDEX IX_CustomerLedger_Chronology;
        DROP INDEX IX_CustomerLedgerEntries_ActorId;
        DROP INDEX IX_CustomerLedgerEntries_CompanyId_FinancialYearId;
        ALTER TABLE CustomerLedgerEntries RENAME TO CustomerLedgerBeforeCheques;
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
            CONSTRAINT CK_CustomerLedger_Source CHECK ((Source='ChequeClearance' AND OriginalId IS NULL AND CutoffDate IS NULL AND DebitMinor=0 AND CreditMinor>0) OR
                   (Source='ChequeReturn' AND OriginalId IS NOT NULL AND CutoffDate IS NULL AND DebitMinor>0 AND CreditMinor=0) OR (Source='ReceiptPayment' AND OriginalId IS NULL AND CutoffDate IS NULL AND DebitMinor=0 AND CreditMinor>0) OR (Source='Opening' AND OriginalId IS NULL AND CutoffDate IS NOT NULL AND
                    length(Basis)>0 AND (DebitMinor>0 OR CreditMinor>0)) OR
                   (Source='Invoice' AND OriginalId IS NULL AND CutoffDate IS NULL AND CreditMinor=0) OR
                   (Source IN ('InvoiceReversal','OpeningReversal') AND OriginalId IS NOT NULL AND CutoffDate IS NULL))
        );
        INSERT INTO CustomerLedgerEntries (Id,CompanyId,CustomerId,FinancialYearId,Source,DocumentId,OriginalId,
            EffectiveDate,CutoffDate,PostedUtc,ActorId,DebitMinor,CreditMinor,Reference,Basis,Notes)
        SELECT Id,CompanyId,CustomerId,FinancialYearId,Source,DocumentId,OriginalId,
            EffectiveDate,CutoffDate,PostedUtc,ActorId,DebitMinor,CreditMinor,Reference,Basis,Notes
            FROM CustomerLedgerBeforeCheques;
        CREATE TEMP TABLE GtsRebuildPreservation (Matches INTEGER NOT NULL CHECK (Matches=1));
        INSERT INTO GtsRebuildPreservation SELECT
            (SELECT count(*) FROM CustomerLedgerBeforeCheques)=(SELECT count(*) FROM CustomerLedgerEntries)
            AND NOT EXISTS (SELECT * FROM CustomerLedgerBeforeCheques EXCEPT SELECT * FROM CustomerLedgerEntries)
            AND NOT EXISTS (SELECT * FROM CustomerLedgerEntries EXCEPT SELECT * FROM CustomerLedgerBeforeCheques);
        DROP TABLE temp.GtsRebuildPreservation;
        -- Remove referencing rows from the temporary copy first so self-restricting FKs stay enabled.
        DELETE FROM CustomerLedgerBeforeCheques WHERE OriginalId IS NOT NULL;
        DROP TABLE CustomerLedgerBeforeCheques;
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
                         AND prior.Source IN ('Invoice','InvoiceReversal','ReceiptPayment','ChequeClearance','ChequeReturn')) OR
                        (prior.Source='Opening' AND prior.EffectiveDate<>NEW.EffectiveDate
                         AND (NEW.Source='Opening' OR NEW.EffectiveDate<prior.EffectiveDate)
                         AND NOT EXISTS (SELECT 1 FROM CustomerLedgerEntries reversal WHERE reversal.OriginalId=prior.Id))));
            SELECT RAISE(ABORT, 'Invoice source does not match the ledger scope')
            WHERE NEW.Source='Invoice' AND NOT EXISTS (
                SELECT 1 FROM SalesInvoices invoice WHERE invoice.Id=NEW.DocumentId AND invoice.CompanyId=NEW.CompanyId
                    AND invoice.CustomerId=NEW.CustomerId AND invoice.FinancialYearId=NEW.FinancialYearId
                    AND invoice.Date=NEW.EffectiveDate);
            SELECT RAISE(ABORT, 'Receipt payment source does not match the ledger scope')
            WHERE NEW.Source='ReceiptPayment' AND NOT EXISTS (
                SELECT 1 FROM CustomerReceiptPayments p JOIN CustomerReceipts r
                    ON r.CompanyId=p.CompanyId AND r.DraftId=p.ReceiptId
                WHERE p.Id=NEW.DocumentId AND p.CompanyId=NEW.CompanyId AND r.CustomerId=NEW.CustomerId
                    AND r.FinancialYearId=NEW.FinancialYearId AND p.EffectiveDate=NEW.EffectiveDate
                    AND p.RecognitionPolicy='EffectiveDate' AND p.AmountMinor=NEW.CreditMinor
                    AND r.Number=NEW.Reference AND r.PostedBy=NEW.ActorId AND r.PostedUtc=NEW.PostedUtc);
            SELECT RAISE(ABORT, 'Cheque event does not match its ledger entry')
            WHERE NEW.Source IN ('ChequeClearance','ChequeReturn') AND NOT EXISTS (
                SELECT 1 FROM CustomerChequeEvents e
                JOIN CustomerReceiptPayments p ON p.Id=e.PaymentId AND p.CompanyId=e.CompanyId
                JOIN CustomerReceipts r ON r.DraftId=p.ReceiptId AND r.CompanyId=p.CompanyId
                WHERE e.Id=NEW.DocumentId AND e.CompanyId=NEW.CompanyId AND r.CustomerId=NEW.CustomerId
                    AND e.FinancialYearId=NEW.FinancialYearId AND e.EffectiveDate=NEW.EffectiveDate
                    AND e.ActorId=NEW.ActorId AND e.PostedUtc=NEW.PostedUtc AND r.Number=NEW.Reference
                    AND ((NEW.Source='ChequeClearance' AND e.Kind='Cleared' AND p.AmountMinor=NEW.CreditMinor)
                        OR (NEW.Source='ChequeReturn' AND e.Kind='Returned' AND p.AmountMinor=NEW.DebitMinor
                            AND EXISTS (SELECT 1 FROM CustomerLedgerEntries original JOIN CustomerChequeEvents cleared
                                ON cleared.Id=original.DocumentId AND cleared.CompanyId=original.CompanyId
                                WHERE original.Id=NEW.OriginalId AND original.Source='ChequeClearance'
                                    AND original.CompanyId=NEW.CompanyId AND original.CustomerId=NEW.CustomerId
                                    AND cleared.PaymentId=e.PaymentId AND cleared.Kind='Cleared'
                                    AND original.CreditMinor=NEW.DebitMinor AND original.DebitMinor=0
                                    AND original.EffectiveDate<=NEW.EffectiveDate))));
            SELECT RAISE(ABORT, 'Invalid reversal')
            WHERE NEW.OriginalId IS NOT NULL AND NEW.Source<>'ChequeReturn' AND NOT EXISTS (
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
        throw new NotSupportedException("Downgrading would discard cheque lifecycle history.");
}
