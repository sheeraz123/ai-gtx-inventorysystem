using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GTS.Billing.Infrastructure;

public sealed partial class DevelopmentDatabaseMaintenance
{
    public const string Phase3RecoveryFolder="20261125-112510-ec9d24a7242f4337843cd4a84aeadd9b";

    private sealed record Phase3RecoveryEvidence(string Status,string Stage,string BackupPath,string BackupSha256,string MarkerSha256,
        string[] ApprovedMigrations);
    private sealed record Phase3RecoveryState(string Live,string MarkerPath,string Backup,string Directory,byte[] BlockedMarker,
        byte[] OriginalMarker,IReadOnlyList<DatabaseTableFingerprint> Baseline);

    public async Task InspectPhase3RecoveryAsync(DevelopmentUpgradeTarget target,string folder,CancellationToken ct) =>
        _=await ReadPhase3RecoveryAsync(target,folder,ct);

    private async Task<Phase3RecoveryState> ReadPhase3RecoveryAsync(DevelopmentUpgradeTarget target,string folder,CancellationToken ct)
    {
        var path=location.GetAbsolutePath();
        if(folder!=Phase3RecoveryFolder || target.InstallationId!=new Guid("76377c3a-9fd7-476a-ab20-1e5af109f89b") ||
            !string.Equals(path,@"D:\Projects\ai-gtx-inventorysystem\Billing-System\GTSBilling.Development.db",StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(target.DatabasePath,path,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Recovery target does not match the reviewed Phase 3 failure.");
        var directory=Path.Combine(Path.GetDirectoryName(path)!,".local","database-upgrades",folder);
        var backup=DatabasePathPolicy.Validate(Path.Combine(directory,"before-upgrade.db"));
        var markerPath=path+".installation.json";
        var blocked=await File.ReadAllBytesAsync(markerPath,ct);
        var original=await File.ReadAllBytesAsync(Path.Combine(directory,"before-upgrade.installation.json"),ct);
        var marker=JsonSerializer.Deserialize<Marker>(original);
        var failure=JsonSerializer.Deserialize<Phase3RecoveryEvidence>(await File.ReadAllTextAsync(Path.Combine(directory,"failed-upgrade.json"),ct));
        var receipt=JsonSerializer.Deserialize<BackupEvidence>(await File.ReadAllTextAsync(Path.Combine(directory,"verified-backup.json"),ct));
        if(marker is not {State:"Ready"} || marker.InstallationId!=target.InstallationId ||
            !string.Equals(marker.DatabasePath,path,StringComparison.OrdinalIgnoreCase) ||
            !blocked.SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(marker with {State="Migrating"})) ||
            failure is not {Status:"RecoveryRequired",Stage:"applying migrations"} ||
            receipt is not {Status:"VerifiedBeforeMigration",PlaintextDevelopmentOnly:true} ||
            !string.Equals(failure.BackupPath,backup,StringComparison.OrdinalIgnoreCase) ||
            !receipt.ApprovedMigrations.SequenceEqual(Phase3Chain) || !failure.ApprovedMigrations.SequenceEqual(Phase3Chain) ||
            failure.BackupSha256!=receipt.BackupSha256 || failure.MarkerSha256!=receipt.MarkerSha256 ||
            receipt.BackupSha256!=await HashAsync(backup,ct) || receipt.MarkerSha256!=Convert.ToHexString(SHA256.HashData(original)) ||
            File.Exists(Path.Combine(directory,"completed-upgrade.json")))
            throw new InvalidOperationException("Recovery evidence did not match the reviewed backup and marker.");

        await using var baseline=Connection(backup,SqliteOpenMode.ReadOnly);
        await baseline.OpenAsync(ct);
        await VerifyRecoveryDatabaseAsync(baseline,target.InstallationId,Phase3Baseline,ct);
        var protectedRows=await DatabasePreservation.CaptureAsync(baseline,null,ct);
        using(var metadata=JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(directory,"verified-backup.json"),ct)))
        {
            var recorded=metadata.RootElement.GetProperty("ProtectedTables").Deserialize<DatabaseTableFingerprint[]>() ??
                throw new InvalidOperationException("Backup fingerprint evidence is missing.");
            DatabasePreservation.Verify(recorded,protectedRows);
        }
        await using var current=Connection(path,SqliteOpenMode.ReadOnly);
        await current.OpenAsync(ct);
        await VerifyRecoveryDatabaseAsync(current,target.InstallationId,Phase3Baseline.Concat(Phase3Chain.Take(5)),ct);
        await VerifyPreservedAsync(current,backup,protectedRows,Phase3Chain.Take(5).ToArray(),ct);
        var baselineNames=protectedRows.Select(x=>x.Name).ToHashSet(StringComparer.Ordinal);
        var newTables=(await DatabasePreservation.CaptureAsync(current,null,ct)).Where(x=>!baselineNames.Contains(x.Name));
        if(newTables.Count()!=14 || newTables.Any(x=>x.Count!=0))
            throw new InvalidOperationException("Unexpected financial data or tables exist in the partial installation.");
        return new(path,markerPath,backup,directory,blocked,original,protectedRows);
    }

