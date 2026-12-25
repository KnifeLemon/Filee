// Spreadsheet → spreadsheet: filters, tables, data validations and defined names, and what is only named: pivot tables,
// protection and macros.

using System.IO.Compression;
using System.Text;
using Filee.Engines.Office;
using Filee.Engines.Office.Sheets;
using XlsbRecords = Filee.Engines.Tests.RecordWriter;

namespace Filee.Engines.Tests;

public partial class SheetConversionTests
{
    /// <summary>Four columns with headers and ten rows, and a second sheet to point to.</summary>
    private static Workbook DataBook()
    {
        var book = new Workbook();
        var sheet = new Worksheet("Data & more");
        string[] headers = ["Name", "Kind <x>", "Count", "Day"];
        for (var column = 0; column < 4; column++)
        {
            sheet.Set(0, column, new SheetCell(headers[column], CellStyle.Default));
            for (var row = 1; row <= 10; row++)
                sheet.Set(row, column, column < 2 ? new SheetCell($"t{row % 3}", CellStyle.Default) : new SheetCell(row.ToString(System.Globalization.CultureInfo.InvariantCulture), CellStyle.Default, IsNumber: true) { Value = row });
        }
        var other = new Worksheet("Bob's");
        for (var row = 0; row < 5; row++)
            other.Set(row, 0, new SheetCell("e" + row, CellStyle.Default));
        book.Sheets.Add(sheet);
        book.Sheets.Add(other);
        return book;
    }

    private static CellRange At(string cells) => CellRange.Parse(cells)!.Value;

    private static string Say(FilterColumn c) => $"{c.Column} [{string.Join('|', c.Values)}] {c.Blank} [{string.Join('|', c.Tests.Select(t => t.Operator + " " + t.Value))}] {c.Both && c.Tests.Count > 1} {c.Top} {c.NoButton}";

    private static readonly FilterColumn[] Criteria =
    [
        new(0) { Values = ["t1", "a & <b>", "say \"x\""] },
        new(0) { Values = ["t1"] },
        new(0) { Blank = true },
        new(2) { Tests = [new("greaterThanOrEqual", "3")] },
        new(2) { Tests = [new("greaterThan", "2.5"), new("notEqual", "7")], Both = true },
        new(2) { Tests = [new("lessThan", "2"), new("greaterThan", "9")] },
        new(1) { Tests = [new("notEqual", " ")] },
        new(3) { Top = new FilterTop(3, true, false, null) },
        new(3) { Top = new FilterTop(25, false, true, null) },
    ];

    [Theory]
    [InlineData("xlsx")]
    [InlineData("ods")]
    public void Filters_are_kept(string format)
    {
        foreach (var column in Criteria)
        {
            var book = DataBook();
            book.Sheets[0].Filter = new SheetFilter(At("A1:D11"), [column]);
            book.Sheets[0].HiddenRows.UnionWith([2, 3]);
            var path = Save(book, format);
            var back = ReadWhole(path);

            Assert.Equal(At("A1:D11"), back.Sheets[0].Filter!.Range);
            Assert.Equal(Say(column), Say(Assert.Single(back.Sheets[0].Filter!.Columns)));
            Assert.Equal([2, 3], back.Sheets[0].HiddenRows.Order());
            Assert.Null(SpreadsheetConverter.NotKept(book, format, 0));
            Assert.Empty(back.LeftOut);
            Assert.Empty(back.Names);
        }
    }

    [Theory]
    [InlineData("xlsx", 0)]
    [InlineData("ods", 2)]
    public void Several_columns_filter_together(string format, int lost)
    {
        var book = DataBook();
        FilterColumn[] columns = [new(0) { Values = ["t1", "t2"], Blank = true }, new(1) { Tests = [new("equal", "t*")] }, new(2) { Tests = [new("greaterThan", "1"), new("lessThan", "9")], Both = true }, new(3) { Values = ["4", "5"] }];
        book.Sheets[0].Filter = new SheetFilter(At("A1:D11"), columns);
        var back = ReadWhole(Save(book, format));

        Assert.Equal(columns.Where(c => lost == 0 || c.Column > 1).Select(Say), back.Sheets[0].Filter!.Columns.Select(Say));
        Assert.Equal(lost, book.LeftOut.GetValueOrDefault("filters"));
        if (format == "ods")
            Assert.DoesNotContain("t*", Whole(Save(book, format)), StringComparison.Ordinal);
    }

