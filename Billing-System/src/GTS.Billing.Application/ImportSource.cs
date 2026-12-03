namespace GTS.Billing.Application;

public enum ImportCellKind { Blank, Text, Number, Date, Boolean, Formula, Error }
public enum ImportDiagnosticScope { File, Worksheet, Header, Row, Field }
public enum ImportSeverity { Warning, Error }

public sealed record ImportLocation(string? Worksheet=null,int? Row=null,int? Column=null);
public sealed record ImportDiagnostic(ImportDiagnosticScope Scope,ImportSeverity Severity,string Code,
    ImportLocation Location,string Message);
public sealed record ImportCell(ImportCellKind Kind,string? Value,int? StyleIndex=null,int? NumberFormatId=null,
    string? CustomNumberFormat=null);
public sealed record ImportRow(int Number,IReadOnlyDictionary<int,ImportCell> Cells);
public sealed record ImportColumn(int Number,ImportCell Header);
public sealed record ImportSourceInfo(string FileName,long Length,string Sha256,string Format);
public sealed record ImportSheet(string Name,bool Uses1904Dates,int HeaderRow,IReadOnlyList<ImportColumn> Columns,
    IReadOnlyList<ImportRow> Rows);
public sealed record ImportReadResult(ImportSourceInfo? Source,IReadOnlyList<ImportSheet> Sheets,
    IReadOnlyList<ImportDiagnostic> Diagnostics)
{
    public bool HasStructuralErrors=>Sheets.Count==0 || Diagnostics.Any(d=>d.Severity==ImportSeverity.Error &&
        d.Scope is ImportDiagnosticScope.File or ImportDiagnosticScope.Worksheet or ImportDiagnosticScope.Header);
}

public sealed record ImportReadLimits(int FileBytes=16*1024*1024,int Worksheets=8,int Columns=128,
    int Rows=50_000,int CellCharacters=8192,long DecodedCharacters=8_000_000,long ExpandedBytes=48*1024*1024,
    int ArchiveEntries=256,int ExpansionRatio=250);

public interface IImportSourceReader
{
    // The caller owns the input stream. Reading starts at its current position.
    Task<ImportReadResult> ReadAsync(string fileName,Stream input,ImportReadLimits? limits=null,
        CancellationToken cancellationToken=default);
}
