using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GTS.Billing.Infrastructure.Migrations;

[DbContext(typeof(BillingDbContext))]
[Migration("20261125000200_CustomerRefundApproval")]
public sealed class CustomerRefundApproval : Migration
{
    protected override void Up(MigrationBuilder builder)=>builder.Sql("""
        CREATE TABLE CustomerRefundDecisions (
            Id TEXT NOT NULL PRIMARY KEY,
            DraftId TEXT NOT NULL REFERENCES CustomerRefundDrafts(Id) ON DELETE RESTRICT,
            Version INTEGER NOT NULL,
            Action TEXT NOT NULL,
            State TEXT NOT NULL,
            Reason TEXT NOT NULL,
            SnapshotJson TEXT NOT NULL,
            ActorId TEXT NOT NULL REFERENCES Users(Id) ON DELETE RESTRICT,
            PostedUtc TEXT NOT NULL,
            CONSTRAINT CK_RefundDecision_Action CHECK (
                (Action='Submit' AND State IN ('Pending Approval','Authorized Without Separate Approval') AND length(SnapshotJson)>0) OR
                (Action='Approve' AND State='Approved' AND SnapshotJson='') OR
                (Action='Reject' AND State='Rejected' AND SnapshotJson='' AND length(trim(Reason))>0) OR
                (Action='Cancel' AND State='Cancelled' AND SnapshotJson='' AND length(trim(Reason))>0))
        );
        CREATE UNIQUE INDEX IX_CustomerRefundDecisions_DraftId_Version ON CustomerRefundDecisions(DraftId,Version);
        CREATE INDEX IX_CustomerRefundDecisions_ActorId ON CustomerRefundDecisions(ActorId);
        CREATE TRIGGER RefundDecision_NoUpdate BEFORE UPDATE ON CustomerRefundDecisions
        BEGIN SELECT RAISE(ABORT,'Refund decisions are immutable'); END;
        CREATE TRIGGER RefundDecision_NoDelete BEFORE DELETE ON CustomerRefundDecisions
        BEGIN SELECT RAISE(ABORT,'Refund decisions are retained'); END;
        CREATE TRIGGER RefundDecision_Validate BEFORE INSERT ON CustomerRefundDecisions
        BEGIN
            SELECT RAISE(ABORT,'Refund decision identity or version is invalid') WHERE
                EXISTS (SELECT 1 FROM CustomerRefundDecisions WHERE Id=NEW.Id OR (DraftId=NEW.DraftId AND Version=NEW.Version))
                OR NOT EXISTS (SELECT 1 FROM CustomerRefundDrafts d JOIN FinancialYears y
                    ON y.CompanyId=d.CompanyId AND y.Id=d.FinancialYearId AND y.Status='Open'
                    WHERE d.Id=NEW.DraftId AND d.Version=NEW.Version
                    AND d.State=CASE WHEN NEW.Action IN ('Reject','Cancel') THEN 'Released' ELSE 'Reserved' END);
            SELECT RAISE(ABORT,'Invalid refund state transition') WHERE NOT CASE NEW.Action
                WHEN 'Submit' THEN NOT EXISTS (SELECT 1 FROM CustomerRefundDecisions WHERE DraftId=NEW.DraftId)
                WHEN 'Approve' THEN COALESCE((SELECT State FROM CustomerRefundDecisions WHERE DraftId=NEW.DraftId ORDER BY Version DESC LIMIT 1),'')='Pending Approval'
                WHEN 'Reject' THEN COALESCE((SELECT State FROM CustomerRefundDecisions WHERE DraftId=NEW.DraftId ORDER BY Version DESC LIMIT 1),'')='Pending Approval'
                WHEN 'Cancel' THEN COALESCE((SELECT State FROM CustomerRefundDecisions WHERE DraftId=NEW.DraftId ORDER BY Version DESC LIMIT 1),'')
                    IN ('Pending Approval','Approved','Authorized Without Separate Approval')
                ELSE 0 END;
        END;
        CREATE TRIGGER RefundDraft_Freeze BEFORE UPDATE ON CustomerRefundDrafts
        WHEN EXISTS (SELECT 1 FROM CustomerRefundDecisions WHERE DraftId=OLD.Id)
          AND (OLD.Id IS NOT NEW.Id OR OLD.CompanyId IS NOT NEW.CompanyId OR OLD.CustomerId IS NOT NEW.CustomerId
            OR OLD.FinancialYearId IS NOT NEW.FinancialYearId OR OLD.RequestDate IS NOT NEW.RequestDate
            OR OLD.AmountMinor IS NOT NEW.AmountMinor OR OLD.Reason IS NOT NEW.Reason
            OR OLD.Reference IS NOT NEW.Reference OR OLD.Remarks IS NOT NEW.Remarks
            OR OLD.CreatedBy IS NOT NEW.CreatedBy OR OLD.CreatedUtc IS NOT NEW.CreatedUtc)
        BEGIN SELECT RAISE(ABORT,'Submitted refund details are immutable'); END;
        CREATE TRIGGER RefundFunding_FreezeInsert BEFORE INSERT ON CustomerRefundFunding
        WHEN EXISTS (SELECT 1 FROM CustomerRefundDecisions WHERE DraftId=NEW.DraftId)
        BEGIN SELECT RAISE(ABORT,'Submitted refund funding is immutable'); END;
        CREATE TRIGGER RefundFunding_FreezeUpdate BEFORE UPDATE ON CustomerRefundFunding
        WHEN EXISTS (SELECT 1 FROM CustomerRefundDecisions WHERE DraftId IN (OLD.DraftId,NEW.DraftId))
        BEGIN SELECT RAISE(ABORT,'Submitted refund funding is immutable'); END;
        CREATE TRIGGER RefundFunding_FreezeDelete BEFORE DELETE ON CustomerRefundFunding
        WHEN EXISTS (SELECT 1 FROM CustomerRefundDecisions WHERE DraftId=OLD.DraftId)
        BEGIN SELECT RAISE(ABORT,'Submitted refund funding is retained'); END;
        CREATE TRIGGER RefundReservations_YearClose BEFORE UPDATE OF Status,Start,End ON FinancialYears
        WHEN OLD.Status='Open' AND EXISTS (
            SELECT 1 FROM CustomerRefundDrafts d JOIN CustomerRefundReservations r ON r.DraftId=d.Id
            WHERE d.CompanyId=OLD.CompanyId AND d.FinancialYearId=OLD.Id
                AND (NEW.Status<>'Open' OR d.RequestDate NOT BETWEEN NEW.Start AND NEW.End)
            GROUP BY r.DraftId,r.RecognitionId HAVING SUM(CASE WHEN r.OriginalId IS NULL THEN r.AmountMinor ELSE -r.AmountMinor END)>0)
        BEGIN SELECT RAISE(ABORT,'Resolve unpaid refund reservations before closing or changing the financial year'); END;
        """);

    protected override void Down(MigrationBuilder builder)=>
        throw new NotSupportedException("Downgrading would discard refund decisions.");
}
