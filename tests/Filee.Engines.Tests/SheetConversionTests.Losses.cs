// Spreadsheet → spreadsheet: what a workbook can hold and Filee doesn't carry over is named in the notice, one test
// case for each kind and each format it can come from (SheetLosses.cs).

using Filee.Engines.Hwp.Binary;
using Filee.Engines.Office;
using Filee.Engines.Office.Sheets;
using XlsbRecords = Filee.Engines.Tests.RecordWriter;

namespace Filee.Engines.Tests;

public partial class SheetConversionTests
{
    private const string BookRels = "xl/_rels/workbook.xml.rels";
    private const string Sheet1 = "xl/worksheets/sheet1.xml";

    private static Workbook PlainBook()
    {
        var sheet = new Worksheet("One") { PageSetup = new SheetPageSetup() };
        sheet.Set(0, 0, new SheetCell("Name", CellStyle.Default));
        sheet.Set(1, 0, new SheetCell("Kim", CellStyle.Default));
        return new Workbook { Sheets = { sheet } };
    }

    private static (string, string, string) Related(string type, string target = "x.xml") =>
        (BookRels, "</Relationships>", $"<Relationship Id=\"rIdMore\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/{type}\" Target=\"{target}\"/></Relationships>");

    private static (string, string, string) Package(string type) =>
        ("_rels/.rels", "</Relationships>", $"<Relationship Id=\"rIdMore\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/{type}\" Target=\"docProps/more.xml\"/></Relationships>");

    /// <summary>The line of the notice, whose words for drawings are those of printing.</summary>
    private static Core.Conversion.LeftOutPart Line(string kind, int count) => new((kind is "pictures" or "charts" ? "notice.renderer_left_out." : "notice.sheets_left_out.") + kind, count);

    public static TheoryData<string, string, int> XlsxLosses() => new()
    {
        { "external", "external", 0 }, { "connections", "connections", 0 }, { "query", "connections", 0 }, { "scenarios", "scenarios", 0 },
        { "views", "scenarios", 0 }, { "bookviews", "scenarios", 0 }, { "history", "history", 0 }, { "dialog", "sheets", 1 }, { "missing", "sheets", 1 },
        { "macros", "macros", 0 }, { "pivots", "pivots", 1 }, { "damagedpivots", "pivots", 1 }, { "background", "pictures", 1 }, { "tables", "tables", 1 },
        { "title", "properties", 0 }, { "custom", "properties", 0 }, { "phonetic", "phonetic", 0 },
    };

    [Theory]
    [MemberData(nameof(XlsxLosses))]
    public async Task What_an_xlsx_file_loses_is_named(string what, string notice, int count)
    {
        const string SheetRels = "xl/worksheets/_rels/sheet1.xml.rels";
        static string Rels(string type) => $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/{type}\" Target=\"../x/x1.xml\"/></Relationships>";
        const string Main = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"";
        (string, string, string)[] changes = what switch
        {
            "external" => [Related("externalLink")],
            "connections" => [Related("connections")],
            "query" => [(SheetRels, "", Rels("queryTable"))],
            "scenarios" => [(Sheet1, "</sheetData>", "</sheetData><scenarios><scenario name=\"best\"><inputCells r=\"A2\" val=\"1\"/></scenario></scenarios>")],
            "views" => [(Sheet1, "</sheetData>", "</sheetData><customSheetViews><customSheetView guid=\"{00000000-0000-0000-0000-000000000001}\"/></customSheetViews>")],
            "bookviews" => [("xl/workbook.xml", "</sheets>", "</sheets><customWorkbookViews/>")],
            "history" => [Related("revisionHeaders")],
            "dialog" => [Related("dialogsheet", "dialogsheets/sheet1.xml"), ("xl/workbook.xml", "</sheets>", "<sheet name=\"Ask\" sheetId=\"9\" r:id=\"rIdMore\"/></sheets>"),
                ("xl/dialogsheets/sheet1.xml", "", $"<dialogsheet {Main}/>")],
            "missing" => [Related("worksheet", "worksheets/sheet9.xml"), ("xl/workbook.xml", "</sheets>", "<sheet name=\"Gone\" sheetId=\"9\" r:id=\"rIdMore\"/></sheets>")],
            "macros" => [Related("vbaProject")],
            "pivots" => [(SheetRels, "", Rels("pivotTable")), ("xl/x/x1.xml", "", $"<pivotTableDefinition {Main} name=\"P\"><location ref=\"A1:A2\" firstHeaderRow=\"1\" firstDataRow=\"1\" firstDataCol=\"1\"/></pivotTableDefinition>")],
            "title" => [Package("core-properties"), ("docProps/more.xml", "", "<p xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:creator>Kim</dc:creator><dc:title>Prices</dc:title></p>")],
            "custom" => [Package("custom-properties"), ("docProps/more.xml", "", "<Properties><property name=\"Client\"/></Properties>")],
            "phonetic" => [(Sheet1, "</t></is>", "</t><rPh sb=\"0\" eb=\"1\"><t>x</t></rPh></is>")],
            "damagedpivots" => [(SheetRels, "", Rels("pivotTable"))],
            "background" => [(Sheet1, "</sheetData>", "</sheetData><picture r:id=\"rId7\"/>")],
            _ => [(Sheet1, "</sheetData>", "</sheetData><tableParts count=\"1\"><tablePart r:id=\"rId7\"/></tableParts>")],
        };
        var path = Changed(PlainBook(), "xlsx", changes);

        Assert.Equal([Line(notice, count)], (await Convert(path, "ods"))?.Parts);
        Assert.Equal([Line(notice, count)], (await Convert(path, "xls"))?.Parts);
        Assert.Empty(XlsxReader.Read(path).LeftOut); // printing doesn't ask
    }

