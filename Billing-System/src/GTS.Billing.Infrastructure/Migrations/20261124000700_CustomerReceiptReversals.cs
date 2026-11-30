using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GTS.Billing.Infrastructure.Migrations;

[DbContext(typeof(BillingDbContext))]
[Migration("20261124000700_CustomerReceiptReversals")]
public sealed class CustomerReceiptReversals : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("""
        DROP TRIGGER PaymentAllocationEvents_NoUpdate;
        DROP TRIGGER PaymentAllocationEvents_NoDelete;
        DROP TRIGGER PaymentAllocationEvents_Validate;
        DROP TRIGGER PaymentAllocationEvents_BlockInvoiceCancellation;
        DROP TRIGGER PaymentAllocationEvents_BlockAllocatedReturn;
        DROP TRIGGER PaymentAllocationEvents_YearBoundaries;
        DROP INDEX IX_PaymentAllocationEvents_CompanyId_OperationId_Line;
        DROP INDEX IX_PaymentAllocationEvents_CompanyId_CustomerId;
        DROP INDEX IX_PaymentAllocationEvents_CompanyId_InvoiceId_EffectiveDate;
        DROP INDEX IX_PaymentAllocationEvents_InvoiceId;
        DROP INDEX IX_PaymentAllocationEvents_CompanyId_FinancialYearId;
        DROP INDEX IX_PaymentAllocationEvents_RecognitionId_EffectiveDate;
        DROP INDEX IX_PaymentAllocationEvents_OriginalId;
        DROP INDEX IX_PaymentAllocationEvents_ActorId;
        ALTER TABLE PaymentAllocationEvents RENAME TO AllocationsBeforeReceiptReversals;
        DROP TRIGGER CustomerLedger_FinancialYearBoundaries;
        DROP TRIGGER CustomerLedger_Validate;
        DROP TRIGGER CustomerLedger_NoDelete;
        DROP TRIGGER CustomerLedger_NoUpdate;
        DROP INDEX UX_CustomerLedger_Event;
        DROP INDEX UX_CustomerLedger_Reversal;
        DROP INDEX IX_CustomerLedger_Chronology;
        DROP INDEX IX_CustomerLedgerEntries_ActorId;
        DROP INDEX IX_CustomerLedgerEntries_CompanyId_FinancialYearId;
        ALTER TABLE CustomerLedgerEntries RENAME TO LedgerBeforeReceiptReversals;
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
            CONSTRAINT CK_CustomerLedger_Source CHECK ((Source='ReceiptPaymentReversal' AND OriginalId IS NOT NULL AND CutoffDate IS NULL AND DebitMinor>0 AND CreditMinor=0) OR (Source='ChequeClearance' AND OriginalId IS NULL AND CutoffDate IS NULL AND DebitMinor=0 AND CreditMinor>0) OR
                   (Source='ChequeReturn' AND OriginalId IS NOT NULL AND CutoffDate IS NULL AND DebitMinor>0 AND CreditMinor=0) OR (Source='ReceiptPayment' AND OriginalId IS NULL AND CutoffDate IS NULL AND DebitMinor=0 AND CreditMinor>0) OR (Source='Opening' AND OriginalId IS NULL AND CutoffDate IS NOT NULL AND
                    length(Basis)>0 AND (DebitMinor>0 OR CreditMinor>0)) OR
                   (Source='Invoice' AND OriginalId IS NULL AND CutoffDate IS NULL AND CreditMinor=0) OR
                   (Source IN ('InvoiceReversal','OpeningReversal') AND OriginalId IS NOT NULL AND CutoffDate IS NULL))
        );
        INSERT INTO CustomerLedgerEntries (Id,CompanyId,CustomerId,FinancialYearId,Source,DocumentId,OriginalId,
            EffectiveDate,CutoffDate,PostedUtc,ActorId,DebitMinor,CreditMinor,Reference,Basis,Notes)
        SELECT Id,CompanyId,CustomerId,FinancialYearId,Source,DocumentId,OriginalId,
            EffectiveDate,CutoffDate,PostedUtc,ActorId,DebitMinor,CreditMinor,Reference,Basis,Notes
            FROM LedgerBeforeReceiptReversals;
        CREATE TABLE PaymentAllocationEvents (
            Id TEXT NOT NULL PRIMARY KEY, CompanyId TEXT NOT NULL, CustomerId TEXT NOT NULL,
            RecognitionId TEXT NOT NULL, InvoiceId TEXT NOT NULL, FinancialYearId TEXT NOT NULL,
            OperationId TEXT NOT NULL, OriginalId TEXT, Line INTEGER NOT NULL, AmountMinor INTEGER NOT NULL,
            EffectiveDate TEXT NOT NULL, Method TEXT NOT NULL, Signature TEXT NOT NULL, Reason TEXT NOT NULL,
            ActorId TEXT NOT NULL, PostedUtc TEXT NOT NULL,
            FOREIGN KEY (CompanyId,CustomerId) REFERENCES Customers(CompanyId,Id) ON DELETE RESTRICT,
            FOREIGN KEY (InvoiceId) REFERENCES SalesInvoices(Id) ON DELETE RESTRICT,
            FOREIGN KEY (CompanyId,FinancialYearId) REFERENCES FinancialYears(CompanyId,Id) ON DELETE RESTRICT,
            FOREIGN KEY (RecognitionId) REFERENCES CustomerLedgerEntries(Id) ON DELETE RESTRICT,
            FOREIGN KEY (OriginalId) REFERENCES PaymentAllocationEvents(Id) ON DELETE RESTRICT,
            FOREIGN KEY (ActorId) REFERENCES Users(Id) ON DELETE RESTRICT,
            CONSTRAINT CK_PaymentAllocation_Amount CHECK (typeof(AmountMinor)='integer' AND AmountMinor>0 AND Line>0),
            CONSTRAINT CK_PaymentAllocation_Method CHECK (length(Signature)=64 AND
                ((OriginalId IS NULL AND Method IN ('FIFO','Manual')) OR
                (OriginalId IS NOT NULL AND Method IN ('Reversal','ChequeReturn','ReceiptReversal','InvoiceCancellation') AND length(trim(Reason))>0)))
        );

        INSERT INTO PaymentAllocationEvents (Id,CompanyId,CustomerId,RecognitionId,InvoiceId,FinancialYearId,OperationId,OriginalId,Line,AmountMinor,EffectiveDate,Method,Signature,Reason,ActorId,PostedUtc)
        SELECT Id,CompanyId,CustomerId,RecognitionId,InvoiceId,FinancialYearId,OperationId,OriginalId,Line,AmountMinor,EffectiveDate,Method,Signature,Reason,ActorId,PostedUtc FROM AllocationsBeforeReceiptReversals;
        CREATE TEMP TABLE GtsRebuildPreservation (Matches INTEGER NOT NULL CHECK (Matches=1));
        INSERT INTO GtsRebuildPreservation SELECT
            (SELECT count(*) FROM AllocationsBeforeReceiptReversals)=(SELECT count(*) FROM PaymentAllocationEvents)
            AND NOT EXISTS (SELECT * FROM AllocationsBeforeReceiptReversals EXCEPT SELECT * FROM PaymentAllocationEvents)
            AND NOT EXISTS (SELECT * FROM PaymentAllocationEvents EXCEPT SELECT * FROM AllocationsBeforeReceiptReversals);
        DROP TABLE temp.GtsRebuildPreservation;
        DELETE FROM AllocationsBeforeReceiptReversals WHERE OriginalId IS NOT NULL;
        DROP TABLE AllocationsBeforeReceiptReversals;
        CREATE TABLE ReceiptPaymentReversals (
            Id TEXT NOT NULL PRIMARY KEY, CompanyId TEXT NOT NULL, RecognitionId TEXT NOT NULL,
            FinancialYearId TEXT NOT NULL, AmountMinor INTEGER NOT NULL, EffectiveDate TEXT NOT NULL,
            Reason TEXT NOT NULL, Reference TEXT NOT NULL, ActorId TEXT NOT NULL, PostedUtc TEXT NOT NULL,
            FOREIGN KEY (RecognitionId) REFERENCES CustomerLedgerEntries(Id) ON DELETE RESTRICT,
            FOREIGN KEY (CompanyId,FinancialYearId) REFERENCES FinancialYears(CompanyId,Id) ON DELETE RESTRICT,
            FOREIGN KEY (ActorId) REFERENCES Users(Id) ON DELETE RESTRICT,
            CONSTRAINT CK_ReceiptPaymentReversal_Amount CHECK (typeof(AmountMinor)='integer' AND AmountMinor>0),
            CONSTRAINT CK_ReceiptPaymentReversal_Evidence CHECK (length(trim(Reason))>0 AND length(trim(Reference))>0)
        );
        CREATE INDEX IX_ReceiptPaymentReversals_RecognitionId ON ReceiptPaymentReversals(RecognitionId);
        CREATE INDEX IX_ReceiptPaymentReversals_CompanyId_FinancialYearId ON ReceiptPaymentReversals(CompanyId,FinancialYearId);
        CREATE INDEX IX_ReceiptPaymentReversals_ActorId ON ReceiptPaymentReversals(ActorId);
        CREATE TRIGGER ReceiptPaymentReversals_NoUpdate BEFORE UPDATE ON ReceiptPaymentReversals
        BEGIN SELECT RAISE(ABORT,'Receipt payment reversals are immutable'); END;
        CREATE TRIGGER ReceiptPaymentReversals_NoDelete BEFORE DELETE ON ReceiptPaymentReversals
        BEGIN SELECT RAISE(ABORT,'Receipt payment reversals are retained'); END;
        CREATE TRIGGER ReceiptPaymentReversals_Validate BEFORE INSERT ON ReceiptPaymentReversals
        WHEN EXISTS (SELECT 1 FROM ReceiptPaymentReversals prior WHERE prior.Id=NEW.Id)
          OR NOT EXISTS (
            SELECT 1 FROM CustomerLedgerEntries original JOIN FinancialYears y ON y.CompanyId=original.CompanyId
            WHERE original.Id=NEW.RecognitionId AND original.CompanyId=NEW.CompanyId AND original.Source='ReceiptPayment'
                AND NEW.EffectiveDate>=original.EffectiveDate AND y.Id=NEW.FinancialYearId AND y.Status='Open'
                AND NEW.EffectiveDate BETWEEN y.Start AND y.End
                AND NEW.AmountMinor<=original.CreditMinor-coalesce((SELECT sum(r.AmountMinor)
                    FROM ReceiptPaymentReversals r WHERE r.RecognitionId=original.Id),0))
        BEGIN SELECT RAISE(ABORT,'Invalid receipt payment reversal or duplicate operation'); END;
        CREATE TEMP TABLE GtsRebuildPreservation (Matches INTEGER NOT NULL CHECK (Matches=1));
        INSERT INTO GtsRebuildPreservation SELECT
            (SELECT count(*) FROM LedgerBeforeReceiptReversals)=(SELECT count(*) FROM CustomerLedgerEntries)
            AND NOT EXISTS (SELECT * FROM LedgerBeforeReceiptReversals EXCEPT SELECT * FROM CustomerLedgerEntries)
            AND NOT EXISTS (SELECT * FROM CustomerLedgerEntries EXCEPT SELECT * FROM LedgerBeforeReceiptReversals);
        DROP TABLE temp.GtsRebuildPreservation;
        -- Remove referencing rows from the temporary copy first so self-restricting FKs stay enabled.
        DELETE FROM LedgerBeforeReceiptReversals WHERE OriginalId IS NOT NULL;
        DROP TABLE LedgerBeforeReceiptReversals;
        CREATE UNIQUE INDEX UX_CustomerLedger_Event ON CustomerLedgerEntries (CompanyId, Source, DocumentId);
        CREATE UNIQUE INDEX UX_CustomerLedger_Reversal ON CustomerLedgerEntries (OriginalId) WHERE OriginalId IS NOT NULL AND Source<>'ReceiptPaymentReversal';
        CREATE INDEX IX_CustomerLedger_Original_Effective ON CustomerLedgerEntries (OriginalId,EffectiveDate);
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
                    (NEW.Source<>'ReceiptPaymentReversal' AND existing.OriginalId=NEW.OriginalId));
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
                         AND prior.Source IN ('Invoice','InvoiceReversal','ReceiptPayment','ChequeClearance','ChequeReturn','ReceiptPaymentReversal')) OR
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
            SELECT RAISE(ABORT,'Receipt reversal does not match its recognition or available amount')
            WHERE NEW.Source='ReceiptPaymentReversal' AND NOT EXISTS (
                SELECT 1 FROM ReceiptPaymentReversals r JOIN CustomerLedgerEntries original ON original.Id=r.RecognitionId
                WHERE r.Id=NEW.DocumentId AND r.CompanyId=NEW.CompanyId AND r.FinancialYearId=NEW.FinancialYearId
                    AND r.EffectiveDate=NEW.EffectiveDate AND r.ActorId=NEW.ActorId AND r.PostedUtc=NEW.PostedUtc
                    AND r.AmountMinor=NEW.DebitMinor AND r.Reason=NEW.Notes
                    AND original.Id=NEW.OriginalId AND original.CompanyId=NEW.CompanyId AND original.CustomerId=NEW.CustomerId
                    AND original.Source='ReceiptPayment' AND original.Reference=NEW.Reference AND original.EffectiveDate<=NEW.EffectiveDate
                    AND NOT EXISTS (SELECT 1 FROM CustomerLedgerEntries later WHERE later.OriginalId=original.Id AND later.EffectiveDate>NEW.EffectiveDate)
                    AND NOT EXISTS (SELECT 1 FROM PaymentAllocationEvents later WHERE later.RecognitionId=original.Id AND later.EffectiveDate>NEW.EffectiveDate)
                    AND NEW.DebitMinor<=original.CreditMinor
                       -coalesce((SELECT sum(prior.DebitMinor) FROM CustomerLedgerEntries prior WHERE prior.OriginalId=original.Id),0)
                       -coalesce((SELECT sum(CASE WHEN a.OriginalId IS NULL THEN a.AmountMinor ELSE -a.AmountMinor END)
                         FROM PaymentAllocationEvents a WHERE a.RecognitionId=original.Id),0));
            SELECT RAISE(ABORT, 'Invalid reversal')
            WHERE NEW.OriginalId IS NOT NULL AND NEW.Source NOT IN ('ChequeReturn','ReceiptPaymentReversal') AND NOT EXISTS (
                SELECT 1 FROM CustomerLedgerEntries original WHERE original.Id=NEW.OriginalId
                    AND original.CompanyId=NEW.CompanyId AND original.CustomerId=NEW.CustomerId
                    AND original.FinancialYearId=NEW.FinancialYearId AND NEW.DocumentId=original.DocumentId
                    AND NEW.Source=original.Source || 'Reversal' AND NEW.Reference=original.Reference
                    AND NEW.EffectiveDate>=original.EffectiveDate
                    AND (NEW.Source<>'OpeningReversal' OR NEW.EffectiveDate=original.EffectiveDate)
                    AND NEW.DebitMinor=original.CreditMinor AND NEW.CreditMinor=original.DebitMinor);
        END;
        CREATE UNIQUE INDEX IX_PaymentAllocationEvents_CompanyId_OperationId_Line ON PaymentAllocationEvents(CompanyId,OperationId,Line);
        CREATE INDEX IX_PaymentAllocationEvents_CompanyId_CustomerId ON PaymentAllocationEvents(CompanyId,CustomerId);
        CREATE INDEX IX_PaymentAllocationEvents_CompanyId_InvoiceId_EffectiveDate ON PaymentAllocationEvents(CompanyId,InvoiceId,EffectiveDate);
        CREATE INDEX IX_PaymentAllocationEvents_InvoiceId ON PaymentAllocationEvents(InvoiceId);
        CREATE INDEX IX_PaymentAllocationEvents_CompanyId_FinancialYearId ON PaymentAllocationEvents(CompanyId,FinancialYearId);
        CREATE INDEX IX_PaymentAllocationEvents_RecognitionId_EffectiveDate ON PaymentAllocationEvents(RecognitionId,EffectiveDate);
        CREATE INDEX IX_PaymentAllocationEvents_OriginalId ON PaymentAllocationEvents(OriginalId);
        CREATE INDEX IX_PaymentAllocationEvents_ActorId ON PaymentAllocationEvents(ActorId);
        CREATE TRIGGER PaymentAllocationEvents_NoUpdate BEFORE UPDATE ON PaymentAllocationEvents
        BEGIN SELECT RAISE(ABORT,'Payment allocations are immutable'); END;
        CREATE TRIGGER PaymentAllocationEvents_NoDelete BEFORE DELETE ON PaymentAllocationEvents
        BEGIN SELECT RAISE(ABORT,'Payment allocations are retained'); END;
        CREATE TRIGGER PaymentAllocationEvents_Validate BEFORE INSERT ON PaymentAllocationEvents
        BEGIN
            SELECT RAISE(ABORT,'Allocation identity or date conflicts')
            WHERE EXISTS (SELECT 1 FROM PaymentAllocationEvents a WHERE a.Id=NEW.Id OR
                a.CompanyId=NEW.CompanyId AND ((a.OperationId=NEW.OperationId AND
                    (a.Line=NEW.Line OR a.Signature<>NEW.Signature OR a.CustomerId<>NEW.CustomerId OR a.EffectiveDate<>NEW.EffectiveDate))
                 OR a.EffectiveDate>NEW.EffectiveDate AND (a.RecognitionId=NEW.RecognitionId OR a.InvoiceId=NEW.InvoiceId)));
            SELECT RAISE(ABORT,'An open allocation year is required') WHERE NOT EXISTS (
                SELECT 1 FROM FinancialYears y WHERE y.Id=NEW.FinancialYearId AND y.CompanyId=NEW.CompanyId
                    AND y.Status='Open' AND NEW.EffectiveDate BETWEEN y.Start AND y.End);
            SELECT RAISE(ABORT,'Ineligible allocation or insufficient funds') WHERE NEW.OriginalId IS NULL AND NOT EXISTS (
                SELECT 1 FROM CustomerLedgerEntries fund
                JOIN SalesInvoices i ON i.Id=NEW.InvoiceId AND i.CompanyId=fund.CompanyId AND i.CustomerId=fund.CustomerId
                JOIN DocumentNumberLedger no ON no.CompanyId=i.CompanyId AND no.Id=i.LedgerId AND no.Status='Issued'
                JOIN CustomerLedgerEntries debit ON debit.CompanyId=i.CompanyId AND debit.DocumentId=i.Id AND debit.Source='Invoice'
                WHERE fund.Id=NEW.RecognitionId AND fund.CompanyId=NEW.CompanyId AND fund.CustomerId=NEW.CustomerId
                  AND fund.Source IN ('ReceiptPayment','ChequeClearance') AND debit.CustomerId=NEW.CustomerId
                  AND fund.EffectiveDate<=NEW.EffectiveDate AND debit.EffectiveDate<=NEW.EffectiveDate
                  AND NOT EXISTS (SELECT 1 FROM CustomerLedgerEntries reversal WHERE reversal.OriginalId=debit.Id OR
                    reversal.OriginalId=fund.Id AND reversal.EffectiveDate>NEW.EffectiveDate)
                  AND NEW.AmountMinor<=fund.CreditMinor-coalesce((SELECT sum(r.DebitMinor) FROM CustomerLedgerEntries r WHERE r.OriginalId=fund.Id),0)-coalesce((SELECT sum(CASE WHEN a.OriginalId IS NULL THEN a.AmountMinor ELSE -a.AmountMinor END)
                      FROM PaymentAllocationEvents a WHERE a.RecognitionId=fund.Id),0)
                  AND NEW.AmountMinor<=debit.DebitMinor-coalesce((SELECT sum(CASE WHEN a.OriginalId IS NULL THEN a.AmountMinor ELSE -a.AmountMinor END)
                      FROM PaymentAllocationEvents a WHERE a.CompanyId=NEW.CompanyId AND a.InvoiceId=i.Id),0));
            SELECT RAISE(ABORT,'Invalid or excessive allocation reversal') WHERE NEW.OriginalId IS NOT NULL AND NOT EXISTS (
                SELECT 1 FROM PaymentAllocationEvents a WHERE a.Id=NEW.OriginalId AND a.OriginalId IS NULL
                    AND a.CompanyId=NEW.CompanyId AND a.CustomerId=NEW.CustomerId AND a.RecognitionId=NEW.RecognitionId
                    AND a.InvoiceId=NEW.InvoiceId AND a.EffectiveDate<=NEW.EffectiveDate
                    AND NEW.AmountMinor<=a.AmountMinor-coalesce((SELECT sum(x.AmountMinor) FROM PaymentAllocationEvents x WHERE x.OriginalId=a.Id),0));
        END;
        CREATE TRIGGER PaymentAllocationEvents_BlockInvoiceCancellation BEFORE UPDATE OF Status ON DocumentNumberLedger
        WHEN NEW.Status='Cancelled' AND EXISTS (SELECT 1 FROM SalesInvoices i JOIN PaymentAllocationEvents a
            ON a.CompanyId=i.CompanyId AND a.InvoiceId=i.Id WHERE i.CompanyId=OLD.CompanyId AND i.LedgerId=OLD.Id
            GROUP BY i.Id HAVING sum(CASE WHEN a.OriginalId IS NULL THEN a.AmountMinor ELSE -a.AmountMinor END)>0)
        BEGIN SELECT RAISE(ABORT,'Release invoice allocations before cancellation'); END;
        CREATE TRIGGER PaymentAllocationEvents_BlockAllocatedReturn BEFORE INSERT ON CustomerLedgerEntries
        WHEN NEW.Source='ChequeReturn' AND EXISTS (SELECT 1 FROM PaymentAllocationEvents a
            WHERE a.CompanyId=NEW.CompanyId AND a.RecognitionId=NEW.OriginalId GROUP BY a.RecognitionId
            HAVING sum(CASE WHEN a.OriginalId IS NULL THEN a.AmountMinor ELSE -a.AmountMinor END)>0
                OR max(a.EffectiveDate)>NEW.EffectiveDate)
        BEGIN SELECT RAISE(ABORT,'Release cheque allocations in effective-date order before return'); END;
        CREATE TRIGGER PaymentAllocationEvents_YearBoundaries BEFORE UPDATE OF Start,End ON FinancialYears
        WHEN (OLD.Start<>NEW.Start OR OLD.End<>NEW.End) AND EXISTS (SELECT 1 FROM PaymentAllocationEvents a
            WHERE a.CompanyId=OLD.CompanyId AND a.FinancialYearId=OLD.Id)
        BEGIN SELECT RAISE(ABORT,'A recorded allocation fixes the financial year boundaries'); END;
        """);

    protected override void Down(MigrationBuilder migrationBuilder)=>
        throw new NotSupportedException("Downgrading would discard receipt reversal history.");
}
