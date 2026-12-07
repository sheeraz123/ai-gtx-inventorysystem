using System.Security.Cryptography;
using System.Text.Json;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

public sealed record DevelopmentUpgradeReceipt(string BackupPath,string EvidencePath,IReadOnlyList<string> AppliedMigrations);
public sealed record DevelopmentUpgradeTarget(string DatabasePath,Guid InstallationId,bool RefundAdjustments=false,
    bool OutgoingRefundIdentity=false,bool FinancialYearClosing=false,bool CustomerImport=false);

// Caller must retain the shipped global ownership for this entire operation.
// Only reviewed plaintext DEVELOPMENT schema changes are supported, after explicit operator consent.
public sealed partial class DevelopmentDatabaseMaintenance(DevelopmentDatabase database,IDatabaseLocation location)
{
    private static readonly HashSet<string> Reviewed = new(StringComparer.Ordinal)
    {
        "20261118000100_CompanyMaster", "20261118000200_CompanyInputFlexibility",
        "20261119000100_CustomerMaster", "20261119000200_CompanyPresentation",
        "20261119000300_ProductCatalog", "20261119000400_InvoiceTaxDefault",
        "20261119000500_CustomerInputFlexibility", "20261119000600_SecurityAdministration",
        "20261119000700_ApplicationSettings", "20261119000800_UnitBrandMaster", TaxCatalogMigration, NumberingMigration,
        SalesInvoiceMigration, ProductVariantMigration, "20261124000100_CustomerAadhaarSuffix", CustomerLedgerMigration
    };
    private sealed record Marker(Guid InstallationId,string DatabasePath,string State);
    private const string UnitBrandMigration="20261119000800_UnitBrandMaster";
    private const string TaxCatalogMigration="20261119000900_TaxCatalog";
    internal const string NumberingMigration="20261119001000_FinancialYearNumbering";
    internal const string BeforeNumberingMigration=TaxCatalogMigration;
    private const string SalesInvoiceMigration="20261119001100_SalesInvoiceEntry";
    private const string ProductVariantMigration="20261120000100_ProductVariants";
    private const string CustomerLedgerMigration="20261124000200_CustomerLedger";
    private const string CustomerReceiptDraftsMigration="20261124000300_CustomerReceiptDrafts";
    private const string CustomerChequeLifecycleMigration="20261124000500_CustomerChequeLifecycle";
    private const string CustomerPaymentAllocationMigration="20261124000600_CustomerPaymentAllocation";
    private const string ReceiptDocumentIdentityMigration="20261124000800_ReceiptDocumentIdentity";
    private const string OutgoingRefundIdentityMigration="20261125000800_OutgoingRefundPaymentIdentity";
    private const string FinancialYearClosingMigration="20261125000900_FinancialYearClosingHistory";
    private static readonly string[] ReceiptUpgradeChain =
    [
        CustomerReceiptDraftsMigration,"20261124000400_CustomerReceiptPosting",
        CustomerChequeLifecycleMigration,CustomerPaymentAllocationMigration,
        "20261124000700_CustomerReceiptReversals",ReceiptDocumentIdentityMigration
    ];
    private static readonly string[] Phase3Baseline =
    [
        "20261116000100_InitialDevelopmentSchema",
        "20261118000100_CompanyMaster",
        "20261118000200_CompanyInputFlexibility",
        "20261119000100_CustomerMaster",
        "20261119000200_CompanyPresentation",
        "20261119000300_ProductCatalog",
        "20261119000400_InvoiceTaxDefault",
        "20261119000500_CustomerInputFlexibility",
        "20261119000600_SecurityAdministration",
        "20261119000700_ApplicationSettings",
        "20261119000800_UnitBrandMaster",
        "20261119000900_TaxCatalog",
        "20261119001000_FinancialYearNumbering",
        "20261119001100_SalesInvoiceEntry",
        "20261120000100_ProductVariants",
        "20261124000100_CustomerAadhaarSuffix",
        "20261124000200_CustomerLedger",
        "20261124000300_CustomerReceiptDrafts",
        "20261124000400_CustomerReceiptPosting",
        "20261124000500_CustomerChequeLifecycle",
        "20261124000600_CustomerPaymentAllocation",
        "20261124000700_CustomerReceiptReversals",
        "20261124000800_ReceiptDocumentIdentity",
    ];
    private static readonly string[] Phase3Chain =
    [
        "20261125000100_CustomerAdvanceRefundFoundation",
        "20261125000200_CustomerRefundApproval",
        "20261125000300_CustomerRefundPosting",
        "20261125000400_CustomerRefundChequeReversals",
        "20261125000500_CustomerFinancialAdjustments",
        "20261125000600_CustomerAdjustmentReversals",
        "20261125000700_RefundAdjustmentDocumentIdentity"
    ];

    private sealed record BackupEvidence(string Status,string BackupSha256,string MarkerSha256,
        string[] ApprovedMigrations,bool PlaintextDevelopmentOnly);

