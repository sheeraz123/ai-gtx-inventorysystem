using System.Globalization;
using GTS.Billing.Application;
using GTS.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace GTS.Billing.Infrastructure;

public sealed record ProductImportMasterReference(string Type,string Code,Guid Id,bool Created);
internal sealed record ProductImportMasterResult(Guid? UnitId,ProductTaxSelection? TaxSelection,
    IReadOnlyList<ProductImportMasterReference> References,string? Error);

// Stages changes in the caller's transaction. The caller must roll back the item on failure.
internal sealed class ProductImportMasters(BillingDbContext db,Guid company,Guid actor,Func<string,bool> can)
{
    private const string LegacyContext="LEGACY-ITEM-MASTER";

    internal async Task<ProductImportMasterResult> StageAsync(ProductImportProposal proposal,CancellationToken ct)
    {
        if(db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Product import masters require an active transaction.");
        var draft=proposal.Draft??throw new ArgumentException("An eligible product proposal is required.",nameof(proposal));
        var references=new List<ProductImportMasterReference>();
        ProductImportMasterResult Reject(string error)=>new(null,null,[],error);
        Guid? unitId=null;
        if(proposal.Action==ProductImportAction.Insert)
        {
            if(!can("Unit.View")) return Reject("Unit View permission is required.");
            var units=await db.Set<UnitOfMeasure>().Where(x=>x.CompanyId==company).ToArrayAsync(ct);
            var unitCode=NormalizeUnit(draft.BaseUnit);
            var matches=units.Where(x=>NormalizeUnit(x.Code)==unitCode || NormalizeUnit(x.Name)==unitCode ||
                NormalizeUnit(x.Symbol)==unitCode).ToArray();
            if(matches.Length>1 || matches is [{Active:false}]) return Reject("The destination unit is ambiguous or inactive.");
            if(matches is [var existing])
            {
                unitId=existing.Id;
                references.Add(new("Unit",existing.Code,existing.Id,false));
            }
            else
            {
                if(!can("Unit.Create")) return Reject("Unit Create permission is required.");
                var definition=unitCode switch
                {
                    "PCS"=>("Pieces","Count",0,"PCS"),
                    "PAIR"=>("Pairs","Pair",0,"PRS"),
                    "KG"=>("Kilograms","Weight",3,"KGS"),
                    "MTR"=>("Metres","Length",3,"MTR"),
                    "DRUM"=>("Drums","Packaging",0,"DRM"),
                    _=>default
                };
                if(definition.Item1 is null) return Reject("No supported master definition exists for the source unit.");
                var result=await UnitBrandStore.Master<UnitOfMeasure>(db,new(MeasureAction.Save,Company:company,
                    Master:new(Guid.Empty,0,unitCode,definition.Item1,true,null,0,unitCode,definition.Item2,
                        definition.Item3,definition.Item4)),company,actor,ct);
                if(result.Outcome!=CompanyOutcome.Success)
                    return Reject(result.Message??"Unit creation was rejected.");
                var created=db.Set<UnitOfMeasure>().Local.Single(x=>x.CompanyId==company && x.Code==unitCode);
                unitId=created.Id;
                references.Add(new("Unit",created.Code,created.Id,true));
                await db.SaveChangesAsync(ct);
            }
        }

        if(!proposal.NeedsTaxProfile) return new(unitId,null,references,null);
        if(!can("TaxClassification.View") || !can("GstRate.View") || !can("GstRate.Assign"))
            return Reject("Tax Classification View, GST Rate View and GST Rate Assign permissions are required.");
        if(draft.Hsn is not { } code || draft.GstRate is not >0 or not <=100 ||
            proposal.Source.GstEffectiveFrom is not DateOnly from)
            return Reject("A classification, positive GST rate and approved effective date are required.");
        var percent=draft.GstRate.Value;
        var type=draft.Kind=="Services"?"SAC":"HSN";
        var catalog=new CompanyTaxCatalog(db,company);
        var classification=await db.Set<TaxClassification>().SingleOrDefaultAsync(x=>x.CompanyId==company &&
            x.Type==type && x.Code==code,ct);
        if(classification is {Active:false}) return Reject("The destination tax classification is inactive.");
        Guid classificationId;
        if(classification is null)
        {
            if(!can("TaxClassification.Create")) return Reject("Tax Classification Create permission is required.");
            var result=await catalog.ExecuteAsync(new(TaxMaster.Classifications,TaxAction.Save,company,
                Entry:new(Code:code,Type:type,Description:$"Legacy item master {type} {code}")),actor,ct);
            if(result.Outcome!=CompanyOutcome.Success)
                return Reject(result.Message??"Tax classification creation was rejected.");
            classificationId=db.Set<TaxClassification>().Local.Single(x=>x.CompanyId==company && x.Type==type && x.Code==code).Id;
            references.Add(new(type,code,classificationId,true));
            await db.SaveChangesAsync(ct);
        }
        else
        {
            classificationId=classification.Id;
            references.Add(new(type,code,classificationId,false));
        }
        var today=DateOnly.FromDateTime(DateTime.Today);
        var candidates=await db.Set<GstRateDefinition>().Where(x=>x.CompanyId==company && x.Total==percent &&
            x.Treatment==TaxTreatment.Taxable && x.Cgst==percent/2 && x.Sgst==percent/2 && x.Igst==percent &&
            x.Cess==0 && x.Utgst==null && x.From<=from && (x.To==null || x.To>today)).ToArrayAsync(ct);
        if(candidates.Length>1 || candidates is [{Active:false}]) return Reject("A compatible GST definition is ambiguous or inactive.");
        var rate=candidates.SingleOrDefault();
        Guid rateId;
        DateOnly? end=rate?.To;
        if(rate is null)
        {
            if(!can("GstRate.Create")) return Reject("GST Rate Create permission is required.");
            var rateCode="LEGACY-GST-"+percent.ToString("0.####",CultureInfo.InvariantCulture).Replace('.','_');
            var result=await catalog.ExecuteAsync(new(TaxMaster.Rates,TaxAction.Save,company,
                Entry:new(Code:rateCode,Name:$"Legacy item master GST {percent:G29}%",From:from,
                    Total:percent,Cgst:percent/2,Sgst:percent/2,Igst:percent)),actor,ct);
            if(result.Outcome!=CompanyOutcome.Success)
                return Reject(result.Message??"GST rate creation was rejected.");
            rateId=db.Set<GstRateDefinition>().Local.Single(x=>x.CompanyId==company && x.Code==rateCode && x.From==from).Id;
            references.Add(new("GST",rateCode,rateId,true));
            await db.SaveChangesAsync(ct);
        }
        else
        {
            rateId=rate.Id;
            references.Add(new("GST",rate.Code,rate.Id,false));
        }
        var context=LegacyContext+"-"+percent.ToString("0.####",CultureInfo.InvariantCulture).Replace('.','_');
        var assignment=await db.Set<TaxClassificationRateAssignment>().SingleOrDefaultAsync(x=>x.CompanyId==company &&
            x.ClassificationId==classificationId && x.Context==context && x.From<=from && (x.To==null || x.To>today),ct);
        if(assignment is null)
        {
            var result=await catalog.ExecuteAsync(new(TaxMaster.Assignments,TaxAction.Save,company,
                Entry:new(ClassificationId:classificationId,RateId:rateId,Context:context,From:from,To:end)),actor,ct);
            if(result.Outcome!=CompanyOutcome.Success) return Reject(result.Message??"GST assignment was rejected.");
            await db.SaveChangesAsync(ct);
        }
        else if(!assignment.Active || assignment.RateId!=rateId) return Reject("The legacy tax context is inactive or has a different rate.");
        return new(unitId,new(classificationId,context),references,null);
    }

    internal static string NormalizeUnit(string? value)=>CatalogRules.Normalize(value).TrimEnd('.') switch
    {
        "PRS" or "PAIRS"=>"PAIR",
        "PIECES"=>"PCS",
        "KGS" or "KILOGRAMS"=>"KG",
        "MTRS" or "METRES"=>"MTR",
        "DRUMS"=>"DRUM",
        var code=>code
    };
}
