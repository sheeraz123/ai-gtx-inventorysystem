using System.Globalization;
using System.Text.RegularExpressions;
using GTS.Billing.Domain;

namespace GTS.Billing.Application;

public enum LegacyCustomerField
{
    Code,Name,Address,City,Tin,TaxDate,Cst,CstDate,Phone,Mobile,Debit,Credit,
    FinancialYear,StateName,StateCode,Gstin,Pan,CompanyCode,Tcs
}
public enum LegacyFieldUsage { MasterCandidate, Provenance, ExcludedFinancial, Unsupported }
public enum ImportCandidateState { Blank, Placeholder, Candidate, Ambiguous, Invalid }

public sealed record LegacyCustomerColumn(LegacyCustomerField Field,string Header,LegacyFieldUsage Usage,
    string? Destination=null,bool Required=false);
public sealed record ImportTextCandidate(ImportCandidateState State,string? Value);
public sealed record LegacyFinancialYear(int StartYear) : IComparable<LegacyFinancialYear>
{
    public int EndYear=>StartYear+1;
    public int CompareTo(LegacyFinancialYear? other)=>other is null?1:StartYear.CompareTo(other.StartYear);
}
public sealed record ImportCityCandidate(string? City,string? PossiblePin);
public sealed record LegacyCustomerMasterCandidate(string? LegacyCode,string? LegalName,string? BillingAddress,
    ImportCityCandidate City,ImportTextCandidate Phone,ImportTextCandidate Mobile,string? StateName,string? StateCode,
    ImportTextCandidate Gstin,ImportTextCandidate Pan);
public sealed record LegacyCustomerSourceRow(string Worksheet,int Row,string? LegacyCompanyCode,
    LegacyFinancialYear? FinancialYear,LegacyCustomerMasterCandidate Master,
    IReadOnlyDictionary<LegacyCustomerField,ImportCell> Original);
public sealed record LegacyCustomerNormalization(IReadOnlyList<LegacyCustomerSourceRow> Rows,
    IReadOnlyList<ImportDiagnostic> Diagnostics);

public static class LegacyCustomerSource
{
    private const LegacyFieldUsage Master=LegacyFieldUsage.MasterCandidate;
    private const LegacyFieldUsage Provenance=LegacyFieldUsage.Provenance;
    private const LegacyFieldUsage Unsupported=LegacyFieldUsage.Unsupported;
    private const LegacyFieldUsage Financial=LegacyFieldUsage.ExcludedFinancial;

    public static IReadOnlyList<LegacyCustomerColumn> Columns {get;}=Array.AsReadOnly<LegacyCustomerColumn>(
    [
        new(LegacyCustomerField.Code,"code",Master,"Customer.Code",true),
        new(LegacyCustomerField.Name,"name",Master,"Customer.LegalName",true),
        new(LegacyCustomerField.Address,"address",Master,"CustomerAddress.Line1"),
        new(LegacyCustomerField.City,"city",Master,"CustomerAddress.City / PostalCode"),
        new(LegacyCustomerField.Tin,"tin",Unsupported),
        new(LegacyCustomerField.TaxDate,"t_date",Unsupported),
        new(LegacyCustomerField.Cst,"cst",Unsupported),
        new(LegacyCustomerField.CstDate,"cst_date",Unsupported),
        new(LegacyCustomerField.Phone,"phone",Master,"CustomerContact.AlternatePhone"),
        new(LegacyCustomerField.Mobile,"mob",Master,"Customer.Mobile"),
        new(LegacyCustomerField.Debit,"amtdr",Financial),
        new(LegacyCustomerField.Credit,"amtcr",Financial),
        new(LegacyCustomerField.FinancialYear,"ay",Provenance,Required:true),
        new(LegacyCustomerField.StateName,"sname",Master,"CustomerAddress.StateName"),
        new(LegacyCustomerField.StateCode,"stin",Master,"CustomerAddress.StateCode"),
        new(LegacyCustomerField.Gstin,"gstin",Master,"Customer.Gstin"),
        new(LegacyCustomerField.Pan,"pan",Master,"Customer.Pan"),
        new(LegacyCustomerField.CompanyCode,"cocode",Provenance,Required:true),
        new(LegacyCustomerField.Tcs,"tcs",Unsupported)
    ]);

