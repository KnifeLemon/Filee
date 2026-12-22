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
    private string Xlsx(string after)
    {
        var book = new XlsxBuilder { Styles = Styles };
        book.Sheet("Data", string.Concat(Enumerable.Range(1, 5).Select(r => Row(r, Number($"A{r}", r)))), after: after);
        return book.Save(Path.Combine(fx.NewFolder(), "book.xlsx"));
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
    private string Ods(string automaticStyles, string extensions = "") => OdsBuilder.Save(Path.Combine(fx.NewFolder(), "book.ods"),
        automaticStyles, "<table:table table:name=\"Data\"><table:table-column/>" + string.Concat(Enumerable.Range(1, 5).Select(r =>
            $"<table:table-row><table:table-cell table:style-name=\"ce1\" office:value-type=\"float\" office:value=\"{r}\"><text:p>{r}</text:p></table:table-cell></table:table-row>")) +
        extensions + "</table:table>",
        styles: "<style:style style:name=\"Bad\" style:family=\"table-cell\"><style:table-cell-properties fo:background-color=\"#ff0000\"/></style:style>");

    /// <summary>An XLS sheet with 1 to 5 in A1:A5 and <paramref name="records"/> behind the cells.</summary>
    private string Xls(params (int Id, byte[] Data)[] records)
    {
        var book = new XlsBuilder();
        var sheet = book.Sheet("Data");
        for (var r = 0; r < 5; r++)
            sheet.Number(r, 0, r + 1);
        sheet.After(records);
        return book.Save(Path.Combine(fx.NewFolder(), "book.xls"));
    }

    /// <summary>CONDFMT: <paramref name="rules"/> rules for one range.</summary>
    private static (int, byte[]) CondFmt(int rules, int top, int left, int bottom, int right) =>
        (0x01B0, [.. XlsBuilder.U16(rules), .. XlsBuilder.U16(2), .. Ref(top, left, bottom, right), .. XlsBuilder.U16(1), .. Ref(top, left, bottom, right)]);

    private static byte[] Ref(int top, int left, int bottom, int right) =>
        [.. XlsBuilder.U16(top), .. XlsBuilder.U16(bottom), .. XlsBuilder.U16(left), .. XlsBuilder.U16(right)];

    [Fact]
    public void Conditions_of_open_document_and_excel_97_files_are_found()
    {
        const string map = "<style:style style:name=\"ce1\" style:family=\"table-cell\"><style:map style:condition=\"cell-content()&gt;3\" style:apply-style-name=\"Bad\"/></style:style>";
        Assert.Equal(new SheetLeftOut(1, 0), Check(Ods(map)));
        Assert.Equal(new SheetLeftOut(2, 1), Check(Ods(map,
            "<calcext:conditional-formats><calcext:conditional-format calcext:target-range-address=\"Data.A1:Data.A5\"><calcext:condition calcext:apply-style-name=\"Bad\" calcext:value=\"&gt;3\" calcext:base-cell-address=\"Data.A1\"/>" +
            "<calcext:data-bar/></calcext:conditional-format></calcext:conditional-formats>" +
            "<calcext:sparkline-groups><calcext:sparkline-group><calcext:sparklines><calcext:sparkline calcext:cell-address=\"Data.A5\" calcext:data-range=\"Data.A1:Data.A4\"/></calcext:sparklines></calcext:sparkline-group></calcext:sparkline-groups>")));
        Assert.Equal(new SheetLeftOut(1, 0), Check(Xls(CondFmt(1, 0, 0, 4, 0), (0x01B1, new byte[12]))));
        Assert.Equal(default, Check(Xls(CondFmt(1, 50, 0, 60, 0), (0x01B1, new byte[12]))));
    }

    [Fact]
    public void Sparklines_are_counted_on_the_printed_cells()
    {
        var path = Xlsx(SparklineGroups("<x14:sparkline><xm:f>Data!A1:A4</xm:f><xm:sqref>A5</xm:sqref></x14:sparkline><x14:sparkline><xm:f>Data!A1:A4</xm:f><xm:sqref>Z90</xm:sqref></x14:sparkline>"));
        Assert.Equal(new SheetLeftOut(0, 1), Check(path));
    }

    // ───────────────────────── Data bars and icon sets ─────────────────────────

    /// <summary>The first sheet of a workbook with <paramref name="values"/> down column A and <paramref name="after"/> behind the cells.</summary>
    private Workbook Values(string after, params double[] values)
    {
        var book = new XlsxBuilder { Styles = Styles };
        book.Sheet("Data", string.Concat(values.Select((v, i) => Row(i + 1, Number($"A{i + 1}", v)))), after: after);
        return XlsxReader.Read(book.Save(Path.Combine(fx.NewFolder(), "book.xlsx")));
    }

    private static ConditionalLook Look(Workbook book) => ConditionalFormatting.Evaluate(book.Sheets[0], new CellRange(0, 0, 30, 5));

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
        var look = ConditionalFormatting.Evaluate(book.Sheets[0], new CellRange(0, 0, 1, 0));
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
        Assert.Equal(100 - 2_000_000 / 30_000, ConditionalFormatting.Evaluate(sheet, new CellRange(0, 0, 29_999, 0)).LeftOut);
    }
}
