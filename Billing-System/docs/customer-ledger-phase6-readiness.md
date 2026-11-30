# Customer Ledger Phase 6 readiness

Financial Year Closing is formally closed within the defined Customer Ledger scope. The consolidated review and upgrade preparation below describe the earlier Phase 6D checkpoint. The final accepted evidence is recorded under Phase 6E.5 formal closure.

## Consolidated source review

- Closing readiness retains source-to-ledger and ledger-to-source checks for openings, invoices, receipt and cheque events, refunds, adjustments and reversals. Allocation, funding, restoration and reservation checks distinguish historical effective-date balances from current operational capacity. Known subtotals remain available where supported. Unresolved legacy recognition, missing or contradictory evidence and material historical ordering ambiguity continue to block authoritative closing. The review corrected aggregate availability for an empty position population with unresolved integrity.
- Close and reopen recheck the current actor, trusted company and permissions inside a serialized write transaction. Close requires a year that has ended, no earlier open year, the current version, fresh readiness and acknowledgment of the exact warning set. Reopen requires a reason and proceeds newest closed year first. Exact authorized replay returns the original result. The legacy administrative route cannot bypass the formal commands. Financial-year operations do not post financial entries, consume official numbers or automatically select another year.
- The lifecycle transaction inserts customer positions first, stages the year update and matching audit, then inserts the immutable operation. The deferred parent foreign key prevents a commit with orphaned positions. The operation trigger validates the position count and complete paise totals. Replacement, modification, deletion and late position insertion protections preserve finalized snapshots. Formal history permanently protects the year identity, ownership and date range, including after reopening.
- Financial Year Master and the Customer Ledger shortcut share one closing interface. The UI displays the cutoff, preview date and business date separately, and distinguishes known subtotals from unavailable authoritative values. Refresh clears warning acknowledgment. Separate permissions and explicit confirmation govern close and reopen. The interface guards against duplicate submissions and stale company or permission scope, uses bounded and virtualized detail grids, and pages immutable history and customer positions without changing their frozen totals.

## Controlled upgrade preparation

The dedicated command is `--upgrade-financial-year-closing --expected-database <absolute path> --installation-id <GUID>`. The shipped global ownership lock is acquired before startup dispatch. The protected configured path must match the explicit approved path, `D:\Projects\ai-gtx-inventorysystem\Billing-System\GTSBilling.Development.db`, and the Ready marker and database must identify installation `76377c3a-9fd7-476a-ab20-1e5af109f89b` in PlaintextDevelopment mode.

The accepted baseline ends at `20261125000800_OutgoingRefundPaymentIdentity` with 31 migrations. The gate checks the complete ordered history and allows exactly `20261125000900_FinancialYearClosingHistory` to bring it to 32. The generic reviewed existing-installation upgrade list excludes this migration. The approved pending schema change is additive and contains no data backfill or permission addition.

Before a future upgrade the gate checks integrity, foreign keys and identity. The SQLite backup includes committed WAL content. It uses a unique evidence directory and verifies the backup against source table fingerprints, schema definitions, ordered migration IDs and product versions, and the installation marker. It records both backup hashes and writes `verified-backup.json` before entering maintenance state. The original state is checked again before migration.

Post-upgrade verification checks the two empty new tables, seven explicit indexes and nine triggers, including their DDL constraints and foreign keys. It compares the previous schema and all protected table fingerprints, verifies the original migration rows and exact new history, checks zero pending migrations, and rechecks integrity, foreign keys and backup hashes. Earlier permission assignments, audit records, financial-year settings and numbering remain protected by the captured evidence. The gate restores Ready after verification and writes `completed-upgrade.json`. On failure after entering maintenance, the gate preserves the backup, keeps normal startup blocked and attempts to write `failed-upgrade.json` with the stage, committed history, first pending migration and sanitized diagnostic information. Recovery requires separate authorization.

## Phase 6E gates and release limitations

The historical Phase 5E.1B baseline includes 23 invoices, 18 issued snapshots and number records, one ₹1,120.00 debit linked to SPORTS INDIA invoice `2026-27/00012`, six series, two counters, 643 audit records with all 631 original audits preserved, four empty outgoing identity tables, and no Phase 3 approval-policy overrides. Graftex and Demo Footwear Works next invoice numbers were 13 and 7. These figures are historical. A separately authorized pre-upgrade inspection must account for unexplained differences before any upgrade. Separately authorize migration execution and complete post-upgrade preservation verification and non-mutating WPF inspection before closure.

