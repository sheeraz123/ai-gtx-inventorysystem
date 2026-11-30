using System.Text.Json;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

internal sealed class ClosingSourceIntegrity(BillingDbContext db, Guid company)
{
    private sealed record Expected(string Source, Guid Document, Guid Customer, Guid Year, DateOnly Date,
        long Debit, long Credit, Guid? Original, Guid Actor, string Reference, Guid? LedgerId = null);

    internal async Task CheckAsync(DateOnly cutoff, DateOnly today, List<ClosingCondition> conditions, CancellationToken ct)
    {
        var years = await db.Set<FinancialYear>().Where(x => x.CompanyId == company)
            .Select(x => new { x.Id, x.Start, x.End }).ToDictionaryAsync(x => x.Id, ct);
        var ledger = await db.Set<CustomerLedgerEntry>().AsNoTracking().Where(x => x.CompanyId == company &&
            (x.Source == "RefundPayment" || x.Source == "RefundPaymentReversal" || x.Source == "RefundPaymentCancellation" ||
             x.Source == "DebitAdjustment" || x.Source == "CreditAdjustment" ||
             x.Source == "DebitAdjustmentReversal" || x.Source == "CreditAdjustmentReversal")).ToArrayAsync(ct);
        var byId = ledger.ToDictionary(x => x.Id);
        var byEvent = ledger.ToLookup(x => (x.Source, x.DocumentId));
        var matched = new HashSet<Guid>();

        void Issue(string code, Guid customer, Guid id) =>
            conditions.Add(new(code, ClosingConditionKind.Blocker,
                "The financial source and its ledger counterpart could not be reconciled.", customer, id));

        void Match(Expected expected, DateOnly? through = null)
        {
            var rows = byEvent[(expected.Source, expected.Document)];
            var boundary = through ?? cutoff;
            if (expected.Date > boundary && rows.All(x => x.EffectiveDate > boundary)) return;
            var entry = rows.SingleOrDefaultIfUnique();
            if (entry is null || !years.TryGetValue(expected.Year, out var year) ||
                expected.Date < year.Start || expected.Date > year.End ||
                expected.Debit < 0 || expected.Credit < 0 || (expected.Debit > 0) == (expected.Credit > 0) ||
                entry.CustomerId != expected.Customer || entry.FinancialYearId != expected.Year ||
                entry.EffectiveDate != expected.Date || entry.OriginalId != expected.Original ||
                entry.DebitMinor != expected.Debit || entry.CreditMinor != expected.Credit ||
                entry.ActorId != expected.Actor || entry.Reference != expected.Reference ||
                expected.LedgerId.HasValue && expected.LedgerId != entry.Id || !matched.Add(entry.Id))
                Issue(expected.Source + "Counterpart", expected.Customer, expected.Document);
        }

        var orphanAdjustments = await db.Set<CustomerPostedAdjustment>()
            .Where(p => p.CompanyId == company && !db.Set<CustomerAdjustment>()
                .Any(d => d.Id == p.DraftId && d.CompanyId == company))
            .Select(p => p.DraftId).ToArrayAsync(ct);
        var orphanReversals = await db.Set<PostedAdjustmentReversal>()
            .Where(p => p.CompanyId == company && !db.Set<AdjustmentReversalDraft>()
                .Any(d => d.Id == p.DraftId && d.CompanyId == company))
            .Select(p => p.DraftId).ToArrayAsync(ct);
        foreach (var id in orphanAdjustments.Concat(orphanReversals))
            conditions.Add(new("OrphanPostedAdjustment", ClosingConditionKind.Blocker,
                "A posted adjustment or reversal has no same-company source defining its effective date.", SourceId: id));

        var adjustments = await (from posted in db.Set<CustomerPostedAdjustment>()
            join draft in db.Set<CustomerAdjustment>() on posted.DraftId equals draft.Id
            where posted.CompanyId == company && draft.CompanyId == company
            select new { posted, draft }).ToArrayAsync(ct);
        foreach (var x in adjustments)
        {
            var debit = x.draft.Direction == "Debit";
            Match(new(x.draft.Direction + "Adjustment", x.draft.Id, x.draft.CustomerId, x.draft.FinancialYearId,
                x.draft.EffectiveDate, debit ? x.draft.AmountMinor : 0, debit ? 0 : x.draft.AmountMinor,
                null, x.posted.ActorId, x.posted.Number));
        }

        var reversals = await (from posted in db.Set<PostedAdjustmentReversal>()
            join draft in db.Set<AdjustmentReversalDraft>() on posted.DraftId equals draft.Id
            where posted.CompanyId == company && draft.CompanyId == company
            select new { posted, draft }).ToArrayAsync(ct);
        foreach (var x in reversals)
        {
            if (!byId.TryGetValue(x.draft.OriginalLedgerId, out var original) ||
                original.Source is not ("CreditAdjustment" or "DebitAdjustment") ||
                original.DocumentId != x.draft.AdjustmentId || original.CustomerId != x.draft.CustomerId ||
                original.EffectiveDate > x.draft.EffectiveDate)
            {
                if (x.draft.EffectiveDate <= cutoff) Issue("AdjustmentReversalOriginal", x.draft.CustomerId, x.draft.Id);
                continue;
            }
            var debit = original.Source == "CreditAdjustment";
            Match(new(original.Source + "Reversal", x.draft.Id, x.draft.CustomerId, x.draft.FinancialYearId,
                x.draft.EffectiveDate, debit ? x.draft.AmountMinor : 0, debit ? 0 : x.draft.AmountMinor,
                original.Id, x.posted.ActorId, x.posted.InternalReference, x.posted.LedgerEntryId));
        }

        var payments = await (from line in db.Set<RefundPaymentLine>()
            join posted in db.Set<CustomerPostedRefund>() on line.DraftId equals posted.DraftId
            join draft in db.Set<CustomerRefundDraft>() on line.DraftId equals draft.Id
            where line.CompanyId == company && posted.CompanyId == company && draft.CompanyId == company
            select new { line.Id, line.Mode, line.AmountMinor, line.EffectiveDate, line.ChequeDate,
                draft.CustomerId, draft.FinancialYearId, draft.RequestDate, posted.ActorId, posted.Number,
                posted.PostedUtc }).ToArrayAsync(ct);
        var events = (await (from e in db.Set<RefundPaymentEvent>()
            join line in db.Set<RefundPaymentLine>() on e.PaymentId equals line.Id
            where line.CompanyId == company
            select e).ToArrayAsync(ct)).ToLookup(x => x.PaymentId);
        foreach (var p in payments)
        {
            var history = events[p.Id].OrderBy(e => e.Version).ToArray();
            var cheque = p.Mode == "Cheque";
            if (cheque && (p.ChequeDate is not DateOnly issued || issued < p.RequestDate ||
                issued > p.EffectiveDate || p.AmountMinor <= 0 ||
                !years.TryGetValue(p.FinancialYearId, out var paymentYear) ||
                p.RequestDate < paymentYear.Start || p.EffectiveDate > paymentYear.End))
                Issue("OutgoingChequePayment", p.CustomerId, p.Id);
            if (cheque && !history.Any(e => e.Kind == "Clear") && byEvent[("RefundPayment", p.Id)].Any())
                Issue("OutgoingChequePrematureDebit", p.CustomerId, p.Id);
            if (p.Mode != "Cheque")
                Match(new("RefundPayment", p.Id, p.CustomerId, p.FinancialYearId,
                    p.EffectiveDate, p.AmountMinor, 0, null, p.ActorId, p.Number));
            RefundPaymentEvent? previous = null;
            long reversedMinor = 0;
            foreach (var e in history)
            {
                var validTransition = e.Kind switch
                {
                    "Clear" => cheque && previous is null && e.OriginalLedgerId is null &&
                        p.ChequeDate.HasValue && e.EffectiveDate >= p.ChequeDate.Value && e.EffectiveDate >= p.EffectiveDate,
                    "Bounce" or "CancelCheque" => cheque && previous is null && e.OriginalLedgerId is null &&
                        p.ChequeDate.HasValue && e.EffectiveDate >= p.ChequeDate.Value,
                    "Return" => cheque && previous?.Kind == "Clear" &&
                        byEvent[("RefundPayment", p.Id)].Any(l => l.Id == e.OriginalLedgerId &&
                            l.EffectiveDate == previous.EffectiveDate && l.FinancialYearId == previous.FinancialYearId),
                    "Reverse" => !cheque && previous?.Kind != "CancelFuture" && e.OriginalLedgerId.HasValue &&
                        e.EffectiveDate >= p.EffectiveDate,
                    "CancelFuture" => !cheque && previous is null && e.OriginalLedgerId.HasValue &&
                        e.EffectiveDate < p.EffectiveDate && e.FinancialYearId == p.FinancialYearId,
                    _ => false
                };
                if (e.Kind == "Reverse") reversedMinor = checked(reversedMinor + e.AmountMinor);
                if (!validTransition || e.Version != checked((previous?.Version ?? 0) + 1) ||
                    e.AmountMinor <= 0 || (e.Kind == "Reverse" ? reversedMinor > p.AmountMinor : e.AmountMinor != p.AmountMinor) ||
                    e.EffectiveDate < p.RequestDate || e.EffectiveDate > today || e.PostedUtc < p.PostedUtc ||
                    previous is not null && (e.EffectiveDate < previous.EffectiveDate || e.PostedUtc < previous.PostedUtc) ||
                    !years.TryGetValue(e.FinancialYearId, out var eventYear) ||
                    e.EffectiveDate < eventYear.Start || e.EffectiveDate > eventYear.End ||
                    string.IsNullOrWhiteSpace(e.Evidence) || e.Kind != "Clear" && string.IsNullOrWhiteSpace(e.Reason))
                    Issue("RefundPaymentLifecycle", p.CustomerId, e.Id);
                if (e.Kind == "Clear")
                {
                    Match(new("RefundPayment", p.Id, p.CustomerId, e.FinancialYearId,
                        e.EffectiveDate, p.AmountMinor, 0, null, e.ActorId, p.Number), today);
                }
                else if (e.Kind is "Reverse" or "Return" or "CancelFuture")
                {
                    var source = e.Kind == "CancelFuture" ? "RefundPaymentCancellation" : "RefundPaymentReversal";
                    var original = byEvent[("RefundPayment", p.Id)].SingleOrDefaultIfUnique();
                    var date = e.Kind == "CancelFuture" ? p.EffectiveDate : e.EffectiveDate;
                    if (date <= cutoff && (original is null || original.Id != e.OriginalLedgerId ||
                        (e.Kind == "Return") != (p.Mode == "Cheque") ||
                        (e.Kind == "CancelFuture"
                            ? e.EffectiveDate >= date || e.FinancialYearId != p.FinancialYearId || e.AmountMinor != p.AmountMinor
                            : e.EffectiveDate < original.EffectiveDate)))
                        Issue("RefundCorrectionOriginal", p.CustomerId, e.Id);
                    Match(new(source, e.Id, p.CustomerId, e.FinancialYearId, date,
                        0, e.AmountMinor, e.OriginalLedgerId, e.ActorId, p.Number), cheque ? today : null);
                }
                previous = e;
            }
        }

        foreach (var entry in ledger.Where(x => x.EffectiveDate <= cutoff && !matched.Contains(x.Id)))
            Issue("Unexpected" + entry.Source, entry.CustomerId, entry.DocumentId);

        await CheckAllocationCapacityAsync(cutoff, conditions, ct);
        await CheckRefundFundingAsync(conditions, ct);
        var currentFunds = await new CustomerAllocationStore(db, company, Guid.Empty).FundsByCustomerAsync(null, today, ct);
        foreach (var (customer, fund) in currentFunds)
            if (fund.HistoricalFree < 0 || fund.Reserved < 0 || fund.Reserved > fund.HistoricalFree)
                conditions.Add(new("OperationalReservationCapacity", ClosingConditionKind.Blocker,
                    "Remaining refund commitments exceed the reliable receipt-specific capacity or have an invalid balance.",
                    customer, fund.Id));
    }

