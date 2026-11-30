using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;
using static GTS.Billing.Application.RefundRequestStatus;

namespace GTS.Billing.Infrastructure;

internal sealed class FinancialYearReadinessStore(BillingDbContext db, Guid company, Guid actor)
{
    internal async Task<NumberingResult> ReadAsync(ClosingReadinessRequest request, CancellationToken ct,
        DateTimeOffset? observation = null)
    {
        var now = observation ?? DateTimeOffset.Now;
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        var year = await db.Set<FinancialYear>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == company && x.Id == request.YearId, ct);
        if (year is null) return new(CompanyOutcome.NotFound, company);

        var conditions = new List<ClosingCondition>();
        if (today <= year.End)
            conditions.Add(new("YearNotEnded", ClosingConditionKind.Blocker, "The business date must be after year end."));
        if (year.Status != "Open")
            conditions.Add(new("YearClosed", ClosingConditionKind.Blocker, "The selected year is already closed."));
        if (await db.Set<FinancialYear>().AnyAsync(x => x.CompanyId == company && x.End < year.Start && x.Status == "Open", ct))
            conditions.Add(new("EarlierYearOpen", ClosingConditionKind.Blocker, "Close earlier open financial years first."));

        List<ClosingPreviewPosition> positions = [];
        long knownInvoices = 0;
        ClosingTotals? totals = null;
        long? currentRefundable = null, currentEncumbrance = null;
        var cutoff = year.End < today ? year.End : today;
        try
        {
            var (data, error) = await new CustomerOutstandingStore(db, company, actor)
                .ProjectAsync(new(cutoff), today, ct);
            if (data is null)
                return new(error!.Outcome, company, error.Message);

            await CheckCancellationsAsync(cutoff, conditions, ct);
            await CheckOpeningsAsync(cutoff, conditions, ct);
            await CheckRefundReservationsAsync(year.Id, today, conditions, ct);
            await CheckWorkflowCommitmentsAsync(year.Id, conditions, ct);
            await new ClosingSourceIntegrity(db, company).CheckAsync(cutoff, today, conditions, ct);
            var incoming = await new CustomerLedgerDashboardStore(db, company, actor)
                .IncomingAsync(cutoff, null, ct, DateOnly.MinValue);
            if (incoming.UnresolvedMovements > 0)
                conditions.Add(new("IncomingSourceIntegrity", ClosingConditionKind.Blocker,
                    "Receipt or incoming cheque events do not reconcile with their ledger counterparts."));
            var salesDrafts = await db.Set<SalesInvoice>().Where(x => x.CompanyId == company &&
                x.FinancialYearId == year.Id && x.LedgerId == null).Select(x => new { x.Id, x.CustomerId }).ToArrayAsync(ct);
            foreach (var draft in salesDrafts)
                conditions.Add(new("SalesDrafts", ClosingConditionKind.Warning,
                    "Unissued sales invoices would remain saved and could no longer be finalized into this year.", draft.CustomerId, draft.Id));
            var receiptDrafts = await db.Set<CustomerReceiptDraft>().Where(x => x.CompanyId == company &&
                x.FinancialYearId == year.Id && !db.Set<CustomerReceipt>().Any(r => r.CompanyId == company &&
                    r.DraftId == x.Id)).Select(x => new { x.Id, x.CustomerId }).ToArrayAsync(ct);
            foreach (var draft in receiptDrafts)
                conditions.Add(new("ReceiptDrafts", ClosingConditionKind.Warning,
                    "Unposted receipt drafts would remain saved and could no longer be posted into this year.", draft.CustomerId, draft.Id));
            var integrityBlockers = conditions.Where(x => x.Kind == ClosingConditionKind.Blocker &&
                x.Code is not ("YearNotEnded" or "YearClosed" or "EarlierYearOpen" or "UnpaidRefundReservations" or
                    "UnpaidRefundRequest" or "OpenAdjustmentDecision" or "OpenAdjustmentReversalDecision")).ToArray();
            var companyIntegrityBlocked = integrityBlockers.Any(x => !x.CustomerId.HasValue || x.CustomerId == Guid.Empty);
            var affected = integrityBlockers.Where(x => x.CustomerId.HasValue).Select(x => x.CustomerId!.Value).ToHashSet();
            var invalidInvoices = conditions.Where(x => x.Code is "InvoiceCancellationIntegrity" or "IssuedInvoiceSnapshotIntegrity")
                .Select(x => x.SourceId!.Value).ToHashSet();
            var reliable = data.Invoices.Where(x => !invalidInvoices.Contains(x.Id)).ToLookup(x => x.CustomerId);
            foreach (var row in data.Customers)
            {
                foreach (var issue in row.Issues)
                    conditions.Add(new("Projection." + issue, ClosingConditionKind.Blocker, issue.ToString(), row.Id));
                positions.Add(new(row.Id, row.Code, row.Name,
                    reliable[row.Id].Sum(x => x.OutstandingMinor.GetValueOrDefault()),
                    affected.Contains(row.Id) ? null : row.InvoiceMinor,
                    companyIntegrityBlocked || affected.Contains(row.Id) || row.Issues.Count > 0
                        ? null : row.Measures.AuthoritativeBalance, row.Measures.NetOpening, row.Measures.NetAdjustment,
                    row.Measures.HistoricalAdvance, row.Measures.BridgeDifference));
            }
            knownInvoices = positions.Sum(x => x.KnownInvoiceMinor);
            if (!companyIntegrityBlocked && affected.Count == 0 &&
                positions.All(p => p.AuthoritativeBalanceMinor.HasValue && p.CompleteInvoiceMinor.HasValue &&
                p.ReceiptAdvanceMinor.HasValue && p.ReconciliationDifferenceMinor.HasValue))
                totals = new(positions.Sum(p => p.AuthoritativeBalanceMinor!.Value),
                    positions.Sum(p => Math.Max(0, p.AuthoritativeBalanceMinor!.Value)),
                    positions.Sum(p => p.AuthoritativeBalanceMinor!.Value < 0 ? checked(-p.AuthoritativeBalanceMinor.Value) : 0),
                    positions.Sum(p => p.CompleteInvoiceMinor!.Value), positions.Sum(p => p.OpeningMinor),
                    positions.Sum(p => p.AdjustmentMinor), positions.Sum(p => p.ReceiptAdvanceMinor!.Value),
                    positions.Sum(p => p.ReconciliationDifferenceMinor!.Value));
            if (!companyIntegrityBlocked && affected.Count == 0 && data.Customers.All(x => x.Issues.Count == 0))
            {
                currentRefundable = data.Measures.CurrentRefundableAdvance;
                currentEncumbrance = data.Measures.CurrentRefundEncumbrance;
            }
            if (knownInvoices > 0 || totals?.ReceiptAdvance > 0)
                conditions.Add(new("LedgerContinuity", ClosingConditionKind.CarryForward,
                    "Valid unpaid invoices and receipt advances carry forward through the existing ledger."));
            var pending = await new CustomerChequeStore(db, company, actor).PendingTotalsAsync(today, null, ct);
            if (pending.InstrumentCount > 0)
                conditions.Add(new("PendingIncomingCheques", ClosingConditionKind.CarryForward,
                    $"{pending.InstrumentCount} pending incoming cheques may be handled in an eligible later financial year."));
        }
        catch (OverflowException)
        {
            positions.Clear();
            knownInvoices = 0;
            totals = null;
            currentRefundable = currentEncumbrance = null;
            conditions.Add(new("FinancialOverflow", ClosingConditionKind.Blocker, "A closing amount exceeded the supported paise range."));
        }

