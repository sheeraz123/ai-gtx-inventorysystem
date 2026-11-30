# Customer Ledger Phase 3H.1–3H.3 readiness

The readiness review below records the earlier 23-migration baseline. The [formal Phase 3 closure](#phase-3h8-formal-closure) records the subsequent upgrade, release decisions, and final verified baseline. See the [Customer Ledger roadmap](customer-ledger-roadmap.md) for phase status.

This review covers the local Phase 3 source, the installed development database in read-only mode, and the dedicated maintenance source. No upgrade, recovery, printing, or business workflow was executed.

## Findings

| Severity | Finding | Resolution |
| --- | --- | --- |
| High | The existing dedicated maintenance route accepted only the Phase 2 receipt target. Ordinary startup rejected the pending Phase 3 chain and no reviewed maintenance route could apply it. | Added a separate command and exact compiled and applied migration checks. |
| High | Reusing the prior preservation path as-is would treat the five intended Phase 3 permission module inserts as unexpected data changes and lacked a Phase 3 final schema verifier. | Added exact code/name allowances and SQL-definition verification from the compiled migration sources. The gate verifies all protected existing row fingerprints and that new financial tables are empty. |
| Medium | Refund posting accepted a payment payload even though it posted from the saved preparation and returned idempotent success for the same token with changed inline data. | Posting now rejects inline payment payloads and requires a nonempty operation ID before processing or replay. |
| Medium | Backup metadata hashed the original marker bytes without separately hashing the written copy. | Verification now checks the written marker backup and rechecks both file hashes before completion. |
| Low | The history filter offered Card even though outgoing posting stores Card Refund. | The filter uses the posting mode registry. |
| Medium, open limitation | Very broad history searches still materialize matching parent and associated financial candidates before status sorting, totals and pagination. Lifecycle export holds all matching authorized rows. | Documented. The query batches child loads, and the operational recommendation is to scope broad exports by date or company customer. |
| Medium, open limitation | SQLite and the marker/evidence files cannot be committed together. A process loss can leave a Migrating marker and a partially advanced chain. An interruption between the Ready marker and durable completion receipt can leave completion evidence absent. | Database verification precedes Ready. A handled verification or receipt-writing failure leaves the installation blocked, with recovery evidence when it can be recorded. Compare the marker, exact migration history, backup and receipts before treating any interrupted upgrade as successful. Recovery requires separate authorization. |
| Critical | No critical defect identified in the reviewed source. | No runtime conclusion is implied. |

## Financial review and boundaries

Refund submissions freeze the request and receipt-specific funding, reserve in the service transaction, and use immutable decisions. Posting uses the saved preparation and checks both policies, including independent reapproval when required. The document number, posted refund, funding links, ledger recognition and document snapshot share the transaction. Outgoing cheque preparation does not recognize a payment. Clearance creates the ledger debit. Bounce and cancellation release unpaid funding. Return and non-cheque reversal restore only original assigned funding and create linked corrections. Cancelling a future-effective payment keeps the scheduled debit and same-date credit, while the earlier event controls operational release. Effective dates and actual UTC timestamps are separate.

Adjustment posting uses a directional permission, exact eligible default series and checked paise. Adjustment reversal commitments reduce only the original adjustment's reversible capacity. The reversal meets both approval policies, validates the current commitment and original, and posts the opposite ledger direction with no new official number. Cancellation can release an authorized unposted adjustment or reversal request after its year changes. Actual finance requires an open eligible year, and posted entries fix year boundaries. An unresolved refund hold, upcoming payment, or unrecognized outgoing cheque may block year closure under the refund guard. Cross-year correction guards retain the original ledger entry.

The source paths reviewed were CustomerLedgerStore, CustomerAllocationStore, CustomerReceiptReversalStore, CustomerChequeStore, CustomerRefundStore, CustomerRefundWorkflow, RefundDisbursementStore, RefundCorrectionStore, RefundSourceAccounting, CustomerAdjustmentStore, AdjustmentReversalStore, ReceiptHistoryStore and RefundAdjustmentHistoryStore, together with sales finalization and cancellation, numbering, the settings and permission catalog, and document rendering and export. Incoming recognition, allocations and receipt corrections retain the existing source checks. Existing invoice snapshots and issued numbers are protected by whole-table fingerprints. Legacy issued invoices without recognized ledger entries remain unresolved, and authoritative balances remain unavailable at affected dates. History and export do not substitute document totals for those balances. Statement has no standalone export in the reviewed WPF source.

| Measure | Contract for Phase 4 |
| --- | --- |
| Authoritative customer ledger balance | Signed effective ledger events and eligible opening history through the requested date. Missing legacy recognition suppresses authoritative balances. |
| Invoice-specific outstanding | Eligible, effectively recognized invoice debit less net effective allocations. Adjustments and refunds do not change invoice allocations on their own. |
| Historical unallocated receipt advance | Receipt or incoming-cheque recognition less effective incoming reversals and net allocations at the selected historical date. |
| Operational refundable advance | Currently available receipt funding after operational holds, consumed refund funding and eligible release or restoration. |
| Refund funding encumbrances | Source-specific claimed funding remaining after converting recognized portions or releasing them. The same paise must not be deducted both as held and consumed. |
| Adjustment reversal commitments | Submitted unposted claims against one adjustment. They do not reduce receipt advance or invoice outstanding. |

Application permission guards run before the relevant workflow and retry lookups, SQLite uniqueness and trigger controls back the writes, and higher-risk competing writes are revalidated when retried. Local source does not establish concurrency or end-to-end financial behavior under load. History reads authorize parent documents and mask instruments. Print/PDF requests, exports and sharing preparation have service checks and audit evidence of preparation. Original copies require the stored identity. Current copies retain original values and show subsequent lifecycle. XLSX writes text as text and CSV quotes and protects formula-like values. No automatic external delivery is present.

### Outgoing duplicate instruments

Within one company, the outgoing noncash key is SHA-256 of the UTF-8 JSON string array containing `OUTGOING_REFUND`, mode, normalized account and normalized instrument. Normalization uses Unicode Form KC, retains letters and digits and uppercases invariantly. Cheques use the cheque number. Bank transfer, UPI and Card Refund use the outgoing instrument reference. Cash has no key. The unique filtered index applies across customers and years, retaining the original key after bounce, cancellation, return or reversal. Incoming receipts retain their separate existing protection. Legitimate reuse can be blocked and there is no override. Explicit acceptance of this outgoing limitation is still required.

## Migration and schema review

| Migration | Intermediate change |
| --- | --- |
| `20261125000100_CustomerAdvanceRefundFoundation` | Refund drafts, funding, reservations and source guards |
| `20261125000200_CustomerRefundApproval` | Decisions, freeze rules and year-close protection |
| `20261125000300_CustomerRefundPosting` | Rebuilds five tables. RefundPayment is a positive debit with null original and cutoff. Preparation, reapproval, posted identity and payment funding are added. |
| `20261125000400_CustomerRefundChequeReversals` | Rebuilds seven tables. Adds correction events, restoration records, refund reversal and future cancellation sources. Partial index permits multiple refund reversals while retaining existing exclusions. |
| `20261125000500_CustomerFinancialAdjustments` | Rebuilds nine tables. Adds debit and credit adjustment branches, documents and decisions. |
| `20261125000600_CustomerAdjustmentReversals` | Rebuilds nine tables. Adds opposite linked adjustment reversals and the commitment view. Partial index excludes only the new adjustment reversal sources in addition to prior exclusions. |
| `20261125000700_RefundAdjustmentDocumentIdentity` | Adds immutable posting snapshots, a module and date indexes. No financial table rebuild. |

Each copied table has explicit projections, count comparison and both EXCEPT directions before archive removal. Dependency order removes dependent archives first and deletes old reversal children before dropping self-referencing archives. Source inspection found no surviving external schema references to the renamed tables outside the planned rebuild operations. Intermediate guards enforce foreign keys and integrity. Final ledger source CHECK and reversal predicate match the live EF mapping and model snapshot. The final verification inventory is derived by tracking CREATE and DROP statements in the compiled migration chain. It checks 21 touched table definitions, both views, and the corresponding calculated index and trigger inventory, including canonical restrictive and deferred relationships, financial predicates and immutable-record guards, rather than accepting object names alone.

Phase 3 migrations use EF SQL operations without transaction suppression. Phase 3 does not use the separate foreign-key-disabling numbering rebuild path. No whole-chain recovery guarantee is asserted. On failure the installed database might contain previously committed changes, so retain the backup and evaluate the actual applied history. Schema and preservation verification after migration are additional completion gates.

## Controlled maintenance

The operation accepts the installed development path and installation identity below, requires Ready, compares all 23 applied IDs and the complete compiled 30-ID chain, runs health checks, and enters the existing machine-wide mutex and operation-draining path. Its confirmation lists the seven migrations and defaults to No. Ordinary startup cannot apply the Phase 3 migrations. The underlying Phase 2 receipt route still targets its own terminal migration.

The backup uses SQLite BackupDatabase so committed WAL data is captured. It verifies database and marker hashes, database checks, migration history and all baseline table fingerprints before mutation. It rechecks the live baseline immediately before writing Migrating. The only expected existing-row exceptions are new Modules rows for customer-refund, customer-refund-instruments, customer-adjustment, customer-adjustment-reversal and refund-adjustment-history. Their exact display names are checked and all existing role grants and overrides stay protected. New permission definitions use the existing catalog actions and module codes without adding grants. The final check verifies all baseline tables, requires newly created financial tables to remain empty, compares exact final history, and verifies the schema and backup again before returning Ready. Completion and failure receipts preserve diagnostics, backup location and hashes. Success exits maintenance without loading the login shell.

Proposed command for separate authorization only:

```powershell
& 'D:\Projects\ai-gtx-inventorysystem\Billing-System\.local\graftex-customer-receipts\bin\GTS.Billing.Presentation.Wpf\release\GTS.Billing.Presentation.Wpf.exe' --upgrade-customer-refund-adjustments --expected-database 'D:\Projects\ai-gtx-inventorysystem\Billing-System\GTSBilling.Development.db' --installation-id '76377c3a-9fd7-476a-ab20-1e5af109f89b'
```

## Actual baseline

The installed database identity and marker match the proposed target. It is Ready with all 23 migrations through `20261124000800_ReceiptDocumentIdentity`, SQLite integrity ok, zero foreign-key violations and seven pending Phase 3 migrations. Counts include 2 companies, 14 customers, 2 financial years, 3 users, 1 role, 39 role permissions, 2 user role links, 3 company access links, no user overrides, 36 setting overrides, 19 modules, 22 sales invoices including 17 issued and 5 drafts, 17 snapshots, 17 issued-number rows, 3 numbering series, 2 counters, 14 opening-balance drafts, zero ledger entries, zero Phase 2 financial rows and 616 audit rows. Phase 3 tables are not present.

Footwear Demo tax invoice series FW-DEMO has next counter 7. GRAFTEX INDIA tax invoice series 2026-27 has next counter 12 and is active but not marked default. GRAFTEX INDIA receipt series CR is active/default with no initialized counter and first available CR/2026-27/00001. The previous inspected Phase 3G values and protected fingerprints matched. These checks consumed no numbers.

## Verification and next authorization

The shipping application graph was compiled in Debug and Release. The full solution also lists the prohibited test project. No test assets were restored and no tests were run. Live financial workflows, SQLite migration execution, WPF, PDF and printer integration remain runtime-unverified.

Separate authorization is required before the controlled upgrade. The outgoing duplicate-instrument limitation still needs explicit acceptance. Actual number-series configuration, recovery, or legacy reconciliation each require separate authorization.

## Phase 3H.8 formal closure

Customer Ledger Phase 3, Advance Refunds and Debit/Credit Adjustments, is **CLOSED** with the accepted release constraints below. Phase 4, Outstanding and Ageing, is next and requires separate authorization to begin.

### Implemented scope

- **Advance refunds** support requests, receipt-specific refundable advance calculation, funding selection, reservations and release, financial approval policies, multi-mode payment preparation, effective-date handling, pending cheque lifecycle, and payment reversals.
- **Debit and credit adjustments** support non-GST entries, approval and reversal workflows, and linked immutable ledger postings. Refunds and adjustments use official numbering, with original posting and current-status document copies, history, print and PDF output, and CSV and XLSX export.
- **Outgoing payment identity** supports company-scoped canonical accounts, aliases, external transaction claims, hard duplicate prevention, durable operation identity, posting status recovery, and masked outgoing payment history. Existing company, financial-year, and permission safeguards apply.

### Previously verified development baseline

The Phase 3H.7.5 upgrade verification and Phase 3H.7.6 preservation inspection established the following baseline. Phase 3H.8 did not reopen the database.

| Item | Verified result |
| --- | --- |
| Database | `GTSBilling.Development.db` |
| Installation ID | `76377c3a-9fd7-476a-ab20-1e5af109f89b` |
| Installation state and mode | Ready, PlaintextDevelopment |
| Migration history | 31 applied, zero pending. Latest is `20261125000800_OutgoingRefundPaymentIdentity`. |
| SQLite checks | Integrity `ok`, zero foreign-key violations |
| Outgoing identity schema | All 22 expected objects verified. Accounts, aliases, claims, and reviews remain empty. |
| Financial and policy preservation | Financial records and existing approval settings preserved. All 81 protected table fingerprints accounted for. Of these, 79 matched after accounting for the authorized permission catalog addition. |
| Sign-in differences | All 631 pre-existing audit rows preserved. One `LoginSucceeded` event was added. Only `LastSuccessfulLoginUtc` and `Version` changed on the corresponding user record. |
| Numbering | Six series, two counters, and seventeen issued document numbers preserved. No official numbers were consumed during final inspection. |

Previously verified next available numbers are `RF/2026-27/00001`, `DA/2026-27/00001`, and `CA/2026-27/00001`.

The successful outgoing identity upgrade evidence remains under `.local/database-upgrades/20261128-061328-0f1531f98efd4d449eaf30a15613ca76/` in the Billing-System directory. It includes [verified-backup.json](../.local/database-upgrades/20261128-061328-0f1531f98efd4d449eaf30a15613ca76/verified-backup.json), [before-upgrade.db](../.local/database-upgrades/20261128-061328-0f1531f98efd4d449eaf30a15613ca76/before-upgrade.db), and [completed-upgrade.json](../.local/database-upgrades/20261128-061328-0f1531f98efd4d449eaf30a15613ca76/completed-upgrade.json). Earlier Phase 2 and Phase 3 upgrade, failure, and recovery evidence was left in place.

### Accepted release limitations

The user explicitly accepted both conservative limits for this release:

1. Identical electronic transaction IDs across issuer or account namespaces may block otherwise legitimate payments.
2. Unresolved historical cheque identity may block otherwise legitimate new cheques.

Hard duplicate protection remains non-overridable. Ambiguous payment matches remain fail-closed. No manual override is authorized. These accepted constraints do not block closure.

### Deferred enhancements and UI polish

Deferred work includes native codec compilation, the isolated evidence validation worker, financial evidence attachments, controlled evidence payload storage, evidence-dependent v4 review, related SQLCipher infrastructure, AppContainer provisioning, native worker signing and deployment, and advanced evidence-based ambiguity resolution. Preserve the installed toolchain, verified source archives, and existing architecture documentation. Resuming these workstreams requires separate authorization.

Two non-blocking UI polish items remain. Display the company name in Outgoing Payment Accounts instead of the internal company ID, and replace technical headings such as `MaskedLabel` and `BankLinked` with user-facing labels.

### Verification boundaries

The accepted live WPF inspection covered Advance Refunds, Debit/Credit Adjustments, the refund, adjustment, and reversal approval queues, Outgoing Payment Accounts, and Refund & Adjustment History in the existing GRAFTEX INDIA session. The history refresh showed no matching posted documents. Latest shipping Debug and Release builds each succeeded with zero warnings and zero errors.

Populated refund funding and payment preparation, actual duplicate and ambiguity messages, financial approval decisions, cheque lifecycle, posting and reversals, original and current document copies, printing and exports, current-session company policy settings, and permission visibility under other roles remain runtime-unverified. The inspection was non-mutating. No functional testing was performed and no production certification is claimed.