    private async Task CheckRefundFundingAsync(List<ClosingCondition> conditions, CancellationToken ct)
    {
        var drafts = db.Set<CustomerRefundDraft>().Where(x => x.CompanyId == company);
        var allDrafts = db.Set<CustomerRefundDraft>();
        var allPayments = db.Set<RefundPaymentLine>();
        var allEvents = db.Set<RefundPaymentEvent>();
        var allRecognitions = db.Set<CustomerLedgerEntry>();
        var requestFundingOrphans = await db.Set<CustomerRefundFunding>().Where(x =>
            (drafts.Any(d => d.Id == x.DraftId) ||
             allRecognitions.Any(r => r.Id == x.RecognitionId && r.CompanyId == company) ||
             !allDrafts.Any(d => d.Id == x.DraftId) && !allRecognitions.Any(r => r.Id == x.RecognitionId)) &&
            (!drafts.Any(d => d.Id == x.DraftId) ||
             !allRecognitions.Any(r => r.Id == x.RecognitionId && r.CompanyId == company)))
            .Select(x => x.DraftId).Distinct().ToArrayAsync(ct);
        var incompletePostedRefunds = await db.Set<CustomerPostedRefund>()
            .Where(r => r.CompanyId == company && (!drafts.Any(d => d.Id == r.DraftId) ||
                !allPayments.Any(p => p.DraftId == r.DraftId && p.CompanyId == company)))
            .Select(r => r.DraftId).ToArrayAsync(ct);
        // Start from each dependent table. A failed parent join must not erase the evidence being checked.
        var fundingOrphans = await db.Set<RefundPaymentFunding>().Where(x =>
            (drafts.Any(d => d.Id == x.DraftId) ||
             allPayments.Any(p => p.Id == x.PaymentId && p.CompanyId == company) ||
             allRecognitions.Any(r => r.Id == x.RecognitionId && r.CompanyId == company) ||
             !allDrafts.Any(d => d.Id == x.DraftId) && !allPayments.Any(p => p.Id == x.PaymentId) &&
                !allRecognitions.Any(r => r.Id == x.RecognitionId)) &&
            (!drafts.Any(d => d.Id == x.DraftId) ||
             !allPayments.Any(p => p.Id == x.PaymentId && p.DraftId == x.DraftId && p.CompanyId == company) ||
             !db.Set<CustomerPostedRefund>().Any(p => p.DraftId == x.DraftId && p.CompanyId == company) ||
             !allRecognitions.Any(r => r.Id == x.RecognitionId && r.CompanyId == company)))
            .Select(x => x.PaymentId).Distinct().ToArrayAsync(ct);
        var reservationOrphans = await db.Set<CustomerRefundReservation>().Where(x =>
            (drafts.Any(d => d.Id == x.DraftId) ||
             allRecognitions.Any(r => r.Id == x.RecognitionId && r.CompanyId == company) ||
             !allDrafts.Any(d => d.Id == x.DraftId) && !allRecognitions.Any(r => r.Id == x.RecognitionId)) &&
            (!drafts.Any(d => d.Id == x.DraftId) ||
             !allRecognitions.Any(r => r.Id == x.RecognitionId && r.CompanyId == company)))
            .Select(x => x.Id).ToArrayAsync(ct);
        var restorationOrphans = await db.Set<RefundFundingRestoration>().Where(x =>
            (allPayments.Any(p => p.Id == x.PaymentId && p.CompanyId == company) ||
             allEvents.Any(e => e.Id == x.EventId && allPayments.Any(p => p.Id == e.PaymentId && p.CompanyId == company)) ||
             allRecognitions.Any(r => r.Id == x.RecognitionId && r.CompanyId == company) ||
             !allPayments.Any(p => p.Id == x.PaymentId || allEvents.Any(e => e.Id == x.EventId && e.PaymentId == p.Id)) &&
                !allRecognitions.Any(r => r.Id == x.RecognitionId)) &&
            (!allPayments.Any(p => p.Id == x.PaymentId && p.CompanyId == company) ||
             !allEvents.Any(e => e.Id == x.EventId && e.PaymentId == x.PaymentId) ||
             !allRecognitions.Any(r => r.Id == x.RecognitionId && r.CompanyId == company) ||
             !db.Set<RefundPaymentFunding>().Any(f => f.PaymentId == x.PaymentId && f.RecognitionId == x.RecognitionId)))
            .Select(x => x.EventId).Distinct().ToArrayAsync(ct);
        var paymentOrphans = await allPayments.Where(p =>
            (p.CompanyId == company || drafts.Any(d => d.Id == p.DraftId)) &&
            (p.CompanyId != company || !drafts.Any(d => d.Id == p.DraftId) ||
             !db.Set<CustomerPostedRefund>().Any(r => r.CompanyId == company && r.DraftId == p.DraftId)))
            .Select(p => p.Id).ToArrayAsync(ct);
        var companyYears = db.Set<FinancialYear>().Where(y => y.CompanyId == company);
        // The payment date is needed to place some corrections, including scheduled cancellation offsets.
        // With missing or contradictory parent evidence, retain the blocker without applying a date filter.
        var correctionOrphans = await allEvents.Where(e =>
            (companyYears.Any(y => y.Id == e.FinancialYearId) ||
             allPayments.Any(p => p.Id == e.PaymentId && p.CompanyId == company) ||
             allRecognitions.Any(l => l.CompanyId == company &&
                 (l.Id == e.OriginalLedgerId || l.DocumentId == e.Id &&
                     (l.Source == "RefundPaymentReversal" || l.Source == "RefundPaymentCancellation"))) ||
             !db.Set<FinancialYear>().Any(y => y.Id == e.FinancialYearId) &&
                 !allPayments.Any(p => p.Id == e.PaymentId) &&
                 !allRecognitions.Any(l => l.Id == e.OriginalLedgerId)) &&
            (!allPayments.Any(p => p.Id == e.PaymentId && p.CompanyId == company &&
                drafts.Any(d => d.Id == p.DraftId) &&
                db.Set<CustomerPostedRefund>().Any(r => r.DraftId == p.DraftId && r.CompanyId == company)) ||
             !companyYears.Any(y => y.Id == e.FinancialYearId) ||
             (e.Kind == "Reverse" || e.Kind == "Return" || e.Kind == "CancelFuture") && !e.OriginalLedgerId.HasValue ||
             (e.Kind == "Clear" || e.Kind == "Bounce" || e.Kind == "CancelCheque") && e.OriginalLedgerId.HasValue ||
             e.OriginalLedgerId.HasValue && !allRecognitions.Any(l => l.Id == e.OriginalLedgerId &&
                 l.CompanyId == company && l.Source == "RefundPayment" && l.DocumentId == e.PaymentId &&
                 allPayments.Any(p => p.Id == e.PaymentId && drafts.Any(d => d.Id == p.DraftId &&
                     d.CustomerId == l.CustomerId)))))
            .Select(e => e.Id).ToArrayAsync(ct);
        foreach (var id in correctionOrphans)
            conditions.Add(new("OrphanRefundCorrectionEvidence", ClosingConditionKind.Blocker,
                "A refund correction has missing or conflicting payment, year or recognition evidence.", SourceId: id));
        foreach (var id in fundingOrphans.Concat(reservationOrphans).Concat(restorationOrphans)
                     .Concat(paymentOrphans).Concat(incompletePostedRefunds).Concat(requestFundingOrphans).Distinct())
            conditions.Add(new("OrphanRefundFundingEvidence", ClosingConditionKind.Blocker,
                "Refund funding evidence has a missing or conflicting parent relationship.", SourceId: id));

        var sources = await db.Set<CustomerLedgerEntry>().Where(x => x.CompanyId == company &&
            (x.Source == "ReceiptPayment" || x.Source == "ChequeClearance")).ToDictionaryAsync(x => x.Id, ct);
        var payments = await (from payment in db.Set<RefundPaymentLine>()
            join draft in drafts on payment.DraftId equals draft.Id
            where payment.CompanyId == company
            select new { payment.Id, payment.DraftId, payment.AmountMinor, payment.EffectiveDate, payment.Line,
                draft.CustomerId, draft.RequestDate }).ToArrayAsync(ct);
        var funding = (await (from row in db.Set<RefundPaymentFunding>()
            join payment in db.Set<RefundPaymentLine>() on row.PaymentId equals payment.Id
            where payment.CompanyId == company
            select row).ToArrayAsync(ct)).ToLookup(x => x.PaymentId);
        var reservations = (await (from row in db.Set<CustomerRefundReservation>()
            join draft in drafts on row.DraftId equals draft.Id
            select new { Row = row, draft.CustomerId, draft.RequestDate }).ToArrayAsync(ct));
        var reservationById = reservations.ToDictionary(x => x.Row.Id, x => x.Row);
        var releases = reservations.Where(x => x.Row.OriginalId.HasValue)
            .ToLookup(x => x.Row.OriginalId!.Value, x => x.Row);
        var events = (await (from row in db.Set<RefundPaymentEvent>()
            join payment in db.Set<RefundPaymentLine>() on row.PaymentId equals payment.Id
            where payment.CompanyId == company
            select row).ToArrayAsync(ct)).ToLookup(x => x.PaymentId);
        var restorations = (await (from row in db.Set<RefundFundingRestoration>()
            join payment in db.Set<RefundPaymentLine>() on row.PaymentId equals payment.Id
            where payment.CompanyId == company
            select row).ToArrayAsync(ct)).ToLookup(x => x.PaymentId);
        void Block(string code, Guid customer, Guid id) => conditions.Add(new(code, ClosingConditionKind.Blocker,
            "Refund funding or reservation evidence is inconsistent.", customer, id));
        bool ValidSource(Guid sourceId, Guid customer, DateOnly date) =>
            sources.TryGetValue(sourceId, out var source) && source.CustomerId == customer &&
            source.EffectiveDate <= date && source.DebitMinor == 0 && source.CreditMinor > 0;

        var requests = await drafts.ToArrayAsync(ct);
        var decisions = (await (from decision in db.Set<CustomerRefundDecision>()
            join draft in drafts on decision.DraftId equals draft.Id
            select decision).ToArrayAsync(ct)).ToLookup(x => x.DraftId);
        var requestFunding = (await (from choice in db.Set<CustomerRefundFunding>()
            join draft in drafts on choice.DraftId equals draft.Id
            select choice).ToArrayAsync(ct)).ToLookup(x => x.DraftId);
        var postedRefunds = await db.Set<CustomerPostedRefund>().Where(x => x.CompanyId == company)
            .ToDictionaryAsync(x => x.DraftId, ct);
        var reservedByRequest = reservations.ToLookup(x => x.Row.DraftId, x => x.Row);
        var paymentsByRequest = payments.ToLookup(x => x.DraftId);
        foreach (var request in requests)
        {
            var history = decisions[request.Id].OrderBy(x => x.Version).ToArray();
            var held = reservedByRequest[request.Id].ToArray();
            var lines = paymentsByRequest[request.Id].OrderBy(x => x.EffectiveDate).ThenBy(x => x.Line).ToArray();
            var posted = postedRefunds.GetValueOrDefault(request.Id);
            if (history.Length == 0 && held.Length == 0 && lines.Length == 0 && posted is null && request.State == "Draft")
                continue;

            var choices = requestFunding[request.Id].OrderBy(x => x.RecognitionId)
                .Select(x => new RefundFundingChoice(x.RecognitionId, x.AmountMinor)).ToArray();
            var submission = history.FirstOrDefault();
            CustomerRefundWorkflow.Submission? basis = null;
            if (submission?.Action == "Submit")
            {
                try { basis = CustomerRefundWorkflow.Read(submission.SnapshotJson); }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
            }
            var terminal = history.LastOrDefault();
            var released = terminal?.Action is "Reject" or "Cancel";
            var supportedHistory = history.Select(x => x.Version).Distinct().Count() == history.Length &&
                history.Count(x => x.Action == "Submit") == 1 &&
                (submission?.State is RefundRequestStatus.Pending or RefundRequestStatus.Authorized) &&
                terminal is not null && (released
                    ? request.State == "Released" && posted is null &&
                        terminal.State == (terminal.Action == "Reject" ? RefundRequestStatus.Rejected : RefundRequestStatus.Cancelled)
                    : request.State == "Reserved" && (terminal.State is RefundRequestStatus.Pending or
                        RefundRequestStatus.Authorized or RefundRequestStatus.Approved));
            if (!supportedHistory || basis?.Funding is null || basis.Id != request.Id || basis.Company != company ||
                basis.Customer != request.CustomerId || basis.Year != request.FinancialYearId ||
                basis.Date != request.RequestDate || basis.AmountMinor != request.AmountMinor ||
                basis.Reason != request.Reason || basis.Reference != request.Reference || basis.Remarks != request.Remarks ||
                !basis.Funding.SequenceEqual(choices) || choices.Sum(x => x.AmountMinor) != request.AmountMinor ||
                choices.Length == 0 || choices.Select(x => x.RecognitionId).Distinct().Count() != choices.Length ||
                choices.Any(x => x.AmountMinor <= 0 || !ValidSource(x.RecognitionId, request.CustomerId, request.RequestDate)))
            {
                Block("RefundRequestFundingBasis", request.CustomerId, request.Id);
                continue;
            }
            var expectedReservations = new HashSet<Guid>();
            foreach (var choice in choices)
            {
                var origin = CustomerRefundWorkflow.EventId(submission!.Id, choice.RecognitionId);
                expectedReservations.Add(origin);
                if (!reservationById.TryGetValue(origin, out var reservation) || reservation.DraftId != request.Id ||
                    reservation.RecognitionId != choice.RecognitionId || reservation.AmountMinor != choice.AmountMinor ||
                    reservation.OriginalId.HasValue || reservation.ActorId != submission.ActorId)
                    Block("RefundSubmissionReservationSet", request.CustomerId, request.Id);
                if (!released) continue;
                var releaseId = CustomerRefundWorkflow.EventId(terminal!.Id, choice.RecognitionId);
                expectedReservations.Add(releaseId);
                if (!reservationById.TryGetValue(releaseId, out var release) || release.DraftId != request.Id ||
                    release.RecognitionId != choice.RecognitionId || release.AmountMinor != choice.AmountMinor ||
                    release.OriginalId != origin || release.ActorId != terminal.ActorId)
                    Block("RefundDecisionReleaseSet", request.CustomerId, request.Id);
            }
            if (!expectedReservations.SetEquals(held.Select(x => x.Id)))
                Block("UnexpectedRefundReservation", request.CustomerId, request.Id);
            if (posted is null)
            {
                if (lines.Length > 0) Block("UnpostedRefundHasPayments", request.CustomerId, request.Id);
                continue;
            }
            if (terminal!.State is not (RefundRequestStatus.Authorized or RefundRequestStatus.Approved) ||
                lines.Length == 0 || lines.Sum(x => x.AmountMinor) != request.AmountMinor ||
                lines.Select(x => x.Line).Distinct().Count() != lines.Length || lines.Any(x => x.AmountMinor <= 0))
            {
                Block("PostedRefundPaymentSet", request.CustomerId, request.Id);
                continue;
            }
            var ordered = choices.OrderBy(x => sources[x.RecognitionId].EffectiveDate).ThenBy(x => x.RecognitionId).ToArray();
            var index = 0;
            var remainingSource = ordered[0].AmountMinor;
            foreach (var payment in lines)
            {
                var remaining = payment.AmountMinor;
                var expected = new Dictionary<Guid, long>();
                while (remaining > 0)
                {
                    var assigned = Math.Min(remaining, remainingSource);
                    expected.Add(ordered[index].RecognitionId, assigned);
                    remaining = checked(remaining - assigned);
                    remainingSource = checked(remainingSource - assigned);
                    if (remainingSource == 0 && ++index < ordered.Length)
                        remainingSource = ordered[index].AmountMinor;
                }
                var actual = funding[payment.Id].ToArray();
                if (actual.Length != expected.Count || actual.Select(x => x.RecognitionId).Distinct().Count() != actual.Length ||
                    actual.Any(x => x.DraftId != request.Id || !expected.TryGetValue(x.RecognitionId, out var amount) ||
                        amount != x.AmountMinor))
                    Block("RefundPaymentAssignmentSet", request.CustomerId, payment.Id);
            }
        }

        foreach (var reservation in reservations)
        {
            var row = reservation.Row;
            var valid = row.AmountMinor > 0 && ValidSource(row.RecognitionId, reservation.CustomerId, reservation.RequestDate);
            if (row.OriginalId is Guid originalId)
                valid &= reservationById.TryGetValue(originalId, out var original) && original.OriginalId is null &&
                    original.DraftId == row.DraftId && original.RecognitionId == row.RecognitionId &&
                    original.PostedUtc <= row.PostedUtc && releases[originalId].Sum(x => x.AmountMinor) <= original.AmountMinor;
            if (!valid) Block("RefundReservationRelationship", reservation.CustomerId, row.Id);
        }

        foreach (var payment in payments)
        {
            var assigned = funding[payment.Id].ToArray();
            var restored = restorations[payment.Id].ToArray();
            var paymentEvents = events[payment.Id].ToDictionary(x => x.Id);
            if (assigned.Sum(x => x.AmountMinor) != payment.AmountMinor ||
                assigned.Select(x => x.RecognitionId).Distinct().Count() != assigned.Length ||
                assigned.Any(x => x.DraftId != payment.DraftId || x.AmountMinor <= 0 ||
                    !ValidSource(x.RecognitionId, payment.CustomerId, payment.RequestDate)) ||
                payment.EffectiveDate < payment.RequestDate)
                Block("RefundPaymentFundingRelationship", payment.CustomerId, payment.Id);
            foreach (var group in restored.GroupBy(x => x.RecognitionId))
            {
                var source = assigned.Where(x => x.RecognitionId == group.Key).SingleOrDefaultIfUnique();
                if (source is null || group.Sum(x => x.AmountMinor) > source.AmountMinor ||
                    group.Select(x => x.EventId).Distinct().Count() != group.Count() ||
                    group.Any(x => x.AmountMinor <= 0 || !paymentEvents.ContainsKey(x.EventId)))
                    Block("RefundRestorationRelationship", payment.CustomerId, payment.Id);
            }
            var remainingBySource = assigned.GroupBy(x => x.RecognitionId)
                .ToDictionary(x => x.Key, x => x.Sum(a => a.AmountMinor));
            var sourceOrder = remainingBySource.Keys.Where(sources.ContainsKey)
                .OrderBy(id => sources[id].EffectiveDate).ThenBy(id => sources[id].PostedUtc)
                .ThenBy(id => id.ToString(), StringComparer.OrdinalIgnoreCase);
            foreach (var row in paymentEvents.Values.OrderBy(x => x.Version))
            {
                var expected = row.Kind is "Return" or "Reverse" or "CancelFuture" or "Bounce" or "CancelCheque"
                    ? row.AmountMinor : 0;
                var expectedSet = new Dictionary<Guid, long>();
                foreach (var id in sourceOrder)
                {
                    if (expected <= 0) break;
                    var amount = Math.Min(expected, remainingBySource[id]);
                    if (amount <= 0) continue;
                    expectedSet.Add(id, amount);
                    expected = checked(expected - amount);
                    remainingBySource[id] = checked(remainingBySource[id] - amount);
                }
                var actual = restored.Where(x => x.EventId == row.Id).ToArray();
                if (expected != 0 || actual.Length != expectedSet.Count ||
                    actual.Select(x => x.RecognitionId).Distinct().Count() != actual.Length ||
                    actual.Any(x => !expectedSet.TryGetValue(x.RecognitionId, out var amount) || x.AmountMinor != amount))
                    Block("RefundRestorationEvent", payment.CustomerId, row.Id);
            }
        }
    }

