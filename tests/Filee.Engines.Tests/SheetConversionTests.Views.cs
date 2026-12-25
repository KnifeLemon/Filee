// Spreadsheet → spreadsheet: the windows of sheets (panes, zoom, what shows, the selection, the open sheet, the tabs'
// colours) and the outline of their rows and columns.

using Filee.Engines.Office;
using Filee.Engines.Office.Sheets;
using XlsbRecords = Filee.Engines.Tests.RecordWriter;

namespace Filee.Engines.Tests;

public partial class SheetConversionTests
{
    private static Workbook ViewBook()
    {
        var book = new Workbook();
        foreach (var name in new[] { "One", "Two & more", "Three" })
        {
            var sheet = new Worksheet(name) { PageSetup = new SheetPageSetup() };
            for (var row = 0; row < 40; row++)
                sheet.Set(row, row % 12, new SheetCell($"{name} {row}", CellStyle.Default));
            book.Sheets.Add(sheet);
        }
        return book;
    }

    private static string Say(Worksheet sheet)
    {
        var view = SheetView.Within(sheet, 1_048_576, 16_384, out var frozenRows);
        return $"{view.Zoom} {view.GridLines} {view.Headings} {view.Zeros} {view.TopLeft} frozen {frozenRows} {view.FrozenColumns} split {view.Split} {view.PaneTopLeft} {view.ActivePane} "
            + $"at {view.ActiveCell} {string.Join(' ', view.Selection.Select(SheetLinks.Cells))} {sheet.TabColor} {sheet.RightToLeft}";
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("xls")]
    [InlineData("ods")]
    public void Windows_tabs_and_the_open_sheet_are_kept(string format)
    {
        var book = ViewBook();
        book.ActiveSheet = book.Sheets[2];
        var (one, two, three) = (book.Sheets[0], book.Sheets[1], book.Sheets[2]);
        (one.FrozenRows, one.TabColor) = (2, "#1F4E79");
        one.View = new SheetView { Zoom = 85, GridLines = false, FrozenColumns = 3, PaneTopLeft = (20, 5), ActiveCell = (21, 6) };
        two.RightToLeft = true;
        two.View = new SheetView { FrozenColumns = 1, TopLeft = (0, 2), ActivePane = SheetPane.TopLeft, ActiveCell = (3, 2), Zoom = 400 };
        (three.FrozenRows, three.TabColor) = (1, "#FF0000");
        three.View = new SheetView { TopLeft = (4, 0), ActiveCell = (7, 1), Zoom = 33 };

        var back = ReadWhole(Save(book, format));

        Assert.Equal(book.Sheets.Select(Say), back.Sheets.Select(Say));
        Assert.Same(back.Sheets[2], back.ActiveSheet);
        Assert.Empty(back.LeftOut);
        Assert.Null(SpreadsheetConverter.NotKept(book, format, 0));
    }

    [Theory]
    [InlineData("xlsx", 0)]
    [InlineData("xls", 0)]
    [InlineData("ods", 4)]
    public void Split_panes_selections_and_hidden_headings(string format, int lost)
    {
        var book = ViewBook();
        book.Sheets[0].View = new SheetView { Split = (120, 75.5), PaneTopLeft = (9, 4), ActivePane = SheetPane.TopRight, ActiveCell = (4, 3), Selection = [At("A1:B2"), At("C3:D6"), At("H9")], Headings = false };
        book.Sheets[1].View = new SheetView { Split = (0, 60), Zeros = false };

        var back = ReadWhole(Save(book, format));

        Assert.Equal(lost, book.LeftOut.GetValueOrDefault("view")); // LibreOffice splits in pixels, and hides headings and zeros in a whole workbook
        Assert.Equal(lost == 0 ? null : "notice.sheets_left_out.view", SpreadsheetConverter.NotKept(book, format, 0)?.Parts.Single().Key);
        if (lost == 0)
            Assert.Equal(book.Sheets.Select(Say), back.Sheets.Select(Say));
        else
            Assert.Equal((4, 3), back.Sheets[0].View.ActiveCell);
    }