    [Fact]
    public async Task The_style_of_a_table_is_named()
    {
        var book = DataBook();
        book.Sheets[0].DataTables.Add(new SheetDataTable("Sales", At("A1:C11"), 1, 0));
        var plain = Save(book, "xlsx");
        Assert.Null(await Convert(plain, "ods"));
        var styled = Changed(plain, ("xl/tables/table1.xml", "</table>", "<tableStyleInfo name=\"TableStyleMedium2\" showRowStripes=\"1\"/></table>"));

        Assert.Equal([new("notice.sheets_left_out.table_styles", 0)], (await Convert(styled, "ods"))?.Parts);
        // XLS has no tables, and says so.
        Assert.Equal([new("notice.sheets_left_out.tables", 1)], (await Convert(styled, "xls"))?.Parts);
    }

    [Theory]
    [InlineData("external", "external", 0)]
    [InlineData("connections", "connections", 0)]
    [InlineData("history", "history", 0)]
    [InlineData("bookviews", "scenarios", 0)]
    [InlineData("views", "scenarios", 0)]
    [InlineData("scenarios", "scenarios", 0)]
    [InlineData("background", "pictures", 1)]
    [InlineData("macros", "macros", 0)]
    [InlineData("dialog", "sheets", 1)]
    [InlineData("pivots", "pivots", 1)]
    [InlineData("tables", "tables", 1)]
    [InlineData("title", "properties", 0)]
    [InlineData("phonetic", "phonetic", 0)]
    public async Task What_an_xlsb_file_loses_is_named(string what, string notice, int count)
    {
        var file = new XlsbBuilder();
        var sheet = file.Sheet("One");
        sheet.Text(0, 0, "Name");
        switch (what)
        {
            case "bookviews":
                file.ExtraWorkbookRecords.Add(XlsbRecords.Encode(397, new byte[40]));
                break;
            case "views":
                sheet.ExtraRecords.Add(XlsbRecords.Encode(422, []));
                break;
            case "scenarios":
                sheet.ExtraRecords.Add(XlsbRecords.Encode(500, new byte[8]));
                break;
            case "background":
                sheet.ExtraRecords.Add(XlsbRecords.Encode(562, XlsbBuilder.WideString("rId7")));
                break;
            case "pivots":
                sheet.Relationships.Add(("rId7", "pivotTable", "../pivotTables/gone.bin"));
                break;
            case "tables":
                sheet.ExtraRecords.AddRange([XlsbRecords.Encode(660, XlsbBuilder.U32(1)), XlsbRecords.Encode(661, XlsbBuilder.WideString("rId7")), XlsbRecords.Encode(662, [])]);
                break;
            case "phonetic": // BrtCellRString
                sheet.ExtraRecords.AddRange([XlsbRecords.Encode(145, []), XlsbRecords.Encode(0, [.. XlsbBuilder.U32(5), .. new byte[13]]),
                    XlsbRecords.Encode(62, [.. XlsbBuilder.U32(0), .. XlsbBuilder.U32(0), 2, .. XlsbBuilder.WideString("k"), .. XlsbBuilder.WideString("x"), .. XlsbBuilder.U32(0)]), XlsbRecords.Encode(146, [])]);
                break;
            case "dialog":
                file.Sheet("Ask").Text(0, 0, "?");
                break;
        }
        var path = file.SaveXlsb(Path.Combine(fx.NewFolder(), "book.xlsb"));
        const string Rels = "xl/_rels/workbook.bin.rels";
        if (what is "external" or "connections" or "history" or "macros")
        {
            var type = what switch { "external" => "externalLink", "history" => "revisionHeaders", "macros" => "vbaProject", _ => what };
            Changed(path, (Rels, "</Relationships>", Related(type).Item3));
        }
        else if (what == "title")
        {
            Changed(path, Package("core-properties"), ("docProps/more.xml", "", "<p><title>Prices</title></p>"));
        }
        else if (what == "dialog")
        {
            Changed(path, (Rels, "relationships/worksheet\" Target=\"worksheets/sheet2.bin\"", "relationships/dialogsheet\" Target=\"worksheets/sheet2.bin\""));
        }

        Assert.Equal([Line(notice, count)], (await Convert(path, "xlsx"))?.Parts);
        Assert.Empty(XlsbReader.Read(path).LeftOut);
    }

