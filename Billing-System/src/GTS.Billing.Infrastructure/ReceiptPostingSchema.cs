using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

internal static class ReceiptPostingSchema
{
    internal static void Configure(ModelBuilder model)
    {
        var receipt=model.Entity<CustomerReceipt>();
        receipt.ToTable("CustomerReceipts",t=>
        {
            t.HasCheckConstraint("CK_CustomerReceipt_Total","typeof(TotalMinor)='integer' AND TotalMinor>0 AND OperationId=DraftId");
            t.HasTrigger("CustomerReceipts_NoUpdate");
            t.HasTrigger("CustomerReceipts_NoDelete");
            t.HasTrigger("CustomerReceipts_Validate");
        });
        receipt.HasKey(x=>x.DraftId);
        receipt.HasAlternateKey(x=>new{x.CompanyId,x.DraftId});
        receipt.HasIndex(x=>new{x.CompanyId,x.OperationId}).IsUnique();
        receipt.HasIndex(x=>new{x.CompanyId,x.NumberLedgerId}).IsUnique();
        receipt.HasIndex(x=>new{x.CompanyId,x.FinancialYearId,x.Number}).IsUnique();
        receipt.HasOne<CustomerReceiptDraft>().WithMany().HasForeignKey(x=>x.DraftId).OnDelete(DeleteBehavior.Restrict);
        receipt.HasOne<Customer>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.CustomerId})
            .HasPrincipalKey(x=>new{x.CompanyId,x.Id}).OnDelete(DeleteBehavior.Restrict);
        receipt.HasOne<FinancialYear>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.FinancialYearId})
            .HasPrincipalKey(x=>new{x.CompanyId,x.Id}).OnDelete(DeleteBehavior.Restrict);
        receipt.HasOne<DocumentNumberLedger>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.NumberLedgerId})
            .HasPrincipalKey(x=>new{x.CompanyId,x.Id}).OnDelete(DeleteBehavior.Restrict);
        receipt.HasOne<User>().WithMany().HasForeignKey(x=>x.PostedBy).OnDelete(DeleteBehavior.Restrict);
        var payment=model.Entity<CustomerReceiptPayment>();
        payment.ToTable("CustomerReceiptPayments",t=>
        {
            t.HasCheckConstraint("CK_ReceiptPayment_Amount","typeof(AmountMinor)='integer' AND AmountMinor>0 AND Line BETWEEN 1 AND 50");
            t.HasCheckConstraint("CK_ReceiptPayment_Mode","(Mode='Cheque' AND RecognitionPolicy='AfterClearance' AND ChequeDate IS NOT NULL) OR (Mode IN ('Cash','Bank Transfer','UPI','Card') AND RecognitionPolicy='EffectiveDate' AND ChequeDate IS NULL)");
            t.HasCheckConstraint("CK_ReceiptPayment_Duplicate","(Mode='Cash' AND DuplicateKey IS NULL) OR (Mode<>'Cash' AND length(coalesce(DuplicateKey,''))=64)");
            t.HasTrigger("CustomerReceiptPayments_NoUpdate");
            t.HasTrigger("CustomerReceiptPayments_NoDelete");
            t.HasTrigger("CustomerReceiptPayments_Validate");
        });
        payment.HasIndex(x=>new{x.CompanyId,x.ReceiptId,x.Line}).IsUnique();
        payment.HasIndex(x=>new{x.CompanyId,x.DuplicateKey}).IsUnique().HasFilter("DuplicateKey IS NOT NULL");
        payment.HasOne<CustomerReceipt>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.ReceiptId})
            .HasPrincipalKey(x=>new{x.CompanyId,x.DraftId}).OnDelete(DeleteBehavior.Restrict);
    }
}
