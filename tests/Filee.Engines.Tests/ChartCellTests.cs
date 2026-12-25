using Filee.Core.Conversion;
using Filee.Engines.Charts;
using Filee.Engines.Documents;
using Filee.Engines.Office.Sheets;

namespace Filee.Engines.Tests;

/// <summary>Charts written without the values of their references, as programs other than Excel do: filled from the cells.</summary>
public sealed class ChartCellTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Xdr = "xmlns:xdr=\"http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";
    private const string GraphicUri = "http://schemas.openxmlformats.org/drawingml/2006/chart";

    private const string Frame =
        "<xdr:twoCellAnchor><xdr:from><xdr:col>5</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>1</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:from>" +
        "<xdr:to><xdr:col>9</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>19</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:to>" +
        "<xdr:graphicFrame macro=\"\"><xdr:nvGraphicFramePr><xdr:cNvPr id=\"2\" name=\"Chart 1\"/><xdr:cNvGraphicFramePr/></xdr:nvGraphicFramePr>" +
        "<xdr:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"0\" cy=\"0\"/></xdr:xfrm><a:graphic><a:graphicData uri=\"" + GraphicUri + "\">" +
        "<c:chart xmlns:c=\"" + GraphicUri + "\" r:id=\"rIdC\"/></a:graphicData></a:graphic></xdr:graphicFrame><xdr:clientData/></xdr:twoCellAnchor>";

    private static string Bars(string name, string categories, string values, string extra = "") => ChartBuilder.Chart(
        ChartBuilder.Bars($"<c:ser><c:idx val=\"0\"/><c:order val=\"0\"/><c:tx><c:strRef><c:f>{name}</c:f></c:strRef></c:tx>" +
            $"<c:cat><c:numRef><c:f>{categories}</c:f></c:numRef></c:cat><c:val><c:numRef><c:f>{values}</c:f></c:numRef></c:val></c:ser>"),
        ChartBuilder.Axes(), extra: extra);

    /// <summary>"Data" with quarters in A2:A5 (halves in E2:E5) and sales in B2:B5 under a heading, and the sheet the chart is on.</summary>
    private static XlsxBuilder Book(string chart, bool hidden = false, string attributes = "")
    {
        var book = new XlsxBuilder();
        string[] rows =
        [
            XlsxBuilder.Row(1, book.Text("A1", "Quarter"), book.Text("B1", "Sales")),
            XlsxBuilder.Row(2, book.Text("A2", "Q1"), XlsxBuilder.Number("B2", 0.1, XlsxBuilder.Percent), book.Text("E2", "First")),
            XlsxBuilder.Row(3, book.Text("A3", "Q2"), XlsxBuilder.Number("B3", 0.3, XlsxBuilder.Percent)).Replace("<row ", $"<row {attributes} ", StringComparison.Ordinal),
            XlsxBuilder.Row(4, book.Text("A4", "Q3"), book.Text("B4", "none"), book.Text("E4", "Second")),
            XlsxBuilder.Row(5, book.Text("A5", "Q4")),
        ];
        book.Sheet("Report", XlsxBuilder.Row(1, book.Text("A1", "Report")), after: "<drawing r:id=\"rIdD\"/>");
        book.Sheet("My data", string.Concat(rows), hidden: hidden);
        book.SheetRelationships[1] = [("rIdD", "drawing", "../drawings/drawing1.xml")];
        book.Parts["xl/drawings/drawing1.xml"] = $"<xdr:wsDr {Xdr}>{Frame}</xdr:wsDr>";
        book.Parts["xl/drawings/_rels/drawing1.xml.rels"] = OpcWriter.Relationships([("rIdC", "chart", "../charts/chart1.xml")]);
        book.Parts["xl/charts/chart1.xml"] = chart;
        return book;
    }

    private Chart Read(XlsxBuilder book) =>
        Assert.IsType<SheetChart>(Assert.Single(XlsxReader.Read(book.Save(Path.Combine(fx.NewFolder(), "book.xlsx"))).Sheets[0].Drawings)).Chart;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_chart_without_values_takes_them_from_the_cells_also_of_a_hidden_sheet(bool hidden)
    {
        var series = Assert.Single(Read(Book(Bars("'My data'!$B$1", "'My data'!$A$2:$A$5", "'My data'!$B$2:$B$5"), hidden)).Plots[0].Series);

        Assert.Equal("Sales", series.Name);
        Assert.Equal(["Q1", "Q2", "Q3", "Q4"], series.Categories);
        // A text counts as 0, an empty cell is a gap.
        Assert.Equal([0.1, 0.3, 0, null], series.Values);
        Assert.Equal("0.0%", series.Format);
    }

    [Fact]
    public void Whole_columns_end_with_the_sheets_cells_and_hidden_rows_are_left_out()
    {
        var chart = Bars("'My data'!$B$1", "'My data'!$A:$A", "'My data'!$B:$B", "<c:plotVisOnly val=\"1\"/>");
        Assert.Equal([0, 0.1, 0.3, 0, null], Read(Book(chart)).Plots[0].Series[0].Values);
        var shown = Read(Book(chart, attributes: "hidden=\"1\"")).Plots[0].Series[0];
        Assert.Equal([0, 0.1, 0, null], shown.Values);
        Assert.Equal(["Quarter", "Q1", "Q3", "Q4"], shown.Categories);
        Assert.Equal([0, 0.1, 0.3, 0, null], Read(Book(chart.Replace("plotVisOnly val=\"1\"", "plotVisOnly val=\"0\"", StringComparison.Ordinal), attributes: "hidden=\"1\"")).Plots[0].Series[0].Values);
    }

    [Fact]
    public void Categories_of_several_columns_are_levels()
    {
        var series = Read(Book(Bars("'My data'!$B$1", "'My data'!$D$2:$E$5", "'My data'!$B$2:$B$5"))).Plots[0].Series[0];
        Assert.Equal(["First", null, "Second", null], series.Categories);
        Assert.Equal([null, null, null, null], Assert.Single(series.CategoryLevels!));
    }

    [Fact]
    public void Values_the_file_has_are_kept_and_cells_the_workbook_doesnt_have_stay_out()
    {
        // The cells changed after the chart was saved: what was saved is what is drawn, as without the workbook.
        var saved = ChartBuilder.Chart(ChartBuilder.Bars(ChartBuilder.Series(0, "Saved", ["a", "b"], [7, 8])), ChartBuilder.Axes());
        Assert.Equal([7, 8], Read(Book(saved)).Plots[0].Series[0].Values);

        var elsewhere = Read(Book(Bars("[1]Other!$B$1", "[1]Other!$A$2:$A$5", "Missing!$B$2:$B$5"))).Plots[0].Series[0];
        Assert.Empty(elsewhere.Values);
        Assert.Null(elsewhere.Name);
    }

    [Fact]
    public void Too_many_cells_are_refused()
    {
        var path = Book(Bars("'My data'!$B$1", "'My data'!$A$2:$A$5", "'My data'!$A$1:$Z$1000000")).Save(Path.Combine(fx.NewFolder(), "book.xlsx"));
        Assert.Equal(DocumentLimits.ErrorKey, Assert.Throws<ConversionRefusedException>(() => XlsxReader.Read(path)).ErrorKey);
    }

    [Fact]
    public void A_chart_sheet_without_values_is_filled_too()
    {
        var book = ChartTests.ChartSheetBook(Bars("Data!$A$1", "Data!$A$1:$A$1", "Data!$A$1:$A$1"));
        var read = XlsxReader.Read(book.Save(Path.Combine(fx.NewFolder(), "book.xlsx")));
        Assert.Equal("Sales", Assert.Single(read.ChartSheets).Sheet.Chart!.Plots[0].Series[0].Name);
    }
}