    [Fact]
    public void Tables_are_kept()
    {
        foreach (var format in new[] { "xlsx", "ods" })
        {
            var book = DataBook();
            var sheet = book.Sheets[0];
            var filter = new SheetFilter(At("A1:C10"), [Criteria[3]]);
            sheet.DataTables.Add(new SheetDataTable("Sales", At("A1:C11"), 1, 1) { Filter = filter });
            var other = book.Sheets[1];
            other.DataTables.Add(new SheetDataTable("Sales", At("A1:A3"), 1, 0)); // the same name again
            var back = ReadWhole(Save(book, format));

            var table = Assert.Single(back.Sheets[0].DataTables);
            Assert.Equal(("Sales", At("A1:C10"), 1, 0), (table.Name, table.Range, table.HeaderRows, table.TotalRows));
            Assert.Equal(Say(Criteria[3]), Say(Assert.Single(table.Filter!.Columns)));
            table = Assert.Single(back.Sheets[1].DataTables);
            Assert.Equal(("Table1", At("A1:A3")), (table.Name, table.Range));
            Assert.Null(table.Filter);
            Assert.Null(SpreadsheetConverter.NotKept(book, format, 0));
        }
    }

    [Fact]
    public void Tables_excel_would_not_take_are_cells_and_counted()
    {
        var book = DataBook();
        var sheet = book.Sheets[0];
        sheet.DataTables.Add(new SheetDataTable("Numbers", At("C2:D5"), 1, 0)); // headers that are numbers
        sheet.DataTables.Add(new SheetDataTable("One", At("A1:B1"), 1, 0)); // no data
        sheet.DataTables.Add(new SheetDataTable("Same", At("A3:B5"), 1, 0)); // two headers alike
        sheet.DataTables.Add(new SheetDataTable("Off", new CellRange(0, 0, 5_000_000, 1), 1, 0));
        sheet.DataTables.Add(new SheetDataTable("A1", At("A1:B4"), 1, 0)); // a name that is a cell
        sheet.DataTables.Add(new SheetDataTable("Over", At("B4:B8"), 1, 0)); // over the one before
        var back = ReadWhole(Save(book, "xlsx"));

        Assert.Equal("Table1", Assert.Single(back.Sheets[0].DataTables).Name);
        Assert.Equal(5, book.LeftOut["tables"]);
        Assert.Contains(new("notice.sheets_left_out.tables", 5), SpreadsheetConverter.NotKept(book, "xlsx", 0)!.Parts);
    }

    private static readonly SheetValidation[] Checks =
    [
        new([At("A2:A5")], "whole", "between", "1", "10", (1, 0)) { ShowError = true, ErrorTitle = "Wrong <1>", Error = "First\nSecond & \"last\"", ErrorStyle = "warning" },
        new([At("A6:A8"), At("C6:C8")], "decimal", "notBetween", "-1.5", "C1*2", (5, 0)) { AllowBlank = true },
        new([At("B2:B5")], "list", "between", "\"red,green \"\"x\"\",blau\"", null, (1, 1)) { ShowPrompt = true, PromptTitle = "Colour", Prompt = "Pick\none" },
        new([At("B6:B8")], "list", "between", "$A$1:$A$3", null, (5, 1)) { Dropdown = false, ShowError = true },
        new([At("C2:C5")], "date", "greaterThan", "44000", null, (1, 2)),
        new([At("D2:D5")], "time", "lessThanOrEqual", "0.5", null, (1, 3)),
        new([At("E2:E5")], "textLength", "equal", "3", null, (1, 4)),
        new([At("F2:F5")], "textLength", "between", "1", "D2", (1, 5)),
        new([At("G2:G5")], "custom", "between", "AND(G2>$A$1,LEN(G2)<9)", null, (1, 6)) { ShowError = true, ErrorStyle = "information" },
        new([At("H2:H5")], "none", "between", null, null, (1, 7)) { ShowPrompt = true, Prompt = "Only a note" },
    ];

