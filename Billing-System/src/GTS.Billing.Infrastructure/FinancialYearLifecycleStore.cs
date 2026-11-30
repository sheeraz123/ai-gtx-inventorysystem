using System.Text.Json;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

internal sealed class FinancialYearLifecycleStore(BillingDbContext db, Guid company, Guid actor)
{
    internal async Task<NumberingResult> ExecuteAsync(NumberingRequest request, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Financial year lifecycle operations require a write transaction.");
        var close = request.Action == NumberingAction.Close;
        var command = request.FormalClose;
        var reopen = request.FormalReopen;
        if (close ? command is null || reopen is not null : reopen is null || command is not null)
            return Invalid("Use the formal Customer Ledger closing or reopening workflow.");

        var operationId = close ? command!.OperationId : reopen!.OperationId;
        var yearId = close ? command!.YearId : reopen!.YearId;
        var version = close ? command!.ExpectedVersion : reopen!.ExpectedVersion;
        var reason = reopen?.Reason?.Trim();
        var evidence = command?.ReadinessEvidence;
        var warnings = OrderWarnings(command?.AcknowledgedWarnings ?? []);
        if (operationId == Guid.Empty || yearId == Guid.Empty || version < 0 ||
            request.Id.HasValue && request.Id != yearId || warnings.Distinct().Count() != warnings.Length ||
            (close ? evidence is null || evidence.Length != 64 : string.IsNullOrEmpty(reason) ||
                reason.Length > 500 || reason.Any(char.IsControl)))
            return Invalid("Provide a valid operation, readiness evidence or reopening reason.");

        var kind = close ? "Close" : "Reopen";
        var acknowledgment = close ? JsonSerializer.Serialize(warnings) : null;
        var operations = db.Set<FinancialYearLifecycleOperation>();
        var existing = await operations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == operationId, ct);
        if (existing is not null)
        {
            if (existing.CompanyId != company || existing.FinancialYearId != yearId || existing.ActorId != actor ||
                existing.Kind != kind || existing.ExpectedYearVersion != version || existing.ReadinessEvidence != evidence ||
                existing.AcknowledgmentEvidence != acknowledgment || existing.ReopenReason != reason)
                return Conflict("The operation identifier is already bound to a different request.");
            var replay = JsonSerializer.Deserialize<FinancialYearLifecycleResult>(existing.ResultJson)
                ?? throw new InvalidOperationException("The persisted financial year operation result is missing.");
            return new(CompanyOutcome.Success, company, Lifecycle: replay);
        }

        var years = db.Set<FinancialYear>().Where(x => x.CompanyId == company);
        var year = await years.SingleOrDefaultAsync(x => x.Id == yearId, ct);
        if (year is null) return new(CompanyOutcome.NotFound, company);
        if (year.Version != version) return Conflict("The financial year changed. Review it again.");
        var now = DateTimeOffset.Now;
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        var history = operations.Where(x => x.CompanyId == company && x.FinancialYearId == yearId);
        var activeClose = await history.Where(x => x.Kind == "Close" &&
            !history.Any(r => r.OriginalCloseId == x.Id)).SingleOrDefaultAsync(ct);
        var operation = new FinancialYearLifecycleOperation
        {
            Id = operationId, CompanyId = company, FinancialYearId = yearId, Kind = kind, ActorId = actor,
            ExpectedYearVersion = version, PostedUtc = now.UtcDateTime, Cutoff = year.End, BusinessDate = today,
            ReadinessEvidence = evidence, AcknowledgmentEvidence = acknowledgment, ReopenReason = reason
        };

