namespace GTS.Billing.Application;

public enum OutstandingView { Customers, Invoices, Ageing }
public enum OutstandingSort { Customer, InvoiceDate, DueDate, Amount }
public enum OutstandingDirection { Ascending, Descending }
public enum AgeingBucket { NotYetDue, Days0To30, Days31To60, Days61To90, Days90Plus, UnknownDueDate }
public enum OutstandingIssue { MissingRecognition, InvoiceLink, Cancellation, Allocation, OpeningLink, AdjustmentLink, ReceiptSource, UnclassifiedLedgerSource, BridgeDifference }

public sealed record OutstandingFilter(DateOnly AsOf, Guid? CustomerId = null, Guid? InvoiceOriginYearId = null,
    string Search = "", OutstandingView View = OutstandingView.Customers, OutstandingSort Sort = OutstandingSort.Customer,
    OutstandingDirection Direction = OutstandingDirection.Ascending, int Page = 0, int PageSize = 50, Guid? InvoiceId = null);

public sealed record OutstandingContext(Guid CompanyId, DateOnly AsOf, DateOnly CurrentBusinessDate,
    DateTime ObservedUtc, bool CanOpenFullInvoice, string CompanyName, string CustomerScope, string OriginYearScope);

public sealed record OutstandingInvoice(Guid Id, Guid CustomerId, string Customer, Guid? OriginYearId,
    string? Number, DateOnly InvoiceDate, DateOnly? DueDate, int? DaysOverdue, AgeingBucket Bucket,
    long? DocumentMinor, long? OutstandingMinor, DateTime? RecognizedUtc, DateTime? CancelledUtc,
    IReadOnlyList<OutstandingIssue> Issues, bool DocumentValueUnavailable, string? OriginYear,
    long? RecognizedMinor, long? NetAllocatedMinor);

public sealed record OutstandingMeasures(long OpeningDebit, long OpeningCredit, long AdjustmentDebit, long AdjustmentCredit,
    long KnownHistoricalAdvance, long? HistoricalAdvance, long? CurrentRefundableAdvance, long? CurrentRefundEncumbrance,
    long? AuthoritativeBalance, long? AllOriginBridge, long? BridgeDifference)
{
    public long NetOpening => checked(OpeningDebit - OpeningCredit);
    public long NetAdjustment => checked(AdjustmentDebit - AdjustmentCredit);
}

public sealed record OutstandingCustomer(Guid Id, string Code, string Name, long KnownInvoiceMinor,
    long? InvoiceMinor, int AffectedInvoices, OutstandingMeasures Measures, IReadOnlyList<OutstandingIssue> Issues,
    IReadOnlyList<string> UnclassifiedSources, OutstandingAgeing Ageing)
{
    public bool HistoryComplete => Issues.Count == 0;
}

public sealed record OutstandingAgeing(long KnownInvoiceMinor, long Overdue, long NotYetDue, long DueToday,
    long UnknownDueDate, IReadOnlyDictionary<AgeingBucket, long> Buckets, IReadOnlyDictionary<AgeingBucket,int> KnownInvoiceCounts);

public sealed record OutstandingReport(OutstandingContext Context, OutstandingFilter Filter,
    IReadOnlyList<OutstandingCustomer> Customers, IReadOnlyList<OutstandingInvoice> Invoices, int TotalRows,
    OutstandingAgeing Ageing, OutstandingMeasures Measures, long? AuthoritativeInvoiceMinor, int AffectedCustomers,
    int AffectedInvoices);