    private static string Say(SheetValidation v) => $"{string.Join(' ', v.Ranges)} {v.Type} {(SheetValidations.Compares(v.Type) ? v.Operator : "")} {v.First} {v.Second} {v.From} {v.AllowBlank} {v.Dropdown} {v.ShowPrompt} {v.PromptTitle} {v.Prompt} {v.ShowError} {v.ErrorTitle} {v.Error} {v.ErrorStyle}";

    [Theory]
    [InlineData("xlsx")]
    [InlineData("ods")]
    [InlineData("xls")]
    public void Validations_are_kept(string format)
    {
        var book = DataBook();
        foreach (var validation in Checks)
            SheetValidations.Add(book, book.Sheets[0], validation);
        var path = Save(book, format);
        var back = ReadWhole(path);

        Assert.Equal(Checks.Select(Say).Order(StringComparer.Ordinal), back.Sheets[0].Validations.Select(Say).Order(StringComparer.Ordinal));
        Assert.Null(SpreadsheetConverter.NotKept(book, format, 0));
        Assert.Empty(back.LeftOut);
        // The cells are as they were, also those that were empty.
        Assert.Equal(book.Sheets[0].Rows.Sum(r => r.Value.Count), back.Sheets[0].Rows.Sum(r => r.Value.Count));
    }

    [Theory]
    [InlineData("xlsx", 1)]
    [InlineData("ods", 1)]
    [InlineData("xls", 2)]
    public void Validations_of_whole_columns_and_ones_that_cannot_be_written(string format, int lost)
    {
        var book = DataBook();
        var sheet = book.Sheets[0];
        SheetValidations.Add(book, sheet, new([new CellRange(0, 25, SheetPagination.MaxRow, 25)], "whole", "greaterThan", "0", null, (0, 25)));
        SheetValidations.Add(book, sheet, new([new CellRange(4, 0, 4, SheetPagination.MaxColumn)], "decimal", "lessThan", "9", null, (4, 0)));
        SheetValidations.Add(book, sheet, new([At("A7")], "custom", "between", "UNKNOWN.THING(A7)", null, (6, 0)));
        SheetValidations.Add(book, sheet, new([At("A8")], "decimal", "lessThan", "'Bob''s'!$A$1", null, (7, 0))); // BIFF8 has no other sheets here
        var path = Save(book, format);

        Assert.True(new FileInfo(path).Length < 100_000);
        Assert.Equal(lost, book.LeftOut["validation"]);
        var back = ReadWhole(path).Sheets[0].Validations;
        Assert.Equal(4 - lost, back.Count);
        var column = Assert.Single(back, v => v.Type == "whole");
        Assert.Equal((0, 25, 25), (column.Ranges[0].Top, column.Ranges[0].Left, column.Ranges[^1].Right));
        Assert.Equal(format == "xls" ? 65_535 : SheetPagination.MaxRow, column.Ranges[^1].Bottom);
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("ods")]
    [InlineData("xls")]
    public void Defined_names_are_kept(string format)
    {
        var book = DataBook();
        book.Names["Rates"] = "'Bob''s'!$A$1:$A$5";
        book.Names["Straße_1.x"] = "'Data & more'!$C$2";
        book.Names["Local"] = "'Bob''s'!$A$1";
        book.Sheets[0].Names["Local"] = "'Data & more'!$A$1:$B$2";
        book.Names["Secret"] = "'Bob''s'!$A$2";
        book.HiddenNames.Add("Secret");
        book.Names["_xlfn.SINGLE"] = "#NAME?";
        book.Names["Away"] = "[1]Other!$A$1";
        var expected = new Dictionary<string, string> { ["Rates"] = "'Bob''s'!$A$1:$A$5", ["Straße_1.x"] = "'Data & more'!$C$2", ["Local"] = "'Bob''s'!$A$1" };
        if (format != "xls")
        {
            book.Names["Tax"] = "0.19";
            book.Names["Total"] = "SUM('Data & more'!$C$2:$C$11)*2";
            expected["Tax"] = "0.19";
            expected["Total"] = "SUM('Data & more'!$C$2:$C$11)*2";
        }
        var back = ReadWhole(Save(book, format));

        Assert.Equal(expected.OrderBy(n => n.Key, StringComparer.Ordinal), back.Names.OrderBy(n => n.Key, StringComparer.Ordinal));
        Assert.Equal(new("Local", "'Data & more'!$A$1:$B$2"), Assert.Single(back.Sheets[0].Names));
        Assert.Equal(1, book.LeftOut["names"]);
        Assert.Empty(back.LeftOut);
        Assert.Equal([new("notice.sheets_left_out.names", 1)], SpreadsheetConverter.NotKept(book, format, 0)!.Parts);
    }

