# Customer Import readiness and deployment closure

**Phases 1A.1 through 1I are formally closed at their defined checkpoint scopes. Phase 1J is pending separate authorization. Overall progress is 9 of 10 major checkpoints (90%).** Customer Ledger Phases 1–6 remain formally closed.

Phase 1H reviewed the source and prepared controlled maintenance. The inventory below records that source review. The Phase 1I closure section records subsequent deployment and inspection findings.

## Implementation inventory and findings

| Layer | Files under Billing-System/src | Static review |
| --- | --- | --- |
| Application | ImportSource.cs, LegacyCustomerSource.cs, LegacyCustomerConsolidation.cs | ImportReadLimits bounds file, archive, worksheet, row, cell, and decoded content. Normalize validates headers and excludes financial and unsupported inputs. Build groups by stable namespace, company and customer, selects the latest validated year, and carries diagnostics, source references and fingerprint-bound resolutions. Row order and t_date carry no chronology. |
| Infrastructure | ImportSourceReader.cs | ReadAsync hashes the parsed bytes. CSV uses strict UTF-8 with quoted fields and escaped quotes. XLSX validates package paths and expansion, prohibits DTDs and external XML resolution, and marks formulas without consulting calculated results. Numeric XLSX identifiers require correction as text. Diagnostics omit raw field values. |
| Application and infrastructure | CustomerImportPreview.cs, CustomerImportDestinationMatching.cs, CustomerImportDestinationReader.cs | PreviewAsync and ReadInTransactionAsync use explicitly authorized company-scoped snapshots. Build checks mapping, GSTIN, code, contradictory identity, shared tax evidence, inactive customers, many-to-one matches, code collisions, and eligible children. Three-way comparison uses accepted source and destination fingerprints. Rejected decisions require review. Existing identity, code and status are protected. |
| Domain and infrastructure | CustomerImportHistory.cs, CustomerImportSchema.cs, BillingDbContext.cs, BillingDbContextModelSnapshot.cs, 20261201000100_CustomerImportHistory.cs | Runtime and snapshot share ConfigureV1. Four tables, 16 explicit indexes, 12 triggers, one Modules row. Composite foreign keys and restrictive references protect company scope and historic links. Triggers protect mapping identity and year, append-only baselines, terminal batches, audited immutable outcomes and reconciled counts. Down rejects destructive downgrade. |
| Application and infrastructure | CustomerImportExecution.cs, CustomerImportExecutor.cs, CustomerImportMasterWrites.cs, CustomerStore.cs, CustomerRules.cs, CustomerLedgerStore.cs | ExecuteAsync reparses verified evidence, acquires the SQLite writer before authoritative preview, enforces actor, company and permissions, validates proposals and versions, and holds all stages in one transaction. Save order is pending batch, customer changes with audit-linked outcome rows, completion audit and terminal batch, mappings, then baselines. Audit and customer dependencies are modeled as EF foreign keys. Mapping triggers require a completed batch and baselines require matching accepted mappings. The outer commit follows all saves. |
| Application and infrastructure | CustomerImportHistoryQueries.cs, CustomerImportHistoryReader.cs, CustomerImportWorkspace.cs, CustomerImportWorkspaceReader.cs, PermissionCatalog.cs, SecurityAdministrationStore.cs | History and export enforce company access and separate capabilities. Counts precede pagination. Lookup uses company and original actor, returns committed evidence only, and performs no write. Export includes filtered selected persisted outcomes with spreadsheet formula escaping. Role save gates import capabilities on the migration and catalog row. |
| WPF | CustomerImportView.cs, CustomerImportView.Source.cs, CustomerImportView.Destination.cs, CustomerImportView.Results.cs, MainWindow.xaml, MainWindow.xaml.cs, Navigation.cs, App.xaml.cs | Existing shell and styles host permission-aware destinations and six stages. Explicit company selection, generation checks, downstream invalidation, virtualized bounded grids, fixed actions and duplicate submission protections are present in source. Normal and maximized visual behavior and keyboard interaction remain unverified. |
| Maintenance | Program.cs, GlobalInstanceLock.cs, DevelopmentDatabase.cs, DevelopmentDatabaseMaintenance.cs, DatabasePreservation.cs, Phase3SchemaVerification.cs, App.xaml.cs | The maintenance branch precedes normal service startup. The shipped global mutex covers the process lifetime. The dedicated command gates the exact migration, records backup and journal evidence, and verifies schema and protected records before restoring Ready. |

### Financial boundaries

