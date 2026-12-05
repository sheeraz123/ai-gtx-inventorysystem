namespace GTS.Billing.Application;

public sealed record LegacyInvoiceEvidence(string Worksheet,int WorksheetRow,IReadOnlyDictionary<string,ImportCell> Fields);
public sealed record LegacyInvoiceCandidate(string Key,LegacyInvoiceEvidence Header,IReadOnlyList<LegacyInvoiceEvidence> Items,
    IReadOnlyList<LegacyInvoiceEvidence> Notes,IReadOnlyList<LegacyInvoiceEvidence> Findings,LegacyInvoiceEvidence? Original);
public sealed record LegacyInvoicePreparation(IReadOnlyList<LegacyInvoiceCandidate> Invoices,
    IReadOnlyList<ImportDiagnostic> Diagnostics);

/// <summary>Read-only workbook grouping. Financial candidates are retained as source evidence.</summary>
public static class LegacySalesInvoiceSource
{
    public static async Task<LegacyInvoicePreparation> ReadAsync(IImportSourceReader reader,string fileName,Stream input,
        string fingerprint,string destinationCode,string legacyCompanyCode,CancellationToken ct=default)
    {
        var workbook=await reader.ReadAsync(fileName,input,new ImportReadLimits(Columns:256),ct);
        if(workbook.Source is not { } file || !string.Equals(file.Sha256,fingerprint,StringComparison.OrdinalIgnoreCase))
            return new([],workbook.Diagnostics.Append(new ImportDiagnostic(ImportDiagnosticScope.File,ImportSeverity.Error,
                "InvoiceWorkbookFingerprint",new(),"The workbook does not match the approved fingerprint.")).ToArray());
        return Prepare(workbook,destinationCode,legacyCompanyCode,ct);
    }

    public static LegacyInvoicePreparation Prepare(ImportReadResult workbook,string destinationCode,string legacyCompanyCode,
        CancellationToken ct=default)
    {
        var diagnostics=workbook.Diagnostics.ToList();
        if(workbook.HasStructuralErrors) return new([],diagnostics);
        var headers=Read("InvoiceHeaders",["invoice_key","company_code","legacy_company_code","financial_year","invoice_number","invoice_date","source_row"]);
        var items=Read("InvoiceItems",["invoice_key","line_number","product_code_candidate","source_row"]);
        var notes=Read("InvoiceNotes",["invoice_key","source_row"]);
        var findings=Read("Review",["invoice_key","issue","source_row"]);
        var original=Read("SourceData",["bno","ay","cocode"]);
        if(diagnostics.Any(d=>d.Severity==ImportSeverity.Error)) return new([],diagnostics);

        var byKey=headers.ToLookup(row=>Get(row,"invoice_key"),StringComparer.Ordinal);
        foreach(var row in items.Concat(notes).Concat(findings))
        {
            var key=Get(row,"invoice_key");
            if(key is null || !byKey.Contains(key)) Error(row,"OrphanInvoiceEvidence","The invoice key does not identify a header.");
        }
        var itemLookup=items.ToLookup(row=>Get(row,"invoice_key"),StringComparer.Ordinal);
        var noteLookup=notes.ToLookup(row=>Get(row,"invoice_key"),StringComparer.Ordinal);
        var findingLookup=findings.ToLookup(row=>Get(row,"invoice_key"),StringComparer.Ordinal);
        // Source row numbers refer to the original legacy sheet; identity fields cross-check that reference.
        var originalLookup=original.ToLookup(row=>(Get(row,"cocode"),Get(row,"ay"),Get(row,"bno")));
        var invoices=new List<LegacyInvoiceCandidate>();
        foreach(var group in byKey)
        {
            ct.ThrowIfCancellationRequested();
            if(group.Key is null || group.Count()!=1)
            {
                foreach(var row in group) Error(row,"InvoiceKey","A unique invoice key is required.");
                continue;
            }
            var header=group.Single();
            var legacy=Get(header,"legacy_company_code");
            var year=Get(header,"financial_year");
            var number=Get(header,"invoice_number");
            if(!string.Equals(Get(header,"company_code"),destinationCode,StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(legacy,legacyCompanyCode,StringComparison.Ordinal))
                Error(header,"InvoiceCompany","The source and destination company codes do not match the import scope.");
            if(year is null || number is null || Get(header,"invoice_date") is null)
                Error(header,"InvoiceIdentity","Original invoice number, date and financial year are required.");
            var lines=itemLookup[group.Key].ToArray();
            if(lines.Length==0) Error(header,"MissingFinancialItems","No candidate financial item lines are associated with this invoice.");
            var duplicateLines=lines.GroupBy(row=>Get(row,"line_number"),StringComparer.Ordinal)
                .Where(g=>g.Key is null || g.Skip(1).Any());
            foreach(var duplicate in duplicateLines)
                foreach(var row in duplicate) Error(row,"InvoiceLineNumber","A unique line number is required within the invoice.");

            var originalMatches=originalLookup[(legacy,year,number)].ToArray();
            if(originalMatches.Length!=1)
                Error(header,"OriginalEvidence","The original legacy invoice could not be identified uniquely.");
            invoices.Add(new(group.Key,header,lines,noteLookup[group.Key].ToArray(),findingLookup[group.Key].ToArray(),
                originalMatches.Length==1?originalMatches[0]:null));
        }
        return new(invoices,diagnostics);

        LegacyInvoiceEvidence[] Read(string name,string[] required)
        {
            var sheets=workbook.Sheets.Where(sheet=>sheet.Name==name).ToArray();
            if(sheets.Length!=1)
            {
                diagnostics.Add(new(ImportDiagnosticScope.Worksheet,ImportSeverity.Error,"InvoiceWorksheet",
                    new(name),$"Exactly one {name} worksheet is required."));
                return [];
            }
            var sheet=sheets[0];
            var columns=sheet.Columns.Where(c=>!string.IsNullOrWhiteSpace(c.Header.Value))
                .GroupBy(c=>c.Header.Value!.Trim(),StringComparer.OrdinalIgnoreCase).ToArray();
            foreach(var field in required)
                if(!columns.Any(c=>c.Key.Equals(field,StringComparison.OrdinalIgnoreCase) && c.Count()==1))
                    diagnostics.Add(new(ImportDiagnosticScope.Header,ImportSeverity.Error,"InvoiceColumn",
                        new(name,sheet.HeaderRow),$"A unique {field} column is required."));
            var mapping=columns.Where(c=>c.Count()==1).ToDictionary(c=>c.Key,c=>c.Single().Number,StringComparer.OrdinalIgnoreCase);
            var result=new List<LegacyInvoiceEvidence>();
            foreach(var row in sheet.Rows)
            {
                ct.ThrowIfCancellationRequested();
                var fields=new Dictionary<string,ImportCell>(StringComparer.OrdinalIgnoreCase);
                foreach(var (field,index) in mapping)
                    if(row.Cells.TryGetValue(index,out var value)) fields[field]=value;
                result.Add(new(name,row.Number,fields));
            }
            return result.ToArray();
        }
        void Error(LegacyInvoiceEvidence row,string code,string message)=>
            diagnostics.Add(new(ImportDiagnosticScope.Row,ImportSeverity.Error,code,new(row.Worksheet,row.WorksheetRow),message));
    }

    private static string? Get(LegacyInvoiceEvidence row,string field)
    {
        if(!row.Fields.TryGetValue(field,out var cell) || cell.Kind is ImportCellKind.Blank or ImportCellKind.Formula or ImportCellKind.Error)
            return null;
        return string.IsNullOrWhiteSpace(cell.Value)?null:cell.Value.Trim();
    }
}
