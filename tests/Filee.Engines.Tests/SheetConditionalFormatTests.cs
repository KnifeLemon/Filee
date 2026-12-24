// Conditional formats and sparklines on the printed sheet (ConditionalFormatting, SheetPageRenderer) and what of them is
// named as left out (SheetCapabilities, SheetPrintConverter), in workbooks written here in code.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Office;
using Filee.Engines.Office.Sheets;
using SkiaSharp;
using static Filee.Engines.Tests.XlsxBuilder;

namespace Filee.Engines.Tests;

public sealed class SheetConditionalFormatTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Extensions = "xmlns:x14=\"http://schemas.microsoft.com/office/spreadsheetml/2009/9/main\" xmlns:xm=\"http://schemas.microsoft.com/office/excel/2006/main\"";

    /// <summary>Two differential formats: a red fill, and a green fill with bold text.</summary>
    private const string Styles =
        "<fonts count=\"1\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>" +
        "<fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills>" +
        "<borders count=\"1\"><border/></borders><cellStyleXfs count=\"1\"><xf/></cellStyleXfs><cellXfs count=\"1\"><xf/></cellXfs>" +
        "<dxfs count=\"2\"><dxf><fill><patternFill><bgColor rgb=\"FFFF0000\"/></patternFill></fill></dxf>" +
        "<dxf><font><b/></font><fill><patternFill><bgColor rgb=\"FF00B050\"/></patternFill></fill></dxf></dxfs>";

    /// <summary>A workbook with 1 to 5 in A1:A5 and <paramref name="after"/> behind the cells.</summary>
    private string Xlsx(string after) => Xlsx(fx.NewFolder(), after);

    private static string Xlsx(string folder, string after)
    {
        var book = new XlsxBuilder { Styles = Styles };
        book.Sheet("Data", string.Concat(Enumerable.Range(1, 5).Select(r => Row(r, Number($"A{r}", r)))), after: after);
        return book.Save(Path.Combine(folder, "book.xlsx"));
    }

    private static string Formatting(string rule, string sqref = "A1:A5") => $"<conditionalFormatting sqref=\"{sqref}\">{rule}</conditionalFormatting>";

    private static string SparklineGroups(string sparklines, string attributes = "", string uri = "{05C60535-1F16-4fd2-B633-F4F36F0B64E0}") =>
        $"<extLst><ext uri=\"{uri}\" {Extensions}><x14:sparklineGroups><x14:sparklineGroup {attributes}><x14:colorSeries rgb=\"FF376092\"/>" +
        $"<x14:sparklines>{sparklines}</x14:sparklines></x14:sparklineGroup></x14:sparklineGroups></ext></extLst>";

    private static SheetLeftOut Check(string path) =>
        SheetCapabilities.LeftOut(SpreadsheetConverter.Read(path, Path.GetExtension(path).TrimStart('.')));

    private static async Task<(IReadOnlyList<string> Outputs, LeftOutNotice? LeftOut, bool Asked)> ConvertAsync(string input, bool installed = false)
    {
        var asked = false;
        var printer = new SheetPrintConverter
        {
            Fallback = (_, _, _) =>
            {
                asked = true;
                return installed ? Task.FromResult<IReadOnlyList<string>>(["by LibreOffice"]) : null;
            },
        };
        LeftOutNotice? leftOut = null;
        var outputs = await printer.ConvertAsync(new ConversionStep(input, Path.GetExtension(input).TrimStart('.'), "pdf", new Preset(),
            new HwpxAssert.FixedPath(Path.ChangeExtension(input, ".pdf")), Path.GetDirectoryName(input)!, LeftOut: notice => leftOut = notice), null, TestContext.Current.CancellationToken);
        return (outputs, leftOut, asked);
    }

    // ───────────────────────── Left out ─────────────────────────

    [Fact]
    public async Task Rules_that_cannot_be_applied_are_named()
    {
        // A formula with a function Filee doesn't know, twice; one that reaches no printed cell; one without a look.
        const string unknown = "<formula>HYPERLINK(A1)</formula></cfRule>";
        var path = Xlsx(Formatting("<cfRule type=\"expression\" dxfId=\"0\" priority=\"1\">" + unknown + "<cfRule type=\"cellIs\" operator=\"equal\" dxfId=\"1\" priority=\"2\">" + unknown) +
                        Formatting("<cfRule type=\"expression\" dxfId=\"0\" priority=\"3\">" + unknown, "D100:D200") +
                        Formatting("<cfRule type=\"expression\" priority=\"4\">" + unknown) +
                        Formatting("<cfRule type=\"cellIs\" operator=\"greaterThan\" dxfId=\"1\" priority=\"5\"><formula>3</formula></cfRule>"));
        Assert.Equal(new SheetLeftOut(2, 0), Check(path));

        var (outputs, leftOut, asked) = await ConvertAsync(path);
        Assert.True(asked);
        Assert.True(File.Exists(Assert.Single(outputs)));
        Assert.Equal("notice.renderer_left_out_libreoffice", leftOut!.Key);
        Assert.Equal(new LeftOutPart("notice.renderer_left_out.conditional_formats", 2), Assert.Single(leftOut.Parts));

        (outputs, leftOut, _) = await ConvertAsync(path, installed: true);
        Assert.Equal(["by LibreOffice"], outputs);
        Assert.Null(leftOut);
    }

    [Fact]
    public async Task A_workbook_whose_rules_are_all_applied_says_nothing()
    {
        var path = Xlsx(Formatting("<cfRule type=\"cellIs\" operator=\"greaterThan\" dxfId=\"1\" priority=\"5\"><formula>3</formula></cfRule>"));
        Assert.Equal(default, Check(path));
        var (outputs, leftOut, asked) = await ConvertAsync(path, installed: true);
        Assert.True(File.Exists(Assert.Single(outputs)));
        Assert.Null(leftOut);
        Assert.False(asked);
    }

    [Fact]
    public void Pictures_formats_and_sparklines_share_one_notice()
    {
        var notice = SpreadsheetConverter.LeftOut(3, new SheetLeftOut(1, 2), hint: true)!;
        Assert.Equal("notice.renderer_left_out_libreoffice", notice.Key);
        Assert.Equal([("notice.renderer_left_out.pictures", 3), ("notice.renderer_left_out.conditional_formats", 1), ("notice.renderer_left_out.sparklines", 2)],
            notice.Parts.Select(p => (p.Key, p.Count)));
        // LibreOffice doesn't bring back pictures the reader left out for their size.
        Assert.Equal("notice.renderer_left_out", SpreadsheetConverter.LeftOut(3, default, hint: true)!.Key);
        Assert.Null(SpreadsheetConverter.LeftOut(0, default, hint: true));
    }

    /// <summary>An ODS table with 1 to 5 in A1:A5, whose cells have the style "ce1".</summary>
    private string Ods(string automaticStyles, string extensions = "") => Ods(fx.NewFolder(), automaticStyles, extensions);

    private static string Ods(string folder, string automaticStyles, string extensions) => OdsBuilder.Save(Path.Combine(folder, "book.ods"),
        automaticStyles, "<table:table table:name=\"Data\"><table:table-column/>" + string.Concat(Enumerable.Range(1, 5).Select(r =>
            $"<table:table-row><table:table-cell table:style-name=\"ce1\" office:value-type=\"float\" office:value=\"{r}\"><text:p>{r}</text:p></table:table-cell></table:table-row>")) +
        extensions + "</table:table>",
        styles: "<style:style style:name=\"Bad\" style:family=\"table-cell\"><style:table-cell-properties fo:background-color=\"#ff0000\"/></style:style>");

    /// <summary>An XLS sheet with 1 to 5 in A1:A5 and <paramref name="records"/> behind the cells.</summary>
    private string Xls(params (int Id, byte[] Data)[] records) => Xls(fx.NewFolder(), records);

    private static string Xls(string folder, (int Id, byte[] Data)[] records)
    {
        var book = new XlsBuilder();
        var sheet = book.Sheet("Data");
        for (var r = 0; r < 5; r++)
            sheet.Number(r, 0, r + 1);
        sheet.After(records);
        return book.Save(Path.Combine(folder, "book.xls"));
    }

    /// <summary>CONDFMT: <paramref name="rules"/> rules for one range.</summary>
    private static (int, byte[]) CondFmt(int rules, int top, int left, int bottom, int right) =>
        (0x01B0, [.. XlsBuilder.U16(rules), .. XlsBuilder.U16(2), .. Ref(top, left, bottom, right), .. XlsBuilder.U16(1), .. Ref(top, left, bottom, right)]);

    private static byte[] Ref(int top, int left, int bottom, int right) =>
        [.. XlsBuilder.U16(top), .. XlsBuilder.U16(bottom), .. XlsBuilder.U16(left), .. XlsBuilder.U16(right)];

    [Fact]
    public void Conditions_of_open_document_and_excel_97_files_are_found()
    {
        const string map = "<style:style style:name=\"ce1\" style:family=\"table-cell\"><style:map style:condition=\"cell-content()&gt;CHOOSE([.A1];2;3)\" style:apply-style-name=\"Bad\"/></style:style>";
        Assert.Equal(new SheetLeftOut(1, 0), Check(Ods(map)));
        Assert.Equal(new SheetLeftOut(2, 1), Check(Ods(map,
            "<calcext:conditional-formats><calcext:conditional-format calcext:target-range-address=\"Data.A1:Data.A5\"><calcext:condition calcext:apply-style-name=\"Bad\" calcext:value=\"some-new-thing(3)\" calcext:base-cell-address=\"Data.A1\"/>" +
            "<calcext:data-bar/></calcext:conditional-format></calcext:conditional-formats>" +
            "<calcext:sparkline-groups><calcext:sparkline-group calcext:date-axis=\"true\"><calcext:sparklines><calcext:sparkline calcext:cell-address=\"Data.A5\" calcext:data-range=\"Data.A1:Data.A4\"/></calcext:sparklines></calcext:sparkline-group></calcext:sparkline-groups>")));
        // A record cut short; one out of the printed cells.
        Assert.Equal(new SheetLeftOut(1, 0), Check(Xls(CondFmt(1, 0, 0, 4, 0), (0x01B1, new byte[12]))));
        Assert.Equal(new SheetLeftOut(1, 0), Check(Xls(CondFmt(1, 0, 0, 4, 0), (0x01B1, Cf(1, 5, RedFill, [0x1E, 3, 0])[..^1]))));
        Assert.Equal(default, Check(Xls(CondFmt(1, 50, 0, 60, 0), (0x01B1, new byte[12]))));
    }

    private static string Sparkline(string source, string cell) => $"<x14:sparkline><xm:f>{source}</xm:f><xm:sqref>{cell}</xm:sqref></x14:sparkline>";

    [Fact]
    public async Task Sparklines_that_cannot_be_drawn_are_named()
    {
        // A sheet that isn't there, a block of cells, no source; the last one is drawn.
        var path = Xlsx(SparklineGroups(Sparkline("Gone!A1:A4", "B1") + Sparkline("Data!A1:B4", "B2") + "<x14:sparkline><xm:sqref>B3</xm:sqref></x14:sparkline>" + Sparkline("Data!A1:A4", "B4")));
        Assert.Equal(new SheetLeftOut(0, 3), Check(path));
        var (_, leftOut, _) = await ConvertAsync(path);
        Assert.Equal(new LeftOutPart("notice.renderer_left_out.sparklines", 3), Assert.Single(leftOut!.Parts));
        // Points spaced by dates, without the cells these are in.
        Assert.Equal(new SheetLeftOut(0, 1), Check(Xlsx(SparklineGroups(Sparkline("Data!A1:A4", "B1"), "dateAxis=\"1\""))));
    }

    // ───────────────────────── Data bars and icon sets ─────────────────────────

    /// <summary>The first sheet of a workbook with <paramref name="values"/> down column A and <paramref name="after"/> behind the cells.</summary>
    private Workbook Values(string after, params double[] values)
    {
        var book = new XlsxBuilder { Styles = Styles };
        book.Sheet("Data", string.Concat(values.Select((v, i) => Row(i + 1, Number($"A{i + 1}", v)))), after: after);
        return XlsxReader.Read(book.Save(Path.Combine(fx.NewFolder(), "book.xlsx")));
    }

    private static ConditionalLook Look(Workbook book) => new ConditionalFormatting(book.Sheets[0], book, new DateTime(2026, 11, 21, 15, 0, 0)).Evaluate(new CellRange(0, 0, 30, 5));

    /// <summary>A data bar as Excel 2010 and later write it: the 2007 rule, and its other half in the extension list.</summary>
    private static string Bar14(string attributes, string children, string low = "<x14:cfvo type=\"autoMin\"/>", string high = "<x14:cfvo type=\"autoMax\"/>") =>
        Formatting("<cfRule type=\"dataBar\" priority=\"1\"><dataBar><cfvo type=\"min\"/><cfvo type=\"max\"/><color rgb=\"FF638EC6\"/></dataBar>" +
            $"<extLst><ext uri=\"{{B025F937-C7B1-47D3-B67F-A62EFF666E3E}}\" {Extensions}><x14:id>{{A1B2C3D4-0000-4000-8000-000000000001}}</x14:id></ext></extLst></cfRule>", "A1:A9") +
        $"<extLst><ext uri=\"{{78C0D931-6437-407d-A8EE-F0AAD7539E65}}\" {Extensions}><x14:conditionalFormattings><x14:conditionalFormatting>" +
        $"<x14:cfRule type=\"dataBar\" id=\"{{A1B2C3D4-0000-4000-8000-000000000001}}\"><x14:dataBar {attributes}>{low}{high}{children}</x14:dataBar></x14:cfRule>" +
        "<xm:sqref>A1:A9</xm:sqref></x14:conditionalFormatting></x14:conditionalFormattings></ext></extLst>";

    private static string Ends(ConditionalLook look) => string.Join(" ", look.Bars.OrderBy(b => b.Key).Select(b => FormattableString.Invariant($"{b.Value.From:0.##}>{b.Value.To:0.##}")));

    [Fact]
    public void Data_bars_of_excel_2007_run_from_a_tenth_to_nine_tenths_of_the_cell()
    {
        const string rule = "<cfRule type=\"dataBar\" priority=\"1\"><dataBar{0}><cfvo type=\"{1}\" val=\"{2}\"/><cfvo type=\"{3}\" val=\"{4}\"/><color rgb=\"FF638EC6\"/></dataBar></cfRule>";
        string Of(string attributes, string low, string lowValue, string high, string highValue) =>
            Ends(Look(Values(Formatting(string.Format(System.Globalization.CultureInfo.InvariantCulture, rule, attributes, low, lowValue, high, highValue)), 10, 20, 30, 40, 50)));

        Assert.Equal("0>0.1 0>0.3 0>0.5 0>0.7 0>0.9", Of("", "min", "0", "max", "0"));
        Assert.Equal("0>0.26 0>0.42 0>0.58 0>0.74 0>0.9", Of("", "num", "0", "num", "50"));
        Assert.Equal("0>0 0>0 0>0.5 0>1 0>1", Of(" minLength=\"0\" maxLength=\"100\"", "percent", "25", "percentile", "75"));
        var bar = Look(Values(Formatting(string.Format(System.Globalization.CultureInfo.InvariantCulture, rule, " showValue=\"0\"", "min", "0", "max", "0")), 1, 2));
        Assert.Equal([(0, 0), (1, 0)], bar.WithoutValue.Order());
        Assert.Equal(("#638EC6", true, DataBarAxis.None), bar.Bars[(0, 0)].Bar is var b ? (b.Color, b.Gradient, b.Axis) : default);
    }

    [Fact]
    public void Data_bars_of_excel_2010_have_an_axis_borders_and_negative_colours()
    {
        const string colors = "<x14:borderColor rgb=\"FF0000FF\"/><x14:negativeFillColor rgb=\"FFFF0000\"/><x14:negativeBorderColor rgb=\"FF800000\"/><x14:axisColor rgb=\"FF00FF00\"/>";
        var look = Look(Values(Bar14("minLength=\"0\" maxLength=\"100\" gradient=\"0\" border=\"1\" negativeBarBorderColorSameAsPositive=\"0\"", colors), -2, 0, 4, 6));
        Assert.Equal("0.25>0 0.25>0.25 0.25>0.75 0.25>1", Ends(look));
        Assert.Equal([true, false, false, false], look.Bars.OrderBy(b => b.Key).Select(b => b.Value.Negative));
        var bar = look.Bars[(0, 0)].Bar;
        Assert.Equal(("#638EC6", "#0000FF", "#FF0000", "#800000", "#00FF00", false), (bar.Color, bar.Border, bar.Negative, bar.NegativeBorder, bar.AxisColor, bar.Gradient));

        Assert.Equal("0.5>0.33 0.5>0.5 0.5>0.83 0.5>1", Ends(Look(Values(Bar14("minLength=\"0\" maxLength=\"100\" axisPosition=\"middle\"", colors), -2, 0, 4, 6))));
        Assert.Equal("0>0 0>0.25 0>0.75 0>1", Ends(Look(Values(Bar14("minLength=\"0\" maxLength=\"100\" axisPosition=\"none\"", colors), -2, 0, 4, 6))));
        // Only positive numbers: from zero, without an axis; only negative ones: back from the end of the cell.
        var positive = Look(Values(Bar14("minLength=\"0\" maxLength=\"100\" direction=\"rightToLeft\" negativeBarColorSameAsPositive=\"1\"", colors), 2, 4));
        Assert.Equal("0>0.5 0>1", Ends(positive));
        Assert.Equal((null, true, null), positive.Bars[(0, 0)] is var first ? (first.Axis, first.Bar.RightToLeft, first.Bar.Negative) : default);
        Assert.Equal("1>0.5 1>0", Ends(Look(Values(Bar14("minLength=\"0\" maxLength=\"100\"", colors), -2, -4))));
    }

    private static string IconRule(string set, string attributes, params string[] thresholds) =>
        Formatting($"<cfRule type=\"iconSet\" priority=\"1\"><iconSet iconSet=\"{set}\" {attributes}>" + string.Concat(thresholds.Select(t => $"<cfvo {t}/>")) + "</iconSet></cfRule>");

    private static string Shown(ConditionalLook look) => string.Join(" ", look.Icons.OrderBy(i => i.Key).Select(i => i.Value.Index));

    [Fact]
    public void Icon_sets_give_every_number_the_icon_of_its_threshold()
    {
        string[] thirds = ["type=\"percent\" val=\"0\"", "type=\"percent\" val=\"33\"", "type=\"percent\" val=\"67\""];
        Assert.Equal("0 0 1 2 2", Shown(Look(Values(IconRule("3Arrows", "", thirds), 1, 2, 3, 4, 5))));
        Assert.Equal("2 2 1 0 0", Shown(Look(Values(IconRule("3Arrows", "reverse=\"1\"", thirds), 1, 2, 3, 4, 5))));
        Assert.Equal("0 1 1 2 3", Shown(Look(Values(IconRule("4Rating", "", "type=\"num\" val=\"0\"", "type=\"num\" val=\"2\"", "type=\"num\" val=\"3\" gte=\"0\"", "type=\"num\" val=\"5\""), 1, 2, 3, 4, 5))));
        Assert.Equal("0 1 2 3 4", Shown(Look(Values(IconRule("5Quarters", "", [.. new[] { 0, 20, 40, 60, 80 }.Select(p => $"type=\"percentile\" val=\"{p}\"")]), 7, 8, 100, 101, 9000))));
        var alone = Look(Values(IconRule("3Flags", "showValue=\"0\"", thirds), 1, 2));
        Assert.Equal(2, alone.WithoutValue.Count);
        // Four thresholds for three icons: nothing to draw, so the rule is named.
        var wrong = Look(Values(IconRule("3Flags", "", [.. thirds, thirds[2]]), 1, 2));
        Assert.Equal((0, 1), (wrong.Icons.Count, wrong.LeftOut));
    }

    [Fact]
    public void Icon_sets_put_together_by_hand_take_icons_of_other_sets()
    {
        var rule = $"<extLst><ext uri=\"{{78C0D931-6437-407d-A8EE-F0AAD7539E65}}\" {Extensions}><x14:conditionalFormattings><x14:conditionalFormatting>" +
                   "<x14:cfRule type=\"iconSet\" priority=\"1\" id=\"{A1B2C3D4-0000-4000-8000-000000000002}\"><x14:iconSet iconSet=\"3Arrows\" custom=\"1\">" +
                   "<x14:cfvo type=\"percent\"><xm:f>0</xm:f></x14:cfvo><x14:cfvo type=\"num\"><xm:f>2</xm:f></x14:cfvo><x14:cfvo type=\"num\"><xm:f>3</xm:f></x14:cfvo>" +
                   "<x14:cfIcon iconSet=\"3Stars\" iconId=\"2\"/><x14:cfIcon iconSet=\"NoIcons\" iconId=\"0\"/><x14:cfIcon iconSet=\"5Boxes\" iconId=\"4\"/>" +
                   "</x14:iconSet></x14:cfRule><xm:sqref>A1:A5</xm:sqref></x14:conditionalFormatting></x14:conditionalFormattings></ext></extLst>";
        var look = Look(Values(rule, 1, 2, 3));
        Assert.Equal([new CellIcon("3Stars", 2), new CellIcon("NoIcons", 0), new CellIcon("5Boxes", 4)], look.Icons.OrderBy(i => i.Key).Select(i => i.Value));
    }

    [Fact]
    public void Every_icon_is_drawn_and_none_looks_like_another_of_its_set()
    {
        string[] sets = ["3Arrows", "3ArrowsGray", "3Flags", "3TrafficLights1", "3TrafficLights2", "3Signs", "3Symbols", "3Symbols2", "3Stars", "3Triangles",
            "4Arrows", "4ArrowsGray", "4RedToBlack", "4Rating", "4TrafficLights", "5Arrows", "5ArrowsGray", "5Rating", "5Quarters", "5Boxes"];
        Assert.Equal(XlsbReader.IconSetNames.Order(), sets.Order());
        foreach (var set in sets)
        {
            var drawn = new HashSet<string>();
            for (var i = 0; i < ConditionalIcons.Count(set); i++)
            {
                using var bitmap = new SKBitmap(32, 32);
                using (var canvas = new SKCanvas(bitmap))
                    ConditionalIcons.Draw(canvas, new CellIcon(set, i), new SKRect(0, 0, 32, 32));
                Assert.Contains(bitmap.Pixels, p => p.Alpha == 255);
                Assert.True(drawn.Add(Convert.ToHexString(bitmap.Bytes)), $"{set} {i}");
            }
            Assert.Equal(set[0] - '0', drawn.Count);
        }
    }

    /// <summary>The first page at 144 dpi, its pixels by points from the first cell's corner (margins of 50.4 and 54 points).</summary>
    private static Func<double, double, SKColor> Page(Workbook book)
    {
        using var printed = SheetPrinter.Print(book, new SheetPrintSource("book", "C:\\"), Filee.Engines.Documents.DocumentLimits.Default, new DateTime(2026, 11, 21), null, TestContext.Current.CancellationToken);
        var bitmap = printed.Pages[0].Render(144);
        return (x, y) => bitmap.GetPixel((int)((50.4 + x) * 2), (int)((54 + y) * 2));
    }

    [Fact]
    public void Bars_and_icons_are_drawn_in_their_cells()
    {
        // Columns are 48 points wide and rows 15 points high (Calibri or what stands in for it: a little different).
        var solid = Page(Values(Bar14("minLength=\"0\" maxLength=\"100\" gradient=\"0\"", "<x14:negativeFillColor rgb=\"FFFF0000\"/><x14:axisColor rgb=\"FF000000\"/>"), -6, 3, 6));
        Assert.Equal(new SKColor(0xFF, 0, 0), solid(5, 2));
        Assert.Equal(SKColors.White, solid(40, 2));
        Assert.Equal(new SKColor(0x63, 0x8E, 0xC6), solid(30, 17));
        Assert.Equal(SKColors.White, solid(43, 17));
        Assert.Equal(new SKColor(0x63, 0x8E, 0xC6), solid(43, 32));

        // A gradient is lighter at its end; the icon is left of the number.
        var gradient = Page(Values(Formatting("<cfRule type=\"dataBar\" priority=\"1\"><dataBar showValue=\"0\"><cfvo type=\"min\"/><cfvo type=\"max\"/><color rgb=\"FF638EC6\"/></dataBar></cfRule>"), 1, 2));
        Assert.True(gradient(3, 17).Red < 0x80 && gradient(35, 17).Red > 0xC0, $"{gradient(3, 17)} {gradient(35, 17)}");
        var icons = Page(Values(IconRule("3TrafficLights1", "", "type=\"num\" val=\"0\"", "type=\"num\" val=\"2\"", "type=\"num\" val=\"3\""), 1, 2, 3));
        Assert.True(icons(8, 7) is { Red: > 0xC0, Green: < 0x60 }, icons(8, 7).ToString());
        Assert.True(icons(8, 37) is { Red: < 0x60, Green: > 0x80 }, icons(8, 37).ToString());
        Assert.Equal(SKColors.White, icons(25, 7));
    }

    [Fact]
    public void A_rule_that_stops_keeps_later_bars_off_its_cells()
    {
        var look = Look(Values(Formatting("<cfRule type=\"cellIs\" operator=\"greaterThan\" dxfId=\"0\" stopIfTrue=\"1\" priority=\"1\"><formula>1</formula></cfRule>" +
            "<cfRule type=\"dataBar\" priority=\"2\"><dataBar><cfvo type=\"min\"/><cfvo type=\"max\"/><color rgb=\"FF638EC6\"/></dataBar></cfRule>"), 1, 2, 3));
        Assert.Equal((0, 0), Assert.Single(look.Bars).Key);
        Assert.Equal(0, look.LeftOut);
    }

    [Fact]
    public void Scales_and_ranks_look_at_the_whole_range_when_part_of_it_prints()
    {
        var book = Values(Formatting("<cfRule type=\"top10\" rank=\"1\" dxfId=\"0\" priority=\"1\"/><cfRule type=\"dataBar\" priority=\"2\"><dataBar minLength=\"0\" maxLength=\"100\"><cfvo type=\"num\" val=\"0\"/><cfvo type=\"max\"/>" +
            "<color rgb=\"FF638EC6\"/></dataBar></cfRule>"), 1, 2, 3, 4);
        var look = new ConditionalFormatting(book.Sheets[0], book, DateTime.Now).Evaluate(new CellRange(0, 0, 1, 0));
        Assert.Equal("0>0.25 0>0.5", Ends(look));
        Assert.Empty(look.Styles);
    }

    [Fact]
    public void Rules_past_the_budget_are_counted()
    {
        var sheet = new Worksheet("Data");
        for (var r = 0; r < 30_000; r++)
            sheet.Set(r, 0, new SheetCell("1", CellStyle.Default, IsNumber: true) { Value = 1 });
        for (var i = 0; i < 100; i++)
            sheet.ConditionalFormats.Add(new ConditionalFormat([new CellRange(0, 0, 1_048_575, 0)], "aboveAverage", i) { Style = new DifferentialStyle { Bold = true } });
        Assert.Equal(100 - 2_000_000 / 30_000, new ConditionalFormatting(sheet, null, DateTime.Now).Evaluate(new CellRange(0, 0, 29_999, 0)).LeftOut);
    }

    // ───────────────────────── Formulas ─────────────────────────

    /// <summary>The cells a workbook's rules format.</summary>
    private static string Rows(ConditionalLook look) => string.Join(" ", look.Styles.Keys.Order().Select(k => $"{(char)('A' + k.Column)}{k.Row + 1}"));

    private static string Rule(string attributes, params string[] formulas) =>
        $"<cfRule dxfId=\"1\" priority=\"1\" {attributes}>" + string.Concat(formulas.Select(f => $"<formula>{OpcWriter.Escape(f)}</formula>")) + "</cfRule>";

    [Fact]
    public void Conditions_that_are_formulas_format_the_cells_they_hold_for()
    {
        // Relative to the range's first cell, empty cells too.
        Assert.Equal("A1 B1 A3 B3 A5 B5", Rows(Look(Values(Formatting(Rule("type=\"expression\"", "MOD(ROW(),2)=1"), "A1:B6"), 1, 2, 3))));
        Assert.Equal("A2 B2 C2", Rows(Look(Values(Formatting(Rule("type=\"expression\"", "$A1=MAX($A$1:$A$9)"), "A3:C6 A1:C2"), 4, 9, 1))));
        Assert.Equal("A1 A3", Rows(Look(Values(Formatting(Rule("type=\"cellIs\" operator=\"greaterThan\"", "AVERAGE($A$1:$A$3)")), 8, 1, 9))));
        Assert.Equal("A2", Rows(Look(Values(Formatting(Rule("type=\"cellIs\" operator=\"lessThan\"", "A1"), "A2:A3"), 8, 1, 9))));
        Assert.Equal("A2 A3", Rows(Look(Values(Formatting(Rule("type=\"cellIs\" operator=\"between\"", "3", "1+1")), 1, 2, 3, 4))));
        // An empty cell is 0 (and equals no text); an error in the formula is no match.
        Assert.Equal("A1 A4 A5", Rows(Look(Values(Formatting(Rule("type=\"cellIs\" operator=\"lessThan\"", "2")), 1, 2, 3))));
        Assert.Equal("A3 A4", Rows(Look(Values(Formatting(Rule("type=\"cellIs\" operator=\"equal\"", "\"\""), "A2:A4"), 1, 2))));
        Assert.Equal("", Rows(Look(Values(Formatting(Rule("type=\"expression\"", "A1/0")), 1, 2))));
    }

    [Fact]
    public void Thresholds_may_be_formulas()
    {
        Assert.Equal("0 1 2", Shown(Look(Values(IconRule("3Flags", "", "type=\"percent\" val=\"0\"", "type=\"formula\" val=\"$A$2\"", "type=\"num\" val=\"$A$2+1\""), 1, 5, 6))));
        Assert.Equal("0>0.5 0>1", Ends(Look(Values(Formatting("<cfRule type=\"dataBar\" priority=\"1\"><dataBar minLength=\"0\" maxLength=\"100\"><cfvo type=\"num\" val=\"0\"/><cfvo type=\"formula\" val=\"MAX($A$1:$A$2)\"/>" +
            "<color rgb=\"FF638EC6\"/></dataBar></cfRule>"), 2, 4))));
        // One that gives no number.
        var look = Look(Values(IconRule("3Flags", "", "type=\"percent\" val=\"0\"", "type=\"formula\" val=\"$A$2/0\"", "type=\"num\" val=\"9\""), 1, 5, 6));
        Assert.Equal((0, 1), (look.Icons.Count, look.LeftOut));
    }

    [Fact]
    public void Formulas_reach_hidden_sheets_and_defined_names()
    {
        var book = new XlsxBuilder { Styles = Styles };
        book.Sheet("Data", Row(1, Number("A1", 1)) + Row(2, Number("A2", 2)) + Row(3, Number("A3", 3)), after:
            Formatting(Rule("type=\"expression\"", "COUNTIF('My list'!$A:$A,A1)>0")) + Formatting(Rule("type=\"cellIs\" operator=\"equal\"", "Limit"), "A1:A3") +
            Formatting(Rule("type=\"cellIs\" operator=\"equal\"", "Own"), "A1:A3") + Formatting(Rule("type=\"cellIs\" operator=\"equal\"", "Gone!$A$1"), "A1:A3"));
        book.Sheet("My list", Row(1, Number("A1", 2)), hidden: true);
        book.Sheet("Limits", Row(1, Number("A1", 3)), hidden: true);
        book.Sheet("Unused", Row(1, Number("A1", 3)), hidden: true);
        book.DefinedNames = "<definedNames><definedName name=\"Limit\">Limits!$A$1</definedName><definedName name=\"Own\" localSheetId=\"0\">1</definedName></definedNames>";
        var path = book.Save(Path.Combine(fx.NewFolder(), "book.xlsx"));
        var read = XlsxReader.Read(path);
        Assert.Equal("Data", Assert.Single(read.Sheets).Name);
        Assert.Equal(["Limits", "My list"], read.FormulaSheets.Select(s => s.Name).Order());
        var look = Look(read);
        Assert.Equal(("A1 A2 A3", 1), (Rows(look), look.LeftOut));
        Assert.Equal(new SheetLeftOut(1, 0), Check(path));
    }

    [Theory]
    [InlineData("today", "4")]
    [InlineData("yesterday", "3")]
    [InlineData("tomorrow", "5")]
    [InlineData("last7Days", "2 3 4")]
    [InlineData("thisWeek", "2 3 4")] // Sunday 15 to Saturday 21
    [InlineData("nextWeek", "5")]
    [InlineData("lastWeek", "1")]
    [InlineData("thisMonth", "1 2 3 4 5")]
    [InlineData("lastMonth", "6")]
    [InlineData("nextMonth", "7")]
    public void Days_are_compared_with_the_clock(string period, string rows)
    {
        // Saturday, 21 November 2026.
        double[] days = [.. new[] { (11, 14), (11, 15), (11, 20), (11, 21), (11, 22), (10, 1), (12, 31) }.Select(d => NumberFormatter.ToSerial(new DateTime(2026, d.Item1, d.Item2)))];
        days[3] += 0.99;
        var look = Look(Values(Formatting(Rule($"type=\"timePeriod\" timePeriod=\"{period}\""), "A1:A9"), days));
        Assert.Equal(rows, string.Join(" ", look.Styles.Keys.Order().Select(k => k.Row + 1)));
    }

    [Fact]
    public void Text_and_duplicates_are_found_as_excel_does()
    {
        Workbook Of(string rule)
        {
            var book = new XlsxBuilder { Styles = Styles };
            string[] texts = ["Apple", "apple", "Pear", "12", " "];
            book.Sheet("Data", string.Concat(texts.Select((t, i) => Row(i + 1, book.Text($"A{i + 1}", t)))) + Row(6, Number("A6", 12)) + Row(8, "<c r=\"A8\" t=\"e\"><v>#N/A</v></c>"), after: Formatting(rule, "A1:A8"));
            return XlsxReader.Read(book.Save(Path.Combine(fx.NewFolder(), "book.xlsx")));
        }
        Assert.Equal("A1 A2 A4 A6", Rows(Look(Of(Rule("type=\"duplicateValues\"")))));
        Assert.Equal("A3 A5 A8", Rows(Look(Of(Rule("type=\"uniqueValues\"")))));
        Assert.Equal("A1 A2", Rows(Look(Of(Rule("type=\"containsText\" operator=\"containsText\" text=\"PPL\"", "NOT(ISERROR(SEARCH(\"PPL\",A1)))")))));
        Assert.Equal("A4 A6", Rows(Look(Of(Rule("type=\"beginsWith\" operator=\"beginsWith\" text=\"1\"")))));
        Assert.Equal("A3", Rows(Look(Of(Rule("type=\"endsWith\" operator=\"endsWith\" text=\"R\"", "RIGHT(A1,LEN(\"R\"))=\"R\"")))));
        Assert.Equal("A3 A4 A5 A6 A7 A8", Rows(Look(Of(Rule("type=\"notContainsText\" operator=\"notContains\" text=\"ppl\"")))));
        Assert.Equal("A5 A7", Rows(Look(Of(Rule("type=\"containsBlanks\"", "LEN(TRIM(A1))=0")))));
        Assert.Equal("A1 A2 A3 A4 A6", Rows(Look(Of(Rule("type=\"notContainsBlanks\"", "LEN(TRIM(A1))>0")))));
        Assert.Equal("A8", Rows(Look(Of(Rule("type=\"containsErrors\"", "ISERROR(A1)")))));
    }

    [Fact]
    public void The_first_rule_wins_and_one_that_stops_ends_the_rest()
    {
        const string bold = "<cfRule type=\"expression\" dxfId=\"1\" priority=\"3\"><formula>A1&gt;1</formula></cfRule>";
        const string red = "<cfRule type=\"expression\" dxfId=\"0\" priority=\"2\"><formula>A1&gt;2</formula></cfRule>";
        var look = Look(Values(Formatting(bold + red), 1, 2, 3));
        Assert.Equal([("#00B050", true), ("#FF0000", true)], look.Styles.OrderBy(s => s.Key).Select(s => (s.Value.Fill!, s.Value.Bold)));
        // Stopping needs no look of its own.
        look = Look(Values(Formatting(bold + red + "<cfRule type=\"cellIs\" operator=\"equal\" stopIfTrue=\"1\" priority=\"1\"><formula>3</formula></cfRule>"), 1, 2, 3));
        Assert.Equal((1, 0), Assert.Single(look.Styles).Key);
    }

    [Fact]
    public void Number_formats_and_gradients_of_rules_are_applied()
    {
        var book = new XlsxBuilder
        {
            Styles = Styles.Replace("<dxfs count=\"2\">", "<dxfs count=\"2\"><dxf><numFmt numFmtId=\"200\" formatCode=\"0.00&quot; m&quot;\"/>" +
                "<fill><gradientFill degree=\"90\"><stop position=\"0\"><color rgb=\"FFFF0000\"/></stop><stop position=\"1\"><color rgb=\"FF0000FF\"/></stop></gradientFill></fill></dxf>" +
                "<dxf><numFmt numFmtId=\"201\" formatCode=\";;;\"/></dxf>", StringComparison.Ordinal),
        };
        book.Sheet("Data", Row(1, Number("A1", 1.5)) + Row(2, Number("A2", 2)) + Row(3, book.Text("A3", "gone")),
            after: Formatting("<cfRule type=\"expression\" dxfId=\"0\" priority=\"1\"><formula>A1&lt;2</formula></cfRule><cfRule type=\"expression\" dxfId=\"1\" priority=\"2\"><formula>ISTEXT(A1)</formula></cfRule>", "A1:A3"));
        var read = XlsxReader.Read(book.Save(Path.Combine(fx.NewFolder(), "book.xlsx")));
        var look = Look(read);
        Assert.Equal([((0, 0), "1.50 m"), ((2, 0), "")], look.Cells.OrderBy(c => c.Key).Select(c => (c.Key, c.Value.Text)));
        Assert.Equal(["#FF0000", "#0000FF"], look.Styles[(0, 0)].Gradient!.Stops.Select(s => s.Color));
        var page = Page(read);
        Assert.True(page(24, 1).Red > 0xC0 && page(24, 13).Blue > 0xA0, $"{page(24, 1)} {page(24, 13)}");
    }

    [Fact]
    public void Formats_on_a_formula_are_printed()
    {
        var page = Page(Values(Formatting("<cfRule type=\"expression\" dxfId=\"0\" priority=\"1\"><formula>$A1&gt;1</formula></cfRule>", "A1:C3"), 1, 2, 3));
        Assert.Equal(SKColors.White, page(3, 7));
        Assert.Equal(new SKColor(0xFF, 0, 0), page(3, 22));
    }

    [Fact]
    public void A_range_over_the_whole_sheet_costs_only_what_prints()
    {
        var look = Look(Values(Formatting(Rule("type=\"expression\"", "$A1=2"), "A1:XFD1048576"), 1, 2, 3));
        Assert.Equal((6, 0), (look.Styles.Count, look.LeftOut));
    }

    // ───────────────────────── OpenDocument ─────────────────────────

    private ConditionalLook OdsLook(string automaticStyles, string extensions = "") => Look(OdsReader.Read(Ods(automaticStyles, extensions)));

    private static string Map(string condition, string style = "Bad") =>
        $"<style:map style:condition=\"{OpcWriter.Escape(condition)}\" style:apply-style-name=\"{style}\" style:base-cell-address=\"Data.A1\"/>";

    private static string Cell(params string[] maps) =>
        "<style:style style:name=\"Good\" style:family=\"table-cell\"><style:table-cell-properties fo:background-color=\"#00b050\"/><style:text-properties fo:font-weight=\"bold\"/></style:style>" +
        $"<style:style style:name=\"ce1\" style:family=\"table-cell\">{string.Concat(maps)}</style:style>";

    [Theory]
    [InlineData("cell-content()>3", "A4 A5")]
    [InlineData("of:cell-content()<=[.$A$2]", "A1 A2")]
    [InlineData("cell-content()!=3", "A1 A2 A4 A5")]
    [InlineData("cell-content-is-between(2,4)", "A2 A3 A4")]
    [InlineData("cell-content-is-not-between(2;4)", "A1 A5")]
    [InlineData("is-true-formula(MOD([.A1];2)=0)", "A2 A4")]
    [InlineData("is-true-formula(of:=SUM([.A$1:.A1])>[$Data.$A$5])", "A3 A4 A5")]
    public void Conditions_in_open_document_styles_are_applied(string condition, string cells)
    {
        var look = OdsLook(Cell(Map(condition)));
        Assert.Equal((cells, 0), (Rows(look), look.LeftOut));
        Assert.All(look.Styles.Values, s => Assert.Equal("#FF0000", s.Fill));
    }

    [Fact]
    public void Only_the_first_condition_that_holds_gives_an_open_document_cell_its_style()
    {
        var look = OdsLook(Cell(Map("cell-content()>4"), Map("cell-content()>3", "Good")));
        Assert.Equal([("#00B050", true), ("#FF0000", false)], look.Styles.OrderBy(s => s.Key).Select(s => (s.Value.Fill!, s.Value.Bold)));
    }

    [Theory]
    [InlineData(">3", "A4 A5")]
    [InlineData("between(2,4)", "A2 A3 A4")]
    [InlineData("not-between(2,4)", "A1 A5")]
    [InlineData("formula-is([.A1]=[.$A$5])", "A5")]
    [InlineData("top-elements(2)", "A4 A5")]
    [InlineData("bottom-percent(20)", "A1")]
    [InlineData("above-average", "A4 A5")]
    [InlineData("below-equal-average", "A1 A2 A3")]
    [InlineData("unique", "A1 A2 A3 A4 A5")]
    [InlineData("duplicate", "")]
    [InlineData("contains-text(\"4\")", "A4")]
    [InlineData("is-error", "")]
    public void Conditions_calc_writes_are_applied(string condition, string cells)
    {
        var look = OdsLook(Cell(Map("cell-content()>0")), "<calcext:conditional-formats><calcext:conditional-format calcext:target-range-address=\"Data.A1:Data.A5\">" +
            $"<calcext:condition calcext:apply-style-name=\"Good\" calcext:value=\"{OpcWriter.Escape(condition)}\" calcext:base-cell-address=\"Data.A1\"/></calcext:conditional-format></calcext:conditional-formats>");
        // The styles' own maps say the same for other programs: they aren't applied again.
        Assert.Equal((cells, 0), (Rows(look), look.LeftOut));
        Assert.All(look.Styles.Values, s => Assert.True(s.Bold));
    }

    /// <summary>A style with <paramref name="cell"/> and <paramref name="text"/> properties and alignment, given to A4 and A5 by a map.</summary>
    private static string Restyled(string cell, string text, string paragraph = "") =>
        $"<style:style style:name=\"Big\" style:family=\"table-cell\"><style:table-cell-properties {cell}/><style:paragraph-properties {paragraph}/><style:text-properties {text}/></style:style>" +
        "<style:style style:name=\"ce1\" style:family=\"table-cell\"><style:table-cell-properties style:vertical-align=\"top\"/><style:paragraph-properties fo:text-align=\"center\"/>" +
        $"<style:text-properties fo:font-size=\"9pt\" style:font-name=\"Arial\"/>{Map("cell-content()>3", "Big")}</style:style>";

    [Fact]
    public void Open_document_conditions_change_font_size_and_alignment_too()
    {
        var look = OdsLook(Restyled("style:text-align-source=\"fix\" fo:wrap-option=\"wrap\" style:rotation-angle=\"45\" style:diagonal-bl-tr=\"0.5pt solid #ff0000\"",
            "fo:font-size=\"18pt\" style:font-name=\"Georgia\" style:text-underline-style=\"solid\" style:text-underline-type=\"double\" style:text-position=\"super 58%\"",
            "fo:text-align=\"end\" fo:margin-left=\"15pt\""));

        Assert.Equal(("A4 A5", 0), (Rows(look), look.LeftOut));
        var style = look.Styles[(3, 0)];
        Assert.Equal(("Georgia", 18, true, true, 1), (style.FontName, style.FontSize, style.Underline, style.DoubleUnderline, style.Script));
        Assert.Equal((CellAlign.Right, true, 2, 45), (style.Align, style.Wrap, style.Indent, style.Rotation));
        Assert.Equal("#FF0000", style.DiagonalUp.Color);
        Assert.Equal(CellVerticalAlign.Top, style.VerticalAlign); // the cell's own: the rule's style has none

        var others = OdsLook(Restyled("style:repeat-content=\"true\" style:vertical-align=\"middle\" style:shrink-to-fit=\"true\"", "")).Styles[(4, 0)];
        Assert.Equal((CellSpecialAlign.Fill, CellVerticalAlign.Center, true, CellAlign.Center, 9), (others.SpecialAlign, others.VerticalAlign, others.Shrink, others.Align, others.FontSize));
    }

    [Theory]
    [InlineData("", "fo:text-shadow=\"1pt 1pt\"", 1)]
    [InlineData("", "style:text-outline=\"true\" fo:letter-spacing=\"2pt\"", 1)]
    [InlineData("style:print-content=\"false\"", "", 1)]
    [InlineData("style:print-content=\"true\"", "fo:text-shadow=\"none\" style:text-outline=\"false\" fo:letter-spacing=\"normal\" style:text-scale=\"100%\"", 0)]
    public void What_an_open_document_condition_changes_and_the_printer_does_not_draw_is_named(string cell, string text, int leftOut)
    {
        var styles = Restyled(cell, text + " fo:font-size=\"18pt\"");
        var look = OdsLook(styles);
        Assert.Equal(("A4 A5", leftOut), (Rows(look), look.LeftOut)); // the rest of it is applied
        Assert.Equal(new SheetLeftOut(leftOut, 0), Check(Ods(styles)));
    }

    private static string Entry(string type, string value) => $"<calcext:formatting-entry calcext:value=\"{value}\" calcext:type=\"{type}\"/>";

    /// <summary>A colour scale, a data bar, an icon set and a rule about days, as Calc writes them.</summary>
    private static readonly string CalcRules = "<calcext:conditional-formats><calcext:conditional-format calcext:target-range-address=\"Data.A1:Data.A5\">" +
            "<calcext:color-scale><calcext:color-scale-entry calcext:value=\"0\" calcext:type=\"minimum\" calcext:color=\"#ffffff\"/><calcext:color-scale-entry calcext:value=\"[.$A$5]\" calcext:type=\"formula\" calcext:color=\"#0000ff\"/></calcext:color-scale></calcext:conditional-format>" +
            "<calcext:conditional-format calcext:target-range-address=\"Data.A1:Data.A4\"><calcext:data-bar calcext:max-length=\"80\" calcext:negative-color=\"#ff0000\" calcext:positive-color=\"#00b050\" calcext:axis-color=\"#000000\">" +
            Entry("number", "0") + Entry("maximum", "0") + "</calcext:data-bar></calcext:conditional-format>" +
            "<calcext:conditional-format calcext:target-range-address=\"Data.A3:Data.A5\"><calcext:icon-set calcext:icon-set-type=\"3Flags\" calcext:show-value=\"false\">" +
            Entry("percent", "0") + Entry("number", "4") + Entry("number", "5") + "</calcext:icon-set></calcext:conditional-format>" +
            "<calcext:conditional-format calcext:target-range-address=\"Data.A1:Data.A5\"><calcext:date-is calcext:style=\"Bad\" calcext:date=\"last-7-days\"/></calcext:conditional-format></calcext:conditional-formats>";

    [Fact]
    public void Scales_bars_icons_and_days_calc_writes_are_applied()
    {
        var look = OdsLook("", CalcRules);
        Assert.Equal(0, look.LeftOut);
        Assert.Equal(["#FFFFFF", "#BFBFFF", "#8080FF", "#4040FF", "#0000FF"], look.Styles.OrderBy(s => s.Key).Select(s => s.Value.Fill!));
        Assert.Equal("0>0.2 0>0.4 0>0.6 0>0.8", Ends(look));
        Assert.Equal("0 1 2", Shown(look));
        Assert.Equal(3, look.WithoutValue.Count);
    }

    // ───────────────────────── Excel 97–2003 ─────────────────────────

    /// <summary>A DXFN with a red background and nothing else: palette colour 10.</summary>
    private static readonly byte[] RedFill = [.. XlsBuilder.U32(1 << 29 | 3 << 16), .. XlsBuilder.U16(0), .. XlsBuilder.U32(10 << 23)];

    /// <summary>A DXFN with a number format, a bold blue font and a thin top border.</summary>
    private static readonly byte[] Blue =
    [
        .. XlsBuilder.U32(1 << 25 | 1 << 26 | 1 << 28 | 0x2C00), .. XlsBuilder.U16(1), .. XlsBuilder.U16(9), .. XlsBuilder.U16(4), 0, .. "0.00"u8,
        .. new byte[64], .. XlsBuilder.U32(-1), .. XlsBuilder.U32(0), .. XlsBuilder.U16(700), .. XlsBuilder.U16(0xFFFF), 0xFF, 0, 0, 0, .. XlsBuilder.U32(12),
        .. XlsBuilder.U32(0), .. XlsBuilder.U32(0x82), .. XlsBuilder.U32(1), .. XlsBuilder.U32(1), .. new byte[18],
        .. XlsBuilder.U32(0x0100), .. XlsBuilder.U32(10),
    ];

    private static byte[] Cf(byte type, byte op, byte[] look, byte[] first, byte[]? second = null) =>
        [type, op, .. XlsBuilder.U16(first.Length), .. XlsBuilder.U16(second?.Length ?? 0), .. look, .. first, .. second ?? []];

    /// <summary>A CF12 record without a look: <paramref name="rest"/> is what its type has at the end.</summary>
    private static (int, byte[]) Cf12(byte type, int priority, params byte[] rest) =>
        (0x087A, [.. new byte[12], type, 0, .. new byte[4], .. new byte[6], .. XlsBuilder.U16(0), 0, .. XlsBuilder.U16(priority), .. XlsBuilder.U16(type - 1), 16, .. new byte[16], .. rest]);

    [Fact]
    public void Conditions_of_excel_97_files_are_applied()
    {
        // Greater than 3: red; an even row (A1 as an offset from the range's first cell): bold and blue.
        var book = SpreadsheetConverter.Read(Xls(CondFmt(2, 0, 0, 4, 0), (0x01B1, Cf(1, 5, RedFill, [0x1E, 3, 0])),
            (0x01B1, Cf(2, 0, Blue, [0x4C, 0, 0, 0, 0xC0, 0x1E, 2, 0, 0x41, 39, 0, 0x1E, 0, 0, 0x0B]))), "xls", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(["cellIs", "expression"], book.Sheets[0].ConditionalFormats.Select(r => r.Type));
        Assert.Equal("MOD(A1,2)=0", Assert.Single(book.Sheets[0].ConditionalFormats[1].Formulas));
        var look = Look(book);
        Assert.Equal(("A2 A4 A5", 0), (Rows(look), look.LeftOut));
        // The first condition that holds is the only one, as in Excel 2003.
        Assert.Equal(("#FF0000", false), (look.Styles[(3, 0)].Fill, look.Styles[(3, 0)].Bold));
        var second = look.Styles[(1, 0)];
        Assert.Equal((null, true, "#0000FF", "thin", "#FF0000"), (second.Fill, second.Bold, second.Color, second.Top.Style, second.Top.Color));
        Assert.Equal("2.00", look.Cells[(1, 0)].Text);
        Assert.Equal((false, false, false), (second.Italic, second.Strike, second.Underline));
    }

    /// <summary>A NAME record for cells of the sheet a link points to: <paramref name="sheet"/> is the one it belongs to (from 1), 0 for all.</summary>
    private static (int, byte[]) Name(string name, int sheet, byte[] formula) =>
        (0x0018, [0, 0, 0, (byte)name.Length, .. XlsBuilder.U16(formula.Length), 0, 0, .. XlsBuilder.U16(sheet), 0, 0, 0, 0, 0, .. System.Text.Encoding.Latin1.GetBytes(name), .. formula]);

    private static byte[] Column3d(int link, int top, int bottom) =>
        [0x3B, .. XlsBuilder.U16(link), .. XlsBuilder.U16(top), .. XlsBuilder.U16(bottom), .. XlsBuilder.U16(0), .. XlsBuilder.U16(0)];

    [Fact]
    public void Names_in_rules_of_excel_97_files_are_looked_up()
    {
        // ISNUMBER(MATCH(A1,<name>,0)) for a name by its number.
        static byte[] IsIn(int name) => [0x4C, 0, 0, 0, 0xC0, 0x23, .. XlsBuilder.U32(name), 0x1E, 0, 0, 0x42, 3, .. XlsBuilder.U16(64), 0x41, .. XlsBuilder.U16(128)];
        var book = new XlsBuilder();
        // This workbook and another one; the hidden sheet of the first, and one of the other.
        book.Globals.Add((0x01AE, [.. XlsBuilder.U16(2), 0x01, 0x04]));
        book.Globals.Add((0x01AE, [.. XlsBuilder.U16(1), 1, 0, 0, (byte)'x']));
        book.Globals.Add((0x0017, [.. XlsBuilder.U16(2), .. XlsBuilder.U16(0), .. XlsBuilder.U16(1), .. XlsBuilder.U16(1), .. XlsBuilder.U16(1), .. XlsBuilder.U16(0), .. XlsBuilder.U16(0)]));
        book.Globals.Add(Name("Wanted", 0, Column3d(0, 0, 2)));
        book.Globals.Add(Name("Limit", 1, [0x1E, 4, 0]));
        book.Globals.Add(Name("Elsewhere", 0, Column3d(1, 0, 2)));
        var sheet = book.Sheet("Data");
        for (var r = 0; r < 5; r++)
            sheet.Number(r, 0, r + 1);
        sheet.After([CondFmt(3, 0, 0, 4, 0), (0x01B1, Cf(2, 0, RedFill, IsIn(1))), (0x01B1, Cf(1, 5, Blue, [0x23, .. XlsBuilder.U32(2)])), (0x01B1, Cf(2, 0, RedFill, IsIn(3)))]);
        book.Sheet("Lists", hidden: true).Number(0, 0, 2).Number(1, 0, 4);
        var read = SpreadsheetConverter.Read(book.Save(Path.Combine(fx.NewFolder(), "book.xls")), "xls", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(["Data"], read.Sheets.Select(s => s.Name));
        Assert.Equal(["Lists"], read.FormulaSheets.Select(s => s.Name));
        var look = Look(read);
        Assert.Equal(("A2 A4 A5", 1), (Rows(look), look.LeftOut)); // the other workbook's cells aren't there
        Assert.Equal(["#FF0000", "#FF0000", null], look.Styles.OrderBy(s => s.Key).Select(s => s.Value.Fill));
        Assert.True(look.Styles[(4, 0)].Bold);
    }

    /// <summary>The records of a rule Excel 2007 adds to, and a data bar, a colour scale and an icon set only it has.</summary>
    private static (int, byte[])[] LaterRecords()
    {
        static byte[] Value(byte kind, double number) => [kind, 0, 0, .. kind is 2 or 3 ? [] : BitConverter.GetBytes(number)];
        static byte[] Rgb(byte r, byte g, byte b) => [.. XlsBuilder.U32(2), r, g, b, 0xFF, .. new byte[8]];
        byte[] fmla = [0x1E, 0, 0]; // what older versions get
        // A rule for unique values made of a formula, not stopping, with a later colour (theme colour 9 is accent 6).
        byte[] green = [.. XlsBuilder.U32(RedFill.Length + 8 + 20), .. RedFill, 0, 0, 0xFF, 0xFF, 0, 0, 1, 0, 5, 0, 20, 0, 3, 0, 0, 0, 9, 0, 0, 0, .. new byte[8]];
        var extended = (0x087B, (byte[])[.. new byte[12], .. XlsBuilder.U32(0), .. XlsBuilder.U16(1), 0, 0, 0, 7, .. XlsBuilder.U16(4), 1, 1, .. green, 16, .. new byte[16]]);
        // One more rule for the ranges of that CONDFMT: icons in reverse, 3 itself not in the second.
        var more = (0x087B, (byte[])[.. new byte[12], .. XlsBuilder.U32(1), .. XlsBuilder.U16(1)]);
        var icons = Cf12(6, 3, [0, 0, 0, 3, 2, 0x05, .. Value(4, 0), 1, 0, 0, 0, 0, .. Value(1, 3), 0, 0, 0, 0, 0, .. Value(5, 100), 1, 0, 0, 0, 0]);
        var bar = Cf12(4, 1, [0, 0, 0, 0x02, 0, 100, .. Rgb(0x63, 0x8E, 0xC6), .. Value(1, 0), .. Value(3, 0)]);
        var scale = Cf12(3, 2, [0, 0, 0, 2, 2, 3, .. Value(2, 0), .. new byte[8], .. Value(3, 0), .. new byte[8], .. new byte[8], .. Rgb(0xFF, 0, 0), .. new byte[8], .. Rgb(0, 0xFF, 0)]);
        var ranges = (0x0879, (byte[])[.. new byte[12], .. CondFmt(2, 0, 0, 3, 0).Item2]);
        return [CondFmt(1, 0, 0, 4, 0), (0x01B1, Cf(2, 0, RedFill, fmla)), ranges, bar, scale, extended, more, icons];
    }

    [Fact]
    public void What_excel_2007_adds_to_excel_97_files_is_read()
    {
        var book = SpreadsheetConverter.Read(Xls(LaterRecords()), "xls", cancellationToken: TestContext.Current.CancellationToken);

        var rules = book.Sheets[0].ConditionalFormats;
        Assert.Equal(["uniqueValues", "dataBar", "colorScale", "iconSet"], rules.Select(r => r.Type));
        Assert.Equal([4, 1, 2, 3], rules.Select(r => r.Priority));
        Assert.Equal(("#70AD47", false), (rules[0].Style!.Fill, rules[0].StopIfTrue));
        var look = Look(book);
        Assert.Equal(0, look.LeftOut);
        Assert.Equal("0>0.25 0>0.5 0>0.75 0>1", Ends(look));
        Assert.Equal("2 2 2 1 0", Shown(look));
        Assert.Equal(5, look.WithoutValue.Count);
        Assert.Equal(["#FF0000", "#00FF00", "#70AD47"], new[] { 0, 3, 4 }.Select(r => look.Styles[(r, 0)].Fill!));
    }

    // ───────────────────────── Sparklines ─────────────────────────

    private static SparklineLook Sparklines(Workbook book) => SparklineLook.Of(book.Sheets[0], book, new CellRange(0, 0, 30, 30));

    private static string Figures(SparklineFigures figures) =>
        FormattableString.Invariant($"{figures.Low}..{figures.High}: ") + string.Join(" ", figures.Points.Select(p => p?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"));

    [Fact]
    public void Sparklines_take_their_points_and_scale_from_the_cells()
    {
        string Of(string attributes, string source = "Data!A1:A5") => Figures(Sparklines(Values(SparklineGroups(Sparkline(source, "C1") + Sparkline("Data!A2:A3", "C2"), attributes), 5, -1, 3, 9)).Drawn[(0, 2)]);
        Assert.Equal("-1..9: 5 -1 3 9 0", Of(""));
        Assert.Equal("-1..9: 5 -1 3 9 -", Of("displayEmptyCellsAs=\"gap\""));
        Assert.Equal("5..5: 5", Of("", "Data!A1"));
        Assert.Equal("-1..5: 5 -1", Of("minAxisType=\"group\"", "Data!A1:A2"));
        Assert.Equal("-1..3: 3", Of("minAxisType=\"group\"", "Data!A3"));
        Assert.Equal("0..10: 3", Of("minAxisType=\"custom\" manualMin=\"0\" maxAxisType=\"custom\" manualMax=\"10\"", "Data!A3"));

        // Cells in hidden rows don't count unless the group says so; hidden sheets do.
        var book = new XlsxBuilder { Styles = Styles };
        book.Sheet("Data", Row(1, Number("A1", 1)), after: SparklineGroups(Sparkline("Other!A1:A3", "B1")));
        book.Sheet("Other", Row(1, Number("A1", 7)) + "<row r=\"2\" hidden=\"1\">" + Number("A2", 8) + "</row>" + Row(3, Number("A3", 9)), hidden: true);
        var read = XlsxReader.Read(book.Save(Path.Combine(fx.NewFolder(), "book.xlsx")));
        Assert.Equal("7..9: 7 9", Figures(Sparklines(read).Drawn[(0, 1)]));
    }

    /// <summary>A sheet with values in A1:A5, their days in B1:B5 (not in order, the last one missing) and a sparkline in C1.</summary>
    private Workbook Dated(string attributes)
    {
        var book = new XlsxBuilder { Styles = Styles };
        double[] days = [11, 1, 3, 3];
        book.Sheet("Data", string.Concat(Enumerable.Range(1, 5).Select(r => Row(r, Number($"A{r}", r) + (r <= days.Length ? Number($"B{r}", 45_000 + days[r - 1]) : "")))),
            after: SparklineGroups(Sparkline("Data!A1:A5", "C1"), "dateAxis=\"1\" " + attributes).Replace("<x14:sparklines>", "<xm:f>Data!B1:B5</xm:f><x14:sparklines>", StringComparison.Ordinal));
        return XlsxReader.Read(book.Save(Path.Combine(fx.NewFolder(), "book.xlsx")));
    }

    [Fact]
    public void Sparklines_by_date_have_their_points_where_the_days_are()
    {
        var look = Sparklines(Dated(""));
        Assert.Equal(0, look.LeftOut);
        var figures = look.Drawn[(0, 2)];
        Assert.Equal("1..4: 2 3 4 1", Figures(figures));
        Assert.Equal([0, 0.2, 0.2, 1], figures.Places!);
        Assert.Equal(0.2, figures.Step, 6);

        // Six slots of two days in a cell 48 points wide: columns in the first, second and last.
        var blue = new SKColor(0x37, 0x60, 0x92);
        var page = Page(Dated("type=\"column\" minAxisType=\"custom\" manualMin=\"0\""));
        Assert.Equal((blue, blue, SKColors.White, SKColors.White, blue), (page(96 + 6, 12), page(96 + 13, 12), page(96 + 20, 12), page(96 + 34, 12), page(96 + 42, 12)));
        var backwards = Page(Dated("type=\"column\" rightToLeft=\"1\" minAxisType=\"custom\" manualMin=\"0\""));
        Assert.Equal((blue, SKColors.White, blue, blue), (backwards(96 + 6, 12), backwards(96 + 13, 12), backwards(96 + 35, 12), backwards(96 + 42, 12)));
    }

    [Fact]
    public void Sparklines_past_the_limits_are_counted()
    {
        var sheet = new Worksheet("Data");
        sheet.Set(0, 0, new SheetCell("1", CellStyle.Default, IsNumber: true) { Value = 1 });
        var group = new SparklineGroup(SparklineType.Line);
        sheet.Sparklines.Add(new Sparkline(0, 1, group, "A:A"));
        for (var r = 0; r < 200; r++)
            sheet.Sparklines.Add(new Sparkline(r, 2, group, "$A$1:$A$15000"));
        var look = SparklineLook.Of(sheet, null, new CellRange(0, 0, 200, 5), TestContext.Current.CancellationToken);
        Assert.Equal((133, 68), (look.Drawn.Count, look.LeftOut));
    }

    /// <summary>The first page of a sheet with a sparkline over 1, -1, 2 in the second cell of the first row.</summary>
    private Func<double, double, SKColor> SparklinePage(string attributes, string colors = "") =>
        Page(Values(SparklineGroups(Sparkline("Data!A1:A3", "B1"), attributes).Replace("<x14:sparklines>", colors + "<x14:sparklines>", StringComparison.Ordinal), 1, -1, 2));

    [Fact]
    public void Columns_lines_and_wins_are_drawn_in_their_cell()
    {
        // The cell is 48 points wide and about 15 high; blue columns, the one below zero red, the highest green.
        const string colors = "<x14:colorNegative rgb=\"FFFF0000\"/><x14:colorHigh rgb=\"FF00B050\"/>";
        var (blue, red, green) = (new SKColor(0x37, 0x60, 0x92), new SKColor(0xFF, 0, 0), new SKColor(0, 0xB0, 0x50));
        var column = SparklinePage("type=\"column\" negative=\"1\" high=\"1\"", colors);
        Assert.Equal((blue, red, green), (column(48 + 9, 8), column(48 + 24, 11.5), column(48 + 39, 3.5)));
        Assert.Equal((SKColors.White, SKColors.White), (column(48 + 9, 3), column(48 + 24, 4)));
        var backwards = SparklinePage("type=\"column\" high=\"1\" rightToLeft=\"1\"", colors);
        Assert.Equal((green, blue), (backwards(48 + 9, 3.5), backwards(48 + 39, 8)));
        var wins = SparklinePage("type=\"stacked\" negative=\"1\"", colors);
        Assert.Equal((blue, red, blue), (wins(48 + 9, 3.5), wins(48 + 24, 11.5), wins(48 + 39, 3.5)));
        Assert.Equal(SKColors.White, wins(48 + 9, 11.5));

        // In a merged area it takes all of it.
        var merged = Page(Values("<mergeCells count=\"1\"><mergeCell ref=\"B1:C3\"/></mergeCells>" + SparklineGroups(Sparkline("Data!A1:A3", "B1"), "type=\"column\""), 1, 2, 3));
        Assert.Equal((blue, blue, SKColors.White), (merged(48 + 80, 6), merged(48 + 80, 40), merged(48 + 16, 6)));

        static bool Ink(Func<double, double, SKColor> page, double x) => Enumerable.Range(2, 24).Any(y => page(x, y / 2.0) != SKColors.White);
        var line = SparklinePage("");
        Assert.True(Ink(line, 48 + 14) && Ink(line, 48 + 34) && !Ink(line, 48 + 1.5));
        // A gap in a line of points: nothing between the first and the last.
        var gap = Page(Values(SparklineGroups(Sparkline("Data!A1:A9", "B1"), "displayEmptyCellsAs=\"gap\" markers=\"1\"").Replace("<x14:sparklines>", "<x14:colorMarkers rgb=\"FF00B050\"/><x14:sparklines>", StringComparison.Ordinal), 1, 2));
        Assert.True(Ink(gap, 48 + 5) && !Ink(gap, 48 + 30));
    }

    [Fact]
    public void Sparklines_calc_writes_are_drawn()
    {
        var book = OdsReader.Read(Ods("", "<calcext:sparkline-groups><calcext:sparkline-group calcext:type=\"column\" calcext:line-width=\"1pt\" calcext:last=\"true\" calcext:color-series=\"#376092\" calcext:color-last=\"#ff0000\" calcext:min-axis-type=\"custom\" calcext:manual-min=\"0\">" +
            "<calcext:sparklines><calcext:sparkline calcext:cell-address=\"Data.B1\" calcext:data-range=\"Data.A1:Data.A5\"/></calcext:sparklines></calcext:sparkline-group></calcext:sparkline-groups>"));
        var figures = Sparklines(book).Drawn[(0, 1)];
        Assert.Equal("0..5: 1 2 3 4 5", Figures(figures));
        Assert.Equal((SparklineType.Column, "#376092", "#FF0000", null, 1), (figures.Group.Type, figures.Group.Color, figures.Group.Last, figures.Group.First, figures.Group.Weight));
    }

    // ───────────────────────── Seeds of DocumentFuzzTests ─────────────────────────

    /// <summary>A workbook with a formula rule, a data bar, icons and sparklines.</summary>
    internal static string EveryXlsxRule(string folder) => Xlsx(folder, (
        Formatting(Rule("type=\"expression\"", "AND(MOD(ROW(),2)=0,COUNTIF($A$1:$A$5,$A1)=1,LEN(A1)>0,$A1<TODAY())")) +
        Formatting(Rule("type=\"cellIs\" operator=\"between\"", "SUM($A$1:A1)/2", "MAX(A:A)")) + Formatting(Rule("type=\"timePeriod\" timePeriod=\"lastMonth\"")) +
        IconRule("3Arrows", "reverse=\"1\"", "type=\"percent\" val=\"0\"", "type=\"formula\" val=\"$A$2\"", "type=\"percentile\" val=\"67\"") +
        Bar14("gradient=\"0\" border=\"1\"", "<x14:borderColor rgb=\"FF0000FF\"/><x14:negativeFillColor rgb=\"FFFF0000\"/><x14:axisColor rgb=\"FF00FF00\"/>") +
        SparklineGroups(Sparkline("Data!A1:A5", "B1") + Sparkline("Data!A1:A3", "B2"), "type=\"column\" minAxisType=\"group\" displayXAxis=\"1\" high=\"1\"")).Replace("</extLst><extLst>", "", StringComparison.Ordinal)); // one list, as Excel writes it

    internal static string EveryOdsRule(string folder) => Ods(folder, Cell(Map("is-true-formula(MOD([.A1];2)=0)"), Map("cell-content-is-between(2,4)", "Good")), CalcRules);

    internal static string EveryXlsRule(string folder) => Xls(folder, LaterRecords());
}
