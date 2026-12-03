using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace GTS.Billing.Infrastructure;

public sealed class BillingDbContext(DbContextOptions<BillingDbContext> options) : DbContext(options), IUnitOfWork, ICompanyReader
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        SchemaV6.Configure(modelBuilder);
        var gst=modelBuilder.Entity<GstRegistration>();
        gst.Property(x=>x.IsInvoiceDefault).HasDefaultValue(false);
        gst.HasIndex(x=>x.CompanyId,"InvoiceTaxDefault").HasDatabaseName("UX_GstRegistrations_InvoiceDefault").IsUnique().HasFilter("IsInvoiceDefault = 1");
        gst.ToTable(t=>t.HasCheckConstraint("CK_Gst_InvoiceDefault","IsInvoiceDefault IN (0,1) AND (IsInvoiceDefault = 0 OR IsActive = 1)"));
        SecuritySchema.Configure(modelBuilder);
        SettingsSchema.Configure(modelBuilder);
        UnitBrandSchema.Configure(modelBuilder);
        TaxSchema.Configure(modelBuilder);
        NumberingSchema.Configure(modelBuilder);
        FinancialYearClosingSchema.ConfigureV1(modelBuilder, runtime:true);
        CustomerImportSchema.ConfigureV1(modelBuilder, runtime:true);
        CustomerRefundSchema.Configure(modelBuilder);
        RefundDisbursementSchema.Configure(modelBuilder);
        RefundCorrectionSchema.Configure(modelBuilder);
        CustomerAdjustmentSchema.Configure(modelBuilder);
        AdjustmentReversalSchema.Configure(modelBuilder);
        RefundAdjustmentIdentity.Configure(modelBuilder);
        SalesInvoiceSchema.Configure(modelBuilder);
        ProductVariantSchema.Configure(modelBuilder);
        var ledger=modelBuilder.Entity<CustomerLedgerEntry>().ToTable("CustomerLedgerEntries",table=>
        {
            table.HasCheckConstraint("CK_CustomerLedger_Amounts",
                "typeof(DebitMinor)='integer' AND typeof(CreditMinor)='integer' AND DebitMinor>=0 AND CreditMinor>=0 AND (DebitMinor=0 OR CreditMinor=0)");
            table.HasCheckConstraint("CK_CustomerLedger_Source",
                "(Source='ReceiptPaymentReversal' AND OriginalId IS NOT NULL AND CutoffDate IS NULL AND DebitMinor>0 AND CreditMinor=0) OR (Source='ChequeClearance' AND OriginalId IS NULL AND CutoffDate IS NULL AND DebitMinor=0 AND CreditMinor>0) OR (Source='ChequeReturn' AND OriginalId IS NOT NULL AND CutoffDate IS NULL AND DebitMinor>0 AND CreditMinor=0) OR (Source='ReceiptPayment' AND OriginalId IS NULL AND CutoffDate IS NULL AND DebitMinor=0 AND CreditMinor>0) OR (Source='Opening' AND OriginalId IS NULL AND CutoffDate IS NOT NULL AND length(Basis)>0 AND (DebitMinor>0 OR CreditMinor>0)) OR (Source='Invoice' AND OriginalId IS NULL AND CutoffDate IS NULL AND CreditMinor=0) OR (Source='RefundPayment' AND OriginalId IS NULL AND CutoffDate IS NULL AND DebitMinor>0 AND CreditMinor=0) OR (Source IN ('RefundPaymentReversal','RefundPaymentCancellation') AND OriginalId IS NOT NULL AND CutoffDate IS NULL AND CreditMinor>0 AND DebitMinor=0) OR (Source='DebitAdjustment' AND OriginalId IS NULL AND CutoffDate IS NULL AND DebitMinor>0 AND CreditMinor=0) OR (Source='CreditAdjustment' AND OriginalId IS NULL AND CutoffDate IS NULL AND CreditMinor>0 AND DebitMinor=0) OR (Source='DebitAdjustmentReversal' AND OriginalId IS NOT NULL AND CutoffDate IS NULL AND CreditMinor>0 AND DebitMinor=0) OR (Source='CreditAdjustmentReversal' AND OriginalId IS NOT NULL AND CutoffDate IS NULL AND DebitMinor>0 AND CreditMinor=0) OR (Source IN ('InvoiceReversal','OpeningReversal') AND OriginalId IS NOT NULL AND CutoffDate IS NULL)");
            table.HasTrigger("CustomerLedger_NoUpdate");
            table.HasTrigger("CustomerLedger_NoDelete");
            table.HasTrigger("CustomerLedger_Validate");
        });
        ledger.HasKey(x=>x.Id);
        ledger.HasIndex(x=>new{x.CompanyId,x.Source,x.DocumentId}).IsUnique().HasDatabaseName("UX_CustomerLedger_Event");
        ledger.HasIndex(x=>x.OriginalId).IsUnique().HasFilter("OriginalId IS NOT NULL AND Source<>'ReceiptPaymentReversal' AND Source<>'RefundPaymentReversal' AND Source<>'DebitAdjustmentReversal' AND Source<>'CreditAdjustmentReversal'").HasDatabaseName("UX_CustomerLedger_Reversal");
        ledger.HasIndex(x=>new{x.OriginalId,x.EffectiveDate}).HasDatabaseName("IX_CustomerLedger_Original_Effective");
        ledger.HasIndex(x=>new{x.CompanyId,x.CustomerId,x.EffectiveDate,x.PostedUtc,x.Id}).HasDatabaseName("IX_CustomerLedger_Chronology");
        ledger.HasOne<Customer>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.CustomerId})
            .HasPrincipalKey(x=>new{x.CompanyId,x.Id}).OnDelete(DeleteBehavior.Restrict);
        ledger.HasOne<FinancialYear>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.FinancialYearId})
            .HasPrincipalKey(x=>new{x.CompanyId,x.Id}).OnDelete(DeleteBehavior.Restrict);
        ledger.HasOne<User>().WithMany().HasForeignKey(x=>x.ActorId).OnDelete(DeleteBehavior.Restrict);
        ledger.HasOne<CustomerLedgerEntry>().WithMany().HasForeignKey(x=>x.OriginalId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<FinancialYear>().ToTable(table=>table.HasTrigger("CustomerLedger_FinancialYearBoundaries"));
        var receipt=modelBuilder.Entity<CustomerReceiptDraft>().ToTable("CustomerReceiptDrafts",table=>
        {
            table.HasCheckConstraint("CK_ReceiptDraft_Payments","json_valid(PaymentsJson) AND json_type(PaymentsJson)='array' AND json_array_length(PaymentsJson) BETWEEN 1 AND 50");
            table.HasCheckConstraint("CK_ReceiptDraft_Total","typeof(TotalMinor)='integer' AND TotalMinor>0");
        });
        receipt.HasKey(x=>x.Id);
        receipt.Property(x=>x.Version).IsConcurrencyToken();
        receipt.HasIndex(x=>new{x.CompanyId,x.CustomerId,x.FinancialYearId,x.UpdatedUtc});
        receipt.HasOne<Customer>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.CustomerId})
            .HasPrincipalKey(x=>new{x.CompanyId,x.Id}).OnDelete(DeleteBehavior.Restrict);
        receipt.HasOne<FinancialYear>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.FinancialYearId})
            .HasPrincipalKey(x=>new{x.CompanyId,x.Id}).OnDelete(DeleteBehavior.Restrict);
        receipt.HasOne<User>().WithMany().HasForeignKey(x=>x.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        receipt.HasOne<User>().WithMany().HasForeignKey(x=>x.UpdatedBy).OnDelete(DeleteBehavior.Restrict);
        receipt.ToTable(t=>t.HasTrigger("CustomerReceiptDrafts_PostedNoUpdate"));
        ReceiptPostingSchema.Configure(modelBuilder);
        var receiptIdentity=modelBuilder.Entity<ReceiptDocumentIdentity>().ToTable("ReceiptDocumentIdentities",t=>
        {
            t.HasTrigger("ReceiptDocumentIdentities_NoUpdate");
            t.HasTrigger("ReceiptDocumentIdentities_NoDelete");
            t.HasTrigger("ReceiptDocumentIdentities_NoReplace");
        });
        receiptIdentity.HasKey(x=>x.ReceiptId);
        receiptIdentity.HasOne<CustomerReceipt>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.ReceiptId})
            .HasPrincipalKey(x=>new{x.CompanyId,x.DraftId}).OnDelete(DeleteBehavior.Restrict);
        var cheque=modelBuilder.Entity<ChequeEvent>();
        cheque.ToTable("CustomerChequeEvents",t=>
        {
            t.HasCheckConstraint("CK_ChequeEvent_Transition","(Step=1 AND Kind IN ('Cleared','Bounced','Cancelled')) OR (Step=2 AND Kind='Returned')");
            t.HasCheckConstraint("CK_ChequeEvent_Evidence","(Kind='Cleared' AND length(trim(BankReference))>0) OR (Kind<>'Cleared' AND length(trim(Reason))>0)");
            t.HasTrigger("CustomerChequeEvents_NoUpdate");
            t.HasTrigger("CustomerChequeEvents_NoDelete");
            t.HasTrigger("CustomerChequeEvents_Validate");
        });
        cheque.HasIndex(x=>new{x.CompanyId,x.PaymentId,x.Step}).IsUnique();
        cheque.HasOne<CustomerReceiptPayment>().WithMany().HasForeignKey(x=>x.PaymentId).OnDelete(DeleteBehavior.Restrict);
        cheque.HasOne<FinancialYear>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.FinancialYearId})
            .HasPrincipalKey(x=>new{x.CompanyId,x.Id}).OnDelete(DeleteBehavior.Restrict);
        cheque.HasOne<User>().WithMany().HasForeignKey(x=>x.ActorId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<FinancialYear>().ToTable(t=>t.HasTrigger("CustomerChequeEvents_YearBoundaries"));
        var allocation=modelBuilder.Entity<PaymentAllocationEvent>();
        allocation.ToTable("PaymentAllocationEvents",t=>
        {
            t.HasCheckConstraint("CK_PaymentAllocation_Amount","typeof(AmountMinor)='integer' AND AmountMinor>0 AND Line>0");
            t.HasCheckConstraint("CK_PaymentAllocation_Method","length(Signature)=64 AND ((OriginalId IS NULL AND Method IN ('FIFO','Manual')) OR (OriginalId IS NOT NULL AND Method IN ('Reversal','ChequeReturn','ReceiptReversal','InvoiceCancellation') AND length(trim(Reason))>0))");
            t.HasTrigger("PaymentAllocationEvents_NoUpdate");
            t.HasTrigger("PaymentAllocationEvents_NoDelete");
            t.HasTrigger("PaymentAllocationEvents_Validate");
        });
        allocation.HasIndex(x=>new{x.CompanyId,x.OperationId,x.Line}).IsUnique();
        allocation.HasIndex(x=>new{x.CompanyId,x.CustomerId});
        allocation.HasIndex(x=>new{x.CompanyId,x.InvoiceId,x.EffectiveDate});
        allocation.HasIndex(x=>new{x.CompanyId,x.FinancialYearId});
        allocation.HasIndex(x=>new{x.RecognitionId,x.EffectiveDate});
        allocation.HasIndex(x=>x.OriginalId);
        allocation.HasIndex(x=>x.ActorId);
        allocation.HasIndex(x=>x.InvoiceId);
        allocation.HasOne<Customer>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.CustomerId}).HasPrincipalKey(x=>new{x.CompanyId,x.Id}).OnDelete(DeleteBehavior.Restrict);
        allocation.HasOne<SalesInvoice>().WithMany().HasForeignKey(x=>x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        allocation.HasOne<FinancialYear>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.FinancialYearId}).HasPrincipalKey(x=>new{x.CompanyId,x.Id}).OnDelete(DeleteBehavior.Restrict);
        allocation.HasOne<CustomerLedgerEntry>().WithMany().HasForeignKey(x=>x.RecognitionId).OnDelete(DeleteBehavior.Restrict);
        allocation.HasOne<PaymentAllocationEvent>().WithMany().HasForeignKey(x=>x.OriginalId).OnDelete(DeleteBehavior.Restrict);
        allocation.HasOne<User>().WithMany().HasForeignKey(x=>x.ActorId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<DocumentNumberLedger>().ToTable(t=>t.HasTrigger("PaymentAllocationEvents_BlockInvoiceCancellation"));
        modelBuilder.Entity<CustomerLedgerEntry>().ToTable(t=>t.HasTrigger("PaymentAllocationEvents_BlockAllocatedReturn"));
        modelBuilder.Entity<FinancialYear>().ToTable(t=>t.HasTrigger("PaymentAllocationEvents_YearBoundaries"));
        var reversal=modelBuilder.Entity<ReceiptPaymentReversal>();
        reversal.ToTable("ReceiptPaymentReversals",t=>
        {
            t.HasCheckConstraint("CK_ReceiptPaymentReversal_Amount","typeof(AmountMinor)='integer' AND AmountMinor>0");
            t.HasCheckConstraint("CK_ReceiptPaymentReversal_Evidence","length(trim(Reason))>0 AND length(trim(Reference))>0");
            t.HasTrigger("ReceiptPaymentReversals_NoUpdate");
            t.HasTrigger("ReceiptPaymentReversals_NoDelete");
            t.HasTrigger("ReceiptPaymentReversals_Validate");
        });
        reversal.HasOne<CustomerLedgerEntry>().WithMany().HasForeignKey(x=>x.RecognitionId).OnDelete(DeleteBehavior.Restrict);
        reversal.HasOne<FinancialYear>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.FinancialYearId})
            .HasPrincipalKey(x=>new{x.CompanyId,x.Id}).OnDelete(DeleteBehavior.Restrict);
        reversal.HasOne<User>().WithMany().HasForeignKey(x=>x.ActorId).OnDelete(DeleteBehavior.Restrict);
    }
    public async Task<Company?> FindAsync(Guid id, CancellationToken cancellationToken = default) =>
        await Set<Company>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
    public async Task<IDataTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default) =>
        new DataTransaction(await Database.BeginTransactionAsync(cancellationToken));
    private sealed class DataTransaction(IDbContextTransaction transaction) : IDataTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken = default) => transaction.CommitAsync(cancellationToken);
        public Task RollbackAsync(CancellationToken cancellationToken = default) => transaction.RollbackAsync(cancellationToken);
        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }
    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        foreach (var entry in ChangeTracker.Entries<Record>().Where(e => e.State == EntityState.Modified))
            entry.Entity.Version = checked(entry.Property(x => x.Version).OriginalValue + 1);
        return base.SaveChangesAsync(cancellationToken);
    }
}
