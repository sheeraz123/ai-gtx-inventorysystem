using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GTS.Billing.Infrastructure.Migrations;

[DbContext(typeof(BillingDbContext))]
[Migration("20261124000400_CustomerReceiptPosting")]
public sealed class CustomerReceiptPosting : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE CustomerReceipts (
            DraftId TEXT NOT NULL PRIMARY KEY, CompanyId TEXT NOT NULL, CustomerId TEXT NOT NULL, FinancialYearId TEXT NOT NULL,
            NumberLedgerId TEXT NOT NULL, OperationId TEXT NOT NULL, DraftVersion INTEGER NOT NULL, Date TEXT NOT NULL,
            Number TEXT NOT NULL, TotalMinor INTEGER NOT NULL, Reference TEXT NOT NULL, Notes TEXT NOT NULL,
            PostedBy TEXT NOT NULL, PostedUtc TEXT NOT NULL,
            CONSTRAINT AK_CustomerReceipts_CompanyId_DraftId UNIQUE (CompanyId,DraftId),
            FOREIGN KEY (DraftId) REFERENCES CustomerReceiptDrafts(Id) ON DELETE RESTRICT,
            FOREIGN KEY (CompanyId,CustomerId) REFERENCES Customers(CompanyId,Id) ON DELETE RESTRICT,
            FOREIGN KEY (CompanyId,FinancialYearId) REFERENCES FinancialYears(CompanyId,Id) ON DELETE RESTRICT,
            FOREIGN KEY (CompanyId,NumberLedgerId) REFERENCES DocumentNumberLedger(CompanyId,Id) ON DELETE RESTRICT,
            FOREIGN KEY (PostedBy) REFERENCES Users(Id) ON DELETE RESTRICT,
            CONSTRAINT CK_CustomerReceipt_Total CHECK (typeof(TotalMinor)='integer' AND TotalMinor>0 AND OperationId=DraftId)
        );
        CREATE UNIQUE INDEX IX_CustomerReceipts_CompanyId_OperationId ON CustomerReceipts(CompanyId,OperationId);
        CREATE UNIQUE INDEX IX_CustomerReceipts_CompanyId_NumberLedgerId ON CustomerReceipts(CompanyId,NumberLedgerId);
        CREATE INDEX IX_CustomerReceipts_CompanyId_CustomerId ON CustomerReceipts(CompanyId,CustomerId);
        CREATE UNIQUE INDEX IX_CustomerReceipts_CompanyId_FinancialYearId_Number ON CustomerReceipts(CompanyId,FinancialYearId,Number);
        CREATE INDEX IX_CustomerReceipts_PostedBy ON CustomerReceipts(PostedBy);
        CREATE TABLE CustomerReceiptPayments (
            Id TEXT NOT NULL PRIMARY KEY, CompanyId TEXT NOT NULL, ReceiptId TEXT NOT NULL, Line INTEGER NOT NULL,
            Mode TEXT NOT NULL, AmountMinor INTEGER NOT NULL, EffectiveDate TEXT NOT NULL, Reference TEXT NOT NULL,
            Account TEXT NOT NULL, ChequeNumber TEXT NOT NULL, ChequeDate TEXT, Notes TEXT NOT NULL,
            RecognitionPolicy TEXT NOT NULL, DuplicateKey TEXT,
            FOREIGN KEY (CompanyId,ReceiptId) REFERENCES CustomerReceipts(CompanyId,DraftId) ON DELETE RESTRICT,
            CONSTRAINT CK_ReceiptPayment_Amount CHECK (typeof(AmountMinor)='integer' AND AmountMinor>0 AND Line BETWEEN 1 AND 50),
            CONSTRAINT CK_ReceiptPayment_Mode CHECK ((Mode='Cheque' AND RecognitionPolicy='AfterClearance' AND ChequeDate IS NOT NULL)
                OR (Mode IN ('Cash','Bank Transfer','UPI','Card') AND RecognitionPolicy='EffectiveDate' AND ChequeDate IS NULL)),
            CONSTRAINT CK_ReceiptPayment_Duplicate CHECK ((Mode='Cash' AND DuplicateKey IS NULL) OR (Mode<>'Cash' AND length(coalesce(DuplicateKey,''))=64))
        );
        CREATE UNIQUE INDEX IX_CustomerReceiptPayments_CompanyId_ReceiptId_Line ON CustomerReceiptPayments(CompanyId,ReceiptId,Line);
        CREATE UNIQUE INDEX IX_CustomerReceiptPayments_CompanyId_DuplicateKey ON CustomerReceiptPayments(CompanyId,DuplicateKey) WHERE DuplicateKey IS NOT NULL;
        CREATE TRIGGER CustomerReceipts_NoUpdate BEFORE UPDATE ON CustomerReceipts
        BEGIN SELECT RAISE(ABORT,'Posted receipts are immutable'); END;
        CREATE TRIGGER CustomerReceipts_NoDelete BEFORE DELETE ON CustomerReceipts
        BEGIN SELECT RAISE(ABORT,'Posted receipts are retained'); END;
        CREATE TRIGGER CustomerReceiptPayments_NoUpdate BEFORE UPDATE ON CustomerReceiptPayments
        BEGIN SELECT RAISE(ABORT,'Posted receipt payments are immutable'); END;
        CREATE TRIGGER CustomerReceiptPayments_NoDelete BEFORE DELETE ON CustomerReceiptPayments
        BEGIN SELECT RAISE(ABORT,'Posted receipt payments are retained'); END;
        CREATE TRIGGER CustomerReceiptDrafts_PostedNoUpdate BEFORE UPDATE ON CustomerReceiptDrafts
        WHEN EXISTS (SELECT 1 FROM CustomerReceipts r WHERE r.DraftId=OLD.Id)
        BEGIN SELECT RAISE(ABORT,'Posted receipt drafts are immutable'); END;
        CREATE TRIGGER CustomerReceipts_Validate BEFORE INSERT ON CustomerReceipts
        BEGIN
            SELECT RAISE(ABORT,'Posted receipt does not match its draft and issued series')
            WHERE EXISTS (SELECT 1 FROM CustomerReceipts r WHERE r.DraftId=NEW.DraftId OR
                r.CompanyId=NEW.CompanyId AND (r.OperationId=NEW.OperationId OR r.NumberLedgerId=NEW.NumberLedgerId OR
                    r.FinancialYearId=NEW.FinancialYearId AND r.Number=NEW.Number))
            OR NOT EXISTS (
                SELECT 1 FROM CustomerReceiptDrafts d
                JOIN FinancialYears y ON y.CompanyId=d.CompanyId AND y.Id=d.FinancialYearId
                JOIN Customers customer ON customer.CompanyId=d.CompanyId AND customer.Id=d.CustomerId AND customer.Status='Active'
                JOIN DocumentNumberLedger n ON n.CompanyId=d.CompanyId AND n.Id=NEW.NumberLedgerId
                JOIN DocumentNumberingSeries s ON s.CompanyId=n.CompanyId AND s.Id=n.SeriesId
                WHERE d.Id=NEW.DraftId AND d.CompanyId=NEW.CompanyId AND d.CustomerId=NEW.CustomerId
                    AND d.FinancialYearId=NEW.FinancialYearId AND d.Date=NEW.Date AND d.Version=NEW.DraftVersion
                    AND d.TotalMinor=NEW.TotalMinor AND d.Reference=NEW.Reference AND d.Notes=NEW.Notes
                    AND y.Status='Open' AND NEW.Date BETWEEN y.Start AND y.End
                    AND n.FinancialYearId=y.Id AND n.Status='Issued' AND n.CompleteNumber=NEW.Number
                    AND s.DocumentType='CUSTOMER_RECEIPT');
        END;
        CREATE TRIGGER CustomerReceiptPayments_Validate BEFORE INSERT ON CustomerReceiptPayments
        BEGIN
            SELECT RAISE(ABORT,'Posted payment does not match its immutable draft')
            WHERE EXISTS (SELECT 1 FROM CustomerReceiptPayments p WHERE p.Id=NEW.Id OR
                p.CompanyId=NEW.CompanyId AND (p.DuplicateKey=NEW.DuplicateKey OR p.ReceiptId=NEW.ReceiptId AND p.Line=NEW.Line))
            OR NOT EXISTS (
                SELECT 1 FROM CustomerReceipts r JOIN CustomerReceiptDrafts d ON d.Id=r.DraftId
                JOIN FinancialYears y ON y.Id=r.FinancialYearId AND y.CompanyId=r.CompanyId
                JOIN json_each(d.PaymentsJson) line ON line.key=NEW.Line-1
                WHERE r.DraftId=NEW.ReceiptId AND r.CompanyId=NEW.CompanyId
                    AND y.Status='Open' AND NEW.EffectiveDate BETWEEN r.Date AND y.End
                    AND NEW.Mode=json_extract(line.value,'$.Mode') AND NEW.AmountMinor=json_extract(line.value,'$.AmountMinor')
                    AND NEW.EffectiveDate=json_extract(line.value,'$.EffectiveDate')
                    AND NEW.Reference=json_extract(line.value,'$.Reference') AND NEW.Account=json_extract(line.value,'$.Account')
                    AND NEW.ChequeNumber=json_extract(line.value,'$.ChequeNumber')
                    AND NEW.ChequeDate IS json_extract(line.value,'$.ChequeDate') AND NEW.Notes=json_extract(line.value,'$.Notes'));
        END;

        DROP TRIGGER CustomerLedger_FinancialYearBoundaries;
        DROP TRIGGER CustomerLedger_Validate;
        DROP TRIGGER CustomerLedger_NoDelete;
        DROP TRIGGER CustomerLedger_NoUpdate;
        DROP INDEX UX_CustomerLedger_Event;
        DROP INDEX UX_CustomerLedger_Reversal;
        DROP INDEX IX_CustomerLedger_Chronology;
        DROP INDEX IX_CustomerLedgerEntries_ActorId;
        DROP INDEX IX_CustomerLedgerEntries_CompanyId_FinancialYearId;
        ALTER TABLE CustomerLedgerEntries RENAME TO CustomerLedgerPhase1Archive;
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
            CONSTRAINT CK_CustomerLedger_Source CHECK ((Source='ReceiptPayment' AND OriginalId IS NULL AND CutoffDate IS NULL AND DebitMinor=0 AND CreditMinor>0) OR (Source='Opening' AND OriginalId IS NULL AND CutoffDate IS NOT NULL AND
                    length(Basis)>0 AND (DebitMinor>0 OR CreditMinor>0)) OR
                   (Source='Invoice' AND OriginalId IS NULL AND CutoffDate IS NULL AND CreditMinor=0) OR
                   (Source IN ('InvoiceReversal','OpeningReversal') AND OriginalId IS NOT NULL AND CutoffDate IS NULL))
        );
        INSERT INTO CustomerLedgerEntries (Id,CompanyId,CustomerId,FinancialYearId,Source,DocumentId,OriginalId,
            EffectiveDate,CutoffDate,PostedUtc,ActorId,DebitMinor,CreditMinor,Reference,Basis,Notes)
        SELECT Id,CompanyId,CustomerId,FinancialYearId,Source,DocumentId,OriginalId,
            EffectiveDate,CutoffDate,PostedUtc,ActorId,DebitMinor,CreditMinor,Reference,Basis,Notes
            FROM CustomerLedgerPhase1Archive;
        CREATE TEMP TABLE GtsRebuildPreservation (Matches INTEGER NOT NULL CHECK (Matches=1));
        INSERT INTO GtsRebuildPreservation SELECT
            (SELECT count(*) FROM CustomerLedgerPhase1Archive)=(SELECT count(*) FROM CustomerLedgerEntries)
            AND NOT EXISTS (SELECT * FROM CustomerLedgerPhase1Archive EXCEPT SELECT * FROM CustomerLedgerEntries)
            AND NOT EXISTS (SELECT * FROM CustomerLedgerEntries EXCEPT SELECT * FROM CustomerLedgerPhase1Archive);
        DROP TABLE temp.GtsRebuildPreservation;
        -- Remove referencing rows from the temporary copy first so self-restricting FKs stay enabled.
        DELETE FROM CustomerLedgerPhase1Archive WHERE OriginalId IS NOT NULL;
        DROP TABLE CustomerLedgerPhase1Archive;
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
                         AND prior.Source IN ('Invoice','InvoiceReversal','ReceiptPayment')) OR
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
        throw new NotSupportedException("Downgrading would discard posted receipt history.");
}
