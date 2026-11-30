namespace GTS.Billing.Application;

public sealed record DashboardContext(Guid CompanyId, string CompanyName, Guid? CustomerId, string CustomerScope,
    DateOnly BusinessDate, DateOnly EffectiveCutoff, DateTime ObservedUtc)
{
    public string BalanceScope => "All invoice origin years";
    public string ReceiptScope => "Incoming recognition, reversals and returns effective on the business date";
    public string OperationalScope => "Current refundable availability and encumbrances";
    public string ActivityOrder => "Actual posting time (UTC), newest first";
    public string EffectiveDateNote => "Later-recorded backdated entries may restate effective-date amounts.";
}

public sealed record DashboardReceivables(OutstandingAgeing Ageing, long? CompleteInvoiceMinor, int KnownOpenInvoices,
    int KnownOverdueInvoices, long? CompleteOverdueMinor, int AffectedCustomers, int AffectedInvoices);

public sealed record DashboardIncomingReceipts(long KnownGrossRecognizedMinor, long? GrossRecognizedMinor,
    int KnownRecognitionLines, int KnownReceiptDocuments, long KnownReversalMinor, long? ReversalMinor,
    long KnownChequeReturnMinor, long? ChequeReturnMinor, long? NetIncomingMinor, int UnresolvedMovements);

public sealed record DashboardPendingCheques(int InstrumentCount, long FaceAmountMinor);

public sealed record DashboardAdvance(long KnownUnallocatedMinor, long? UnallocatedMinor,
    long? CurrentRefundableMinor, long? CurrentEncumbranceMinor);

public sealed record DashboardLedgerPosition(long KnownDebitMinor, long KnownCreditMinor, long KnownNetMinor,
    long? CompleteDebitMinor, long? CompleteCreditMinor, long? CompleteNetMinor, int AffectedCustomers);

public sealed record DashboardMovement(string CustomerCode, string CustomerName, string Source, string? OfficialReference,
    DateOnly EffectiveDate, DateTime PostedUtc, long DebitMinor, long CreditMinor)
{
    public bool IsScheduledRefundOffset => Source == "RefundPaymentCancellation";
}

public sealed record CustomerLedgerDashboard(DashboardContext Context, DashboardReceivables Receivables,
    DashboardIncomingReceipts Incoming, DashboardPendingCheques PendingCheques, DashboardAdvance Advance,
    DashboardLedgerPosition LedgerPosition, IReadOnlyList<DashboardMovement> RecentActivity, bool ActivityPermissionLimited);
