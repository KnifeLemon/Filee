// Spreadsheet → spreadsheet: pictures, shapes, text boxes and charts on the sheets. They are kept when the sheet looks
// the same after the way through a file: the printed pages of both are compared, and what the readers read of them.

using System.IO.Compression;
using Filee.Engines.Charts;
using Filee.Engines.Documents;
using Filee.Engines.Office;
using Filee.Engines.Office.Sheets;
using Filee.Engines.Slides;
using SkiaSharp;

namespace Filee.Engines.Tests;

public partial class SheetConversionTests
{
    /// <summary>A sheet with cells of different sizes, one row and one column hidden, and a second sheet with numbers.</summary>
    private static Workbook DrawnBook(params SheetDrawing[] drawings)
    {
        var book = new Workbook();
        var sheet = new Worksheet("Drawn & more") { PageSetup = new SheetPageSetup() }; // A4 in every region
        var data = new Worksheet("Bob's data");
        for (var row = 0; row < 30; row++)
        {
            sheet.Set(row, 0, new SheetCell("Row " + row, CellStyle.Default));
            sheet.RowHeights[row] = 15 + row % 3 * 5;
        }
        sheet.Set(29, 6, new SheetCell("End", CellStyle.Default));
        sheet.ColumnWidths[1] = 14;
        sheet.ColumnWidths[2] = 4;
        sheet.HiddenColumns.Add(3);
        sheet.HiddenRows.Add(4);
        for (var row = 0; row < 5; row++)
        {
            data.Set(row, 0, new SheetCell(row == 0 ? "" : "Q" + row, CellStyle.Default));
            for (var column = 1; column < 4; column++)
                data.Set(row, column, row == 0 ? new SheetCell("Name " + column, CellStyle.Default) : new SheetCell($"{row * column + 1}", CellStyle.Default, IsNumber: true) { Value = row * column + 1 });
        }
        sheet.Drawings.AddRange(drawings);
        book.Sheets.Add(sheet);
        book.Sheets.Add(data);
        return book;
    }

    private static byte[] Quarters(SKEncodedImageFormat format = SKEncodedImageFormat.Png)
    {
        using var bitmap = new SKBitmap(80, 40);
        for (var y = 0; y < 40; y++)
            for (var x = 0; x < 80; x++)
                bitmap.SetPixel(x, y, (x < 40, y < 20) switch { (true, true) => SKColors.Red, (false, true) => SKColors.Green, (true, false) => SKColors.Blue, _ => SKColors.Orange });
        using var data = bitmap.Encode(format, 95);
        return data.ToArray();
    }

    private static SKBitmap Printed(Workbook book)
    {
        using var printed = SheetPrinter.Print(book, new SheetPrintSource("book", "C:\\"), DocumentLimits.Default, Now, null, Cancel);
        return printed.Pages[0].Render(96);
    }

    /// <summary>The share of the printed page's points that are clearly another colour in the other one.</summary>
    private static double Difference(Workbook a, Workbook b)
    {
        using var one = Printed(a);
        using var two = Printed(b);
        return Difference(one, two);
    }

    private static double Difference(SKBitmap one, SKBitmap two)
    {
        Assert.Equal((one.Width, one.Height), (two.Width, two.Height));
        long off = 0, drawn = 0;
        for (var y = 0; y < one.Height; y++)
        {
            for (var x = 0; x < one.Width; x++)
            {
                var (p, q) = (one.GetPixel(x, y), two.GetPixel(x, y));
                if (p.Red + p.Green + p.Blue < 740)
                    drawn++;
                if (Math.Abs(p.Red - q.Red) + Math.Abs(p.Green - q.Green) + Math.Abs(p.Blue - q.Blue) > 120)
                    off++;
            }
        }
        Assert.True(drawn > 100, "nothing is drawn");
        return (double)off / drawn;
    }