Only a newly inserted customer initializes one mandatory opening-balance draft in the same transaction. CustomerStore.NewOpeningDraft leaves it zero, Zero, unposted and without an as-of date or financial year. Update and Unchanged preserve existing drafts. Missing, duplicate or inconsistent existing drafts block the selected batch. Existing Customer Master detail and editor continue to load the required draft. Invoice customer selection still uses active Customer Master records. Draft creation is separate from Customer Ledger posting. amtdr and amtcr are excluded from writable models. No invoice, receipt, ledger, inventory, numbering, closing, or GST transaction write path is called.

### Permissions and privacy

The stored module is customer-import. View maps to View, Insert to Create, Update to Edit, Resolve to ManageSettings, ViewHistory to ViewReports, and ExportValidation to Export. Customer.View is required for scope access, Customer.Create for inserts, and Customer.Edit plus CustomerImport.Update for updates and Unchanged acceptance including metadata-only changes. The usual Super Admin rule applies. No regular-role grants are seeded. Startup verification requires the approved migration chain before operational access. The schema migration inserts only the catalog entry.

Source review displays personal values to authorized operators. Raw row data is session-local. History records legacy identifiers, file names, row locations, categories, evidence hashes and changed field names. These are still sensitive; restrict access to exported files and plaintext backup folders. CSV consumers should import identifiers as text. Validation CSV covers selected persisted outcomes only.

### Batches and recovery

At most 100 selected identities are allowed in each atomic batch. Explicit exclusions account for all other identities and invalid rows. Reviewed skips and batch exclusions are identified separately. Repeated exclusions in separate receipts are per-operation counts; session progress tracks distinct completed selected identities. Each additional batch needs its own approval and operation ID. Destination evidence and same-year reviews are revalidated. Runtime duration and memory use remain unmeasured.

Operation replay checks the original actor, company and exact request fingerprint. A mismatched request cannot reuse an operation ID. An uncertain write cannot be replaced within the open wizard. Save the operation ID before submission. After restart, authorized lookup recovers the committed receipt, not the workbook or decisions. Absence does not establish rollback. A different operation ID after restart is a separate operation, so reconcile before submitting again. No new durable client-side workbook or pending-operation file is introduced.

## Phase 1I — historical deployment procedure

The authorized migration completed. The procedure below is retained as deployment evidence. Do not rerun it for this installation.

The installation ID and 32-migration baseline are historical until a separately authorized read-only preflight verifies them. Verify the exact applied chain through 20261125000900_FinancialYearClosingHistory, the one pending migration, Ready marker, supported plaintext security metadata, integrity, foreign keys, journal state and the baseline inventory. Close all GTS Billing sessions and maintenance processes normally, and ensure no external writer is using the database. Require explicit approval for the 32-to-33 transition before using the reviewed executable. Use interactive Windows PowerShell on the configured machine to see the confirmation and outcome dialogs.

```powershell
& 'D:/Projects/ai-gtx-inventorysystem/Billing-System/.local/customer-import-phase1h/Release/GTS.Billing.Presentation.Wpf.exe' --upgrade-customer-import --expected-database 'D:/Projects/ai-gtx-inventorysystem/Billing-System/GTSBilling.Development.db' --installation-id '76377c3a-9fd7-476a-ab20-1e5af109f89b'
```

The command requires protected configuration and matching absolute path and installation identity. It admits precisely 20261201000100_CustomerImportHistory. The process retains the shipped deployment mutex. SQLite online backup captures committed database contents including WAL-backed state. The command records journal mode and sidecar lengths, validates the backup and marker hashes, checks integrity and foreign keys, compares the prior schema and history, then rechecks evidence before setting Migrating.

Backup folders are created under Billing-System/.local/database-upgrades. They contain before-upgrade.db, before-upgrade.installation.json and verified-backup.json. The preservation inventory comes from every pre-existing user table, excluding SQLite and EF internals. Existing EF migration rows and all explicit schema definitions are compared separately. Only the expected catalog row and migration metadata are allowed additions. The four import tables must be empty, no Customer Import assignments or overrides may be added, and all 32 new schema definitions must match. Successful operation shows **Upgrade verified** and the backup and completed-upgrade.json paths. Verify Ready, 33 applied, zero pending, protected records and history, and no unintended grants in the follow-up read-only review.

On failure, preserve backup and failure evidence, inspect the actual marker and history, and stop. A failure after maintenance begins keeps the installation blocked where marker handling succeeds and records failed-upgrade.json where storage permits. No automatic repeat, restore, or destructive downgrade is permitted. Recovery requires separate authorization. Failure before maintenance begins can leave a Ready marker with the original history and a partial or verified backup folder.

After a separate app-launch approval, inspect the navigation, permissions, empty history, and available wizard screens at normal and maximized sizes without processing a workbook or posting any records. This is non-mutating visual inspection.

