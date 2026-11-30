# Customer Ledger Phase 3E

Debit and credit adjustments are internal non-GST financial documents. A debit increases customer receivable and a credit decreases it. The operator confirms that no statutory invoice correction is required. Statutory GST debit or credit notes belong in a separate workflow. Categories enforce direction. Financial charges are debit-only, and bad debt and concessions are credit-only.

Drafts have a company, customer, financial year, date, direction and concurrency version. Saving or submitting a draft creates no receipt, reservation, ledger entry or number. An optional related invoice must be finalized, issued, ledger-reconciled and scoped to the same customer and company. It is informational and affects no invoice outstanding, stock or tax record. Incomplete history does not become authoritative when an adjustment is posted. The UI presents the known adjustment impact separately.

Super Admin sets independent debit and credit approval policies. Both default to Approval Required for All. The threshold is stored in paise and applies strictly above the threshold to the complete request. Separate requests are evaluated independently. Submission freezes the values and policy. Decisions are immutable. Explicit self-approval requires submission and direction-specific approval permissions and must satisfy both policy versions. Posting revalidates the frozen and current requirements. Stricter controls or disallowed prior self-approval can require independent reapproval. Unposted submitted requests can be cancelled with a reason even if the year has closed or its boundaries have changed. This records a nonfinancial decision and leaves the financial year unchanged.

Posting requires a separate direction-specific permission and the sole eligible active default numbering series for Customer Debit Adjustment or Customer Credit Adjustment, in the company and year and attached to an active registration. The transaction issues the number, records the immutable posted document, stages one direction-specific ledger entry, and writes audit evidence. A matching authorized retry returns that number. Effective dates must be in an open year and no later than today. An active opening cutoff blocks earlier postings. No scheduled adjustments are created. Phase 6 closing should report unposted requests and retain authorized cancellation.

Customer Ledger Statements and Posting History include the new ledger sources, with restricted audit metadata. The receipt recognition queries still use receipt and cheque-clearance credits only, and invoice allocation still uses finalized invoice debits only. Advance capacities and the existing future-refund cancellation offset pair are unchanged.

## Migration

`20261125000500_CustomerFinancialAdjustments` follows the four existing, unapplied Phase 3 migrations. It adds `CustomerAdjustments`, `CustomerAdjustmentDecisions`, `CustomerPostedAdjustments`, the permission catalog module and dedicated ledger validation. No adjustment reversal source is added. Phase 3F owns posted reversals.

The ledger source check requires a rebuild. Rebuilt tables are recreated in this dependency order:

1. CustomerLedgerEntries
2. PaymentAllocationEvents
3. ReceiptPaymentReversals
4. CustomerRefundFunding
5. CustomerRefundReservations
6. RefundPaymentLines
7. RefundPaymentFunding
8. RefundPaymentEvents
9. RefundFundingRestorations

Archive and removal order is the reverse. The migration removes old self-reference children before their archived parents. It compares row counts and both directions of explicitly listed complete column projections before deleting archives. It restores the 34 indexes, 42 affected triggers and the RefundFundingPositions view. The partial reversal index keeps the existing ReceiptPaymentReversal and RefundPaymentReversal exclusions. Posted refund headers, preparations, decisions, reapprovals, numbering records, customer masters and audit records remain in their original tables. All new constraints, indexes and relationships are represented in the EF model and snapshot.

Foreign-key enforcement remains enabled. Before commit, guards check expected schema objects, the exact reversal index predicate, canonical restrictive references, no archive references, SQLite integrity and foreign-key integrity. A failed guard aborts the migration transaction. The new ledger branches are positive debit with zero credit, or positive credit with zero debit, respectively. Both require null OriginalId and CutoffDate. The maintenance gate, verified backup and installed upgrade require separate authorization.
