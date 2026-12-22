// Conditional formats and sparklines on the printed sheet (ConditionalFormatting, SheetPageRenderer) and what of them is
// named as left out (SheetCapabilities, SheetPrintConverter), in workbooks written here in code.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Office;
using Filee.Engines.Office.Sheets;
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
}
