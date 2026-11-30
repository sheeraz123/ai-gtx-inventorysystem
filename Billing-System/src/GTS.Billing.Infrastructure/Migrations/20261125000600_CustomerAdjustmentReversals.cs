using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GTS.Billing.Infrastructure.Migrations;

[DbContext(typeof(BillingDbContext))]
[Migration("20261125000600_CustomerAdjustmentReversals")]
public sealed class CustomerAdjustmentReversals : Migration
{
    protected override void Up(MigrationBuilder builder)=>builder.Sql("""
        DROP TRIGGER AdjustmentLedger_Validate;
        DROP VIEW RefundFundingPositions;
        DROP TRIGGER RefundPaymentEvents_Validate;
        DROP TRIGGER RefundFundingRestorations_Validate;
        DROP TRIGGER RefundCorrectionLedger_Validate;
        DROP TRIGGER RefundPaymentEvents_NoUpdate;
        DROP TRIGGER RefundPaymentEvents_NoDelete;
        DROP TRIGGER RefundPaymentEvents_NoReplace;
        DROP TRIGGER RefundFundingRestorations_NoUpdate;
        DROP TRIGGER RefundFundingRestorations_NoDelete;
        DROP TRIGGER RefundFundingRestorations_NoReplace;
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
        DROP TRIGGER RefundPaymentLine_Validate;
        DROP TRIGGER RefundPaymentFunding_Validate;
        DROP TRIGGER RefundPaymentLedger_Validate;
        DROP TRIGGER RefundPosted_BlockRelease;
        DROP TRIGGER RefundPaymentLines_NoUpdate;
        DROP TRIGGER RefundPaymentLines_NoDelete;
        DROP TRIGGER RefundPaymentLines_NoReplace;
        DROP TRIGGER RefundPaymentFunding_NoUpdate;
        DROP TRIGGER RefundPaymentFunding_NoDelete;
        DROP TRIGGER RefundPaymentFunding_NoReplace;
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
        DROP INDEX IX_RefundPaymentLines_CompanyId_DraftId;
        DROP INDEX IX_RefundPaymentLines_DraftId_Line;
        DROP INDEX IX_RefundPaymentLines_CompanyId_DuplicateKey;
        DROP INDEX IX_RefundPaymentFunding_DraftId_PaymentId;
        DROP INDEX IX_RefundPaymentFunding_DraftId_RecognitionId;
        DROP INDEX IX_RefundPaymentFunding_RecognitionId;
        DROP INDEX IX_RefundPaymentEvents_PaymentId_Version;
        DROP INDEX IX_RefundPaymentEvents_OriginalLedgerId;
        DROP INDEX IX_RefundPaymentEvents_FinancialYearId;
        DROP INDEX IX_RefundPaymentEvents_ActorId;
        DROP INDEX IX_RefundFundingRestorations_PaymentId_RecognitionId;
        DROP INDEX IX_RefundFundingRestorations_RecognitionId;
        ALTER TABLE RefundFundingRestorations RENAME TO BeforeAdjustmentReversals_RefundFundingRestorations;
        ALTER TABLE RefundPaymentEvents RENAME TO BeforeAdjustmentReversals_RefundPaymentEvents;
        ALTER TABLE RefundPaymentFunding RENAME TO BeforeAdjustmentReversals_RefundPaymentFunding;
        ALTER TABLE RefundPaymentLines RENAME TO BeforeAdjustmentReversals_RefundPaymentLines;
        ALTER TABLE CustomerRefundReservations RENAME TO BeforeAdjustmentReversals_CustomerRefundReservations;
        ALTER TABLE CustomerRefundFunding RENAME TO BeforeAdjustmentReversals_CustomerRefundFunding;
        ALTER TABLE ReceiptPaymentReversals RENAME TO BeforeAdjustmentReversals_ReceiptPaymentReversals;
        ALTER TABLE PaymentAllocationEvents RENAME TO BeforeAdjustmentReversals_PaymentAllocationEvents;
        ALTER TABLE CustomerLedgerEntries RENAME TO BeforeAdjustmentReversals_CustomerLedgerEntries;
        CREATE TEMP TABLE AdjustmentReversalPreservation(Valid INTEGER NOT NULL CHECK(Valid=1));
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
                   (Source IN ('RefundPaymentReversal','RefundPaymentCancellation') AND OriginalId IS NOT NULL AND CutoffDate IS NULL
                    AND CreditMinor>0 AND DebitMinor=0) OR
                   (Source='DebitAdjustment' AND OriginalId IS NULL AND CutoffDate IS NULL AND DebitMinor>0 AND CreditMinor=0) OR (Source='CreditAdjustment' AND OriginalId IS NULL AND CutoffDate IS NULL AND CreditMinor>0 AND DebitMinor=0) OR
                   (Source='DebitAdjustmentReversal' AND OriginalId IS NOT NULL AND CutoffDate IS NULL AND CreditMinor>0 AND DebitMinor=0) OR (Source='CreditAdjustmentReversal' AND OriginalId IS NOT NULL AND CutoffDate IS NULL AND DebitMinor>0 AND CreditMinor=0) OR
                   (Source IN ('InvoiceReversal','OpeningReversal') AND OriginalId IS NOT NULL AND CutoffDate IS NULL))
        );
        INSERT INTO CustomerLedgerEntries (Id,CompanyId,CustomerId,FinancialYearId,Source,DocumentId,OriginalId,EffectiveDate,CutoffDate,PostedUtc,ActorId,DebitMinor,CreditMinor,Reference,Basis,Notes) SELECT Id,CompanyId,CustomerId,FinancialYearId,Source,DocumentId,OriginalId,EffectiveDate,CutoffDate,PostedUtc,ActorId,DebitMinor,CreditMinor,Reference,Basis,Notes FROM BeforeAdjustmentReversals_CustomerLedgerEntries;
        INSERT INTO AdjustmentReversalPreservation SELECT
            (SELECT count(*) FROM CustomerLedgerEntries)=(SELECT count(*) FROM BeforeAdjustmentReversals_CustomerLedgerEntries)
            AND NOT EXISTS (SELECT Id,CompanyId,CustomerId,FinancialYearId,Source,DocumentId,OriginalId,EffectiveDate,CutoffDate,PostedUtc,ActorId,DebitMinor,CreditMinor,Reference,Basis,Notes FROM CustomerLedgerEntries EXCEPT SELECT Id,CompanyId,CustomerId,FinancialYearId,Source,DocumentId,OriginalId,EffectiveDate,CutoffDate,PostedUtc,ActorId,DebitMinor,CreditMinor,Reference,Basis,Notes FROM BeforeAdjustmentReversals_CustomerLedgerEntries)
            AND NOT EXISTS (SELECT Id,CompanyId,CustomerId,FinancialYearId,Source,DocumentId,OriginalId,EffectiveDate,CutoffDate,PostedUtc,ActorId,DebitMinor,CreditMinor,Reference,Basis,Notes FROM BeforeAdjustmentReversals_CustomerLedgerEntries EXCEPT SELECT Id,CompanyId,CustomerId,FinancialYearId,Source,DocumentId,OriginalId,EffectiveDate,CutoffDate,PostedUtc,ActorId,DebitMinor,CreditMinor,Reference,Basis,Notes FROM CustomerLedgerEntries);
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
        INSERT INTO PaymentAllocationEvents (Id,CompanyId,CustomerId,RecognitionId,InvoiceId,FinancialYearId,OperationId,OriginalId,Line,AmountMinor,EffectiveDate,Method,Signature,Reason,ActorId,PostedUtc) SELECT Id,CompanyId,CustomerId,RecognitionId,InvoiceId,FinancialYearId,OperationId,OriginalId,Line,AmountMinor,EffectiveDate,Method,Signature,Reason,ActorId,PostedUtc FROM BeforeAdjustmentReversals_PaymentAllocationEvents;
        INSERT INTO AdjustmentReversalPreservation SELECT
            (SELECT count(*) FROM PaymentAllocationEvents)=(SELECT count(*) FROM BeforeAdjustmentReversals_PaymentAllocationEvents)
            AND NOT EXISTS (SELECT Id,CompanyId,CustomerId,RecognitionId,InvoiceId,FinancialYearId,OperationId,OriginalId,Line,AmountMinor,EffectiveDate,Method,Signature,Reason,ActorId,PostedUtc FROM PaymentAllocationEvents EXCEPT SELECT Id,CompanyId,CustomerId,RecognitionId,InvoiceId,FinancialYearId,OperationId,OriginalId,Line,AmountMinor,EffectiveDate,Method,Signature,Reason,ActorId,PostedUtc FROM BeforeAdjustmentReversals_PaymentAllocationEvents)
            AND NOT EXISTS (SELECT Id,CompanyId,CustomerId,RecognitionId,InvoiceId,FinancialYearId,OperationId,OriginalId,Line,AmountMinor,EffectiveDate,Method,Signature,Reason,ActorId,PostedUtc FROM BeforeAdjustmentReversals_PaymentAllocationEvents EXCEPT SELECT Id,CompanyId,CustomerId,RecognitionId,InvoiceId,FinancialYearId,OperationId,OriginalId,Line,AmountMinor,EffectiveDate,Method,Signature,Reason,ActorId,PostedUtc FROM PaymentAllocationEvents);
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
        INSERT INTO ReceiptPaymentReversals (Id,CompanyId,RecognitionId,FinancialYearId,AmountMinor,EffectiveDate,Reason,Reference,ActorId,PostedUtc) SELECT Id,CompanyId,RecognitionId,FinancialYearId,AmountMinor,EffectiveDate,Reason,Reference,ActorId,PostedUtc FROM BeforeAdjustmentReversals_ReceiptPaymentReversals;
        INSERT INTO AdjustmentReversalPreservation SELECT
            (SELECT count(*) FROM ReceiptPaymentReversals)=(SELECT count(*) FROM BeforeAdjustmentReversals_ReceiptPaymentReversals)
            AND NOT EXISTS (SELECT Id,CompanyId,RecognitionId,FinancialYearId,AmountMinor,EffectiveDate,Reason,Reference,ActorId,PostedUtc FROM ReceiptPaymentReversals EXCEPT SELECT Id,CompanyId,RecognitionId,FinancialYearId,AmountMinor,EffectiveDate,Reason,Reference,ActorId,PostedUtc FROM BeforeAdjustmentReversals_ReceiptPaymentReversals)
            AND NOT EXISTS (SELECT Id,CompanyId,RecognitionId,FinancialYearId,AmountMinor,EffectiveDate,Reason,Reference,ActorId,PostedUtc FROM BeforeAdjustmentReversals_ReceiptPaymentReversals EXCEPT SELECT Id,CompanyId,RecognitionId,FinancialYearId,AmountMinor,EffectiveDate,Reason,Reference,ActorId,PostedUtc FROM ReceiptPaymentReversals);
        CREATE TABLE CustomerRefundFunding (
            DraftId TEXT NOT NULL REFERENCES CustomerRefundDrafts(Id) ON DELETE RESTRICT,
            RecognitionId TEXT NOT NULL REFERENCES CustomerLedgerEntries(Id) ON DELETE RESTRICT,
            AmountMinor INTEGER NOT NULL,
            PRIMARY KEY (DraftId,RecognitionId),
            CONSTRAINT CK_RefundFunding_Amount CHECK(typeof(AmountMinor)='integer' AND AmountMinor>0)
        );
        INSERT INTO CustomerRefundFunding (DraftId,RecognitionId,AmountMinor) SELECT DraftId,RecognitionId,AmountMinor FROM BeforeAdjustmentReversals_CustomerRefundFunding;
        INSERT INTO AdjustmentReversalPreservation SELECT
            (SELECT count(*) FROM CustomerRefundFunding)=(SELECT count(*) FROM BeforeAdjustmentReversals_CustomerRefundFunding)
            AND NOT EXISTS (SELECT DraftId,RecognitionId,AmountMinor FROM CustomerRefundFunding EXCEPT SELECT DraftId,RecognitionId,AmountMinor FROM BeforeAdjustmentReversals_CustomerRefundFunding)
            AND NOT EXISTS (SELECT DraftId,RecognitionId,AmountMinor FROM BeforeAdjustmentReversals_CustomerRefundFunding EXCEPT SELECT DraftId,RecognitionId,AmountMinor FROM CustomerRefundFunding);
        CREATE TABLE CustomerRefundReservations (
            Id TEXT NOT NULL PRIMARY KEY,
            DraftId TEXT NOT NULL, RecognitionId TEXT NOT NULL,
            OriginalId TEXT REFERENCES CustomerRefundReservations(Id) ON DELETE RESTRICT,
            ActorId TEXT NOT NULL REFERENCES Users(Id) ON DELETE RESTRICT, PostedUtc TEXT NOT NULL,
            AmountMinor INTEGER NOT NULL,
            FOREIGN KEY (DraftId,RecognitionId) REFERENCES CustomerRefundFunding(DraftId,RecognitionId) ON DELETE RESTRICT,
            CONSTRAINT CK_RefundReservation_Amount CHECK(typeof(AmountMinor)='integer' AND AmountMinor>0)
        );
        INSERT INTO CustomerRefundReservations (Id,DraftId,RecognitionId,OriginalId,ActorId,PostedUtc,AmountMinor) SELECT Id,DraftId,RecognitionId,OriginalId,ActorId,PostedUtc,AmountMinor FROM BeforeAdjustmentReversals_CustomerRefundReservations;
        INSERT INTO AdjustmentReversalPreservation SELECT
            (SELECT count(*) FROM CustomerRefundReservations)=(SELECT count(*) FROM BeforeAdjustmentReversals_CustomerRefundReservations)
            AND NOT EXISTS (SELECT Id,DraftId,RecognitionId,OriginalId,ActorId,PostedUtc,AmountMinor FROM CustomerRefundReservations EXCEPT SELECT Id,DraftId,RecognitionId,OriginalId,ActorId,PostedUtc,AmountMinor FROM BeforeAdjustmentReversals_CustomerRefundReservations)
            AND NOT EXISTS (SELECT Id,DraftId,RecognitionId,OriginalId,ActorId,PostedUtc,AmountMinor FROM BeforeAdjustmentReversals_CustomerRefundReservations EXCEPT SELECT Id,DraftId,RecognitionId,OriginalId,ActorId,PostedUtc,AmountMinor FROM CustomerRefundReservations);
        CREATE TABLE RefundPaymentLines (
            Id TEXT NOT NULL PRIMARY KEY, DraftId TEXT NOT NULL, CompanyId TEXT NOT NULL, Line INTEGER NOT NULL,
            AmountMinor INTEGER NOT NULL, EffectiveDate TEXT NOT NULL, Mode TEXT NOT NULL,
            Account TEXT NOT NULL, Reference TEXT NOT NULL, Remarks TEXT NOT NULL, DuplicateKey TEXT, ChequeNumber TEXT NOT NULL DEFAULT '', ChequeDate TEXT,
            FOREIGN KEY (CompanyId,DraftId) REFERENCES CustomerPostedRefunds(CompanyId,DraftId) ON DELETE RESTRICT,
            UNIQUE(DraftId,Id),
            CONSTRAINT CK_RefundPayment_Line CHECK((Mode='Cheque' AND length(trim(ChequeNumber))>0 AND ChequeDate IS NOT NULL OR Mode<>'Cheque' AND ChequeNumber='' AND ChequeDate IS NULL) AND typeof(AmountMinor)='integer' AND AmountMinor>0 AND Line>0 AND
               ((Mode='Cash' AND DuplicateKey IS NULL) OR
                (Mode IN ('Bank Transfer','UPI','Card Refund','Cheque') AND length(coalesce(DuplicateKey,''))=64)))
        );
        INSERT INTO RefundPaymentLines (Id,DraftId,CompanyId,Line,AmountMinor,EffectiveDate,Mode,Account,Reference,Remarks,DuplicateKey,ChequeNumber,ChequeDate) SELECT Id,DraftId,CompanyId,Line,AmountMinor,EffectiveDate,Mode,Account,Reference,Remarks,DuplicateKey,ChequeNumber,ChequeDate FROM BeforeAdjustmentReversals_RefundPaymentLines;
        INSERT INTO AdjustmentReversalPreservation SELECT
            (SELECT count(*) FROM RefundPaymentLines)=(SELECT count(*) FROM BeforeAdjustmentReversals_RefundPaymentLines)
            AND NOT EXISTS (SELECT Id,DraftId,CompanyId,Line,AmountMinor,EffectiveDate,Mode,Account,Reference,Remarks,DuplicateKey,ChequeNumber,ChequeDate FROM RefundPaymentLines EXCEPT SELECT Id,DraftId,CompanyId,Line,AmountMinor,EffectiveDate,Mode,Account,Reference,Remarks,DuplicateKey,ChequeNumber,ChequeDate FROM BeforeAdjustmentReversals_RefundPaymentLines)
            AND NOT EXISTS (SELECT Id,DraftId,CompanyId,Line,AmountMinor,EffectiveDate,Mode,Account,Reference,Remarks,DuplicateKey,ChequeNumber,ChequeDate FROM BeforeAdjustmentReversals_RefundPaymentLines EXCEPT SELECT Id,DraftId,CompanyId,Line,AmountMinor,EffectiveDate,Mode,Account,Reference,Remarks,DuplicateKey,ChequeNumber,ChequeDate FROM RefundPaymentLines);
        CREATE TABLE RefundPaymentFunding (
            PaymentId TEXT NOT NULL, DraftId TEXT NOT NULL, RecognitionId TEXT NOT NULL, AmountMinor INTEGER NOT NULL,
            PRIMARY KEY (PaymentId,RecognitionId),
            FOREIGN KEY (DraftId,PaymentId) REFERENCES RefundPaymentLines(DraftId,Id) ON DELETE RESTRICT,
            FOREIGN KEY (DraftId,RecognitionId) REFERENCES CustomerRefundFunding(DraftId,RecognitionId) ON DELETE RESTRICT,
            CONSTRAINT CK_RefundPaymentFunding_Amount CHECK(typeof(AmountMinor)='integer' AND AmountMinor>0)
        );
        INSERT INTO RefundPaymentFunding (PaymentId,DraftId,RecognitionId,AmountMinor) SELECT PaymentId,DraftId,RecognitionId,AmountMinor FROM BeforeAdjustmentReversals_RefundPaymentFunding;
        INSERT INTO AdjustmentReversalPreservation SELECT
            (SELECT count(*) FROM RefundPaymentFunding)=(SELECT count(*) FROM BeforeAdjustmentReversals_RefundPaymentFunding)
            AND NOT EXISTS (SELECT PaymentId,DraftId,RecognitionId,AmountMinor FROM RefundPaymentFunding EXCEPT SELECT PaymentId,DraftId,RecognitionId,AmountMinor FROM BeforeAdjustmentReversals_RefundPaymentFunding)
            AND NOT EXISTS (SELECT PaymentId,DraftId,RecognitionId,AmountMinor FROM BeforeAdjustmentReversals_RefundPaymentFunding EXCEPT SELECT PaymentId,DraftId,RecognitionId,AmountMinor FROM RefundPaymentFunding);
        CREATE TABLE RefundPaymentEvents (
            Id TEXT NOT NULL PRIMARY KEY, PaymentId TEXT NOT NULL REFERENCES RefundPaymentLines(Id) ON DELETE RESTRICT,
            OriginalLedgerId TEXT REFERENCES CustomerLedgerEntries(Id) ON DELETE RESTRICT,
            FinancialYearId TEXT NOT NULL REFERENCES FinancialYears(Id) ON DELETE RESTRICT,
            ActorId TEXT NOT NULL REFERENCES Users(Id) ON DELETE RESTRICT,
            Version INTEGER NOT NULL CONSTRAINT CK_RefundEvent_Version CHECK(Version>0),
            Kind TEXT NOT NULL CONSTRAINT CK_RefundEvent_Kind CHECK(Kind IN ('Clear','Bounce','CancelCheque','Return','Reverse','CancelFuture')),
            AmountMinor INTEGER NOT NULL CONSTRAINT CK_RefundEvent_Amount CHECK(typeof(AmountMinor)='integer' AND AmountMinor>0),
            EffectiveDate TEXT NOT NULL, PostedUtc TEXT NOT NULL, Reason TEXT NOT NULL, Evidence TEXT NOT NULL,
            CONSTRAINT CK_RefundEvent_Evidence CHECK(length(trim(Evidence))>0 AND (Kind='Clear' OR length(trim(Reason))>0))
        );
        INSERT INTO RefundPaymentEvents (Id,PaymentId,OriginalLedgerId,FinancialYearId,ActorId,Version,Kind,AmountMinor,EffectiveDate,PostedUtc,Reason,Evidence) SELECT Id,PaymentId,OriginalLedgerId,FinancialYearId,ActorId,Version,Kind,AmountMinor,EffectiveDate,PostedUtc,Reason,Evidence FROM BeforeAdjustmentReversals_RefundPaymentEvents;
        INSERT INTO AdjustmentReversalPreservation SELECT
            (SELECT count(*) FROM RefundPaymentEvents)=(SELECT count(*) FROM BeforeAdjustmentReversals_RefundPaymentEvents)
            AND NOT EXISTS (SELECT Id,PaymentId,OriginalLedgerId,FinancialYearId,ActorId,Version,Kind,AmountMinor,EffectiveDate,PostedUtc,Reason,Evidence FROM RefundPaymentEvents EXCEPT SELECT Id,PaymentId,OriginalLedgerId,FinancialYearId,ActorId,Version,Kind,AmountMinor,EffectiveDate,PostedUtc,Reason,Evidence FROM BeforeAdjustmentReversals_RefundPaymentEvents)
            AND NOT EXISTS (SELECT Id,PaymentId,OriginalLedgerId,FinancialYearId,ActorId,Version,Kind,AmountMinor,EffectiveDate,PostedUtc,Reason,Evidence FROM BeforeAdjustmentReversals_RefundPaymentEvents EXCEPT SELECT Id,PaymentId,OriginalLedgerId,FinancialYearId,ActorId,Version,Kind,AmountMinor,EffectiveDate,PostedUtc,Reason,Evidence FROM RefundPaymentEvents);
        CREATE TABLE RefundFundingRestorations (
            EventId TEXT NOT NULL REFERENCES RefundPaymentEvents(Id) ON DELETE RESTRICT,
            PaymentId TEXT NOT NULL, RecognitionId TEXT NOT NULL,
            AmountMinor INTEGER NOT NULL CONSTRAINT CK_RefundRestoration_Amount CHECK(typeof(AmountMinor)='integer' AND AmountMinor>0),
            PRIMARY KEY(EventId,RecognitionId),
            FOREIGN KEY(PaymentId,RecognitionId) REFERENCES RefundPaymentFunding(PaymentId,RecognitionId) ON DELETE RESTRICT
        );
        INSERT INTO RefundFundingRestorations (EventId,PaymentId,RecognitionId,AmountMinor) SELECT EventId,PaymentId,RecognitionId,AmountMinor FROM BeforeAdjustmentReversals_RefundFundingRestorations;
        INSERT INTO AdjustmentReversalPreservation SELECT
            (SELECT count(*) FROM RefundFundingRestorations)=(SELECT count(*) FROM BeforeAdjustmentReversals_RefundFundingRestorations)
            AND NOT EXISTS (SELECT EventId,PaymentId,RecognitionId,AmountMinor FROM RefundFundingRestorations EXCEPT SELECT EventId,PaymentId,RecognitionId,AmountMinor FROM BeforeAdjustmentReversals_RefundFundingRestorations)
            AND NOT EXISTS (SELECT EventId,PaymentId,RecognitionId,AmountMinor FROM BeforeAdjustmentReversals_RefundFundingRestorations EXCEPT SELECT EventId,PaymentId,RecognitionId,AmountMinor FROM RefundFundingRestorations);
        DROP TABLE BeforeAdjustmentReversals_RefundFundingRestorations;
        DROP TABLE BeforeAdjustmentReversals_RefundPaymentEvents;
        DROP TABLE BeforeAdjustmentReversals_RefundPaymentFunding;
        DROP TABLE BeforeAdjustmentReversals_RefundPaymentLines;
        DELETE FROM BeforeAdjustmentReversals_CustomerRefundReservations WHERE OriginalId IS NOT NULL;
        DROP TABLE BeforeAdjustmentReversals_CustomerRefundReservations;
        DROP TABLE BeforeAdjustmentReversals_CustomerRefundFunding;
        DROP TABLE BeforeAdjustmentReversals_ReceiptPaymentReversals;
        DELETE FROM BeforeAdjustmentReversals_PaymentAllocationEvents WHERE OriginalId IS NOT NULL;
        DROP TABLE BeforeAdjustmentReversals_PaymentAllocationEvents;
        DELETE FROM BeforeAdjustmentReversals_CustomerLedgerEntries WHERE OriginalId IS NOT NULL;
        DROP TABLE BeforeAdjustmentReversals_CustomerLedgerEntries;
        CREATE INDEX IX_ReceiptPaymentReversals_RecognitionId ON ReceiptPaymentReversals(RecognitionId);
        CREATE INDEX IX_ReceiptPaymentReversals_CompanyId_FinancialYearId ON ReceiptPaymentReversals(CompanyId,FinancialYearId);
        CREATE INDEX IX_ReceiptPaymentReversals_ActorId ON ReceiptPaymentReversals(ActorId);
        CREATE UNIQUE INDEX UX_CustomerLedger_Event ON CustomerLedgerEntries (CompanyId, Source, DocumentId);
        CREATE UNIQUE INDEX UX_CustomerLedger_Reversal ON CustomerLedgerEntries (OriginalId) WHERE OriginalId IS NOT NULL AND Source<>'ReceiptPaymentReversal' AND Source<>'RefundPaymentReversal' AND Source<>'DebitAdjustmentReversal' AND Source<>'CreditAdjustmentReversal';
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
        CREATE INDEX IX_RefundPaymentLines_CompanyId_DraftId ON RefundPaymentLines(CompanyId,DraftId);
        CREATE UNIQUE INDEX IX_RefundPaymentLines_DraftId_Line ON RefundPaymentLines(DraftId,Line);
        CREATE UNIQUE INDEX IX_RefundPaymentLines_CompanyId_DuplicateKey ON RefundPaymentLines(CompanyId,DuplicateKey) WHERE DuplicateKey IS NOT NULL;
        CREATE INDEX IX_RefundPaymentFunding_DraftId_PaymentId ON RefundPaymentFunding(DraftId,PaymentId);
        CREATE INDEX IX_RefundPaymentFunding_DraftId_RecognitionId ON RefundPaymentFunding(DraftId,RecognitionId);
        CREATE INDEX IX_RefundPaymentFunding_RecognitionId ON RefundPaymentFunding(RecognitionId);
        CREATE UNIQUE INDEX IX_RefundPaymentEvents_PaymentId_Version ON RefundPaymentEvents(PaymentId,Version);
        CREATE INDEX IX_RefundPaymentEvents_OriginalLedgerId ON RefundPaymentEvents(OriginalLedgerId);
        CREATE INDEX IX_RefundPaymentEvents_FinancialYearId ON RefundPaymentEvents(FinancialYearId);
        CREATE INDEX IX_RefundPaymentEvents_ActorId ON RefundPaymentEvents(ActorId);
        CREATE INDEX IX_RefundFundingRestorations_PaymentId_RecognitionId ON RefundFundingRestorations(PaymentId,RecognitionId);
        CREATE INDEX IX_RefundFundingRestorations_RecognitionId ON RefundFundingRestorations(RecognitionId);
        CREATE VIEW RefundFundingPositions AS
            SELECT a.PaymentId,a.DraftId,a.RecognitionId,a.AmountMinor,l.EffectiveDate AS PlannedDate,
                (SELECT EffectiveDate FROM CustomerLedgerEntries WHERE CompanyId=l.CompanyId AND Source='RefundPayment' AND DocumentId=l.Id) AS RecognizedDate
            FROM RefundPaymentFunding a JOIN RefundPaymentLines l ON l.Id=a.PaymentId;
        CREATE TRIGGER RefundPaymentEvents_Validate BEFORE INSERT ON RefundPaymentEvents
        BEGIN
            SELECT RAISE(ABORT,'Invalid refund event or replay') WHERE EXISTS (SELECT 1 FROM RefundPaymentEvents WHERE Id=NEW.Id)
              OR NOT EXISTS (SELECT 1 FROM RefundPaymentLines l JOIN CustomerRefundDrafts d ON d.Id=l.DraftId AND d.CompanyId=l.CompanyId
                JOIN FinancialYears y ON y.Id=NEW.FinancialYearId AND y.CompanyId=d.CompanyId AND y.Status='Open'
                WHERE l.Id=NEW.PaymentId AND NEW.EffectiveDate BETWEEN y.Start AND y.End
                  AND NEW.EffectiveDate<=date('now','localtime') AND NEW.EffectiveDate>=d.RequestDate
                  AND NEW.Version=1+COALESCE((SELECT MAX(Version) FROM RefundPaymentEvents WHERE PaymentId=l.Id),0)
                  AND NOT EXISTS (SELECT 1 FROM RefundPaymentEvents WHERE PaymentId=l.Id AND EffectiveDate>NEW.EffectiveDate)
                  AND (CASE
                    WHEN NEW.Kind IN ('Clear','Bounce','CancelCheque') THEN l.Mode='Cheque' AND NEW.OriginalLedgerId IS NULL
                        AND NEW.AmountMinor=l.AmountMinor AND NEW.Version=1 AND NEW.EffectiveDate>=l.ChequeDate
                        AND (NEW.Kind<>'Clear' OR NEW.EffectiveDate>=l.EffectiveDate)
                    ELSE EXISTS (SELECT 1 FROM CustomerLedgerEntries e WHERE e.Id=NEW.OriginalLedgerId
                       AND e.Source='RefundPayment' AND e.CompanyId=l.CompanyId AND e.DocumentId=l.Id
                       AND e.CustomerId=d.CustomerId AND e.DebitMinor=l.AmountMinor
                       AND (CASE
                         WHEN NEW.Kind='Return' THEN l.Mode='Cheque' AND NEW.Version=2 AND NEW.AmountMinor=l.AmountMinor
                            AND NEW.EffectiveDate>=e.EffectiveDate
                            AND EXISTS (SELECT 1 FROM RefundPaymentEvents WHERE PaymentId=l.Id AND Kind='Clear')
                         WHEN NEW.Kind='CancelFuture' THEN l.Mode<>'Cheque' AND NEW.Version=1
                            AND NEW.AmountMinor=l.AmountMinor AND NEW.EffectiveDate<e.EffectiveDate
                            AND e.EffectiveDate>date('now','localtime') AND e.FinancialYearId=y.Id
                         WHEN NEW.Kind='Reverse' THEN l.Mode<>'Cheque' AND e.EffectiveDate<=NEW.EffectiveDate
                            AND NOT EXISTS (SELECT 1 FROM RefundPaymentEvents WHERE PaymentId=l.Id AND Kind='CancelFuture')
                            AND NEW.AmountMinor<=l.AmountMinor-COALESCE((SELECT SUM(AmountMinor) FROM RefundPaymentEvents
                                WHERE PaymentId=l.Id AND Kind='Reverse'),0)
                         ELSE 0 END))
                    END));
        END;
        CREATE TRIGGER RefundFundingRestorations_Validate BEFORE INSERT ON RefundFundingRestorations
        WHEN NOT EXISTS (SELECT 1 FROM RefundPaymentEvents e JOIN RefundPaymentFunding f ON f.PaymentId=e.PaymentId
            WHERE e.Id=NEW.EventId AND f.PaymentId=NEW.PaymentId AND f.RecognitionId=NEW.RecognitionId AND e.Kind<>'Clear'
            AND NEW.AmountMinor<=e.AmountMinor-COALESCE((SELECT SUM(AmountMinor) FROM RefundFundingRestorations WHERE EventId=e.Id),0)
            AND NEW.AmountMinor<=f.AmountMinor-COALESCE((SELECT SUM(r.AmountMinor) FROM RefundFundingRestorations r
                 WHERE r.PaymentId=f.PaymentId AND r.RecognitionId=f.RecognitionId),0)
            AND NOT EXISTS (SELECT 1 FROM CustomerLedgerEntries l WHERE l.DocumentId=e.Id AND l.Source IN ('RefundPaymentReversal','RefundPaymentCancellation')))
        BEGIN SELECT RAISE(ABORT,'Invalid or excessive refund funding restoration'); END;
        CREATE TRIGGER RefundCorrectionLedger_Validate BEFORE INSERT ON CustomerLedgerEntries
        WHEN NEW.Source IN ('RefundPaymentReversal','RefundPaymentCancellation') AND NOT EXISTS (
          SELECT 1 FROM RefundPaymentEvents e JOIN CustomerLedgerEntries o ON o.Id=e.OriginalLedgerId
            WHERE e.Id=NEW.DocumentId AND e.OriginalLedgerId=NEW.OriginalId AND o.CompanyId=NEW.CompanyId
            AND o.CustomerId=NEW.CustomerId AND o.Source='RefundPayment' AND e.AmountMinor=NEW.CreditMinor
            AND e.ActorId=NEW.ActorId AND e.PostedUtc=NEW.PostedUtc AND e.FinancialYearId=NEW.FinancialYearId
            AND NEW.Reference=o.Reference AND NEW.Notes=e.Reason
            AND NEW.CreditMinor<=o.DebitMinor-COALESCE((SELECT SUM(CreditMinor) FROM CustomerLedgerEntries WHERE OriginalId=o.Id),0)
            AND NEW.CreditMinor=(SELECT SUM(AmountMinor) FROM RefundFundingRestorations WHERE EventId=e.Id)
            AND (NEW.Source='RefundPaymentReversal' AND e.Kind IN ('Return','Reverse') AND NEW.EffectiveDate=e.EffectiveDate
              OR NEW.Source='RefundPaymentCancellation' AND e.Kind='CancelFuture' AND NEW.EffectiveDate=o.EffectiveDate))
        BEGIN SELECT RAISE(ABORT,'Refund correction does not match its source event'); END;
        CREATE TRIGGER RefundPaymentEvents_NoUpdate BEFORE UPDATE ON RefundPaymentEvents
        BEGIN SELECT RAISE(ABORT,'Refund correction evidence is immutable'); END;
        CREATE TRIGGER RefundPaymentEvents_NoDelete BEFORE DELETE ON RefundPaymentEvents
        BEGIN SELECT RAISE(ABORT,'Refund correction evidence is immutable'); END;
        CREATE TRIGGER RefundPaymentEvents_NoReplace BEFORE INSERT ON RefundPaymentEvents
        WHEN EXISTS (SELECT 1 FROM RefundPaymentEvents WHERE Id=NEW.Id OR (PaymentId=NEW.PaymentId AND Version=NEW.Version))
        BEGIN SELECT RAISE(ABORT,'Refund correction evidence is immutable'); END;
        CREATE TRIGGER RefundFundingRestorations_NoUpdate BEFORE UPDATE ON RefundFundingRestorations
        BEGIN SELECT RAISE(ABORT,'Refund correction evidence is immutable'); END;
        CREATE TRIGGER RefundFundingRestorations_NoDelete BEFORE DELETE ON RefundFundingRestorations
        BEGIN SELECT RAISE(ABORT,'Refund correction evidence is immutable'); END;
        CREATE TRIGGER RefundFundingRestorations_NoReplace BEFORE INSERT ON RefundFundingRestorations
        WHEN EXISTS (SELECT 1 FROM RefundFundingRestorations WHERE EventId=NEW.EventId AND RecognitionId=NEW.RecognitionId)
        BEGIN SELECT RAISE(ABORT,'Refund correction evidence is immutable'); END;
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
                    (NEW.Source NOT IN ('ReceiptPaymentReversal','RefundPaymentReversal','DebitAdjustmentReversal','CreditAdjustmentReversal') AND existing.OriginalId=NEW.OriginalId));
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
                         AND prior.Source IN ('Invoice','InvoiceReversal','ReceiptPayment','ChequeClearance','ChequeReturn','ReceiptPaymentReversal','RefundPayment','DebitAdjustment','CreditAdjustment','DebitAdjustmentReversal','CreditAdjustmentReversal')) OR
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
            WHERE NEW.OriginalId IS NOT NULL AND NEW.Source NOT IN ('ChequeReturn','ReceiptPaymentReversal','RefundPaymentReversal','RefundPaymentCancellation','DebitAdjustmentReversal','CreditAdjustmentReversal') AND NOT EXISTS (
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
                                     FROM CustomerRefundReservations WHERE RecognitionId=e.Id),0) + COALESCE((SELECT SUM(x.AmountMinor) FROM RefundFundingRestorations x WHERE x.RecognitionId=e.Id),0));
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
            HAVING SUM(CASE WHEN r.OriginalId IS NULL THEN r.AmountMinor ELSE -r.AmountMinor END)>COALESCE((SELECT SUM(x.AmountMinor) FROM RefundFundingRestorations x WHERE x.RecognitionId=e.Id),0)
                AND NEW.AmountMinor>e.CreditMinor
                    - COALESCE((SELECT SUM(DebitMinor) FROM CustomerLedgerEntries WHERE OriginalId=e.Id),0)
                    - COALESCE((SELECT SUM(CASE WHEN OriginalId IS NULL THEN AmountMinor ELSE -AmountMinor END)
                                 FROM PaymentAllocationEvents WHERE RecognitionId=e.Id),0)
                    - SUM(CASE WHEN r.OriginalId IS NULL THEN r.AmountMinor ELSE -r.AmountMinor END)+COALESCE((SELECT SUM(x.AmountMinor) FROM RefundFundingRestorations x WHERE x.RecognitionId=e.Id),0))
        BEGIN SELECT RAISE(ABORT,'Allocation would consume a refund reservation'); END;
        CREATE TRIGGER RefundReservations_GuardReversal BEFORE INSERT ON CustomerLedgerEntries
        WHEN NEW.Source IN ('ReceiptPaymentReversal','ChequeReturn') AND EXISTS (
            SELECT 1 FROM CustomerLedgerEntries e JOIN CustomerRefundReservations r ON r.RecognitionId=e.Id
            WHERE e.Id=NEW.OriginalId GROUP BY e.Id
            HAVING SUM(CASE WHEN r.OriginalId IS NULL THEN r.AmountMinor ELSE -r.AmountMinor END)>COALESCE((SELECT SUM(x.AmountMinor) FROM RefundFundingRestorations x WHERE x.RecognitionId=e.Id),0)
                AND NEW.DebitMinor>e.CreditMinor
                    - COALESCE((SELECT SUM(DebitMinor) FROM CustomerLedgerEntries WHERE OriginalId=e.Id),0)
                    - COALESCE((SELECT SUM(CASE WHEN OriginalId IS NULL THEN AmountMinor ELSE -AmountMinor END)
                                 FROM PaymentAllocationEvents WHERE RecognitionId=e.Id),0)
                    - SUM(CASE WHEN r.OriginalId IS NULL THEN r.AmountMinor ELSE -r.AmountMinor END)+COALESCE((SELECT SUM(x.AmountMinor) FROM RefundFundingRestorations x WHERE x.RecognitionId=e.Id),0))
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
                AND l.AmountMinor=NEW.DebitMinor AND p.Number=NEW.Reference
                AND (l.Mode<>'Cheque' AND d.FinancialYearId=NEW.FinancialYearId AND l.EffectiveDate=NEW.EffectiveDate
                     AND p.ActorId=NEW.ActorId AND p.PostedUtc=NEW.PostedUtc
                   OR l.Mode='Cheque' AND EXISTS (SELECT 1 FROM RefundPaymentEvents e WHERE e.PaymentId=l.Id AND e.Kind='Clear'
                     AND e.EffectiveDate=NEW.EffectiveDate AND e.FinancialYearId=NEW.FinancialYearId
                     AND e.ActorId=NEW.ActorId AND e.PostedUtc=NEW.PostedUtc))
                AND l.AmountMinor=(SELECT SUM(AmountMinor) FROM RefundPaymentFunding WHERE PaymentId=l.Id)
                AND d.AmountMinor=(SELECT SUM(AmountMinor) FROM RefundPaymentLines WHERE DraftId=d.Id)
                AND NOT EXISTS (SELECT 1 FROM RefundPaymentLines x WHERE x.DraftId=d.Id AND x.AmountMinor<>
                    COALESCE((SELECT SUM(AmountMinor) FROM RefundPaymentFunding WHERE PaymentId=x.Id),0)))
        BEGIN SELECT RAISE(ABORT,'Refund debit does not match a fully funded payment'); END;
        CREATE TRIGGER RefundPosted_BlockRelease BEFORE INSERT ON CustomerRefundReservations
        WHEN NEW.OriginalId IS NOT NULL AND EXISTS (SELECT 1 FROM CustomerPostedRefunds p WHERE p.DraftId=NEW.DraftId)
        BEGIN SELECT RAISE(ABORT,'Posted refund funding cannot be released'); END;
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
        CREATE TRIGGER RefundReservations_YearClose BEFORE UPDATE OF Status,Start,End ON FinancialYears
        WHEN OLD.Status='Open' AND EXISTS (
            SELECT 1 FROM CustomerRefundDrafts d JOIN CustomerRefundReservations r ON r.DraftId=d.Id
            WHERE d.CompanyId=OLD.CompanyId AND d.FinancialYearId=OLD.Id
                AND (NEW.Status<>'Open' OR d.RequestDate NOT BETWEEN NEW.Start AND NEW.End)
            GROUP BY r.DraftId,r.RecognitionId HAVING SUM(CASE WHEN r.OriginalId IS NULL THEN r.AmountMinor ELSE -r.AmountMinor END)>
                COALESCE((SELECT SUM(f.AmountMinor) FROM RefundPaymentFunding f JOIN RefundPaymentLines l ON l.Id=f.PaymentId
                    WHERE f.DraftId=r.DraftId AND f.RecognitionId=r.RecognitionId
                      AND EXISTS (SELECT 1 FROM CustomerLedgerEntries e WHERE e.CompanyId=l.CompanyId AND e.Source='RefundPayment'
                        AND e.DocumentId=l.Id AND e.EffectiveDate<=date('now','localtime'))),0)
                + COALESCE((SELECT SUM(x.AmountMinor) FROM RefundFundingRestorations x JOIN RefundPaymentEvents e ON e.Id=x.EventId
                    JOIN RefundPaymentLines l ON l.Id=x.PaymentId WHERE l.DraftId=r.DraftId AND x.RecognitionId=r.RecognitionId
                    AND e.Kind IN ('Bounce','CancelCheque','CancelFuture') AND NOT EXISTS (SELECT 1 FROM CustomerLedgerEntries q
                        WHERE q.CompanyId=l.CompanyId AND q.Source='RefundPayment' AND q.DocumentId=l.Id
                            AND q.EffectiveDate<=date('now','localtime'))),0))
        BEGIN SELECT RAISE(ABORT,'Resolve unpaid refund reservations before closing or changing the financial year'); END;
        CREATE TRIGGER AdjustmentLedger_Validate BEFORE INSERT ON CustomerLedgerEntries
        WHEN NEW.Source IN ('DebitAdjustment','CreditAdjustment') AND NOT EXISTS(
            SELECT 1 FROM CustomerPostedAdjustments p JOIN CustomerAdjustments d ON d.Id=p.DraftId AND d.CompanyId=p.CompanyId
            WHERE p.DraftId=NEW.DocumentId AND d.CompanyId=NEW.CompanyId AND d.CustomerId=NEW.CustomerId
              AND d.FinancialYearId=NEW.FinancialYearId AND d.EffectiveDate=NEW.EffectiveDate
              AND p.ActorId=NEW.ActorId AND p.PostedUtc=NEW.PostedUtc AND p.Number=NEW.Reference AND d.Reason=NEW.Notes
              AND (d.Direction='Debit' AND NEW.Source='DebitAdjustment' AND NEW.DebitMinor=d.AmountMinor
                OR d.Direction='Credit' AND NEW.Source='CreditAdjustment' AND NEW.CreditMinor=d.AmountMinor))
        BEGIN SELECT RAISE(ABORT,'Adjustment ledger entry does not match its posted document'); END;

        INSERT INTO Modules(Code,Name) VALUES ('customer-adjustment-reversal','Adjustment Reversals');
        CREATE TABLE AdjustmentReversalDrafts (
            Id TEXT NOT NULL PRIMARY KEY, CompanyId TEXT NOT NULL, AdjustmentId TEXT NOT NULL REFERENCES CustomerPostedAdjustments(DraftId) ON DELETE RESTRICT,
            OriginalLedgerId TEXT NOT NULL REFERENCES CustomerLedgerEntries(Id) ON DELETE RESTRICT,
            CustomerId TEXT NOT NULL, FinancialYearId TEXT NOT NULL, EffectiveDate TEXT NOT NULL, AmountMinor INTEGER NOT NULL,
            Reason TEXT NOT NULL, Evidence TEXT NOT NULL, Remarks TEXT NOT NULL, Version INTEGER NOT NULL,
            CreatedBy TEXT NOT NULL REFERENCES Users(Id) ON DELETE RESTRICT, CreatedUtc TEXT NOT NULL,
            UpdatedBy TEXT NOT NULL REFERENCES Users(Id) ON DELETE RESTRICT, UpdatedUtc TEXT NOT NULL,
            FOREIGN KEY(CompanyId,CustomerId) REFERENCES Customers(CompanyId,Id) ON DELETE RESTRICT,
            FOREIGN KEY(CompanyId,FinancialYearId) REFERENCES FinancialYears(CompanyId,Id) ON DELETE RESTRICT,
            CONSTRAINT CK_AdjustmentReversal_Draft CHECK(typeof(AmountMinor)='integer' AND AmountMinor>0 AND Version>0 AND length(trim(Reason))>0 AND length(trim(Evidence))>0)
        );
        CREATE INDEX IX_AdjustmentReversalDrafts_AdjustmentId ON AdjustmentReversalDrafts(AdjustmentId);
        CREATE INDEX IX_AdjustmentReversalDrafts_OriginalLedgerId ON AdjustmentReversalDrafts(OriginalLedgerId);
        CREATE INDEX IX_AdjustmentReversalDrafts_CompanyId_CustomerId ON AdjustmentReversalDrafts(CompanyId,CustomerId);
        CREATE INDEX IX_AdjustmentReversalDrafts_CompanyId_FinancialYearId ON AdjustmentReversalDrafts(CompanyId,FinancialYearId);
        CREATE INDEX IX_AdjustmentReversalDrafts_CreatedBy ON AdjustmentReversalDrafts(CreatedBy);
        CREATE INDEX IX_AdjustmentReversalDrafts_UpdatedBy ON AdjustmentReversalDrafts(UpdatedBy);
        CREATE TABLE AdjustmentReversalDecisions(
            Id TEXT NOT NULL PRIMARY KEY, DraftId TEXT NOT NULL REFERENCES AdjustmentReversalDrafts(Id) ON DELETE RESTRICT,
            Version INTEGER NOT NULL, Kind TEXT NOT NULL, State TEXT NOT NULL, EvidenceJson TEXT NOT NULL, Reason TEXT NOT NULL,
            ActorId TEXT NOT NULL REFERENCES Users(Id) ON DELETE RESTRICT, PostedUtc TEXT NOT NULL,
            CONSTRAINT CK_AdjustmentReversal_Decision CHECK((Kind='Submit' AND State IN ('Pending Approval','Authorized Without Separate Approval') AND length(EvidenceJson)>0) OR (Kind IN ('Approve','Reapprove') AND State='Approved' AND length(EvidenceJson)>0) OR (Kind='Reject' AND State='Rejected' AND length(trim(Reason))>0) OR (Kind='Cancel' AND State='Cancelled' AND length(trim(Reason))>0))
        );
        CREATE UNIQUE INDEX IX_AdjustmentReversalDecisions_DraftId_Version ON AdjustmentReversalDecisions(DraftId,Version);
        CREATE INDEX IX_AdjustmentReversalDecisions_ActorId ON AdjustmentReversalDecisions(ActorId);
        CREATE TABLE PostedAdjustmentReversals(
            DraftId TEXT NOT NULL PRIMARY KEY REFERENCES AdjustmentReversalDrafts(Id) ON DELETE RESTRICT,
            CompanyId TEXT NOT NULL, OperationId TEXT NOT NULL, RequestVersion INTEGER NOT NULL,
            LedgerEntryId TEXT NOT NULL REFERENCES CustomerLedgerEntries(Id) ON DELETE RESTRICT DEFERRABLE INITIALLY DEFERRED,
            InternalReference TEXT NOT NULL, PolicyEvidence TEXT NOT NULL,
            ActorId TEXT NOT NULL REFERENCES Users(Id) ON DELETE RESTRICT, PostedUtc TEXT NOT NULL
        );
        CREATE UNIQUE INDEX IX_PostedAdjustmentReversals_CompanyId_OperationId ON PostedAdjustmentReversals(CompanyId,OperationId);
        CREATE UNIQUE INDEX IX_PostedAdjustmentReversals_LedgerEntryId ON PostedAdjustmentReversals(LedgerEntryId);
        CREATE INDEX IX_PostedAdjustmentReversals_ActorId ON PostedAdjustmentReversals(ActorId);
        CREATE VIEW AdjustmentReversalCommitments AS
            SELECT d.Id,d.AdjustmentId,d.AmountMinor FROM AdjustmentReversalDrafts d
            WHERE NOT EXISTS(SELECT 1 FROM PostedAdjustmentReversals p WHERE p.DraftId=d.Id)
                AND (SELECT State FROM AdjustmentReversalDecisions e WHERE e.DraftId=d.Id ORDER BY e.Version DESC LIMIT 1)
                    IN ('Pending Approval','Authorized Without Separate Approval','Approved');
        CREATE TRIGGER AdjustmentReversalDraft_NoReplace BEFORE INSERT ON AdjustmentReversalDrafts
        WHEN EXISTS(SELECT 1 FROM AdjustmentReversalDrafts WHERE Id=NEW.Id)
        BEGIN SELECT RAISE(ABORT,'Adjustment reversal identities cannot be replaced'); END;
        CREATE TRIGGER AdjustmentReversalDraft_Freeze BEFORE UPDATE ON AdjustmentReversalDrafts
        WHEN EXISTS(SELECT 1 FROM AdjustmentReversalDecisions WHERE DraftId=OLD.Id)
          AND (NEW.Id IS NOT OLD.Id OR NEW.CompanyId IS NOT OLD.CompanyId OR NEW.AdjustmentId IS NOT OLD.AdjustmentId
             OR NEW.OriginalLedgerId IS NOT OLD.OriginalLedgerId OR NEW.CustomerId IS NOT OLD.CustomerId
             OR NEW.FinancialYearId IS NOT OLD.FinancialYearId OR NEW.EffectiveDate IS NOT OLD.EffectiveDate
             OR NEW.AmountMinor IS NOT OLD.AmountMinor OR NEW.Reason IS NOT OLD.Reason OR NEW.Evidence IS NOT OLD.Evidence
             OR NEW.Remarks IS NOT OLD.Remarks OR NEW.CreatedBy IS NOT OLD.CreatedBy OR NEW.CreatedUtc IS NOT OLD.CreatedUtc
             OR EXISTS(SELECT 1 FROM PostedAdjustmentReversals WHERE DraftId=OLD.Id))
        BEGIN SELECT RAISE(ABORT,'Submitted adjustment reversal values are immutable'); END;
        CREATE TRIGGER AdjustmentReversalDecision_Validate BEFORE INSERT ON AdjustmentReversalDecisions
        BEGIN
            SELECT RAISE(ABORT,'Invalid adjustment reversal decision identity, scope or version')
            WHERE EXISTS(SELECT 1 FROM AdjustmentReversalDecisions WHERE Id=NEW.Id OR (DraftId=NEW.DraftId AND Version=NEW.Version))
                OR EXISTS(SELECT 1 FROM PostedAdjustmentReversals WHERE DraftId=NEW.DraftId)
                OR NOT EXISTS(SELECT 1 FROM AdjustmentReversalDrafts d JOIN FinancialYears y ON y.Id=d.FinancialYearId AND y.CompanyId=d.CompanyId
                    JOIN CustomerPostedAdjustments p ON p.DraftId=d.AdjustmentId AND p.CompanyId=d.CompanyId
                    JOIN CustomerAdjustments a ON a.Id=p.DraftId AND a.CompanyId=d.CompanyId AND a.CustomerId=d.CustomerId
                    JOIN CustomerLedgerEntries o ON o.Id=d.OriginalLedgerId AND o.DocumentId=a.Id AND o.CustomerId=d.CustomerId
                         AND o.CompanyId=d.CompanyId AND o.Source=CASE a.Direction WHEN 'Debit' THEN 'DebitAdjustment' ELSE 'CreditAdjustment' END
                    WHERE d.Id=NEW.DraftId AND d.Version=NEW.Version AND (NEW.Kind='Cancel' OR
                        (y.Status='Open' AND d.EffectiveDate BETWEEN y.Start AND y.End AND d.EffectiveDate>=o.EffectiveDate
                         AND d.EffectiveDate<=date('now','localtime')))
                    AND (NEW.Kind<>'Submit' OR d.AmountMinor<=a.AmountMinor
                        -COALESCE((SELECT SUM(r.AmountMinor) FROM AdjustmentReversalDrafts r
                            JOIN PostedAdjustmentReversals recorded ON recorded.DraftId=r.Id WHERE r.AdjustmentId=a.Id),0)
                        -COALESCE((SELECT SUM(k.AmountMinor) FROM AdjustmentReversalCommitments k WHERE k.AdjustmentId=a.Id),0)));
            SELECT RAISE(ABORT,'Invalid adjustment reversal state transition') WHERE NOT CASE NEW.Kind
                WHEN 'Submit' THEN NOT EXISTS(SELECT 1 FROM AdjustmentReversalDecisions WHERE DraftId=NEW.DraftId)
                WHEN 'Approve' THEN COALESCE((SELECT State FROM AdjustmentReversalDecisions WHERE DraftId=NEW.DraftId ORDER BY Version DESC LIMIT 1),'')='Pending Approval'
                WHEN 'Reject' THEN COALESCE((SELECT State FROM AdjustmentReversalDecisions WHERE DraftId=NEW.DraftId ORDER BY Version DESC LIMIT 1),'')='Pending Approval'
                WHEN 'Reapprove' THEN COALESCE((SELECT State FROM AdjustmentReversalDecisions WHERE DraftId=NEW.DraftId ORDER BY Version DESC LIMIT 1),'')
                    IN ('Approved','Authorized Without Separate Approval') AND NOT EXISTS
                        (SELECT 1 FROM AdjustmentReversalDecisions WHERE DraftId=NEW.DraftId AND Kind='Submit' AND ActorId=NEW.ActorId)
                WHEN 'Cancel' THEN COALESCE((SELECT State FROM AdjustmentReversalDecisions WHERE DraftId=NEW.DraftId ORDER BY Version DESC LIMIT 1),'')
                    IN ('Pending Approval','Approved','Authorized Without Separate Approval')
                ELSE 0 END;
        END;
        CREATE TRIGGER AdjustmentReversalDecision_NoUpdate BEFORE UPDATE ON AdjustmentReversalDecisions
        BEGIN SELECT RAISE(ABORT,'Reversal decisions are immutable'); END;
        CREATE TRIGGER AdjustmentReversalDecision_NoDelete BEFORE DELETE ON AdjustmentReversalDecisions
        BEGIN SELECT RAISE(ABORT,'Reversal decisions are retained'); END;
        CREATE TRIGGER PostedAdjustmentReversal_Validate BEFORE INSERT ON PostedAdjustmentReversals
        WHEN EXISTS(SELECT 1 FROM PostedAdjustmentReversals WHERE DraftId=NEW.DraftId OR LedgerEntryId=NEW.LedgerEntryId OR (CompanyId=NEW.CompanyId AND OperationId=NEW.OperationId))
            OR EXISTS(SELECT 1 FROM CustomerLedgerEntries WHERE Id=NEW.LedgerEntryId)
            OR NOT EXISTS(SELECT 1 FROM AdjustmentReversalDrafts r JOIN CustomerAdjustments a ON a.Id=r.AdjustmentId
                JOIN FinancialYears y ON y.Id=r.FinancialYearId AND y.CompanyId=r.CompanyId AND y.Status='Open'
                WHERE r.Id=NEW.DraftId AND r.CompanyId=NEW.CompanyId AND r.Version=NEW.RequestVersion
                AND r.EffectiveDate BETWEEN y.Start AND y.End AND r.EffectiveDate<=date('now','localtime')
                AND EXISTS(SELECT 1 FROM AdjustmentReversalCommitments WHERE Id=r.Id)
                AND (SELECT State FROM AdjustmentReversalDecisions WHERE DraftId=r.Id ORDER BY Version DESC LIMIT 1)
                   IN ('Approved','Authorized Without Separate Approval')
                AND r.AmountMinor<=a.AmountMinor-COALESCE((SELECT SUM(other.AmountMinor) FROM AdjustmentReversalDrafts other
                    JOIN PostedAdjustmentReversals p ON p.DraftId=other.Id WHERE other.AdjustmentId=a.Id),0))
        BEGIN SELECT RAISE(ABORT,'Invalid, duplicate or excessive adjustment reversal'); END;
        CREATE TRIGGER PostedAdjustmentReversal_NoUpdate BEFORE UPDATE ON PostedAdjustmentReversals
        BEGIN SELECT RAISE(ABORT,'Posted adjustment reversals are immutable'); END;
        CREATE TRIGGER PostedAdjustmentReversal_NoDelete BEFORE DELETE ON PostedAdjustmentReversals
        BEGIN SELECT RAISE(ABORT,'Posted adjustment reversals are retained'); END;
        CREATE TRIGGER AdjustmentReversalLedger_Validate BEFORE INSERT ON CustomerLedgerEntries
        WHEN (NEW.Source IN ('DebitAdjustmentReversal','CreditAdjustmentReversal') OR
            EXISTS(SELECT 1 FROM PostedAdjustmentReversals WHERE LedgerEntryId=NEW.Id)) AND NOT EXISTS(
            SELECT 1 FROM PostedAdjustmentReversals p JOIN AdjustmentReversalDrafts r ON r.Id=p.DraftId
                JOIN CustomerLedgerEntries original ON original.Id=r.OriginalLedgerId
            WHERE p.DraftId=NEW.DocumentId AND p.LedgerEntryId=NEW.Id AND p.CompanyId=NEW.CompanyId AND r.CompanyId=NEW.CompanyId
              AND r.CustomerId=NEW.CustomerId AND r.FinancialYearId=NEW.FinancialYearId AND r.EffectiveDate=NEW.EffectiveDate
              AND original.Id=NEW.OriginalId AND original.DocumentId=r.AdjustmentId AND original.CustomerId=NEW.CustomerId
              AND original.CompanyId=NEW.CompanyId AND original.EffectiveDate<=NEW.EffectiveDate
              AND p.ActorId=NEW.ActorId AND p.PostedUtc=NEW.PostedUtc AND p.InternalReference=NEW.Reference AND r.Reason=NEW.Notes
              AND (original.Source='DebitAdjustment' AND NEW.Source='DebitAdjustmentReversal' AND NEW.CreditMinor=r.AmountMinor
                OR original.Source='CreditAdjustment' AND NEW.Source='CreditAdjustmentReversal' AND NEW.DebitMinor=r.AmountMinor)
              AND r.AmountMinor<=original.DebitMinor+original.CreditMinor-COALESCE((SELECT SUM(x.DebitMinor+x.CreditMinor)
                    FROM CustomerLedgerEntries x WHERE x.OriginalId=original.Id),0)
              AND NOT EXISTS(SELECT 1 FROM CustomerLedgerEntries later WHERE later.OriginalId=original.Id
                   AND later.EffectiveDate>NEW.EffectiveDate))
        BEGIN SELECT RAISE(ABORT,'Reversal ledger entry does not match the original adjustment'); END;
        INSERT INTO AdjustmentReversalPreservation SELECT
            (SELECT foreign_keys FROM pragma_foreign_keys)=1
            AND (SELECT count(*) FROM pragma_integrity_check)=1
            AND EXISTS (SELECT 1 FROM pragma_integrity_check WHERE integrity_check='ok')
            AND NOT EXISTS (SELECT 1 FROM pragma_foreign_key_check)
            AND NOT EXISTS (SELECT 1 FROM sqlite_schema WHERE instr(coalesce(sql,''),'BeforeAdjustmentReversals_')>0)
            AND (SELECT count(*) FROM sqlite_schema WHERE type='view' AND name IN ('RefundFundingPositions','AdjustmentReversalCommitments'))=2
            AND (SELECT count(*) FROM sqlite_schema WHERE type='index' AND name IN ('IX_ReceiptPaymentReversals_RecognitionId','IX_ReceiptPaymentReversals_CompanyId_FinancialYearId','IX_ReceiptPaymentReversals_ActorId','UX_CustomerLedger_Event','UX_CustomerLedger_Reversal','IX_CustomerLedger_Original_Effective','IX_CustomerLedger_Chronology','IX_CustomerLedgerEntries_ActorId','IX_CustomerLedgerEntries_CompanyId_FinancialYearId','IX_PaymentAllocationEvents_CompanyId_OperationId_Line','IX_PaymentAllocationEvents_CompanyId_CustomerId','IX_PaymentAllocationEvents_CompanyId_InvoiceId_EffectiveDate','IX_PaymentAllocationEvents_InvoiceId','IX_PaymentAllocationEvents_CompanyId_FinancialYearId','IX_PaymentAllocationEvents_RecognitionId_EffectiveDate','IX_PaymentAllocationEvents_OriginalId','IX_PaymentAllocationEvents_ActorId','IX_CustomerRefundFunding_RecognitionId','IX_CustomerRefundReservations_RecognitionId','IX_CustomerRefundReservations_DraftId_RecognitionId','IX_CustomerRefundReservations_OriginalId','IX_CustomerRefundReservations_ActorId','IX_RefundPaymentLines_CompanyId_DraftId','IX_RefundPaymentLines_DraftId_Line','IX_RefundPaymentLines_CompanyId_DuplicateKey','IX_RefundPaymentFunding_DraftId_PaymentId','IX_RefundPaymentFunding_DraftId_RecognitionId','IX_RefundPaymentFunding_RecognitionId','IX_RefundPaymentEvents_PaymentId_Version','IX_RefundPaymentEvents_OriginalLedgerId','IX_RefundPaymentEvents_FinancialYearId','IX_RefundPaymentEvents_ActorId','IX_RefundFundingRestorations_PaymentId_RecognitionId','IX_RefundFundingRestorations_RecognitionId','IX_AdjustmentReversalDrafts_AdjustmentId','IX_AdjustmentReversalDrafts_OriginalLedgerId','IX_AdjustmentReversalDrafts_CompanyId_CustomerId','IX_AdjustmentReversalDrafts_CompanyId_FinancialYearId','IX_AdjustmentReversalDrafts_CreatedBy','IX_AdjustmentReversalDrafts_UpdatedBy','IX_AdjustmentReversalDecisions_DraftId_Version','IX_AdjustmentReversalDecisions_ActorId','IX_PostedAdjustmentReversals_CompanyId_OperationId','IX_PostedAdjustmentReversals_ActorId','IX_PostedAdjustmentReversals_LedgerEntryId'))=45
            AND (SELECT count(*) FROM sqlite_schema WHERE type='trigger' AND name IN ('RefundPaymentEvents_Validate','RefundFundingRestorations_Validate','RefundCorrectionLedger_Validate','RefundPaymentEvents_NoUpdate','RefundPaymentEvents_NoDelete','RefundPaymentEvents_NoReplace','RefundFundingRestorations_NoUpdate','RefundFundingRestorations_NoDelete','RefundFundingRestorations_NoReplace','ReceiptPaymentReversals_NoUpdate','ReceiptPaymentReversals_NoDelete','ReceiptPaymentReversals_Validate','CustomerLedger_NoUpdate','CustomerLedger_NoDelete','CustomerLedger_FinancialYearBoundaries','CustomerLedger_Validate','PaymentAllocationEvents_NoUpdate','PaymentAllocationEvents_NoDelete','PaymentAllocationEvents_Validate','PaymentAllocationEvents_BlockInvoiceCancellation','PaymentAllocationEvents_BlockAllocatedReturn','PaymentAllocationEvents_YearBoundaries','RefundFunding_Validate','RefundReservations_NoUpdate','RefundReservations_NoDelete','RefundReservations_Validate','RefundReservations_GuardAllocation','RefundReservations_GuardReversal','RefundFunding_FreezeInsert','RefundFunding_FreezeUpdate','RefundFunding_FreezeDelete','RefundPaymentLine_Validate','RefundPaymentFunding_Validate','RefundPaymentLedger_Validate','RefundPosted_BlockRelease','RefundPaymentLines_NoUpdate','RefundPaymentLines_NoDelete','RefundPaymentLines_NoReplace','RefundPaymentFunding_NoUpdate','RefundPaymentFunding_NoDelete','RefundPaymentFunding_NoReplace','RefundReservations_YearClose','AdjustmentLedger_Validate','AdjustmentReversalDraft_NoReplace','AdjustmentReversalDraft_Freeze','AdjustmentReversalDecision_Validate','AdjustmentReversalDecision_NoUpdate','AdjustmentReversalDecision_NoDelete','PostedAdjustmentReversal_Validate','PostedAdjustmentReversal_NoUpdate','PostedAdjustmentReversal_NoDelete','AdjustmentReversalLedger_Validate'))=52
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('CustomerLedgerEntries') WHERE "table"='CustomerLedgerEntries' AND "from"='OriginalId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('PaymentAllocationEvents') WHERE "table"='CustomerLedgerEntries' AND "from"='RecognitionId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('PaymentAllocationEvents') WHERE "table"='PaymentAllocationEvents' AND "from"='OriginalId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('ReceiptPaymentReversals') WHERE "table"='CustomerLedgerEntries' AND "from"='RecognitionId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('CustomerRefundFunding') WHERE "table"='CustomerLedgerEntries' AND "from"='RecognitionId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('CustomerRefundReservations') WHERE "table"='CustomerRefundFunding' AND "from"='RecognitionId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('CustomerRefundReservations') WHERE "table"='CustomerRefundReservations' AND "from"='OriginalId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('RefundPaymentLines') WHERE "table"='CustomerPostedRefunds' AND "from"='DraftId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('RefundPaymentFunding') WHERE "table"='RefundPaymentLines' AND "from"='PaymentId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('RefundPaymentFunding') WHERE "table"='CustomerRefundFunding' AND "from"='RecognitionId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('RefundPaymentEvents') WHERE "table"='CustomerLedgerEntries' AND "from"='OriginalLedgerId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('RefundFundingRestorations') WHERE "table"='RefundPaymentEvents' AND "from"='EventId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('RefundFundingRestorations') WHERE "table"='RefundPaymentFunding' AND "from"='RecognitionId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('CustomerPostedAdjustments') WHERE "table"='DocumentNumberLedger' AND "from"='NumberLedgerId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('PostedAdjustmentReversals') WHERE "table"='CustomerLedgerEntries' AND "from"='LedgerEntryId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('AdjustmentReversalDrafts') WHERE "table"='CustomerLedgerEntries' AND "from"='OriginalLedgerId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM pragma_foreign_key_list('AdjustmentReversalDrafts') WHERE "table"='CustomerPostedAdjustments' AND "from"='AdjustmentId' AND on_delete='RESTRICT')
            AND EXISTS (SELECT 1 FROM sqlite_schema WHERE name='UX_CustomerLedger_Reversal'
              AND instr(sql,'WHERE OriginalId IS NOT NULL AND Source<>''ReceiptPaymentReversal'' AND Source<>''RefundPaymentReversal'' AND Source<>''DebitAdjustmentReversal'' AND Source<>''CreditAdjustmentReversal''')>0);
        DROP TABLE temp.AdjustmentReversalPreservation;
        """);

    protected override void Down(MigrationBuilder builder)=>
        throw new NotSupportedException("Downgrading would discard adjustment reversal history.");
}