    [Fact]
    public void Headings_and_zeros_hidden_in_every_sheet_stay_hidden_in_ods()
    {
        var book = ViewBook();
        foreach (var sheet in book.Sheets)
            sheet.View = new SheetView { Headings = false, Zeros = false };
        var back = ReadWhole(Save(book, "ods"));
        Assert.Empty(book.LeftOut);
        Assert.All(back.Sheets, s => Assert.Equal((false, false), (s.View.Headings, s.View.Zeros)));
    }

    private static string Say(SheetOutline outline, HashSet<int> hidden) =>
        string.Join(' ', outline.Groups(hidden, 1_048_576).Select(g => $"{g.Level}:{g.First}-{g.Last}{(g.Collapsed ? "+" : "")}"));

    [Theory]
    [InlineData("xlsx", false)]
    [InlineData("xls", false)]
    [InlineData("ods", false)]
    [InlineData("xlsx", true)]
    [InlineData("xls", true)]
    public void Outlines_are_kept(string format, bool before)
    {
        var book = ViewBook();
        var sheet = book.Sheets[0];
        // Rows 3 to 12 in a group with two in it, the second folded away; the group at the end is past the last cell. Titles reach into a group.
        for (var row = 2; row <= 11; row++)
            sheet.RowOutline.Set(row, row is 3 or 4 or 8 or 9 ? 2 : 1, false);
        for (var row = 50; row <= 52; row++)
            sheet.RowOutline.Set(row, 7, false);
        for (var column = 1; column <= 6; column++)
            sheet.ColumnOutline.Set(column, 1, false);
        sheet.HiddenRows.UnionWith([8, 9]);
        sheet.HiddenColumns.UnionWith(Enumerable.Range(1, 6));
        (sheet.RowOutline.SummaryBefore, sheet.ColumnOutline.SummaryBefore) = (before, before);
        sheet.RowOutline.Collapsed.Add(before ? 7 : 10);
        sheet.ColumnOutline.Collapsed.Add(before ? 0 : 7);
        sheet.TitleRows = (0, 3);
        sheet.RowBreaks.Add(9);

        var path = Save(book, format);
        var back = ReadWhole(path).Sheets[0];

        var deep = string.Join(' ', Enumerable.Range(1, 7).Select(level => $"{level}:50-52"));
        Assert.Equal("1:2-11 2:3-4 2:8-9+ " + deep, Say(back.RowOutline, back.HiddenRows));
        Assert.Equal("1:1-6+", Say(back.ColumnOutline, back.HiddenColumns));
        Assert.Equal((0, 3), back.TitleRows);
        Assert.Equal([9], back.RowBreaks);
        Assert.Equal([8, 9], back.HiddenRows.Order());
        Assert.Equal(before, back.RowOutline.SummaryBefore);
        Assert.Equal(book.Sheets[0].Get(39, 3)!.Text, back.Get(39, 3)!.Text);
        Assert.Null(SpreadsheetConverter.NotKept(book, format, 0));
        // Only for another spreadsheet.
        Assert.Empty(Read(path).Sheets[0].RowOutline.Levels);
    }

