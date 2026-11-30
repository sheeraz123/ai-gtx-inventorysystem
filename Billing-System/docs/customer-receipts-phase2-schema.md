# Customer receipts draft foundation

Migration `20261124000300_CustomerReceiptDrafts` adds a company-scoped draft table and its permission catalog entry. It does not alter Phase 1 ledger tables or triggers. Draft headers and payment amounts use integer paise in storage. Drafts can be reopened and edited with the corresponding create, edit, and view permissions; edits use optimistic concurrency. There is no receipt number allocation or financial recognition in this migration.

This migration is pending and intentionally outside the reviewed startup upgrade list. Before any installed upgrade, finish and review the financial schema, obtain separate approval for the exact installed development database and migrations, and add reviewed support for preserving expected permission-catalog changes in the backup-first upgrade flow. Use the existing process to acquire exclusive application ownership, verify a restorable backup and matching installation marker, and check prior rows, foreign keys, integrity, and Phase 1 triggers after the upgrade. Keep normal startup blocked if verification fails. Use the matching verified backup and marker only through separately approved recovery.

## Phase 2B receipt posting

Migration `20261124000400_CustomerReceiptPosting` follows the draft migration so the two responsibilities can be reviewed separately. It adds immutable posted receipts and payment lines and extends the ledger source check with `ReceiptPayment`. The SQLite rebuild copies all prior columns and rows, retains foreign-key enforcement, and recreates the previous ledger indexes and triggers with additional receipt validation. It has no historical posting step. Neither migration is in the reviewed startup list. Both require separate approval and upgrade-flow review before installation.

Configure exactly one active default **Customer Receipt** series per company and financial year in Document Series Master. The series uses the existing registration scope, formatting, counter, and issued-number ledger. Posting commits the number, snapshot, payment lines, ledger credits, and audit records together. The scoped draft identity and saved version identify the operation. Exact authorized retries return the existing posted receipt, including after the year closes.

Cash, transfer, UPI, and card create one dated credit per payment. Receipt dates must be on or before today. Payment dates must be on or after the receipt date within that open financial year. Future-effective credits are stored atomically at posting and become effective for as-of reads on their effective dates. The receipt screen reports them separately until then. No timer or background job posts a second credit. Cheques freeze the after-clearance policy and have no credit in Phase 2B. Any future allocation read must apply the effective-date filter and exclude pending cheques.

Noncash duplicate detection conservatively matches normalized mode, account label, and instrument reference across the active company. Similar values may require investigation. The authorized override workflow is deferred. Equal cash amounts alone do not trigger detection.

Partial reversals, advance and allocation events, invoice-cancellation release, duplicate overrides, full posted history, receipt printing, and sharing remain outside this increment. The mockup contains no data to seed.

## Phase 2C cheque lifecycle

Migration `20261124000500_CustomerChequeLifecycle` follows the two pending receipt migrations and remains outside the reviewed startup upgrade list. It adds append-only cheque events and rebuilds the ledger to add clearance credit and full-return debit sources. The rebuild copies prior rows in the migration transaction with foreign keys enabled, and recreates the existing source, uniqueness, reversal, fiscal-year, and immutability safeguards. The preserved Phase 1/2B reversal rules still apply to their original sources.

The posted receipt payment remains the authoritative instrument record. An event references that payment to obtain the original company, customer, cheque details, and exact paise. One first event can clear, bounce, or cancel a pending cheque. Only a cleared cheque can have a second event, a full return. Each event has a stable operation ID, evidence, an effective date in an open financial year, and a separate UTC posting timestamp. The clearance must be on or after the cheque and eligible payment dates and on or before today. A return can use a later open financial year and must link to the original clearance credit.

Clearance and return movements use the ledger transaction. Pre-clearance bounce and cancellation have no ledger movement. Historical balances use financial effective dates, so a return never erases the clearance from an earlier statement. Receipt summaries distinguish recognized, pending, future-effective, bounced or cancelled, and returned amounts. After Clearance is the only supported policy.

## Phase 2D customer advances and allocations