    private async Task CheckAllocationCapacityAsync(DateOnly cutoff, List<ClosingCondition> conditions, CancellationToken ct)
    {
        var movements = await db.Set<CustomerLedgerEntry>().AsNoTracking()
            .Where(x => x.CompanyId == company && x.EffectiveDate <= cutoff).ToDictionaryAsync(x => x.Id, ct);
        var invoices = movements.Values.Where(x => x.Source == "Invoice").ToLookup(x => x.DocumentId);
        var invoiceDocuments = await db.Set<SalesInvoice>().Where(x => x.CompanyId == company && x.LedgerId != null)
            .Select(x => x.Id).ToListAsync(ct);
        var issued = invoiceDocuments.ToHashSet();
        var years = await db.Set<FinancialYear>().Where(x => x.CompanyId == company).ToDictionaryAsync(x => x.Id, ct);
        var allocations = await db.Set<PaymentAllocationEvent>().AsNoTracking()
            .Where(x => x.CompanyId == company && x.EffectiveDate <= cutoff).ToArrayAsync(ct);
        var byId = allocations.ToDictionary(x => x.Id);
        var releases = allocations.Where(x => x.OriginalId.HasValue).ToLookup(x => x.OriginalId!.Value);
        var operations = movements.Values.ToLookup(x => x.DocumentId);
        void Block(string code, Guid customer, Guid id) => conditions.Add(new(code, ClosingConditionKind.Blocker,
            "An allocation or its effective funding capacity is inconsistent.", customer, id));

        foreach (var item in allocations)
        {
            var invoice = invoices[item.InvoiceId].SingleOrDefaultIfUnique();
            var original = item.OriginalId is Guid originalId ? byId.GetValueOrDefault(originalId) : null;
            var valid = item.AmountMinor > 0 && years.TryGetValue(item.FinancialYearId, out var year) &&
                item.EffectiveDate >= year.Start && item.EffectiveDate <= year.End &&
                issued.Contains(item.InvoiceId) && invoice is not null && invoice.CustomerId == item.CustomerId &&
                invoice.EffectiveDate <= item.EffectiveDate && movements.TryGetValue(item.RecognitionId, out var recognition) &&
                recognition.Source is ("ReceiptPayment" or "ChequeClearance") && recognition.CustomerId == item.CustomerId &&
                recognition.EffectiveDate <= item.EffectiveDate;
            if (item.OriginalId.HasValue)
                valid &= original is not null && original.OriginalId is null && original.CustomerId == item.CustomerId &&
                    original.InvoiceId == item.InvoiceId && original.RecognitionId == item.RecognitionId &&
                    original.EffectiveDate <= item.EffectiveDate && original.PostedUtc <= item.PostedUtc;
            else
                valid &= item.Method is "Manual" or "FIFO" && releases[item.Id].Sum(x => x.AmountMinor) <= item.AmountMinor;
            var expectedSource = item.Method switch
            {
                "InvoiceCancellation" => "InvoiceReversal",
                "ReceiptReversal" => "ReceiptPaymentReversal",
                "ChequeReturn" => "ChequeReturn",
                _ => null
            };
            if (expectedSource is not null)
                valid &= item.OriginalId.HasValue && operations[item.OperationId].Count(x => x.Source == expectedSource &&
                    x.CustomerId == item.CustomerId && x.FinancialYearId == item.FinancialYearId &&
                    x.EffectiveDate == item.EffectiveDate && (expectedSource == "InvoiceReversal"
                        ? x.DocumentId == item.InvoiceId : x.OriginalId == item.RecognitionId)) == 1;
            else if (item.OriginalId.HasValue)
                valid &= item.Method == "Reversal";
            if (!valid) Block("AllocationRelationship", item.CustomerId, item.Id);
        }

        var allocationOperations = allocations.ToLookup(x => x.OperationId);
        var applications = allocations.Where(x => x.OriginalId is null).ToArray();
        var byInvoice = applications.ToLookup(x => x.InvoiceId);
        var byReceipt = applications.ToLookup(x => x.RecognitionId);
        var reservationHistory = (await (from row in db.Set<CustomerRefundReservation>()
            join draft in db.Set<CustomerRefundDraft>() on row.DraftId equals draft.Id
            where draft.CompanyId == company
            select row).ToArrayAsync(ct)).ToLookup(x => x.RecognitionId);
        var restorationHistory = (await (from row in RefundSourceAccounting.RestoredBy(db, cutoff)
            join payment in db.Set<RefundPaymentLine>() on row.PaymentId equals payment.Id
            join evt in db.Set<RefundPaymentEvent>() on row.EventId equals evt.Id
            where payment.CompanyId == company
            select new { row.RecognitionId, row.AmountMinor, evt.PostedUtc, evt.EffectiveDate }).ToArrayAsync(ct))
            .ToLookup(x => x.RecognitionId);
        var receiptCorrections = movements.Values.Where(x => x.Source == "ReceiptPaymentReversal")
            .ToLookup(x => x.OriginalId.GetValueOrDefault());
        foreach (var movement in movements.Values.Where(x => x.Source is "InvoiceReversal" or "ChequeReturn" or "ReceiptPaymentReversal"))
        {
            var cancellation = movement.Source == "InvoiceReversal";
            var partial = movement.Source == "ReceiptPaymentReversal";
            var recognitionId = movement.OriginalId.GetValueOrDefault();
            var candidates = cancellation ? byInvoice[movement.DocumentId] : byReceipt[recognitionId];
            var operationReleases = allocationOperations[movement.DocumentId]
                .Where(x => x.Method == (cancellation ? "InvoiceCancellation" : partial ? "ReceiptReversal" : "ChequeReturn"))
                .ToLookup(x => x.OriginalId);
            // A same-operation release is causally part of the movement. Unrelated tied writes have no such guarantee.
            var tiedAllocations = candidates.Any(x => x.EffectiveDate <= movement.EffectiveDate &&
                (x.PostedUtc == movement.PostedUtc && !operationReleases.Contains(x.Id) ||
                 releases[x.Id].Any(r => r.OperationId != movement.DocumentId &&
                    r.EffectiveDate <= movement.EffectiveDate && r.PostedUtc == movement.PostedUtc)));
            var tiedFunding = partial && (receiptCorrections[recognitionId].Any(x => x.Id != movement.Id &&
                x.EffectiveDate <= movement.EffectiveDate && x.PostedUtc == movement.PostedUtc) ||
                reservationHistory[recognitionId].Any(x => x.PostedUtc == movement.PostedUtc) ||
                restorationHistory[recognitionId].Any(x => x.PostedUtc == movement.PostedUtc &&
                    x.EffectiveDate <= movement.EffectiveDate));
            if (tiedAllocations)
            {
                Block("AmbiguousDependentReleaseOrder", movement.CustomerId, movement.DocumentId);
                continue;
            }
            var remaining = candidates.Where(x => x.EffectiveDate <= movement.EffectiveDate && x.PostedUtc <= movement.PostedUtc)
                .Select(x => new { Entry = x, Amount = checked(x.AmountMinor - releases[x.Id].Where(r =>
                    r.OperationId != movement.DocumentId && r.EffectiveDate <= movement.EffectiveDate &&
                    r.PostedUtc <= movement.PostedUtc).Sum(r => r.AmountMinor)) })
                .Where(x => x.Amount > 0).OrderByDescending(x => x.Entry.EffectiveDate)
                .ThenByDescending(x => x.Entry.PostedUtc).ThenBy(x => x.Entry.Id.ToString(), StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var limit = long.MaxValue;
            if (partial)
            {
                if (!movements.TryGetValue(recognitionId, out var receipt) || receipt.Source != "ReceiptPayment")
                {
                    Block("ReceiptReversalReleaseSource", movement.CustomerId, movement.DocumentId);
                    continue;
                }
                var reversed = receiptCorrections[recognitionId].Where(x => x.Id != movement.Id &&
                    x.EffectiveDate <= movement.EffectiveDate && x.PostedUtc <= movement.PostedUtc).Sum(x => x.DebitMinor);
                var reserved = checked(reservationHistory[recognitionId].Where(x => x.PostedUtc <= movement.PostedUtc)
                        .Sum(x => x.OriginalId.HasValue ? checked(-x.AmountMinor) : x.AmountMinor)
                    - restorationHistory[recognitionId].Where(x => x.PostedUtc <= movement.PostedUtc &&
                        x.EffectiveDate <= movement.EffectiveDate).Sum(x => x.AmountMinor));
                var free = checked(receipt.CreditMinor - reversed - reserved - remaining.Sum(x => x.Amount));
                if (tiedFunding)
                {
                    // Even with tied events, a no-release reversal is provable if every possible prior balance has enough free funds.
                    var tiedIncreases = reservationHistory[recognitionId].Where(x => x.OriginalId is null &&
                        x.PostedUtc == movement.PostedUtc).Sum(x => x.AmountMinor)
                        + receiptCorrections[recognitionId].Where(x => x.Id != movement.Id &&
                            x.PostedUtc == movement.PostedUtc && x.EffectiveDate <= movement.EffectiveDate).Sum(x => x.DebitMinor);
                    var tiedDecreases = reservationHistory[recognitionId].Where(x => x.OriginalId.HasValue &&
                        x.PostedUtc == movement.PostedUtc).Sum(x => x.AmountMinor)
                        + restorationHistory[recognitionId].Where(x => x.PostedUtc == movement.PostedUtc &&
                            x.EffectiveDate <= movement.EffectiveDate).Sum(x => x.AmountMinor);
                    var minimumFree = checked(free - tiedDecreases);
                    var minimumReserved = checked(reserved - reservationHistory[recognitionId].Where(x => x.OriginalId is null &&
                        x.PostedUtc == movement.PostedUtc).Sum(x => x.AmountMinor));
                    if ((tiedIncreases != 0 || tiedDecreases != 0) && (minimumFree < movement.DebitMinor || minimumReserved < 0))
                    {
                        Block("AmbiguousDependentReleaseOrder", movement.CustomerId, movement.DocumentId);
                        continue;
                    }
                }
                if (free < 0 || reserved < 0 || movement.DebitMinor > checked(receipt.CreditMinor - reversed - reserved))
                    Block("ReceiptReversalReleaseCapacity", movement.CustomerId, movement.DocumentId);
                limit = Math.Max(0, checked(movement.DebitMinor - free));
            }
            var expected = new List<(Guid Id, long Amount)>();
            foreach (var candidate in remaining)
            {
                if (limit <= 0) break;
                var amount = Math.Min(limit, candidate.Amount);
                expected.Add((candidate.Entry.Id, amount));
                if (partial) limit = checked(limit - amount);
            }
            var method = cancellation ? "InvoiceCancellation" : partial ? "ReceiptReversal" : "ChequeReturn";
            var actual = allocationOperations[movement.DocumentId]
                .Where(x => x.Method == method || expected.Count > 0)
                .OrderBy(x => x.Line).ToArray();
            if (partial && limit != 0 || actual.Length != expected.Count ||
                actual.Where((x, index) => x.Line != index + 1 || x.Method != method ||
                    x.OriginalId != expected[index].Id || x.AmountMinor != expected[index].Amount).Any())
                Block("DependentAllocationReleaseSet", movement.CustomerId, movement.DocumentId);
        }

        foreach (var group in allocations.GroupBy(x => x.InvoiceId))
        {
            var invoice = invoices[group.Key].SingleOrDefaultIfUnique();
            if (invoice is null) continue;
            var changes = group.Select(x => (x.EffectiveDate, Amount: x.OriginalId.HasValue ? checked(-x.AmountMinor) : x.AmountMinor))
                .Concat(operations[group.Key].Where(x => x.Source == "InvoiceReversal")
                    .Select(x => (x.EffectiveDate, Amount: 0L))).GroupBy(x => x.EffectiveDate).OrderBy(x => x.Key);
            var used = 0L;
            foreach (var day in changes)
            {
                used = checked(used + day.Sum(x => x.Amount));
                var cancelled = operations[group.Key].Any(x => x.Source == "InvoiceReversal" && x.EffectiveDate <= day.Key);
                if (used < 0 || used > (cancelled ? 0 : invoice.DebitMinor))
                {
                    Block("InvoiceAllocationCapacity", invoice.CustomerId, invoice.DocumentId);
                    break;
                }
            }
        }

        var funding = await (from f in RefundSourceAccounting.RecognizedBy(db, cutoff)
            join p in db.Set<RefundPaymentLine>() on f.PaymentId equals p.Id
            where p.CompanyId == company
            select f).ToArrayAsync(ct);
        var restored = await (from r in RefundSourceAccounting.FinancialRestoredBy(db, cutoff)
            join p in db.Set<RefundPaymentLine>() on r.PaymentId equals p.Id
            join e in db.Set<RefundPaymentEvent>() on r.EventId equals e.Id
            join f in RefundSourceAccounting.RecognizedBy(db, cutoff)
                on new { r.PaymentId, r.RecognitionId } equals new { f.PaymentId, f.RecognitionId }
            where p.CompanyId == company
            select new { r.RecognitionId, r.AmountMinor, EffectiveDate =
                e.EffectiveDate < f.RecognizedDate!.Value ? f.RecognizedDate.Value : e.EffectiveDate }).ToArrayAsync(ct);
        var byRecognition = allocations.ToLookup(x => x.RecognitionId);
        var consumption = funding.ToLookup(x => x.RecognitionId);
        var restoration = restored.ToLookup(x => x.RecognitionId);
        var corrections = movements.Values.Where(x => x.Source is "ReceiptPaymentReversal" or "ChequeReturn")
            .ToLookup(x => x.OriginalId);
        foreach (var id in byRecognition.Select(x => x.Key).Concat(consumption.Select(x => x.Key))
                     .Concat(restoration.Select(x => x.Key)).Concat(corrections.Select(x => x.Key.GetValueOrDefault())).Distinct())
        {
            if (!movements.TryGetValue(id, out var receipt) || receipt.Source is not ("ReceiptPayment" or "ChequeClearance"))
            {
                Block("AllocationFundingSource", movements.GetValueOrDefault(id)?.CustomerId ??
                    byRecognition[id].FirstOrDefault()?.CustomerId ?? Guid.Empty, id);
                continue;
            }
            var changes = byRecognition[id].Select(x => (x.EffectiveDate, Amount: x.OriginalId.HasValue ? checked(-x.AmountMinor) : x.AmountMinor))
                .Concat(consumption[id].Select(x => (x.RecognizedDate!.Value, Amount: x.AmountMinor)))
                .Concat(restoration[id].Select(x => (x.EffectiveDate, Amount: checked(-x.AmountMinor))))
                .Concat(corrections[id].Select(x => (x.EffectiveDate, Amount: x.DebitMinor)))
                .GroupBy(x => x.Item1).OrderBy(x => x.Key);
            var used = 0L;
            foreach (var day in changes)
            {
                used = checked(used + day.Sum(x => x.Amount));
                if (day.Key < receipt.EffectiveDate || used < 0 || used > receipt.CreditMinor)
                {
                    Block("ReceiptFundingCapacity", receipt.CustomerId, receipt.Id);
                    break;
                }
            }
        }
    }
}

file static class ClosingSourceSequence
{
    internal static T? SingleOrDefaultIfUnique<T>(this IEnumerable<T> rows) where T : class
    {
        using var iterator = rows.GetEnumerator();
        if (!iterator.MoveNext()) return null;
        var value = iterator.Current;
        return iterator.MoveNext() ? null : value;
    }
}