## Phase 1I — formal closure

The [completion receipt](../.local/database-upgrades/20261201-120951-45679e50ce63462fb5f3bab73c5eea6f/completed-upgrade.json) and [verified backup manifest](../.local/database-upgrades/20261201-120951-45679e50ce63462fb5f3bab73c5eea6f/verified-backup.json) were reviewed for this documentation-only closure. The receipt records a completed upgrade on 1 December 2026 at 17:39:52 IST. The manifest records the 32-migration predecessor, matching backup and marker hashes, and the 87-table protection baseline. Phase 1I.2 independently verified those artifacts, the live 33-migration chain, and all 32 new schema objects. The database and processes were outside the scope of this closure review.

| Checkpoint | Accepted evidence |
| --- | --- |
| 1H | Consolidated source review, controlled upgrade mechanism, and clean Debug and Release builds. |
| 1I.1 | Controlled migration applied only `20261201000100_CustomerImportHistory`. The receipt records integrity and foreign-key success and preservation of existing records. |
| 1I.2 | Independent read-only verification confirmed the complete chain, 32 schema objects, four empty import tables, preservation of 87 protected tables accounting for the authorized catalog row, and zero import grants or overrides. |
| 1I.3 | Ordinary WPF startup and import navigation were observed. History displayed `History unavailable (Failed)` and the template grid showed nested vertical scrolling. |
| 1I.4A | The history query sorted and paged after constructor projection. The correction orders mapped entity fields and applies bounded pagination before projection. A successful zero count returns a successful empty result. Authorization, readiness, cancellation and genuine failures remain distinct. Diagnostic event IDs omit raw SQL, parameters and personal data. The original exception remains unconfirmed because the operational log was access-restricted. |
| 1I.4B | Corrected Release displayed **No import history yet** and **0 records** at normal and maximized sizes. The prior error did not recur. The template catalog used a single vertical scroll region and the Save CSV template action stayed fixed. |

### Latest reported inspection baseline

- Installation `76377c3a-9fd7-476a-ab20-1e5af109f89b`, **Ready**, `PlaintextDevelopment`, 33 applied migrations and zero pending. Latest migration `20261201000100_CustomerImportHistory`. SQLite integrity `ok` and zero foreign-key violations.
- All four import tables remained empty. No unauthorized customer, financial, inventory, numbering or permission changes were found.
- All 87 protected tables were accounted for. Eighty-five matched after accounting for the authorized catalog addition. The remaining differences were authentication-only in `AuditEvents` and `Users`. All 699 original audit records were preserved. The count was 701 after the prior instance closed and 704 at the final inspection. Two `LoginSucceeded` events and one `Logout` were recorded since the corrected-launch baseline. Only `LastSuccessfulLoginUtc` and `Version` differed in user records.

| Historical SHA-256 evidence | Value |
| --- | --- |
| Database before corrected launch | `46DAE7F07E48264D36391302CBD1E13A0C07B4890A963E72F121387013F5B710` |
| Database after inspection | `13B7CBD40C495051282ACE277A2946F7B41398C095C8BB41A8BA01254E80298E` |
| Installation marker, unchanged | `EA41B447775BE30E1F3BBE5E615C6DCD3A3E0210FB73506A125BB14AE0EA43C2` |

The reviewed executable was `D:/Projects/ai-gtx-inventorysystem/Billing-System/.local/customer-import-phase1i4a/Release/GTS.Billing.Presentation.Wpf.exe`. The inspection reported PID 22996 in interactive Windows session 1 and left the app open. This is historical process evidence.

### Visual coverage and backlog

The horizontal **Data Import & Migration** menu exposed **Import Customers**, **Download Templates**, and **Import History**. Inspection covered the initial Upload workspace, destination selector, source-system guidance, XLSX and CSV guidance, six-stage indicator, and exclusion of financial amounts. It also covered the template field catalog, single scrolling region, fixed Save action, successful History empty state, and unavailable selection-dependent actions when no records existed.

Two low-severity display issues remain deferred. Some History grid headers truncate at normal width. Download Templates can retain **Select the destination company to continue** after a company is selected and the Save action appears.

### Runtime limits

Actual XLSX and CSV processing, Mapping through Result, source conflict resolution, destination matching, field comparison and resolution, customer inserts and updates, transaction ordering and rollback, mandatory zero-value draft initialization, mapping and baseline writes, and exact committed-operation replay remain runtime-unverified. Populated history and its sorting paths, operation lookup results, template file generation, validation report export, multiple-batch continuation, transaction duration, memory consumption, and other-role authorization also remain unverified.

