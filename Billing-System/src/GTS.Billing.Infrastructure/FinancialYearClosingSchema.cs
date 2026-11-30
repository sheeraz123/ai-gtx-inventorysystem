using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

// This version is shared by the runtime model and the source-authored snapshot. Future versions must preserve it.
internal static class FinancialYearClosingSchema
{
    internal const string OperationTable = "FinancialYearLifecycleOperations";
    internal const string PositionTable = "FinancialYearClosingPositions";
    internal const string OperationCheck = """
        ExpectedYearVersion >= 0 AND ResultingYearVersion > ExpectedYearVersion AND PositionCount >= 0
        AND length(ResultJson) > 0
        AND ((Kind = 'Close' AND CloseRevision IS NOT NULL AND CloseRevision > 0 AND OriginalCloseId IS NULL
            AND BusinessDate > Cutoff AND length(coalesce(ReadinessEvidence,'')) > 0
            AND AcknowledgmentEvidence IS NOT NULL AND ReopenReason IS NULL
            AND typeof(LedgerBalanceMinor) = 'integer' AND typeof(DebitBalanceMinor) = 'integer'
            AND typeof(CreditBalanceMinor) = 'integer' AND typeof(InvoiceOutstandingMinor) = 'integer'
            AND typeof(OpeningMinor) = 'integer' AND typeof(AdjustmentMinor) = 'integer'
            AND typeof(ReceiptAdvanceMinor) = 'integer' AND typeof(ReconciliationDifferenceMinor) = 'integer'
            AND DebitBalanceMinor >= 0 AND CreditBalanceMinor >= 0 AND InvoiceOutstandingMinor >= 0
            AND ReceiptAdvanceMinor >= 0 AND ReconciliationDifferenceMinor = 0)
        OR (Kind = 'Reopen' AND CloseRevision IS NULL AND PositionCount = 0
            AND ReopenReason IS NOT NULL AND length(trim(ReopenReason)) BETWEEN 1 AND 500
            AND ReadinessEvidence IS NULL AND AcknowledgmentEvidence IS NULL
            AND LedgerBalanceMinor IS NULL AND DebitBalanceMinor IS NULL AND CreditBalanceMinor IS NULL
            AND InvoiceOutstandingMinor IS NULL AND OpeningMinor IS NULL AND AdjustmentMinor IS NULL
            AND ReceiptAdvanceMinor IS NULL AND ReconciliationDifferenceMinor IS NULL))
        """;
    internal const string PositionCheck = """
        typeof(LedgerBalanceMinor) = 'integer' AND typeof(InvoiceOutstandingMinor) = 'integer'
        AND typeof(OpeningMinor) = 'integer' AND typeof(AdjustmentMinor) = 'integer'
        AND typeof(ReceiptAdvanceMinor) = 'integer' AND typeof(ReconciliationDifferenceMinor) = 'integer'
        AND InvoiceOutstandingMinor >= 0 AND ReceiptAdvanceMinor >= 0 AND ReconciliationDifferenceMinor = 0
        AND typeof(InvoiceOutstandingMinor + OpeningMinor + AdjustmentMinor - ReceiptAdvanceMinor) = 'integer'
        AND LedgerBalanceMinor = InvoiceOutstandingMinor + OpeningMinor + AdjustmentMinor - ReceiptAdvanceMinor
        """;

