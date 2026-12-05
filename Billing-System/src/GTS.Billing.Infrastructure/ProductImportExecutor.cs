using System.Security.Cryptography;
using System.Text.Json;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;

namespace GTS.Billing.Infrastructure;

public sealed record ProductImportOutcome(string Code,string Outcome,Guid? ProductId,string? Reason,
    IReadOnlyList<ProductImportMasterReference> Masters);
public sealed record ProductImportExecution(CompanyOutcome Status,Guid OperationId,
    IReadOnlyList<ProductImportOutcome> Outcomes,string? Message=null,string? Backup=null);
public sealed record ProductImportPreview(string CompanyCode,IReadOnlyList<ProductImportProposal> Proposals,
    string Fingerprint,int NewHsn,int NewUnits,int NewRates,int ProductCount);

public sealed partial class ProductImportExecutor(DevelopmentDatabase database,IImportSourceReader reader)
{
    public async Task<ProductImportExecution> ExecuteAsync(Guid company,AuthenticatedIdentity actor,Guid operation,
        string fileName,string worksheet,string fingerprint,Stream workbook,string approvedProjection,CancellationToken ct)
    {
        ProductImportExecution Stop(CompanyOutcome status,string message)=>new(status,operation,[],message);
        if(company==Guid.Empty || operation==Guid.Empty) return Stop(CompanyOutcome.InvalidInput,"Invalid import identity.");
        var parsed=await reader.ReadAsync(fileName,workbook,cancellationToken:ct);
        if(parsed.HasStructuralErrors || parsed.Source is not { } file ||
            !file.Sha256.Equals(fingerprint,StringComparison.OrdinalIgnoreCase) ||
            parsed.Sheets.SingleOrDefault(s=>s.Name==worksheet) is not { } sheet)
            return Stop(CompanyOutcome.InvalidInput,"The workbook, fingerprint or worksheet differs from the approved source.");

        var commitStarted=false;
        try
        {
            var backup=await CreateBackupAsync(company,actor,operation,ct);
            if(backup is null) return Stop(CompanyOutcome.Forbidden,"Could not authorize a backup for the selected company.");
            await using var db=database.OpenExisting();
            await using var transaction=await db.Database.BeginTransactionAsync(ct);
            var auth=await ScopedAccess.VerifyAsync(db,database.ExpectedInstallationId(),actor,ct);
            if(auth!=CompanyOutcome.Success) return Stop(auth,"The current application session is unavailable.");
            var target=await db.Set<Company>().AsNoTracking().SingleOrDefaultAsync(x=>x.Id==company && x.IsActive &&
                db.Set<CompanySelection>().Any(selection=>selection.CompanyId==x.Id),ct);
            if(target is null) return Stop(CompanyOutcome.Conflict,"Select the approved destination company.");
            var admin=await ScopedAccess.IsSuperAdminAsync(db,actor.UserId,ct);
            var grants=admin?null:await ScopedAccess.ResolveAsync(db,actor.UserId,company,ct);
            bool Can(string permission)=>admin || grants!.Contains(permission);
            if(!Can("Product.View")) return Stop(CompanyOutcome.Forbidden,"Product View permission is required.");
            var operationKey=operation.ToString("D");
            if(await db.Set<AuditEvent>().AnyAsync(x=>x.RecordType=="ProductImportBatch" && x.RecordId==operationKey,ct))
                return Stop(CompanyOutcome.Conflict,"This operation already committed. Read its audit outcomes before submitting again.");

            var source=ProductImportSource.Read(sheet,target.Code,ct);
            if(source.Diagnostics.Count>0 || source.Items.Count is <1 or >100)
                return Stop(CompanyOutcome.InvalidInput,"A valid mapping and 1–100 product identities are required.");
            var categories=db.Set<ProductCategory>().Where(x=>x.CompanyId==company);
            var products=db.Set<Product>().Where(x=>x.CompanyId==company);
            var projection=await ProjectAsync(db,company,target.Code,actor.UserId,source,file.Sha256,ct);
            var proposals=projection.Proposals;
            if(!string.Equals(projection.Fingerprint,approvedProjection,StringComparison.Ordinal))
                return Stop(CompanyOutcome.Conflict,"The destination proposal changed. Refresh and approve the new preview.");

            var outcomes=new List<ProductImportOutcome>();
            var masters=new ProductImportMasters(db,company,actor.UserId,Can);
            foreach(var proposal in proposals)
            {
                ct.ThrowIfCancellationRequested();
                var code=proposal.Source.Code;
                if(proposal.Action==ProductImportAction.Rejected)
                {
                    outcomes.Add(new(code,"Rejected",proposal.ProductId,
                        string.Join(" ",proposal.Errors.Select(e=>$"{e.Key}: {e.Value}")),[]));
                    continue;
                }
                if(proposal.Action==ProductImportAction.Unchanged)
                {
                    outcomes.Add(new(code,"Unchanged",proposal.ProductId,null,[]));
                    continue;
                }
                if(!Can(proposal.Action==ProductImportAction.Insert?"Product.Create":"Product.Edit") ||
                    proposal.Action==ProductImportAction.Insert && !Can("Product.Edit"))
                {
                    outcomes.Add(new(code,"Rejected",proposal.ProductId,"Product creation or update permission is required.",[]));
                    continue;
                }
                const string savepoint="product_import_item";
                await transaction.CreateSavepointAsync(savepoint,ct);
                ProductImportOutcome outcome;
                try
                {
                    var staged=await masters.StageAsync(proposal,ct);
                    if(staged.Error is not null)
                        outcome=new(code,"Rejected",proposal.ProductId,staged.Error,[]);
                    else
                    {
                        var draft=proposal.Draft!;
                        if(staged.UnitId is Guid baseUnit)
                        {
                            var unit=await db.Set<UnitOfMeasure>().SingleAsync(x=>x.CompanyId==company && x.Id==baseUnit,ct);
                            draft=draft with {Sku=code,BaseUnit=unit.Code,QuantityPrecision=Math.Min(unit.DecimalPrecision,4)};
                        }
                        var changed=await ProductCatalogStore.ProductAsync(db,new(CatalogAction.Save,true,company,
                            proposal.ProductId,proposal.Version,ProductDraft:draft,SelectedUnitId:staged.UnitId,
                            TaxSelection:staged.TaxSelection),company,actor.UserId,categories,products,null,
                            Can("Product.StatusChange"),Can("Product.PricingEdit"),ct);
                        if(changed.Outcome!=CompanyOutcome.Success || changed.DuplicateWarning)
                            outcome=new(code,"Rejected",proposal.ProductId,changed.Message??
                                (changed.Errors is null?"Product Master rejected the proposal.":string.Join(" ",changed.Errors.Values)),[]);
                        else
                        {
                            var productId=proposal.ProductId??db.ChangeTracker.Entries<Product>()
                                .Single(x=>x.State==EntityState.Added && x.Entity.CompanyId==company).Entity.Id;
                            await db.SaveChangesAsync(ct);
                            var linked=true;
                            string? linkError=null;
                            if(staged.UnitId is Guid unitId)
                            {
                                var product=await products.SingleAsync(x=>x.Id==productId,ct);
                                var link=await UnitBrandStore.Integrate(db,new(MeasureAction.SaveProduct,Company:company,Id:productId,
                                    Product:new(productId,product.Version,null,unitId,null,[new(unitId,1,true,true,true)])),
                                    company,actor.UserId,ct);
                                linked=link.Outcome==CompanyOutcome.Success;
                                linkError=link.Message;
                                if(linked) await db.SaveChangesAsync(ct);
                            }
                            outcome=linked?new(code,proposal.Action==ProductImportAction.Insert?"Inserted":"Updated",
                                productId,null,staged.References):new(code,"Rejected",null,linkError??"The product unit could not be linked.",[]);
                        }
                    }
                }
                catch(DbUpdateException error) when(error.InnerException is SqliteException {SqliteErrorCode:19})
                {outcome=new(code,"Rejected",proposal.ProductId,"A destination uniqueness or integrity constraint rejected the product or master.",[]);}
                if(outcome.Outcome=="Rejected")
                {
                    await transaction.RollbackToSavepointAsync(savepoint,ct);
                    db.ChangeTracker.Clear();
                }
                await transaction.ReleaseSavepointAsync(savepoint,ct);
                outcomes.Add(outcome);
            }
            db.Add(new AuditEvent {CompanyId=company,ActorUserId=actor.UserId,ActorKind="User",
                Action="Completed",RecordType="ProductImportBatch",RecordId=operationKey,
                ChangesJson=JsonSerializer.Serialize(new {file.Sha256,Worksheet=worksheet,Count=outcomes.Count})});
            foreach(var outcome in outcomes)
                db.Add(new AuditEvent {CompanyId=company,ActorUserId=actor.UserId,ActorKind="User",
                    Action=outcome.Outcome,RecordType="ProductImportOutcome",RecordId=operationKey,
                    ChangesJson=JsonSerializer.Serialize(outcome)});
            await db.SaveChangesAsync(ct);
            commitStarted=true;
            await transaction.CommitAsync(ct);
            return new(CompanyOutcome.Success,operation,outcomes,Backup:backup);
        }
        catch(Exception error) when(error is SqliteException or DbUpdateException or IOException or InvalidOperationException or OperationCanceledException)
        {
            return Stop(CompanyOutcome.Unavailable,commitStarted
                ?"Commit outcome is uncertain. Inspect the operation audit before any retry."
                :"The product import transaction did not commit.");
        }
    }

    internal static string ProjectionFingerprint(IReadOnlyList<ProductImportProposal> proposals)=>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(proposals)));
}