Uncertain submitted commands can be recovered in the current signed-in client session. Client-side recovery ends at sign-out or restart. Company-wide fingerprinting can invalidate readiness after other same-company financial activity. Large-company cost remains unmeasured. Conservative historical ordering and unresolved legacy recognition can block closing. Both accepted outgoing duplicate-instrument limitations remain, hard duplicate protection remains non-overridable, and ambiguous outgoing identity remains fail-closed. Advanced outgoing evidence resolution remains deferred.

Phase 6D provided source and compilation evidence. Phase 6E subsequently verified the controlled migration and inspected the live readiness and empty history screens.

## Phase 6E.5 formal closure

| Checkpoint | Accepted and closed scope |
| --- | --- |
| 6A | Financial Year Closing architecture |
| 6B | Financial integrity, immutable lifecycle persistence and transactional implementation |
| 6C | WPF integration |
| 6D | Consolidated source review, shipping compilation and controlled upgrade readiness |
| 6E.1 | Read-only database baseline verification |
| 6E.2 | Authorized controlled database migration |
| 6E.3 | Post-upgrade preservation verification |
| 6E.4.1 | Startup diagnosis |
| 6E.4.2 | Authorized resolution of the inaccessible process |
| 6E.4.3 | Final interactive WPF inspection |
| 6E.4 | Final non-mutating inspection acceptance |
| 6E.5 | Documentation and formal closure |

**Phase 6 is formally closed within the defined implementation scope.** Phase 6 and Phase 6E each reached 100% by defined checkpoint count.

### Source-reviewed architecture and safeguards

The year end determines the intended closing cutoff. Before year end, readiness is informational and uses the available calculation date. Historical financial positions and current operational commitments use separate dates. Missing or contradictory financial evidence, unresolved legacy recognition and materially ambiguous event ordering block authoritative closing. Reliable known subtotals remain visible.

Close and reopen use separate authorization. Close requires fresh readiness and explicit acknowledgment of applicable warnings. Reopen requires a reason. Chronological ordering and existing financial-year write restrictions apply. The serialized lifecycle transaction recomputes readiness and binds the operation identity to the authorized request. Exact authorized replay returns the existing operation result. Immutable closing revisions and customer positions survive reopening and permanently protect financial-year boundaries. Carry-forward uses existing ledger entries. Closing creates no synthetic opening balance, duplicate carry-forward entry or official document number. These safeguards were reviewed in source. The live inspection observed readiness, disabled actions and empty history.

### Controlled migration and startup resolution

The controlled upgrade applied `20261125000900_FinancialYearClosingHistory` to `D:/Projects/ai-gtx-inventorysystem/Billing-System/GTSBilling.Development.db`. Installation `76377c3a-9fd7-476a-ab20-1e5af109f89b` returned to Ready in PlaintextDevelopment mode, with 32 applied migrations and zero pending. All original 31 migration records and the existing schema and protected records were preserved. Verification confirmed all 18 additions: two financial-year history tables, seven explicit indexes and nine triggers. The permission catalog gained no entries. Both new tables were empty at upgrade verification and final inspection.

The evidence directory is `.local/database-upgrades/20261129-131538-983163ae6df1406e90ba5c15415c6a40/`. It contains the verified `before-upgrade.db`, `verified-backup.json` and `completed-upgrade.json`.

The original sandbox launch, PID 21496, ran as `HOME-PC\CodexSandboxOffline` in Windows session 1, the same session as the interactive desktop. Windows reported an untitled handle. The evidence established neither a crash or hang nor a precise window type, startup cause or source defect. The process was cleared under separate explicit user authorization, and post-termination preservation passed. The user then opened the reviewed Release executable from the interactive desktop and signed in to GRAFTEX INDIA.

### Final WPF inspection on 1 December 2026

The reviewed executable was `.local/phase6d/Release/GTS.Billing.Presentation.Wpf.exe`, PID 2252, Windows session 1. The window title was **Graftex India Billing System — Development Foundation** and the authenticated company was **GRAFTEX INDIA**. The Windows process account was unavailable and the screens displayed no role name.

Financial Year Master showed **DEMO-26-27**, **1 April 2026–31 March 2027**, **Open**, **Not current**, version **0**. Selecting the year enabled **Closing and history**. The Customer Ledger shortcut returned to Financial Year Master, where selecting the year opened the same dialog. The cutoff was **31 March 2027**, and the calculation and business dates were both **1 December 2026**. Readiness was first observed at **00:00:56 IST**.

The two mandatory blockers were missing ledger recognition for an issued invoice for SPORTS INDIA and the requirement for the business date to be after year end. Warnings and Information were empty. No draft warning appeared. Warning acknowledgment was unchecked and disabled. Carry-forward guidance explained that valid unpaid invoices and receipt advances carry forward through the existing ledger. Close Year, Reopen Year and Recover submitted result were visible and disabled. No lifecycle action was invoked.