    [Theory]
    [InlineData("Auto_Open", "'Data & more'!$A$1")]
    [InlineData("A1", "'Data & more'!$A$1")]
    [InlineData("R1C1", "'Data & more'!$A$1")]
    [InlineData("with space", "'Data & more'!$A$1")]
    [InlineData("Dde", "cmd|'/c calc'!A0")]
    [InlineData("Path", "'C:\\x\\[b.xlsx]S'!$A$1")]
    [InlineData("Macro", "RUN(\"x\")")]
    [InlineData("Web", "WEBSERVICE(\"https://example.com\")")]
    public void Names_that_run_or_reach_out_are_left_out(string name, string formula)
    {
        foreach (var format in new[] { "xlsx", "ods", "xls" })
        {
            var book = DataBook();
            book.Names[name] = formula;
            var back = ReadWhole(Save(book, format));
            Assert.Empty(back.Names);
            Assert.Equal(1, book.LeftOut["names"]);
        }
    }

    [Fact]
    public void An_xls_counts_filters_and_tables()
    {
        var book = DataBook();
        book.Sheets[0].Filter = new SheetFilter(At("A1:D11"), []);
        book.Sheets[1].DataTables.Add(new SheetDataTable("T", At("A1:A3"), 1, 0));
        Save(book, "xls");
        Assert.Equal([new("notice.sheets_left_out.filters", 0), new("notice.sheets_left_out.tables", 1)], SpreadsheetConverter.NotKept(book, "xls", 0)!.Parts);
    }

    /// <summary>Writes a workbook and changes one of its parts.</summary>
    private string Changed(Workbook book, string format, params (string Part, string Old, string New)[] changes) => Changed(Save(book, format), changes);

