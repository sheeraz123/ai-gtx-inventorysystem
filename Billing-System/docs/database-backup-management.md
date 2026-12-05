# Database Backup Management

## Status

The backup module is built in the isolated `.local/database-backup-management` output. An authorized manual backup was created and independently verified on 6 December 2026 at 00:49 IST. No automatic occurrence has run. Automatic settings are unsaved for this installation, and Windows Task Scheduler is unregistered. Retention is preview-only.

| Operational result | Value |
| --- | --- |
| Installation | `76377c3a-9fd7-476a-ab20-1e5af109f89b`, Ready, PlaintextDevelopment |
| Source | `D:\Projects\ai-gtx-inventorysystem\Billing-System\GTSBilling.Development.db` |
| Destination | `D:\Projects\DbBackup` |
| Package | `D:\Projects\DbBackup\GTS_Backups\Manual\GTSBilling_Manual_20261205_191936_d0f959631ad3410088e482f9e018a2cc` |
| Payload | `GTSBilling_Manual_20261205_191936_d0f959631ad3410088e482f9e018a2cc.db` |
| Size | 14,254,080 bytes |
| SHA-256 | `331CE0653B6B035D31405CE86A67DA2608904D4781AEB078B80497D3125D7451` |
| Manifest | `manifest.json` inside the package |
| History | `GTSBilling.Development.db.backups\history\d0f959631ad3410088e482f9e018a2cc.json`, Succeeded, HOME-PC\User |
| Database checks | SQLite integrity ok, zero foreign-key violations, all 93 table fingerprints unchanged in the live database and matching the verified copy |
| Migration history | 33 migrations through `20261201000100_CustomerImportHistory`; the full chain matched the shipping application's migration list |
| Next scheduled backup | Unscheduled until a destination and schedule are saved |

## Operator workflow

Open **Settings → Backup Management** in the reviewed Release. The **Backup Dashboard** shows availability, schedule, failures, destination storage and verification status. **Backup Settings** controls the destination, daily local time, retention, catch-up, retries and ZIP compression. Use **Browse Folder** and **Validate Location**, then **Save Settings**. The initial defaults are 21:00 local time, 30-day retention, catch-up enabled, a 30-minute retry interval and three retries. Verification is mandatory.

**Backup Now** uses the saved destination. **Back up to another folder** applies to the current operation. **Backup History** provides date, type and status filters, pagination, file location, verification and CSV or Excel export. A recorded success can later be marked missing or inaccessible. Retention preview protects manual backups and the two most recent available verified automatic backups. A future deletion action requires separate authorization.

## Storage and verification

The backup engine reuses the configured database location, installation checks, SQLite online backup and shared SQLite integrity verification. It serializes operations through an exclusive installation file lock. SQLite is copied in bounded page steps from a read-only connection, then reopened read-only for installation identity, protection mode, migration chain, integrity and foreign-key verification. Marker and payload SHA-256 hashes are recorded. ZIP archives must reproduce the exact verified database content. The engine publishes the completed manifest, source marker and payload together by renaming the staging directory. Interrupted attempts retain an incomplete history record. History can recognize a committed package manifest when the process exits after publication and before history updates.

Destination layout is `<destination>\GTS_Backups\Automatic` and `<destination>\GTS_Backups\Manual`. Each package contains its own manifest. The existing destination folder stays as configured. The engine creates private managed subfolders with Windows filesystem permissions for the creating Windows account, Administrators and SYSTEM. Network folders, cloud-sync folders and removable media must support and honor those protections. Consult the storage administrator for cloud-side permissions or network account access. The database and verified backups are plaintext under the current development protection policy.

Installation settings, operation locks and history are stored next to the database in `GTSBilling.Development.db.backups`. These files remain readable to the installation Windows account even when the database cannot open. WPF authorization still requires the live database. Settings requests are recorded in the existing audit log and sidecar settings are published atomically. The legacy backup foundation tables stay available for compatibility.

Database backups cover every company and all database-resident settings, audit, numbering, transaction data, stored assets and import history. The package excludes deployed binaries, external files such as source workbooks, exported documents or independently kept evidence, machine configuration, Windows tasks, and the installation backup journal and schedule. Keep those separately if required for full application recovery. Restore is outside the scope of this module.

## Scheduling while GTS Billing is closed

The desktop process checks for a due occurrence on startup and every minute regardless of the open screen. It catches up the latest missed eligible occurrence, preserves retry state, and avoids running a successful occurrence twice. Closed-application scheduling needs a Windows Task Scheduler task. Use the same Windows account that owns the installation backup folders, with access to the configured destination. No elevation, GTS password or plaintext network credentials are required in the task.

1. Save and enable Backup Settings in the app.
2. In Task Scheduler, create a task triggered at startup and repeated every five minutes indefinitely. For unattended execution, choose **Run whether user is logged on or not** and use the organization's supported Windows credential mechanism. Select **Do not start a new instance** if the task is already running.
3. Set the action to **Start a program** using the reviewed Release executable at `D:\Projects\ai-gtx-inventorysystem\Billing-System\.local\database-backup-management\bin\GTS.Billing.Presentation.Wpf\release\GTS.Billing.Presentation.Wpf.exe`. Set arguments to `--run-scheduled-backup --installation-id 76377c3a-9fd7-476a-ab20-1e5af109f89b`. Use that executable's directory as the working directory.
4. Configure the task to start after a missed Windows trigger if desired. Check the next actual occurrence in Backup History. A powered-off computer cannot run the worker.

The scheduled command is limited to due runs for the configured installation. The separate `--backup-now-as-installation-owner --installation-id <id> --destination <folder>` command requires the current Windows account to own both the active database and its installation marker. It creates a single manual backup and leaves automatic settings alone. Exit 0 indicates success or no due scheduled operation, 2 indicates a recorded failed or incomplete backup, and 3 or 4 indicates worker setup or execution failure. Check the installation journal for backup results and application diagnostics for launch failures.

## Permissions and build

Independent **Database Backup** permissions cover dashboard view, manual creation, settings, history, verification, export and retention preview. The application service checks the authenticated session and requires authorization across all companies, or uses the established Super Admin authority. Regular roles receive no automatic grants. The existing permission schema supports assigning these permissions. No migration is needed.

Both Debug and Release compile the five shipping projects. NuGet audit was enabled for direct and transitive packages with the NuGet.org source configured, and restore reported no vulnerability diagnostics. No automated or manual tests, migrations, restore, deletion of existing backups, Windows task registration, financial operations, permissions grants or Git commits were performed. The WPF screens and daily worker timing have not been independently exercised in a live session.

Changed source files are `GTS.Billing.Application/PermissionCatalog.cs`, `GTS.Billing.Infrastructure/DatabaseBackups.cs`, `GTS.Billing.Infrastructure/BackupManagementService.cs`, `GTS.Billing.Presentation.Wpf/App.xaml.cs`, `GTS.Billing.Presentation.Wpf/BackupManagementWindow.cs`, `GTS.Billing.Presentation.Wpf/MainWindow.xaml`, `GTS.Billing.Presentation.Wpf/MainWindow.xaml.cs` and `GTS.Billing.Presentation.Wpf/SettingsView.xaml`, all beneath `src`.
