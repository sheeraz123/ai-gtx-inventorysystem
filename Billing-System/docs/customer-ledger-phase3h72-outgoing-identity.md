# Customer Ledger Phase 3H.7.2 — Outgoing payment identities

## Recording rules

The saved preparation has a durable operation ID tied to the refund request and preparation versions. Saving a changed preparation issues a new internal token. Posting accepts the saved token and versions only. An authorized exact replay by the recorded posting actor returns the original posted number. Posted line GUIDs remain the ledger and funding linkage. Neither internal identifier proves that money moved externally.

Cash requires no external claim and equal amounts are valid. Bank transfers and outgoing cheques resolve a controlled alias to a canonical company account linked to an active Company Bank Account. Enrollment uses a fingerprint of the master account number with whitespace removed and leading zeros retained. A change in the underlying account number invalidates the link for new recording. UPI and card can use a controlled provider account. Super Admin enrolls the issuer and account using an agreed canonical, non-secret enrollment token and a masked label. Aliases are immutable and company-scoped. Issuer scope cannot vary between enrolled accounts for the same company and issuer.

Version 1 electronic identifiers are exact, ordinal values after validation. The identifier's case, punctuation and leading zeros are preserved. Cheque identifiers are digit strings and use the canonical issuing account. Card requires the original payment reference and a distinct processor refund transaction ID. UPI addresses are excluded as outgoing IDs. Electronic identifiers cannot be a copy of the descriptive reference or original payment reference. The company-wide electronic token guard conservatively blocks an identical token even across issuer namespaces. Issuers that legitimately reuse an identical token in distinct namespaces require a separately reviewed rule. Mode alone never opens a namespace.

## Evidence and authority

New operator submissions and manually reviewed links are OperatorAttested. The schema recognizes IndependentlyVerified as a provenance category. No current application entry point can set it. An installed historical line with no captured identity is LegacyUnknown. An appended evidence link adds an attested claim without rewriting the historical line. Evidence is a short controlled reference to supporting records held outside the posting flow. Account credentials, full card numbers and uploaded evidence files are outside this contract.

An existing claim cannot be approved for reuse. Potential legacy or descriptive matches require an independent reviewer with OutgoingRefundIdentity.Review and access to payment details. The reviewer supplies a reason. The decision fingerprint covers the exact saved request and preparation versions, submitting actor, all saved lines, evidence, and resolved account and identity. Editing the preparation invalidates it. Historical cheque matches with an unresolved issuing account remain blocked. Super Admin can enroll the missing alias when supported by evidence. An alternate-identity link requires an independent authorized reviewer, binds the evidence to an exact posted line, and makes the alternate identity equally unavailable for reuse.

The application has no bank or provider identity verification integration. Format checks and recorded evidence do not prove execution. Issuer rules and evidence handling must be agreed before operators enroll accounts. Different unlinked tokens for one external payment may remain indistinguishable when no reliable evidence connects them.

## Storage and transaction boundary

Migration 20261125000800_OutgoingRefundPaymentIdentity is additive. It extends RefundPaymentLines and RefundPaymentPreparations with nullable columns, adds the outgoing permission module and creates four SQL-managed registry tables for accounts, aliases, claims and reviews. Historical rows and DuplicateKey values are retained. EF maps the added columns and trigger annotations. The SQL-managed tables deliberately use parameterized access and are owned by the forward migration.

For a new noncash line the service retains the existing DuplicateKey protection with a versioned hash and the database derives the authoritative claim from the inserted line. The trigger requires a valid company/account namespace and aborts if the exact line cannot obtain its primary claim. Claim keys cross customers and years, and append-only safeguards reject update, delete and replacement. An alternate claim requires exact supporting review metadata for the posted line. None of the correction or reversal paths releases a claim.

The posted refund insert must match the durable saved preparation. Number allocation, posting, claim creation, ledger, funding, frozen identity and audit share the existing transaction. A uniqueness or busy collision disposes the failed transaction before re-entering service authorization and validation. A repeated collision reports a conflict and asks for reload. Existing integer-paise, receipt-specific funding, approval, cheque recognition and historical as-of rules remain in the existing stores. Incoming receipt duplicate logic is separate.

## Deferred WPF and deployment

The current payment editor uses the durable posting token and cannot supply the new noncash evidence fields. Its legacy noncash entry fails closed. A subsequent WPF stage must provide protected account enrollment and alias management, account selection, mode-specific identity and evidence entry, independent review, and masked history presentation. Preserve frozen original documents when adding those views. Existing old noncash preparations must be resaved with the required identity before they can post.

The migration was prepared as source and must undergo separate controlled upgrade review before it is applied. No schema or business records are changed by compilation.