        if (close)
        {
            if (year.Status != "Open" || activeClose is not null || today <= year.End)
                return Invalid("Only an open year that has ended can be formally closed.");
            var check = await new FinancialYearReadinessStore(db, company, actor).ReadAsync(new(yearId), ct, now);
            if (check.Outcome != CompanyOutcome.Success || check.Readiness is not { } readiness)
                return check;
            if (readiness.Conditions.Any(x => x.Kind == ClosingConditionKind.Blocker))
                return new(CompanyOutcome.InvalidInput, company, "Resolve closing readiness blockers.", Readiness: readiness);
            if (readiness.Evidence != evidence || !warnings.SequenceEqual(OrderWarnings(readiness.Warnings)))
                return new(CompanyOutcome.Conflict, company, "Review current readiness and explicitly acknowledge every warning.",
                    Readiness: readiness);
            operation.CloseRevision = checked(1 + (await history.MaxAsync(x => x.CloseRevision, ct) ?? 0));
            var positions = readiness.KnownPositions.Select(p => new FinancialYearClosingPosition
            {
                CompanyId = company, FinancialYearId = yearId, OperationId = operationId, CustomerId = p.CustomerId,
                LedgerBalanceMinor = Required(p.AuthoritativeBalanceMinor),
                InvoiceOutstandingMinor = Required(p.CompleteInvoiceMinor),
                OpeningMinor = p.OpeningMinor, AdjustmentMinor = p.AdjustmentMinor,
                ReceiptAdvanceMinor = Required(p.ReceiptAdvanceMinor),
                ReconciliationDifferenceMinor = Required(p.ReconciliationDifferenceMinor)
            }).ToArray();
            operation.PositionCount = positions.Length;
            operation.LedgerBalanceMinor = positions.Sum(x => x.LedgerBalanceMinor);
            operation.DebitBalanceMinor = positions.Sum(x => Math.Max(0, x.LedgerBalanceMinor));
            operation.CreditBalanceMinor = positions.Sum(x => x.LedgerBalanceMinor < 0 ? checked(-x.LedgerBalanceMinor) : 0);
            operation.InvoiceOutstandingMinor = positions.Sum(x => x.InvoiceOutstandingMinor);
            operation.OpeningMinor = positions.Sum(x => x.OpeningMinor);
            operation.AdjustmentMinor = positions.Sum(x => x.AdjustmentMinor);
            operation.ReceiptAdvanceMinor = positions.Sum(x => x.ReceiptAdvanceMinor);
            operation.ReconciliationDifferenceMinor = positions.Sum(x => x.ReconciliationDifferenceMinor);
            // Save before tracking the principal so EF does not reorder finalization ahead of the positions.
            db.AddRange(positions);
            await db.SaveChangesAsync(ct);
            year.Status = "Closed";
            year.ClosedUtc = operation.PostedUtc;
            year.ClosedBy = actor;
        }
        else
        {
            if (year.Status != "Closed") return Invalid("Only a closed financial year can be reopened.");
            if (await years.AnyAsync(x => x.Start > year.End && x.Status == "Closed", ct))
                return Invalid("Reopen later closed financial years first.");
            if (activeClose is null && await history.AnyAsync(x => x.Kind == "Close", ct))
                return Conflict("The closed year has no active formal closing revision.");
            operation.OriginalCloseId = activeClose?.Id;
            year.Status = "Open";
            year.ReopenedUtc = operation.PostedUtc;
            year.ReopenedBy = actor;
            year.ReopenReason = reason;
        }

        year.IsCurrent = false;
        year.UpdatedUtc = operation.PostedUtc;
        year.UpdatedBy = actor;
        var audit = new AuditEvent
        {
            CompanyId = company, ActorUserId = actor, ActorKind = "User", OccurredUtc = operation.PostedUtc,
            Action = close ? "FormallyClosed" : "Reopened", RecordType = "FinancialYear", RecordId = yearId.ToString(),
            ChangesJson = JsonSerializer.Serialize(new { operationId, operation.CloseRevision,
                operation.OriginalCloseId, ExpectedVersion = version, ResultingVersion = checked(version + 1), reason })
        };
        db.Add(audit);
        await db.SaveChangesAsync(ct);
        operation.AuditEventId = audit.Id;
        operation.ResultingYearVersion = year.Version;
        var result = new FinancialYearLifecycleResult(operationId, company, yearId, kind, operation.CloseRevision,
            operation.OriginalCloseId, year.Version, operation.PostedUtc, year.Status);
        operation.ResultJson = JsonSerializer.Serialize(result);
        operations.Add(operation);
        await db.SaveChangesAsync(ct);
        return new(CompanyOutcome.Success, company, Lifecycle: result);
    }

    private static long Required(long? amount) => amount ??
        throw new InvalidOperationException("An authoritative closing component is unavailable.");

    private static ClosingWarningIdentity[] OrderWarnings(IEnumerable<ClosingWarningIdentity> warnings) =>
        warnings.OrderBy(x => x.Code, StringComparer.Ordinal).ThenBy(x => x.CustomerId).ThenBy(x => x.SourceId).ToArray();

    private NumberingResult Invalid(string message) => new(CompanyOutcome.InvalidInput, company, message);
    private NumberingResult Conflict(string message) => new(CompanyOutcome.Conflict, company, message);
}
