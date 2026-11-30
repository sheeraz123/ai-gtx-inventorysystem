using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

internal static class CustomerRefundSchema
{
    internal static void Configure(ModelBuilder model)
    {
        model.Entity<PaymentAllocationEvent>().ToTable(t=>t.HasTrigger("RefundReservations_GuardAllocation"));
        model.Entity<CustomerLedgerEntry>().ToTable(t=>t.HasTrigger("RefundReservations_GuardReversal"));
        var draft=model.Entity<CustomerRefundDraft>();
        draft.ToTable("CustomerRefundDrafts",t=>
        {
            t.HasCheckConstraint("CK_RefundDraft_Amount","typeof(AmountMinor)='integer' AND AmountMinor>0");
            t.HasCheckConstraint("CK_RefundDraft_State","State IN ('Draft','Reserved','Released')");
        });
        draft.HasKey(x=>x.Id);
        draft.Property(x=>x.Version).IsConcurrencyToken();
        draft.HasIndex(x=>new{x.CompanyId,x.CustomerId,x.FinancialYearId});
        draft.HasOne<Customer>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.CustomerId}).HasPrincipalKey(x=>new{x.CompanyId,x.Id}).OnDelete(DeleteBehavior.Restrict);
        draft.HasOne<FinancialYear>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.FinancialYearId}).HasPrincipalKey(x=>new{x.CompanyId,x.Id}).OnDelete(DeleteBehavior.Restrict);
        draft.HasOne<User>().WithMany().HasForeignKey(x=>x.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        draft.HasOne<User>().WithMany().HasForeignKey(x=>x.UpdatedBy).OnDelete(DeleteBehavior.Restrict);

        var funding=model.Entity<CustomerRefundFunding>();
        funding.ToTable("CustomerRefundFunding",t=>
        {
            t.HasCheckConstraint("CK_RefundFunding_Amount","typeof(AmountMinor)='integer' AND AmountMinor>0");
            t.HasTrigger("RefundFunding_Validate");
        });
        funding.HasKey(x=>new{x.DraftId,x.RecognitionId});
        funding.HasOne<CustomerRefundDraft>().WithMany().HasForeignKey(x=>x.DraftId).OnDelete(DeleteBehavior.Restrict);
        funding.HasOne<CustomerLedgerEntry>().WithMany().HasForeignKey(x=>x.RecognitionId).OnDelete(DeleteBehavior.Restrict);

        var reservation=model.Entity<CustomerRefundReservation>();
        reservation.ToTable("CustomerRefundReservations",t=>
        {
            t.HasCheckConstraint("CK_RefundReservation_Amount","typeof(AmountMinor)='integer' AND AmountMinor>0");
            t.HasTrigger("RefundReservations_Validate");
            t.HasTrigger("RefundReservations_NoUpdate");
            t.HasTrigger("RefundReservations_NoDelete");
        });
        reservation.HasKey(x=>x.Id);
        reservation.HasIndex(x=>x.RecognitionId);
        reservation.HasOne<CustomerRefundFunding>().WithMany().HasForeignKey(x=>new{x.DraftId,x.RecognitionId}).OnDelete(DeleteBehavior.Restrict);
        reservation.HasOne<CustomerRefundReservation>().WithMany().HasForeignKey(x=>x.OriginalId).OnDelete(DeleteBehavior.Restrict);
        reservation.HasOne<User>().WithMany().HasForeignKey(x=>x.ActorId).OnDelete(DeleteBehavior.Restrict);

        draft.ToTable(t=>t.HasTrigger("RefundDraft_Freeze"));
        funding.ToTable(t=>
        {
            t.HasTrigger("RefundFunding_FreezeInsert");
            t.HasTrigger("RefundFunding_FreezeUpdate");
            t.HasTrigger("RefundFunding_FreezeDelete");
        });
        model.Entity<FinancialYear>().ToTable(t=>t.HasTrigger("RefundReservations_YearClose"));
        var decision=model.Entity<CustomerRefundDecision>();
        decision.ToTable("CustomerRefundDecisions",t=>
        {
            t.HasCheckConstraint("CK_RefundDecision_Action","(Action='Submit' AND State IN ('Pending Approval','Authorized Without Separate Approval') AND length(SnapshotJson)>0) OR (Action='Approve' AND State='Approved' AND SnapshotJson='') OR (Action='Reject' AND State='Rejected' AND SnapshotJson='' AND length(trim(Reason))>0) OR (Action='Cancel' AND State='Cancelled' AND SnapshotJson='' AND length(trim(Reason))>0)");
            t.HasTrigger("RefundDecision_Validate");
            t.HasTrigger("RefundDecision_NoUpdate");
            t.HasTrigger("RefundDecision_NoDelete");
        });
        decision.HasKey(x=>x.Id);
        decision.HasIndex(x=>new{x.DraftId,x.Version}).IsUnique();
        decision.HasOne<CustomerRefundDraft>().WithMany().HasForeignKey(x=>x.DraftId).OnDelete(DeleteBehavior.Restrict);
        decision.HasOne<User>().WithMany().HasForeignKey(x=>x.ActorId).OnDelete(DeleteBehavior.Restrict);
    }
}