    internal static void ConfigureV1(ModelBuilder model, bool runtime)
    {
        const string domain = "GTS.Billing.Domain.";
        const string operation = domain + nameof(FinancialYearLifecycleOperation);
        const string position = domain + nameof(FinancialYearClosingPosition);
        if (runtime)
        {
            model.Entity<FinancialYearLifecycleOperation>();
            model.Entity<FinancialYearClosingPosition>();
        }
        var op = model.Entity(operation);
        foreach (var name in new[] { "Id", "CompanyId", "FinancialYearId", "ActorId", "AuditEventId" })
            op.Property<Guid>(name).HasColumnType("TEXT");
        op.Property<Guid?>("OriginalCloseId").HasColumnType("TEXT");
        op.Property<DateOnly>("Cutoff").HasColumnType("TEXT");
        op.Property<DateOnly>("BusinessDate").HasColumnType("TEXT");
        op.Property<DateTime>("PostedUtc").HasColumnType("TEXT");
        op.Property<int?>("CloseRevision").HasColumnType("INTEGER");
        op.Property<int>("PositionCount").HasColumnType("INTEGER");
        op.Property<long>("ExpectedYearVersion").HasColumnType("INTEGER");
        op.Property<long>("ResultingYearVersion").HasColumnType("INTEGER");
        foreach (var name in new[] { "LedgerBalanceMinor", "DebitBalanceMinor", "CreditBalanceMinor",
                     "InvoiceOutstandingMinor", "OpeningMinor", "AdjustmentMinor", "ReceiptAdvanceMinor",
                     "ReconciliationDifferenceMinor" })
            op.Property<long?>(name).HasColumnType("INTEGER");
        foreach (var name in new[] { "Kind", "ResultJson", "ReadinessEvidence", "AcknowledgmentEvidence", "ReopenReason" })
            op.Property<string>(name).HasColumnType("TEXT").IsRequired(name is "Kind" or "ResultJson");
        op.HasKey("Id");
        op.HasAlternateKey("CompanyId", "FinancialYearId", "Id");
        op.HasIndex("CompanyId", "FinancialYearId", "CloseRevision").IsUnique().HasFilter("CloseRevision IS NOT NULL");
        op.HasIndex("CompanyId", "FinancialYearId", "PostedUtc", "Id").HasDatabaseName("IX_YearLifecycle_History");
        op.HasIndex("OriginalCloseId").IsUnique().HasFilter("OriginalCloseId IS NOT NULL");
        op.HasIndex("CompanyId", "FinancialYearId", "OriginalCloseId");
        op.HasIndex("ActorId");
        op.HasIndex("AuditEventId").IsUnique();
        op.HasOne(domain + nameof(FinancialYear), null).WithMany()
            .HasForeignKey("CompanyId", "FinancialYearId").HasPrincipalKey("CompanyId", "Id").OnDelete(DeleteBehavior.Restrict);
        op.HasOne(domain + nameof(User), null).WithMany().HasForeignKey("ActorId").OnDelete(DeleteBehavior.Restrict);
        op.HasOne(domain + nameof(AuditEvent), null).WithMany().HasForeignKey("AuditEventId").OnDelete(DeleteBehavior.Restrict);
        op.HasOne(operation, null).WithMany().HasForeignKey("CompanyId", "FinancialYearId", "OriginalCloseId")
            .HasPrincipalKey("CompanyId", "FinancialYearId", "Id").OnDelete(DeleteBehavior.Restrict);
        op.ToTable(OperationTable, t =>
        {
            t.HasCheckConstraint("CK_YearLifecycle_Operation", OperationCheck);
            t.HasTrigger("YearLifecycle_Insert");
            t.HasTrigger("YearLifecycle_NoUpdate");
            t.HasTrigger("YearLifecycle_NoDelete");
        });

        var row = model.Entity(position);
        foreach (var name in new[] { "CompanyId", "FinancialYearId", "OperationId", "CustomerId" })
            row.Property<Guid>(name).HasColumnType("TEXT");
        foreach (var name in new[] { "LedgerBalanceMinor", "InvoiceOutstandingMinor", "OpeningMinor",
                     "AdjustmentMinor", "ReceiptAdvanceMinor", "ReconciliationDifferenceMinor" })
            row.Property<long>(name).HasColumnType("INTEGER");
        row.HasKey("CompanyId", "FinancialYearId", "OperationId", "CustomerId");
        row.HasIndex("CompanyId", "CustomerId");
        row.HasOne(operation, null).WithMany().HasForeignKey("CompanyId", "FinancialYearId", "OperationId")
            .HasPrincipalKey("CompanyId", "FinancialYearId", "Id").OnDelete(DeleteBehavior.Restrict);
        row.HasOne(domain + nameof(Customer), null).WithMany().HasForeignKey("CompanyId", "CustomerId")
            .HasPrincipalKey("CompanyId", "Id").OnDelete(DeleteBehavior.Restrict);
        row.ToTable(PositionTable, t =>
        {
            t.HasCheckConstraint("CK_YearClosingPosition_Amounts", PositionCheck);
            t.HasTrigger("YearClosingPosition_Insert");
            t.HasTrigger("YearClosingPosition_NoUpdate");
            t.HasTrigger("YearClosingPosition_NoDelete");
        });
        model.Entity(domain + nameof(FinancialYear)).ToTable("FinancialYears", t =>
        {
            t.HasTrigger("FinancialYear_FormalHistoryUpdate");
            t.HasTrigger("FinancialYear_FormalHistoryDelete");
            t.HasTrigger("FinancialYear_FormalHistoryReplace");
        });
    }
}
