using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

internal static class CustomerAdjustmentSchema
{
    internal static void Configure(ModelBuilder model)
    {
        var adjustment=model.Entity<CustomerAdjustment>();
        adjustment.HasKey(x=>x.Id);
        adjustment.Property(x=>x.Version).IsConcurrencyToken();
        adjustment.HasIndex(x=>new{x.CompanyId,x.CustomerId});
        adjustment.HasIndex(x=>new{x.CompanyId,x.FinancialYearId});
        adjustment.HasIndex(x=>x.InvoiceId);
        adjustment.HasIndex(x=>x.CreatedBy);
        adjustment.HasIndex(x=>x.UpdatedBy);
        adjustment.HasOne<Customer>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.CustomerId}).HasPrincipalKey(x=>new{x.CompanyId,x.Id}).OnDelete(DeleteBehavior.Restrict);
        adjustment.HasOne<FinancialYear>().WithMany().HasForeignKey(x=>new{x.CompanyId,x.FinancialYearId}).HasPrincipalKey(x=>new{x.CompanyId,x.Id}).OnDelete(DeleteBehavior.Restrict);
        adjustment.HasOne<SalesInvoice>().WithMany().HasForeignKey(x=>x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        adjustment.HasOne<User>().WithMany().HasForeignKey(x=>x.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        adjustment.HasOne<User>().WithMany().HasForeignKey(x=>x.UpdatedBy).OnDelete(DeleteBehavior.Restrict);
        adjustment.ToTable("CustomerAdjustments",table=>
        {
            table.HasCheckConstraint("CK_Adjustment_Evidence","typeof(AmountMinor)='integer' AND AmountMinor>0 AND NonGstConfirmed=1 AND length(trim(Reason))>0 AND Version>0");
            table.HasCheckConstraint("CK_Adjustment_Category","Direction IN ('Debit','Credit') AND (Category IN ('Non-tax financial balance correction','Other non-tax financial adjustment') OR (Direction='Debit' AND Category='Authorized non-tax financial charge') OR (Direction='Credit' AND Category IN ('Bad debt write-off','Authorized non-tax financial concession')))");
            table.HasTrigger("AdjustmentDraft_NoReplace");
            table.HasTrigger("AdjustmentDraft_Freeze");
        });

        var adjustmentDecision=model.Entity<CustomerAdjustmentDecision>();
        adjustmentDecision.HasKey(x=>x.Id);
        adjustmentDecision.HasIndex(x=>new{x.DraftId,x.Version}).IsUnique();
        adjustmentDecision.HasIndex(x=>x.ActorId);
        adjustmentDecision.HasOne<CustomerAdjustment>().WithMany().HasForeignKey(x=>x.DraftId).OnDelete(DeleteBehavior.Restrict);
        adjustmentDecision.HasOne<User>().WithMany().HasForeignKey(x=>x.ActorId).OnDelete(DeleteBehavior.Restrict);
        adjustmentDecision.ToTable("CustomerAdjustmentDecisions",table=>
        {
            table.HasCheckConstraint("CK_AdjustmentDecision_State","(Kind='Submit' AND State IN ('Pending Approval','Authorized Without Separate Approval') AND length(EvidenceJson)>0) OR (Kind IN ('Approve','Reapprove') AND State='Approved' AND length(EvidenceJson)>0) OR (Kind='Reject' AND State='Rejected' AND length(trim(Reason))>0) OR (Kind='Cancel' AND State='Cancelled' AND length(trim(Reason))>0)");
            table.HasTrigger("AdjustmentDecision_Validate");
            table.HasTrigger("AdjustmentDecision_NoUpdate");
            table.HasTrigger("AdjustmentDecision_NoDelete");
        });

        var postedAdjustment=model.Entity<CustomerPostedAdjustment>();
        postedAdjustment.HasKey(x=>x.DraftId);
        postedAdjustment.HasIndex(x=>x.NumberLedgerId).IsUnique();
        postedAdjustment.HasIndex(x=>new{x.CompanyId,x.OperationId}).IsUnique();
        postedAdjustment.HasIndex(x=>x.ActorId);
        postedAdjustment.HasOne<CustomerAdjustment>().WithMany().HasForeignKey(x=>x.DraftId).OnDelete(DeleteBehavior.Restrict);
        postedAdjustment.HasOne<DocumentNumberLedger>().WithMany().HasForeignKey(x=>x.NumberLedgerId).OnDelete(DeleteBehavior.Restrict);
        postedAdjustment.HasOne<User>().WithMany().HasForeignKey(x=>x.ActorId).OnDelete(DeleteBehavior.Restrict);
        postedAdjustment.ToTable("CustomerPostedAdjustments",table=>
        {
            table.HasTrigger("PostedAdjustment_Validate");
            table.HasTrigger("PostedAdjustment_NoUpdate");
            table.HasTrigger("PostedAdjustment_NoDelete");
        });

        model.Entity<CustomerLedgerEntry>().ToTable(t=>t.HasTrigger("AdjustmentLedger_Validate"));
    }
}
