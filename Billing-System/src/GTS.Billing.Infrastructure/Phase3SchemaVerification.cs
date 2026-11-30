using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace GTS.Billing.Infrastructure;

internal static partial class Phase3SchemaVerification
{
    private sealed record Definition(string Type,string Script);

    [GeneratedRegex(@"^\s*(?<verb>CREATE|DROP)\s+(?:UNIQUE\s+)?(?<type>TABLE|INDEX|VIEW|TRIGGER)\s+(?:IF\s+(?:NOT\s+)?EXISTS\s+)?(?<name>[a-zA-Z_][a-zA-Z0-9_]*)",RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SchemaStatements();

    [GeneratedRegex(@"'(?:''|[^'])*'|""(?:""""|[^""])*""|\s+")]
    private static partial Regex Whitespace();

    private static string Normalize(string sql)=>Whitespace().Replace(sql,match=>char.IsWhiteSpace(match.Value[0])?"":match.Value);

    internal static async Task<int> VerifyAsync(BillingDbContext db,SqliteConnection connection,
        IReadOnlyList<string> chain,IReadOnlySet<string> priorTableNames,CancellationToken ct)
    {
        var assembly=db.GetService<IMigrationsAssembly>();
        var expected=new Dictionary<string,Definition>(StringComparer.Ordinal);
        foreach(var id in chain)
        {
            var migration=assembly.CreateMigration(assembly.Migrations[id],db.Database.ProviderName!);
            foreach(var operation in migration.UpOperations)
            {
                if(operation is not SqlOperation {SuppressTransaction:false} sql)
                    throw new InvalidOperationException("The reviewed Phase 3 schema requires transactional SQL migration operations.");
                var script=Normalize(sql.Sql);
                foreach(Match match in SchemaStatements().Matches(sql.Sql))
                {
                    var name=match.Groups["name"].Value;
                    if(name.StartsWith("BeforeRefund",StringComparison.Ordinal) ||
                        name.StartsWith("BeforeAdjustment",StringComparison.Ordinal)) continue;
                    if(match.Groups["verb"].Value.Equals("DROP",StringComparison.OrdinalIgnoreCase))
                        expected.Remove(name);
                    else
                        expected[name]=new(match.Groups["type"].Value.ToLowerInvariant(),script);
                }
            }
        }
        var objectCount=expected.Count;
        var newTables=expected.Where(x=>x.Value.Type=="table" && !priorTableNames.Contains(x.Key)).Select(x=>x.Key).ToArray();
        await using var command=connection.CreateCommand();
        command.CommandText="SELECT type,name,sql FROM sqlite_schema WHERE sql IS NOT NULL";
        await using(var rows=await command.ExecuteReaderAsync(ct))
        while(await rows.ReadAsync(ct))
        {
            var name=rows.GetString(1);
            var definition=rows.GetString(2);
            if(definition.Contains("BeforeRefund",StringComparison.OrdinalIgnoreCase) ||
                definition.Contains("BeforeAdjustment",StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The final schema references a migration archive.");
            if(!expected.Remove(name,out var required)) continue;
            if(rows.GetString(0)!=required.Type || !required.Script.Contains(Normalize(definition).TrimEnd(';')+";",StringComparison.Ordinal))
                throw new InvalidOperationException($"Unexpected Phase 3 schema definition for {name}.");
        }
        if(expected.Count!=0)
            throw new InvalidOperationException("Missing Phase 3 schema objects: "+string.Join(", ",expected.Keys));
        foreach(var table in newTables)
        {
            command.CommandText="SELECT EXISTS(SELECT 1 FROM \""+table+"\")";
            if(Convert.ToInt64(await command.ExecuteScalarAsync(ct))!=0)
                throw new InvalidOperationException($"A schema-only upgrade added unexpected rows to {table}.");
        }
        return objectCount;
    }
}
