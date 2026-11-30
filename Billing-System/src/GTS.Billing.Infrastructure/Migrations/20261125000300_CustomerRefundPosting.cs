using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GTS.Billing.Infrastructure.Migrations;

[DbContext(typeof(BillingDbContext))]
[Migration("20261125000300_CustomerRefundPosting")]
public sealed class CustomerRefundPosting : Migration
{
    protected override void Up(MigrationBuilder builder)=>builder.Sql("""
        DROP TRIGGER ReceiptPaymentReversals_NoUpdate;
        DROP TRIGGER ReceiptPaymentReversals_NoDelete;
        DROP TRIGGER ReceiptPaymentReversals_Validate;
        DROP TRIGGER CustomerLedger_NoUpdate;
        DROP TRIGGER CustomerLedger_NoDelete;
        DROP TRIGGER CustomerLedger_FinancialYearBoundaries;
        DROP TRIGGER CustomerLedger_Validate;
        DROP TRIGGER PaymentAllocationEvents_NoUpdate;
        DROP TRIGGER PaymentAllocationEvents_NoDelete;
        DROP TRIGGER PaymentAllocationEvents_Validate;
        DROP TRIGGER PaymentAllocationEvents_BlockInvoiceCancellation;
        DROP TRIGGER PaymentAllocationEvents_BlockAllocatedReturn;
        DROP TRIGGER PaymentAllocationEvents_YearBoundaries;
        DROP TRIGGER RefundFunding_Validate;
        DROP TRIGGER RefundReservations_NoUpdate;
        DROP TRIGGER RefundReservations_NoDelete;
        DROP TRIGGER RefundReservations_Validate;
        DROP TRIGGER RefundReservations_GuardAllocation;
        DROP TRIGGER RefundReservations_GuardReversal;
        DROP TRIGGER RefundFunding_FreezeInsert;
        DROP TRIGGER RefundFunding_FreezeUpdate;
        DROP TRIGGER RefundFunding_FreezeDelete;
        DROP TRIGGER RefundReservations_YearClose;
        DROP INDEX IX_ReceiptPaymentReversals_RecognitionId;
        DROP INDEX IX_ReceiptPaymentReversals_CompanyId_FinancialYearId;
        DROP INDEX IX_ReceiptPaymentReversals_ActorId;
        DROP INDEX UX_CustomerLedger_Event;
        DROP INDEX UX_CustomerLedger_Reversal;
        DROP INDEX IX_CustomerLedger_Original_Effective;
        DROP INDEX IX_CustomerLedger_Chronology;
        DROP INDEX IX_CustomerLedgerEntries_ActorId;
        DROP INDEX IX_CustomerLedgerEntries_CompanyId_FinancialYearId;
        DROP INDEX IX_PaymentAllocationEvents_CompanyId_OperationId_Line;
        DROP INDEX IX_PaymentAllocationEvents_CompanyId_CustomerId;
        DROP INDEX IX_PaymentAllocationEvents_CompanyId_InvoiceId_EffectiveDate;
        DROP INDEX IX_PaymentAllocationEvents_InvoiceId;
        DROP INDEX IX_PaymentAllocationEvents_CompanyId_FinancialYearId;
        DROP INDEX IX_PaymentAllocationEvents_RecognitionId_EffectiveDate;
        DROP INDEX IX_PaymentAllocationEvents_OriginalId;
        DROP INDEX IX_PaymentAllocationEvents_ActorId;
        DROP INDEX IX_CustomerRefundFunding_RecognitionId;
        DROP INDEX IX_CustomerRefundReservations_RecognitionId;
        DROP INDEX IX_CustomerRefundReservations_DraftId_RecognitionId;
        DROP INDEX IX_CustomerRefundReservations_OriginalId;
        DROP INDEX IX_CustomerRefundReservations_ActorId;
        ALTER TABLE CustomerRefundReservations RENAME TO BeforeRefundPosting_CustomerRefundReservations;
        ALTER TABLE CustomerRefundFunding RENAME TO BeforeRefundPosting_CustomerRefundFunding;
        ALTER TABLE ReceiptPaymentReversals RENAME TO BeforeRefundPosting_ReceiptPaymentReversals;
        ALTER TABLE PaymentAllocationEvents RENAME TO BeforeRefundPosting_PaymentAllocationEvents;
        ALTER TABLE CustomerLedgerEntries RENAME TO BeforeRefundPosting_CustomerLedgerEntries;
        CREATE TEMP TABLE RefundPostingPreservation (Valid INTEGER NOT NULL CHECK (Valid=1));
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
                   (Source='RefundPayment' AND OriginalId IS NULL AND CutoffDate IS NULL AND DebitMinor>0 AND CreditMinor=0) OR
                   (Source IN ('InvoiceReversal','OpeningReversal') AND OriginalId IS NOT NULL AND CutoffDate IS NULL))
        );
        INSERT INTO CustomerLedgerEntries (Id,CompanyId,CustomerId,FinancialYearId,Source,DocumentId,OriginalId,EffectiveDate,CutoffDate,PostedUtc,ActorId,DebitMinor,CreditMinor,Reference,Basis,Notes) SELECT Id,CompanyId,CustomerId,FinancialYearId,Source,DocumentId,OriginalId,EffectiveDate,CutoffDate,PostedUtc,ActorId,DebitMinor,CreditMinor,Reference,Basis,Notes FROM BeforeRefundPosting_CustomerLedgerEntries;
        INSERT INTO RefundPostingPreservation SELECT
            (SELECT count(*) FROM CustomerLedgerEntries)=(SELECT count(*) FROM BeforeRefundPosting_CustomerLedgerEntries)
            AND NOT EXISTS (SELECT Id,CompanyId,CustomerId,FinancialYearId,Source,DocumentId,OriginalId,EffectiveDate,CutoffDate,PostedUtc,ActorId,DebitMinor,CreditMinor,Reference,Basis,Notes FROM CustomerLedgerEntries EXCEPT SELECT Id,CompanyId,CustomerId,FinancialYearId,Source,DocumentId,OriginalId,EffectiveDate,CutoffDate,PostedUtc,ActorId,DebitMinor,CreditMinor,Reference,Basis,Notes FROM BeforeRefundPosting_CustomerLedgerEntries)
            AND NOT EXISTS (SELECT Id,CompanyId,CustomerId,FinancialYearId,Source,DocumentId,OriginalId,EffectiveDate,CutoffDate,PostedUtc,ActorId,DebitMinor,CreditMinor,Reference,Basis,Notes FROM BeforeRefundPosting_CustomerLedgerEntries EXCEPT SELECT Id,CompanyId,CustomerId,FinancialYearId,Source,DocumentId,OriginalId,EffectiveDate,CutoffDate,PostedUtc,ActorId,DebitMinor,CreditMinor,Reference,Basis,Notes FROM CustomerLedgerEntries);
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
        INSERT INTO PaymentAllocationEvents (Id,CompanyId,CustomerId,RecognitionId,InvoiceId,FinancialYearId,OperationId,OriginalId,Line,AmountMinor,EffectiveDate,Method,Signature,Reason,ActorId,PostedUtc) SELECT Id,CompanyId,CustomerId,RecognitionId,InvoiceId,FinancialYearId,OperationId,OriginalId,Line,AmountMinor,EffectiveDate,Method,Signature,Reason,ActorId,PostedUtc FROM BeforeRefundPosting_PaymentAllocationEvents;
        INSERT INTO RefundPostingPreservation SELECT
            (SELECT count(*) FROM PaymentAllocationEvents)=(SELECT count(*) FROM BeforeRefundPosting_PaymentAllocationEvents)
            AND NOT EXISTS (SELECT Id,CompanyId,CustomerId,RecognitionId,InvoiceId,FinancialYearId,OperationId,OriginalId,Line,AmountMinor,EffectiveDate,Method,Signature,Reason,ActorId,PostedUtc FROM PaymentAllocationEvents EXCEPT SELECT Id,CompanyId,CustomerId,RecognitionId,InvoiceId,FinancialYearId,OperationId,OriginalId,Line,AmountMinor,EffectiveDate,Method,Signature,Reason,ActorId,PostedUtc FROM BeforeRefundPosting_PaymentAllocationEvents)
            AND NOT EXISTS (SELECT Id,CompanyId,CustomerId,RecognitionId,InvoiceId,FinancialYearId,OperationId,OriginalId,Line,AmountMinor,EffectiveDate,Method,Signature,Reason,ActorId,PostedUtc FROM BeforeRefundPosting_PaymentAllocationEvents EXCEPT SELECT Id,CompanyId,CustomerId,RecognitionId,InvoiceId,FinancialYearId,OperationId,OriginalId,Line,AmountMinor,EffectiveDate,Method,Signature,Reason,ActorId,PostedUtc FROM PaymentAllocationEvents);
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
        INSERT INTO ReceiptPaymentReversals (Id,CompanyId,RecognitionId,FinancialYearId,AmountMinor,EffectiveDate,Reason,Reference,ActorId,PostedUtc) SELECT Id,CompanyId,RecognitionId,FinancialYearId,AmountMinor,EffectiveDate,Reason,Reference,ActorId,PostedUtc FROM BeforeRefundPosting_ReceiptPaymentReversals;
        INSERT INTO RefundPostingPreservation SELECT
            (SELECT count(*) FROM ReceiptPaymentReversals)=(SELECT count(*) FROM BeforeRefundPosting_ReceiptPaymentReversals)
            AND NOT EXISTS (SELECT Id,CompanyId,RecognitionId,FinancialYearId,AmountMinor,EffectiveDate,Reason,Reference,ActorId,PostedUtc FROM ReceiptPaymentReversals EXCEPT SELECT Id,CompanyId,RecognitionId,FinancialYearId,AmountMinor,EffectiveDate,Reason,Reference,ActorId,PostedUtc FROM BeforeRefundPosting_ReceiptPaymentReversals)
            AND NOT EXISTS (SELECT Id,CompanyId,RecognitionId,FinancialYearId,AmountMinor,EffectiveDate,Reason,Reference,ActorId,PostedUtc FROM BeforeRefundPosting_ReceiptPaymentReversals EXCEPT SELECT Id,CompanyId,RecognitionId,FinancialYearId,AmountMinor,EffectiveDate,Reason,Reference,ActorId,PostedUtc FROM ReceiptPaymentReversals);
        CREATE TABLE CustomerRefundFunding (
            DraftId TEXT NOT NULL REFERENCES CustomerRefundDrafts(Id) ON DELETE RESTRICT,
            RecognitionId TEXT NOT NULL REFERENCES CustomerLedgerEntries(Id) ON DELETE RESTRICT,
            AmountMinor INTEGER NOT NULL,
            PRIMARY KEY (DraftId,RecognitionId),
            CONSTRAINT CK_RefundFunding_Amount CHECK(typeof(AmountMinor)='integer' AND AmountMinor>0)
        );
        INSERT INTO CustomerRefundFunding (DraftId,RecognitionId,AmountMinor) SELECT DraftId,RecognitionId,AmountMinor FROM BeforeRefundPosting_CustomerRefundFunding;
        INSERT INTO RefundPostingPreservation SELECT
            (SELECT count(*) FROM CustomerRefundFunding)=(SELECT count(*) FROM BeforeRefundPosting_CustomerRefundFunding)
            AND NOT EXISTS (SELECT DraftId,RecognitionId,AmountMinor FROM CustomerRefundFunding EXCEPT SELECT DraftId,RecognitionId,AmountMinor FROM BeforeRefundPosting_CustomerRefundFunding)
            AND NOT EXISTS (SELECT DraftId,RecognitionId,AmountMinor FROM BeforeRefundPosting_CustomerRefundFunding EXCEPT SELECT DraftId,RecognitionId,AmountMinor FROM CustomerRefundFunding);
        CREATE TABLE CustomerRefundReservations (
            Id TEXT NOT NULL PRIMARY KEY,
            DraftId TEXT NOT NULL, RecognitionId TEXT NOT NULL,
            OriginalId TEXT REFERENCES CustomerRefundReservations(Id) ON DELETE RESTRICT,
            ActorId TEXT NOT NULL REFERENCES Users(Id) ON DELETE RESTRICT, PostedUtc TEXT NOT NULL,
            AmountMinor INTEGER NOT NULL,
            FOREIGN KEY (DraftId,RecognitionId) REFERENCES CustomerRefundFunding(DraftId,RecognitionId) ON DELETE RESTRICT,
            CONSTRAINT CK_RefundReservation_Amount CHECK(typeof(AmountMinor)='integer' AND AmountMinor>0)
        );
        INSERT INTO CustomerRefundReservations (Id,DraftId,RecognitionId,OriginalId,ActorId,PostedUtc,AmountMinor) SELECT Id,DraftId,RecognitionId,OriginalId,ActorId,PostedUtc,AmountMinor FROM BeforeRefundPosting_CustomerRefundReservations;
        INSERT INTO RefundPostingPreservation SELECT
            (SELECT count(*) FROM CustomerRefundReservations)=(SELECT count(*) FROM BeforeRefundPosting_CustomerRefundReservations)
            AND NOT EXISTS (SELECT Id,DraftId,RecognitionId,OriginalId,ActorId,PostedUtc,AmountMinor FROM CustomerRefundReservations EXCEPT SELECT Id,DraftId,RecognitionId,OriginalId,ActorId,PostedUtc,AmountMinor FROM BeforeRefundPosting_CustomerRefundReservations)
            AND NOT EXISTS (SELECT Id,DraftId,RecognitionId,OriginalId,ActorId,PostedUtc,AmountMinor FROM BeforeRefundPosting_CustomerRefundReservations EXCEPT SELECT Id,DraftId,RecognitionId,OriginalId,ActorId,PostedUtc,AmountMinor FROM CustomerRefundReservations);
        DELETE FROM BeforeRefundPosting_CustomerRefundReservations WHERE OriginalId IS NOT NULL;
        DROP TABLE BeforeRefundPosting_CustomerRefundReservations;
        DROP TABLE BeforeRefundPosting_CustomerRefundFunding;
        DROP TABLE BeforeRefundPosting_ReceiptPaymentReversals;
        DELETE FROM BeforeRefundPosting_PaymentAllocationEvents WHERE OriginalId IS NOT NULL;
        DROP TABLE BeforeRefundPosting_PaymentAllocationEvents;
        DELETE FROM BeforeRefundPosting_CustomerLedgerEntries WHERE OriginalId IS NOT NULL;
        DROP TABLE BeforeRefundPosting_CustomerLedgerEntries;
        CREATE INDEX IX_ReceiptPaymentReversals_RecognitionId ON ReceiptPaymentReversals(RecognitionId);
        CREATE INDEX IX_ReceiptPaymentReversals_CompanyId_FinancialYearId ON ReceiptPaymentReversals(CompanyId,FinancialYearId);
        CREATE INDEX IX_ReceiptPaymentReversals_ActorId ON ReceiptPaymentReversals(ActorId);
        CREATE UNIQUE INDEX UX_CustomerLedger_Event ON CustomerLedgerEntries (CompanyId, Source, DocumentId);
        CREATE UNIQUE INDEX UX_CustomerLedger_Reversal ON CustomerLedgerEntries (OriginalId) WHERE OriginalId IS NOT NULL AND Source<>'ReceiptPaymentReversal';
        CREATE INDEX IX_CustomerLedger_Original_Effective ON CustomerLedgerEntries (OriginalId,EffectiveDate);
        CREATE INDEX IX_CustomerLedger_Chronology ON CustomerLedgerEntries
            (CompanyId, CustomerId, EffectiveDate, PostedUtc, Id);
        CREATE INDEX IX_CustomerLedgerEntries_ActorId ON CustomerLedgerEntries (ActorId);
        CREATE INDEX IX_CustomerLedgerEntries_CompanyId_FinancialYearId ON CustomerLedgerEntries (CompanyId, FinancialYearId);
        CREATE UNIQUE INDEX IX_PaymentAllocationEvents_CompanyId_OperationId_Line ON PaymentAllocationEvents(CompanyId,OperationId,Line);
        CREATE INDEX IX_PaymentAllocationEvents_CompanyId_CustomerId ON PaymentAllocationEvents(CompanyId,CustomerId);
        CREATE INDEX IX_PaymentAllocationEvents_CompanyId_InvoiceId_EffectiveDate ON PaymentAllocationEvents(CompanyId,InvoiceId,EffectiveDate);
        CREATE INDEX IX_PaymentAllocationEvents_InvoiceId ON PaymentAllocationEvents(InvoiceId);
        CREATE INDEX IX_PaymentAllocationEvents_CompanyId_FinancialYearId ON PaymentAllocationEvents(CompanyId,FinancialYearId);
        CREATE INDEX IX_PaymentAllocationEvents_RecognitionId_EffectiveDate ON PaymentAllocationEvents(RecognitionId,EffectiveDate);
        CREATE INDEX IX_PaymentAllocationEvents_OriginalId ON PaymentAllocationEvents(OriginalId);
        CREATE INDEX IX_PaymentAllocationEvents_ActorId ON PaymentAllocationEvents(ActorId);
        CREATE INDEX IX_CustomerRefundFunding_RecognitionId ON CustomerRefundFunding(RecognitionId);
        CREATE INDEX IX_CustomerRefundReservations_RecognitionId ON CustomerRefundReservations(RecognitionId);
        CREATE INDEX IX_CustomerRefundReservations_DraftId_RecognitionId ON CustomerRefundReservations(DraftId,RecognitionId);
        CREATE INDEX IX_CustomerRefundReservations_OriginalId ON CustomerRefundReservations(OriginalId);
        CREATE INDEX IX_CustomerRefundReservations_ActorId ON CustomerRefundReservations(ActorId);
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
                         AND prior.Source IN ('Invoice','InvoiceReversal','ReceiptPayment','ChequeClearance','ChequeReturn','ReceiptPaymentReversal','RefundPayment')) OR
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
        CREATE TRIGGER RefundFunding_Validate BEFORE INSERT ON CustomerRefundFunding
        WHEN NOT EXISTS (
            SELECT 1 FROM CustomerRefundDrafts d JOIN CustomerLedgerEntries e
               ON e.CompanyId=d.CompanyId AND e.CustomerId=d.CustomerId
            WHERE d.Id=NEW.DraftId AND e.Id=NEW.RecognitionId
               AND e.Source IN ('ReceiptPayment','ChequeClearance') AND e.EffectiveDate<=d.RequestDate)
        BEGIN SELECT RAISE(ABORT,'Invalid refund funding scope'); END;
        CREATE TRIGGER RefundReservations_NoUpdate BEFORE UPDATE ON CustomerRefundReservations
        BEGIN SELECT RAISE(ABORT,'Refund reservation events are immutable'); END;
        CREATE TRIGGER RefundReservations_NoDelete BEFORE DELETE ON CustomerRefundReservations
        BEGIN SELECT RAISE(ABORT,'Refund reservation events are retained'); END;
        CREATE TRIGGER RefundReservations_Validate BEFORE INSERT ON CustomerRefundReservations
        BEGIN
            SELECT RAISE(ABORT,'Reservation event identity is already in use')
                WHERE EXISTS (SELECT 1 FROM CustomerRefundReservations WHERE Id=NEW.Id);
            SELECT RAISE(ABORT,'Invalid or unfunded reservation') WHERE NEW.OriginalId IS NULL AND NOT EXISTS (
                SELECT 1 FROM CustomerRefundFunding f JOIN CustomerRefundDrafts d ON d.Id=f.DraftId
                JOIN Customers c ON c.CompanyId=d.CompanyId AND c.Id=d.CustomerId AND c.Status='Active'
                JOIN FinancialYears y ON y.CompanyId=d.CompanyId AND y.Id=d.FinancialYearId AND y.Status='Open'
                JOIN CustomerLedgerEntries e ON e.Id=f.RecognitionId AND e.CompanyId=d.CompanyId AND e.CustomerId=d.CustomerId
                WHERE f.DraftId=NEW.DraftId AND f.RecognitionId=NEW.RecognitionId
                    AND d.RequestDate BETWEEN y.Start AND y.End AND e.EffectiveDate<=d.RequestDate
                    AND e.Source IN ('ReceiptPayment','ChequeClearance') AND NEW.AmountMinor=f.AmountMinor
                    AND NOT EXISTS (SELECT 1 FROM CustomerRefundReservations r WHERE r.DraftId=d.Id AND r.RecognitionId=e.Id
                        GROUP BY r.DraftId,r.RecognitionId HAVING SUM(CASE WHEN r.OriginalId IS NULL THEN r.AmountMinor ELSE -r.AmountMinor END)>0)
                    AND NEW.AmountMinor <= e.CreditMinor
                        - COALESCE((SELECT SUM(DebitMinor) FROM CustomerLedgerEntries WHERE OriginalId=e.Id),0)
                        - COALESCE((SELECT SUM(CASE WHEN OriginalId IS NULL THEN AmountMinor ELSE -AmountMinor END)
                                     FROM PaymentAllocationEvents WHERE RecognitionId=e.Id),0)
                        - COALESCE((SELECT SUM(CASE WHEN OriginalId IS NULL THEN AmountMinor ELSE -AmountMinor END)
                                     FROM CustomerRefundReservations WHERE RecognitionId=e.Id),0));
            SELECT RAISE(ABORT,'Invalid or excessive reservation release') WHERE NEW.OriginalId IS NOT NULL AND NOT EXISTS (
                SELECT 1 FROM CustomerRefundReservations r WHERE r.Id=NEW.OriginalId AND r.OriginalId IS NULL
                    AND r.DraftId=NEW.DraftId AND r.RecognitionId=NEW.RecognitionId
                    AND NEW.PostedUtc>=r.PostedUtc
                    AND NEW.AmountMinor<=r.AmountMinor-COALESCE((SELECT SUM(x.AmountMinor)
                        FROM CustomerRefundReservations x WHERE x.OriginalId=r.Id),0));
        END;
        CREATE TRIGGER RefundReservations_GuardAllocation BEFORE INSERT ON PaymentAllocationEvents
        WHEN NEW.OriginalId IS NULL AND EXISTS (
            SELECT 1 FROM CustomerLedgerEntries e JOIN CustomerRefundReservations r ON r.RecognitionId=e.Id
            WHERE e.Id=NEW.RecognitionId GROUP BY e.Id
            HAVING SUM(CASE WHEN r.OriginalId IS NULL THEN r.AmountMinor ELSE -r.AmountMinor END)>0
                AND NEW.AmountMinor>e.CreditMinor
                    - COALESCE((SELECT SUM(DebitMinor) FROM CustomerLedgerEntries WHERE OriginalId=e.Id),0)
                    - COALESCE((SELECT SUM(CASE WHEN OriginalId IS NULL THEN AmountMinor ELSE -AmountMinor END)
                                 FROM PaymentAllocationEvents WHERE RecognitionId=e.Id),0)
                    - SUM(CASE WHEN r.OriginalId IS NULL THEN r.AmountMinor ELSE -r.AmountMinor END))
        BEGIN SELECT RAISE(ABORT,'Allocation would consume a refund reservation'); END;
        CREATE TRIGGER RefundReservations_GuardReversal BEFORE INSERT ON CustomerLedgerEntries
        WHEN NEW.Source IN ('ReceiptPaymentReversal','ChequeReturn') AND EXISTS (
            SELECT 1 FROM CustomerLedgerEntries e JOIN CustomerRefundReservations r ON r.RecognitionId=e.Id
            WHERE e.Id=NEW.OriginalId GROUP BY e.Id
            HAVING SUM(CASE WHEN r.OriginalId IS NULL THEN r.AmountMinor ELSE -r.AmountMinor END)>0
                AND NEW.DebitMinor>e.CreditMinor
                    - COALESCE((SELECT SUM(DebitMinor) FROM CustomerLedgerEntries WHERE OriginalId=e.Id),0)
                    - COALESCE((SELECT SUM(CASE WHEN OriginalId IS NULL THEN AmountMinor ELSE -AmountMinor END)
                                 FROM PaymentAllocationEvents WHERE RecognitionId=e.Id),0)
                    - SUM(CASE WHEN r.OriginalId IS NULL THEN r.AmountMinor ELSE -r.AmountMinor END))
        BEGIN SELECT RAISE(ABORT,'Reversal would consume a refund reservation'); END;
        CREATE TRIGGER RefundFunding_FreezeInsert BEFORE INSERT ON CustomerRefundFunding
        WHEN EXISTS (SELECT 1 FROM CustomerRefundDecisions WHERE DraftId=NEW.DraftId)
        BEGIN SELECT RAISE(ABORT,'Submitted refund funding is immutable'); END;
        CREATE TRIGGER RefundFunding_FreezeUpdate BEFORE UPDATE ON CustomerRefundFunding
        WHEN EXISTS (SELECT 1 FROM CustomerRefundDecisions WHERE DraftId IN (OLD.DraftId,NEW.DraftId))
        BEGIN SELECT RAISE(ABORT,'Submitted refund funding is immutable'); END;
        CREATE TRIGGER RefundFunding_FreezeDelete BEFORE DELETE ON CustomerRefundFunding
        WHEN EXISTS (SELECT 1 FROM CustomerRefundDecisions WHERE DraftId=OLD.DraftId)
        BEGIN SELECT RAISE(ABORT,'Submitted refund funding is retained'); END;
        CREATE TABLE RefundPaymentPreparations (
            DraftId TEXT NOT NULL PRIMARY KEY REFERENCES CustomerRefundDrafts(Id) ON DELETE RESTRICT,
            Version INTEGER NOT NULL, PaymentJson TEXT NOT NULL,
            ActorId TEXT NOT NULL REFERENCES Users(Id) ON DELETE RESTRICT, UpdatedUtc TEXT NOT NULL
        );
        CREATE INDEX IX_RefundPaymentPreparations_ActorId ON RefundPaymentPreparations(ActorId);
        CREATE TABLE RefundPaymentReapprovals (
            Id TEXT NOT NULL PRIMARY KEY, DraftId TEXT NOT NULL REFERENCES CustomerRefundDrafts(Id) ON DELETE RESTRICT,
            ActorId TEXT NOT NULL REFERENCES Users(Id) ON DELETE RESTRICT, RequestVersion INTEGER NOT NULL,
            PolicyEvidence TEXT NOT NULL, PostedUtc TEXT NOT NULL
        );
        CREATE INDEX IX_RefundPaymentReapprovals_DraftId ON RefundPaymentReapprovals(DraftId);
        CREATE INDEX IX_RefundPaymentReapprovals_ActorId ON RefundPaymentReapprovals(ActorId);
        CREATE TABLE CustomerPostedRefunds (
            DraftId TEXT NOT NULL PRIMARY KEY REFERENCES CustomerRefundDrafts(Id) ON DELETE RESTRICT,
            CompanyId TEXT NOT NULL, NumberLedgerId TEXT NOT NULL REFERENCES DocumentNumberLedger(Id) ON DELETE RESTRICT,
            OperationId TEXT NOT NULL, ActorId TEXT NOT NULL REFERENCES Users(Id) ON DELETE RESTRICT,
            RequestVersion INTEGER NOT NULL, PreparationVersion INTEGER NOT NULL,
            Number TEXT NOT NULL, PolicyEvidence TEXT NOT NULL, PostedUtc TEXT NOT NULL,
            UNIQUE(CompanyId,DraftId)
        );
        CREATE UNIQUE INDEX IX_CustomerPostedRefunds_NumberLedgerId ON CustomerPostedRefunds(NumberLedgerId);
        CREATE UNIQUE INDEX IX_CustomerPostedRefunds_CompanyId_OperationId ON CustomerPostedRefunds(CompanyId,OperationId);
        CREATE INDEX IX_CustomerPostedRefunds_ActorId ON CustomerPostedRefunds(ActorId);
        CREATE TABLE RefundPaymentLines (
            Id TEXT NOT NULL PRIMARY KEY, DraftId TEXT NOT NULL, CompanyId TEXT NOT NULL, Line INTEGER NOT NULL,
            AmountMinor INTEGER NOT NULL, EffectiveDate TEXT NOT NULL, Mode TEXT NOT NULL,
            Account TEXT NOT NULL, Reference TEXT NOT NULL, Remarks TEXT NOT NULL, DuplicateKey TEXT,
            FOREIGN KEY (CompanyId,DraftId) REFERENCES CustomerPostedRefunds(CompanyId,DraftId) ON DELETE RESTRICT,
            UNIQUE(DraftId,Id),
            CONSTRAINT CK_RefundPayment_Line CHECK(typeof(AmountMinor)='integer' AND AmountMinor>0 AND Line>0 AND
               ((Mode='Cash' AND DuplicateKey IS NULL) OR
                (Mode IN ('Bank Transfer','UPI','Card Refund') AND length(coalesce(DuplicateKey,''))=64)))
        );
        CREATE INDEX IX_RefundPaymentLines_CompanyId_DraftId ON RefundPaymentLines(CompanyId,DraftId);
        CREATE UNIQUE INDEX IX_RefundPaymentLines_DraftId_Line ON RefundPaymentLines(DraftId,Line);
        CREATE UNIQUE INDEX IX_RefundPaymentLines_CompanyId_DuplicateKey ON RefundPaymentLines(CompanyId,DuplicateKey) WHERE DuplicateKey IS NOT NULL;
        CREATE TABLE RefundPaymentFunding (
            PaymentId TEXT NOT NULL, DraftId TEXT NOT NULL, RecognitionId TEXT NOT NULL, AmountMinor INTEGER NOT NULL,
            PRIMARY KEY (PaymentId,RecognitionId),
            FOREIGN KEY (DraftId,PaymentId) REFERENCES RefundPaymentLines(DraftId,Id) ON DELETE RESTRICT,
            FOREIGN KEY (DraftId,RecognitionId) REFERENCES CustomerRefundFunding(DraftId,RecognitionId) ON DELETE RESTRICT,
            CONSTRAINT CK_RefundPaymentFunding_Amount CHECK(typeof(AmountMinor)='integer' AND AmountMinor>0)
        );
        CREATE INDEX IX_RefundPaymentFunding_DraftId_PaymentId ON RefundPaymentFunding(DraftId,PaymentId);
        CREATE INDEX IX_RefundPaymentFunding_DraftId_RecognitionId ON RefundPaymentFunding(DraftId,RecognitionId);
        CREATE INDEX IX_RefundPaymentFunding_RecognitionId ON RefundPaymentFunding(RecognitionId);
        CREATE TRIGGER RefundPosted_Validate BEFORE INSERT ON CustomerPostedRefunds
        WHEN NOT EXISTS (
          SELECT 1 FROM CustomerRefundDrafts d
          JOIN FinancialYears y ON y.Id=d.FinancialYearId AND y.CompanyId=d.CompanyId AND y.Status='Open'
          JOIN DocumentNumberLedger n ON n.Id=NEW.NumberLedgerId AND n.CompanyId=d.CompanyId AND n.FinancialYearId=y.Id
          JOIN DocumentNumberingSeries s ON s.Id=n.SeriesId AND s.CompanyId=n.CompanyId AND s.DocumentType='CUSTOMER_ADVANCE_REFUND'
          WHERE d.Id=NEW.DraftId AND d.CompanyId=NEW.CompanyId AND d.State='Reserved' AND d.Version=NEW.RequestVersion
            AND n.Status='Issued' AND n.CompleteNumber=NEW.Number AND
            (SELECT State FROM CustomerRefundDecisions WHERE DraftId=d.Id ORDER BY Version DESC LIMIT 1)
                IN ('Approved','Authorized Without Separate Approval') AND
            EXISTS (SELECT 1 FROM RefundPaymentPreparations WHERE DraftId=d.Id AND Version=NEW.PreparationVersion))
        BEGIN SELECT RAISE(ABORT,'Invalid refund document scope or state'); END;
        CREATE TRIGGER RefundPaymentLine_Validate BEFORE INSERT ON RefundPaymentLines
        WHEN NOT EXISTS (
          SELECT 1 FROM CustomerPostedRefunds p JOIN CustomerRefundDrafts d ON d.Id=p.DraftId
          JOIN FinancialYears y ON y.Id=d.FinancialYearId AND y.CompanyId=d.CompanyId AND y.Status='Open'
          WHERE p.DraftId=NEW.DraftId AND p.CompanyId=NEW.CompanyId
            AND NEW.EffectiveDate BETWEEN d.RequestDate AND y.End
            AND NEW.AmountMinor <= d.AmountMinor-COALESCE((SELECT SUM(AmountMinor) FROM RefundPaymentLines WHERE DraftId=d.Id),0))
          OR EXISTS (SELECT 1 FROM RefundPaymentLines l JOIN CustomerLedgerEntries e
            ON e.Source='RefundPayment' AND e.DocumentId=l.Id WHERE l.DraftId=NEW.DraftId)
        BEGIN SELECT RAISE(ABORT,'Invalid or finalized refund payment line'); END;
        CREATE TRIGGER RefundPaymentFunding_Validate BEFORE INSERT ON RefundPaymentFunding
        WHEN NOT EXISTS (
          SELECT 1 FROM CustomerRefundFunding f JOIN RefundPaymentLines p ON p.DraftId=f.DraftId
          WHERE f.DraftId=NEW.DraftId AND f.RecognitionId=NEW.RecognitionId AND p.Id=NEW.PaymentId
            AND NEW.AmountMinor <= f.AmountMinor-COALESCE((SELECT SUM(AmountMinor) FROM RefundPaymentFunding
                 WHERE DraftId=f.DraftId AND RecognitionId=f.RecognitionId),0)
            AND NEW.AmountMinor <= p.AmountMinor-COALESCE((SELECT SUM(AmountMinor) FROM RefundPaymentFunding
                 WHERE PaymentId=p.Id),0))
          OR EXISTS (SELECT 1 FROM RefundPaymentLines l JOIN CustomerLedgerEntries e
            ON e.Source='RefundPayment' AND e.DocumentId=l.Id WHERE l.DraftId=NEW.DraftId)
        BEGIN SELECT RAISE(ABORT,'Invalid or finalized refund funding assignment'); END;
        CREATE TRIGGER RefundPaymentLedger_Validate BEFORE INSERT ON CustomerLedgerEntries
        WHEN NEW.Source='RefundPayment' AND NOT EXISTS (
            SELECT 1 FROM RefundPaymentLines l JOIN CustomerPostedRefunds p ON p.DraftId=l.DraftId AND p.CompanyId=l.CompanyId
            JOIN CustomerRefundDrafts d ON d.Id=p.DraftId
            WHERE l.Id=NEW.DocumentId AND p.CompanyId=NEW.CompanyId AND d.CustomerId=NEW.CustomerId
                AND d.FinancialYearId=NEW.FinancialYearId AND l.AmountMinor=NEW.DebitMinor
                AND l.EffectiveDate=NEW.EffectiveDate AND p.ActorId=NEW.ActorId AND p.Number=NEW.Reference AND p.PostedUtc=NEW.PostedUtc
                AND l.AmountMinor=(SELECT SUM(AmountMinor) FROM RefundPaymentFunding WHERE PaymentId=l.Id)
                AND d.AmountMinor=(SELECT SUM(AmountMinor) FROM RefundPaymentLines WHERE DraftId=d.Id)
                AND NOT EXISTS (SELECT 1 FROM RefundPaymentLines x WHERE x.DraftId=d.Id AND x.AmountMinor<>
                    COALESCE((SELECT SUM(AmountMinor) FROM RefundPaymentFunding WHERE PaymentId=x.Id),0)))
        BEGIN SELECT RAISE(ABORT,'Refund debit does not match a fully funded payment'); END;
        CREATE TRIGGER RefundPosted_BlockRelease BEFORE INSERT ON CustomerRefundReservations
        WHEN NEW.OriginalId IS NOT NULL AND EXISTS (SELECT 1 FROM CustomerPostedRefunds p WHERE p.DraftId=NEW.DraftId)
        BEGIN SELECT RAISE(ABORT,'Posted refund funding cannot be released'); END;
        CREATE TRIGGER RefundPosted_BlockDecision BEFORE INSERT ON CustomerRefundDecisions
        WHEN EXISTS (SELECT 1 FROM CustomerPostedRefunds p WHERE p.DraftId=NEW.DraftId)
        BEGIN SELECT RAISE(ABORT,'The refund is already posted'); END;
        CREATE TRIGGER RefundPosted_FreezePreparation BEFORE UPDATE ON RefundPaymentPreparations
        WHEN EXISTS (SELECT 1 FROM CustomerPostedRefunds p WHERE p.DraftId=OLD.DraftId)
        BEGIN SELECT RAISE(ABORT,'Posted refund preparation is frozen'); END;
        CREATE TRIGGER RefundPosted_RetainPreparation BEFORE DELETE ON RefundPaymentPreparations
        WHEN EXISTS (SELECT 1 FROM CustomerPostedRefunds p WHERE p.DraftId=OLD.DraftId)
        BEGIN SELECT RAISE(ABORT,'Posted refund preparation is retained'); END;
        CREATE TRIGGER RefundPosted_NoPreparationReplace BEFORE INSERT ON RefundPaymentPreparations
        WHEN EXISTS (SELECT 1 FROM CustomerPostedRefunds p WHERE p.DraftId=NEW.DraftId)
        BEGIN SELECT RAISE(ABORT,'Posted refund preparation cannot be replaced'); END;
        CREATE TRIGGER CustomerPostedRefunds_NoUpdate BEFORE UPDATE ON CustomerPostedRefunds
        BEGIN SELECT RAISE(ABORT,'Posted refund records are immutable'); END;
        CREATE TRIGGER CustomerPostedRefunds_NoDelete BEFORE DELETE ON CustomerPostedRefunds
        BEGIN SELECT RAISE(ABORT,'Posted refund records are immutable'); END;
        CREATE TRIGGER CustomerPostedRefunds_NoReplace BEFORE INSERT ON CustomerPostedRefunds
        WHEN EXISTS (SELECT 1 FROM CustomerPostedRefunds WHERE DraftId=NEW.DraftId OR NumberLedgerId=NEW.NumberLedgerId
            OR (CompanyId=NEW.CompanyId AND OperationId=NEW.OperationId))
        BEGIN SELECT RAISE(ABORT,'Posted refund records are immutable'); END;
        CREATE TRIGGER RefundPaymentLines_NoUpdate BEFORE UPDATE ON RefundPaymentLines
        BEGIN SELECT RAISE(ABORT,'Posted refund records are immutable'); END;
        CREATE TRIGGER RefundPaymentLines_NoDelete BEFORE DELETE ON RefundPaymentLines
        BEGIN SELECT RAISE(ABORT,'Posted refund records are immutable'); END;
        CREATE TRIGGER RefundPaymentLines_NoReplace BEFORE INSERT ON RefundPaymentLines
        WHEN EXISTS (SELECT 1 FROM RefundPaymentLines WHERE Id=NEW.Id OR (DraftId=NEW.DraftId AND Line=NEW.Line)
            OR (CompanyId=NEW.CompanyId AND DuplicateKey=NEW.DuplicateKey))
        BEGIN SELECT RAISE(ABORT,'Posted refund records are immutable'); END;
        CREATE TRIGGER RefundPaymentFunding_NoUpdate BEFORE UPDATE ON RefundPaymentFunding
        BEGIN SELECT RAISE(ABORT,'Posted refund records are immutable'); END;
        CREATE TRIGGER RefundPaymentFunding_NoDelete BEFORE DELETE ON RefundPaymentFunding
        BEGIN SELECT RAISE(ABORT,'Posted refund records are immutable'); END;
        CREATE TRIGGER RefundPaymentFunding_NoReplace BEFORE INSERT ON RefundPaymentFunding
        WHEN EXISTS (SELECT 1 FROM RefundPaymentFunding WHERE PaymentId=NEW.PaymentId AND RecognitionId=NEW.RecognitionId)
        BEGIN SELECT RAISE(ABORT,'Posted refund records are immutable'); END;
        CREATE TRIGGER RefundPaymentReapprovals_NoUpdate BEFORE UPDATE ON RefundPaymentReapprovals
        BEGIN SELECT RAISE(ABORT,'Posted refund records are immutable'); END;
        CREATE TRIGGER RefundPaymentReapprovals_NoDelete BEFORE DELETE ON RefundPaymentReapprovals
        BEGIN SELECT RAISE(ABORT,'Posted refund records are immutable'); END;
        CREATE TRIGGER RefundPaymentReapprovals_NoReplace BEFORE INSERT ON RefundPaymentReapprovals
        WHEN EXISTS (SELECT 1 FROM RefundPaymentReapprovals WHERE Id=NEW.Id)
        BEGIN SELECT RAISE(ABORT,'Posted refund records are immutable'); END;
        CREATE TRIGGER RefundReservations_YearClose BEFORE UPDATE OF Status,Start,End ON FinancialYears
        WHEN OLD.Status='Open' AND EXISTS (
            SELECT 1 FROM CustomerRefundDrafts d JOIN CustomerRefundReservations r ON r.DraftId=d.Id
            WHERE d.CompanyId=OLD.CompanyId AND d.FinancialYearId=OLD.Id
                AND (NEW.Status<>'Open' OR d.RequestDate NOT BETWEEN NEW.Start AND NEW.End)
            GROUP BY r.DraftId,r.RecognitionId HAVING SUM(CASE WHEN r.OriginalId IS NULL THEN r.AmountMinor ELSE -r.AmountMinor END)>
                COALESCE((SELECT SUM(f.AmountMinor) FROM RefundPaymentFunding f JOIN RefundPaymentLines l ON l.Id=f.PaymentId
                    WHERE f.DraftId=r.DraftId AND f.RecognitionId=r.RecognitionId AND l.EffectiveDate<=date('now','localtime')),0))
        BEGIN SELECT RAISE(ABORT,'Resolve unpaid refund reservations before closing or changing the financial year'); END;
        INSERT INTO RefundPostingPreservation SELECT
            (SELECT foreign_keys FROM pragma_foreign_keys)=1
            AND (SELECT count(*) FROM pragma_integrity_check WHERE integrity_check='ok')=1
            AND NOT EXISTS (SELECT 1 FROM pragma_integrity_check WHERE integrity_check<>'ok')
            AND NOT EXISTS (SELECT 1 FROM pragma_foreign_key_check)
            AND NOT EXISTS (SELECT 1 FROM sqlite_schema WHERE instr(coalesce(sql,''),'BeforeRefundPosting_')>0)
            AND (SELECT count(*) FROM sqlite_schema WHERE type='index' AND name IN ('IX_RefundPaymentPreparations_ActorId','IX_RefundPaymentReapprovals_DraftId','IX_RefundPaymentReapprovals_ActorId','IX_CustomerPostedRefunds_NumberLedgerId','IX_CustomerPostedRefunds_CompanyId_OperationId','IX_CustomerPostedRefunds_ActorId','IX_RefundPaymentLines_CompanyId_DraftId','IX_RefundPaymentLines_DraftId_Line','IX_RefundPaymentLines_CompanyId_DuplicateKey','IX_RefundPaymentFunding_DraftId_PaymentId','IX_RefundPaymentFunding_DraftId_RecognitionId','IX_RefundPaymentFunding_RecognitionId'))=12
            AND (SELECT count(*) FROM sqlite_schema WHERE type='trigger' AND name IN ('RefundPosted_Validate','RefundPaymentLine_Validate','RefundPaymentFunding_Validate','RefundPaymentLedger_Validate','RefundPosted_BlockRelease','RefundPosted_BlockDecision','RefundPosted_FreezePreparation','CustomerPostedRefunds_NoUpdate','CustomerPostedRefunds_NoDelete','CustomerPostedRefunds_NoReplace','RefundPaymentLines_NoUpdate','RefundPaymentLines_NoDelete','RefundPaymentLines_NoReplace','RefundPaymentFunding_NoUpdate','RefundPaymentFunding_NoDelete','RefundPaymentFunding_NoReplace','RefundPaymentReapprovals_NoUpdate','RefundPaymentReapprovals_NoDelete','RefundPaymentReapprovals_NoReplace','RefundPosted_RetainPreparation','RefundPosted_NoPreparationReplace'))=21
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('CustomerLedgerEntries') WHERE "table"='CustomerLedgerEntries' AND "from"='OriginalId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('PaymentAllocationEvents') WHERE "table"='CustomerLedgerEntries' AND "from"='RecognitionId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('ReceiptPaymentReversals') WHERE "table"='CustomerLedgerEntries' AND "from"='RecognitionId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('CustomerRefundFunding') WHERE "table"='CustomerLedgerEntries' AND "from"='RecognitionId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('CustomerRefundReservations') WHERE "table"='CustomerRefundFunding' AND "from"='RecognitionId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('CustomerRefundReservations') WHERE "table"='CustomerRefundReservations' AND "from"='OriginalId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('PaymentAllocationEvents') WHERE "table"='PaymentAllocationEvents' AND "from"='OriginalId' AND on_delete='RESTRICT')
            AND (SELECT count(*) FROM sqlite_schema WHERE type='index' AND name IN ('IX_ReceiptPaymentReversals_RecognitionId','IX_ReceiptPaymentReversals_CompanyId_FinancialYearId','IX_ReceiptPaymentReversals_ActorId','UX_CustomerLedger_Event','UX_CustomerLedger_Reversal','IX_CustomerLedger_Original_Effective','IX_CustomerLedger_Chronology','IX_CustomerLedgerEntries_ActorId','IX_CustomerLedgerEntries_CompanyId_FinancialYearId','IX_PaymentAllocationEvents_CompanyId_OperationId_Line','IX_PaymentAllocationEvents_CompanyId_CustomerId','IX_PaymentAllocationEvents_CompanyId_InvoiceId_EffectiveDate','IX_PaymentAllocationEvents_InvoiceId','IX_PaymentAllocationEvents_CompanyId_FinancialYearId','IX_PaymentAllocationEvents_RecognitionId_EffectiveDate','IX_PaymentAllocationEvents_OriginalId','IX_PaymentAllocationEvents_ActorId','IX_CustomerRefundFunding_RecognitionId','IX_CustomerRefundReservations_RecognitionId','IX_CustomerRefundReservations_DraftId_RecognitionId','IX_CustomerRefundReservations_OriginalId','IX_CustomerRefundReservations_ActorId'))=22
            AND (SELECT count(*) FROM sqlite_schema WHERE type='trigger' AND name IN ('ReceiptPaymentReversals_NoUpdate','ReceiptPaymentReversals_NoDelete','ReceiptPaymentReversals_Validate','CustomerLedger_NoUpdate','CustomerLedger_NoDelete','CustomerLedger_FinancialYearBoundaries','CustomerLedger_Validate','PaymentAllocationEvents_NoUpdate','PaymentAllocationEvents_NoDelete','PaymentAllocationEvents_Validate','PaymentAllocationEvents_BlockInvoiceCancellation','PaymentAllocationEvents_BlockAllocatedReturn','PaymentAllocationEvents_YearBoundaries','RefundFunding_Validate','RefundReservations_NoUpdate','RefundReservations_NoDelete','RefundReservations_Validate','RefundReservations_GuardAllocation','RefundReservations_GuardReversal','RefundFunding_FreezeInsert','RefundFunding_FreezeUpdate','RefundFunding_FreezeDelete','RefundReservations_YearClose'))=23
            AND EXISTS (SELECT 1 FROM sqlite_schema WHERE name='UX_CustomerLedger_Reversal'
                AND instr(sql,'WHERE OriginalId IS NOT NULL AND Source<>''ReceiptPaymentReversal''')>0);
        DROP TABLE temp.RefundPostingPreservation;
        """);

    protected override void Down(MigrationBuilder builder)=>
        throw new NotSupportedException("Downgrading would remove refund ledger support.");
}