    public async Task<IReadOnlyList<string>> GetReviewedPendingAsync(CancellationToken ct=default,DevelopmentUpgradeTarget? target=null)
    {
        if(target is ({RefundAdjustments:true} or {OutgoingRefundIdentity:true} or {FinancialYearClosing:true} or {CustomerImport:true}) &&
            (target.InstallationId!=new Guid("76377c3a-9fd7-476a-ab20-1e5af109f89b") ||
             !Path.IsPathFullyQualified(target.DatabasePath) ||
             !string.Equals(target.CustomerImport?Path.GetFullPath(target.DatabasePath):target.DatabasePath,
                @"D:\Projects\ai-gtx-inventorysystem\Billing-System\GTSBilling.Development.db",StringComparison.OrdinalIgnoreCase)))
            throw new DatabaseStartupException(DatabaseStartupProblem.IdentityMismatch);
        if(target is not null &&
            (!Path.IsPathFullyQualified(target.DatabasePath) ||
             !string.Equals(Path.GetFullPath(target.DatabasePath),location.GetAbsolutePath(),StringComparison.OrdinalIgnoreCase) ||
             target.InstallationId!=database.ExpectedInstallationId()))
            throw new DatabaseStartupException(DatabaseStartupProblem.IdentityMismatch);
        await using var db=database.OpenExisting();
        await database.VerifyHealthAsync(db,ct);
        var expected=db.Database.GetMigrations().ToArray();
        var applied=(await db.Database.GetAppliedMigrationsAsync(ct)).ToArray();
        var mismatch=DatabaseStartupException.CompareHistory(expected,applied);
        if(target is {CustomerImport:true})
        {
            var baseline=Phase3Baseline.Concat(Phase3Chain).Append(OutgoingRefundIdentityMigration)
                .Append(FinancialYearClosingMigration).ToArray();
            if(target is ({RefundAdjustments:true} or {OutgoingRefundIdentity:true} or {FinancialYearClosing:true}) ||
                baseline.Length!=32 || !applied.SequenceEqual(baseline,StringComparer.Ordinal) ||
                !expected.SequenceEqual(baseline.Append(CustomerImportSchema.MigrationId),StringComparer.Ordinal) ||
                mismatch?.Problem!=DatabaseStartupProblem.UpgradeRequired ||
                !mismatch.PendingMigrations.SequenceEqual([CustomerImportSchema.MigrationId],StringComparer.Ordinal))
                throw new DatabaseStartupException(DatabaseStartupProblem.UnrecognizedHistory);
            await VerifyCustomerImportSecurityAsync(db,target.InstallationId,ct);
            var connection=(SqliteConnection)db.Database.GetDbConnection();
            await DatabasePreservation.VerifyIntegrityAsync(connection,ct);
            if((await ReadUpgradeSchemaAsync(connection,ct)).Any(x=>IsCustomerImportObject(x.Name)) ||
                await db.Set<Module>().AnyAsync(m=>m.Code==CustomerImportSchema.PermissionModule,ct))
                throw new DatabaseStartupException(DatabaseStartupProblem.UnrecognizedHistory);
            return [CustomerImportSchema.MigrationId];
        }
        if(target is {FinancialYearClosing:true})
        {
            var baseline=Phase3Baseline.Concat(Phase3Chain).Append(OutgoingRefundIdentityMigration).ToArray();
            if(baseline.Length!=31 || !applied.SequenceEqual(baseline,StringComparer.Ordinal) ||
                !expected.SequenceEqual(baseline.Append(FinancialYearClosingMigration),StringComparer.Ordinal) ||
                mismatch?.Problem!=DatabaseStartupProblem.UpgradeRequired ||
                !mismatch.PendingMigrations.SequenceEqual([FinancialYearClosingMigration],StringComparer.Ordinal))
                throw new DatabaseStartupException(DatabaseStartupProblem.UnrecognizedHistory);
            var connection=(SqliteConnection)db.Database.GetDbConnection();
            await DatabasePreservation.VerifyIntegrityAsync(connection,ct);
            if((await ReadUpgradeSchemaAsync(connection,ct)).Any(x=>IsFinancialYearClosingObject(x.Name)))
                throw new DatabaseStartupException(DatabaseStartupProblem.UnrecognizedHistory);
            return [FinancialYearClosingMigration];
        }
        if(target is {OutgoingRefundIdentity:true})
        {
            var baseline=Phase3Baseline.Concat(Phase3Chain);
            if(!applied.SequenceEqual(baseline,StringComparer.Ordinal) ||
                !expected.SequenceEqual(baseline.Append(OutgoingRefundIdentityMigration),StringComparer.Ordinal) ||
                mismatch?.Problem!=DatabaseStartupProblem.UpgradeRequired ||
                !mismatch.PendingMigrations.SequenceEqual([OutgoingRefundIdentityMigration],StringComparer.Ordinal))
                throw new DatabaseStartupException(DatabaseStartupProblem.UnrecognizedHistory);
            await DatabasePreservation.VerifyIntegrityAsync((SqliteConnection)db.Database.GetDbConnection(),ct);
            return [OutgoingRefundIdentityMigration];
        }
        if(target is {RefundAdjustments:true})
        {
            if(!applied.SequenceEqual(Phase3Baseline,StringComparer.Ordinal) ||
                !expected.SequenceEqual(Phase3Baseline.Concat(Phase3Chain),StringComparer.Ordinal) ||
                mismatch?.Problem!=DatabaseStartupProblem.UpgradeRequired ||
                !mismatch.PendingMigrations.SequenceEqual(Phase3Chain,StringComparer.Ordinal))
                throw new DatabaseStartupException(DatabaseStartupProblem.UnrecognizedHistory);
            await DatabasePreservation.VerifyIntegrityAsync((SqliteConnection)db.Database.GetDbConnection(),ct);
            return Phase3Chain.ToArray();
        }
        if(target is not null)
        {
            if(mismatch?.Problem!=DatabaseStartupProblem.UpgradeRequired ||
                applied.LastOrDefault()!=CustomerLedgerMigration ||
                !mismatch.PendingMigrations.SequenceEqual(ReceiptUpgradeChain,StringComparer.Ordinal))
                throw new DatabaseStartupException(DatabaseStartupProblem.UnrecognizedHistory);
            return mismatch.PendingMigrations;
        }
        if(mismatch is null) return [];
        if(mismatch.Problem!=DatabaseStartupProblem.UpgradeRequired || !mismatch.PendingMigrations.All(Reviewed.Contains))
            throw mismatch;
        return mismatch.PendingMigrations;
    }

