using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GTS.Billing.Infrastructure.Migrations;

[DbContext(typeof(BillingDbContext))]
[Migration("20261124000600_CustomerPaymentAllocation")]
public sealed class CustomerPaymentAllocation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("""
        INSERT INTO Modules (Code,Name) VALUES ('customer-allocation','Payment Allocation');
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
                (OriginalId IS NOT NULL AND Method IN ('Reversal','ChequeReturn') AND length(trim(Reason))>0)))
        );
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
                  AND NOT EXISTS (SELECT 1 FROM CustomerLedgerEntries reversal WHERE reversal.OriginalId IN (fund.Id,debit.Id))
                  AND NEW.AmountMinor<=fund.CreditMinor-coalesce((SELECT sum(CASE WHEN a.OriginalId IS NULL THEN a.AmountMinor ELSE -a.AmountMinor END)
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
        throw new NotSupportedException("Downgrading would discard allocation history.");
}