Migration `20261124000600_CustomerPaymentAllocation` is additive and follows the three pending receipt and cheque migrations. It creates immutable allocation and reversal events, with restrictive relationships to the recognition, invoice, customer, actor, financial year, and original allocation. It adds guards to existing ledger, numbering, and financial-year tables without rebuilding them. The migration chain is outside the reviewed startup upgrade list. Obtain separate approval for the exact migration list, verify a restorable backup and installation marker, confirm prior row preservation and SQLite integrity, and verify the expected ledger and allocation indexes and triggers before reopening normal startup.

Available advance is known recognized payment credit less effective returns and net allocation. It is not the customer's overall net receivable balance. FIFO uses the frozen invoice due date, invoice date as fallback, then invoice date and stable ID for ties. Aggregated funds are consumed by recognition date and recognition ID. Manual posting can select a specific recognition, a receipt, or the customer's aggregate advance and distribute funds across several invoices. Only authoritative issued invoice debits qualify. Allocation and reversal write allocation events and audit only.

An event can use an open financial year different from the source receipt or invoice year. Original postings remain unchanged. As-of reads use effective dates. Writes conservatively reject an earlier date when a touched recognition or invoice already has later allocation activity. This prevents invalid intermediate balances without rewriting settled history. Before a cheque return, the application previews the active allocations, revalidates the exact release set, checks reversal permission, and commits releases and the linked ledger debit together. Phase 2D's temporary invoice-cancellation block is superseded by Phase 2E's release-before-cancellation workflow.

## Phase 2E receipt corrections and invoice cancellation

Migration `20261124000700_CustomerReceiptReversals` follows the four pending Phase 2 migrations. It adds immutable receipt reversal records and rebuilds the ledger and its dependent allocation table in one migration transaction. It copies prior rows, keeps foreign keys enabled, and recreates the existing constraints, indexes, and trigger guards. The ledger's reversal index still requires a single full reversal for its original sources. Only the new receipt-payment debit source permits multiple reversals, with validation against the exact original credit and cumulative allocated and reversed amounts.

General reversals apply to effective non-cheque payments. A reversal consumes unallocated funds on the original recognition before releasing its most recent allocations, ordered by effective date, UTC posting time, and stable ID. The preview identifies the exact allocations and amounts. The event, linked debit, releases, and audit commit together. Earlier dates that would cross later dependent activity remain blocked. Future-effective payments must reach their recognition date before correction. Pending and cleared cheques continue using their dedicated workflows.

Invoice cancellation retains the open original-year policy, legacy debit requirement, and external GST checks. It previews known available advance after release and releases active allocations before the linked cancellation credit and status change. Release requires the allocation reversal permission. Receipt and invoice corrections do not initiate refunds.

## Phase 2F history, settings and documents

Receipt History uses receipt dates to select documents and an independent financial as-of date to calculate recognized, pending, future-effective, returned, reversed and allocated money. Payment mode and reference filters include a receipt when one matching line qualifies; the history and export show the whole receipt once. All-filtered totals use the same calculation as posted receipt details, independently of the 50-row page. History sorts by date or receipt number with stable ID tie-breaking. Financial timeline readers see effective events, and only audit viewers see actor, actual UTC timestamp and reason.

Company settings include the default allocation method, manual/partial/cross-year allocation switches, allowed payment modes, and the primary-logo choice for new receipts. Newly saved and posted receipts must use enabled payment modes. Allocation settings constrain new postings, while authorized financial corrections remain available. Receipt numbering still requires a configured default series. After Clearance remains the only cheque policy. Duplicate-instrument detection remains mandatory because the unique company/instrument key is a database safeguard. An override that would create a second record with that key is blocked, including for administrators. Distinguishing legitimate reuse would require a separate reviewed instrument identity policy rather than changing that constraint.

Migration `20261124000800_ReceiptDocumentIdentity` adds immutable document identity snapshots for new posted receipts, including approved primary branding where configured. Earlier receipts are not backfilled. If a receipt has no frozen identity, the renderer identifies the fallback explicitly. The original receipt preserves the as-issued payment breakdown and total, while the current-status copy adds subsequent financial events and balances. Print and PDF use the same A4 renderer. PDF is submitted through a Windows PDF printer, which prompts the operator to choose the save location. Email and WhatsApp prepare a message for manual attachment and sending; no external delivery is recorded. CSV export protects text that begins with formula characters, and XLSX stores text as literal cells. Exports include the full filtered financial view, excluding audit detail.

