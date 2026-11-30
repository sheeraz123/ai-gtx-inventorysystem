using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GTS.Billing.Infrastructure.Migrations;

[DbContext(typeof(BillingDbContext))]
[Migration("20261124000800_ReceiptDocumentIdentity")]
public sealed class ReceiptDocumentIdentity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("""
        CREATE TABLE ReceiptDocumentIdentities (
            ReceiptId TEXT NOT NULL PRIMARY KEY,CompanyId TEXT NOT NULL,CompanyName TEXT NOT NULL,
            CompanyAddress TEXT NOT NULL,Registration TEXT NOT NULL,CustomerName TEXT NOT NULL,
            CustomerCode TEXT NOT NULL,CustomerAddress TEXT NOT NULL,Logo BLOB,
            FOREIGN KEY (CompanyId,ReceiptId) REFERENCES CustomerReceipts(CompanyId,DraftId) ON DELETE RESTRICT
        );
        CREATE INDEX IX_ReceiptDocumentIdentities_CompanyId_ReceiptId ON ReceiptDocumentIdentities(CompanyId,ReceiptId);
        CREATE TRIGGER ReceiptDocumentIdentities_NoUpdate BEFORE UPDATE ON ReceiptDocumentIdentities
        BEGIN SELECT RAISE(ABORT,'Posted receipt identity is immutable'); END;
        CREATE TRIGGER ReceiptDocumentIdentities_NoDelete BEFORE DELETE ON ReceiptDocumentIdentities
        BEGIN SELECT RAISE(ABORT,'Posted receipt identity is retained'); END;
        CREATE TRIGGER ReceiptDocumentIdentities_NoReplace BEFORE INSERT ON ReceiptDocumentIdentities
        WHEN EXISTS (SELECT 1 FROM ReceiptDocumentIdentities i WHERE i.ReceiptId=NEW.ReceiptId)
        BEGIN SELECT RAISE(ABORT,'Posted receipt identity cannot be replaced'); END;
        """);

    protected override void Down(MigrationBuilder migrationBuilder)=>
        throw new NotSupportedException("Downgrading would discard frozen receipt document identity.");
}
