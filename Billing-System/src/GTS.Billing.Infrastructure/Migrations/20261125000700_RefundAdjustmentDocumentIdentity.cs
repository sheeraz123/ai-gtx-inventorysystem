using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GTS.Billing.Infrastructure.Migrations;

[DbContext(typeof(BillingDbContext))]
[Migration("20261125000700_RefundAdjustmentDocumentIdentity")]
public sealed class RefundAdjustmentDocumentIdentity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("""
        INSERT INTO Modules(Code,Name) VALUES ('refund-adjustment-history','Refund & Adjustment History');
        CREATE TABLE RefundAdjustmentDocumentIdentities(
            NumberLedgerId TEXT NOT NULL PRIMARY KEY REFERENCES DocumentNumberLedger(Id) ON DELETE RESTRICT,
            CompanyId TEXT NOT NULL, CompanyLegalName TEXT NOT NULL, CompanyDisplayName TEXT NOT NULL,
            CompanyAddress TEXT NOT NULL, Registration TEXT NOT NULL, CustomerName TEXT NOT NULL,
            CustomerCode TEXT NOT NULL, CustomerAddress TEXT NOT NULL, DocumentJson TEXT NOT NULL, Logo BLOB
        );
        CREATE INDEX IX_RefundAdjustmentDocumentIdentities_CompanyId ON RefundAdjustmentDocumentIdentities(CompanyId);
        CREATE INDEX IX_CustomerRefundDrafts_HistoryDate ON CustomerRefundDrafts(CompanyId,RequestDate);
        CREATE INDEX IX_CustomerAdjustments_HistoryDate ON CustomerAdjustments(CompanyId,EffectiveDate);
        CREATE INDEX IX_CustomerPostedRefunds_HistoryDate ON CustomerPostedRefunds(CompanyId,PostedUtc);
        CREATE INDEX IX_CustomerPostedAdjustments_HistoryDate ON CustomerPostedAdjustments(CompanyId,PostedUtc);
        CREATE TRIGGER RefundAdjustmentIdentity_NoUpdate BEFORE UPDATE ON RefundAdjustmentDocumentIdentities
        BEGIN SELECT RAISE(ABORT,'Posted document identity is immutable'); END;
        CREATE TRIGGER RefundAdjustmentIdentity_NoDelete BEFORE DELETE ON RefundAdjustmentDocumentIdentities
        BEGIN SELECT RAISE(ABORT,'Posted document identity is retained'); END;
        CREATE TRIGGER RefundAdjustmentIdentity_Validate BEFORE INSERT ON RefundAdjustmentDocumentIdentities
        WHEN EXISTS(SELECT 1 FROM RefundAdjustmentDocumentIdentities WHERE NumberLedgerId=NEW.NumberLedgerId)
          OR NOT EXISTS(SELECT 1 FROM DocumentNumberLedger n WHERE n.Id=NEW.NumberLedgerId AND n.CompanyId=NEW.CompanyId AND n.Status='Issued')
          OR NOT (EXISTS(SELECT 1 FROM CustomerPostedRefunds p WHERE p.NumberLedgerId=NEW.NumberLedgerId AND p.CompanyId=NEW.CompanyId)
                 OR EXISTS(SELECT 1 FROM CustomerPostedAdjustments p WHERE p.NumberLedgerId=NEW.NumberLedgerId AND p.CompanyId=NEW.CompanyId))
        BEGIN SELECT RAISE(ABORT,'Document identity requires a matching posted refund or adjustment'); END;
        """);

    protected override void Down(MigrationBuilder migrationBuilder)=>
        throw new NotSupportedException("Downgrading would discard frozen refund and adjustment identity.");
}
