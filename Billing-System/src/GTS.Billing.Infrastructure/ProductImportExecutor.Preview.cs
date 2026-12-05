using System.Security.Cryptography;
using System.Text.Json;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

public sealed partial class ProductImportExecutor
{
    public async Task<ProductImportPreview?> PreviewAsync(Guid company,AuthenticatedIdentity actor,
        ImportSheet sheet,string workbookFingerprint,CancellationToken ct)
    {
        await using var db=database.OpenExistingReadOnly();
        await db.Database.OpenConnectionAsync(ct);
        await using var transaction=((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred:true);
        await using var enlisted=await db.Database.UseTransactionAsync(transaction,ct);
        var target=await AuthorizedCompanyAsync(db,company,actor,ct);
        if(target is null) return null;
        var source=ProductImportSource.Read(sheet,target.Code,ct);
        if(source.Diagnostics.Count>0)
            throw new InvalidOperationException(string.Join(" ",source.Diagnostics.Select(d=>d.Message)));
        return await ProjectAsync(db,company,target.Code,actor.UserId,source,workbookFingerprint,ct);
    }

    private async Task<Company?> AuthorizedCompanyAsync(BillingDbContext db,Guid company,AuthenticatedIdentity actor,CancellationToken ct)
    {
        if(await ScopedAccess.VerifyAsync(db,database.ExpectedInstallationId(),actor,ct)!=CompanyOutcome.Success)
            return null;
        if(!await ScopedAccess.IsSuperAdminAsync(db,actor.UserId,ct) &&
            !(await ScopedAccess.ResolveAsync(db,actor.UserId,company,ct)).Contains("Product.View")) return null;
        return await db.Set<Company>().AsNoTracking().SingleOrDefaultAsync(x=>x.Id==company && x.IsActive &&
            db.Set<CompanySelection>().Any(selection=>selection.CompanyId==x.Id),ct);
    }

    private static async Task<ProductImportPreview> ProjectAsync(BillingDbContext db,Guid company,string companyCode,Guid actor,
        ProductImportSourceResult source,string workbookFingerprint,CancellationToken ct)
    {
        var categories=db.Set<ProductCategory>().Where(x=>x.CompanyId==company);
        var products=db.Set<Product>().Where(x=>x.CompanyId==company);
        var choices=await categories.Select(x=>new CatalogCategory(x.Id,x.Name,x.Active,x.Code)).ToArrayAsync(ct);
        var ids=await products.OrderBy(x=>x.Id).Select(x=>x.Id).ToArrayAsync(ct);
        var taxIds=(await db.Set<ProductTaxProfile>().Where(x=>x.CompanyId==company).Select(x=>x.ProductId).ToArrayAsync(ct)).ToHashSet();
        var batches=await db.Set<AuditEvent>().Where(x=>x.CompanyId==company && x.RecordType=="ProductImportBatch" &&
            x.Action=="Completed" && x.RecordId!=null).Select(x=>new {x.RecordId,x.ChangesJson}).ToArrayAsync(ct);
        var operationIds=batches.Where(x=>
        {
            using var data=JsonDocument.Parse(x.ChangesJson);
            return data.RootElement.TryGetProperty("Sha256",out var hash) &&
                string.Equals(hash.GetString(),workbookFingerprint,StringComparison.OrdinalIgnoreCase);
        }).Select(x=>x.RecordId).ToArray();
        var committed=await db.Set<AuditEvent>().Where(x=>x.CompanyId==company && x.RecordType=="ProductImportOutcome" &&
            operationIds.Contains(x.RecordId) && (x.Action=="Inserted" || x.Action=="Updated" || x.Action=="Unchanged"))
            .Select(x=>x.ChangesJson).ToArrayAsync(ct);
        var aliases=committed.Select(json=>JsonSerializer.Deserialize<ProductImportOutcome>(json))
            .OfType<ProductImportOutcome>().Where(x=>x.ProductId.HasValue && !string.IsNullOrWhiteSpace(x.Code))
            .ToLookup(x=>x.ProductId!.Value,x=>x.Code);
        var destinations=new List<ProductImportDestination>();
        foreach(var id in ids)
        {
            var record=await ProductCatalogStore.ProductAsync(db,new(CatalogAction.Get,true,company,id),company,actor,
                categories,products,null,false,false,ct);
            if(record.Outcome!=CompanyOutcome.Success || record.Detail is null)
                throw new InvalidOperationException("Current product evidence could not be read.");
            destinations.Add(new(record.Detail,taxIds.Contains(id),aliases[id].Distinct(StringComparer.Ordinal).ToArray()));
        }
        var settings=await SettingsStore.ReadCompanyAsync(db,company,ct);
        var proposals=ProductImportMatching.Build(source,destinations,choices,settings.Get(ProductFormConfiguration.DefaultCategory),ct);
        var eligible=proposals.Where(x=>x.Action is ProductImportAction.Insert or ProductImportAction.Update).ToArray();
        var units=await db.Set<UnitOfMeasure>().Where(x=>x.CompanyId==company).OrderBy(x=>x.Id).ToArrayAsync(ct);
        var classifications=await db.Set<TaxClassification>().Where(x=>x.CompanyId==company).OrderBy(x=>x.Id).ToArrayAsync(ct);
        var rates=await db.Set<GstRateDefinition>().Where(x=>x.CompanyId==company).OrderBy(x=>x.Id).ToArrayAsync(ct);
        var assignments=await db.Set<TaxClassificationRateAssignment>().Where(x=>x.CompanyId==company).OrderBy(x=>x.Id).ToArrayAsync(ct);
        var tax=eligible.Where(x=>x.NeedsTaxProfile).ToArray();
        var missingHsn=tax.Select(x=>(Type:x.Draft!.Kind=="Goods"?"HSN":"SAC",Code:x.Draft.Hsn)).Distinct()
            .Count(h=>!classifications.Any(c=>c.Type==h.Type && c.Code==h.Code));
        var missingUnits=eligible.Where(x=>x.Action==ProductImportAction.Insert).Select(x=>x.Draft!.BaseUnit).Distinct()
            .Count(code=>!units.Any(u=>ProductImportMasters.NormalizeUnit(u.Code)==code ||
                ProductImportMasters.NormalizeUnit(u.Name)==code || ProductImportMasters.NormalizeUnit(u.Symbol)==code));
        var today=DateOnly.FromDateTime(DateTime.Today);
        var missingRates=tax.Select(x=>(x.Draft!.GstRate,x.Source.GstEffectiveFrom)).Distinct().Count(t=>
            t.GstRate is >0 && t.GstEffectiveFrom is DateOnly from && !rates.Any(r=>r.Total==t.GstRate &&
                r.Treatment==TaxTreatment.Taxable && r.Cgst==t.GstRate/2 && r.Sgst==t.GstRate/2 && r.Igst==t.GstRate &&
                r.Cess==0 && r.Utgst is null && r.From<=from && (r.To is null || r.To>today)));
        var fingerprint=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Proposals=ProjectionFingerprint(proposals),units,classifications,rates,assignments
        })));
        return new(companyCode,proposals,fingerprint,missingHsn,missingUnits,missingRates,ids.Length);
    }

    private async Task<string?> CreateBackupAsync(Guid company,AuthenticatedIdentity actor,Guid operation,CancellationToken ct)
    {
        await using var db=database.OpenExistingReadOnly();
        await db.Database.OpenConnectionAsync(ct);
        if(await AuthorizedCompanyAsync(db,company,actor,ct) is null) return null;
        var source=(SqliteConnection)db.Database.GetDbConnection();
        var path=source.DataSource;
        var directory=Path.Combine(Path.GetDirectoryName(path)!,".local","product-import-backups",operation.ToString("N"));
        Directory.CreateDirectory(directory);
        var backup=Path.Combine(directory,"before-import.db");
        var marker=await File.ReadAllBytesAsync(path+".installation.json",ct);
        var expected=await DatabasePreservation.CaptureAsync(source,null,ct);
        using(new FileStream(backup,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {}
        await using(var destination=new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource=backup,Mode=SqliteOpenMode.ReadWrite,Pooling=false
        }.ToString()))
        {
            await destination.OpenAsync(ct);
            source.BackupDatabase(destination);
            await DatabasePreservation.VerifyIntegrityAsync(destination,ct);
            DatabasePreservation.Verify(expected,await DatabasePreservation.CaptureAsync(destination,expected,ct));
        }
        await File.WriteAllBytesAsync(Path.Combine(directory,"before-import.installation.json"),marker,ct);
        await using var stream=File.OpenRead(backup);
        var hash=Convert.ToHexString(await SHA256.HashDataAsync(stream,ct));
        await File.WriteAllTextAsync(Path.Combine(directory,"verified-backup.json"),JsonSerializer.Serialize(new
        {
            BackupSha256=hash,MarkerSha256=Convert.ToHexString(SHA256.HashData(marker)),InstallationId=database.ExpectedInstallationId()
        }),ct);
        return backup;
    }
}