The limit remains **100 selected identities per atomic batch**. Restart recovery requires the original operation ID and cannot reconstruct the workbook session. Closure covers the inspected development deployment and empty-history scenario. Production certification remains outside this checkpoint.

## Product Item Master import status

The prepared `ProductItems` sheet contains 88 distinct GTX item codes. The operator-approved copy assigns all rows to Football Shoe (`FS`), supplies `PCS` for `0079` and `0099`, supplies 12% GST for `0066` and `0075`, and carries the approved 1 April 2022 effective date.

The Import Center now offers Product Item Master alongside Customer Master. It uses company-scoped code or SKU matching, read-only preview and one approval. The transaction stages required masters through the existing catalog logic, isolates rejected products with savepoints and records batch and row audit evidence. The Download Templates workspace offers a Product Item Master CSV template. Product outcomes are persisted in audit records. Product history browsing and report regeneration from those records remain pending.

On 3 December 2026, operation `be5a4325-200f-4605-86f6-d7ef88eccd7b` imported the approved GTX workbook. Preview showed 88 inserts and projected 17 HSN classifications, three units and three GST definitions. The transaction committed 48 inserts and 40 rejections. The rejected PAIR items matched the inactive SHOE unit named Pair. No unit was reactivated. Final GTX counts were 59 products, 14 HSN classifications, five units and four GST definitions. All 48 inserted products have unit and tax links.

The verified pre-import copy is at `.local/product-import-backups/be5a4325200f460586f6d7ef88eccd7b/before-import.db`. Its SHA-256 is `8EA16C5DA478C5E2A7523C2BE3818063C5C411FBEF7B071ADA6CE20D270BC4A0`. The backup and live database both passed integrity and foreign-key checks. Of 93 compared tables, 84 were unchanged. Only product, dependent master and audit tables changed. All 1,232 prior audit rows were preserved. The approved workbook SHA-256 was unchanged.

The four reports are in `C:/Users/User/Documents/ImportReports/ProductItemMaster/GTX/20261203_160435_be5a4325200f460586f6d7ef88eccd7b/`. Success contains 48 rows, Failure contains 40, Master Creation contains 20 distinct references and Summary contains eight metrics. Debug and Release each compiled with zero warnings and errors using previously restored dependencies. Package vulnerability verification was not rerun.

## Phase 1J — authorized operational import

The operator authorized the GRAFTEX INDIA customer-only import from `Cus_mas1.xlsx` under `LEGACY-CUSTOMER-MASTER`. The workbook SHA-256 is `B6CBA4447D513201F26F50EC666988A1A438795FA2F72D613FA4510C06B9287E`.

The simplified preview and executor share insert validation. Optional mobile and unsupported unnamed alternate telephone values can be omitted. Invalid optional billing records are omitted as a unit. Source consolidation retains conflicting optional address or telephone evidence while omitting the incoherent group. Mandatory identity conflicts remain blocking. A new customer with a valid GSTIN still needs supported registration evidence.

Final CSV output uses committed batch outcomes for successful rows and the current workbook projection for pre-execution exclusions. Historical field values and session-only exclusions cannot be regenerated from batch history alone. At this update no new import batch or report file has been verified, and the last verified GRAFTEX INDIA customer count is 11. The development build uses an invocation-specific NuGet audit exception when the feed is unavailable.

| Checkpoint | Proposed scope |
| --- | --- |
| 1J.1 | Authorize processing `Cus_mas1.xlsx` and validate its source records. |
| 1J.2 | Confirm the explicit destination company and the stable source-system namespace before company-scoped matching and conflict review. |
| 1J.3 | Prepare the selected batch and obtain explicit approval for the exact identities, counts, exclusions and conflict decisions. |
| 1J.4 | Obtain separate authorization for actual execution, retain the operation ID, and reconcile the committed batch. |
| 1J.5 | Complete remaining separately approved batches and close Customer Import after reconciliation and preservation review. |

Approve reading and processing Cus_mas1.xlsx, the intended destination company, and the stable namespace. Validate the workbook and review mapping, conflicting evidence, and destination comparisons. Prior profiling of 2,003 rows and 541 identities is planning context only. Determine actual eligibility and batch count from reviewed evidence. For each atomic batch, approve the exact insert, update and unchanged counts, selected identities, exclusions and all relevant reviews. Retain its operation ID before submission. Reconcile a committed receipt against Customer Master, zero-value drafts for inserted customers, existing draft preservation, mapping and baseline changes, outcome counts and audit records. Verify financial preservation before proceeding to another separately approved batch. Stop on any uncertain result or integrity discrepancy.
