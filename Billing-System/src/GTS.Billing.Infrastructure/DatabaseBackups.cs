using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SQLitePCL;

namespace GTS.Billing.Infrastructure;

public sealed record BackupOptions(Guid InstallationId, string Destination="", bool Enabled=false, int Hour=21, int Minute=0,
    int RetentionDays=30, bool CatchUp=true, int RetryMinutes=30, int Retries=3, bool Compress=false, DateTimeOffset? EnabledUtc=null);

public sealed record BackupRun(Guid Id, Guid InstallationId, string Type, string Operator, string Destination,
    string Package, DateTimeOffset? ScheduledUtc, DateTimeOffset StartedUtc, DateTimeOffset? CompletedUtc=null,
    string Status="Incomplete", string? Failure=null, bool Retryable=true, string? FileName=null, long Size=0,
    string? Sha256=null, string? DatabaseSha256=null, string? MarkerSha256=null, string[]? Migrations=null,
    bool Compressed=false, string? Protection=null, string? Version=null, string? SourceDatabase=null,
    string? Integrity=null, int? ForeignKeyViolations=null, DateOnly? LocalOccurrence=null)
{
    public string? FilePath=>FileName is null?null:Path.Combine(Package,FileName);
    public string? ManifestPath=>Status=="Succeeded"?Path.Combine(Package,"manifest.json"):null;
}

public sealed record BackupOverview(BackupOptions Options, IReadOnlyList<BackupRun> History, DateTimeOffset? Next,
    DateTimeOffset? Due, long? FreeBytes, string? DestinationWarning);

public sealed class DatabaseBackups(IDatabaseLocation location, DevelopmentDatabase database)
{
    private string Source=>location.GetAbsolutePath();
    private string State=>Source+".backups";
    private string SettingsPath=>Path.Combine(State,"settings.json");
    private string Journal=>Path.Combine(State,"history");
    public event Action<BackupRun>? Finished;

    internal async Task<Guid> AuthorizeAsync(AuthenticatedIdentity actor,string permission,CancellationToken ct)
    {
        var id=database.ExpectedInstallationId();
        await using var db=database.OpenExistingReadOnly();
        if(await ScopedAccess.VerifyAsync(db,id,actor,ct)!=CompanyOutcome.Success) throw new UnauthorizedAccessException("The backup session is unavailable.");
        if(await ScopedAccess.IsSuperAdminAsync(db,actor.UserId,ct)) return id;
        // Backups contain all companies, including archive data. Company-scoped roles must cover the entire installation.
        var companies=await db.Set<Company>().Select(c=>c.Id).ToArrayAsync(ct);
        if(companies.Length==0) throw new UnauthorizedAccessException("Installation-wide backup access is required.");
        foreach(var company in companies)
            if(!(await ScopedAccess.ResolveAsync(db,actor.UserId,company,ct)).Contains("DatabaseBackup."+permission))
                throw new UnauthorizedAccessException("Installation-wide backup access is required.");
        return id;
    }

    internal async Task<BackupOverview> OverviewAsync(Guid id,CancellationToken ct)
    {
        var options=ReadOptions(id);
        long? free=null;
        string? warning=null;
        if(options.Destination.Length!=0)
        {
            try {free=CheckDestination(options.Destination,false);}
            catch(Exception error) when(IsOperational(error)) {warning=Failure(error).Message;}
        }
        var now=DateTimeOffset.UtcNow;
        var history=ReadHistory(id,ct);
        var (due,next)=Schedule(options,now);
        if(due is {} scheduled && history.Any(run=>SameOccurrence(run,scheduled) && run.Status=="Succeeded")) due=null;
        await Task.CompletedTask;
        return new(options,history,next,due,free,warning);
    }

