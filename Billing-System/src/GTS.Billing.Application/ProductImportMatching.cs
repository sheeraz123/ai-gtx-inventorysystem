using GTS.Billing.Domain;

namespace GTS.Billing.Application;

public enum ProductImportAction { Insert, Update, Unchanged, Rejected }

public sealed record ProductImportDestination(CatalogDetail Detail,bool HasTaxProfile,
    IReadOnlyList<string>? CommittedSourceCodes=null);

public sealed record ProductImportProposal(ProductImportItem Source,ProductImportAction Action,Guid? ProductId,
    long? Version,ProductDraft? Draft,IReadOnlyDictionary<string,string> Errors)
{
    public bool NeedsTaxProfile {get;init;}
}

public static class ProductImportMatching
{
    // The caller supplies the authorized company snapshot. A product name never establishes identity.
    public static IReadOnlyList<ProductImportProposal> Build(ProductImportSourceResult source,
        IReadOnlyList<ProductImportDestination> products,IReadOnlyList<CatalogCategory> categories,
        string? defaultCategory,CancellationToken ct=default)
    {
        if(source.Diagnostics.Any(d=>d.Severity==ImportSeverity.Error)) return [];
        var byIdentity=products.SelectMany(product=>new[]{product.Detail.Row.Code,product.Detail.Row.Sku}
                .Concat(product.CommittedSourceCodes??[])
                .Where(key=>!string.IsNullOrWhiteSpace(key)).Select(key=>(Key:CatalogRules.Normalize(key),Product:product)))
            .ToLookup(x=>x.Key,x=>x.Product,StringComparer.Ordinal);
        var proposals=new List<ProductImportProposal>();
        foreach(var item in source.Items)
        {
            ct.ThrowIfCancellationRequested();
            var errors=new Dictionary<string,string>(item.Errors,StringComparer.Ordinal);
            var matches=byIdentity[CatalogRules.Normalize(item.Code)].DistinctBy(p=>p.Detail.Row.Id).ToArray();
            var match=matches.Length==1?matches[0]:null;
            var existing=match?.Detail.Product;
            var row=match?.Detail.Row;
            ProductImportProposal Reject()=>new(item,ProductImportAction.Rejected,row?.Id,row?.Version,null,errors);
            if(matches.Length>1) errors["itemcode"]="The code or SKU matches more than one destination product.";
            if(match is not null && existing is null) errors["itemcode"]="The matched product details are unavailable.";
            if(errors.Count>0){proposals.Add(Reject());continue;}

            var categoryCode=CatalogRules.Normalize(item.CategoryCode??defaultCategory);
            var category=existing?.CategoryId;
            if(existing is null || item.CategoryCode is not null)
            {
                var matchingCategories=categories.Where(c=>c.Active && c.Id.HasValue && categoryCode.Length>0 &&
                    CatalogRules.Normalize(c.Code)==categoryCode).ToArray();
                category=matchingCategories.Length==1?matchingCategories[0].Id:null;
            }
            if(category is null) errors["category_code"]="An active destination category is required.";
            var draft=(existing??new ProductDraft {Code=item.Code}) with
            {
                Name=item.Name??existing?.Name??"",
                CategoryId=category??Guid.Empty,
                BaseUnit=existing?.BaseUnit??item.Unit??"",
                Hsn=match?.HasTaxProfile==true?existing?.Hsn:item.Hsn??existing?.Hsn,
                GstRate=match?.HasTaxProfile==true?existing?.GstRate:item.GstRate??existing?.GstRate,
                SalesRate=Price(item.SalePrice,existing?.SalesRate),
                PurchaseRate=Price(item.PurchasePrice,existing?.PurchaseRate)
            };
            CatalogRules.ValidateProduct(draft,errors);
            if(draft.Kind=="Goods" && draft.Hsn?.StartsWith("99",StringComparison.Ordinal)==true)
                errors["hsn"]="A goods classification cannot use a service SAC.";
            var needsTax=match?.HasTaxProfile!=true;
            if(needsTax && string.IsNullOrWhiteSpace(draft.Hsn)) errors["hsn"]="An HSN or SAC is required to establish a tax profile.";
            if(needsTax && draft.GstRate is null) errors["tax"]="A supported GST configuration is required.";
            if(errors.Count>0){proposals.Add(Reject());continue;}
            proposals.Add(new(item,existing is null?ProductImportAction.Insert:
                draft==existing && !needsTax?ProductImportAction.Unchanged:ProductImportAction.Update,
                row?.Id,row?.Version,draft,errors){NeedsTaxProfile=needsTax});
        }

        var collisions=proposals.Where(p=>p.ProductId.HasValue && p.Action!=ProductImportAction.Rejected)
            .GroupBy(p=>p.ProductId!.Value).Where(g=>g.Skip(1).Any()).Select(g=>g.Key).ToHashSet();
        return proposals.Select(p=>p.ProductId is Guid id && collisions.Contains(id) && p.Action!=ProductImportAction.Rejected
            ?p with {Action=ProductImportAction.Rejected,Draft=null,NeedsTaxProfile=false,
                Errors=new Dictionary<string,string>{{"itemcode","Multiple source identities match the same destination product."}}}
            :p).ToArray();
    }

    private static decimal? Price(decimal? source,decimal? existing)=>
        source is null || source==0 && existing>0?existing:source;
}
