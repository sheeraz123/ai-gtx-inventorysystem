# Customer Ledger Phase 5 closure

**Customer Ledger Dashboard is closed with documented limitations.** Financial Year Closing is next for architecture review. [Customer Ledger roadmap](customer-ledger-roadmap.md)

| Stage | Outcome |
| --- | --- |
| 5A | Architecture and financial definitions |
| 5B | Core financial services |
| 5C | WPF Dashboard and authorized navigation |
| 5D | Consolidated financial safety and source review |
| 5E.1 | Inspection stopped when preservation verification found intervening financial changes |
| 5E.1A | Read-only reconciliation identified the invoice, ledger recognition, numbering and audit changes |
| 5E.1B | Explicit user authorization established the accepted baseline. Resumed WPF inspection and read-only preservation verification passed. |
| 5E.2 | Formal documentation closure |

## Implemented functionality and financial architecture

- The dedicated page opens via **Transactions → Customer Ledger → Dashboard**. The general application Dashboard is separate. The Customer Ledger Dashboard supports active-company and optional customer scope, all invoice-origin years, persistent completeness warnings, manual refresh, a UTC observation timestamp, authorized quick links, and loading, empty, unavailable and error states.
- The shared Phase 4 Outstanding and Ageing projection supplies invoice and overdue receivables, six ageing categories with amounts and counts, and historical receipt advance. Calculations use checked integer paise. Ageing uses immutable issued due dates, keeps unknown dates separate, and places invoices due today in 0–30 days while excluding their amounts from overdue. Known subtotals remain visible alongside unavailable authoritative totals.
- Gross recognized incoming receipts, receipt reversals, cleared-cheque returns and signed net incoming movement are reported separately. Pending incoming cheques are aggregated over the full eligible population and excluded from recognized receipts. Historical unallocated receipt advance, current refundable availability and current refund encumbrances are separate measures. Customer debit and credit totals are shown separately from the net ledger position.
- Each refresh uses one deferred read-only SQLite transaction, one captured local business date and a separate UTC observation timestamp. Recent activity separates effective date from actual posting UTC and shows up to 25 authorized movements. Phase 5 reuses the existing financial posting engine and requires no migration or new permission module.

## Authorization and Phase 5D corrections

Dashboard viewing requires both `CustomerLedger.View` and `CustomerLedger.ViewFinancials`, with validation of the active company and any selected customer. Recent activity applies source-specific authorization before the 25-row limit and excludes private payment information. Quick links enforce destination-specific permissions. Report output and financial mutations remain subject to their own permissions, including `CustomerLedger.OutputOutstanding` for Phase 4 output. No new role grants or installed permission assignments were made.

| File and method | Defect and correction |
| --- | --- |
| `CustomerLedgerDashboardStore.cs` · `IncomingAsync` | Starting from ledger rows could omit eligible payment, reversal or cheque events with missing ledger counterparts. Bidirectional validation and an explicit cheque-clearance left join detect unresolved links and make complete amounts unavailable. |
| `CustomerLedgerDashboard.cs` · `NavigateFromDashboard` | Changing a destination financial date could leave old rows visible. Navigation clears affected Statement or history rows when the date changes, preserves applicable customer and financial-year selections, and leaves destination refresh to the user. |

Existing financial workflows and Phase 4 report behavior were preserved.

## Intervening invoice and baseline acceptance

The initial inspection stopped on an unexpected financial fingerprint change. Read-only reconciliation identified one issued invoice, `2026-27/00012`, for SPORTS INDIA in GRAFTEX INDIA, financial year DEMO-26-27. Its invoice date and ledger effective date were 28 November 2026. The amount was ₹1,120.00 and the issued due date was absent. Finalization and ledger posting occurred at `2026-11-28 10:57:28.7729198 UTC`. The invoice had one immutable issued snapshot, one official number issuance and exactly one linked Invoice ledger debit of ₹1,120.00 with zero credit. The Graftex next invoice counter advanced from 12 to 13. Reconciliation found no duplicate recognition or unrelated financial change.

> I explicitly confirm that I authorized the creation and finalization of invoice 2026-27/00012 for SPORTS INDIA at ₹1,120.00, including the linked ledger debit and numbering advancement. Accept this reconciled activity in the updated preservation baseline.

The authorization is limited to this reconciled activity. Baseline acceptance was an evidence decision. No rollback, recovery, cancellation or corrective posting was performed.

## Final live WPF observations

The reviewed Release application opened the Customer Ledger Dashboard in the existing GRAFTEX INDIA session. Super Admin was expected and the visible session role label was unverified. Business date was 28 November 2026, with all customers and all invoice origin years in scope. The first observation was 13:09:32 UTC. One ordinary refresh updated it to 13:11:27 UTC with the same values and completeness indicators. No initialization or query error appeared.