    private static string Changed(string path, params (string Part, string Old, string New)[] changes)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
        foreach (var (name, old, now) in changes)
        {
            var text = "";
            if (zip.GetEntry(name) is { } entry)
            {
                using (var reader = new StreamReader(entry.Open()))
                    text = reader.ReadToEnd();
                Assert.Contains(old, text, StringComparison.Ordinal);
                entry.Delete();
            }
            using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write(old.Length == 0 ? now : text.Replace(old, now, StringComparison.Ordinal));
        }
        return path;
    }

    [Fact]
    public async Task Macros_and_pivot_tables_are_named()
    {
        var xlsx = Changed(DataBook(), "xlsx",
            ("xl/worksheets/sheet1.xml", "</sheetData>", "</sheetData><sheetProtection sheet=\"1\"/>"),
            ("xl/_rels/workbook.xml.rels", "</Relationships>", "<Relationship Id=\"rIdMacros\" Type=\"http://schemas.microsoft.com/office/2006/relationships/vbaProject\" Target=\"vbaProject.bin\"/></Relationships>"),
            ("xl/vbaProject.bin", "", "x"));
        Assert.Equal([new("notice.sheets_left_out.macros", 0)], (await Convert(xlsx, "ods"))!.Parts);

        var ods = Changed(DataBook(), "ods",
            ("content.xml", "<table:table table:name=\"Bob&apos;s\"", "<table:table table:protected=\"true\" table:name=\"Bob&apos;s\""),
            ("content.xml", "</office:spreadsheet>", "<table:data-pilot-tables><table:data-pilot-table table:name=\"P\" table:target-range-address=\"$'Bob&apos;s'.$C$1:.$D$3\"/></table:data-pilot-tables></office:spreadsheet>"),
            ("Basic/Standard/script-lb.xml", "", "<x/>"), ("Basic/Standard/Module1.xml", "", "<x/>"));
        Assert.Equal([new("notice.sheets_left_out.pivots", 1), new("notice.sheets_left_out.macros", 0)],
            (await Convert(ods, "xlsx"))!.Parts);
    }

    [Fact]
    public void Xlsx_criteria_that_are_not_read_are_counted()
    {
        var book = DataBook();
        book.Sheets[0].Filter = new SheetFilter(At("A1:D11"), []);
        var path = Changed(book, "xlsx", ("xl/worksheets/sheet1.xml", "<autoFilter ref=\"A1:D11\">",
            "<autoFilter ref=\"A1:D11\"><filterColumn colId=\"0\"><colorFilter dxfId=\"0\"/></filterColumn><filterColumn colId=\"1\"><filters><dateGroupItem year=\"2026\" dateTimeGrouping=\"year\"/></filters></filterColumn>"
            + "<filterColumn colId=\"2\"><dynamicFilter type=\"aboveAverage\"/></filterColumn><filterColumn colId=\"900\"><filters><filter val=\"x\"/></filters></filterColumn><filterColumn colId=\"3\"><top10 val=\"-5\"/></filterColumn>"));
        var back = ReadWhole(path);

        Assert.Equal(At("A1:D11"), back.Sheets[0].Filter!.Range);
        Assert.DoesNotContain(back.Sheets[0].Filter!.Columns, c => c.Filters);
        Assert.Equal(5, back.LeftOut["filters"]);
        Assert.Empty(XlsxReader.Read(path).LeftOut);
    }

    [Theory]
    [InlineData("of:cell-content-is-whole-number() and cell-content()>=5", "whole", "greaterThanOrEqual", "5", null)]
    [InlineData("of:cell-content-text-length-is-not-between([.A1];7)", "textLength", "notBetween", "A1", "7")]
    [InlineData("of:cell-content-text-length()<4", "textLength", "lessThan", "4", null)]
    [InlineData("oooc:cell-content-is-in-list([$'Bob''s'.$A$1:.$A$5])", "list", "between", "'Bob''s'!$A$1:$A$5", null)]
    [InlineData("of:cell-content-is-in-list(\"a;b\";\"c\"\"d\")", "list", "between", "\"a;b,c\"\"d\"", null)]
    [InlineData("of:is-true-formula(ISNUMBER([.B2]))", "custom", "between", "ISNUMBER(B2)", null)]
    [InlineData("of:cell-content-is-in-list(\"a,b\")", null, "", null, null)]
    [InlineData("of:cell-content-is-date()", null, "", null, null)]
    [InlineData("of:something-else(1)", null, "", null, null)]
    [InlineData("of:cell-content-is-date() and cell-content-is-between(1", null, "", null, null)]
    public void Conditions_of_opendocument(string condition, string? type, string sign, string? first, string? second)
    {
        var parsed = SheetValidations.Parse(condition);
        if (type is null)
            Assert.Null(parsed);
        else
            Assert.Equal((type, sign, first, second), parsed);
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("ods")]
    [InlineData("xls")]
    public void Texts_of_validations_that_are_too_long_or_strange_do_not_break_the_file(string format)
    {
        var book = DataBook();
        var sheet = book.Sheets[0];
        var letters = string.Concat(Enumerable.Repeat("\ud83d\ude00", 400));
        SheetValidations.Add(book, sheet, new([At("A2")], "whole", "equal", "1", null, (1, 0)) { ShowError = true, ShowPrompt = true, ErrorTitle = letters, Error = "a\u0001\0b" + letters, PromptTitle = "_x0041_", Prompt = letters });
        SheetValidations.Add(book, sheet, new([At("A3")], "list", "between", "\"" + new string('x', 300) + "\"", null, (2, 0)));
        SheetValidations.Add(book, sheet, new([At("A4")], "nothing", "equal", "1", null, (3, 0)));
        SheetValidations.Add(book, sheet, new([At("A5")], "whole", "equal", null, null, (4, 0)));
        var back = ReadWhole(Save(book, format)).Sheets[0].Validations;

        var one = Assert.Single(back);
        Assert.Equal(letters[..32], one.ErrorTitle);
        Assert.Equal(letters[..254], one.Prompt);
        Assert.Equal(3, book.LeftOut["validation"]);
    }

    [Fact]
    public void Xls_filters_and_validations_are_read_and_damaged_ones_counted()
    {
        static byte[] U16(int value) => [(byte)value, (byte)(value >> 8)];
        static byte[] Operand(byte kind, byte sign, params byte[] value) => [kind, sign, .. value, .. new byte[8 - value.Length]];
        var file = new BiffBuilder(8);
        var sheet = file.Sheet("S").Number(1, 0, 1);
        sheet.Record(0x009D, U16(3));
        sheet.Record(0x009E, [.. U16(0), .. U16(0), .. Operand(0x04, 4, BitConverter.GetBytes(2.5)), .. Operand(0x02, 5, BitConverter.GetBytes(7 << 2 | 2)),]);
        sheet.Record(0x009E, [.. U16(1), .. U16(1), .. Operand(0x06, 2, 0, 0, 0, 0, 2), .. Operand(0, 0), 0, (byte)'a', (byte)'*']);
        sheet.Record(0x009E, [.. U16(2), .. U16(0x10 | 0x20 | 5 << 7), .. new byte[20]]);
        sheet.Record(0x009E, [1, 0, 0]);
        sheet.Record(0x009E, [.. U16(2), .. U16(0), .. Operand(0x06, 2, 0, 0, 0, 0, 200), .. Operand(0, 0), 0, 1]);
        byte[] none = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        byte[] one = [3, 0, 0, 0, 0x1E, 5, 0, 0, 0, 0, 0];
        sheet.Record(0x01BE, [.. BitConverter.GetBytes(0x00480101u), .. none, .. one, .. U16(1), .. U16(1), .. U16(4), .. U16(0), .. U16(2)]);
        sheet.Record(0x01BE, [.. BitConverter.GetBytes(0x00480101u), .. none, .. one, .. U16(60_000), .. U16(1), .. U16(4), .. U16(0), .. U16(2)]); // fewer ranges than it says
        sheet.Record(0x01BE, [.. BitConverter.GetBytes(0x00480101u), 0xFF, 0xFF, 1, 0]);
        sheet.Record(0x01BE, [1, 2]);
        var path = file.Save(Path.Combine(fx.NewFolder(), "book.xls"));

        var book = ReadWhole(path);

        Assert.Null(book.Sheets[0].Filter); // no range is named for it
        Assert.Equal(2, book.Sheets[0].Validations.Count);
        Assert.Equal(("whole", "greaterThan", "5", true, true), book.Sheets[0].Validations.Select(v => (v.Type, v.Operator, v.First!, v.AllowBlank, v.ShowError)).First());
        Assert.Equal(At("A2:C5"), Assert.Single(book.Sheets[0].Validations[0].Ranges));
        Assert.Equal((2, 2), (book.LeftOut["validation"], book.LeftOut["filters"]));
        Assert.Empty(XlsReader.Read(path, Cancel).Sheets[0].Validations);
    }

    [Theory]
    [InlineData("", "0 [] False [greaterThan 2.5|notEqual 7] True  False")]
    [InlineData("or", "0 [] False [greaterThan 2.5|notEqual 7] False  False")]
    [InlineData("cut", null)]
    public void Xls_filter_records(string kind, string? expected)
    {
        byte[] data = [0, 0, (byte)(kind == "or" ? 1 : 0), 0, 4, 4, .. BitConverter.GetBytes(2.5), 2, 5, .. BitConverter.GetBytes(7 << 2 | 2), 0, 0, 0, 0];
        var column = XlsSheetData.Column(kind == "cut" ? data.AsSpan(0, 20) : data);
        Assert.Equal(expected, column is null ? null : Say(column));
    }

    [Fact]
    public void Xlsb_protection_filters_and_damaged_validations()
    {
        var file = new XlsbBuilder();
        var sheet = file.Sheet("S");
        sheet.Text(0, 0, "h");
        static byte[] Range(uint top, uint bottom, uint left, uint right) => [.. XlsbBuilder.U32(top), .. XlsbBuilder.U32(bottom), .. XlsbBuilder.U32(left), .. XlsbBuilder.U32(right)];
        sheet.ExtraRecords.Add(XlsbRecords.Encode(161, Range(0, 9, 0, 2)));
        sheet.ExtraRecords.Add(XlsbRecords.Encode(163, [.. XlsbBuilder.U32(1), .. XlsbBuilder.U16(0)]));
        sheet.ExtraRecords.Add(XlsbRecords.Encode(165, [.. XlsbBuilder.U32(0), .. XlsbBuilder.U32(0)]));
        sheet.ExtraRecords.Add(XlsbRecords.Encode(167, XlsbBuilder.WideString("t1")));
        sheet.ExtraRecords.Add(XlsbRecords.Encode(166, []));
        sheet.ExtraRecords.Add(XlsbRecords.Encode(164, []));
        sheet.ExtraRecords.Add(XlsbRecords.Encode(162, []));
        sheet.ExtraRecords.Add(XlsbRecords.Encode(535, [0, 0, 1, .. new byte[63]]));
        var path = file.SaveXlsb(Path.Combine(fx.NewFolder(), "book.xlsb"));

        var book = ReadWhole(path);

        Assert.Equal(At("A1:C10"), book.Sheets[0].Filter!.Range);
        Assert.Equal("1 [t1] False [] False  False", Say(Assert.Single(book.Sheets[0].Filter!.Columns)));
        Assert.Equal(SheetAllowed.None, book.Sheets[0].Protection!.Allowed);

        foreach (var damaged in (byte[][])[[1, 2, 3], [.. BitConverter.GetBytes(0x00080101u), 0xFF, 0xFF, 0xFF, 0x7F, .. Range(0, 1, 0, 1)]])
        {
            file = new XlsbBuilder();
            file.Sheet("S").ExtraRecords.Add(XlsbRecords.Encode(64, damaged));
            path = file.SaveXlsb(Path.Combine(fx.NewFolder(), "book.xlsb"));
            Assert.Throws<InvalidDataException>(() => ReadWhole(path));
            Assert.Single(XlsbReader.Read(path).Sheets); // not read for a PDF
        }
    }

    [Fact]
    public void Many_ranges_of_validations_and_tables_take_no_time()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var book = DataBook();
        var sheet = book.Sheets[0];
        for (var i = 0; i < 70_000; i++)
            SheetValidations.Add(book, sheet, new([new CellRange(i * 2, i % 90, i * 2, i % 90 + 3)], "whole", "equal", "1", null, (i * 2, i % 90)));
        for (var i = 0; i < 20_000; i++)
            sheet.DataTables.Add(new SheetDataTable("T", new CellRange(i * 3, 200, i * 3 + 1, 200), 1, 0));
        Assert.Equal(SheetValidations.Max, sheet.Validations.Count);
        Save(book, "ods");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(40), watch.Elapsed.ToString());
    }
}
