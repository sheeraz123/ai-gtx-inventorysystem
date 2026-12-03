using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using GTS.Billing.Application;

namespace GTS.Billing.Infrastructure;

public sealed class ImportSourceReader : IImportSourceReader
{
    private static readonly XNamespace SheetNs="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace OfficeRel="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRel="http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace ContentNs="http://schemas.openxmlformats.org/package/2006/content-types";

    public async Task<ImportReadResult> ReadAsync(string fileName,Stream input,ImportReadLimits? limits=null,
        CancellationToken cancellationToken=default)
    {
        limits??=new();
        if(limits.FileBytes<=0 || limits.Worksheets<=0 || limits.Columns<=0 || limits.Rows<=0 ||
            limits.CellCharacters<=0 || limits.DecodedCharacters<=0 || limits.ExpandedBytes<=0 ||
            limits.ArchiveEntries<=0 || limits.ExpansionRatio<=0)
            throw new ArgumentOutOfRangeException(nameof(limits));
        var name=Path.GetFileName(fileName);
        var extension=Path.GetExtension(name).ToLowerInvariant();
        ImportSourceInfo? source=null;
        var diagnostics=new List<ImportDiagnostic>();
        try
        {
            if(extension is not (".csv" or ".xlsx"))
                throw Failure("UnsupportedFormat","Select a UTF-8 .csv or an unencrypted, macro-free .xlsx workbook.");
            using var bytes=new MemoryStream();
            var buffer=new byte[65536];
            int count;
            while((count=await input.ReadAsync(buffer.AsMemory(),cancellationToken).ConfigureAwait(false))!=0)
            {
                if(bytes.Length+count>limits.FileBytes) throw Failure("FileSize","The file exceeds the import size limit.");
                bytes.Write(buffer,0,count);
            }
            var content=bytes.ToArray();
            bytes.Position=0;
            source=new(name,content.Length,Convert.ToHexString(SHA256.HashData(content)),extension[1..]);
            var budget=new Budget(limits,cancellationToken);
            var sheets=await Task.Run<IReadOnlyList<ImportSheet>>(()=>extension==".csv"
                ? [ReadCsv(content,budget)] : ReadExcel(bytes,budget,diagnostics),cancellationToken).ConfigureAwait(false);
            return new(source,sheets,diagnostics);
        }
        catch(ParseFailure error)
        {
            diagnostics.Add(error.Diagnostic);
        }
        catch(DecoderFallbackException)
        {
            diagnostics.Add(Error("Encoding","CSV must use valid UTF-8, with or without a UTF-8 BOM."));
        }
        catch(Exception e) when(e is IOException or InvalidDataException or XmlException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            diagnostics.Add(Error("UnreadableSource","The source could not be read. Check for a malformed or encrypted workbook, or an inaccessible file."));
        }
        return new(source,[],diagnostics);
    }

    private static ImportSheet ReadCsv(byte[] bytes,Budget budget)
    {
        var offset=bytes.AsSpan().StartsWith(new byte[]{0xef,0xbb,0xbf})?3:0;
        var text=new UTF8Encoding(false,true).GetString(bytes,offset,bytes.Length-offset);
        var fields=new Dictionary<int,ImportCell>();
        var field=new StringBuilder();
        var rows=new List<ImportRow>();
        var line=1;
        var recordLine=1;
        var quoted=false;
        var closed=false;
        bool AtNewline(int i)=>text[i] is '\r' or '\n';
        ImportLocation Location()=>new(null,recordLine,fields.Count+1);
        void Append(char value)
        {
            if(field.Length>=budget.Limits.CellCharacters)
                throw Failure("CellSize","A field exceeds the cell length limit.",Location());
            field.Append(value);
        }
        void FinishField()
        {
            var column=fields.Count+1;
            budget.Column(column,Location());
            var value=field.ToString();
            budget.Cell(value,Location());
            fields.Add(column,new(value.Length==0?ImportCellKind.Blank:ImportCellKind.Text,value));
            field.Clear();
            closed=false;
        }
        void FinishRecord()
        {
            FinishField();
            if(fields.Values.Any(cell=>cell.Kind!=ImportCellKind.Blank))
            {
                if(rows.Count!=0) budget.Row(new("CSV",recordLine));
                rows.Add(new(recordLine,fields));
            }
            fields=new();
        }
        for(var i=0;i<text.Length;i++)
        {
            if((i&4095)==0) budget.Token.ThrowIfCancellationRequested();
            var ch=text[i];
            if(ch=='\0' || ch=='\ufeff') throw Failure("Encoding","Unexpected NUL or byte-order marker in CSV.",Location());
            if(quoted)
            {
                if(ch=='"')
                {
                    if(i+1<text.Length && text[i+1]=='"'){Append('"');i++;}
                    else {quoted=false;closed=true;}
                }
                else
                {
                    if(ch=='\r' || (ch=='\n' && (i==0 || text[i-1]!='\r'))) line++;
                    Append(ch);
                }
                continue;
            }
            if(closed && ch!=',' && !AtNewline(i))
                throw Failure("CsvQuote","Unexpected text after a quoted field.",Location());
            if(ch==','){FinishField();continue;}
            if(AtNewline(i))
            {
                FinishRecord();
                if(ch=='\r' && i+1<text.Length && text[i+1]=='\n') i++;
                recordLine=++line;
                continue;
            }
            if(ch=='"')
            {
                if(field.Length!=0) throw Failure("CsvQuote","A quote in an unquoted field must be escaped.",Location());
                quoted=true;
            }
            else Append(ch);
        }
        if(quoted) throw Failure("CsvQuote","A quoted field was not closed.",Location());
        if(field.Length!=0 || fields.Count!=0 || closed) FinishRecord();
        return WithHeader("CSV",false,rows,budget);
    }