    internal async Task SaveAsync(Guid id,BackupOptions proposed,AuthenticatedIdentity actor,CancellationToken ct)
    {
        if(proposed.Hour is <0 or >23 || proposed.Minute is <0 or >59 || proposed.RetentionDays is <0 or >36500 ||
            proposed.RetryMinutes is <1 or >1440 || proposed.Retries is <0 or >20)
            throw new ArgumentException("Check the time, retention days, retry interval and retry count.");
        var destination=proposed.Destination.Trim();
        if(destination.Length!=0) {_=CheckDestination(destination,true);destination=Path.GetFullPath(destination);}
        else if(proposed.Enabled) throw new ArgumentException("Choose and validate a destination before enabling backups.");
        using var gate=Acquire();
        if(proposed.Enabled)
        {
            var managed=Path.Combine(destination,"GTS_Backups");
            EnsurePrivateFolder(managed);
            EnsurePrivateFolder(Path.Combine(managed,"Automatic"));
        }
        var prior=ReadOptions(id);
        var scheduleChanged=!prior.Enabled || prior.Hour!=proposed.Hour || prior.Minute!=proposed.Minute ||
            !string.Equals(prior.Destination,destination,StringComparison.OrdinalIgnoreCase);
        var saved=proposed with {InstallationId=id,Destination=destination,EnabledUtc=proposed.Enabled
            ?scheduleChanged?DateTimeOffset.UtcNow:prior.EnabledUtc:null};
        await using var db=database.OpenExisting();
        if(await ScopedAccess.VerifyAsync(db,id,actor,ct)!=CompanyOutcome.Success) throw new UnauthorizedAccessException("The backup session is unavailable.");
        db.Add(new AuditEvent {ActorUserId=actor.UserId,ActorKind="User",Action="DatabaseBackupSettingsRequested",
            RecordType="DatabaseBackup",RecordId=id.ToString(),ChangesJson=JsonSerializer.Serialize(new
            {
                saved.Enabled,saved.Hour,saved.Minute,saved.RetentionDays,saved.CatchUp,saved.RetryMinutes,
                saved.Retries,saved.Compress,DestinationChanged=prior.Destination!=saved.Destination
            })});
        await db.SaveChangesAsync(ct);
        WriteAtomic(SettingsPath,saved,true);
    }

    internal long Validate(string destination)=>CheckDestination(destination,true);

    internal async Task<BackupRun> ManualAsync(Guid id,string actor,string? destination,IProgress<string>? progress,CancellationToken ct)
    {
        using var gate=Acquire();
        var options=ReadOptions(id);
        return await CreateAsync(id,options,"Manual",actor,destination??options.Destination,null,progress,ct);
    }

    public async Task<BackupRun> RunOwnerBackupAsync(Guid expected,string destination,CancellationToken ct)
    {
        if(!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var account=System.Security.Principal.WindowsIdentity.GetCurrent();
        foreach(var path in new[]{Source,Source+".installation.json"})
        {
            var owner=new FileInfo(path).GetAccessControl().GetOwner(typeof(System.Security.Principal.SecurityIdentifier));
            if(account.User is null || !account.User.Equals(owner))
                throw new UnauthorizedAccessException("This command requires the Windows owner of the active database and installation marker.");
        }
        if(database.ExpectedInstallationId()!=expected) throw new InvalidOperationException("Installation identity does not match.");
        return await ManualAsync(expected,account.Name,destination,null,ct);
    }

    public async Task<BackupRun?> RunScheduledAsync(Guid expected,CancellationToken ct)
    {
        if(database.ExpectedInstallationId()!=expected) throw new InvalidOperationException("Installation identity does not match.");
        if(!Directory.Exists(State)) return null;
        using var gate=Acquire();
        var options=ReadOptions(expected);
        var (due,_)=Schedule(options,DateTimeOffset.UtcNow);
        if(due is not {} scheduled) return null;
        var attempts=ReadHistory(expected,ct).Where(row=>SameOccurrence(row,scheduled)).ToArray();
        if(attempts.Any(row=>row.Status=="Succeeded") || attempts.Length>options.Retries) return null;
        if(!options.CatchUp && attempts.Length==0 && DateTimeOffset.UtcNow-scheduled>=TimeSpan.FromMinutes(2)) return null;
        if(attempts.FirstOrDefault() is {} latest &&
            (!latest.Retryable || DateTimeOffset.UtcNow<(latest.CompletedUtc??latest.StartedUtc).AddMinutes(options.RetryMinutes))) return null;
        return await CreateAsync(expected,options,"Automatic","Installation scheduler",options.Destination,scheduled,null,ct);
    }

    private static bool SameOccurrence(BackupRun run,DateTimeOffset scheduled)=>
        run.Type=="Automatic" && (run.ScheduledUtc==scheduled ||
            run.LocalOccurrence==DateOnly.FromDateTime(scheduled.LocalDateTime));

    public async Task RunLoopAsync(CancellationToken ct)
    {
        var id=database.ExpectedInstallationId();
        using var timer=new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try {await RunScheduledAsync(id,ct);}
            catch(Exception error) when(IsOperational(error) && !ct.IsCancellationRequested)
            { System.Diagnostics.Trace.TraceWarning("database-backup-scheduler-"+Failure(error).Category); }
        } while(await timer.WaitForNextTickAsync(ct));
    }