    public async Task<string> RestorePhase3BackupAsync(DevelopmentUpgradeTarget target,string folder,CancellationToken ct)
    {
        var state=await ReadPhase3RecoveryAsync(target,folder,ct);
        var workspace=Path.Combine(Path.GetDirectoryName(state.Live)!,".local","phase3-recovery",Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(workspace);
        var staged=Path.Combine(workspace,"staged-restoration.db");
        var preserved=Path.Combine(workspace,"partial-upgrade.db");
        var replaced=Path.Combine(workspace,"replaced-live.db");
        await WriteNewAsync(Path.Combine(workspace,"partial-upgrade.installation.json"),state.BlockedMarker,ct);
        foreach(var file in new[]{"failed-upgrade.json","verified-backup.json"})
            await WriteNewAsync(Path.Combine(workspace,file),await File.ReadAllBytesAsync(Path.Combine(state.Directory,file),ct),ct);
        await using(var current=Connection(state.Live,SqliteOpenMode.ReadWrite))
        {
            await current.OpenAsync(ct);
            await CopyVerifiedAsync(current,preserved,Phase3Baseline.Concat(Phase3Chain.Take(5)),ct);
            // SQLite handles checkpointing and sidecar cleanup. Refuse replacement if another process has the database open.
            await using var command=current.CreateCommand();
            command.CommandText="PRAGMA journal_mode=DELETE";
            if(!string.Equals(await command.ExecuteScalarAsync(ct) as string,"delete",StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("SQLite could not close out the live journal safely.");
        }
        await using(var baseline=Connection(state.Backup,SqliteOpenMode.ReadOnly))
        {
            await baseline.OpenAsync(ct);
            await CopyVerifiedAsync(baseline,staged,Phase3Baseline,ct);
        }
        var markerBeforeReplacement=await File.ReadAllBytesAsync(state.MarkerPath,ct);
        if(File.Exists(state.Live+"-wal") || File.Exists(state.Live+"-shm") ||
            File.Exists(state.Live+"-journal") || !state.BlockedMarker.SequenceEqual(markerBeforeReplacement))
            throw new InvalidOperationException("Live database sidecars or the installation marker changed.");
        ct.ThrowIfCancellationRequested();
        File.Replace(staged,state.Live,replaced);
        await using(var restored=Connection(state.Live,SqliteOpenMode.ReadOnly))
        {
            await restored.OpenAsync(CancellationToken.None);
            await VerifyRecoveryDatabaseAsync(restored,target.InstallationId,Phase3Baseline,CancellationToken.None);
            DatabasePreservation.Verify(state.Baseline,await DatabasePreservation.CaptureAsync(restored,null,CancellationToken.None));
        }
        var evidence=Path.Combine(workspace,"verified-restoration.json");
        await WriteJsonAsync(evidence,new{Status="VerifiedBeforeReady",Backup=state.Backup,PreservedPartial=preserved,
            PreservedPartialSha256=await HashAsync(preserved,CancellationToken.None),AppliedMigrations=Phase3Baseline},CancellationToken.None);
        await ReplaceMarkerAsync(state.MarkerPath,state.BlockedMarker,state.OriginalMarker);
        return evidence;

        async Task CopyVerifiedAsync(SqliteConnection source,string destination,IEnumerable<string> history,CancellationToken token)
        {
            var expected=await DatabasePreservation.CaptureAsync(source,null,token);
            using(new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None)) { }
            await using(var copy=Connection(destination,SqliteOpenMode.ReadWrite))
            {
                await copy.OpenAsync(token);
                source.BackupDatabase(copy);
            }
            await using var read=Connection(destination,SqliteOpenMode.ReadOnly);
            await read.OpenAsync(token);
            await VerifyRecoveryDatabaseAsync(read,target.InstallationId,history,token);
            DatabasePreservation.Verify(expected,await DatabasePreservation.CaptureAsync(read,null,token));
        }
    }

    private static async Task VerifyRecoveryDatabaseAsync(SqliteConnection connection,Guid id,IEnumerable<string> expectedHistory,CancellationToken ct)
    {
        await DatabasePreservation.VerifyIntegrityAsync(connection,ct);
        await using var command=connection.CreateCommand();
        command.CommandText="SELECT Id,DatabaseMode FROM Installations";
        await using(var rows=await command.ExecuteReaderAsync(ct))
            if(!await rows.ReadAsync(ct) || !Guid.TryParse(rows.GetString(0),out var actual) || actual!=id ||
                rows.GetString(1)!="PlaintextDevelopment" || await rows.ReadAsync(ct))
                throw new InvalidOperationException("Recovery database identity did not match.");
        command.CommandText="SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId";
        var history=new List<string>();
        await using(var rows=await command.ExecuteReaderAsync(ct))
            while(await rows.ReadAsync(ct)) history.Add(rows.GetString(0));
        if(!history.SequenceEqual(expectedHistory,StringComparer.Ordinal))
            throw new InvalidOperationException("Recovery migration history did not match.");
    }
}
