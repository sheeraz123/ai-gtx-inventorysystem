using System.Globalization;
using GTS.Billing.Domain;

namespace GTS.Billing.Application;

public sealed record ProductImportItem(string Code,string? Name,string? Hsn,string? Unit,decimal? GstRate,
    decimal? SalePrice,decimal? PurchasePrice,string? CategoryCode,DateOnly? GstEffectiveFrom,int? SourceYear,
    IReadOnlyList<int> Rows,IReadOnlyDictionary<string,string> Errors,IReadOnlyList<string> Omissions);

public sealed record ProductImportSourceResult(IReadOnlyList<ProductImportItem> Items,
    IReadOnlyList<ImportDiagnostic> Diagnostics);

public static class ProductImportSource
{
    private static readonly IReadOnlyDictionary<string,string[]> Columns=new Dictionary<string,string[]>
    {
        ["itemcode"]=["itemcode","item code","sku","code"],
        ["name"]=["name","item name","product name"],
        ["hsn"]=["hsn","hsn code","hsn/sac"],
        ["sunit"]=["sunit","unit","sales unit"],
        ["tax"]=["tax","gst","gst rate","gst percentage"],
        ["rate"]=["rate","sale price","sales rate"],
        ["prate"]=["prate","purchase price","purchase rate"],
        ["cocode"]=["cocode","company code"],
        ["ay"]=["ay","financial year"],
        ["category_code"]=["category_code","category code"],
        ["gst_effective_from"]=["gst_effective_from","gst effective from"]
    };

    public static ProductImportSourceResult Read(ImportSheet sheet,string companyCode,CancellationToken ct=default)
    {
        var indices=new Dictionary<string,int>(StringComparer.Ordinal);
        var diagnostics=new List<ImportDiagnostic>();
        foreach(var (field,aliases) in Columns)
        {
            var matches=sheet.Columns.Where(c=>aliases.Contains(c.Header.Value?.Trim()??"",StringComparer.OrdinalIgnoreCase)).ToArray();
            if(matches.Length==1) indices[field]=matches[0].Number;
            else if(matches.Length>1 || field is "itemcode" or "cocode")
                diagnostics.Add(new(ImportDiagnosticScope.Header,ImportSeverity.Error,"ProductColumn",
                    new(sheet.Name,sheet.HeaderRow),matches.Length>1?$"Multiple columns match {field}.":$"Missing required {field} column."));
        }
        if(diagnostics.Count>0) return new([],diagnostics);

        var incoming=new List<ProductImportItem>();
        foreach(var row in sheet.Rows)
        {
            ct.ThrowIfCancellationRequested();
            var errors=new Dictionary<string,string>(StringComparer.Ordinal);
            var omissions=new List<string>();
            ImportCell? Cell(string field)=>indices.TryGetValue(field,out var index)?row.Cells.GetValueOrDefault(index):null;
            string? Text(string field,bool identifier=false)
            {
                var cell=Cell(field);
                var value=CatalogRules.Optional(cell?.Value);
                if(value is null || value.Equals("Update in System",StringComparison.OrdinalIgnoreCase)) return null;
                if(cell!.Kind!=ImportCellKind.Text && (identifier || cell.Kind!=ImportCellKind.Number))
                {
                    errors[field]="Use a supported text value. Keep identifiers formatted as text.";
                    return null;
                }
                return value;
            }
            decimal? Number(string field,bool optional)
            {
                var value=Text(field);
                if(value is null) return null;
                var validation=new Dictionary<string,string>();
                if(!decimal.TryParse(value,NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture,out var amount)) validation[field]="Enter a decimal number.";
                else CatalogRules.CheckDecimal(field,amount,validation);
                if(validation.Count==0) return amount;
                if(optional) omissions.Add(field+": "+validation[field]); else errors[field]=validation[field];
                return null;
            }
            var code=Text("itemcode",identifier:true)??"";
            var name=Text("name");
            var identityErrors=new Dictionary<string,string>();
            CatalogRules.ValidateIdentity(code,name??"Existing product",identityErrors);
            foreach(var error in identityErrors) errors[error.Key]=error.Value;
            if(!string.Equals(Text("cocode",identifier:true),companyCode,StringComparison.OrdinalIgnoreCase))
                errors["cocode"]="The source company code must match the selected company.";
            var hsn=Text("hsn",identifier:true);
            if(hsn is not null && (!hsn.All(char.IsAsciiDigit) || hsn.Length is not (2 or 4 or 6 or 8)))
                errors["hsn"]="Enter a valid 2, 4, 6 or 8 digit HSN.";
            var unit=Text("sunit")?.ToUpperInvariant().TrimEnd('.');
            unit=unit switch {"PRS"=>"PAIR","MTRS"=>"MTR","KGS"=>"KG",_=>unit};
            var gst=Number("tax",optional:false);
            if(gst>100) errors["tax"]="GST percentage cannot exceed 100.";
            var year=Text("ay");
            var parsedYear=year is null?null:LegacyCustomerSource.ParseFinancialYear(year);
            if(year is not null && parsedYear is null) errors["ay"]="Use a financial year in YYYY-YYYY format.";
            var effective=Text("gst_effective_from");
            DateOnly? date=null;
            if(effective is not null)
            {
                if(DateOnly.TryParseExact(effective,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var parsed))
                    date=parsed;
                else errors["gst_effective_from"]="Use an effective date in YYYY-MM-DD format.";
            }
            var sale=Number("rate",optional:true);
            var purchase=Number("prate",optional:true);
            var category=Text("category_code",identifier:true);
            incoming.Add(new(code.ToUpperInvariant(),name,hsn,unit,gst,sale,purchase,category,date,parsedYear?.StartYear,
                [row.Number],errors,omissions));
        }
        return new(incoming.Where(x=>x.Code.Length==0).Concat(incoming.Where(x=>x.Code.Length>0)
            .GroupBy(x=>x.Code,StringComparer.Ordinal).Select(Consolidate)).ToArray(),diagnostics);
    }

    private static ProductImportItem Consolidate(IGrouping<string,ProductImportItem> group)
    {
        var latestYear=group.Max(x=>x.SourceYear);
        var latest=group.Where(x=>x.SourceYear==latestYear).ToArray();
        var errors=latest.SelectMany(x=>x.Errors).GroupBy(x=>x.Key)
            .ToDictionary(x=>x.Key,x=>string.Join(" ",x.Select(v=>v.Value).Distinct()),StringComparer.Ordinal);
        var omissions=latest.SelectMany(x=>x.Omissions).Distinct().ToList();
        T Pick<T>(string field,Func<ProductImportItem,T> value,bool optional=false)
        {
            var distinct=latest.Select(value).Where(v=>v is not null).Distinct().ToArray();
            if(distinct.Length<=1) return distinct.FirstOrDefault()!;
            if(optional) omissions.Add(field+": conflicting latest-year values were omitted.");
            else errors[field]="Latest source records contain conflicting values.";
            return default!;
        }
        return new(group.Key,Pick("name",x=>x.Name),Pick("hsn",x=>x.Hsn),Pick("sunit",x=>x.Unit),
            Pick("tax",x=>x.GstRate),Pick("rate",x=>x.SalePrice,true),Pick("prate",x=>x.PurchasePrice,true),
            Pick("category_code",x=>x.CategoryCode),Pick("gst_effective_from",x=>x.GstEffectiveFrom),latestYear,
            group.SelectMany(x=>x.Rows).Order().ToArray(),errors,omissions);
    }
}
