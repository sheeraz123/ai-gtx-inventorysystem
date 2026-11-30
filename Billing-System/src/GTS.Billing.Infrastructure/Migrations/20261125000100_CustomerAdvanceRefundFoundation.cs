using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GTS.Billing.Infrastructure.Migrations;

[DbContext(typeof(BillingDbContext))]
[Migration("20261125000100_CustomerAdvanceRefundFoundation")]
public sealed class CustomerAdvanceRefundFoundation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("""
        INSERT INTO Modules (Code,Name) VALUES ('customer-refund','Advance Refunds');
        CREATE TABLE CustomerRefundDrafts (
            Id TEXT NOT NULL PRIMARY KEY, CompanyId TEXT NOT NULL, CustomerId TEXT NOT NULL,
            FinancialYearId TEXT NOT NULL, RequestDate TEXT NOT NULL, AmountMinor INTEGER NOT NULL,
            Reason TEXT NOT NULL, Reference TEXT NOT NULL, Remarks TEXT NOT NULL, State TEXT NOT NULL, Version INTEGER NOT NULL,
            CreatedBy TEXT NOT NULL REFERENCES Users(Id) ON DELETE RESTRICT, CreatedUtc TEXT NOT NULL,
            UpdatedBy TEXT NOT NULL REFERENCES Users(Id) ON DELETE RESTRICT, UpdatedUtc TEXT NOT NULL,
            FOREIGN KEY (CompanyId,CustomerId) REFERENCES Customers(CompanyId,Id) ON DELETE RESTRICT,
            FOREIGN KEY (CompanyId,FinancialYearId) REFERENCES FinancialYears(CompanyId,Id) ON DELETE RESTRICT,
            CONSTRAINT CK_RefundDraft_Amount CHECK(typeof(AmountMinor)='integer' AND AmountMinor>0),
            CONSTRAINT CK_RefundDraft_State CHECK(State IN ('Draft','Reserved','Released'))
        );
        CREATE INDEX IX_CustomerRefundDrafts_CompanyId_CustomerId_FinancialYearId ON CustomerRefundDrafts(CompanyId,CustomerId,FinancialYearId);
        CREATE INDEX IX_CustomerRefundDrafts_CompanyId_FinancialYearId ON CustomerRefundDrafts(CompanyId,FinancialYearId);
        CREATE INDEX IX_CustomerRefundDrafts_CreatedBy ON CustomerRefundDrafts(CreatedBy);
        CREATE INDEX IX_CustomerRefundDrafts_UpdatedBy ON CustomerRefundDrafts(UpdatedBy);

        CREATE TABLE CustomerRefundFunding (
            DraftId TEXT NOT NULL REFERENCES CustomerRefundDrafts(Id) ON DELETE RESTRICT,
            RecognitionId TEXT NOT NULL REFERENCES CustomerLedgerEntries(Id) ON DELETE RESTRICT,
            AmountMinor INTEGER NOT NULL,
            PRIMARY KEY (DraftId,RecognitionId),
            CONSTRAINT CK_RefundFunding_Amount CHECK(typeof(AmountMinor)='integer' AND AmountMinor>0)
        );
        CREATE INDEX IX_CustomerRefundFunding_RecognitionId ON CustomerRefundFunding(RecognitionId);
        CREATE TRIGGER RefundFunding_Validate BEFORE INSERT ON CustomerRefundFunding
        WHEN NOT EXISTS (
            SELECT 1 FROM CustomerRefundDrafts d JOIN CustomerLedgerEntries e
               ON e.CompanyId=d.CompanyId AND e.CustomerId=d.CustomerId
            WHERE d.Id=NEW.DraftId AND e.Id=NEW.RecognitionId
               AND e.Source IN ('ReceiptPayment','ChequeClearance') AND e.EffectiveDate<=d.RequestDate)
        BEGIN SELECT RAISE(ABORT,'Invalid refund funding scope'); END;

        CREATE TABLE CustomerRefundReservations (
            Id TEXT NOT NULL PRIMARY KEY,
            DraftId TEXT NOT NULL, RecognitionId TEXT NOT NULL,
            OriginalId TEXT REFERENCES CustomerRefundReservations(Id) ON DELETE RESTRICT,
            ActorId TEXT NOT NULL REFERENCES Users(Id) ON DELETE RESTRICT, PostedUtc TEXT NOT NULL,
            AmountMinor INTEGER NOT NULL,
            FOREIGN KEY (DraftId,RecognitionId) REFERENCES CustomerRefundFunding(DraftId,RecognitionId) ON DELETE RESTRICT,
            CONSTRAINT CK_RefundReservation_Amount CHECK(typeof(AmountMinor)='integer' AND AmountMinor>0)
        );
        CREATE INDEX IX_CustomerRefundReservations_RecognitionId ON CustomerRefundReservations(RecognitionId);
        CREATE INDEX IX_CustomerRefundReservations_DraftId_RecognitionId ON CustomerRefundReservations(DraftId,RecognitionId);
        CREATE INDEX IX_CustomerRefundReservations_OriginalId ON CustomerRefundReservations(OriginalId);
        CREATE INDEX IX_CustomerRefundReservations_ActorId ON CustomerRefundReservations(ActorId);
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
        """);

    protected override void Down(MigrationBuilder migrationBuilder)=>
        throw new NotSupportedException("Downgrading would discard refund drafts and reservation evidence.");
}
