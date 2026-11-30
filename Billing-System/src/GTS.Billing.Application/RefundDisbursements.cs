namespace GTS.Billing.Application;

public sealed record RefundPaymentInput(Guid Id,string Mode,long AmountMinor,DateOnly EffectiveDate,
    string Account="",string Reference="",string Remarks="",string ChequeNumber="",DateOnly? ChequeDate=null,
    OutgoingRefundIdentityInput? Identity=null);
public sealed record RefundPaymentCommand(Guid DraftId,long RequestVersion,long PreparationVersion,
    Guid OperationId=default,IReadOnlyList<RefundPaymentInput>? Payments=null);
public sealed record RefundDisbursementView(Guid DraftId,long RequestVersion,long PreparationVersion,long AuthorizedMinor,
    string State,string PolicyStatus,bool ReapprovalRequired,string? OfficialNumber=null,
    IReadOnlyList<RefundPaymentInput>? Payments=null,IReadOnlyList<RefundDisbursementFunding>? Funding=null,
    DateTime? PostedUtc=null,string? PostedBy=null,IReadOnlyList<RefundPaymentStatus>? Statuses=null,
    Guid PostingOperationId=default,OutgoingRefundReviewAssessment? IdentityAssessment=null,
    IReadOnlyList<PostedRefundIdentity>? PostedIdentities=null);
public sealed record RefundDisbursementFunding(Guid RecognitionId,string ReceiptNumber,DateOnly EffectiveDate,long AmountMinor)
{
    public decimal Amount=>AmountMinor/100m;
}

public sealed record OutgoingRefundIdentityInput(string AccountAlias,string TransactionId,
    string EvidenceReference,string OriginalPaymentReference="");

public sealed record OutgoingRefundAccountInput(string Issuer,string AccountToken,string MaskedLabel,
    string Alias,bool IssuerWide,Guid? CompanyBankAccountId=null);

public sealed record OutgoingRefundAliasInput(Guid AccountId,string Alias);

public sealed record OutgoingRefundIdentityDecision(Guid PaymentId,string Reason,
    OutgoingRefundIdentityInput? AlternateIdentity=null,string? AssessmentFingerprint=null);

public sealed record OutgoingRefundMatch(Guid PaymentLineId,string Category,string MaterialFingerprint,
    OutgoingRefundMatchContext? Context=null);

public sealed record OutgoingRefundMatchContext(string Explanation,string PaymentMode,string MaskedAccount,
    string MaskedIdentity,string NamespaceKind,string MaskedReference,string MaskedOriginalReference,
    string AccountRelationship,string IdentityRelationship,string DescriptiveRelationship,string OriginalRelationship,
    string Provenance,string EvidenceAvailability,string IdentityAvailability,string LinkStatus);

public sealed record OutgoingRefundMatchChange(Guid PaymentLineId,string Category,string Change,
    IReadOnlyList<string> Fields);

public sealed record OutgoingRefundReviewAssessment(string Status,string? Fingerprint,
    IReadOnlyList<OutgoingRefundMatch> CurrentMatches,IReadOnlyList<OutgoingRefundMatch>? ReviewedMatches,
    string Message,string EvidenceStatus="NotApplicable",
    IReadOnlyList<OutgoingRefundMatchChange>? Changes=null);

public sealed record OutgoingRefundAccountChoice(Guid Id,string Issuer,string MaskedLabel,string Alias,bool BankLinked,bool IssuerWide)
{
    public string Label=>$"{MaskedLabel} · {Issuer}"+(BankLinked?" · Bank account":" · Provider account");
}

public sealed record OutgoingRefundAccountOptions(IReadOnlyList<OutgoingRefundAccountChoice> Accounts,
    IReadOnlyList<CustomerLedgerOption> BankAccounts);

public sealed record PostedRefundIdentity(int Line,string Account,string ExternalIdentity,
    string OriginalReference,string DescriptiveReference,string Provenance);

public static class RefundDisbursementModes
{
    public static IReadOnlyList<string> All {get;}=Array.AsReadOnly(new[]{"Cash","Bank Transfer","UPI","Card Refund","Cheque"});
}