    [Theory]
    [InlineData("external", "external", 0)]
    [InlineData("connections", "connections", 0)]
    [InlineData("query", "connections", 0)]
    [InlineData("history", "history", 0)]
    [InlineData("bookviews", "scenarios", 0)]
    [InlineData("views", "scenarios", 0)]
    [InlineData("scenarios", "scenarios", 0)]
    [InlineData("background", "pictures", 1)]
    [InlineData("macros", "macros", 0)]
    [InlineData("dialog", "sheets", 1)]
    [InlineData("chart", "charts", 1)]
    [InlineData("pivots", "pivots", 1)]
    [InlineData("title", "properties", 0)]
    [InlineData("author", null, 0)]
    [InlineData("phonetic", "phonetic", 0)]
    [InlineData("nophonetic", null, 0)]
    [InlineData("own", null, 0)]
    public async Task What_an_xls_file_loses_is_named(string what, string? notice, int count)
    {
        var file = new XlsBuilder();
        var sheet = file.Sheet("One").Number(0, 0, 1);
        switch (what)
        {
            case "external":
                file.Globals.Add((0x01AE, [1, 0, 5, 0, 0, 1, (byte)'b', .. "a.xls"u8, 2, 0, 0, (byte)'S', (byte)'1']));
                break;
            case "own": // this workbook itself, and the functions of add-ins
                file.Globals.AddRange([(0x01AE, [1, 0, 1, 4]), (0x01AE, [1, 0, 1, 0x3A])]);
                break;
            case "phonetic" or "nophonetic": // a shared string with a reading, or an empty one
                byte[] reading = what == "phonetic" ? [1, 0, 1, 0, (byte)'x', 0] : [0, 0, 0, 0];
                file.Globals.Add((0x00FC, [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 4, (byte)(10 + reading.Length), 0, 0, 0, (byte)'k', 1, 0, (byte)(6 + reading.Length), 0, 0, 0, 0, 0, 0, 0, .. reading]));
                break;
            case "connections":
                file.Globals.Add((0x0876, new byte[40]));
                break;
            case "bookviews":
                file.Globals.Add((0x01A9, new byte[50]));
                break;
            case "query":
                sheet.Record(0x01AD, new byte[30]);
                break;
            case "views":
                sheet.Record(0x01AA, new byte[64]);
                break;
            case "scenarios":
                sheet.Record(0x00AE, new byte[8]);
                break;
            case "background":
                sheet.Record(0x00E9, new byte[8]);
                break;
            case "dialog":
                sheet.Record(0x0081, [0x10, 0]);
                break;
            case "pivots":
                sheet.Record(0x00B0, new byte[60]);
                break;
            case "macros":
                file.Globals.Add((0x00D3, []));
                break;
            case "chart":
                file.ChartSheet("Graph", [(0x0809, XlsBuilder.Bof(0x0020)), (0x000A, [])]);
                break;
        }
        var path = file.Save(Path.Combine(fx.NewFolder(), "book.xls"));
        if (what is "history" or "title" or "author")
        {
            var parts = new CompoundFileWriter();
            using (var from = Documents.CompoundFile.Open(path, Documents.DocumentLimits.Default))
                parts.Add("Workbook", from.Read("Workbook")!);
            if (what == "history")
                parts.Add("Revision Log", new byte[600]);
            else
                parts.Add("\u0005SummaryInformation", Summary(what == "title" ? 2 : 4, "Prices"));
            using var output = File.Create(path);
            parts.Write(output);
        }

        Assert.Equal(notice is null ? null : [Line(notice, count)], (await Convert(path, "xlsx"))?.Parts);
        Assert.Empty(XlsReader.Read(path, cancellationToken: Cancel).LeftOut);
    }

