using GTS.Billing.Domain;

namespace GTS.Billing.Infrastructure;

internal static class RefundSourceAccounting
{
    internal static IQueryable<RefundFundingRestoration> RestoredBy(BillingDbContext db,DateOnly date)=>
        from restoration in db.Set<RefundFundingRestoration>()
        join entry in db.Set<RefundPaymentEvent>() on restoration.EventId equals entry.Id
        where entry.EffectiveDate<=date
        select restoration;

    internal static IQueryable<RefundFundingRestoration> FinancialRestoredBy(BillingDbContext db,DateOnly date)=>
        from restoration in RestoredBy(db,date)
        join position in RecognizedBy(db,date)
            on new {restoration.PaymentId,restoration.RecognitionId} equals new {position.PaymentId,position.RecognitionId}
        select restoration;

    internal static IQueryable<RefundFundingPosition> RecognizedBy(BillingDbContext db,DateOnly date)=>
        db.Set<RefundFundingPosition>().Where(x=>x.RecognizedDate<=date);
}