    private static IReadOnlyList<ImportSheet> ReadExcel(Stream bytes,Budget budget,List<ImportDiagnostic> diagnostics)
    {
        using var archive=new ZipArchive(bytes,ZipArchiveMode.Read,true);
        var entries=new Dictionary<string,ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        long expanded=0;
        foreach(var entry in archive.Entries)
        {
            budget.Token.ThrowIfCancellationRequested();
            if(entries.Count>=budget.Limits.ArchiveEntries || !entries.TryAdd(entry.FullName,entry) ||
                entry.Length>budget.Limits.ExpandedBytes-expanded ||
                (entry.Length>0 && (entry.CompressedLength<=0 ||
                    entry.Length/(decimal)entry.CompressedLength>budget.Limits.ExpansionRatio)))
                throw Failure("WorkbookExpansion","The workbook contains duplicate parts or exceeds the archive expansion limits.");
            expanded+=entry.Length;
        }
        XElement Part(string name)
        {
            budget.Token.ThrowIfCancellationRequested();
            if(!entries.TryGetValue(name,out var entry))
                throw Failure("MissingPart","A required workbook part is missing.");
            using var stream=entry.Open();
            using var verifiedBytes=new MemoryStream();
            var buffer=new byte[65536];
            int count;
            while((count=stream.Read(buffer,0,buffer.Length))!=0)
            {
                budget.Token.ThrowIfCancellationRequested();
                if(verifiedBytes.Length+count>entry.Length)
                    throw Failure("WorkbookExpansion","The decompressed part exceeds its declared size.");
                verifiedBytes.Write(buffer,0,count);
            }
            if(verifiedBytes.Length!=entry.Length)
                throw Failure("WorkbookExpansion","The decompressed part does not match its declared size.");
            verifiedBytes.Position=0;
            using var xml=XmlReader.Create(verifiedBytes,new XmlReaderSettings
            {
                DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=budget.Limits.ExpandedBytes
            });
            return XElement.Load(xml,LoadOptions.PreserveWhitespace);
        }
        var content=Part("[Content_Types].xml");
        var workbookOverrides=content.Elements(ContentNs+"Override")
            .Where(x=>(string?)x.Attribute("PartName")=="/xl/workbook.xml").ToArray();
        var workbookTypes=workbookOverrides.Length>0?workbookOverrides:content.Elements(ContentNs+"Default")
            .Where(x=>string.Equals((string?)x.Attribute("Extension"),"xml",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(workbookTypes.Length!=1 ||
            (string?)workbookTypes[0].Attribute("ContentType")!="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml" ||
            entries.Keys.Any(x=>x.EndsWith("vbaProject.bin",StringComparison.OrdinalIgnoreCase)) ||
            content.Elements().Any(x=>((string?)x.Attribute("ContentType"))?.Contains("macroEnabled",StringComparison.OrdinalIgnoreCase)==true))
            throw Failure("WorkbookType","Only standard macro-free .xlsx workbooks are supported.");
        var book=Part("xl/workbook.xml");
        var relationships=Part("xl/_rels/workbook.xml.rels").Elements(PackageRel+"Relationship")
            .ToDictionary(x=>(string?)x.Attribute("Id")??"",StringComparer.Ordinal);
        string Target(XElement rel)
        {
            var target=(string?)rel.Attribute("Target")??"";
            if((string?)rel.Attribute("TargetMode")=="External" || target.Length==0 ||
                target.Contains(':') || target.Contains('\\') || target.Contains('%') ||
                target.Split('/').Any(n=>n is ".." or "."))
                throw Failure("WorkbookRelationship","A workbook relationship does not identify a supported local part.");
            return target.StartsWith('/')?target[1..]:"xl/"+target;
        }
        var dimensions=book.Element(SheetNs+"sheets")?.Elements(SheetNs+"sheet").ToArray()??[];
        if(dimensions.Length==0 || dimensions.Length>budget.Limits.Worksheets)
            throw Failure("WorksheetCount","The workbook has no readable worksheets or exceeds the worksheet limit.");
        var sharedRel=relationships.Values.SingleOrDefault(rel=>(string?)rel.Attribute("Type")==OfficeRel.NamespaceName+"/sharedStrings");
        var stylesRel=relationships.Values.SingleOrDefault(rel=>(string?)rel.Attribute("Type")==OfficeRel.NamespaceName+"/styles");
        var formats=new Dictionary<int,string>();
        int?[] styleFormats=[];
        if(stylesRel is not null)
        {
            var styles=Part(Target(stylesRel));
            foreach(var format in styles.Element(SheetNs+"numFmts")?.Elements(SheetNs+"numFmt")??[])
            {
                budget.Token.ThrowIfCancellationRequested();
                var code=(string?)format.Attribute("formatCode");
                budget.Cell(code,new());
                if(code is null || !int.TryParse((string?)format.Attribute("numFmtId"),NumberStyles.None,
                    CultureInfo.InvariantCulture,out var id) || !formats.TryAdd(id,code))
                    throw Failure("NumberFormat","The workbook contains an invalid or duplicate number format.");
            }
            styleFormats=styles.Element(SheetNs+"cellXfs")?.Elements(SheetNs+"xf")
                .Select(x=>int.TryParse((string?)x.Attribute("numFmtId"),NumberStyles.None,
                    CultureInfo.InvariantCulture,out var id)?id:(int?)null).ToArray()??[];
        }
        var strings=new List<string>();
        if(sharedRel is not null)
        {
            foreach(var item in Part(Target(sharedRel)).Elements(SheetNs+"si"))
            {
                budget.Token.ThrowIfCancellationRequested();
                var value=RichText(item);
                budget.Cell(value,new());
                if(strings.Count>=budget.Limits.DecodedCharacters)
                    throw Failure("SharedStrings","The shared-string table exceeds the import limits.");
                strings.Add(value);
            }
        }
        var dateMode=(string?)book.Element(SheetNs+"workbookPr")?.Attribute("date1904") is "1" or "true";
        var sheets=new List<ImportSheet>();
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var sheet in dimensions)
        {
            var name=(string?)sheet.Attribute("name")??"";
            if(string.IsNullOrWhiteSpace(name) || !names.Add(name) ||
                !relationships.TryGetValue((string?)sheet.Attribute(OfficeRel+"id")??"",out var rel) ||
                (string?)rel.Attribute("Type")!=OfficeRel.NamespaceName+"/worksheet")
                throw Failure("WorksheetRelationship","A worksheet name or relationship is invalid.",new(name));
            var part=Part(Target(rel));
            var data=part.Element(SheetNs+"sheetData");
            if(data is null)
                throw Failure("WorksheetData","Worksheet data is missing.",new(name));
            var rows=new List<ImportRow>();
            var priorRow=0;
            foreach(var row in data.Elements(SheetNs+"row"))
            {
                budget.Token.ThrowIfCancellationRequested();
                var n=(string?)row.Attribute("r");
                var number=n is null?priorRow+1:int.TryParse(n,NumberStyles.None,CultureInfo.InvariantCulture,out var parsed)?parsed:0;
                if(number<=priorRow || number>1_048_576 || number>(long)budget.Limits.Rows+1)
                    throw Failure("RowIndex","A worksheet row is invalid or outside the allowed dimensions.",new(name,number));
                priorRow=number;
                var cells=new Dictionary<int,ImportCell>();
                var column=0;
                foreach(var cell in row.Elements(SheetNs+"c"))
                {
                    budget.Token.ThrowIfCancellationRequested();
                    var reference=(string?)cell.Attribute("r");
                    var next=reference is null?column+1:ColumnOf(reference,number);
                    var location=new ImportLocation(name,number,next);
                    if(next<=column) throw Failure("CellReference","A cell reference is invalid or out of order.",location);
                    column=next;
                    budget.Column(column,location);
                    var value=ReadCell(cell,strings,location);
                    if(value.StyleIndex is int style && style<styleFormats.Length && styleFormats[style] is int formatId)
                        value=value with {NumberFormatId=formatId,CustomNumberFormat=formats.GetValueOrDefault(formatId)};
                    budget.Cell(value.Value,location);
                    cells.Add(column,value);
                    if(value.Kind is ImportCellKind.Formula or ImportCellKind.Error)
                        diagnostics.Add(new(ImportDiagnosticScope.Field,ImportSeverity.Error,
                            value.Kind==ImportCellKind.Formula?"FormulaCell":"UnsupportedCell",location,
                            "This cell cannot supply an authoritative import value."));
                }
                if(cells.Values.Any(cell=>cell.Kind!=ImportCellKind.Blank))
                {
                    if(rows.Count!=0) budget.Row(new(name,number));
                    rows.Add(new(number,cells));
                }
            }
            sheets.Add(WithHeader(name,dateMode,rows,budget));
        }
        return sheets;
    }

    private static string RichText(XElement parent)=>string.Concat(parent.Elements(SheetNs+"t").Select(e=>e.Value)
        .Concat(parent.Elements(SheetNs+"r").SelectMany(r=>r.Elements(SheetNs+"t")).Select(e=>e.Value)));

    private static ImportCell ReadCell(XElement cell,List<string> strings,ImportLocation location)
    {
        var style=int.TryParse((string?)cell.Attribute("s"),NumberStyles.None,CultureInfo.InvariantCulture,out var s)?s:(int?)null;
        if(cell.Element(SheetNs+"f") is not null) return new(ImportCellKind.Formula,null,style);
        var value=(string?)cell.Element(SheetNs+"v");
        switch((string?)cell.Attribute("t"))
        {
            case "inlineStr":
                return new(ImportCellKind.Text,cell.Element(SheetNs+"is") is { } inline?RichText(inline):"",style);
            case "s":
                if(!int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out var index) || index>=strings.Count)
                    throw Failure("SharedString","An invalid shared-string reference was found.",location);
                return new(ImportCellKind.Text,strings[index],style);
            case "str": return new(ImportCellKind.Text,value,style);
            case "d": return new(ImportCellKind.Date,value,style);
            case "b": return value is "0" or "1"?new(ImportCellKind.Boolean,value,style):new(ImportCellKind.Error,null,style);
            case null:
            case "n":
                if(string.IsNullOrEmpty(value)) return new(ImportCellKind.Blank,value,style);
                return double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out var number) && double.IsFinite(number)
                    ?new(ImportCellKind.Number,value,style):new(ImportCellKind.Error,null,style);
            default: return new(ImportCellKind.Error,null,style);
        }
    }

    private static int ColumnOf(string reference,int row)
    {
        var column=0;
        var i=0;
        while(i<reference.Length && reference[i] is >= 'A' and <= 'Z')
        {
            column=column*26+reference[i++]-'A'+1;
            if(column>16384) return 0;
        }
        return int.TryParse(reference.AsSpan(i),NumberStyles.None,CultureInfo.InvariantCulture,out var r) && r==row?column:0;
    }

    private static ImportSheet WithHeader(string name,bool date1904,List<ImportRow> rows,Budget budget)
    {
        if(rows.Count==0) throw Failure("MissingHeader","The source has no header row.",new(name));
        var header=rows[0];
        var width=header.Cells.Keys.Max();
        foreach(var row in rows.Skip(1))
        {
            budget.Token.ThrowIfCancellationRequested();
            if(row.Cells.Any(c=>c.Key>width && c.Value.Kind!=ImportCellKind.Blank))
                throw Failure("ExtraCell","A data field has no matching header column.",new(name,row.Number));
        }
        return new(name,date1904,header.Number,Enumerable.Range(1,width)
            .Select(i=>new ImportColumn(i,header.Cells.GetValueOrDefault(i,new(ImportCellKind.Blank,null)))).ToArray(),rows.Skip(1).ToArray());
    }

    private static ImportDiagnostic Error(string code,string message,ImportLocation? location=null)=>new(
        location?.Column is not null?ImportDiagnosticScope.Field:location?.Row is not null?ImportDiagnosticScope.Row:
            location?.Worksheet is not null?ImportDiagnosticScope.Worksheet:ImportDiagnosticScope.File,
        ImportSeverity.Error,code,location??new(),message);
    private static ParseFailure Failure(string code,string message,ImportLocation? location=null)=>new(Error(code,message,location));
    private sealed class ParseFailure(ImportDiagnostic diagnostic):Exception(diagnostic.Message)
    {
        public ImportDiagnostic Diagnostic {get;}=diagnostic;
    }
    private sealed class Budget(ImportReadLimits limits,CancellationToken token)
    {
        private long characters;
        private int rows;
        public ImportReadLimits Limits=>limits;
        public CancellationToken Token=>token;
        public void Cell(string? value,ImportLocation location)
        {
            if(value is null) return;
            if(value.Length>limits.CellCharacters || value.Length>limits.DecodedCharacters-characters)
                throw Failure("DecodedSize","The cell or total decoded text exceeds the import limits.",location);
            characters+=value.Length;
        }
        public void Column(int column,ImportLocation location)
        {
            if(column<1 || column>limits.Columns) throw Failure("ColumnLimit","A column exceeds the import limits.",location);
        }
        public void Row(ImportLocation location)
        {
            if(++rows>limits.Rows) throw Failure("RowLimit","The source exceeds the import row limit.",location);
        }
    }
}