    private static (DateTimeOffset? Due,DateTimeOffset? Next) Schedule(BackupOptions options,DateTimeOffset now)
    {
        if(!options.Enabled) return (null,null);
        var zone=TimeZoneInfo.Local;
        var local=TimeZoneInfo.ConvertTime(now,zone);
        DateTimeOffset At(DateTime date)
        {
            var wall=date.AddHours(options.Hour).AddMinutes(options.Minute);
            while(zone.IsInvalidTime(wall)) wall=wall.AddMinutes(1);
            return new DateTimeOffset(wall,zone.GetUtcOffset(wall)).ToUniversalTime();
        }
        var today=At(local.Date);
        var latest=today<=now?today:At(local.Date.AddDays(-1));
        var next=today>now?today:At(local.Date.AddDays(1));
        return (latest>=options.EnabledUtc?latest:null,next);
    }

    private BackupOptions ReadOptions(Guid id)
    {
        if(!File.Exists(SettingsPath)) return new(id);
        var options=Read<BackupOptions>(SettingsPath);
        if(options.InstallationId!=id || options.Hour is <0 or >23 || options.Minute is <0 or >59 ||
            options.RetryMinutes is <1 or >1440 || options.Retries is <0 or >20 || options.RetentionDays is <0 or >36500)
            throw new InvalidOperationException("Invalid installation backup settings.");
        return options;
    }