    /// <summary>A property set with one text.</summary>
    private static byte[] Summary(int id, string text)
    {
        static byte[] Number(int value) => BitConverter.GetBytes(value);
        return [0xFE, 0xFF, 0, 0, .. new byte[20], .. Number(1), .. new byte[16], .. Number(48), .. Number(24 + text.Length * 2), .. Number(1), .. Number(id), .. Number(16), .. Number(0x1F), .. Number(text.Length), .. System.Text.Encoding.Unicode.GetBytes(text)];
    }

    [Theory]
    [InlineData("dde", "external", 0)]
    [InlineData("source", "external", 0)]
    [InlineData("cells", "external", 0)]
    [InlineData("copy", "external", 0)]
    [InlineData("connections", "connections", 0)]
    [InlineData("history", "history", 0)]
    [InlineData("scenarios", "scenarios", 0)]
    [InlineData("macros", "macros", 0)]
    [InlineData("pivots", "pivots", 1)]
    [InlineData("title", "properties", 0)]
    public async Task What_an_ods_file_loses_is_named(string what, string notice, int count)
    {
        const string End = "</office:spreadsheet>";
        const string Link = " xmlns:xlink=\"http://www.w3.org/1999/xlink\" xlink:type=\"simple\" xlink:href=\"../prices.ods\"";
        var table = what is "source" or "scenarios" ? "<table:table table:name=\"One\"" : "";
        var change = what switch
        {
            "dde" => (End, "<table:dde-links><table:dde-link/></table:dde-links>" + End),
            "copy" => (End, $"<table:table table:name=\"'file:///C:/prices.ods'#$S\"><table:table-source{Link}/><table:table-row><table:table-cell/></table:table-row></table:table>" + End),
            "connections" => (End, "<table:database-ranges><table:database-range table:name=\"__Anonymous_Sheet_DB__0\" table:target-range-address=\"One.A1:One.A2\"><table:database-source-table table:database-name=\"d\" table:database-table-name=\"t\"/></table:database-range></table:database-ranges>" + End),
            "history" => (End, "<table:tracked-changes/>" + End),
            "pivots" => (End, "<table:data-pilot-tables><table:data-pilot-table table:name=\"P\"/></table:data-pilot-tables>" + End),
            "macros" or "title" => ("", ""),
            _ => (table, table),
        };
        var path = Save(PlainBook(), "ods");
        if (what is "source" or "scenarios" or "cells")
        {
            // The element goes first in the table, or in its first cell.
            string content;
            using (var zip = System.IO.Compression.ZipFile.OpenRead(path))
            using (var reader = new StreamReader(zip.GetEntry("content.xml")!.Open()))
                content = reader.ReadToEnd();
            var at = content.IndexOf(what == "cells" ? "<table:table-cell" : "<table:table ", StringComparison.Ordinal);
            var tag = content[at..(content.IndexOf('>', at) + 1)];
            Assert.False(tag.EndsWith("/>", StringComparison.Ordinal));
            var inside = what switch
            {
                "source" => $"<table:table-source{Link}/>",
                "cells" => $"<table:cell-range-source table:name=\"A\" table:last-column-spanned=\"1\" table:last-row-spanned=\"1\"{Link}/>",
                _ => "<table:scenario table:scenario-ranges=\"One.A1:One.A2\" table:is-active=\"true\"/>",
            };
            Changed(path, ("content.xml", content, content.Insert(at + tag.Length, inside)));
        }
        else if (what == "macros")
        {
            Changed(path, ("Basic/Standard/Module1.xml", "", "<x/>"));
        }
        else if (what == "title")
        {
            Changed(path, ("meta.xml", "", "<office:document-meta xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><office:meta><dc:title>Prices</dc:title></office:meta></office:document-meta>"));
        }
        else
        {
            Changed(path, ("content.xml", change.Item1, change.Item2));
        }

        Assert.Equal([Line(notice, count)], (await Convert(path, "xlsx"))?.Parts);
        Assert.Single(ReadWhole(path).Sheets);
        Assert.Empty(OdsReader.Read(path).LeftOut);
    }
}
