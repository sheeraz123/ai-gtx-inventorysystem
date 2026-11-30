using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

internal static class RefundCorrectionSchema
{
    internal const string Kind="Kind IN ('Clear','Bounce','CancelCheque','Return','Reverse','CancelFuture')";
    internal const string Amount="typeof(AmountMinor)='integer' AND AmountMinor>0";
    internal const string Evidence="length(trim(Evidence))>0 AND (Kind='Clear' OR length(trim(Reason))>0)";

    internal static void Configure(ModelBuilder model)
    {
        var e=model.Entity<RefundPaymentEvent>();
        e.HasKey(x=>x.Id);
        e.HasIndex(x=>new{x.PaymentId,x.Version}).IsUnique();
        e.HasOne<RefundPaymentLine>().WithMany().HasForeignKey(x=>x.PaymentId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<CustomerLedgerEntry>().WithMany().HasForeignKey(x=>x.OriginalLedgerId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<FinancialYear>().WithMany().HasForeignKey(x=>x.FinancialYearId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<User>().WithMany().HasForeignKey(x=>x.ActorId).OnDelete(DeleteBehavior.Restrict);
        e.ToTable("RefundPaymentEvents",t=>
        {
            t.HasCheckConstraint("CK_RefundEvent_Kind",Kind);
            t.HasCheckConstraint("CK_RefundEvent_Amount",Amount);
            t.HasCheckConstraint("CK_RefundEvent_Evidence",Evidence);
            t.HasCheckConstraint("CK_RefundEvent_Version","Version>0");
            foreach(var name in new[]{"Validate","NoUpdate","NoDelete","NoReplace"})
                t.HasTrigger("RefundPaymentEvents_"+name);
        });
        var restoration=model.Entity<RefundFundingRestoration>();
        restoration.HasKey(x=>new{x.EventId,x.RecognitionId});
        restoration.HasIndex(x=>x.RecognitionId);
        restoration.HasOne<RefundPaymentEvent>().WithMany().HasForeignKey(x=>x.EventId).OnDelete(DeleteBehavior.Restrict);
        restoration.HasOne<RefundPaymentFunding>().WithMany().HasForeignKey(x=>new{x.PaymentId,x.RecognitionId}).OnDelete(DeleteBehavior.Restrict);
        restoration.ToTable("RefundFundingRestorations",t=>
        {
            t.HasCheckConstraint("CK_RefundRestoration_Amount",Amount);
            foreach(var name in new[]{"Validate","NoUpdate","NoDelete","NoReplace"})
                t.HasTrigger("RefundFundingRestorations_"+name);
        });
        model.Entity<RefundFundingPosition>().HasNoKey().ToView("RefundFundingPositions");
        model.Entity<CustomerLedgerEntry>().ToTable(t=>t.HasTrigger("RefundCorrectionLedger_Validate"));
    }
}