        var orderedConditions = conditions.OrderBy(x => x.Code, StringComparer.Ordinal).ThenBy(x => x.CustomerId)
            .ThenBy(x => x.SourceId).ThenBy(x => x.Reference, StringComparer.Ordinal).ToArray();
        var orderedPositions = positions.OrderBy(x => x.CustomerId).ToArray();
        var warnings = orderedConditions.Where(x => x.Kind == ClosingConditionKind.Warning)
            .Select(x => new ClosingWarningIdentity(x.Code, x.CustomerId, x.SourceId)).ToArray();
        var evidence = await EvidenceAsync(new { company, year.Id, year.Version, year.End, cutoff, today,
            Positions = orderedPositions, Conditions = orderedConditions, totals, currentRefundable, currentEncumbrance }, ct);
        return new(CompanyOutcome.Success, company, Readiness: new(company, year.Id, year.Code, year.Version,
            year.Start, year.End, cutoff, year.Status == "Open", today, now.UtcDateTime, orderedConditions,
            orderedPositions, knownInvoices, evidence, warnings, totals, currentRefundable, currentEncumbrance, year.IsCurrent));
    }

    private async Task<string> EvidenceAsync(object readiness, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Append(string value) => hash.AppendData(Encoding.UTF8.GetBytes(value + "\n"));
        async Task Add<T>(IQueryable<T> query) where T : class
        {
            Append(typeof(T).FullName!);
            var rows = await query.AsNoTracking().ToArrayAsync(ct);
            foreach (var json in rows.Select(x => JsonSerializer.Serialize(x)).Order(StringComparer.Ordinal))
                Append(json);
        }
        Append("financial-year-readiness-v1");
        Append(JsonSerializer.Serialize(readiness));
        await Add(db.Set<FinancialYear>().Where(x => x.CompanyId == company));
        await Add(db.Set<CustomerLedgerEntry>().Where(x => x.CompanyId == company));
        var invoices = db.Set<SalesInvoice>().Where(x => x.CompanyId == company);
        await Add(invoices);
        await Add(db.Set<DocumentNumberLedger>().Where(x => x.CompanyId == company &&
            invoices.Any(i => i.LedgerId == x.Id)));
        await Add(db.Set<InvoiceSnapshot>().Where(x => x.CompanyId == company));
        await Add(db.Set<PaymentAllocationEvent>().Where(x => x.CompanyId == company));
        await Add(db.Set<CustomerReceiptDraft>().Where(x => x.CompanyId == company));
        await Add(db.Set<CustomerReceipt>().Where(x => x.CompanyId == company));
        await Add(db.Set<CustomerReceiptPayment>().Where(x => x.CompanyId == company));
        await Add(db.Set<ChequeEvent>().Where(x => x.CompanyId == company));
        await Add(db.Set<ReceiptPaymentReversal>().Where(x => x.CompanyId == company));
        var refunds = db.Set<CustomerRefundDraft>().Where(x => x.CompanyId == company);
        var payments = db.Set<RefundPaymentLine>().Where(x => x.CompanyId == company);
        await Add(refunds);
        await Add(db.Set<CustomerRefundDecision>().Where(x => refunds.Any(d => d.Id == x.DraftId)));
        await Add(db.Set<CustomerRefundFunding>().Where(x => refunds.Any(d => d.Id == x.DraftId)));
        await Add(db.Set<CustomerRefundReservation>().Where(x => refunds.Any(d => d.Id == x.DraftId)));
        await Add(db.Set<CustomerPostedRefund>().Where(x => x.CompanyId == company));
        await Add(payments);
        await Add(db.Set<RefundPaymentFunding>().Where(x => payments.Any(p => p.Id == x.PaymentId)));
        await Add(db.Set<RefundPaymentEvent>().Where(x => payments.Any(p => p.Id == x.PaymentId)));
        await Add(db.Set<RefundFundingRestoration>().Where(x => payments.Any(p => p.Id == x.PaymentId)));
        var adjustments = db.Set<CustomerAdjustment>().Where(x => x.CompanyId == company);
        var reversals = db.Set<AdjustmentReversalDraft>().Where(x => x.CompanyId == company);
        await Add(adjustments);
        await Add(reversals);
        await Add(db.Set<CustomerPostedAdjustment>().Where(x => x.CompanyId == company));
        await Add(db.Set<PostedAdjustmentReversal>().Where(x => x.CompanyId == company));
        await Add(db.Set<CustomerAdjustmentDecision>().Where(x => adjustments.Any(d => d.Id == x.DraftId)));
        await Add(db.Set<AdjustmentReversalDecision>().Where(x => reversals.Any(d => d.Id == x.DraftId)));
        await Add(db.Set<AuditEvent>().Where(x => x.CompanyId == company &&
            (x.Action == "SalesInvoiceCancelled" || x.Action == "CustomerLedgerOpening" || x.Action == "CustomerLedgerOpeningReversal")));
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private async Task CheckRefundReservationsAsync(Guid yearId, DateOnly today, List<ClosingCondition> conditions, CancellationToken ct)
    {
        var reservedRefunds=await (from refund in db.Set<CustomerRefundDraft>()
            join reservation in db.Set<CustomerRefundReservation>() on refund.Id equals reservation.DraftId
            where refund.CompanyId==company && refund.FinancialYearId==yearId
            group reservation by new {reservation.DraftId,reservation.RecognitionId} into events
            where events.Sum(x=>x.OriginalId==null?x.AmountMinor:-x.AmountMinor)>
                RefundSourceAccounting.RecognizedBy(db,today)
                    .Where(x=>x.DraftId==events.Key.DraftId && x.RecognitionId==events.Key.RecognitionId).Sum(x=>x.AmountMinor)
                +(from restoration in RefundSourceAccounting.RestoredBy(db,today)
                  join position in db.Set<RefundFundingPosition>() on new {restoration.PaymentId,restoration.RecognitionId}
                    equals new {position.PaymentId,position.RecognitionId}
                  where position.DraftId==events.Key.DraftId && position.RecognitionId==events.Key.RecognitionId &&
                      (position.RecognizedDate==null || position.RecognizedDate>today)
                  select restoration.AmountMinor).Sum()
            select events.Key).AnyAsync(ct);
        if (reservedRefunds)
            conditions.Add(new("UnpaidRefundReservations", ClosingConditionKind.Blocker,
                "Resolve unpaid refund reservations, including any outstanding cheque funding, before closing this year."));
    }

    private async Task CheckWorkflowCommitmentsAsync(Guid yearId, List<ClosingCondition> conditions, CancellationToken ct)
    {
        var refunds = await db.Set<CustomerRefundDraft>().Where(d => d.CompanyId == company &&
            d.FinancialYearId == yearId && d.State == "Reserved" && !db.Set<CustomerPostedRefund>()
                .Any(p => p.CompanyId == company && p.DraftId == d.Id))
            .Select(d => new { d.Id, d.CustomerId }).ToArrayAsync(ct);
        foreach (var row in refunds)
            conditions.Add(new("UnpaidRefundRequest", ClosingConditionKind.Blocker,
                "A submitted refund request still requires a decision or payment.", row.CustomerId, row.Id));

        var adjustments = await db.Set<CustomerAdjustment>().Where(d => d.CompanyId == company &&
            d.FinancialYearId == yearId && !db.Set<CustomerPostedAdjustment>()
                .Any(p => p.CompanyId == company && p.DraftId == d.Id))
            .Select(d => new { d.Id, d.CustomerId, State = db.Set<CustomerAdjustmentDecision>()
                .Where(e => e.DraftId == d.Id).OrderByDescending(e => e.Version).Select(e => e.State).FirstOrDefault() })
            .ToArrayAsync(ct);
        foreach (var row in adjustments.Where(x => x.State is Pending or Authorized or Approved))
            conditions.Add(new("OpenAdjustmentDecision", ClosingConditionKind.Blocker,
                "An adjustment still requires a decision or posting.", row.CustomerId, row.Id));

        var reversals = await db.Set<AdjustmentReversalDraft>().Where(d => d.CompanyId == company &&
            d.FinancialYearId == yearId && !db.Set<PostedAdjustmentReversal>()
                .Any(p => p.CompanyId == company && p.DraftId == d.Id))
            .Select(d => new { d.Id, d.CustomerId, State = db.Set<AdjustmentReversalDecision>()
                .Where(e => e.DraftId == d.Id).OrderByDescending(e => e.Version).Select(e => e.State).FirstOrDefault() })
            .ToArrayAsync(ct);
        foreach (var row in reversals.Where(x => x.State is Pending or Authorized or Approved))
            conditions.Add(new("OpenAdjustmentReversalDecision", ClosingConditionKind.Blocker,
                "An adjustment reversal has an outstanding decision or posting commitment.", row.CustomerId, row.Id));
    }

    private async Task CheckOpeningsAsync(DateOnly cutoff, List<ClosingCondition> conditions, CancellationToken ct)
    {
        var entries = await db.Set<CustomerLedgerEntry>().AsNoTracking()
            .Where(x => x.CompanyId == company && x.EffectiveDate <= cutoff).ToArrayAsync(ct);
        var years = await db.Set<FinancialYear>().AsNoTracking().Where(x => x.CompanyId == company)
            .ToDictionaryAsync(x => x.Id, ct);
        var customerIds = await db.Set<Customer>().Where(x => x.CompanyId == company).Select(x => x.Id).ToListAsync(ct);
        var customers = customerIds.ToHashSet();
        var history = (await db.Set<AuditEvent>().AsNoTracking()
            .Where(x => x.CompanyId == company && x.RecordType == "CustomerLedgerEntry" &&
                (x.Action == "CustomerLedgerOpening" || x.Action == "CustomerLedgerOpeningReversal"))
            .ToArrayAsync(ct)).ToLookup(x => x.RecordId, StringComparer.OrdinalIgnoreCase);
        foreach (var group in entries.GroupBy(x => x.CustomerId))
        {
            var openings = group.Where(x => x.Source == "Opening").ToDictionary(x => x.Id);
            var reversals = group.Where(x => x.Source == "OpeningReversal").ToLookup(x => x.OriginalId);
            bool Provenance(CustomerLedgerEntry entry) => history[entry.Id.ToString()].Count(a =>
                a.ActorKind == "User" && a.ActorUserId == entry.ActorId && a.Action == "CustomerLedger" + entry.Source) == 1;
            bool ValidOpening(CustomerLedgerEntry entry) => customers.Contains(entry.CustomerId) &&
                years.TryGetValue(entry.FinancialYearId, out var year) && year.Start != DateOnly.MinValue &&
                entry.EffectiveDate == year.Start && entry.CutoffDate == year.Start.AddDays(-1) &&
                entry.OriginalId is null && entry.DocumentId != Guid.Empty && entry.Reference == $"OB-{entry.DocumentId:N}" &&
                entry.DebitMinor >= 0 && entry.CreditMinor >= 0 && (entry.DebitMinor > 0) != (entry.CreditMinor > 0) &&
                entry.Basis is ("Previous books" or "Customer confirmation" or "Reconciliation statement") &&
                Provenance(entry) && !group.Any(prior => prior.EffectiveDate < entry.EffectiveDate &&
                    prior.Source is not ("Opening" or "OpeningReversal"));
            bool ValidReversal(CustomerLedgerEntry entry) => entry.OriginalId is Guid id &&
                openings.TryGetValue(id, out var original) && reversals[id].Count() == 1 &&
                entry.DocumentId == original.DocumentId && entry.FinancialYearId == original.FinancialYearId &&
                entry.EffectiveDate == original.EffectiveDate && entry.PostedUtc >= original.PostedUtc &&
                entry.Reference == original.Reference && entry.CutoffDate is null &&
                entry.DebitMinor == original.CreditMinor && entry.CreditMinor == original.DebitMinor &&
                !string.IsNullOrWhiteSpace(entry.Notes) && Provenance(entry);
            if (openings.Values.Any(x => !ValidOpening(x)) ||
                reversals.SelectMany(x => x).Any(x => !ValidReversal(x)) ||
                openings.Values.Count(x => !reversals.Contains(x.Id)) > 1)
                conditions.Add(new("OpeningBasisIntegrity", ClosingConditionKind.Blocker,
                    "The authorized opening basis or its reversal history is inconsistent.", group.Key));
        }
    }

    private async Task CheckCancellationsAsync(DateOnly cutoff, List<ClosingCondition> conditions, CancellationToken ct)
    {
        var issued = await (from invoice in db.Set<SalesInvoice>().AsNoTracking()
            join number in db.Set<DocumentNumberLedger>() on invoice.LedgerId equals (Guid?)number.Id
            where invoice.CompanyId == company && number.CompanyId == company && invoice.Date <= cutoff
            join year in db.Set<FinancialYear>() on number.FinancialYearId equals year.Id
            where year.CompanyId == company
            select new { Invoice = invoice, Number = number, Year = year,
                Snapshot = db.Set<InvoiceSnapshot>().Where(s => s.CompanyId == company && s.LedgerId == number.Id)
                    .Select(s => s.SnapshotJson).SingleOrDefault() }).ToArrayAsync(ct);
        var movements = (await db.Set<CustomerLedgerEntry>().AsNoTracking()
            .Where(x => x.Source == "Invoice" || x.Source == "InvoiceReversal").Where(x => x.CompanyId == company)
            .ToArrayAsync(ct)).ToLookup(x => x.DocumentId);
        var audit = (await db.Set<AuditEvent>().AsNoTracking().Where(x => x.CompanyId == company &&
            x.RecordType == "SalesInvoice" && x.Action == "SalesInvoiceCancelled").ToArrayAsync(ct))
            .ToLookup(x => x.RecordId, StringComparer.OrdinalIgnoreCase);
        var releases = (await db.Set<PaymentAllocationEvent>().AsNoTracking()
            .Where(x => x.CompanyId == company && x.Method == "InvoiceCancellation").ToArrayAsync(ct))
            .ToLookup(x => x.InvoiceId);

        foreach (var row in issued)
        {
            var invoice = row.Invoice;
            var entries = movements[invoice.Id];
            var reversals = entries.Where(x => x.Source == "InvoiceReversal").ToArray();
            var evidence = audit[invoice.Id.ToString()].ToArray();
            var released = releases[invoice.Id].ToArray();
            var snapshot = ReadSnapshot(row.Snapshot);
            if (snapshot is null || snapshot.Draft is null || snapshot.Amounts is null ||
                snapshot.Draft.CustomerId != invoice.CustomerId || snapshot.Draft.YearId != invoice.FinancialYearId ||
                snapshot.Draft.Date != invoice.Date || snapshot.Number != row.Number.CompleteNumber ||
                invoice.Number != snapshot.Number || invoice.Total != snapshot.Amounts.Total ||
                invoice.FinancialYearId != row.Year.Id || invoice.Date < row.Year.Start || invoice.Date > row.Year.End)
                conditions.Add(new("IssuedInvoiceSnapshotIntegrity", ClosingConditionKind.Blocker,
                    "The issued invoice and immutable snapshot do not reconcile.", invoice.CustomerId, invoice.Id, invoice.Number));
            if (row.Number.Status != "Cancelled" && reversals.Length == 0 && evidence.Length == 0 && released.Length == 0)
                continue;

            var originals = entries.Where(x => x.Source == "Invoice").ToArray();
            var original = originals.FirstOrDefault();
            var reversal = reversals.FirstOrDefault();
            var valid = row.Number.Status == "Cancelled" && originals.Length == 1 && reversals.Length == 1 &&
                original is not null && reversal is not null && snapshot?.Draft is not null && snapshot.Amounts is not null &&
                invoice.CustomerId == original.CustomerId && original.CustomerId == reversal.CustomerId &&
                invoice.FinancialYearId == row.Year.Id && original.FinancialYearId == row.Year.Id &&
                reversal.FinancialYearId == row.Year.Id && reversal.OriginalId == original.Id &&
                original.OriginalId is null && original.EffectiveDate == invoice.Date &&
                reversal.EffectiveDate >= invoice.Date && reversal.EffectiveDate >= row.Year.Start &&
                reversal.EffectiveDate <= row.Year.End && reversal.PostedUtc >= original.PostedUtc &&
                original.DebitMinor > 0 && original.CreditMinor == 0 && reversal.DebitMinor == 0 &&
                reversal.CreditMinor == original.DebitMinor && snapshot.Amounts.Total * 100m == original.DebitMinor &&
                invoice.Total == snapshot.Amounts.Total && snapshot.Draft.Date == invoice.Date &&
                snapshot.Draft.YearId == row.Year.Id && snapshot.Draft.CustomerId == invoice.CustomerId &&
                snapshot.Number == row.Number.CompleteNumber && invoice.Number == snapshot.Number &&
                original.Reference == snapshot.Number && reversal.Reference == snapshot.Number &&
                evidence.Length == 1 && evidence[0].ActorUserId == reversal.ActorId &&
                ReadReason(evidence[0].ChangesJson) == reversal.Notes &&
                released.All(x => x.OperationId == invoice.Id && x.CustomerId == reversal.CustomerId &&
                    x.FinancialYearId == row.Year.Id && x.EffectiveDate == reversal.EffectiveDate &&
                    x.OriginalId.HasValue && x.Reason == reversal.Notes);
            if (!valid)
                conditions.Add(new("InvoiceCancellationIntegrity", ClosingConditionKind.Blocker,
                    "The cancellation could affect this cutoff and its source links are incomplete or inconsistent.",
                    invoice.CustomerId, invoice.Id, invoice.Number));
        }
    }

    private static SalesInvoiceSnapshot? ReadSnapshot(string? json)
    {
        if (json is null) return null;
        try { return JsonSerializer.Deserialize<SalesInvoiceSnapshot>(json); }
        catch (JsonException) { return null; }
    }

    private static string? ReadReason(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("Reason", out var reason) && reason.ValueKind == JsonValueKind.String
                ? reason.GetString() : null;
        }
        catch (JsonException) { return null; }
    }
}