| Primary card | Observed result |
| --- | --- |
| Invoice receivables | Known ₹1,120.00 across one open invoice. Complete amount unavailable. |
| Overdue receivables | Known ₹0.00 across zero known overdue invoices. Complete amount unavailable. |
| Today's gross recognized receipts | ₹0.00, zero recognition lines and zero receipt documents |
| Pending incoming cheques | ₹0.00, zero pending instruments |
| Historical unallocated receipt advance | ₹0.00 |
| Net customer ledger position | Known ₹0.00. Authoritative amount unavailable, with one unavailable customer balance. |

The persistent warning identified one affected customer and eleven affected legacy invoices in Graftex, plus one known open invoice with an unknown due date. Expanded details showed ₹0.00 each for receipt reversals, cleared-cheque returns, signed net incoming movement, historical unallocated advance, current refundable availability and current refund encumbrances. Complete customer debit, credit and net positions each showed unavailable with a known subtotal of ₹0.00.

| Ageing category | Known amount | Invoice count |
| --- | ---: | ---: |
| Not yet due | ₹0.00 | 0 |
| 0–30 days | ₹0.00 | 0 |
| 31–60 days | ₹0.00 | 0 |
| 61–90 days | ₹0.00 | 0 |
| 90+ days, starting at 91 | ₹0.00 | 0 |
| Unknown due date | ₹1,120.00 | 1 |

The screen showed ₹0.00 due today in the 0–30 bucket, excluded from overdue. Recent activity showed one SPORTS INDIA invoice recognition, reference `2026-27/00012`, effective 28 November 2026, with a displayed posting time of 10:57:28 UTC and a debit of ₹1,120.00.

### Layout and navigation

Cards wrapped at normal window size. Inner scrolling kept the summary accessible and the completeness warning visible. Details expanded and collapsed while recent activity retained a bounded viewport. Maximizing exposed all six cards and quick links across the screen. The compact normal-window summary viewport, activity row tight against the bottom edge and singular/plural wording were accepted for future UI polish.

All six quick links opened their destinations. Outstanding and Ageing inherited the business date and all origin years. Customer Receipts opened with the business date and a blank form. Incoming Cheques opened on Pending. Ledger Statement left the financial year unselected. Receipt History and Refund & Adjustment History used the business date as the financial as-of date. Navigation returned to the Dashboard.

## Previously verified build and preservation evidence

All five shipping projects compiled in Debug and Release with zero warnings and zero errors in Phase 5D. The reviewed executable was `D:\Projects\ai-gtx-inventorysystem\Billing-System\.local\phase5d\Release\GTS.Billing.Presentation.Wpf.exe`.

| Item | Phase 5E.1B read-only result |
| --- | --- |
| Database | `D:\Projects\ai-gtx-inventorysystem\Billing-System\GTSBilling.Development.db` |
| Installation | `76377c3a-9fd7-476a-ab20-1e5af109f89b`, Ready, PlaintextDevelopment |
| Migrations | 31 applied in the expected order, zero pending. Latest `20261125000800_OutgoingRefundPaymentIdentity`. |
| SQLite | Integrity `ok`, zero foreign-key violations |
| Preservation | Identical pre- and post-inspection database SHA-256, `70088B209E89E693463768232A2BC7C82E6E150B6F0B3A74CA957EE36F59EA29` |
| Financial records | 23 invoices, comprising five drafts and 18 issued. 18 invoice snapshots, 18 issued-number records and one Customer Ledger entry. |
| Numbering | Six series, two counters. Graftex next invoice number 13, FW-DEMO next invoice number 7. |
| Outgoing identity | All four tables empty |
| Policies and permissions | Approval policies and permission assignments preserved |

All 81 protected fingerprints were accounted for. Against the live database, 74 matched after accounting for the authorized permission-catalog addition. The seven explained differences were `CustomerLedgerEntries`, `DocumentNumberLedger`, `InvoiceSnapshots`, `NumberCounters`, `SalesInvoices`, `AuditEvents` and `Users`. Audit records held at 643 before and after inspection. All 631 original backup audits were preserved, with eight authentication events and four invoice-related events added between the backup and the accepted baseline. No further audit activity or unexplained mutation was reported during inspection.

## Remaining limitations and deferred work

- Live query execution was observed on the development dataset with one recognized invoice. Populated receipt recognition, reversals, cheque returns, pending cheque lifecycle aggregation, historical allocations and reversals, refund funding and encumbrances, multi-row activity ordering and other-role authorization remain runtime-unverified.
- Broad scopes materialize outstanding candidates and issued snapshots. Posting-time ordering may require a company-wide sort. Large-company performance and memory use remain unmeasured. The existing Phase 4 report-output limitations and unresolved legacy invoice reconciliation remain. [Phase 4 closure](customer-ledger-phase4-readiness.md)
- Both conservative outgoing duplicate-instrument restrictions remain accepted. Identical electronic transaction IDs across issuer or account namespaces and ambiguous historical cheque identities can block otherwise legitimate payments. Hard duplicate protection is non-overridable and ambiguous outgoing identity resolution remains fail-closed. Advanced evidence-based resolution, native validator infrastructure and database encryption remain deferred.

Phase 5E.2 changed documentation only. No tests, builds, application launch or database access occurred during closure. The inspection covers the observed development dataset, and production certification remains outside its scope. Phase 6 has not started.
