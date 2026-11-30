namespace GTS.Billing.Application;

public sealed record ClosingReadinessRequest(Guid YearId);
public sealed record ClosingWarningIdentity(string Code, Guid? CustomerId, Guid? SourceId);
public sealed record FormalCloseCommand(Guid OperationId, Guid YearId, long ExpectedVersion,
    string ReadinessEvidence, IReadOnlyList<ClosingWarningIdentity>? AcknowledgedWarnings = null);
public sealed record FormalReopenCommand(Guid OperationId, Guid YearId, long ExpectedVersion, string Reason);
public sealed record FinancialYearLifecycleResult(Guid OperationId, Guid CompanyId, Guid YearId, string Kind,
    int? CloseRevision, Guid? OriginalCloseId, long YearVersion, DateTime PostedUtc, string Status);
public sealed record ClosingHistoryRequest(Guid YearId, int Offset = 0, int Limit = 50);
public sealed record ClosingPositionsRequest(Guid YearId, Guid OperationId, int Offset = 0, int Limit = 50);
public sealed record ClosingTotals(long Balance, long Debit, long Credit, long Invoices, long Opening,
    long Adjustments, long ReceiptAdvance, long ReconciliationDifference);
public sealed record ClosingHistoryEntry(Guid Id, string Kind, int? Revision, Guid? OriginalCloseId,
    Guid ActorId, DateTime PostedUtc, DateOnly Cutoff, DateOnly BusinessDate, bool Active, ClosingTotals? Totals,
    IReadOnlyList<ClosingWarningIdentity> AcknowledgedWarnings, string? ReopenReason, string? ActorName = null);
public sealed record ClosingHistoryPage(Guid YearId, string Status, bool AdministrativeOnly, bool AwaitingReclose,
    Guid? ActiveCloseId, int TotalCount, IReadOnlyList<ClosingHistoryEntry> Entries, int? ActiveRevision = null);
public sealed record ClosingPositionRow(Guid CustomerId, long Balance, long Invoices, long Opening,
    long Adjustments, long ReceiptAdvance, long ReconciliationDifference);
public sealed record ClosingPositionsPage(Guid YearId, Guid OperationId, int Revision, DateOnly Cutoff,
    bool Active, int TotalCount, ClosingTotals Totals, IReadOnlyList<ClosingPositionRow> Rows);

public enum ClosingConditionKind { Blocker, Warning, Information, CarryForward }

public sealed record ClosingCondition(string Code, ClosingConditionKind Kind, string Message,
    Guid? CustomerId = null, Guid? SourceId = null, string? Reference = null);

public sealed record ClosingPreviewPosition(Guid CustomerId, string Code, string Name,
    long KnownInvoiceMinor, long? CompleteInvoiceMinor, long? AuthoritativeBalanceMinor,
    long OpeningMinor, long AdjustmentMinor, long? ReceiptAdvanceMinor, long? ReconciliationDifferenceMinor);

public sealed record ClosingReadiness(Guid CompanyId, Guid YearId, string YearCode, long YearVersion,
    DateOnly Start, DateOnly Cutoff, DateOnly PreviewThrough, bool IsOpen, DateOnly BusinessDate, DateTime ObservedUtc,
    IReadOnlyList<ClosingCondition> Conditions, IReadOnlyList<ClosingPreviewPosition> KnownPositions,
    long KnownInvoiceMinor, string Evidence, IReadOnlyList<ClosingWarningIdentity> Warnings,
    ClosingTotals? Totals = null, long? CurrentRefundableMinor = null, long? CurrentEncumbranceMinor = null,
    bool IsCurrent = false);