    [Fact]
    public void Groups_next_to_each_other_or_too_deep_are_counted()
    {
        static string Row(int row) => $"<table:table-row><table:table-cell office:value-type=\"string\"><text:p>r{row}</text:p></table:table-cell></table:table-row>";
        string Nest(int depth) => depth == 0 ? Row(9) : $"<table:table-row-group>{Nest(depth - 1)}</table:table-row-group>";
        Workbook Of(string rows)
        {
            var book = new Workbook { Sheets = { new Worksheet("S") } };
            return ReadWhole(Changed(book, "ods", ("content.xml", "</table:table>", rows + "</table:table>")));
        }

        var apart = Of($"<table:table-row-group table:display=\"false\">{Row(1)}{Row(2)}</table:table-row-group>{Row(3)}<table:table-row-group>{Row(4)}</table:table-row-group>");
        Assert.Empty(apart.LeftOut);
        Assert.Equal("1:1-2+ 1:4-4", Say(apart.Sheets[0].RowOutline, apart.Sheets[0].HiddenRows));
        var touching = Of($"<table:table-row-group>{Row(1)}</table:table-row-group><table:table-row-group>{Row(2)}</table:table-row-group>");
        Assert.Equal(1, touching.LeftOut["view"]);
        Assert.Equal("1:1-2", Say(touching.Sheets[0].RowOutline, touching.Sheets[0].HiddenRows));
        Assert.Equal(1, Of(Nest(40)).LeftOut["view"]);
        // Groups of all the rows there are, over and over.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var huge = Of(string.Concat(Enumerable.Repeat("<table:table-row-group><table:table-row table:number-rows-repeated=\"1048576\"/></table:table-row-group>", 500)));
        Assert.True(huge.Sheets[0].RowOutline.Levels.Count <= SheetOutline.MaxEntries && watch.Elapsed.TotalSeconds < 30);
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("xls")]
    [InlineData("ods")]
    public void Windows_with_numbers_no_window_has_do_not_break_the_file(string format)
    {
        var book = ViewBook();
        (book.Sheets[0].FrozenRows, book.Sheets[0].TabColor) = (5_000_000, "red\"/>");
        book.Sheets[0].View = new SheetView { Zoom = -7, FrozenColumns = 99_999, TopLeft = (-1, 70_000), PaneTopLeft = (-5, 2), ActiveCell = (-1, -1), Selection = [new CellRange(5, 5, 2, 2), new CellRange(-1, -1, 0, 0)] };
        book.Sheets[1].View = new SheetView { Zoom = int.MaxValue, Split = (double.NaN, double.PositiveInfinity), Selection = [.. Enumerable.Range(0, 5000).Select(i => new CellRange(i, 0, i, 0))] };
        book.Sheets[2].View = new SheetView { Split = (1e300, -4), ActivePane = SheetPane.BottomRight };
        book.Sheets[2].RowOutline.Set(-3, 2, true);
        book.Sheets[2].RowOutline.Set(int.MaxValue, 99, true);
        book.Sheets[2].RowOutline.Set(100_000, 1, true); // more rows and columns than an XLS has
        book.Sheets[2].ColumnOutline.Set(16_383, 3, true);
        book.ActiveSheet = new Worksheet("elsewhere");

        var back = ReadWhole(Save(book, format));

        Assert.Equal(3, back.Sheets.Count);
        Assert.Equal((0, 0, 100, 100), (back.Sheets[0].FrozenRows, back.Sheets[0].View.FrozenColumns, back.Sheets[0].View.Zoom, back.Sheets[1].View.Zoom));
        Assert.Equal(book.Sheets[0].Get(39, 3)!.Text, back.Sheets[0].Get(39, 3)!.Text);
    }

    [Fact]
    public void Broken_windows_are_read_as_usual_ones()
    {
        var xlsx = ReadWhole(Changed(ViewBook(), "xlsx",
            ("xl/workbook.xml", "activeTab=\"0\"", "activeTab=\"99\""),
            ("xl/worksheets/sheet1.xml", "<sheetView tabSelected=\"1\" workbookViewId=\"0\"></sheetView>",
                "<sheetView topLeftCell=\"ZZZZ99999999\" zoomScale=\"1e99\" workbookViewId=\"0\"><pane xSplit=\"1e99\" ySplit=\"-4\" topLeftCell=\"?\" activePane=\"middle\" state=\"frozen\"/><selection activeCell=\"XFE1\" sqref=\"" + string.Join(' ', Enumerable.Repeat("A1", 9000)) + "\"/></sheetView>"),
            ("xl/worksheets/sheet1.xml", "<row r=\"2\">", "<row r=\"2\" outlineLevel=\"-6\" collapsed=\"1\">"),
            ("xl/worksheets/sheet1.xml", "<row r=\"3\">", "<row r=\"3\" outlineLevel=\"250\">"),
            ("xl/worksheets/sheet1.xml", "<sheetFormatPr ", "<sheetFormatPr zeroHeight=\"1\" ")));
        Assert.Equal("100 True True True (0, 0) frozen 0 0 split (0, 0) (0, 0) TopLeft at (0, 0) A1  False", Say(xlsx.Sheets[0]));
        Assert.Null(xlsx.ActiveSheet);
        Assert.Equal([7], xlsx.Sheets[0].RowOutline.Levels.Values);
        Assert.Equal(1, xlsx.LeftOut["view"]);

        var xls = new BiffBuilder(8);
        xls.Globals.Add((0x003D, [.. new byte[10], 0xFF, 0xFF, 0, 0, 0, 0, 0, 0]));
        var sheet = xls.Sheet("S").Number(0, 0, 1);
        sheet.Record(0x023E, [0xFF, 0xFF]).Record(0x00A0, [1, 0, 0, 0]).Record(0x0041, [0xFF, 0xFF, 0xFF, 0xFF, 1]).Record(0x001D, [3, 0, 0]);
        sheet.Record(0x001D, [3, 9, 0, 9, 0, 0, 0, 0xFF, 0xFF, 1, 0, 0, 0, 5, 1]).Record(0x0862, new byte[20]);
        var read = ReadWhole(xls.Save(Path.Combine(fx.NewFolder(), "book.xls")));
        Assert.Equal((100, (9, 9), null), (read.Sheets[0].View.Zoom, read.Sheets[0].View.ActiveCell, read.Sheets[0].TabColor));
        Assert.Null(read.ActiveSheet);
    }

