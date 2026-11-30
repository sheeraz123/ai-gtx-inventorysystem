# Customer Ledger Phase 1 upgrade and recovery

Migration `20261124000200_CustomerLedger` creates the ledger and permission catalog entry. It contains no historical invoice backfill and does not post Customer Master drafts.

## Installed development upgrade

Obtain explicit approval for the installed development database and use the application’s reviewed upgrade procedure while it holds exclusive application ownership. Retain the verified database backup, matching installation marker, and backup evidence that the procedure creates. The upgrade checks prior-row preservation, SQLite integrity, foreign keys, expected ledger schema objects, and the migration list before reopening normal startup.

If the upgrade fails or the marker remains `Migrating`, stop normal startup and retain the database, marker, and evidence. The marker is a safety barrier. Keep it in place until the operator verifies the database and decides whether to complete recovery or restore. For rollback, obtain approval to restore the verified pre-upgrade database and its matching marker as a pair using the installation’s recovery procedure. Keep the failed database separately. Verify original identity, migration history, and integrity before running the matching pre-upgrade build. The ledger migration's downgrade is intentionally disabled.

Future migrations that rebuild the ledger table or Financial Years must recreate the corresponding ledger triggers explicitly. The EF model and snapshot identify those triggers, while their SQL bodies live in the migration.

## Pre-ledger invoice reconciliation

An issued invoice without an original ledger debit remains viewable using its finalized snapshot. Cancellation identifies it as pre-ledger and blocks a standalone credit. Where the issued snapshot matches the persisted invoice, use the invoice number, effective date, customer, financial year and frozen total as evidence. Reconcile that evidence with the prior books, any receipts or allocations, and external GST records. Record the reviewer, approval reference, basis, and source invoice ID in the reconciliation record.

Posting or importing a historical debit, changing an accepted opening basis, or recognizing historic receipts requires separate approval and a dedicated reconciliation operation. A legacy invoice amount alone is insufficient evidence of the outstanding balance. Phase 1 keeps these writes blocked. A customer statement with unresolved legacy invoice history shows posted movements and withholds authoritative balances.

## External GST status

GTS has no external cancellation integration. For invoices with a recorded E.R.N. or unresolved external status, complete the review in the applicable external workflow. The in-app cancellation is intended only for invoices the operator has verified were never registered or reported externally. The confirmation is audited.
