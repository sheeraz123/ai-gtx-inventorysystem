using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

internal static class RefundDisbursementSchema
{
    internal static void Configure(ModelBuilder model)
    {
        var refundPaymentPreparation=model.Entity<RefundPaymentPreparation>();
        refundPaymentPreparation.HasKey(x=>x.DraftId);
        refundPaymentPreparation.HasIndex(x=>x.ActorId);
        refundPaymentPreparation.HasOne<CustomerRefundDraft>().WithMany().HasForeignKey(x=>x.DraftId).OnDelete(DeleteBehavior.Restrict);
        refundPaymentPreparation.HasOne<User>().WithMany().HasForeignKey(x=>x.ActorId).OnDelete(DeleteBehavior.Restrict);
        refundPaymentPreparation.Property(x=>x.Version).IsConcurrencyToken();
        refundPaymentPreparation.ToTable("RefundPaymentPreparations");

        var refundPaymentReapproval=model.Entity<RefundPaymentReapproval>();
        refundPaymentReapproval.HasKey(x=>x.Id);
        refundPaymentReapproval.HasIndex(x=>x.DraftId);
        refundPaymentReapproval.HasIndex(x=>x.ActorId);
        refundPaymentReapproval.HasOne<CustomerRefundDraft>().WithMany().HasForeignKey(x=>x.DraftId).OnDelete(DeleteBehavior.Restrict);
        refundPaymentReapproval.HasOne<User>().WithMany().HasForeignKey(x=>x.ActorId).OnDelete(DeleteBehavior.Restrict);
        refundPaymentReapproval.ToTable("RefundPaymentReapprovals",t=>
        {
            t.HasTrigger("RefundPaymentReapprovals_NoUpdate");
            t.HasTrigger("RefundPaymentReapprovals_NoDelete");
            t.HasTrigger("RefundPaymentReapprovals_NoReplace");
        });

        var customerPostedRefund=model.Entity<CustomerPostedRefund>();
        customerPostedRefund.HasKey(x=>x.DraftId);
        customerPostedRefund.HasAlternateKey(x=>new{x.CompanyId,x.DraftId});
        customerPostedRefund.HasIndex(x=>x.ActorId);
        customerPostedRefund.HasIndex(x=>x.NumberLedgerId).IsUnique();
        customerPostedRefund.HasIndex(x=>new{x.CompanyId,x.OperationId}).IsUnique();
        customerPostedRefund.HasOne<CustomerRefundDraft>().WithMany().HasForeignKey(x=>x.DraftId).OnDelete(DeleteBehavior.Restrict);
        customerPostedRefund.HasOne<DocumentNumberLedger>().WithMany().HasForeignKey(x=>x.NumberLedgerId).OnDelete(DeleteBehavior.Restrict);
        customerPostedRefund.HasOne<User>().WithMany().HasForeignKey(x=>x.ActorId).OnDelete(DeleteBehavior.Restrict);
        customerPostedRefund.ToTable("CustomerPostedRefunds",t=>
        {
            t.HasTrigger("RefundPosted_Validate");
            t.HasTrigger("OutgoingRefundPosted_RequireOperation");
            t.HasTrigger("CustomerPostedRefunds_NoUpdate");
            t.HasTrigger("CustomerPostedRefunds_NoDelete");
            t.HasTrigger("CustomerPostedRefunds_NoReplace");
        });

        var refundPaymentLine=model.Entity<RefundPaymentLine>();
        refundPaymentLine.Property(x=>x.ChequeNumber).HasDefaultValue("");
        refundPaymentLine.HasKey(x=>x.Id);
        refundPaymentLine.HasAlternateKey(x=>new{x.DraftId,x.Id});
        refundPaymentLine.HasIndex(x=>new{x.CompanyId,x.DraftId});
        refundPaymentLine.HasIndex(x=>new{x.DraftId,x.Line}).IsUnique();
        refundPaymentLine.HasIndex(x=>new{x.CompanyId,x.DuplicateKey}).IsUnique().HasFilter("DuplicateKey IS NOT NULL");
        refundPaymentLine.HasOne<CustomerPostedRefund>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.DraftId}).HasPrincipalKey(x=>new{x.CompanyId,x.DraftId}).OnDelete(DeleteBehavior.Restrict);
        refundPaymentLine.ToTable("RefundPaymentLines",t=>
        {
            t.HasCheckConstraint("CK_RefundPayment_Line","(Mode='Cheque' AND length(trim(ChequeNumber))>0 AND ChequeDate IS NOT NULL OR Mode<>'Cheque' AND ChequeNumber='' AND ChequeDate IS NULL) AND typeof(AmountMinor)='integer' AND AmountMinor>0 AND Line>0 AND ((Mode='Cash' AND DuplicateKey IS NULL) OR (Mode IN ('Bank Transfer','UPI','Card Refund','Cheque') AND length(coalesce(DuplicateKey,''))=64))");
            t.HasTrigger("RefundPaymentLine_Validate");
            t.HasTrigger("OutgoingRefundLine_RequireIdentity");
            t.HasTrigger("OutgoingRefundLine_Claim");
            t.HasTrigger("RefundPaymentLines_NoUpdate");
            t.HasTrigger("RefundPaymentLines_NoDelete");
            t.HasTrigger("RefundPaymentLines_NoReplace");
        });

        var refundPaymentFunding=model.Entity<RefundPaymentFunding>();
        refundPaymentFunding.HasKey(x=>new{x.PaymentId,x.RecognitionId});
        refundPaymentFunding.HasIndex(x=>new{x.DraftId,x.PaymentId});
        refundPaymentFunding.HasIndex(x=>new{x.DraftId,x.RecognitionId});
        refundPaymentFunding.HasIndex(x=>x.RecognitionId);
        refundPaymentFunding.HasOne<RefundPaymentLine>().WithMany().HasForeignKey(x=>new{x.DraftId,x.PaymentId}).HasPrincipalKey(x=>new{x.DraftId,x.Id}).OnDelete(DeleteBehavior.Restrict);
        refundPaymentFunding.HasOne<CustomerRefundFunding>().WithMany().HasForeignKey(x=>new{x.DraftId,x.RecognitionId}).OnDelete(DeleteBehavior.Restrict);
        refundPaymentFunding.ToTable("RefundPaymentFunding",t=>
        {
            t.HasCheckConstraint("CK_RefundPaymentFunding_Amount","typeof(AmountMinor)='integer' AND AmountMinor>0");
            t.HasTrigger("RefundPaymentFunding_Validate");
            t.HasTrigger("RefundPaymentFunding_NoUpdate");
            t.HasTrigger("RefundPaymentFunding_NoDelete");
            t.HasTrigger("RefundPaymentFunding_NoReplace");
        });

        model.Entity<CustomerLedgerEntry>().ToTable(t=>t.HasTrigger("RefundPaymentLedger_Validate"));
        model.Entity<CustomerRefundReservation>().ToTable(t=>t.HasTrigger("RefundPosted_BlockRelease"));
        model.Entity<CustomerRefundDecision>().ToTable(t=>t.HasTrigger("RefundPosted_BlockDecision"));
        model.Entity<RefundPaymentPreparation>().ToTable(t=>t.HasTrigger("RefundPosted_FreezePreparation"));
        model.Entity<RefundPaymentPreparation>().ToTable(t=>t.HasTrigger("RefundPosted_RetainPreparation"));
        model.Entity<RefundPaymentPreparation>().ToTable(t=>t.HasTrigger("RefundPosted_NoPreparationReplace"));
    }
}