    public async Task<DevelopmentUpgradeReceipt> ApplyReviewedAsync(IReadOnlyList<string> approvedMigrations,CancellationToken ct=default,
        DevelopmentUpgradeTarget? target=null)
    {
        var pending=await GetReviewedPendingAsync(ct,target);
        if(pending.Count==0 || !pending.SequenceEqual(approvedMigrations))
            throw new InvalidOperationException("Database upgrade approval is stale.");
        var path=location.GetAbsolutePath();var markerPath=path+".installation.json";
        var originalMarker=await File.ReadAllBytesAsync(markerPath,ct);
        var marker=JsonSerializer.Deserialize<Marker>(originalMarker) ?? throw new DatabaseStartupException(DatabaseStartupProblem.InvalidMarker);
        if(target is not null && marker.InstallationId!=target.InstallationId)
            throw new DatabaseStartupException(DatabaseStartupProblem.IdentityMismatch);
        var migratingMarker=JsonSerializer.SerializeToUtf8Bytes(marker with {State="Migrating"});
        var directory=Path.Combine(Path.GetDirectoryName(path)!,".local","database-upgrades",
            DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N"));
        var backup=DatabasePathPolicy.Validate(Path.Combine(directory,"before-upgrade.db"));
        Directory.CreateDirectory(directory);
        var financialYearClosing=target is {FinancialYearClosing:true};
        var customerImport=target is {CustomerImport:true};
        var schemaOnlyBoundary=customerImport?CustomerImportSchema.MigrationId:financialYearClosing?FinancialYearClosingMigration:null;
        var diagnostics=target is ({RefundAdjustments:true} or {OutgoingRefundIdentity:true} or {FinancialYearClosing:true} or {CustomerImport:true})
            ?new MigrationFailureDiagnostics():null;
        await using var db=database.OpenExisting(diagnostics);
        await db.Database.OpenConnectionAsync(ct);
        var source=(SqliteConnection)db.Database.GetDbConnection();
        var priorHistory=(await db.Database.GetAppliedMigrationsAsync(ct)).ToArray();
        var priorRows=schemaOnlyBoundary is not null?await ReadPriorMigrationRowsAsync(source,ct,schemaOnlyBoundary):null;
        var priorSchema=schemaOnlyBoundary is not null?await ReadUpgradeSchemaAsync(source,ct):null;
        var journal=customerImport?await ReadJournalEvidenceAsync(source,path,ct):null;
        var before=await DatabasePreservation.CaptureAsync(source,null,ct);
        using(new FileStream(backup,FileMode.CreateNew,FileAccess.Write,FileShare.None)) { }
        await using(var destination=Connection(backup,SqliteOpenMode.ReadWrite))
        {
            await destination.OpenAsync(ct);source.BackupDatabase(destination);
        }
        var backupMarker=Path.Combine(directory,"before-upgrade.installation.json");
        await WriteNewAsync(backupMarker,originalMarker,ct);
        await using(var copy=Connection(backup,SqliteOpenMode.ReadOnly))
        {
            await copy.OpenAsync(ct);
            await DatabasePreservation.VerifyIntegrityAsync(copy,ct);
            DatabasePreservation.Verify(before,await DatabasePreservation.CaptureAsync(copy,before,ct));
            await using var historyCommand=copy.CreateCommand();
            historyCommand.CommandText="SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId";
            await using var historyReader=await historyCommand.ExecuteReaderAsync(ct);
            var backupHistory=new List<string>();
            while(await historyReader.ReadAsync(ct)) backupHistory.Add(historyReader.GetString(0));
            if(!backupHistory.SequenceEqual(priorHistory,StringComparer.Ordinal))
                throw new InvalidOperationException("Safety backup migration history differs from the source.");
            if(schemaOnlyBoundary is not null)
            {
                await historyReader.DisposeAsync();
                if(!(await ReadPriorMigrationRowsAsync(copy,ct,schemaOnlyBoundary)).SequenceEqual(priorRows!) ||
                    !(await ReadUpgradeSchemaAsync(copy,ct)).SequenceEqual(priorSchema!))
                    throw new InvalidOperationException("Safety backup schema or migration metadata differs from the source.");
            }
        }
        var backupHash=await HashAsync(backup,ct);
        var markerHash=Convert.ToHexString(SHA256.HashData(originalMarker));
        if(markerHash!=await HashAsync(backupMarker,ct)) throw new InvalidOperationException("Safety marker backup differs from the source.");
        await WriteJsonAsync(Path.Combine(directory,"verified-backup.json"),new {
            Status="VerifiedBeforeMigration",CreatedUtc=DateTime.UtcNow,BackupSha256=backupHash,
            MarkerSha256=markerHash,ApprovedMigrations=pending,
            ProtectedTables=diagnostics is not null?before:null,ProtectedSchema=priorSchema,
            PriorMigrationRows=priorRows?.Select(x=>new {x.Id,x.ProductVersion}),Journal=journal,PlaintextDevelopmentOnly=true
        },ct);
        // Recheck history and identity after making the backup; approval never authorizes another pending set.
        var stillPending=await GetReviewedPendingAsync(ct,target);
        if(!stillPending.SequenceEqual(pending) || !Enumerable.SequenceEqual(originalMarker,await File.ReadAllBytesAsync(markerPath,ct)))
            throw new InvalidOperationException("Database state changed before maintenance.");
        if(target is not null)
        {
            await database.VerifyHealthAsync(db,ct);
            DatabasePreservation.Verify(before,await DatabasePreservation.CaptureAsync(source,null,ct));
            if(!(await db.Database.GetAppliedMigrationsAsync(ct)).SequenceEqual(priorHistory,StringComparer.Ordinal))
                throw new InvalidOperationException("Migration history changed after backup verification.");
        }
        if(schemaOnlyBoundary is not null &&
            (!(await ReadPriorMigrationRowsAsync(source,ct,schemaOnlyBoundary)).SequenceEqual(priorRows!) ||
             !(await ReadUpgradeSchemaAsync(source,ct)).SequenceEqual(priorSchema!)))
            throw new InvalidOperationException("Database schema or migration metadata changed after backup verification.");
        var maintenanceStarted=false;
        var stage="marking installation";
        try
        {
            ct.ThrowIfCancellationRequested();
            await ReplaceMarkerAsync(markerPath,originalMarker,migratingMarker);
            maintenanceStarted=true;
            stage="applying migrations";
            // No application entry point can open a Migrating installation, including older builds.
            if(pending.Contains(NumberingMigration,StringComparer.Ordinal))
            {
                if(pending.Count!=1) throw new InvalidOperationException("The numbering rebuild requires a dedicated migration run.");
                await MigrateNumberingAsync(db,source,ct);
            }
            else if(customerImport) await db.Database.MigrateAsync(CustomerImportSchema.MigrationId,ct);
            else if(financialYearClosing) await db.Database.MigrateAsync(FinancialYearClosingMigration,ct);
            else if(target is {OutgoingRefundIdentity:true}) await db.Database.MigrateAsync(OutgoingRefundIdentityMigration,ct);
            else if(target is {RefundAdjustments:true}) await db.Database.MigrateAsync(Phase3Chain[^1],ct);
            else if(target is not null) await db.Database.MigrateAsync(ReceiptDocumentIdentityMigration,ct);
            else await db.Database.MigrateAsync(ct);
            stage="verifying schema and preserved records";
            await DatabasePreservation.VerifyIntegrityAsync(source,ct);
            await VerifyPreservedAsync(source,backup,before,pending,ct);
            if(pending.Contains(CustomerLedgerMigration,StringComparer.Ordinal))
                await VerifyLedgerSchemaAsync(source,ct);
            if(pending.Contains(ReceiptDocumentIdentityMigration,StringComparer.Ordinal))
                await VerifyReceiptSchemaAsync(source,ct);
            int? phase3Objects=null;
            if(target is {RefundAdjustments:true})
                phase3Objects=await Phase3SchemaVerification.VerifyAsync(db,source,Phase3Chain,
                    before.Select(x=>x.Name).ToHashSet(StringComparer.Ordinal),ct);
            int? outgoingIdentityObjects=null;
            int? financialYearClosingObjects=null;
            int? customerImportObjects=null;
            if(customerImport)
            {
                customerImportObjects=await Phase3SchemaVerification.VerifyAsync(db,source,[CustomerImportSchema.MigrationId],
                    before.Select(x=>x.Name).ToHashSet(StringComparer.Ordinal),ct);
                var finalSchema=await ReadUpgradeSchemaAsync(source,ct);
                var added=finalSchema.Where(x=>IsCustomerImportObject(x.Name)).ToArray();
                if(customerImportObjects!=32 || added.Count(x=>x.Type=="table")!=4 ||
                    added.Count(x=>x.Type=="index")!=16 || added.Count(x=>x.Type=="trigger")!=12 ||
                    !finalSchema.Where(x=>!IsCustomerImportObject(x.Name)).SequenceEqual(priorSchema!) ||
                    !(await ReadPriorMigrationRowsAsync(source,ct,CustomerImportSchema.MigrationId)).SequenceEqual(priorRows!) ||
                    (await db.Database.GetPendingMigrationsAsync(ct)).Any() ||
                    !await CustomerImportSchema.IsReadyAsync(db,ct) ||
                    await db.Set<RolePermission>().AnyAsync(p=>p.ModuleCode==CustomerImportSchema.PermissionModule,ct) ||
                    await db.Set<UserPermissionOverride>().AnyAsync(p=>p.ModuleCode==CustomerImportSchema.PermissionModule,ct))
                    throw new InvalidOperationException("Customer Import schema or permission verification failed.");
                await VerifyCustomerImportSecurityAsync(db,target!.InstallationId,ct);
                await database.VerifyHealthAsync(db,ct);
            }
            if(financialYearClosing)
            {
                financialYearClosingObjects=await Phase3SchemaVerification.VerifyAsync(db,source,[FinancialYearClosingMigration],
                    before.Select(x=>x.Name).ToHashSet(StringComparer.Ordinal),ct);
                var finalSchema=await ReadUpgradeSchemaAsync(source,ct);
                if(financialYearClosingObjects!=18 ||
                    finalSchema.Count(x=>IsFinancialYearClosingObject(x.Name))!=financialYearClosingObjects ||
                    !finalSchema.Where(x=>!IsFinancialYearClosingObject(x.Name)).SequenceEqual(priorSchema!) ||
                    !(await ReadPriorMigrationRowsAsync(source,ct,FinancialYearClosingMigration)).SequenceEqual(priorRows!) ||
                    (await db.Database.GetPendingMigrationsAsync(ct)).Any())
                    throw new InvalidOperationException("Financial year closing schema or migration metadata verification failed.");
                await database.VerifyHealthAsync(db,ct);
            }
            if(target is {OutgoingRefundIdentity:true})
            {
                outgoingIdentityObjects=await Phase3SchemaVerification.VerifyAsync(db,source,[OutgoingRefundIdentityMigration],
                    before.Select(x=>x.Name).ToHashSet(StringComparer.Ordinal),ct);
                await VerifyOutgoingIdentityColumnsAsync(source,ct);
                await using var original=Connection(backup,SqliteOpenMode.ReadOnly);
                await original.OpenAsync(ct);
                var originalHistory=await ReadPriorMigrationRowsAsync(original,ct);
                if(!(await ReadPriorMigrationRowsAsync(source,ct)).SequenceEqual(originalHistory))
                    throw new InvalidOperationException("The existing migration history was changed.");
            }
            if(!(await db.Database.GetAppliedMigrationsAsync(ct)).SequenceEqual(priorHistory.Concat(pending),StringComparer.Ordinal))
                throw new DatabaseStartupException(DatabaseStartupProblem.UnrecognizedHistory);
            if(backupHash!=await HashAsync(backup,ct) || markerHash!=await HashAsync(backupMarker,ct)) throw new InvalidOperationException("Safety backup changed.");
            stage="completing installation";
            await ReplaceMarkerAsync(markerPath,migratingMarker,originalMarker);
            if(target is {RefundAdjustments:false,OutgoingRefundIdentity:false,FinancialYearClosing:false,CustomerImport:false}) await database.VerifyHealthAsync(db,ct);
            else await database.VerifyExistingAsync(ct);
            var evidence=Path.Combine(directory,"completed-upgrade.json");
            await WriteJsonAsync(evidence,new {
                Status="Complete",VerifiedUtc=DateTime.UtcNow,AppliedMigrations=pending,BackupSha256=backupHash,
                PriorRowsAndValuesPreserved=true,InstallationAndMarkerPreserved=true,Integrity="ok",ForeignKeys="ok",
                BackupPath=backup,MarkerSha256=markerHash,
                Phase3SchemaObjectsVerified=phase3Objects,OutgoingIdentitySchemaObjectsVerified=outgoingIdentityObjects,
                FinancialYearClosingSchemaObjectsVerified=financialYearClosingObjects,
                CustomerImportSchemaObjectsVerified=customerImportObjects,
                ProtectedTableCount=before.Count,
                PlaintextDevelopmentOnly=true
            },ct);
            maintenanceStarted=false;
            return new(backup,evidence,pending);
        }
        catch(Exception error)
        {
            if(maintenanceStarted)
            {
                // Never silently restore over uncertain data. Keep both old/new executables blocked.
                string? markerError=null;
                try
                {
                    var current=await File.ReadAllBytesAsync(markerPath,CancellationToken.None);
                    if(current.SequenceEqual(originalMarker)) await ReplaceMarkerAsync(markerPath,originalMarker,migratingMarker);
                }
                catch(Exception failure) { markerError=failure.GetType().Name; }
                if(target is not null)
                {
                    try
                    {
                        string[]? committed=null;
                        try { committed=(await db.Database.GetAppliedMigrationsAsync(CancellationToken.None)).ToArray(); }
                        catch(Exception) { }
                        await WriteJsonAsync(Path.Combine(directory,"failed-upgrade.json"),new {
                            Status="RecoveryRequired",FailedUtc=DateTime.UtcNow,Stage=stage,
                            ErrorType=error.GetType().Name,CommittedMigrations=committed,
                            FirstUncommitted=committed is null?null:pending.Except(committed,StringComparer.Ordinal).FirstOrDefault(),
                            Command=diagnostics?.Failure,Exceptions=MigrationFailureDiagnostics.Describe(error),MarkerError=markerError,BackupPath=backup,BackupSha256=backupHash,MarkerSha256=markerHash,ApprovedMigrations=pending
                        },CancellationToken.None);
                    }
                    catch(Exception) { /* Diagnostic failures must not replace the upgrade exception. */ }
                }
            }
            throw;
        }
    }

    private sealed record UpgradeSchemaObject(string Type,string Name,string Definition);

    private static bool IsCustomerImportObject(string name)=>
        name is "CustomerImportBatches" or "CustomerImportOutcomes" or "LegacyCustomerIdentityMaps" or "LegacyCustomerFieldBaselines" ||
        name.StartsWith("IX_Import",StringComparison.Ordinal) || name.StartsWith("UX_Import",StringComparison.Ordinal) ||
        name.StartsWith("ImportBatch_",StringComparison.Ordinal) || name.StartsWith("ImportOutcome_",StringComparison.Ordinal) ||
        name.StartsWith("ImportMap_",StringComparison.Ordinal) || name.StartsWith("ImportBaseline_",StringComparison.Ordinal);

    private static async Task VerifyCustomerImportSecurityAsync(BillingDbContext db,Guid id,CancellationToken ct)
    {
        var installation=await db.Set<Installation>().AsNoTracking().SingleAsync(ct);
        var security=await db.Set<DatabaseSecurityMetadata>().AsNoTracking().SingleAsync(ct);
        if(installation.Id!=id || installation.SetupState!="Configured" ||
            installation.DatabaseMode!="PlaintextDevelopment" || security.InstallationId!=id ||
            security.Mode!="PlaintextDevelopment" || security.KeyGenerationId is not null || security.CipherProfile is not null ||
            await db.Set<KeyEnvelopeMetadata>().AnyAsync(ct))
            throw new DatabaseStartupException(DatabaseStartupProblem.IdentityMismatch);
    }

    private sealed record JournalEvidence(string Mode,long? WalBytes,long? JournalBytes);

    private static async Task<JournalEvidence> ReadJournalEvidenceAsync(SqliteConnection source,string path,CancellationToken ct)
    {
        await using var command=source.CreateCommand();
        command.CommandText="PRAGMA journal_mode";
        var mode=await command.ExecuteScalarAsync(ct) as string;
        if(mode is not ("delete" or "truncate" or "persist" or "wal"))
            throw new InvalidOperationException("Unsupported development database journal mode.");
        static long? Size(string name)=>File.Exists(name)?new FileInfo(name).Length:null;
        return new(mode,Size(path+"-wal"),Size(path+"-journal"));
    }

    private static bool IsFinancialYearClosingObject(string name) =>
        name is "FinancialYearLifecycleOperations" or "FinancialYearClosingPositions" or "IX_YearLifecycle_History" ||
        name.StartsWith("IX_FinancialYearLifecycleOperations_",StringComparison.Ordinal) ||
        name.StartsWith("IX_FinancialYearClosingPositions_",StringComparison.Ordinal) ||
        name.StartsWith("YearLifecycle_",StringComparison.Ordinal) ||
        name.StartsWith("YearClosingPosition_",StringComparison.Ordinal) ||
        name.StartsWith("FinancialYear_FormalHistory",StringComparison.Ordinal);

    private static async Task<List<UpgradeSchemaObject>> ReadUpgradeSchemaAsync(SqliteConnection connection,CancellationToken ct)
    {
        await using var command=connection.CreateCommand();
        command.CommandText="SELECT type,name,sql FROM sqlite_schema WHERE sql IS NOT NULL AND name<>'__EFMigrationsLock' ORDER BY type,name";
        await using var reader=await command.ExecuteReaderAsync(ct);
        var result=new List<UpgradeSchemaObject>();
        while(await reader.ReadAsync(ct)) result.Add(new(reader.GetString(0),reader.GetString(1),reader.GetString(2)));
        return result;
    }

    private static async Task<List<(string Id,string ProductVersion)>> ReadPriorMigrationRowsAsync(SqliteConnection connection,
        CancellationToken ct,string excluded=OutgoingRefundIdentityMigration)
    {
        await using var command=connection.CreateCommand();
        command.CommandText="SELECT MigrationId,ProductVersion FROM __EFMigrationsHistory WHERE MigrationId<>$new ORDER BY MigrationId";
        command.Parameters.AddWithValue("$new",excluded);
        await using var rows=await command.ExecuteReaderAsync(ct);
        var history=new List<(string Id,string ProductVersion)>();
        while(await rows.ReadAsync(ct)) history.Add((rows.GetString(0),rows.GetString(1)));
        return history;
    }

    private static async Task VerifyOutgoingIdentityColumnsAsync(SqliteConnection connection,CancellationToken ct)
    {
        (string Table,string Column,string Type)[] columns =
        [
            ("RefundPaymentPreparations","PostingOperationId","TEXT"),
            ("RefundPaymentPreparations","PostingRequestVersion","INTEGER"),
            ("RefundPaymentLines","OutgoingAccountId","TEXT"),
            ("RefundPaymentLines","IdentityNamespace","TEXT"),
            ("RefundPaymentLines","ExternalIdentity","TEXT"),
            ("RefundPaymentLines","EvidenceReference","TEXT"),
            ("RefundPaymentLines","OriginalPaymentReference","TEXT")
        ];
        await using var command=connection.CreateCommand();
        foreach(var (table,column,type) in columns)
        {
            command.Parameters.Clear();
            command.CommandText="""
                SELECT count(*) FROM pragma_table_info($table)
                WHERE name=$column AND type=$type AND "notnull"=0 AND dflt_value IS NULL
                """;
            command.Parameters.AddWithValue("$table",table);
            command.Parameters.AddWithValue("$column",column);
            command.Parameters.AddWithValue("$type",type);
            if(Convert.ToInt64(await command.ExecuteScalarAsync(ct))!=1)
                throw new InvalidOperationException($"Unexpected outgoing identity column {table}.{column}.");
            command.CommandText=$"""SELECT EXISTS(SELECT 1 FROM "{table}" WHERE "{column}" IS NOT NULL)""";
            if(Convert.ToInt64(await command.ExecuteScalarAsync(ct))!=0)
                throw new InvalidOperationException($"Upgrade populated historical data in {table}.{column}.");
        }
    }

    private static async Task VerifyLedgerSchemaAsync(SqliteConnection connection,CancellationToken ct)
    {
        var required=new Dictionary<string,string>(StringComparer.Ordinal)
        {
            ["CustomerLedgerEntries"]="table",
            ["UX_CustomerLedger_Event"]="index",
            ["UX_CustomerLedger_Reversal"]="index",
            ["IX_CustomerLedger_Chronology"]="index",
            ["IX_CustomerLedgerEntries_ActorId"]="index",
            ["IX_CustomerLedgerEntries_CompanyId_FinancialYearId"]="index",
            ["CustomerLedger_NoUpdate"]="trigger",
            ["CustomerLedger_NoDelete"]="trigger",
            ["CustomerLedger_Validate"]="trigger",
            ["CustomerLedger_FinancialYearBoundaries"]="trigger"
        };
        await VerifySchemaObjectsAsync(connection,required,ct);
    }

    private static async Task VerifyReceiptSchemaAsync(SqliteConnection connection,CancellationToken ct)
    {
        await VerifySchemaObjectsAsync(connection,new(StringComparer.Ordinal)
        {
            ["IX_CustomerChequeEvents_ActorId"]="index",
            ["IX_CustomerChequeEvents_CompanyId_FinancialYearId"]="index",
            ["IX_CustomerChequeEvents_PaymentId"]="index",
            ["IX_CustomerLedger_Chronology"]="index",
            ["IX_CustomerLedger_Original_Effective"]="index",
            ["IX_CustomerLedgerEntries_ActorId"]="index",
            ["IX_CustomerLedgerEntries_CompanyId_FinancialYearId"]="index",
            ["IX_CustomerReceiptDrafts_CompanyId_CustomerId_FinancialYearId_UpdatedUtc"]="index",
            ["IX_CustomerReceiptDrafts_CompanyId_FinancialYearId"]="index",
            ["IX_CustomerReceiptDrafts_CreatedBy"]="index",
            ["IX_CustomerReceiptDrafts_UpdatedBy"]="index",
            ["IX_CustomerReceipts_CompanyId_CustomerId"]="index",
            ["IX_CustomerReceipts_PostedBy"]="index",
            ["IX_PaymentAllocationEvents_ActorId"]="index",
            ["IX_PaymentAllocationEvents_CompanyId_CustomerId"]="index",
            ["IX_PaymentAllocationEvents_CompanyId_FinancialYearId"]="index",
            ["IX_PaymentAllocationEvents_CompanyId_InvoiceId_EffectiveDate"]="index",
            ["IX_PaymentAllocationEvents_InvoiceId"]="index",
            ["IX_PaymentAllocationEvents_OriginalId"]="index",
            ["IX_PaymentAllocationEvents_RecognitionId_EffectiveDate"]="index",
            ["IX_ReceiptDocumentIdentities_CompanyId_ReceiptId"]="index",
            ["IX_ReceiptPaymentReversals_ActorId"]="index",
            ["IX_ReceiptPaymentReversals_CompanyId_FinancialYearId"]="index",
            ["IX_ReceiptPaymentReversals_RecognitionId"]="index",
            ["CustomerChequeEvents"]="table",
            ["CustomerLedgerEntries"]="table",
            ["CustomerReceiptDrafts"]="table",
            ["CustomerReceiptPayments"]="table",
            ["CustomerReceipts"]="table",
            ["PaymentAllocationEvents"]="table",
            ["ReceiptDocumentIdentities"]="table",
            ["ReceiptPaymentReversals"]="table",
            ["CustomerChequeEvents_NoDelete"]="trigger",
            ["CustomerChequeEvents_NoUpdate"]="trigger",
            ["CustomerChequeEvents_Validate"]="trigger",
            ["CustomerChequeEvents_YearBoundaries"]="trigger",
            ["CustomerLedger_FinancialYearBoundaries"]="trigger",
            ["CustomerLedger_NoDelete"]="trigger",
            ["CustomerLedger_NoUpdate"]="trigger",
            ["CustomerLedger_Validate"]="trigger",
            ["CustomerReceiptDrafts_PostedNoUpdate"]="trigger",
            ["CustomerReceiptPayments_NoDelete"]="trigger",
            ["CustomerReceiptPayments_NoUpdate"]="trigger",
            ["CustomerReceiptPayments_Validate"]="trigger",
            ["CustomerReceipts_NoDelete"]="trigger",
            ["CustomerReceipts_NoUpdate"]="trigger",
            ["CustomerReceipts_Validate"]="trigger",
            ["PaymentAllocationEvents_BlockAllocatedReturn"]="trigger",
            ["PaymentAllocationEvents_BlockInvoiceCancellation"]="trigger",
            ["PaymentAllocationEvents_NoDelete"]="trigger",
            ["PaymentAllocationEvents_NoUpdate"]="trigger",
            ["PaymentAllocationEvents_Validate"]="trigger",
            ["PaymentAllocationEvents_YearBoundaries"]="trigger",
            ["ReceiptDocumentIdentities_NoDelete"]="trigger",
            ["ReceiptDocumentIdentities_NoReplace"]="trigger",
            ["ReceiptDocumentIdentities_NoUpdate"]="trigger",
            ["ReceiptPaymentReversals_NoDelete"]="trigger",
            ["ReceiptPaymentReversals_NoUpdate"]="trigger",
            ["ReceiptPaymentReversals_Validate"]="trigger",
            ["IX_CustomerChequeEvents_CompanyId_PaymentId_Step"]="index",
            ["IX_CustomerReceiptPayments_CompanyId_DuplicateKey"]="index",
            ["IX_CustomerReceiptPayments_CompanyId_ReceiptId_Line"]="index",
            ["IX_CustomerReceipts_CompanyId_FinancialYearId_Number"]="index",
            ["IX_CustomerReceipts_CompanyId_NumberLedgerId"]="index",
            ["IX_CustomerReceipts_CompanyId_OperationId"]="index",
            ["IX_PaymentAllocationEvents_CompanyId_OperationId_Line"]="index",
            ["UX_CustomerLedger_Event"]="index",
            ["UX_CustomerLedger_Reversal"]="index",
        },ct);
        var definitions=new (string Name,string Fragment)[]
        {
            ("UX_CustomerLedger_Event","CREATE UNIQUE INDEX UX_CustomerLedger_Event ON CustomerLedgerEntries (CompanyId, Source, DocumentId)"),
            ("UX_CustomerLedger_Reversal","CREATE UNIQUE INDEX UX_CustomerLedger_Reversal ON CustomerLedgerEntries (OriginalId) WHERE OriginalId IS NOT NULL AND Source<>'ReceiptPaymentReversal'"),
            ("IX_CustomerReceiptPayments_CompanyId_DuplicateKey","CREATE UNIQUE INDEX IX_CustomerReceiptPayments_CompanyId_DuplicateKey ON CustomerReceiptPayments(CompanyId,DuplicateKey) WHERE DuplicateKey IS NOT NULL"),
            ("PaymentAllocationEvents","CHECK (typeof(AmountMinor)='integer' AND AmountMinor>0 AND Line>0)"),
            ("PaymentAllocationEvents","FOREIGN KEY (OriginalId) REFERENCES PaymentAllocationEvents(Id) ON DELETE RESTRICT"),
            ("CustomerLedgerEntries","FOREIGN KEY (OriginalId) REFERENCES CustomerLedgerEntries (Id) ON DELETE RESTRICT"),
            ("CustomerLedger_Validate","Receipt reversal does not match its recognition or available amount"),
            ("PaymentAllocationEvents_Validate","NEW.AmountMinor<=a.AmountMinor-coalesce"),
            ("PaymentAllocationEvents_BlockInvoiceCancellation","Release invoice allocations before cancellation")
        };
        await using var command=connection.CreateCommand();
        command.CommandText="SELECT sql FROM sqlite_schema WHERE name=$name";
        var name=command.Parameters.AddWithValue("$name","");
        foreach(var (objectName,fragment) in definitions)
        {
            name.Value=objectName;
            if(await command.ExecuteScalarAsync(ct) is not string sql ||
                !sql.Contains(fragment,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Unexpected schema definition for {objectName}.");
        }
    }

    private static async Task VerifySchemaObjectsAsync(SqliteConnection connection,
        Dictionary<string,string> required,CancellationToken ct)
    {
        await using var command=connection.CreateCommand();
        command.CommandText="SELECT name,type FROM sqlite_schema WHERE sql IS NOT NULL";
        await using var rows=await command.ExecuteReaderAsync(ct);
        while(await rows.ReadAsync(ct))
        {
            var name=rows.GetString(0);
            if(required.TryGetValue(name,out var type) && type==rows.GetString(1))
                required.Remove(name);
        }
        if(required.Count!=0)
            throw new InvalidOperationException($"Expected schema objects are missing: {string.Join(", ",required.Keys)}");
    }

    private static async Task VerifyPreservedAsync(SqliteConnection live,string backup,
        IReadOnlyList<DatabaseTableFingerprint> before,IReadOnlyList<string> pending,CancellationToken ct)
    {
        var added=new List<string>();
        var catalogAdditions=new List<(string Code,string Name)>();
        if(pending.Contains(UnitBrandMigration,StringComparer.Ordinal))
            catalogAdditions.AddRange([("unit","Unit Master"),("brand","Brand Master")]);
        if(pending.Contains(TaxCatalogMigration,StringComparer.Ordinal))
            catalogAdditions.AddRange([("hsnsac","HSN/SAC Master"),("tax","GST Rate Master")]);
        if(pending.Contains(NumberingMigration,StringComparer.Ordinal))
            catalogAdditions.AddRange([("financialyear","Financial Year Master"),("documentseries","Document Series Master")]);
        if(pending.Contains(SalesInvoiceMigration,StringComparer.Ordinal))
            catalogAdditions.Add(("invoice","Sales Invoice"));
        if(pending.Contains(ProductVariantMigration,StringComparer.Ordinal))
            catalogAdditions.AddRange([("product-variants","Product Variants"),("product-sizes","Size Master"),
                ("product-colors","Color Master"),("variant-attributes","Variant Attributes")]);
        if(pending.Contains(CustomerLedgerMigration,StringComparer.Ordinal))
            catalogAdditions.Add(("customer-ledger","Customer Ledger"));
        if(pending.Contains(CustomerReceiptDraftsMigration,StringComparer.Ordinal))
            catalogAdditions.Add(("customer-receipt","Customer Receipts"));
        if(pending.Contains(CustomerChequeLifecycleMigration,StringComparer.Ordinal))
            catalogAdditions.Add(("customer-cheque","Customer Cheques"));
        if(pending.Contains(CustomerPaymentAllocationMigration,StringComparer.Ordinal))
            catalogAdditions.Add(("customer-allocation","Payment Allocation"));
        (string Code,string Name,int Migration)[] phase3Modules =
        [
("customer-refund","Advance Refunds",0),
                ("customer-refund-instruments","Refund cheque and corrections",3),
                ("customer-adjustment","Debit/Credit Adjustments",4),
                ("customer-adjustment-reversal","Adjustment Reversals",5),
                ("refund-adjustment-history","Refund & Adjustment History",6)
        ];
        catalogAdditions.AddRange(phase3Modules.Where(x=>pending.Contains(Phase3Chain[x.Migration],StringComparer.Ordinal)).Select(x=>(x.Code,x.Name)));
        if(pending.Contains(OutgoingRefundIdentityMigration,StringComparer.Ordinal))
            catalogAdditions.Add(("outgoing-refund-identity","Outgoing refund identity"));
        if(pending.Contains(CustomerImportSchema.MigrationId,StringComparer.Ordinal))
            catalogAdditions.Add((CustomerImportSchema.PermissionModule,"Customer Import"));
        if(catalogAdditions.Count>0)
        {
            await using var copy=Connection(backup,SqliteOpenMode.ReadOnly);
            await copy.OpenAsync(ct);
            foreach(var (code,name) in catalogAdditions)
            {
                async Task<string?> ReadName(SqliteConnection connection)
                {
                    await using var command=connection.CreateCommand();
                    command.CommandText="SELECT Name FROM Modules WHERE Code=$code";
                    command.Parameters.AddWithValue("$code",code);
                    return await command.ExecuteScalarAsync(ct) as string;
                }
                if(await ReadName(copy) is not null) continue;
                if(await ReadName(live)!=name) throw new InvalidOperationException("Expected permission catalog entry is missing or changed.");
                added.Add(code);
            }
        }
        DatabasePreservation.Verify(before,await DatabasePreservation.CaptureAsync(live,before,ct,added));
    }

    public async Task CompleteUnitBrandRecoveryAsync(string backupFolder,CancellationToken ct)
    {
        if(!Guid.TryParseExact(backupFolder.Length==48?backupFolder[16..]:"","N",out _) ||
            !DateTime.TryParseExact(backupFolder[..15],"yyyyMMdd-HHmmss",null,System.Globalization.DateTimeStyles.None,out _) ||
            backupFolder[15]!='-')
            throw new ArgumentException("Invalid backup folder name.");
        var path=location.GetAbsolutePath();
        var markerPath=path+".installation.json";
        var directory=Path.Combine(Path.GetDirectoryName(path)!,".local","database-upgrades",backupFolder);
        var backup=DatabasePathPolicy.Validate(Path.Combine(directory,"before-upgrade.db"));
        var receipt=JsonSerializer.Deserialize<BackupEvidence>(await File.ReadAllBytesAsync(Path.Combine(directory,"verified-backup.json"),ct));
        var original=await File.ReadAllBytesAsync(Path.Combine(directory,"before-upgrade.installation.json"),ct);
        var current=await File.ReadAllBytesAsync(markerPath,ct);
        var marker=JsonSerializer.Deserialize<Marker>(original);
        if(receipt is not {Status:"VerifiedBeforeMigration",PlaintextDevelopmentOnly:true} ||
            !receipt.ApprovedMigrations.SequenceEqual([UnitBrandMigration]) ||
            receipt.BackupSha256!=await HashAsync(backup,ct) ||
            receipt.MarkerSha256!=Convert.ToHexString(SHA256.HashData(original)) ||
            marker is not {State:"Ready"} || marker.InstallationId==Guid.Empty ||
            !string.Equals(marker.DatabasePath,path,StringComparison.OrdinalIgnoreCase) ||
            !current.SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(marker with {State="Migrating"})))
            throw new InvalidOperationException("Recovery evidence does not match this installation.");

        await using(var copy=Connection(backup,SqliteOpenMode.ReadOnly))
        await using(var live=Connection(path,SqliteOpenMode.ReadOnly))
        {
            await copy.OpenAsync(ct);
            await live.OpenAsync(ct);
            await DatabasePreservation.VerifyIntegrityAsync(copy,ct);
            await DatabasePreservation.VerifyIntegrityAsync(live,ct);
            using var model=DevelopmentDatabase.CreateContext(path,false);
            var expected=model.Database.GetMigrations().ToArray();
            async Task<string[]> History(SqliteConnection connection)
            {
                await using var command=connection.CreateCommand();
                command.CommandText="SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId";
                await using var rows=await command.ExecuteReaderAsync(ct);
                var history=new List<string>();
                while(await rows.ReadAsync(ct)) history.Add(rows.GetString(0));
                return history.ToArray();
            }
            if(expected.LastOrDefault()!=UnitBrandMigration ||
                !(await History(copy)).SequenceEqual(expected[..^1]) ||
                !(await History(live)).SequenceEqual(expected))
                throw new InvalidOperationException("Migration history does not match the approved recovery.");
            var before=await DatabasePreservation.CaptureAsync(copy,null,ct);
            await VerifyPreservedAsync(live,backup,before,[UnitBrandMigration],ct);
        }

        ct.ThrowIfCancellationRequested();
        await ReplaceMarkerAsync(markerPath,current,original);
        try
        {
            await database.VerifyExistingAsync(ct);
            await WriteJsonAsync(Path.Combine(directory,"completed-recovery.json"),new
            {
                Status="Complete",VerifiedUtc=DateTime.UtcNow,AppliedMigration=UnitBrandMigration,
                receipt.BackupSha256,PriorRowsAndValuesPreserved=true,Integrity="ok",ForeignKeys="ok"
            },ct);
        }
        catch
        {
            await ReplaceMarkerAsync(markerPath,original,current);
            throw;
        }
    }

    internal static async Task MigrateNumberingAsync(BillingDbContext db,SqliteConnection connection,CancellationToken ct)
    {
        // The caller owns the non-pooled connection and holds either a verified backup or a fresh initialization reservation.
        // EF owns the single DDL and history transaction. PRAGMA changes belong outside that transaction.
        await using var command=connection.CreateCommand();
        command.CommandText="PRAGMA foreign_keys=OFF";
        try
        {
            await command.ExecuteNonQueryAsync(ct);
            await db.Database.MigrateAsync(NumberingMigration,ct);
        }
        finally
        {
            command.CommandText="PRAGMA foreign_keys=ON";
            await command.ExecuteNonQueryAsync(CancellationToken.None);
            command.CommandText="PRAGMA foreign_keys";
            if(Convert.ToInt64(await command.ExecuteScalarAsync(CancellationToken.None))!=1)
                throw new InvalidOperationException("Foreign-key enforcement could not be restored.");
        }
    }

    private static SqliteConnection Connection(string path,SqliteOpenMode mode)=>new(new SqliteConnectionStringBuilder {
        DataSource=path,Mode=mode,ForeignKeys=true,Pooling=false,DefaultTimeout=5 }.ToString());
    private static async Task<string> HashAsync(string path,CancellationToken ct)
    {
        await using var input=File.OpenRead(path);return Convert.ToHexString(await SHA256.HashDataAsync(input,ct));
    }
    private static Task WriteJsonAsync(string path,object value,CancellationToken ct)=>
        WriteNewAsync(path,JsonSerializer.SerializeToUtf8Bytes(value,new JsonSerializerOptions {WriteIndented=true}),ct);
    private static async Task WriteNewAsync(string path,byte[] bytes,CancellationToken ct)
    {
        await using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await file.WriteAsync(bytes,ct);file.Flush(flushToDisk:true);
    }
    private static async Task ReplaceMarkerAsync(string path,byte[] expected,byte[] replacement)
    {
        if(!Enumerable.SequenceEqual(expected,await File.ReadAllBytesAsync(path)))
            throw new InvalidOperationException("Installation marker changed.");
        var temporary=path+".maintenance-"+Guid.NewGuid().ToString("N")+".installation.json";
        await WriteNewAsync(temporary,replacement,CancellationToken.None);
        File.Replace(temporary,path,null); // Atomic same-volume replacement; retains destination security metadata on Windows.
    }
}

