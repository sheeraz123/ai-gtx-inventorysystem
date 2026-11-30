using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace GTS.Billing.Infrastructure;

internal sealed class MigrationFailureDiagnostics : DbCommandInterceptor
{
    internal sealed record CommandFailure(string Source,string Sha256,int Length,string? FirstSchemaObject);
    internal sealed record ExceptionDetail(string Type,int? SqliteCode,int? ExtendedCode,string? StackTrace);
    internal CommandFailure? Failure { get; private set; }

    public override void CommandFailed(DbCommand command,CommandErrorEventData data)=>Capture(command,data);

    public override Task CommandFailedAsync(DbCommand command,CommandErrorEventData data,CancellationToken cancellationToken=default)
    {
        Capture(command,data);
        return Task.CompletedTask;
    }

    private void Capture(DbCommand command,CommandErrorEventData data)
    {
        try
        {
            var sql=command.CommandText;
            var schema=Regex.Match(sql,@"\b(?:CREATE|DROP|ALTER)\s+(?:UNIQUE\s+)?(?:TABLE|TRIGGER|INDEX|VIEW)\s+(\w+)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(50));
            Failure??=new(data.CommandSource.ToString(),Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sql))),
                sql.Length,schema.Success?schema.Groups[1].Value:null);
        }
        catch(Exception) { /* Never replace the original command failure. */ }
    }

    internal static IReadOnlyList<ExceptionDetail> Describe(Exception error)
    {
        var chain=new List<ExceptionDetail>();
        for(Exception? item=error;item is not null;item=item.InnerException)
        {
            var sqlite=item as SqliteException;
            chain.Add(new(item.GetType().FullName??item.GetType().Name,sqlite?.SqliteErrorCode,sqlite?.SqliteExtendedErrorCode,item.StackTrace));
        }
        return chain;
    }
}
