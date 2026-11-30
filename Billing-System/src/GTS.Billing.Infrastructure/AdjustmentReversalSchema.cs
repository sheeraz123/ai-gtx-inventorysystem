using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

internal static class AdjustmentReversalSchema
{
    internal static void Configure(ModelBuilder model)
    {
        var draft=model.Entity<AdjustmentReversalDraft>();
        draft.Property(x=>x.Version).IsConcurrencyToken();
        draft.HasOne<CustomerPostedAdjustment>().WithMany().HasForeignKey(x=>x.AdjustmentId).OnDelete(DeleteBehavior.Restrict);
        draft.HasOne<CustomerLedgerEntry>().WithMany().HasForeignKey(x=>x.OriginalLedgerId).OnDelete(DeleteBehavior.Restrict);
        draft.HasOne<Customer>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.CustomerId}).HasPrincipalKey(x=>new{x.CompanyId,x.Id}).OnDelete(DeleteBehavior.Restrict);
        draft.HasOne<FinancialYear>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.FinancialYearId}).HasPrincipalKey(x=>new{x.CompanyId,x.Id}).OnDelete(DeleteBehavior.Restrict);
        draft.HasOne<User>().WithMany().HasForeignKey(x=>x.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        draft.HasOne<User>().WithMany().HasForeignKey(x=>x.UpdatedBy).OnDelete(DeleteBehavior.Restrict);
        draft.ToTable("AdjustmentReversalDrafts",table=>
        {
            table.HasCheckConstraint("CK_AdjustmentReversal_Draft","typeof(AmountMinor)='integer' AND AmountMinor>0 AND Version>0 AND length(trim(Reason))>0 AND length(trim(Evidence))>0");
            table.HasTrigger("AdjustmentReversalDraft_NoReplace");
            table.HasTrigger("AdjustmentReversalDraft_Freeze");
        });

        var decision=model.Entity<AdjustmentReversalDecision>();
        decision.HasIndex(x=>new{x.DraftId,x.Version}).IsUnique();
        decision.HasOne<AdjustmentReversalDraft>().WithMany().HasForeignKey(x=>x.DraftId).OnDelete(DeleteBehavior.Restrict);
        decision.HasOne<User>().WithMany().HasForeignKey(x=>x.ActorId).OnDelete(DeleteBehavior.Restrict);
        decision.ToTable("AdjustmentReversalDecisions",table=>
        {
            table.HasCheckConstraint("CK_AdjustmentReversal_Decision","(Kind='Submit' AND State IN ('Pending Approval','Authorized Without Separate Approval') AND length(EvidenceJson)>0) OR (Kind IN ('Approve','Reapprove') AND State='Approved' AND length(EvidenceJson)>0) OR (Kind='Reject' AND State='Rejected' AND length(trim(Reason))>0) OR (Kind='Cancel' AND State='Cancelled' AND length(trim(Reason))>0)");
            table.HasTrigger("AdjustmentReversalDecision_Validate");
            table.HasTrigger("AdjustmentReversalDecision_NoUpdate");
            table.HasTrigger("AdjustmentReversalDecision_NoDelete");
        });

        var posted=model.Entity<PostedAdjustmentReversal>();
        posted.HasKey(x=>x.DraftId);
        posted.HasIndex(x=>x.LedgerEntryId).IsUnique();
        posted.HasOne<CustomerLedgerEntry>().WithMany().HasForeignKey(x=>x.LedgerEntryId).OnDelete(DeleteBehavior.Restrict);
        posted.HasIndex(x=>new{x.CompanyId,x.OperationId}).IsUnique();
        posted.HasOne<AdjustmentReversalDraft>().WithMany().HasForeignKey(x=>x.DraftId).OnDelete(DeleteBehavior.Restrict);
        posted.HasOne<User>().WithMany().HasForeignKey(x=>x.ActorId).OnDelete(DeleteBehavior.Restrict);
        posted.ToTable("PostedAdjustmentReversals",table=>
        {
            table.HasTrigger("PostedAdjustmentReversal_Validate");
            table.HasTrigger("PostedAdjustmentReversal_NoUpdate");
            table.HasTrigger("PostedAdjustmentReversal_NoDelete");
        });

        model.Entity<CustomerLedgerEntry>().ToTable(table=>table.HasTrigger("AdjustmentReversalLedger_Validate"));
    }
}