Normal startup continues to exclude all six Phase 2 migrations. An explicitly targeted maintenance launch admits only the complete chain. Obtain separate approval before using it. No financial records should be posted as part of the upgrade.

## Phase 2G development upgrade and recovery

The approved future target is `D:\Projects\ai-gtx-inventorysystem\Billing-System\GTSBilling.Development.db`, installation ID `76377c3a-9fd7-476a-ab20-1e5af109f89b`, starting at `20261124000200_CustomerLedger`. The final migration must be `20261124000800_ReceiptDocumentIdentity`. The exact sequence is:

1. `20261124000300_CustomerReceiptDrafts`
2. `20261124000400_CustomerReceiptPosting`
3. `20261124000500_CustomerChequeLifecycle`
4. `20261124000600_CustomerPaymentAllocation`
5. `20261124000700_CustomerReceiptReversals`
6. `20261124000800_ReceiptDocumentIdentity`

After separate approval, close all billing sessions normally and exclude other database writers. From the interactive Windows desktop, run the following from the repository's `Billing-System` directory using the reviewed Release build:

```powershell
& '.\.local\graftex-customer-receipts\bin\GTS.Billing.Presentation.Wpf\release\GTS.Billing.Presentation.Wpf.exe' --upgrade-customer-receipts --expected-database 'D:\Projects\ai-gtx-inventorysystem\Billing-System\GTSBilling.Development.db' --installation-id '76377c3a-9fd7-476a-ab20-1e5af109f89b'
```

The expected path is an assertion against protected configuration. The existing startup mutex, marker, installation identity, and plaintext development checks still apply. Verify the target, identity and exact ordered list in the confirmation dialog. Choose **Yes** only with separate approval. **No** exits. The confirmation defaults to **No**.

The tool uses SQLite's backup API to include committed WAL contents. Under `.local/database-upgrades/<UTC timestamp>-<ID>/` beside the target database it creates `before-upgrade.db`, `before-upgrade.installation.json`, and `verified-backup.json`. Before migration it verifies backup integrity, foreign keys, migration history, and fingerprints of prior values, including the installation record. It records backup and marker hashes and rechecks the live baseline.

Set the marker to Migrating only after backup verification and rechecking the migration list. The rebuilds compare old and new row counts and values before dropping the old copies. After the chain, verify exact migration history, required schema objects, foreign keys, integrity, and protected table fingerprints. The three expected permission-catalog additions are accounted for separately. Confirm all legacy invoices, invoice snapshots, numbering rows and counters, ledger entries, and customer opening drafts are preserved. Record the completed upgrade receipt with the matching marker before allowing normal startup. The migration does not require reconciliation or creation of financial postings.

The post-upgrade check verifies final schema object names and types and selected critical SQL definitions, including unique index predicates, integer-paise checks, restrictive references and financial trigger guards. A successful upgrade writes `completed-upgrade.json` in the same evidence directory.

If any check fails, keep the Migrating marker and preserve the database, verified backup, marker, and diagnostics. The tool attempts to record the failing stage in `failed-upgrade.json`. A database may have completed only part of the chain. Do not retry in place or manually edit migration history. There is no Phase 2 in-place recovery command. With separate recovery approval and all handles closed, quarantine the failed database and any associated WAL, SHM or journal files together. Verify the backup and marker hashes, then restore the matched database and marker as a pair without attaching old sidecars to the restored file. Verify the restored identity, exact migration baseline, integrity, foreign keys, and protected records before reopening access.

The hard duplicate-instrument key remains company-scoped. Bank transfer, UPI and card use payment mode, account and reference. Cheques use payment mode, account and cheque number. Normalization applies Unicode compatibility normalization, uppercase and alphanumeric filtering. Cash has no instrument key. Legitimate reference reuse can be blocked because the system has no independent transaction identity. Acceptance remains open before Phase 2 closure.
