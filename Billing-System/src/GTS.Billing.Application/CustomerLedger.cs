namespace GTS.Billing.Application;

public enum CustomerLedgerAction { Options, Search, Statement, History, PostOpening, ReverseOpening, OpeningPosition,
    ReceiptDrafts, GetReceiptDraft, SaveReceiptDraft, PostReceipt, Cheques, ChequeHistory, RecordChequeEvent,
    AllocationOptions, PreviewAllocation, PostAllocation, ReverseAllocation, AllocationHistory, PreviewChequeReturn,
    ReceiptReversalOptions, PreviewReceiptReversal, PostReceiptReversal, ReceiptReversalHistory,
    ReceiptHistory, ReceiptDetails, ExportReceiptHistory, PrintReceipt, ExportReceiptPdf, PrepareReceiptShare,
    RefundDrafts, GetRefundDraft, SaveRefundDraft, SubmitRefund, RefundRequests, RefundDecisions,
    ApproveRefund, RejectRefund, CancelRefund, RefundPaymentDetails, SaveRefundPayment, PostRefundPayment, ReapproveRefundPayment,
    OutgoingRefundAccountOptions, EnrollOutgoingRefundAccount, AddOutgoingRefundAccountAlias, AssessOutgoingRefundIdentity, ReviewOutgoingRefundIdentity, LinkOutgoingRefundIdentity,
    RefundCheques, RefundCorrectionHistory, PreviewRefundCorrection, RecordRefundCorrection,
    Adjustments, AdjustmentApprovals, AdjustmentDetails, AdjustmentInvoices, AdjustmentHistory, SaveAdjustment,
    SubmitAdjustment, ApproveAdjustment, RejectAdjustment, CancelAdjustment, ReapproveAdjustment, PostAdjustment,
    AdjustmentReversalList, AdjustmentReversalDetails, AdjustmentReversalHistory, SaveAdjustmentReversal,
    SubmitAdjustmentReversal, ApproveAdjustmentReversal, ReapproveAdjustmentReversal, RejectAdjustmentReversal,
    CancelAdjustmentReversal, PostAdjustmentReversal, FinancialHistory, FinancialHistoryDetails, ExportFinancialHistory,
    ExportFinancialHistoryEvents, PreviewFinancialDocument, PrintFinancialDocument, PrepareFinancialShare, Outstanding, OutstandingOutput, Dashboard, DownloadCheques }

public sealed record ReceiptDraftPayment(string Mode,decimal Amount,DateOnly EffectiveDate,
    string Reference="",string Account="",string ChequeNumber="",DateOnly? ChequeDate=null,string Notes="");

public sealed record ReceiptDraftInput(Guid Id,long Version,DateOnly Date,string Reference,string Notes,
    IReadOnlyList<ReceiptDraftPayment> Payments);

public sealed record ReceiptDraftRow(Guid Id,long Version,DateOnly Date,string Reference,decimal Total,string? Number=null)
{
    public string Label=>$"{Number??"Draft"} · {Date:dd MMM yyyy} · ₹{Total:N2} {Reference}";
}

public sealed record PostedReceipt(string Number,decimal Total,decimal Recognized,decimal PendingCheque,decimal Scheduled,
    decimal BouncedOrCancelled=0,decimal Returned=0,decimal Allocated=0,decimal Unallocated=0,decimal Reversed=0,
    decimal ReversibleNonCheque=0,decimal? OperationalAdvance=null);
public sealed record ReceiptPostToken(Guid DraftId,long DraftVersion);

public sealed record CustomerLedgerRequest(Guid CompanyId, CustomerLedgerAction Action, Guid? CustomerId=null,
    Guid? YearId=null,DateOnly? AsOf=null, Guid? OperationId=null,decimal Opening=0,DateOnly? Cutoff=null,
    string Basis="",string Notes="",Guid? OriginalId=null,string Search="",DateOnly? From=null,
    ReceiptDraftInput? Receipt=null,ReceiptPostToken? ReceiptPost=null,ChequeFilter? Cheques=null,ChequeCommand? Cheque=null,
    Guid? ChequePaymentId=null,AllocationRequest? Allocation=null,ReceiptReversalCommand? ReceiptReversal=null,
    ReceiptHistoryFilter? ReceiptHistory=null,Guid? PostedReceiptId=null,RefundDraftInput? Refund=null,
    RefundDecisionInput? RefundDecision=null,RefundPaymentCommand? RefundPayment=null,
    OutgoingRefundAccountInput? OutgoingAccount=null,OutgoingRefundAliasInput? OutgoingAlias=null,
    OutgoingRefundIdentityDecision? OutgoingDecision=null,
    RefundCorrectionCommand? RefundCorrection=null,RefundChequeFilter? RefundChequeFilter=null,
    AdjustmentInput? Adjustment=null,AdjustmentCommand? AdjustmentCommand=null,
    AdjustmentReversalInput? AdjustmentReversal=null,Guid? OriginalAdjustmentId=null,FinancialHistoryFilter? FinancialHistory=null,Guid? FinancialDocumentId=null,Guid? FinancialEventId=null,
    OutstandingFilter? Outstanding=null);

