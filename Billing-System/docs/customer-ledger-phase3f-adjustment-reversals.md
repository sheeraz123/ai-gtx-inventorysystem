# Customer Ledger Phase 3F

Phase 3F adds internal, non-GST reversals for posted debit and credit adjustments. It preserves the original adjustment, ledger entry, official number and approval history. A debit adjustment reversal posts a credit. A credit adjustment reversal posts a debit. A reversal uses a stable internal reference containing the original official number and the reversal request ID.

## Requests, capacity and approval

An unsubmitted draft records the original adjustment and ledger IDs, the company and customer, the requested year and effective date, the integer-paise amount, reason, supporting evidence and optional remarks. Saving a draft does not create a ledger entry or claim capacity. Submission freezes the values and company policy, records an immutable decision and claims capacity. Rejection or cancellation requires a reason and releases the claim. The reversal browser shows the original, posted, committed, net and available amounts. Partial and full reversal statuses are derived from posted amounts.

Debit and credit reversals have independent company settings and permissions. Both policies default to requiring approval for all amounts, with self-approval disabled until a Super Admin explicitly enables it. Settings support permission-based authorization, approval for every request, or approval strictly above an integer-paise threshold. The threshold is applied to each request independently. Posting checks the frozen and current policies. An authorization that becomes insufficient requires an explicit independent reapproval. Self-approval requires submission and directional approval rights and permission from both policy snapshots.

Posting checks the original, the request version, scope, the current commitment and the effective date in an open year. The reversal can be in a later open year even if the original year is closed. It cannot precede the original or post in the future. An active later opening or a later posted reversal prevents backdating. An authorized cancellation can release an unposted commitment after the applicable year closes or changes dates. Phase 6 should surface unresolved commitments in financial-year administration and define who may cancel them around close.

The service records the posted reversal, its exactly matching opposite ledger entry and audit records in one transaction. A deferred foreign key requires the linked ledger row at commit. Triggers enforce scope, origin, amount, direction, date, state, cumulative capacity and immutable history. The operator must also hold the directional posting permission. Authorized exact retries return the existing posting result. Reversals do not use the numbering engine. A replacement adjustment, when needed, follows the original adjustment workflow.

## Financial measures for Phase 4

| Measure | Source and scope |
| --- | --- |
| Authoritative customer ledger balance | Signed company/customer ledger events effective as of the requested date, using established opening/cutoff rules. An unresolved issued invoice makes the relevant authoritative balance unavailable. |
| Invoice-specific outstanding | The recognized, eligible invoice debit less net invoice allocations at the requested date. Invoice cancellation and legacy eligibility determine whether the invoice participates. Internal adjustment reversals do not allocate against invoices. |
| Historical unallocated receipt advance | Effective receipt and incoming cheque recognition less source reversals and net allocations at the historical date. |
| Operational refundable advance | Eligible recognized receipt funds at the operational date, less allocations, source reversals and refund funding encumbrances, including payment lifecycle effects. |
| Active refund funding encumbrances | Refund reservations and disbursement funding, net of valid release or restoration. These claims constrain receipt advance. |
| Pending adjustment reversal commitments | Amounts on submitted, approved or authorized unposted reversal requests. These claims constrain only the original adjustment. |

Recognized receipt and incoming cheque credits, their financial reversals, invoice debits and cancellations, opening balances and reversals, recognized refunds and refund corrections, and adjustments and adjustment reversals contribute through their effective ledger entries. Drafts, approvals, reservations, allocations and nonrecognition cheque events remain in their own records. Number counters and document identities provide no balance evidence. Invoice tax, snapshots, GST reporting, stock and invoice application records remain outside the reversal write path.

Statement displays effective-date rows and linked originals with deterministic ordering by effective date, actual UTC posting time and ID. Reversal audit timestamps and reasons follow the reversal audit permission. Statement and Posting History source filters change displayed rows while retaining statement-wide balance cards. The existing future-refund cancellation presentation retains both gross posting rows and excludes the same-date offset pair from intermediate running balances. The statement has no export action in the inspected WPF view. Receipt History exports remain on the independent receipt path.

## Migration source

`20261125000600_CustomerAdjustmentReversals` adds reversal draft, decision and posted tables, the adjustment-specific commitments view and its permission module. The expanded ledger CHECK adds precisely two linked opposite-direction branches. The existing unique source-event constraint remains. The partial unique original-entry index adds just the two new sources to the existing exclusions, allowing multiple partial reversals with independently protected source events.

Archive renames start with dependent tables. The canonical tables are rebuilt and copied in this order:

1. CustomerLedgerEntries
2. PaymentAllocationEvents
3. ReceiptPaymentReversals
4. CustomerRefundFunding
5. CustomerRefundReservations
6. RefundPaymentLines
7. RefundPaymentFunding
8. RefundPaymentEvents
9. RefundFundingRestorations

Archive removal runs in reverse dependency order after checking row counts and explicit projected values in both directions. The ledger, allocation and reservation self-links retain restrictive deletion behavior. The migration uses explicit mappings with foreign keys enabled. It checks canonical foreign-key targets, archive references, affected object inventories, database integrity and foreign-key integrity. The failing guard aborts the upgrade transaction. The raw SQL defines deferred enforcement of the posted reversal ledger link, which EF represents as a restrictive relationship. It also defines trigger bodies and the derived commitments view.

The migration rebuilds nine existing tables, restores one existing refund recognition view, 34 indexes and 43 triggers, and adds three tables, one view, 11 indexes and nine triggers. Phase 3E adjustment tables and their references remain intact, and the Phase 3E adjustment ledger trigger is restored against the canonical table. The full names checked by the preservation guards are in the migration source. The ledger CHECK and partial index predicate match the live EF model and snapshot in source.

## Verification boundary

The development installation was inspected read-only. Its marker was Ready with 23 applied migrations through `20261124000800_ReceiptDocumentIdentity`, 17 issued invoices, five draft invoices, zero ledger entries, SQLite integrity ok and zero foreign-key violations. Debug and Release compiled without warnings or errors. The six Phase 3 migrations remain unapplied. WPF and live posting were not exercised. Phase 3G covers consolidated history, presentation and printing. Phase 3H covers the controlled upgrade path. No upgrade is authorized by this source preparation.
