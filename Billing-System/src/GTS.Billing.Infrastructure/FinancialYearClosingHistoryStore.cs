using System.Text.Json;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

internal sealed class FinancialYearClosingHistoryStore(BillingDbContext db, Guid company)
{
    internal async Task<NumberingResult> ReadAsync(NumberingRequest request, CancellationToken ct)
    {
        var positions = request.Action == NumberingAction.ClosingPositions;
        var yearId = positions ? request.Positions?.YearId : request.History?.YearId;
        var offset = positions ? request.Positions?.Offset : request.History?.Offset;
        var limit = positions ? request.Positions?.Limit : request.History?.Limit;
        if (yearId is not Guid id || id == Guid.Empty || offset is not (>= 0 and <= 1_000_000) ||
            limit is not (>= 1 and <= 200) || request.Id.HasValue && request.Id != id)
            return NumberingStore.Invalid("Select a financial year and a valid history page.");

        var year = await db.Set<FinancialYear>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == company && x.Id == id, ct);
        if (year is null) return new(CompanyOutcome.NotFound, company);
        var operations = db.Set<FinancialYearLifecycleOperation>().AsNoTracking()
            .Where(x => x.CompanyId == company && x.FinancialYearId == id);
        var active = year.Status == "Closed" ? await operations.Where(x => x.Kind == "Close" &&
            !operations.Any(r => r.OriginalCloseId == x.Id)).Select(x => new { x.Id, x.CloseRevision }).SingleOrDefaultAsync(ct) : null;
        if (positions)
        {
            var operationId = request.Positions!.OperationId;
            var close = await operations.SingleOrDefaultAsync(x => x.Id == operationId && x.Kind == "Close", ct);
            if (close is null) return new(CompanyOutcome.NotFound, company);
            var rows = await db.Set<FinancialYearClosingPosition>().AsNoTracking()
                .Where(x => x.CompanyId == company && x.FinancialYearId == id && x.OperationId == operationId)
                .OrderBy(x => x.CustomerId).Skip(offset.Value).Take(limit.Value).Select(x => new ClosingPositionRow(
                    x.CustomerId, x.LedgerBalanceMinor, x.InvoiceOutstandingMinor, x.OpeningMinor,
                    x.AdjustmentMinor, x.ReceiptAdvanceMinor, x.ReconciliationDifferenceMinor)).ToArrayAsync(ct);
            return new(CompanyOutcome.Success, company, Positions: new(id, operationId, close.CloseRevision!.Value,
                close.Cutoff, active?.Id == operationId, close.PositionCount, Totals(close), rows));
        }

        var count = await operations.CountAsync(ct);
        var page = await operations.OrderByDescending(x => x.PostedUtc).ThenByDescending(x => x.Id)
            .Skip(offset.Value).Take(limit.Value).ToArrayAsync(ct);
        var actorIds = page.Select(x => x.ActorId).Distinct().ToArray();
        var actors = await db.Set<User>().Where(x => actorIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Username }).ToDictionaryAsync(x => x.Id, x => x.Username, ct);
        var entries = page.Select(x => new ClosingHistoryEntry(x.Id, x.Kind, x.CloseRevision, x.OriginalCloseId,
            x.ActorId, x.PostedUtc, x.Cutoff, x.BusinessDate, active?.Id == x.Id, x.Kind == "Close" ? Totals(x) : null,
            x.AcknowledgmentEvidence is null ? [] :
                JsonSerializer.Deserialize<ClosingWarningIdentity[]>(x.AcknowledgmentEvidence) ??
                    throw new InvalidOperationException("Closing acknowledgment history is incomplete."), x.ReopenReason,
            actors.GetValueOrDefault(x.ActorId))).ToArray();
        var hasFormalClose = await operations.AnyAsync(x => x.Kind == "Close", ct);
        return new(CompanyOutcome.Success, company, History: new(id, year.Status,
            year.Status == "Closed" && !hasFormalClose, year.Status == "Open" && (hasFormalClose || year.ReopenedUtc.HasValue),
            active?.Id, count, entries, active?.CloseRevision));
    }

    private static ClosingTotals Totals(FinancialYearLifecycleOperation close) => new(
        close.LedgerBalanceMinor!.Value, close.DebitBalanceMinor!.Value, close.CreditBalanceMinor!.Value,
        close.InvoiceOutstandingMinor!.Value, close.OpeningMinor!.Value, close.AdjustmentMinor!.Value,
        close.ReceiptAdvanceMinor!.Value, close.ReconciliationDifferenceMinor!.Value);
}
