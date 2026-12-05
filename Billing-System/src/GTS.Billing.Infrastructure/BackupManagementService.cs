using GTS.Billing.Application;

namespace GTS.Billing.Infrastructure;

public sealed class BackupManagementService(DatabaseBackups backups,AuthenticationService authentication,IApplicationOperationCoordinator operations)
{
    private Task<T> Run<T>(string permission,Func<Guid,AuthenticatedIdentity,CancellationToken,Task<T>> operation,
        CancellationToken ct)=>Task.Run(async ()=>
    {
        T result=default!;
        await operations.RunAsync(async token=>result=await authentication.RunAuthenticatedAsync(async actor=>
        {
            var installation=await backups.AuthorizeAsync(actor,permission,token);
            return await operation(installation,actor,token);
        },token),ct);
        return result;
    },ct);

    public async Task<IReadOnlySet<string>> PermissionsAsync(CancellationToken ct)
    {
        var permissions=new HashSet<string>();
        foreach(var permission in new[]{"View","Create","Settings","History","Verify","Export","Retention"})
        {
            try {await Run(permission,(_,_,_)=>Task.FromResult(true),ct);permissions.Add(permission);}
            catch(UnauthorizedAccessException) { }
        }
        return permissions;
    }

    public Task<BackupOverview> DashboardAsync(CancellationToken ct)=>
        Run("View",async (id,_,token)=>
        {
            var data=await backups.OverviewAsync(id,token);
            return data with {History=data.History.Select(row=>row with {Operator="",SourceDatabase=null}).ToArray()};
        },ct);
    public Task<BackupOverview> SettingsAsync(CancellationToken ct)=>Run("Settings",async (id,_,token)=>
        (await backups.OverviewAsync(id,token)) with {History=[]},ct);
    public Task<long> ValidateAsync(string destination,CancellationToken ct)=>Run("Settings",(_,_,_)=>Task.FromResult(backups.Validate(destination)),ct);
    public Task SaveAsync(BackupOptions options,CancellationToken ct)=>Run("Settings",async (id,actor,token)=>
    {
        await backups.SaveAsync(id,options,actor,token);
        return true;
    },ct);
    public Task<BackupRun> CreateAsync(string? destination,IProgress<string> progress,CancellationToken ct)=>
        Run("Create",(id,actor,token)=>backups.ManualAsync(id,actor.Username,destination,progress,token),ct);
    public Task<IReadOnlyList<BackupRun>> HistoryAsync(bool export,CancellationToken ct)=>
        Run(export?"Export":"History",(id,_,token)=>Task.FromResult(backups.ReadHistory(id,token)),ct);
    public Task VerifyAsync(Guid backupId,CancellationToken ct)=>Run("Verify",async (id,_,token)=>
    {
        await backups.VerifyExistingAsync(id,backupId,token);
        return true;
    },ct);
    public Task<IReadOnlyList<BackupRun>> RetentionAsync(CancellationToken ct)=>Run("Retention",async (id,_,token)=>
        DatabaseBackups.RetentionPreview(await backups.OverviewAsync(id,token),DateTimeOffset.UtcNow),ct);
    public static bool Available(BackupRun backup)=>DatabaseBackups.Available(backup);
    public static string Error(Exception error)=>DatabaseBackups.Failure(error).Message;
}