| Displayed readiness measure | Observed value |
| --- | --- |
| Known invoice receivables | INR 1,120.00 |
| Authoritative totals | Unavailable |
| Current refundable advance and refund commitments | Unavailable |
| Separate current adjustment commitments | No value displayed |
| Customer positions | 11 grid rows |

SPORTS INDIA showed INR 1,120.00 in known invoices and INR 0.00 each for openings, non-GST adjustments and historical receipt advance. Its authoritative balance, invoice outstanding and reconciliation difference were Unavailable. Read-only database evidence independently confirmed 11 unrecognized issued invoices affecting one customer. The 11 grid rows count customer positions.

Immutable closing history showed **Open • No records**. Both grids were empty, both pagination control sets were disabled and no frozen totals appeared. Normal and maximized views kept the scope, summary, bounded grids and bottom actions visible, with no blocking clipping observed. Deferred presentation observations include compact headings such as `KnownInvoices` and `ReceiptAdvance`, the legacy blocker omitting the affected invoice count, and the absence of a separate current adjustment commitment value and role label. Populated warning and draft warning behavior could not be observed.

### Last verified database preservation baseline

At final inspection the installation was Ready in PlaintextDevelopment, with 32 applied migrations, zero pending, SQLite integrity `ok`, zero foreign-key violations and no observed WAL or rollback journal. Of the 85 protected fingerprints, 83 matched exactly. `AuditEvents` and `Users` differed only through routine authentication. All 644 prior audits, including the 631 original records, were preserved. The latest accepted count is **647 audit records**. The three additions on 30 November 2026 were `LoginSucceeded` at 12:49:59 IST, `Logout` at 23:57:57 IST and `LoginSucceeded` at 23:58:43 IST. Only the affected user’s last successful login timestamp and version changed, from version 109 to 111.

| SHA-256 observation | Hash |
| --- | --- |
| Database after controlled process termination | `C2D822A61C54918537D48C72FFAAB5BC981BB67ABF12B0ED933E764754F6FDAA` |
| Database before reviewed launch | `616FF99853C30BA8DA5B78B51E397F1C708D285B3842848354B99186D9EC3FA3` |
| Database after final inspection | `C768EB1B4A20FF4F7EC30F7DC91BB3DEBC750AEFDA139CDB6F1B8705B6B48DA5` |
| Installation marker throughout | `EA41B447775BE30E1F3BBE5E615C6DCD3A3E0210FB73506A125BB14AE0EA43C2` |

The observed physical database hash changed with authentication. The preserved financial baseline was two companies, 14 customers, two open financial years with unchanged boundaries, versions and current-year designations, 23 sales invoices (18 issued and five drafts), 18 immutable invoice snapshots, 18 issued-number records, one INR 1,120.00 ledger debit for GRAFTEX INDIA / SPORTS INDIA invoice `2026-27/00012`, six numbering series and two counters. Both `FinancialYearLifecycleOperations` and `FinancialYearClosingPositions` had zero rows. Graftex and Demo Footwear Works next invoice sequences remained 13 and 7, with CR, RF, DA and CA uninitialized. The receipt, cheque, allocation, refund, adjustment and four outgoing payment identity tables remained empty, with zero Phase 3 approval-policy overrides. No financial postings, official numbers, permission changes or configuration changes were observed during inspection. These are the last verified values. Phase 6E.5 did not open the installed database.

### Retained release limitations

- Unresolved legacy recognition and materially ambiguous historical ordering can block authoritative financial positions. Company-wide readiness fingerprints may invalidate a preview after same-company activity. Large-company performance remains unmeasured.
- Uncertain-result client recovery is limited to the current signed-in session and unavailable after sign-out or restart.
- The accepted conservative protections may reject identical electronic transaction IDs across issuer or account namespaces and may reject new cheques when historical identity is ambiguous. Ambiguous outgoing payments fail closed and hard duplicate protection has no manual override. Controlled evidence, native evidence infrastructure and advanced resolution remain deferred.
- Actual closing and reopening, transactional enforcement, populated immutable history, warning acknowledgment, populated warnings and other-role authorization remain runtime-unverified. The Phase 1–5 populated receipt, cheque, allocation, refund, adjustment and reporting limitations continue to apply, including the recorded print, PDF, CSV and XLSX runtime limitations.
- PlaintextDevelopment and formal milestone closure provide no production security certification. Unresolved legacy records remain unreconciled.