    private static ShapeText Words(params ShapeParagraph[] paragraphs) => new(paragraphs) { Font = new CellStyle { FontName = "Arial", FontSize = 9, Color = "#203040" }, Anchor = CellVerticalAlign.Top };

    private static ShapeParagraph Line(string text, CellAlign align = CellAlign.Left) => new([new CellRun(text)], align);

    private static SheetDrawing[] Kind(string kind) => kind switch
    {
        "picture" => [new SheetPicture(Quarters(), 1, 1, 5, 3, 120, 60) { Name = "Logo", Description = "Four \"colours\" & more" }],
        "jpeg, moving with its cells" => [new SheetPicture(Quarters(SKEncodedImageFormat.Jpeg), 1, 1, 5, 3, 0, 0) { To = (6, 4, 10, 4) }],
        "cropped" => [new SheetPicture(Quarters(), 1, 1, 5, 3, 120, 60) { Crop = (0.25, 0, 0, 0.5) }],
        "turned" => [new SheetPicture(Quarters(), 3, 1, 5, 3, 120, 60) { Rotation = 30, Size = (120, 60) }],
        "on its side" => [new SheetPicture(Quarters(), 2, 1, 5, 3, 60, 120) { Rotation = 90, Size = (120, 60) }],
        "mirrored" => [new SheetPicture(Quarters(), 1, 1, 5, 3, 120, 60) { FlipH = true, FlipV = true }],
        "shapes" =>
        [
            new SheetShape("roundRect", 1, 1, 5, 3, 90, 40) { Fill = SKColors.Gold, Line = SKColors.Navy, LineWidth = 2, Adjust = new Dictionary<string, string> { ["adj"] = "val 40000" } },
            new SheetShape("rightArrow", 5, 1, 5, 3, 0, 0) { Fill = SKColors.Teal, To = (8, 4, 20, 2) },
            new SheetShape("ellipse", 9, 1, 5, 3, 60, 60) { Line = SKColors.Red, LineWidth = 1.5, Dash = [4, 3] },
            new SheetShape("star5", 14, 1, 5, 3, 60, 60) { Fill = new SKColor(0, 128, 0, 128), Rotation = 20, Size = (60, 60) },
        ],
        "a gradient" => [new SheetShape("rect", 1, 1, 5, 3, 120, 60) { Fill = SKColors.Purple, Gradient = new GradientFill([new GradientStop(0, SKColors.Red), new GradientStop(1, SKColors.Blue)], GradientShape.Linear, 0, false, SKRect.Empty) }],
        "a picture in a shape" => [new SheetShape("ellipse", 1, 1, 5, 3, 120, 60) { Line = SKColors.Black, Picture = new PictureFill(new SlideImage(Quarters()), SKRect.Empty, SKRect.Empty) }],
        "lines" =>
        [
            new SheetShape("line", 1, 1, 5, 3, 120, 60) { Line = SKColors.Red, LineWidth = 2, Tail = new LineEnd(LineEndKind.Triangle) },
            new SheetShape("line", 6, 1, 5, 3, 120, 60) { Line = SKColors.Blue, LineWidth = 2, FlipH = true, Head = new LineEnd(LineEndKind.Oval) },
        ],
        "an outline of its own" =>
        [
            new SheetShape("rect", 1, 1, 5, 3, 120, 60)
            {
                Fill = SKColors.Orange, Line = SKColors.Black,
                Geometry = (w, h) =>
                {
                    var path = new SKPath();
                    path.MoveTo(0, (float)h);
                    path.LineTo((float)w / 2, 0);
                    path.CubicTo((float)w, 0, (float)w, (float)h, (float)w * 0.75f, (float)h);
                    path.Close();
                    return new GeometryResult([new SlidePath(path)], null);
                },
            },
        ],
        "a group's members" =>
        [
            new SheetShape("rect", 1, 1, 5, 3, 200, 100) { Fill = SKColors.Pink, Part = (0, 0, 0.4, 0.5) },
            new SheetShape("ellipse", 1, 1, 5, 3, 200, 100) { Fill = SKColors.Green, Part = (0.5, 0.5, 1, 1) },
        ],
        "text" =>
        [
            new SheetShape("rect", 1, 1, 5, 3, 170, 130)
            {
                Fill = SKColors.White, Line = SKColors.Gray,
                Text = Words(Line("Left <text> & more"), Line("Middle", CellAlign.Center),
                    new ShapeParagraph([new CellRun("big ") { FontSize = 14, Bold = true, Color = "#FF0000" }, new CellRun("and small\nsecond line") { Italic = true }], CellAlign.Right),
                    Line("Bullet") with { Bullet = new CellRun("•"), Left = 14, Indent = -14 },
                    Line("Three") with { Bullet = new CellRun("3."), Left = 14, Indent = -14 }, Line("Four") with { Bullet = new CellRun("4."), Left = 14, Indent = -14 }),
            },
        ],
        "text up" => [new SheetShape("rect", 1, 1, 5, 3, 40, 120) { Line = SKColors.Gray, Text = Words(Line("Going up")) with { Flow = ShapeTextFlow.Up, Insets = (2, 2, 2, 2) } }],
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static TheoryData<string, string> Kinds()
    {
        var data = new TheoryData<string, string>();
        foreach (var kind in new[] { "picture", "jpeg, moving with its cells", "cropped", "turned", "on its side", "mirrored", "shapes", "a gradient", "a picture in a shape", "lines", "an outline of its own", "a group's members", "text", "text up" })
        {
            data.Add(kind, "xlsx");
            data.Add(kind, "ods");
            data.Add(kind, "xls");
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Drawings_look_the_same(string kind, string format)
    {
        var book = DrawnBook(Kind(kind));
        var path = Save(book, format);
        var back = ReadWhole(path);

        Assert.Equal(book.Sheets[0].Drawings.Select(d => d.GetType()), back.Sheets[0].Drawings.Select(d => d.GetType()));
        // TXO has one alignment for the whole text, and neither indents nor bullets.
        Assert.Equal(kind == "text" && format == "xls" ? ["notice.sheets_left_out.shape_details"] : [], SpreadsheetConverter.NotKept(book, format, 0)?.Parts.Select(p => p.Key) ?? []);
        Assert.Null(SpreadsheetConverter.NotKept(back, format, 0));
        if (kind == "text" && format == "xls")
        {
            Assert.Equal(["Left <text> & more", "Middle", "big and small", "second line", "• Bullet", "3. Three", "4. Four"],
                Assert.IsType<SheetShape>(back.Sheets[0].Drawings[0]).Text!.Paragraphs.Select(p => string.Concat(p.Runs.Select(run => run.Text))));
            return;
        }
        var difference = Difference(book, back);
        if (difference >= 0.02)
        {
            foreach (var (one, end) in new[] { (book, "a"), (back, "b") })
            {
                using var bitmap = Printed(one);
                Keep(bitmap, $"{kind} {format} {end}");
            }
        }
        Assert.True(difference < 0.02, $"{difference:P1} of the page is another");
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("ods")]
    [InlineData("xls")]
    public void Names_marks_and_what_is_not_shown_are_kept(string format)
    {
        var book = DrawnBook(
            new SheetPicture(Quarters(), 1, 1, 5, 3, 120, 60) { Name = "Logo", Description = "Four \"colours\" & more" },
            new SheetShape("line", 6, 1, 5, 3, 120, 60) { Line = SKColors.Red, LineWidth = 2, Head = new LineEnd(LineEndKind.Oval), Tail = new LineEnd(LineEndKind.Stealth) },
            new SheetShape("rect", 9, 1, 5, 3, 120, 60) { Fill = SKColors.Red, Hidden = true, Name = "Hidden" },
            new SheetShape("rect", 12, 1, 5, 3, 120, 60) { Fill = SKColors.Red, NotPrinted = true, Name = "On screen" });
        var path = Save(book, format);

        var back = ReadWhole(path).Sheets[0].Drawings;

        Assert.Equal(("Logo", "Four \"colours\" & more"), (back[0].Name, back[0].Description));
        var line = Assert.IsType<SheetShape>(back[1]);
        Assert.Equal((LineEndKind.Oval, LineEndKind.Stealth), (line.Head.Kind, line.Tail.Kind));
        Assert.Equal((true, false, "Hidden"), (back[2].Hidden, back[2].NotPrinted, back[2].Name));
        Assert.Equal((false, true, "On screen"), (back[3].Hidden, back[3].NotPrinted, back[3].Name));
        // The printer sees neither.
        Assert.Equal(2, Read(path).Sheets[0].Drawings.Count);
    }

    // ───────────────────────── Charts ─────────────────────────

    /// <summary>A chart as ChartReader reads it: columns and a line over the numbers of the second sheet.</summary>
    private static Chart ChartOf(bool cells, string kind, string extra = "")
    {
        var source = ChartReader.Read(System.Xml.Linq.XElement.Parse(
            $"<c:chartSpace {ChartBuilder.Namespaces}><c:chart><c:autoTitleDeleted val=\"1\"/><c:plotArea><c:layout/>" +
            (kind == "scatter"
                ? $"<c:scatterChart><c:scatterStyle val=\"lineMarker\"/><c:varyColors val=\"0\"/>{Points(0, 2)}{Points(1, 3)}<c:axId val=\"1\"/><c:axId val=\"2\"/></c:scatterChart>" +
                  "<c:valAx><c:axId val=\"1\"/><c:scaling/><c:delete val=\"0\"/><c:axPos val=\"b\"/><c:crossAx val=\"2\"/></c:valAx>"
                : ChartBuilder.Bars(Bars(0, 1) + Bars(1, 2)) + "<c:catAx><c:axId val=\"1\"/><c:scaling/><c:delete val=\"0\"/><c:axPos val=\"b\"/><c:crossAx val=\"2\"/></c:catAx>") +
            "<c:valAx><c:axId val=\"2\"/><c:scaling/><c:delete val=\"0\"/><c:axPos val=\"l\"/><c:crossAx val=\"1\"/></c:valAx></c:plotArea><c:legend><c:legendPos val=\"r\"/></c:legend><c:plotVisOnly val=\"1\"/></c:chart></c:chartSpace>"), DrawingColors.FromTheme(null));
        Assert.NotNull(source.Chart);
        return source.Chart;

        string Name(int column) => cells ? $"<c:tx><c:strRef><c:f>'Bob''s data'!${(char)('A' + column)}$1</c:f><c:strCache><c:ptCount val=\"1\"/><c:pt idx=\"0\"><c:v>Name {column}</c:v></c:pt></c:strCache></c:strRef></c:tx>" : $"<c:tx><c:v>Name {column}</c:v></c:tx>";
        string Values(int column) => (cells ? $"<c:numRef><c:f>'Bob''s data'!${(char)('A' + column)}$2:${(char)('A' + column)}$5</c:f><c:numCache>" : "<c:numLit>")
            + "<c:formatCode>General</c:formatCode><c:ptCount val=\"4\"/>" + string.Concat(Enumerable.Range(1, 4).Select(row => $"<c:pt idx=\"{row - 1}\"><c:v>{row * column + 1}</c:v></c:pt>")) + (cells ? "</c:numCache></c:numRef>" : "</c:numLit>");
        string Labels() => (cells ? "<c:strRef><c:f>'Bob''s data'!$A$2:$A$5</c:f><c:strCache>" : "<c:strLit>")
            + "<c:ptCount val=\"4\"/>" + string.Concat(Enumerable.Range(1, 4).Select(row => $"<c:pt idx=\"{row - 1}\"><c:v>Q{row}</c:v></c:pt>")) + (cells ? "</c:strCache></c:strRef>" : "</c:strLit>");
        string Bars(int index, int column) => $"<c:ser><c:idx val=\"{index}\"/><c:order val=\"{index}\"/>{Name(column)}<c:invertIfNegative val=\"0\"/>{extra}<c:cat>{Labels()}</c:cat><c:val>{Values(column)}</c:val></c:ser>";
        string Points(int index, int column) => $"<c:ser><c:idx val=\"{index}\"/><c:order val=\"{index}\"/>{Name(column)}<c:xVal>{Values(1)}</c:xVal><c:yVal>{Values(column)}</c:yVal><c:smooth val=\"0\"/></c:ser>";
    }

    [Theory]
    [InlineData("bars", true, "xlsx")]
    [InlineData("bars", true, "ods")]
    [InlineData("bars", false, "xlsx")]
    [InlineData("bars", false, "ods")]
    [InlineData("scatter", true, "xlsx")]
    [InlineData("scatter", true, "ods")]
    public void Charts_follow_the_cells_they_followed(string kind, bool cells, string format)
    {
        var chart = ChartOf(cells, kind);
        var book = DrawnBook(new SheetChart(chart, 1, 1, 5, 3, 260, 160) { Name = "Sales" });
        var back = ReadWhole(Save(book, format));

        Assert.Null(SpreadsheetConverter.NotKept(book, format, 0));
        var read = Assert.IsType<SheetChart>(Assert.Single(back.Sheets[0].Drawings));
        Assert.Equal("Sales", read.Name);
        Assert.Equal(chart.Plots[0].Kind, read.Chart.Plots[0].Kind);
        Assert.Equal(chart.Plots[0].Series.Select(s => s.Cells), read.Chart.Plots[0].Series.Select(s => s.Cells));
        Assert.Equal(cells, chart.Plots[0].Series[0].Cells is not null);
        Assert.Equal(chart.Plots[0].Series.Select(s => s.Name), read.Chart.Plots[0].Series.Select(s => s.Name));
        Assert.Equal(chart.Plots[0].Series.SelectMany(s => s.Values), read.Chart.Plots[0].Series.SelectMany(s => s.Values));
        Assert.True(Difference(book, back) < 0.05);
    }

    [Fact]
    public void Trendlines_and_error_bars_stay_in_ods_and_lengths_by_point_keep_the_values_with_them()
    {
        // One length for all: the chart still follows its cells.
        var chart = ChartOf(true, "bars", ChartBuilder.Trendline("linear") + ChartBuilder.ErrorBars("fixedVal", 0.5));
        var book = DrawnBook(new SheetChart(chart, 1, 1, 5, 3, 260, 160));
        var back = ReadWhole(Save(book, "ods"));
        Assert.Null(SpreadsheetConverter.NotKept(book, "ods", 0));
        var series = Assert.IsType<SheetChart>(Assert.Single(back.Sheets[0].Drawings)).Chart.Plots[0].Series[0];
        Assert.NotNull(series.Cells?.Values);
        Assert.Equal(TrendKind.Linear, Assert.Single(series.Trendlines).Kind);
        Assert.Equal([0.5], Assert.Single(series.ErrorBars).PlusValues!);
        // It looks the same but for the trendline's entry in the legend, which Office has and Filee doesn't read from ODF.
        book = DrawnBook(new SheetChart(ChartOf(true, "bars", ChartBuilder.ErrorBars("fixedVal", 0.5)), 1, 1, 5, 3, 260, 160));
        Assert.True(Difference(book, ReadWhole(Save(book, "ods"))) < 0.05);

        // Lengths by point have no cells of a sheet: the chart holds all its values, and the notice says so.
        static string Lengths(string side) => $"<c:{side}><c:numLit><c:ptCount val=\"4\"/>" + string.Concat(Enumerable.Range(0, 4).Select(i => $"<c:pt idx=\"{i}\"><c:v>{i + 1}</c:v></c:pt>")) + $"</c:numLit></c:{side}>";
        chart = ChartOf(true, "bars", ChartBuilder.ErrorBars("cust", extra: Lengths("plus") + Lengths("minus")));
        book = DrawnBook(new SheetChart(chart, 1, 1, 5, 3, 260, 160));
        back = ReadWhole(Save(book, "ods"));
        Assert.Equal([new("notice.sheets_left_out.charts_copied", 1)], SpreadsheetConverter.NotKept(book, "ods", 0)!.Parts);
        series = Assert.IsType<SheetChart>(Assert.Single(back.Sheets[0].Drawings)).Chart.Plots[0].Series[0];
        Assert.Equal([1, 2, 3, 4], Assert.Single(series.ErrorBars).PlusValues!);
        Assert.Equal([2, 3, 4, 5], series.Values);
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("ods")]
    public void A_chart_of_cells_that_are_not_there_keeps_its_values(string format)
    {
        var chart = ChartOf(true, "bars");
        var book = DrawnBook(new SheetChart(chart, 1, 1, 5, 3, 260, 160));
        book.Sheets.RemoveAt(1);

        var back = ReadWhole(Save(book, format));

        Assert.Equal([new("notice.sheets_left_out.charts_copied", 1)], SpreadsheetConverter.NotKept(book, format, 0)!.Parts);
        var read = Assert.IsType<SheetChart>(Assert.Single(back.Sheets[0].Drawings)).Chart;
        Assert.All(read.Plots[0].Series, s => Assert.Null(s.Cells?.Values));
        Assert.Equal([2, 3, 4, 5], read.Plots[0].Series[0].Values);
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("ods")]
    [InlineData("xls")]
    public void Drawings_lie_over_each_other_as_they_did(string format)
    {
        var book = DrawnBook(
            new SheetShape("rect", 9, 1, 0, 0, 90, 90) { Fill = SKColors.Red, Name = "back" },
            new SheetChart(ChartOf(true, "bars"), 5, 1, 0, 0, 200, 140) { Name = "middle" },
            new SheetPicture(Quarters(), 1, 1, 0, 0, 90, 190) { Name = "front" });
        Assert.Equal(["back", "middle", "front"], ReadWhole(Save(book, format)).Sheets[0].Drawings.Select(d => d.Name));
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("ods")]
    [InlineData("xls")]
    public void Drawings_with_broken_numbers_or_contents_do_no_harm(string format)
    {
        double[] odd = [double.NaN, double.PositiveInfinity, double.NegativeInfinity, -1e300, 1e300, 0, -5];
        var drawings = odd.SelectMany(n => new SheetDrawing[]
        {
            new SheetPicture(Quarters(), 1, 1, n, n, n, n),
            new SheetShape("rect", 1, 1, 0, 0, n, 20) { Fill = SKColors.Red, Line = SKColors.Red, LineWidth = n, Rotation = n, Text = Words(Line("x")) with { Insets = (n, n, n, n) } },
            new SheetShape("nothing", SheetPagination.MaxRow, SheetPagination.MaxColumn, n, 0, 10, 10) { Fill = SKColors.Red, To = (SheetPagination.MaxRow, SheetPagination.MaxColumn, n, n) },
        }).ToArray();
        var book = DrawnBook([.. drawings, new SheetPicture([1, 2, 3], 1, 1, 0, 0, 10, 10), new SheetShape("rect", 1, 1, 0, 0, 10, 10) { Fill = SKColors.Red, Name = "a\u0001\uD800b" }]);
        var back = ReadWhole(Save(book, format));
        Assert.NotEmpty(back.Sheets[0].Drawings);
        Assert.Contains(SpreadsheetConverter.NotKept(book, format, 0)!.Parts, p => p.Key == "notice.renderer_left_out.pictures");
    }
}