    public static LegacyCustomerNormalization Normalize(ImportSheet sheet,
        IReadOnlyDictionary<LegacyCustomerField,string>? headerOverrides=null,CancellationToken cancellationToken=default)
    {
        var diagnostics=new List<ImportDiagnostic>();
        var mappings=new Dictionary<LegacyCustomerField,ImportColumn>();
        var definitions=new Dictionary<string,LegacyCustomerColumn>(StringComparer.OrdinalIgnoreCase);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Header(ImportSeverity severity,string code,string message,int? column=null)=>diagnostics.Add(
            new(ImportDiagnosticScope.Header,severity,code,new(sheet.Name,sheet.HeaderRow,column),message));

        if(headerOverrides is not null)
        {
            var writable=Columns.Where(c=>c.Usage is Master or Provenance).Select(c=>c.Field).ToHashSet();
            var excluded=Columns.Where(c=>c.Usage is Financial or Unsupported).Select(c=>c.Header)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if(headerOverrides.Any(item=>!writable.Contains(item.Key) || string.IsNullOrWhiteSpace(item.Value) ||
                excluded.Contains(item.Value.Trim())))
            {
                Header(ImportSeverity.Error,"ExcludedMapping","Overrides can map only supported fields and cannot reuse excluded legacy headers.");
                return new([],diagnostics);
            }
        }

        foreach(var definition in Columns)
        {
            var header=(headerOverrides?.GetValueOrDefault(definition.Field)??definition.Header).Trim();
            if(header.Length==0 || !definitions.TryAdd(header,definition))
                Header(ImportSeverity.Error,"InvalidMapping","Two fields share a mapped header, or a mapped header is blank.");
        }
        foreach(var column in sheet.Columns)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name=column.Header.Kind==ImportCellKind.Text?column.Header.Value?.Trim():null;
            if(string.IsNullOrWhiteSpace(name))
                Header(ImportSeverity.Error,"InvalidHeader","A column header must contain text.",column.Number);
            else if(!seen.Add(name))
                Header(ImportSeverity.Error,"DuplicateHeader","A header occurs more than once.",column.Number);
            else if(definitions.TryGetValue(name,out var definition))
            {
                mappings.Add(definition.Field,column);
                if(definition.Usage is Unsupported or Financial)
                    Header(ImportSeverity.Warning,"ExcludedColumn",definition.Usage==Financial
                        ?"This financial column is excluded from customer normalization."
                        :"This legacy column has no approved destination mapping.",column.Number);
            }
            else Header(ImportSeverity.Warning,"UnknownColumn","This source column has no mapped customer field.",column.Number);
        }
        foreach(var definition in Columns.Where(d=>d.Required && !mappings.ContainsKey(d.Field)))
            Header(ImportSeverity.Error,"MissingColumn",$"Missing required column for {definition.Header}.");
        if(diagnostics.Any(d=>d.Severity==ImportSeverity.Error)) return new([],diagnostics);
        var rows=new List<LegacyCustomerSourceRow>();
        foreach(var row in sheet.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            rows.Add(NormalizeRow(sheet.Name,row,mappings,diagnostics));
        }
        return new(rows,diagnostics);
    }

    private static LegacyCustomerSourceRow NormalizeRow(string sheet,ImportRow row,
        Dictionary<LegacyCustomerField,ImportColumn> mappings,List<ImportDiagnostic> diagnostics)
    {
        var original=new Dictionary<LegacyCustomerField,ImportCell>();
        foreach(var definition in Columns.Where(d=>d.Usage is Master or Provenance))
            if(mappings.TryGetValue(definition.Field,out var column) && row.Cells.TryGetValue(column.Number,out var cell))
                original.Add(definition.Field,cell);

        void Field(LegacyCustomerField field,ImportSeverity severity,string code,string message)=>diagnostics.Add(
            new(ImportDiagnosticScope.Field,severity,code,new(sheet,row.Number,mappings.GetValueOrDefault(field)?.Number),message));
        ImportTextCandidate Text(LegacyCustomerField field,bool upper=false,bool required=false,bool identifier=false,int max=200)
        {
            var cell=original.GetValueOrDefault(field);
            if(cell is not null && cell.Kind is not (ImportCellKind.Blank or ImportCellKind.Text))
            {
                Field(field,required || field is LegacyCustomerField.Gstin or LegacyCustomerField.FinancialYear
                    ?ImportSeverity.Error:ImportSeverity.Warning,identifier && cell.Kind==ImportCellKind.Number?"NumericIdentifier":"UnexpectedCellType",
                    "A supported text cell is required. Review the original cell value.");
                return new(ImportCandidateState.Invalid,null);
            }
            var value=cell?.Value?.Trim();
            if(string.IsNullOrEmpty(value))
            {
                if(required) Field(field,ImportSeverity.Error,"RequiredValue","A required source value is blank.");
                return new(ImportCandidateState.Blank,null);
            }
            if(value.Length>max || value.Any(ch=>ch=='\0'))
            {
                Field(field,required || field is LegacyCustomerField.Gstin or LegacyCustomerField.FinancialYear
                    ?ImportSeverity.Error:ImportSeverity.Warning,"TextLength","The value exceeds the destination limit or contains an unsupported character.");
                return new(ImportCandidateState.Invalid,null);
            }
            return new(ImportCandidateState.Candidate,upper?value.ToUpperInvariant():value);
        }
        ImportTextCandidate Identifier(LegacyCustomerField field,string pattern)
        {
            var candidate=Text(field,upper:true,identifier:true);
            if(candidate.Value is not { } value) return candidate;
            if(IsPlaceholder(value))
            {
                Field(field,ImportSeverity.Warning,"Placeholder","A legacy placeholder was excluded.");
                return new(ImportCandidateState.Placeholder,null);
            }
            if(Matches(value,pattern)) return candidate;
            Field(field,ImportSeverity.Warning,"IdentifierFormat","The malformed optional identifier was omitted.");
            return new(ImportCandidateState.Invalid,null);
        }
        ImportTextCandidate Phone(LegacyCustomerField field)
        {
            var candidate=Text(field,identifier:true);
            if(candidate.Value is not { } value) return candidate;
            if(IsPlaceholder(value))
            {
                Field(field,ImportSeverity.Warning,"Placeholder","A legacy telephone placeholder was excluded.");
                return new(ImportCandidateState.Placeholder,null);
            }
            var groups=value.Split([',',';','/','|','\r','\n'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
            if(groups.Length>1 || value.Skip(1).Contains('+') ||
                Matches(value,@"(?<![0-9])[0-9]{7,15}\s+[0-9]{7,15}(?![0-9])"))
            {
                Field(field,ImportSeverity.Warning,"MultipleNumbers","The field may contain multiple telephone numbers. Review each number.");
                return new(ImportCandidateState.Ambiguous,null);
            }
            var digitCount=value.Count(char.IsAsciiDigit);
            if(!Matches(value,@"\A\+?[0-9 ().\-]+\z") || digitCount is <7 or >15 ||
                string.IsNullOrEmpty(CustomerRules.NormalizePhone(value)))
            {
                Field(field,ImportSeverity.Warning,"TelephoneFormat","The telephone value requires review.");
                return new(ImportCandidateState.Invalid,null);
            }
            return candidate;
        }

        var code=Text(LegacyCustomerField.Code,required:true,identifier:true,max:40).Value;
        if(code is not null && !Matches(code.ToUpperInvariant(),@"\A[A-Z0-9][A-Z0-9/_-]{0,39}\z"))
        {
            Field(LegacyCustomerField.Code,ImportSeverity.Error,"CustomerCode","The source code requires review before it can be used as a GTS code.");
            code=null;
        }
        var company=Text(LegacyCustomerField.CompanyCode,required:true,identifier:true,max:40).Value;
        if(company is not null && !Matches(company.ToUpperInvariant(),@"\A[A-Z0-9][A-Z0-9/_-]{0,39}\z"))
        {
            Field(LegacyCustomerField.CompanyCode,ImportSeverity.Error,"LegacyCompanyCode","The source company code requires review.");
            company=null;
        }
        var sourceYear=Text(LegacyCustomerField.FinancialYear,required:true,max:9).Value;
        var year=sourceYear is not null?ParseFinancialYear(sourceYear):null;
        if(sourceYear is not null && year is null)
            Field(LegacyCustomerField.FinancialYear,ImportSeverity.Error,"FinancialYear","Use four-digit consecutive financial years in YYYY-YYYY format.");

        var city=Text(LegacyCustomerField.City).Value;
        string? pin=null;
        if(city is not null)
        {
            var numbers=Regex.Matches(city,@"(?<![0-9])[0-9]{6}(?![0-9])",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
            if(numbers.Count==1 && numbers[0].Value[0]!='0' &&
                city[(numbers[0].Index+6)..].Trim().Length==0 && numbers[0].Index>0 &&
                !char.IsLetterOrDigit(city[numbers[0].Index-1]) &&
                city[..numbers[0].Index].TrimEnd(' ', ',', '-', '/', ':') is {Length:>0} proposed)
            {
                pin=numbers[0].Value;
                city=proposed;
                Field(LegacyCustomerField.City,ImportSeverity.Warning,"PinCandidate","Review the proposed city and PIN split.");
            }
            else if(numbers.Count>0)
                Field(LegacyCustomerField.City,ImportSeverity.Warning,"AmbiguousPin","Review the six-digit values in the original city text.");
        }
        var state=Text(LegacyCustomerField.StateCode,identifier:true).Value;
        string? stateLabel=null;
        if(state is not null && !CompanyRules.States.TryGetValue(state,out stateLabel))
            Field(LegacyCustomerField.StateCode,ImportSeverity.Warning,"StateCode","The unsupported billing state code was omitted.");
        var stateName=Text(LegacyCustomerField.StateName).Value;
        if(!string.IsNullOrEmpty(stateLabel) && stateName is not null &&
            !stateName.Equals(stateLabel,StringComparison.OrdinalIgnoreCase))
        {
            Field(LegacyCustomerField.StateName,ImportSeverity.Warning,"StateConflict","The contradictory billing state name and code were omitted.");
            stateName=null;
            stateLabel=null;
        }
        var gstin=Identifier(LegacyCustomerField.Gstin,@"\A[0-9]{2}[A-Z]{5}[0-9]{4}[A-Z][0-9A-Z]Z[0-9A-Z]\z");
        var pan=Identifier(LegacyCustomerField.Pan,@"\A[A-Z]{5}[0-9]{4}[A-Z]\z");
        if(gstin.Value is { } taxId && (pan.Value is { } panId && taxId.Substring(2,10)!=panId))
            Field(LegacyCustomerField.Gstin,ImportSeverity.Error,"TaxIdentityConflict","The GSTIN and PAN carry different identity evidence.");
        if(gstin.Value is { } gst && state is not null && !gst.StartsWith(state,StringComparison.Ordinal))
            Field(LegacyCustomerField.Gstin,ImportSeverity.Warning,"GstBillingStateDifference","Review the GST registration and billing states separately.");

        var master=new LegacyCustomerMasterCandidate(code,Text(LegacyCustomerField.Name,required:true).Value,
            Text(LegacyCustomerField.Address,max:500).Value,new(city,pin),Phone(LegacyCustomerField.Phone),
            Phone(LegacyCustomerField.Mobile),stateName,stateLabel is null?null:state,gstin,pan);
        return new(sheet,row.Number,company,year,master,original);
    }

    public static LegacyFinancialYear? ParseFinancialYear(string value)
    {
        if(value.Length!=9 || value[4]!='-' ||
            !int.TryParse(value.AsSpan(0,4),NumberStyles.None,CultureInfo.InvariantCulture,out var start) ||
            !int.TryParse(value.AsSpan(5,4),NumberStyles.None,CultureInfo.InvariantCulture,out var end) ||
            start<1000 || end!=start+1) return null;
        return new(start);
    }

    private static bool IsPlaceholder(string value)=>value.ToUpperInvariant() is
        "-" or "--" or "N/A" or "NA" or "NIL" or "NONE" or "NULL" || value.All(ch=>ch=='0');

    private static bool Matches(string value,string pattern)=>Regex.IsMatch(
        value,pattern,RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
}
