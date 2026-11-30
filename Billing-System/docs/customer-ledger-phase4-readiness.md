# Customer Ledger Phase 4 closure

**Outstanding and Ageing is closed with documented limitations.** Phase 5, Customer Ledger Dashboard, is next. [Customer Ledger roadmap](customer-ledger-roadmap.md)

| Stage | Completed work |
| --- | --- |
| 4A | Architecture and source review |
| 4B | Outstanding and Ageing calculation services |
| 4C | WPF interface and report outputs |
| 4D | Consolidated financial safety and authorization review |
| 4E.1 | Initial non-mutating inspection and layout blocker identification |
| 4E.2 | Targeted WPF layout correction |
| 4E.3 | Repeat inspection and read-only database preservation verification |
| 4E.4 | Formal documentation closure |

## Implemented functionality and financial architecture

- Customer and invoice views report effective as-of balances across all invoice-origin years by default, with an optional origin-year filter. The UI includes six financial summary cards, ageing amounts and invoice counts, search, sorting, pagination, customer-to-invoice drill-down, and authorized read-only invoice navigation.
- Calculations use checked integer paise and reconstruct invoice receivables from recognized events, linked effective cancellations, and net effective allocations and releases. Issued document values remain separate. Ageing uses immutable issued due dates. Missing due dates remain separate, and invoices due today enter the 0–30 bucket while contributing zero to overdue totals. Posted openings and non-invoice adjustments are shown separately and have no assigned invoice ageing dates.
- Historical receipt-specific unallocated advance is separate from current operational refundable advance and refund encumbrances. All-origin ledger reconciliation remains distinct from origin-year-filtered invoice results. Incomplete legacy history exposes affected records and known subtotals, with authoritative amounts shown as unavailable. Later-recorded backdated entries may restate earlier effective-date reports.
- Screen and output projections use consistent read-only SQLite snapshots. Print preview, printing, Windows PDF printer output, CSV and XLSX are implemented. Complete outputs use all filtered rows. No persistent reporting cache, parallel ledger, or new migration was required.

## Authorization and consolidated corrections

Viewing requires `CustomerLedger.View` and `CustomerLedger.ViewFinancials`. Report output also requires `CustomerLedger.OutputOutstanding`, mapped to the existing schema-supported `customer-ledger / Backup` action slot. The source review found no catalog collision. No automatic regular-role grants or installed assignments were added. Full invoice navigation uses the existing Sales Invoice view permissions. Authorization under other roles remains runtime-unverified.

- The Phase 4D projection excluded recognition sources affected by invalid allocation or receipt-reversal links from known historical advance subtotals. Current capacity validation also checks applicable issued-invoice links.
- Customer report rows now expose complete amounts, affected invoice counts, and applicable unclassified ledger source names. Customer-to-invoice drill-down cancels pending customer lookup before changing the picker selection.
- Existing financial posting and allocation rules were preserved.

## Layout correction and live observations

The Phase 4E.1 inspection found that the top-docked stack consumed available report height, hiding customer and invoice grids and clipping ageing categories and the count grid. Phase 4E.2 changed only `CustomerLedgerOutstanding.cs`. The compact bounded header scrolls independently of the results viewport, the summary cards wrap, and the incomplete-history warning remains visible. Pagination and drill-down occupy a separate bottom row. Reconciliation and optional ageing bars are collapsible. The results grid independently scrolls through detail rows and the ageing amount and count columns.

Phase 4E.3 confirmed ordinary visual access in the normal and maximized windows. No material layout blocker remained in the inspected layouts. In the GRAFTEX INDIA Super Admin session the report displayed one affected customer and eleven affected invoices. Known invoice receivables were ₹0.00. Complete invoice receivables and the authoritative customer ledger balance were unavailable. Legacy invoice `2026-27/00002` showed an issued value of ₹1,120.00, an unknown due date, and unavailable recognized amounts. Zero known receivables does not establish that unresolved legacy invoices are settled. No legacy financial reconciliation was performed.

## Previously verified build and preservation evidence

All five shipping projects compiled in Debug and Release, each with zero warnings and zero errors. The corrected Release executable is `D:\Projects\ai-gtx-inventorysystem\Billing-System\.local\phase4e2\Release\GTS.Billing.Presentation.Wpf.exe`.

| Item | Phase 4E.3 read-only result |
| --- | --- |
| Installation | `76377c3a-9fd7-476a-ab20-1e5af109f89b`, Ready, PlaintextDevelopment |
| Migrations | Exact ordered history of 31 applied, zero pending. Latest `20261125000800_OutgoingRefundPaymentIdentity`. |
| SQLite | Integrity `ok`, zero foreign-key violations |
| Protected data | All 81 fingerprints accounted for. Financial records, approval policies, and permission assignments preserved. All four outgoing identity tables empty. |
| Numbering | Six series, two counters, seventeen issued numbers |
| Audit and user metadata | All 631 original backup audit rows preserved. Audit count was 635 before and after final inspection, one sign-in higher than Phase 4E.1. Only `LastSuccessfulLoginUtc` and `Version` changed on the corresponding user record. No unexplained mutations. |

These are previously observed results. Phase 4E.4 did not reopen the database, create another backup, or repeat the build or inspection. [Verified backup manifest](../.local/database-upgrades/20261128-061328-0f1531f98efd4d449eaf30a15613ca76/verified-backup.json) · [Upgrade completion receipt](../.local/database-upgrades/20261128-061328-0f1531f98efd4d449eaf30a15613ca76/completed-upgrade.json)

## Remaining limitations

- Populated financial correctness, historical allocation and reversal behavior, viewer pagination, print preview, printing, PDF, actual CSV and XLSX generation, and other-role authorization remain runtime-unverified. PDF depends on an available Windows PDF printer. CSV imports may need invoice identifiers treated as text to display leading zeros.
- Large-company query performance and memory usage are unmeasured. Broad queries materialize company-scoped candidates before pagination, and complete outputs hold all matching rows.
- Some longer headings and customer names truncate at default widths. Resizable columns and horizontal scrolling remain available. This is a minor UI polish item.
- Unresolved legacy history can still limit authoritative balances. The accepted cross-issuer electronic ID and historical cheque ambiguity restrictions remain in force. Hard duplicate protection remains non-overridable, and ambiguous outgoing identity resolution remains fail-closed. Advanced evidence infrastructure, native codecs, the validation worker, protected evidence storage, SQLCipher, and related deployment remain deferred. [Phase 3 accepted limitations](customer-ledger-phase3h-readiness.md#accepted-release-limitations)

No functional testing or production certification is claimed. Phase 5 has not started.