    private FileStream Acquire()
    {
        EnsurePrivateFolder(State);
        try {return new FileStream(Path.Combine(State,"operation.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
        catch(IOException error) when((error.HResult&65535) is 32 or 33)
        {throw new BackupProblem("Busy","Another backup or settings update is running.",true);}
    }

    private long CheckDestination(string destination,bool probe)
    {
        if(!Path.IsPathFullyQualified(destination)) throw new BackupProblem("DestinationInvalid","Choose an absolute backup folder.");
        var full=Path.GetFullPath(destination);
        if(string.Equals(full,Source,StringComparison.OrdinalIgnoreCase))
            throw new BackupProblem("DestinationInvalid","Choose a folder separate from the active database file.");
        if(!Directory.Exists(full)) throw new BackupProblem("DestinationUnavailable","Reconnect the backup drive or network folder.",true);
        if(!GetDiskFreeSpaceEx(full,out var available,out _,out _))
            throw new BackupProblem("StorageUnavailable","The free space at the backup destination could not be read.",true);
        var size=new FileInfo(Source).Length;
        var wal=new FileInfo(Source+"-wal");
        if(wal.Exists) size=checked(size+wal.Length);
        if(available<(ulong)checked(size*2+1024*1024))
            throw new BackupProblem("InsufficientStorage","Free space at the chosen destination before retrying.",true);
        if(probe)
        {
            using var file=new FileStream(Path.Combine(full,$".gts-write-{Guid.NewGuid():N}"),FileMode.CreateNew,
                FileAccess.Write,FileShare.None,4096,FileOptions.DeleteOnClose);
            file.WriteByte(0);
            file.Flush(true);
        }
        return (long)Math.Min(available,(ulong)long.MaxValue);
    }

    private static void EnsurePrivateFolder(string path)
    {
        if(!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var identity=WindowsIdentity.GetCurrent();
        var owner=identity.User??throw new UnauthorizedAccessException("Windows backup identity is unavailable.");
        var allowed=new HashSet<SecurityIdentifier>
        {
            owner,new(WellKnownSidType.LocalSystemSid,null),new(WellKnownSidType.BuiltinAdministratorsSid,null)
        };
        var directory=new DirectoryInfo(path);
        if(!directory.Exists)
        {
            var security=new DirectorySecurity();
            security.SetOwner(owner);
            security.SetAccessRuleProtection(true,false);
            foreach(var sid in allowed)
                security.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            directory.Create(security);
            directory.Refresh();
        }
        if((directory.Attributes&FileAttributes.ReparsePoint)!=0)
            throw new BackupProblem("UnsafeDirectory","The managed backup directory cannot be a filesystem link.");
        var acl=directory.GetAccessControl(AccessControlSections.Access|AccessControlSections.Owner);
        if(!owner.Equals(acl.GetOwner(typeof(SecurityIdentifier))) || !acl.AreAccessRulesProtected)
            throw new BackupProblem("UnprotectedDirectory","Choose a destination where GTS Billing can maintain a private backup directory.");
        foreach(FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier)))
            if(rule.AccessControlType==AccessControlType.Allow &&
                (rule.IdentityReference is not SecurityIdentifier sid || !allowed.Contains(sid)))
                throw new BackupProblem("UnprotectedDirectory","Broad filesystem access is enabled on the managed backup directory.");
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
    [return:System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(string directory,out ulong free,out ulong total,out ulong totalFree);

    private async Task<BackupRun> CreateAsync(Guid id,BackupOptions options,string type,string actor,string destination,
        DateTimeOffset? scheduled,IProgress<string>? progress,CancellationToken ct)
    {
        var runId=Guid.NewGuid();
        var started=DateTimeOffset.UtcNow;
        var name=$"GTSBilling_{type}_{started:yyyyMMdd_HHmmss}_{runId:N}";
        var managedRoot=Path.Combine(destination,"GTS_Backups");
        var parent=Path.Combine(managedRoot,type);
        var package=Path.Combine(parent,name);
        var pending=package+".incomplete";
        var run=new BackupRun(runId,id,type,actor,destination,package,scheduled,started,Compressed:options.Compress,
            Version:typeof(DatabaseBackups).Assembly.GetName().Version?.ToString(),SourceDatabase:Source,
            LocalOccurrence:scheduled is {} occurrence?DateOnly.FromDateTime(occurrence.LocalDateTime):null);
        Directory.CreateDirectory(Journal);
        WriteAtomic(JournalPath(run.Id),run,false);
        try
        {
            if(database.ExpectedInstallationId()!=id) throw new BackupProblem("IdentityMismatch","The installation identity changed.");
            progress?.Report("Checking destination and source identity…");
            _=CheckDestination(destination,true);
            EnsurePrivateFolder(managedRoot);
            EnsurePrivateFolder(parent);
            var marker=await File.ReadAllBytesAsync(Source+".installation.json",ct);
            Directory.CreateDirectory(pending);
            var snapshot=Path.Combine(pending,name+".db");
            string[] expected;
            await using(var db=database.OpenExistingReadOnly())
            {
                await db.Database.OpenConnectionAsync(ct);
                await VerifyIdentityAsync(db,id,ct);
                expected=(await db.Database.GetAppliedMigrationsAsync(ct)).ToArray();
                if(DatabaseStartupException.CompareHistory(db.Database.GetMigrations().ToArray(),expected) is {} mismatch) throw mismatch;
                await using var destinationDb=Connect(snapshot,SqliteOpenMode.ReadWriteCreate);
                await destinationDb.OpenAsync(ct);
                progress?.Report("Taking an online database snapshot…");
                await SnapshotAsync((SqliteConnection)db.Database.GetDbConnection(),destinationDb,ct);
            }
            progress?.Report("Verifying the backup database…");
            await VerifySnapshotAsync(snapshot,id,expected,ct);
            var currentMarker=await File.ReadAllBytesAsync(Source+".installation.json",ct);
            if(!marker.SequenceEqual(currentMarker))
                throw new BackupProblem("IdentityMismatch","The installation marker changed while the backup was running.",true);
            var markerPath=Path.Combine(pending,"source.installation.json");
            await File.WriteAllBytesAsync(markerPath,marker,ct);
            var dbHash=await HashAsync(snapshot,ct);
            var payload=snapshot;
            if(options.Compress)
            {
                progress?.Report("Compressing and verifying the package…");
                payload=Path.Combine(pending,name+".zip");
                using(var zip=ZipFile.Open(payload,ZipArchiveMode.Create))
                {
                    await using var input=File.OpenRead(snapshot);
                    await using var output=zip.CreateEntry("database.db",CompressionLevel.Optimal).Open();
                    await input.CopyToAsync(output,ct);
                }
                await VerifyZipAsync(payload,dbHash,ct);
                File.Delete(snapshot);
            }
            run=run with {Status="Succeeded",CompletedUtc=DateTimeOffset.UtcNow,FileName=Path.GetFileName(payload),
                Size=new FileInfo(payload).Length,Sha256=await HashAsync(payload,ct),DatabaseSha256=dbHash,
                MarkerSha256=Convert.ToHexString(SHA256.HashData(marker)),Migrations=expected,
                Protection="PlaintextDevelopment",Integrity="ok",ForeignKeyViolations=0};
            WriteAtomic(Path.Combine(pending,"manifest.json"),run,false);
            ct.ThrowIfCancellationRequested();
            Directory.Move(pending,package);
        }
        catch(Exception error) when(IsOperational(error) || error is OperationCanceledException)
        {
            var failure=Failure(error);
            run=run with {CompletedUtc=DateTimeOffset.UtcNow,Status=error is OperationCanceledException?"Incomplete":"Failed",
                Retryable=failure.Retryable,Failure=failure.Category+" — "+failure.Message,FileName=null,Sha256=null,
                DatabaseSha256=null,MarkerSha256=null,Migrations=null,Size=0,Integrity=null,ForeignKeyViolations=null};
        }
        WriteAtomic(JournalPath(run.Id),run,true);
        Finished?.Invoke(run);
        return run;
    }

    private static async Task SnapshotAsync(SqliteConnection source,SqliteConnection destination,CancellationToken ct)
    {
        using var backup=raw.sqlite3_backup_init(destination.Handle!,"main",source.Handle!,"main");
        if(backup.IsInvalid) throw new BackupProblem("SnapshotFailed","SQLite could not start the online snapshot.");
        var total=System.Diagnostics.Stopwatch.StartNew();
        var deadline=System.Diagnostics.Stopwatch.StartNew();
        var consecutiveWait=TimeSpan.FromSeconds(15);
        while(true)
        {
            ct.ThrowIfCancellationRequested();
            if(total.Elapsed>TimeSpan.FromMinutes(10)) throw new BackupProblem("SnapshotTimeout","The snapshot could not complete within ten minutes.",true);
            var result=raw.sqlite3_backup_step(backup,128);
            if(result==raw.SQLITE_DONE) return;
            if(result==raw.SQLITE_OK) {deadline.Restart();await Task.Yield();continue;}
            if(result is raw.SQLITE_BUSY or raw.SQLITE_LOCKED && deadline.Elapsed<consecutiveWait)
            {await Task.Delay(150,ct);continue;}
            if(result is raw.SQLITE_BUSY or raw.SQLITE_LOCKED) throw new BackupProblem("DatabaseBusy","The database remained busy. Retry after active operations finish.",true);
            throw new BackupProblem("SnapshotFailed","SQLite could not finish the online snapshot.");
        }
    }

    private static SqliteConnection Connect(string path,SqliteOpenMode mode)=>new(new SqliteConnectionStringBuilder
        {DataSource=path,Mode=mode,Pooling=false,ForeignKeys=true,DefaultTimeout=5}.ToString());

    private static async Task VerifyIdentityAsync(BillingDbContext db,Guid id,CancellationToken ct)
    {
        if(!await db.Set<Installation>().AnyAsync(x=>x.Id==id && x.DatabaseMode=="PlaintextDevelopment",ct) ||
            !await db.Set<DatabaseSecurityMetadata>().AnyAsync(x=>x.InstallationId==id && x.Mode=="PlaintextDevelopment" &&
                x.KeyGenerationId==null && x.CipherProfile==null,ct))
            throw new BackupProblem("ProtectionOrIdentity","The installation identity or database protection mode is unsupported.");
    }

    private static async Task VerifySnapshotAsync(string file,Guid id,string[] expected,CancellationToken ct)
    {
        await using var connection=Connect(file,SqliteOpenMode.ReadOnly);
        await connection.OpenAsync(ct);
        await DatabasePreservation.VerifyIntegrityAsync(connection,ct);
        var options=new DbContextOptionsBuilder<BillingDbContext>().UseSqlite(connection).Options;
        await using var db=new BillingDbContext(options);
        await VerifyIdentityAsync(db,id,ct);
        if(!(await db.Database.GetAppliedMigrationsAsync(ct)).SequenceEqual(expected,StringComparer.Ordinal))
            throw new BackupProblem("MigrationMismatch","The snapshot does not match the expected migration history.");
    }

    private static async Task VerifyZipAsync(string path,string hash,CancellationToken ct)
    {
        using var zip=ZipFile.OpenRead(path);
        if(zip.Entries.Count!=1 || zip.GetEntry("database.db") is not {} entry)
            throw new BackupProblem("CompressionFailed","The backup archive contents are invalid.");
        await using var stream=entry.Open();
        if(Convert.ToHexString(await SHA256.HashDataAsync(stream,ct))!=hash)
            throw new BackupProblem("CompressionFailed","The archive contents differ from the verified database.");
    }

    internal IReadOnlyList<BackupRun> ReadHistory(Guid id,CancellationToken ct)
    {
        if(!Directory.Exists(Journal)) return [];
        var rows=new List<BackupRun>();
        foreach(var file in Directory.EnumerateFiles(Journal,"*.json"))
        {
            ct.ThrowIfCancellationRequested();
            var run=Read<BackupRun>(file);
            if(run.InstallationId!=id || Path.GetFileNameWithoutExtension(file)!=run.Id.ToString("N")) continue;
            if(run.Status=="Incomplete" && File.Exists(Path.Combine(run.Package,"manifest.json")))
            {
                var manifest=Read<BackupRun>(Path.Combine(run.Package,"manifest.json"));
                if(manifest.Id==run.Id && manifest.InstallationId==id && manifest.Package==run.Package && manifest.Status=="Succeeded")
                    run=manifest;
            }
            rows.Add(run);
        }
        return rows.OrderByDescending(row=>row.StartedUtc).ToArray();
    }

    internal async Task VerifyExistingAsync(Guid id,Guid runId,CancellationToken ct)
    {
        using var gate=Acquire();
        var run=ReadHistory(id,ct).SingleOrDefault(row=>row.Id==runId);
        if(run is not {Status:"Succeeded",FilePath:{ } file,Migrations:{ } migrations} ||
            !File.Exists(file) || !File.Exists(run.ManifestPath))
            throw new BackupProblem("MissingBackup","The completed backup or its manifest is missing.");
        var manifest=Read<BackupRun>(run.ManifestPath!);
        if(manifest.Id!=run.Id || manifest.InstallationId!=id || manifest.Sha256!=run.Sha256 ||
            await HashAsync(file,ct)!=run.Sha256 ||
            await HashAsync(Path.Combine(run.Package,"source.installation.json"),ct)!=run.MarkerSha256)
            throw new BackupProblem("VerificationFailed","The backup no longer matches its published fingerprints.");
        if(run.Compressed) await VerifyZipAsync(file,run.DatabaseSha256!,ct);
        else await VerifySnapshotAsync(file,id,migrations,ct);
    }

    internal static bool Available(BackupRun row)=>row.FilePath is {} file && File.Exists(file) && File.Exists(row.ManifestPath);

    internal static IReadOnlyList<BackupRun> RetentionPreview(BackupOverview data,DateTimeOffset now)
    {
        if(data.Options.RetentionDays==0) return [];
        var successes=data.History.Where(row=>row.Status=="Succeeded" && Available(row)).ToArray();
        return successes.Where(row=>row.Type=="Automatic").Skip(2)
            .Where(row=>row.Id!=successes.First().Id && row.CompletedUtc<now.AddDays(-data.Options.RetentionDays)).ToArray();
    }

    private string JournalPath(Guid id)=>Path.Combine(Journal,id.ToString("N")+".json");
    private static T Read<T>(string path)=>JsonSerializer.Deserialize<T>(File.ReadAllBytes(path))
        ?? throw new InvalidOperationException("Backup metadata could not be read.");
    private static void WriteAtomic<T>(string path,T value,bool overwrite)
    {
        var temporary=path+$".{Guid.NewGuid():N}.pending";
        using(var file=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            JsonSerializer.Serialize(file,value,new JsonSerializerOptions {WriteIndented=true});
            file.Flush(true);
        }
        File.Move(temporary,path,overwrite);
    }
    private static async Task<string> HashAsync(string path,CancellationToken ct)
    {
        await using var stream=File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream,ct));
    }
    internal static bool IsOperational(Exception error)=>error is IOException or UnauthorizedAccessException or ArgumentException
        or InvalidOperationException or System.Data.Common.DbException or JsonException or BackupProblem or DatabaseStartupException;
    internal static (string Category,string Message,bool Retryable) Failure(Exception error)=>error switch
    {
        BackupProblem problem=>(problem.Category,problem.Message,problem.Retryable),
        DatabaseStartupException startup when startup.Problem==DatabaseStartupProblem.IntegrityFailure=>
            ("IntegrityFailure","The database failed SQLite integrity or foreign-key verification.",false),
        DatabaseStartupException=>("InstallationUnavailable","Check the database installation marker and migration history.",false),
        UnauthorizedAccessException=>("AccessDenied","Check authorization and filesystem access.",false),
        SqliteException sqlite when sqlite.SqliteErrorCode is 5 or 6=>("DatabaseBusy","SQLite is busy. Retry later.",true),
        SqliteException=>("SQLiteFailure","SQLite could not read or write the backup.",false),
        OperationCanceledException=>("Interrupted","The backup did not complete.",true),
        IOException=>("StorageFailure","Check the backup destination and available space.",true),
        ArgumentException=>("InvalidSettings","Check the backup path and settings.",false),
        _=>("BackupFailed","Check the installation and backup metadata.",false)
    };
    private sealed class BackupProblem(string category,string message,bool retryable=false):Exception(message)
    {
        public string Category=>category;
        public bool Retryable=>retryable;
    }
}
