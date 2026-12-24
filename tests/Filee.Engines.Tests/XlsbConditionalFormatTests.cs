// Conditional formats of Excel binary workbooks (XlsbReader: BrtBeginConditionalFormatting, BrtBeginCFRule, the
// differential formats of styles.bin, colour scales), checked against the same workbook as XLSX (XlsbBuilder writes
// both): the rules read, the cells they colour, and the printed pages.

using Filee.Engines.Documents;
using Filee.Engines.Office.Sheets;
using static Filee.Engines.Tests.XlsbBuilder;

namespace Filee.Engines.Tests;

public sealed class XlsbConditionalFormatTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private (string Xlsb, string Xlsx) Save(XlsbBuilder book)
    {
        var folder = fx.NewFolder();
        return (book.SaveXlsb(Path.Combine(folder, "book.xlsb")), book.SaveXlsx(Path.Combine(folder, "book.xlsx")));
    }

    /// <summary>Six rows of numbers and text with rules of each kind the printer evaluates.</summary>
    private static XlsbBuilder Book()
    {
        var book = new XlsbBuilder();
        book.Dxfs.Add((XlsbColor.Rgb(0xFFC7CE), XlsbColor.Rgb(0x9C0006), true));
        book.Dxfs.Add((XlsbColor.Theme(5, 0.59999389629810485), null, false));
        var sheet = book.Sheet("Data");
        for (var r = 0; r < 6; r++)
            sheet.Number(r, 0, r * 10).Number(r, 1, r).Text(r, 2, r % 2 == 0 ? "apple pie" : "pear").Number(r, 3, r * r);
        sheet.Rules.Add(new XlsbRule((0, 0, 5, 0), 1, 0, 0, 5, "cellIs") { Formulas = ["25"] }); // greater than 25
        sheet.Rules.Add(new XlsbRule((0, 0, 5, 0), 1, 0, 1, 1, "cellIs") { Formulas = ["5", "15"] }); // between 5 and 15
        sheet.Rules.Add(new XlsbRule((0, 2, 5, 2), 2, 8, 1, 0, "containsText") { Text = "apple" });
        sheet.Rules.Add(new XlsbRule((0, 2, 5, 2), 1, 0, 0, 3, "cellIs") { Formulas = ["\"pear\""] }); // equal to "pear"
        sheet.Rules.Add(new XlsbRule((0, 1, 5, 1), 5, 5, 0, 2, "top10") { Bottom = true });
        sheet.Rules.Add(new XlsbRule((0, 1, 5, 1), 2, 25, 1, 0, "aboveAverage"));
        sheet.Rules.Add(new XlsbRule((0, 3, 5, 3), 3, 2, 0, 0, "colorScale") { Scale = (XlsbColor.Rgb(0xF8696B), XlsbColor.Rgb(0x63BE7B)) });
        return book;
    }

    private static string Describe(ConditionalFormat rule) =>
        $"{string.Join(' ', rule.Ranges)} {rule.Type} {rule.Priority} {rule.Operator} [{string.Join('|', rule.Formulas)}] {rule.Text} {rule.Rank} " +
        $"{rule.Percent} {rule.Bottom} {rule.AboveAverage} {rule.EqualAverage} {rule.StdDev} {rule.StopIfTrue} {rule.Style} " +
        string.Join(' ', rule.Scale.Select(p => $"{p.Type}:{p.Value}:{p.Color}"));

    [Fact]
    public void Conditional_formats_read_as_their_xlsx_twin()
    {
        var (xlsb, xlsx) = Save(Book());
        var binary = XlsbReader.Read(xlsb).Sheets[0];
        var twin = XlsxReader.Read(xlsx).Sheets[0];
        Assert.Equal(7, binary.ConditionalFormats.Count);
        Assert.Equal(twin.ConditionalFormats.Select(Describe), binary.ConditionalFormats.Select(Describe));

        var area = new CellRange(0, 0, 5, 3);
        var cells = ConditionalFormatting.Apply(binary, area);
        Assert.Equal(ConditionalFormatting.Apply(twin, area).OrderBy(c => c.Key).Select(c => $"{c.Key} {c.Value}"),
            cells.OrderBy(c => c.Key).Select(c => $"{c.Key} {c.Value}"));
        // 30, 40, 50 are over 25 (light red, dark red bold text); 10 is between 5 and 15.
        Assert.Equal("#FFC7CE", cells[(3, 0)].Fill);
        Assert.Equal("#9C0006", cells[(3, 0)].Color);
        Assert.True(cells[(3, 0)].Bold);
        Assert.NotNull(cells[(1, 0)].Fill);
        Assert.False(cells.ContainsKey((0, 0)));
        // "apple pie" contains apple; "pear" equals "pear"; the colour scale colours every number.
        Assert.Equal(cells[(1, 0)].Fill, cells[(0, 2)].Fill);
        Assert.Equal("#FFC7CE", cells[(1, 2)].Fill);
        Assert.Equal("#F8696B", cells[(0, 3)].Fill);
        Assert.Equal("#63BE7B", cells[(5, 3)].Fill);
    }

    [Fact]
    public void Conditional_formats_print_as_their_xlsx_twin()
    {
        var (xlsb, xlsx) = Save(Book());
        var source = new SheetPrintSource("book", "C:\\");
        var now = new DateTime(2026, 11, 21);
        using var a = SheetPrinter.Print(XlsbReader.Read(xlsb), source, DocumentLimits.Default, now, null, TestContext.Current.CancellationToken);
        using var b = SheetPrinter.Print(XlsxReader.Read(xlsx), source, DocumentLimits.Default, now, null, TestContext.Current.CancellationToken);
        using var first = a.Pages[0].Render(72);
        using var twin = b.Pages[0].Render(72);
        Assert.Equal(twin.Bytes, first.Bytes);
    }

    [Fact]
    public void Formulas_read_as_their_xlsx_twin()
    {
        var book = new XlsbBuilder();
        book.Dxfs.Add((XlsbColor.Rgb(0xFFC7CE), XlsbColor.Rgb(0x9C0006), true));
        var sheet = book.Sheet("Data");
        for (var r = 0; r < 6; r++)
            sheet.Number(r, 0, r).Number(r, 1, 5 - r);
        book.Sheet("My list", 1).Number(0, 0, 2);
        // $A1>=4 and "worth more than twice the cell beside it", with references as offsets from the range's first cell.
        sheet.Rules.Add(new XlsbRule((0, 0, 5, 1), 2, 1, 0, 0, "expression") { Formulas = ["$A1>=4"], Tokens = [[0x4C, .. U32(0), .. U16(0x8000), 0x1E, 4, 0, 0x0C]] });
        sheet.Rules.Add(new XlsbRule((0, 1, 5, 1), 1, 0, 0, 5, "cellIs") { Formulas = ["A1*2"], Tokens = [[0x4C, .. U32(0), .. U16(0xFFFF), 0x1E, 2, 0, 0x05]] });
        // On a hidden sheet, by name and by reference.
        byte[] list = [0x25 + 0x16, .. U16(0), .. U32(0), .. U32(1_048_575), .. U16(0), .. U16(0)];
        sheet.Rules.Add(new XlsbRule((0, 0, 5, 0), 2, 1, 0, 0, "expression")
        {
            Formulas = ["COUNTIF('My list'!$A:$A,$A1)>0"],
            Tokens = [[.. list, 0x4C, .. U32(0), .. U16(0x8000), 0x41, .. U16(346), 0x1E, 0, 0, 0x0D]],
        });
        var (_, xlsx) = Save(book);
        book.ExtraWorkbookRecords.Add(RecordWriter.Encode(357, [])); // BrtSupSelf
        book.ExtraWorkbookRecords.Add(RecordWriter.Encode(362, [.. U32(1), .. U32(0), .. U32(1), .. U32(1)])); // BrtExternSheet
        byte[] first = [0x3A, .. U16(0), .. U32(0), .. U16(0)];
        book.ExtraWorkbookRecords.Add(RecordWriter.Encode(39, [.. U32(0), 0, .. U32(0xFFFFFFFF), .. WideString("Limit"), .. U32((uint)first.Length), .. first, .. U32(0), .. NullString()]));
        sheet.Rules.Add(new XlsbRule((0, 1, 5, 1), 1, 0, 0, 3, "cellIs") { Formulas = ["Limit"], Tokens = [[0x23, .. U32(1)]] });
        var binary = XlsbReader.Read(book.SaveXlsb(Path.Combine(fx.NewFolder(), "formulas.xlsb")));
        var twin = XlsxReader.Read(xlsx);

        Assert.Equal("Data", Assert.Single(binary.Sheets).Name);
        Assert.Equal("My list", Assert.Single(binary.FormulaSheets).Name);
        Assert.Equal("'My list'!$A$1", binary.Names["Limit"]);
        Assert.Equal(twin.Sheets[0].ConditionalFormats.Select(Describe), binary.Sheets[0].ConditionalFormats.Take(3).Select(Describe));
        static string Cells(Workbook book)
        {
            var look = new ConditionalFormatting(book.Sheets[0], book, DateTime.Now).Evaluate(new CellRange(0, 0, 5, 1));
            Assert.Equal(0, look.LeftOut);
            return string.Join(" ", look.Styles.Keys.Order().Select(k => $"{Column(k.Column)}{k.Row + 1}"));
        }
        Assert.Equal("B1 B2 A3 A5 B5 A6 B6", Cells(twin)); // 5 > 0, 4 > 2; the list's 2; 4 and 5
        Assert.Equal("B1 B2 A3 B4 A5 B5 A6 B6", Cells(binary)); // and B4 equals the name's 2
    }

    /// <summary>A sheet with a data bar (its two halves) and an icon set, as records.</summary>
    internal static XlsbBuilder BarsAndIcons()
    {
        var book = new XlsbBuilder();
        var sheet = book.Sheet("Data");
        for (var r = 0; r < 4; r++)
            sheet.Number(r, 0, r * 2 - 2);
        void Add(int type, params byte[] data) => sheet.ExtraRecords.Add(RecordWriter.Encode(type, data));
        void Rule(uint type, uint template, int priority) => Add(463, [.. U32(type), .. U32(template), .. U32(0xFFFFFFFF), .. U32((uint)priority), .. U32(0), .. U32(0), .. U32(0),
            .. U16(0), .. U32(0), .. U32(0), .. U32(0), .. NullString()]);
        void Limit(uint kind, double value, bool orEqual = true) => Add(471, [.. U32(kind), .. F64(value), .. U32(1), .. U32(orEqual ? 1u : 0), .. U32(0)]);
        var id = new Guid("A1B2C3D4-0000-4000-8000-000000000001").ToByteArray();

        // A 2007 data bar, and an icon set in reverse without values.
        Add(461, [.. U32(2), .. U32(0), .. U32(1), .. U32(0), .. U32(3), .. U32(0), .. U32(0)]);
        Rule(4, 3, 1);
        Add(467, 10, 90, 1);
        Limit(2, 0);
        Limit(3, 0);
        Add(564, XlsbColor.Rgb(0x638EC6).Bytes());
        Add(468);
        Add(1146, [.. U32(0), .. id]);
        Add(464);
        Rule(6, 4, 2);
        Add(465, [.. U32(3), .. U16(0x06)]);
        Limit(1, 0);
        Limit(1, 0);
        Limit(1, 2, orEqual: false);
        Add(466);
        Add(464);
        Add(462);
        // What the data bar has since 2010: solid, with a border, red below zero, a green axis, ends found by themselves.
        Add(1046, [.. U32(2), .. U32(1), .. U32(0), .. U32(1), .. U32(0), .. U32(3), .. U32(0), .. U32(0)]);
        Add(1048, [.. U32(0), .. U32(4), .. U32(3), .. U32(0xFFFFFFFF), .. U32(0xFFFFFFFF), .. U32(0), .. U32(0), .. U32(0), .. U16(0), .. U32(0), .. U32(0), .. U32(0),
            .. U32(0), .. id, .. U32(1), .. NullString()]);
        Add(1051, [.. U32(0), 0, 100, 1, 0, 0, .. U16(0x05)]);
        foreach (var kind in new uint[] { 8, 9 })
            Add(1050, [.. U32(0), .. U32(kind), .. F64(0), .. U32(1), .. U32(1), .. U32(0)]);
        foreach (var color in new[] { 0x0000FF, 0xFF0000, 0x00FF00 })
            Add(1055, [.. U32(0), .. XlsbColor.Rgb(color).Bytes()]);
        Add(1049);
        Add(1047);
        return book;
    }

    [Fact]
    public void Data_bars_and_icon_sets_are_read()
    {
        var read = XlsbReader.Read(BarsAndIcons().SaveXlsb(Path.Combine(fx.NewFolder(), "bars.xlsb"))).Sheets[0];

        Assert.Equal(["dataBar", "iconSet"], read.ConditionalFormats.Select(r => r.Type));
        Assert.Equal(new DataBar(new Threshold("autoMin", 0), new Threshold("autoMax", 0), "#638EC6")
        {
            MinLength = 0,
            MaxLength = 100,
            Gradient = false,
            Border = "#0000FF",
            Negative = "#FF0000",
            Axis = DataBarAxis.Automatic,
            AxisColor = "#00FF00",
        }, read.ConditionalFormats[0].Bar);
        var look = new ConditionalFormatting(read, null, DateTime.Now).Evaluate(new CellRange(0, 0, 3, 0));
        Assert.Equal(0, look.LeftOut);
        Assert.Equal([(1d / 3, 0), (1d / 3, 1d / 3), (1d / 3, 2d / 3), (1d / 3, 1)], look.Bars.OrderBy(b => b.Key).Select(b => (Math.Round(b.Value.From, 9), Math.Round(b.Value.To, 9))),
            (a, b) => Math.Abs(a.Item1 - b.Item1) < 1e-6 && Math.Abs(a.Item2 - b.Item2) < 1e-6);
        // Lowest icon last in reverse; 2 itself doesn't reach "over 2".
        Assert.Equal([new CellIcon("3TrafficLights1", 2), new("3TrafficLights1", 1), new("3TrafficLights1", 1), new("3TrafficLights1", 0)], look.Icons.OrderBy(i => i.Key).Select(i => i.Value));
        Assert.Equal(4, look.WithoutValue.Count);
    }

    /// <summary>A sheet with three numbers, a rule with a formula, and a group of columns as sparklines.</summary>
    /// <param name="byDate">The points are spaced by the numbers they show themselves.</param>
    internal static XlsbBuilder Sparklines(bool byDate = false)
    {
        var book = new XlsbBuilder();
        book.Dxfs.Add((XlsbColor.Rgb(0xFFC7CE), null, true));
        var sheet = book.Sheet("Data");
        for (var r = 0; r < 3; r++)
            sheet.Number(r, 0, r + 1);
        book.ExtraWorkbookRecords.Add(RecordWriter.Encode(357, [])); // BrtSupSelf
        book.ExtraWorkbookRecords.Add(RecordWriter.Encode(362, [.. U32(1), .. U32(0), .. U32(0), .. U32(0)])); // BrtExternSheet
        byte[] source = [0x3B, .. U16(0), .. U32(0), .. U32(2), .. U16(0), .. U16(0)];
        // Columns: gaps, the highest marked, the lowest end shared, the highest a number.
        sheet.ExtraRecords.Add(RecordWriter.Encode(1041, [.. byDate ? [.. U32(4), .. U32(1), .. U32(0), .. U32((uint)source.Length), .. U32(0), .. source] : U32(0), .. U16((ushort)((byDate ? 1 : 0) | 1 << 1 | 1 << 4 | 1 << 14)), .. Enumerable.Range(1, 8).SelectMany(c => XlsbColor.Rgb(c).Bytes()),
            .. F64(9), .. F64(0), .. F64(1.5), .. U32(1)]));
        sheet.ExtraRecords.Add(RecordWriter.Encode(1043, [.. U32(6), .. U32(1), .. U32(0), .. U32(1), .. U32(1), .. U32(1), .. U32(3), .. U32(3),
            .. U32(1), .. U32(0), .. U32((uint)source.Length), .. U32(0), .. source]));
        sheet.ExtraRecords.Add(RecordWriter.Encode(1042, []));
        sheet.Rules.Add(new XlsbRule((0, 0, 5, 1), 2, 1, 0, 0, "expression") { Formulas = ["$A1>=2"], Tokens = [[0x4C, .. U32(0), .. U16(0x8000), 0x1E, 2, 0, 0x0C]] });
        return book;
    }

    [Fact]
    public void Sparklines_are_read()
    {
        var book = Sparklines();
        var read = XlsbReader.Read(book.SaveXlsb(Path.Combine(fx.NewFolder(), "sparklines.xlsb")));

        Assert.Equal(new Sparkline(1, 3, new SparklineGroup(SparklineType.Column)
        {
            Blanks = SparklineBlanks.Gap,
            Color = "#000001",
            High = "#000007",
            MinType = SparklineEnd.Group,
            MaxType = SparklineEnd.Custom,
            Max = 9,
            Weight = 1.5,
        }, "'Data'!$A$1:$A$3"), Assert.Single(read.Sheets[0].Sparklines));
        var figures = SparklineLook.Of(read.Sheets[0], read, new CellRange(0, 0, 9, 9), TestContext.Current.CancellationToken).Drawn[(1, 3)];
        Assert.Equal([1, 2, 3], figures.Points);
        Assert.Equal((1, 9), (figures.Low, figures.High));

        var dated = XlsbReader.Read(Sparklines(byDate: true).SaveXlsb(Path.Combine(fx.NewFolder(), "dated.xlsb")));
        Assert.Equal((true, "'Data'!$A$1:$A$3"), (dated.Sheets[0].Sparklines[0].Group!.ByDate, dated.Sheets[0].Sparklines[0].Group!.Dates));
        Assert.Equal([0, 0.5, 1], SparklineLook.Of(dated.Sheets[0], dated, new CellRange(0, 0, 9, 9), TestContext.Current.CancellationToken).Drawn[(1, 3)].Places!);
    }

    [Fact]
    public void Hostile_rules_are_bounded_by_their_records()
    {
        var book = new XlsbBuilder();
        book.Dxfs.Add((XlsbColor.Rgb(0xFF0000), null, false));
        var sheet = book.Sheet("Data").Number(0, 0, 1);
        // Four billion ranges claimed in a record holding one; a rule whose formula claims a gigabyte; one of a type
        // and template that don't exist; a differential format index past the list; a rule outside any range record.
        sheet.ExtraRecords.Add(RecordWriter.Encode(461, [.. U32(1), .. U32(0), .. U32(0xFFFFFFFF), .. U32(0), .. U32(0), .. U32(0), .. U32(0)]));
        sheet.ExtraRecords.Add(RecordWriter.Encode(463, [.. U32(1), .. U32(0), .. U32(0), .. U32(1), .. U32(5), .. U32(0), .. U32(0), .. U16(0),
            .. U32(1), .. U32(0), .. U32(0), .. NullString(), .. U32(1_000_000_000)]));
        sheet.ExtraRecords.Add(RecordWriter.Encode(464, []));
        sheet.ExtraRecords.Add(RecordWriter.Encode(463, [.. U32(9), .. U32(99), .. U32(7), .. U32(2), .. U32(0), .. U32(0), .. U32(0), .. U16(0),
            .. U32(0), .. U32(0), .. U32(0), .. NullString()]));
        sheet.ExtraRecords.Add(RecordWriter.Encode(464, []));
        sheet.ExtraRecords.Add(RecordWriter.Encode(463, [.. U32(2), .. U32(9), .. U32(7), .. U32(3), .. U32(0), .. U32(0), .. U32(0), .. U16(0),
            .. U32(0), .. U32(0), .. U32(0), .. NullString()]));
        sheet.ExtraRecords.Add(RecordWriter.Encode(464, []));
        sheet.ExtraRecords.Add(RecordWriter.Encode(462, []));
        sheet.ExtraRecords.Add(RecordWriter.Encode(463, [.. U32(2), .. U32(9), .. U32(0), .. U32(4), .. U32(0), .. U32(0), .. U32(0), .. U16(0),
            .. U32(0), .. U32(0), .. U32(0), .. NullString()]));
        sheet.ExtraRecords.Add(RecordWriter.Encode(464, []));
        var (xlsb, _) = Save(book);
        var read = XlsbReader.Read(xlsb).Sheets[0];
        // The first two can't be read and are kept to be named as left out; the blank-cells rule of a known type stands,
        // without a style (its index is past the list).
        Assert.Equal([ConditionalFormat.Unread, ConditionalFormat.Unread, "containsBlanks"], read.ConditionalFormats.Select(r => r.Type));
        var rule = read.ConditionalFormats[2];
        Assert.Equal("containsBlanks", rule.Type);
        Assert.Null(rule.Style);
        Assert.Equal(new CellRange(0, 0, 0, 0), Assert.Single(rule.Ranges));
    }
}
