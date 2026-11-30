using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

internal sealed class CustomerLedgerDashboardStore(BillingDbContext db, Guid company, Guid actor)
{
    internal sealed record HistoryAccess(bool Opening, bool Posting, bool Receipt, bool Cheque, bool Refund,
        bool RefundCorrection, bool Adjustment, bool AdjustmentReversal);

    private IQueryable<CustomerLedgerEntry> Entries => new CustomerLedgerPosting(db, company, actor).Entries.AsNoTracking();

    internal async Task<CustomerLedgerResult> ReadAsync(Guid? customer, HistoryAccess access, CancellationToken ct)
    {
        var observed = DateTimeOffset.Now;
        var today = DateOnly.FromDateTime(observed.LocalDateTime);
        var (data, error) = await new CustomerOutstandingStore(db, company, actor)
            .ProjectAsync(new(today, CustomerId:customer), today, ct);
        if (data is null) return error!;

        var overdue = data.Invoices.Count(x => x.OutstandingMinor > 0 && x.DaysOverdue > 0);
        var ageing = data.Ageing;
        var receivables = new DashboardReceivables(ageing, data.CompleteInvoiceMinor, ageing.KnownInvoiceCounts.Values.Sum(), overdue,
            data.CompleteInvoiceMinor.HasValue && ageing.KnownInvoiceCounts[AgeingBucket.UnknownDueDate] == 0 ? ageing.Overdue : null,
            data.Customers.Count(x => !x.HistoryComplete), data.Customers.Sum(x => x.AffectedInvoices));
        var positions = data.Customers.Select(x => x.Measures.AuthoritativeBalance).ToArray();
        var debit = positions.Where(x => x > 0).Sum(x => x!.Value);
        var credit = positions.Where(x => x < 0).Sum(x => checked(-x!.Value));
        var net = checked(debit - credit);
        var incomplete = positions.Count(x => x is null);
        var ledger = new DashboardLedgerPosition(debit, credit, net, incomplete == 0 ? debit : null,
            incomplete == 0 ? credit : null, incomplete == 0 ? net : null, incomplete);

        var incoming = await IncomingAsync(today, customer, ct);
        var pending = await new CustomerChequeStore(db, company, actor).PendingTotalsAsync(today, customer, ct);
        var (activity, permissionLimited) = await ActivityAsync(today, customer, access, ct);
        var measures = data.Measures;
        return new(CompanyOutcome.Success, Dashboard:new(
            new(company, data.CompanyName, customer, data.CustomerScope, today, today, observed.UtcDateTime),
            receivables, incoming, pending, new(measures.KnownHistoricalAdvance, measures.HistoricalAdvance,
                measures.CurrentRefundableAdvance, measures.CurrentRefundEncumbrance),
            ledger, Array.AsReadOnly(activity), permissionLimited));
    }