public sealed record CustomerLedgerOption(Guid Id,string Label,DateOnly? Start=null,DateOnly? End=null);

public sealed record CustomerLedgerLine(Guid Id,DateOnly Date,string Customer,string Reference,string Source,
    decimal Debit,decimal Credit,decimal? RunningBalance,DateTime? PostedUtc=null,string? PostedBy=null,
    DateOnly? Cutoff=null,string? Basis=null,string? Notes=null,Guid? OriginalId=null,bool Reversed=false,
    string? ChequeNumber=null,string? PaymentMode=null)
{
    public string BalanceDisplay=>RunningBalance is decimal balance
        ?$"{Math.Abs(balance):N2}"+(balance>0?" Dr":balance<0?" Cr":""):"";
}

public sealed record CustomerLedgerResult(CompanyOutcome Outcome,string? Message=null,
    IReadOnlyList<CustomerLedgerOption>? Options=null,IReadOnlyList<CustomerLedgerLine>? Lines=null,
    decimal? Opening=null,decimal? Debit=null,decimal? Credit=null,decimal? Balance=null,DateOnly? AsOf=null,
    IReadOnlyList<ReceiptDraftRow>? ReceiptDrafts=null,ReceiptDraftInput? Receipt=null,PostedReceipt? PostedReceipt=null,
    IReadOnlyList<ChequeRow>? Cheques=null,IReadOnlyList<ChequeEventRow>? ChequeHistory=null,AllocationView? Allocation=null,
    ReceiptReversalView? ReceiptReversal=null,ReceiptHistoryView? ReceiptHistory=null,RefundDraftView? Refund=null,
    IReadOnlyList<RefundRequestRow>? RefundRequests=null,IReadOnlyList<RefundDecisionRow>? RefundDecisions=null,
    RefundDisbursementView? RefundPayment=null,IReadOnlyList<RefundPaymentStatus>? RefundCheques=null,
    IReadOnlyList<RefundCorrectionEvidence>? RefundCorrectionHistory=null,RefundCorrectionPreview? RefundCorrection=null,
    IReadOnlyList<AdjustmentRow>? Adjustments=null,AdjustmentDetails? Adjustment=null,
    IReadOnlyList<AdjustmentDecisionRow>? AdjustmentHistory=null,
    IReadOnlyList<AdjustmentReversalRow>? AdjustmentReversals=null,
    AdjustmentReversalDetails? AdjustmentReversal=null,AdjustmentReversalPosition? AdjustmentReversalPosition=null,FinancialHistoryResult? FinancialHistory=null,
    OutgoingRefundAccountOptions? OutgoingAccounts=null,OutstandingReport? Outstanding=null,CustomerLedgerDashboard? Dashboard=null);

public interface ICustomerLedgerStore
{
    Task<CustomerLedgerResult> ExecuteAsync(CustomerLedgerRequest request,AuthenticatedIdentity actor,CancellationToken ct);
}

public sealed class CustomerLedgerService(AuthenticationService authentication,IApplicationOperationCoordinator lifetime,
    ICustomerLedgerStore store)
{
    public async Task<CustomerLedgerResult> ExecuteAsync(CustomerLedgerRequest request,CancellationToken ct=default)
    {
        var result=new CustomerLedgerResult(CompanyOutcome.Unavailable);
        try
        {
            await lifetime.RunAsync(async token=>result=await authentication.RunAuthenticatedAsync(
                actor=>store.ExecuteAsync(request,actor,token),token),ct);
        }
        catch(UnauthorizedAccessException){return new(CompanyOutcome.SessionRequired,"Sign in to access the customer ledger.");}
        return result;
    }
}
