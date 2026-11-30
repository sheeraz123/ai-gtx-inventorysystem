using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;
using GTS.Billing.Application;

namespace GTS.Billing.Presentation.Wpf;

internal static class ReceiptHistoryExport
{
    internal static void Write(string path,DateOnly date,IReadOnlyList<ReceiptHistoryRow> rows,PostedReceipt totals,bool xlsx)
    {
        IEnumerable<object[]> Data()
        {
            yield return ["Financial as of",date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)];
            yield return ["Receipt","Receipt date","Customer","Financial year","Original","Gross recognized","Net recognized",
                "Pending cheque","Future effective","Bounced or cancelled","Returned","Reversed","Allocated","Unallocated as of date"];
            foreach(var row in rows) yield return [row.Number,row.Date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
                row.Customer,row.Year,..Amounts(row.Amounts)];
            yield return ["Filtered totals","","","",..Amounts(totals)];
        }
        WriteTable(path,"Receipt history",Data(),xlsx);
    }

    internal static void WriteTable(string path,string title,IEnumerable<object[]> data,bool xlsx)
    {
        if(!xlsx)
        {
            using var file=new StreamWriter(path,false,new UTF8Encoding(true));
            foreach(var row in data) file.WriteLine(string.Join(",",row.Select(Csv)));
            return;
        }
        using var stream=File.Create(path);
        using var zip=new ZipArchive(stream,ZipArchiveMode.Create);
        WritePart("[Content_Types].xml","""
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
              <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
              <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
            </Types>
            """);
        WritePart("_rels/.rels","""
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
            </Relationships>
            """);
        WritePart("xl/workbook.xml",$$"""
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"
                      xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets><sheet name="{{title}}" sheetId="1" r:id="rId1"/></sheets>
            </workbook>
            """);
        WritePart("xl/_rels/workbook.xml.rels","""
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
            </Relationships>
            """);
        WritePart("xl/styles.xml","""
            <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <numFmts count="1"><numFmt numFmtId="164" formatCode="&quot;₹&quot;#,##0.00"/></numFmts>
              <fonts count="1"><font/></fonts><fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills>
              <borders count="1"><border/></borders><cellStyleXfs count="1"><xf/></cellStyleXfs>
              <cellXfs count="4"><xf/><xf numFmtId="14" applyNumberFormat="1"/><xf numFmtId="22" applyNumberFormat="1"/><xf numFmtId="164" applyNumberFormat="1"/></cellXfs>
            </styleSheet>
            """);
        using var sheet=zip.CreateEntry("xl/worksheets/sheet1.xml").Open();
        using var xml=XmlWriter.Create(sheet,new XmlWriterSettings{Encoding=new UTF8Encoding(false)});
        const string spreadsheet="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        xml.WriteStartElement("worksheet",spreadsheet);
        xml.WriteStartElement("sheetData",spreadsheet);
        foreach(var row in data)
        {
            xml.WriteStartElement("row",spreadsheet);
            foreach(var cell in row)
            {
                xml.WriteStartElement("c",spreadsheet);
                if(cell is DateOnly or DateTime or decimal)
                {
                    var (format,value)=cell switch
                    {
                        DateOnly date=>("1",date.ToDateTime(TimeOnly.MinValue).ToOADate().ToString(CultureInfo.InvariantCulture)),
                        DateTime date=>("2",date.ToOADate().ToString(CultureInfo.InvariantCulture)),
                        decimal numeric=>("3",numeric.ToString(CultureInfo.InvariantCulture)),
                        _=>throw new InvalidOperationException("Unsupported numeric cell.")
                    };
                    xml.WriteAttributeString("s",format);
                    xml.WriteElementString("v",spreadsheet,value);
                }
                else
                {
                    xml.WriteAttributeString("t","inlineStr");
                    xml.WriteStartElement("is",spreadsheet);
                    xml.WriteElementString("t",spreadsheet,string.Concat((cell.ToString()??"").Where(XmlConvert.IsXmlChar)));
                    xml.WriteEndElement();
                }
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
        xml.WriteEndElement();

        void WritePart(string entry,string contents)
        {
            using var part=new StreamWriter(zip.CreateEntry(entry).Open(),new UTF8Encoding(false));
            part.Write(contents);
        }
    }

    private static IEnumerable<object> Amounts(PostedReceipt p)=>
        [p.Total,p.Recognized+p.Reversed+p.Returned,p.Recognized,p.PendingCheque,p.Scheduled,p.BouncedOrCancelled,
            p.Returned,p.Reversed,p.Allocated,p.Unallocated];

    private static string Csv(object value)
    {
        if(value is decimal number) return number.ToString(CultureInfo.InvariantCulture);
        var text=value switch {DateOnly date=>date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
            DateTime date=>date.ToString("u",CultureInfo.InvariantCulture),_=>value.ToString()??""};
        var trimmed=text.TrimStart();
        if(trimmed.Length>0 && "=+-@".Contains(trimmed[0]) || text.Length>0 && char.IsControl(text[0]))
            text="'"+text;
        return "\"" + text.Replace("\"","\"\"") + "\"";
    }
}