    [Fact]
    public void Xlsb_windows_and_outlines_are_read()
    {
        static byte[] U32(params int[] values) => [.. values.SelectMany(v => XlsbBuilder.U32((uint)v))];
        var file = new XlsbBuilder();
        file.Sheet("First").Text(0, 0, "a");
        var sheet = file.Sheet("S");
        sheet.Text(0, 0, "h");
        sheet.Window =
        [
            XlsbRecords.Encode(147, [0x80, 0x04, 0, .. XlsbColor.Rgb(0x1F4E79).Bytes(), .. U32(-1, -1, 0)]), // summaries above and to the right
            XlsbRecords.Encode(133, []),
            XlsbRecords.Encode(137, [.. XlsbBuilder.U16(0x0398 & ~0x10), .. U32(0, 2, 1), 64, 0, 0, 0, .. XlsbBuilder.U16(130), .. XlsbBuilder.U16(130), 0, 0, 0, 0, .. U32(0)]), // no gridlines, no zeros
            XlsbRecords.Encode(151, [.. XlsbBuilder.F64(2), .. XlsbBuilder.F64(3), .. U32(8, 4, 1), 0x03]),
            XlsbRecords.Encode(152, U32(3, 0, 0, 0, 1, 0, 0, 0, 0)),
            XlsbRecords.Encode(152, U32(1, 3, 5, 0, 2, 3, 4, 5, 5, 9, 9, 0, 0)),
            XlsbRecords.Encode(138, []),
            XlsbRecords.Encode(134, []),
        ];
        sheet.ExtraRecords.Add(XlsbRecords.Encode(0, [.. U32(4, 0), 44, 1, 0, 0x0A, 0, .. U32(0)])); // level 2, and folded away below
        sheet.ExtraRecords.Add(XlsbRecords.Encode(0, [.. U32(5, 0), 44, 1, 0, 0x13, 0, .. U32(0)])); // level 3, hidden
        sheet.ExtraRecords.Add(XlsbRecords.Encode(60, [.. U32(2, 3, 2560, 0), .. XlsbBuilder.U16(0x0102)]));

        var book = ReadWhole(file.SaveXlsb(Path.Combine(fx.NewFolder(), "book.xlsb")));

        Assert.Equal("130 False True False (2, 1) frozen 3 2 split (0, 0) (8, 4) TopRight at (3, 5) F4:F5 A10 #1F4E79 False", Say(book.Sheets[1]));
        Assert.Equal((true, false), (book.Sheets[1].RowOutline.SummaryBefore, book.Sheets[1].ColumnOutline.SummaryBefore));
        Assert.Equal("1:4-5 2:4-5 3:5-5+", Say(book.Sheets[1].RowOutline, book.Sheets[1].HiddenRows));
        Assert.Equal("1:2-3", Say(book.Sheets[1].ColumnOutline, []));
    }
}