    internal async Task<DashboardIncomingReceipts> IncomingAsync(DateOnly today, Guid? customer, CancellationToken ct, DateOnly? from = null)
    {
        var firstDate = from ?? today;
        var ledger = Entries;
        var chequeEvents = db.Set<ChequeEvent>().Where(x => x.CompanyId == company);
        var receipts = db.Set<CustomerReceipt>().Where(x => x.CompanyId == company);
        var payments = db.Set<CustomerReceiptPayment>().Where(x => x.CompanyId == company);
        var years = db.Set<FinancialYear>().Where(x => x.CompanyId == company);
        var validRecognitions =
            from entry in ledger
            where (entry.Source == "ReceiptPayment" || entry.Source == "ChequeClearance") &&
                entry.EffectiveDate <= today && entry.OriginalId == null && entry.CreditMinor > 0 && entry.DebitMinor == 0 &&
                (customer == null || entry.CustomerId == customer)
            join clearance in chequeEvents.Where(e => e.Kind == "Cleared" && e.Step == 1)
                on entry.DocumentId equals clearance.Id into clearances
            from clearance in clearances.DefaultIfEmpty()
            join payment in payments on (entry.Source == "ReceiptPayment" ? entry.DocumentId :
                clearance.PaymentId) equals payment.Id
            join receipt in receipts on payment.ReceiptId equals receipt.DraftId
            where receipt.CustomerId == entry.CustomerId && receipt.Number == entry.Reference &&
                receipt.Date <= entry.EffectiveDate && payment.AmountMinor == entry.CreditMinor &&
                years.Any(y => y.Id == entry.FinancialYearId && y.Start <= entry.EffectiveDate && y.End >= entry.EffectiveDate) &&
                (entry.Source == "ReceiptPayment"
                    ? payment.RecognitionPolicy == "EffectiveDate" && payment.EffectiveDate == entry.EffectiveDate &&
                        receipt.FinancialYearId == entry.FinancialYearId &&
                        (payment.Mode == "Cash" || payment.Mode == "Bank Transfer" || payment.Mode == "UPI" || payment.Mode == "Card")
                    : payment.Mode == "Cheque" && payment.RecognitionPolicy == "AfterClearance" &&
                        clearance.EffectiveDate == entry.EffectiveDate && clearance.FinancialYearId == entry.FinancialYearId &&
                        payment.EffectiveDate <= entry.EffectiveDate && payment.ChequeDate <= entry.EffectiveDate)
            select new { EntryId = entry.Id, ReceiptId = receipt.DraftId, PaymentId = payment.Id };

        var receiptReversals = db.Set<ReceiptPaymentReversal>().Where(x => x.CompanyId == company);
        var movements = await ledger.Where(x => x.EffectiveDate >= firstDate && x.EffectiveDate <= today &&
                (customer == null || x.CustomerId == customer) &&
                (x.Source == "ReceiptPayment" || x.Source == "ChequeClearance" ||
                    x.Source == "ReceiptPaymentReversal" || x.Source == "ChequeReturn"))
            .Select(x => new
            {
                x.Source, x.DebitMinor, x.CreditMinor,
                ReceiptId = validRecognitions.Where(v => v.EntryId == x.Id).Select(v => (Guid?)v.ReceiptId).FirstOrDefault(),
                ValidReversal = x.OriginalId != null && x.DebitMinor > 0 && x.CreditMinor == 0 &&
                    (from original in ledger
                     join valid in validRecognitions on original.Id equals valid.EntryId
                     where original.Id == x.OriginalId && original.CustomerId == x.CustomerId &&
                         original.Reference == x.Reference && original.EffectiveDate <= x.EffectiveDate &&
                         (x.Source == "ReceiptPaymentReversal"
                             ? original.Source == "ReceiptPayment" && receiptReversals.Any(r =>
                                 r.Id == x.DocumentId && r.RecognitionId == original.Id && r.EffectiveDate == x.EffectiveDate &&
                                 r.FinancialYearId == x.FinancialYearId && r.AmountMinor == x.DebitMinor && r.ActorId == x.ActorId) &&
                                 years.Any(y => y.Id == x.FinancialYearId && y.Start <= x.EffectiveDate && y.End >= x.EffectiveDate) &&
                                 ledger.Where(r => r.OriginalId == original.Id && r.Source == "ReceiptPaymentReversal" &&
                                     r.EffectiveDate <= today).Sum(r => r.DebitMinor) <= original.CreditMinor
                             : x.Source == "ChequeReturn" && original.Source == "ChequeClearance" &&
                                 x.DebitMinor == original.CreditMinor && chequeEvents.Any(e =>
                                     e.Id == x.DocumentId && e.PaymentId == valid.PaymentId && e.Step == 2 && e.Kind == "Returned" &&
                                     e.EffectiveDate == x.EffectiveDate && e.FinancialYearId == x.FinancialYearId))
                     select original.Id).Any()
            }).ToArrayAsync(ct);

        var recognition = movements.Where(x => x.Source is "ReceiptPayment" or "ChequeClearance").ToArray();
        var recognized = recognition.Where(x => x.ReceiptId.HasValue).ToArray();
        var reversals = movements.Where(x => x.Source == "ReceiptPaymentReversal").ToArray();
        var returns = movements.Where(x => x.Source == "ChequeReturn").ToArray();
        var gross = recognized.Sum(x => x.CreditMinor);
        var reversal = reversals.Where(x => x.ValidReversal).Sum(x => x.DebitMinor);
        var returned = returns.Where(x => x.ValidReversal).Sum(x => x.DebitMinor);
        // Check for missing ledger links from the source side too. A missing row cannot appear in the ledger-led scan.
        var missingPayments = await payments.Where(payment =>
            payment.RecognitionPolicy == "EffectiveDate" && payment.Mode != "Cheque" &&
            payment.EffectiveDate >= firstDate && payment.EffectiveDate <= today &&
            (customer == null || receipts.Any(r => r.DraftId == payment.ReceiptId && r.CustomerId == customer)) &&
            !ledger.Any(l => l.Source == "ReceiptPayment" && l.DocumentId == payment.Id &&
                l.EffectiveDate == payment.EffectiveDate && validRecognitions.Any(v => v.EntryId == l.Id)))
            .CountAsync(ct);
        var missingCheques = await (from e in chequeEvents
            where e.EffectiveDate >= firstDate && e.EffectiveDate <= today && (e.Kind == "Cleared" || e.Kind == "Returned") &&
                (customer == null || payments.Any(p => p.Id == e.PaymentId &&
                    receipts.Any(r => r.DraftId == p.ReceiptId && r.CustomerId == customer))) &&
                (!payments.Any(p => p.Id == e.PaymentId && receipts.Any(r => r.DraftId == p.ReceiptId)) ||
                !ledger.Any(l => l.Source == (e.Kind == "Cleared" ? "ChequeClearance" : "ChequeReturn") &&
                    l.DocumentId == e.Id && l.EffectiveDate == e.EffectiveDate))
            group e by e.Kind into events
            select new { events.Key, Count = events.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var missingReversals = await receiptReversals.Where(r =>
            r.EffectiveDate >= firstDate && r.EffectiveDate <= today &&
            (customer == null || ledger.Any(l => l.CustomerId == customer &&
                (l.Id == r.RecognitionId || l.Source == "ReceiptPaymentReversal" && l.DocumentId == r.Id))) &&
            (!years.Any(y => y.Id == r.FinancialYearId && y.Start <= r.EffectiveDate && y.End >= r.EffectiveDate) ||
             r.AmountMinor <= 0 ||
             !ledger.Any(original => original.Id == r.RecognitionId && original.Source == "ReceiptPayment" &&
                original.EffectiveDate <= r.EffectiveDate && validRecognitions.Any(v => v.EntryId == original.Id) &&
                ledger.Count(l => l.Source == "ReceiptPaymentReversal" && l.DocumentId == r.Id &&
                    l.OriginalId == original.Id && l.CustomerId == original.CustomerId && l.Reference == original.Reference &&
                    l.FinancialYearId == r.FinancialYearId && l.EffectiveDate == r.EffectiveDate &&
                    l.DebitMinor == r.AmountMinor && l.CreditMinor == 0 && l.ActorId == r.ActorId) == 1)))
            .CountAsync(ct);
        var unresolvedGross = checked(recognition.Length - recognized.Length + missingPayments + missingCheques.GetValueOrDefault("Cleared"));
        var unresolvedReversals = checked(reversals.Count(x => !x.ValidReversal) + missingReversals);
        var unresolvedReturns = checked(returns.Count(x => !x.ValidReversal) + missingCheques.GetValueOrDefault("Returned"));
        var unresolved = checked(unresolvedGross + unresolvedReversals + unresolvedReturns);
        return new(gross, unresolvedGross == 0 ? gross : null, recognized.Length,
            recognized.Select(x => x.ReceiptId).Distinct().Count(), reversal, unresolvedReversals == 0 ? reversal : null,
            returned, unresolvedReturns == 0 ? returned : null,
            unresolved == 0 ? checked(gross - reversal - returned) : null, unresolved);
    }

    private async Task<(DashboardMovement[] Rows, bool PermissionLimited)> ActivityAsync(
        DateOnly today, Guid? customer, HistoryAccess access, CancellationToken ct)
    {
        var allowed = new List<string>();
        if (access.Opening) allowed.AddRange(["Opening", "OpeningReversal"]);
        if (access.Posting)
        {
            allowed.AddRange(["Invoice", "InvoiceReversal"]);
            if (access.Receipt) allowed.AddRange(["ReceiptPayment", "ReceiptPaymentReversal"]);
            if (access.Cheque) allowed.AddRange(["ChequeClearance", "ChequeReturn"]);
            if (access.Refund) allowed.Add("RefundPayment");
            if (access.RefundCorrection) allowed.AddRange(["RefundPaymentReversal", "RefundPaymentCancellation"]);
            if (access.Adjustment) allowed.AddRange(["DebitAdjustment", "CreditAdjustment"]);
            if (access.AdjustmentReversal) allowed.AddRange(["DebitAdjustmentReversal", "CreditAdjustmentReversal"]);
        }
        var permissionLimited = !(access.Opening && access.Posting && access.Receipt && access.Cheque &&
            access.Refund && access.RefundCorrection && access.Adjustment && access.AdjustmentReversal);
        if (allowed.Count == 0) return ([], permissionLimited);

        var rows = await (from entry in Entries
            join party in db.Set<Customer>() on new {entry.CompanyId, Id = entry.CustomerId} equals new {party.CompanyId, party.Id}
            where entry.EffectiveDate <= today && (customer == null || entry.CustomerId == customer) && allowed.Contains(entry.Source)
            orderby entry.PostedUtc descending, entry.Id
            select new DashboardMovement(party.Code, party.LegalName, entry.Source,
                entry.Source != "Opening" && entry.Source != "OpeningReversal" &&
                entry.Source != "DebitAdjustmentReversal" && entry.Source != "CreditAdjustmentReversal" &&
                db.Set<DocumentNumberLedger>().Any(x => x.CompanyId == company && x.CompleteNumber == entry.Reference)
                    ? entry.Reference : null,
                entry.EffectiveDate, entry.PostedUtc, entry.DebitMinor, entry.CreditMinor)).Take(25).ToArrayAsync(ct);
        return (rows, permissionLimited);
    }
}
