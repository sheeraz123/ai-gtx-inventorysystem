using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GTS.Billing.Infrastructure.Migrations;

[DbContext(typeof(BillingDbContext))]
[Migration("20261124000300_CustomerReceiptDrafts")]
public sealed class CustomerReceiptDrafts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO Modules (Code,Name) VALUES ('customer-receipt','Customer Receipts');
        CREATE TABLE CustomerReceiptDrafts (
            Id TEXT NOT NULL PRIMARY KEY, CompanyId TEXT NOT NULL, CustomerId TEXT NOT NULL,
            FinancialYearId TEXT NOT NULL, Version INTEGER NOT NULL, Date TEXT NOT NULL,
            Reference TEXT NOT NULL, Notes TEXT NOT NULL, PaymentsJson TEXT NOT NULL, TotalMinor INTEGER NOT NULL,
            CreatedBy TEXT NOT NULL, CreatedUtc TEXT NOT NULL, UpdatedBy TEXT NOT NULL, UpdatedUtc TEXT NOT NULL,
            FOREIGN KEY (CompanyId,CustomerId) REFERENCES Customers(CompanyId,Id) ON DELETE RESTRICT,
            FOREIGN KEY (CompanyId,FinancialYearId) REFERENCES FinancialYears(CompanyId,Id) ON DELETE RESTRICT,
            FOREIGN KEY (CreatedBy) REFERENCES Users(Id) ON DELETE RESTRICT,
            FOREIGN KEY (UpdatedBy) REFERENCES Users(Id) ON DELETE RESTRICT,
            CONSTRAINT CK_ReceiptDraft_Payments CHECK (json_valid(PaymentsJson) AND json_type(PaymentsJson)='array' AND json_array_length(PaymentsJson) BETWEEN 1 AND 50),
            CONSTRAINT CK_ReceiptDraft_Total CHECK (typeof(TotalMinor)='integer' AND TotalMinor>0)
        );
        CREATE INDEX IX_CustomerReceiptDrafts_CompanyId_CustomerId_FinancialYearId_UpdatedUtc
            ON CustomerReceiptDrafts (CompanyId,CustomerId,FinancialYearId,UpdatedUtc);
        CREATE INDEX IX_CustomerReceiptDrafts_CompanyId_FinancialYearId ON CustomerReceiptDrafts (CompanyId,FinancialYearId);
        CREATE INDEX IX_CustomerReceiptDrafts_CreatedBy ON CustomerReceiptDrafts (CreatedBy);
        CREATE INDEX IX_CustomerReceiptDrafts_UpdatedBy ON CustomerReceiptDrafts (UpdatedBy);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Downgrading would discard receipt drafts.");
}
