// Pictures that are a cell's value (#2408): Excel's Place in Cell and IMAGE() (rich values, [MS-XLSX]) and WPS's DISPIMG.
// The packages are written here from the specification and from what WPS documents write; none comes from Excel or WPS.

using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Documents;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Office.Sheets;
using SkiaSharp;
using UglyToad.PdfPig;
using static Filee.Engines.Tests.XlsxBuilder;

namespace Filee.Engines.Tests;

public sealed class CellPictureTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
    private const string Rich = "http://schemas.microsoft.com/office/spreadsheetml/2017/richdata";

    /// <summary>A cell Excel gave a rich value: #VALUE! for older readers, and the value metadata record.</summary>
    private static string RichCell(string reference, int metadata, string formula = "", int style = 0) =>
        $"<c r=\"{reference}\" s=\"{style}\" t=\"e\" vm=\"{metadata}\">{formula}<v>#VALUE!</v></c>";

    private static string WpsCell(string reference, string id, string value = "=DISPIMG(&quot;{0}&quot;,1)") =>
        $"<c r=\"{reference}\" t=\"str\"><f>_xlfn.DISPIMG(\"{id}\",1)</f><v>{string.Format(System.Globalization.CultureInfo.InvariantCulture, value, id)}</v></c>";

    private static string TallRow(int number, double height, params string[] cells) =>
        $"<row r=\"{number}\" ht=\"{height.ToString(System.Globalization.CultureInfo.InvariantCulture)}\" customHeight=\"1\">{string.Concat(cells)}</row>";

    private static byte[] Png(SKColor color, int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static string Relationships(params (string Id, string Type, string Target)[] all) =>
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
        string.Concat(all.Select(r => $"<Relationship Id=\"{r.Id}\" Type=\"{r.Type}\" Target=\"{r.Target}\"{(r.Target.StartsWith("https:", StringComparison.Ordinal) ? " TargetMode=\"External\"" : "")}/>")) +
        "</Relationships>";

    private static string WorkbookRelationships(params (string Id, string Type, string Target)[] more) =>
        Relationships([("rId1", Office + "worksheet", "worksheets/sheet1.xml"), ("rIdS", Office + "sharedStrings", "sharedStrings.xml"),
            ("rIdT", Office + "styles", "styles.xml"), .. more]);

    /// <summary>
    /// A workbook whose value metadata records 1, 2, ... are the rich values <paramref name="values"/> in order; the record
    /// before them in the future metadata is one nothing uses, so the two indexes differ.
    /// </summary>
    private static XlsxBuilder RichBook(string rows, string[] values, string before = "", string after = "", string structures =
        "<s t=\"_localImage\"><k n=\"_rvRel:LocalImageIdentifier\" t=\"i\"/><k n=\"CalcOrigin\" t=\"i\"/></s>" +
        "<s t=\"_webimage\"><k n=\"WebImageIdentifier\" t=\"i\"/><k n=\"CalcOrigin\" t=\"i\"/><k n=\"ImageSizing\" t=\"i\"/><k n=\"ImageHeight\"/><k n=\"ImageWidth\"/></s>" +
        "<s t=\"_error\"><k n=\"errorType\" t=\"i\"/></s>")
    {
        var book = new XlsxBuilder();
        book.Sheet("Data", rows, before, after);
        book.Parts["xl/_rels/workbook.xml.rels"] = WorkbookRelationships(
            ("rIdM", Office + "sheetMetadata", "metadata.xml"),
            ("rIdV", "http://schemas.microsoft.com/office/2017/06/relationships/rdRichValue", "richData/rdrichvalue.xml"),
            ("rIdK", "http://schemas.microsoft.com/office/2017/06/relationships/rdRichValueStructure", "richData/rdrichvaluestructure.xml"),
            ("rIdL", "http://schemas.microsoft.com/office/2022/10/relationships/richValueRel", "richData/richValueRel.xml"),
            ("rIdW", "http://schemas.microsoft.com/office/2020/07/relationships/rdRichValueWebImage", "richData/rdRichValueWebImage.xml"));
        string Block(int value) => $"<bk><extLst><ext uri=\"{{3e2802c4-a4d2-4d8b-9148-e3be6c30e623}}\"><xlrd:rvb i=\"{value}\"/></ext></extLst></bk>";
        book.Parts["xl/metadata.xml"] = $"<metadata xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:xlrd=\"{Rich}\">" +
            "<metadataTypes count=\"2\"><metadataType name=\"XLDAPR\"/><metadataType name=\"XLRICHVALUE\"/></metadataTypes>" +
            "<futureMetadata name=\"XLDAPR\" count=\"1\"><bk/></futureMetadata>" +
            $"<futureMetadata name=\"XLRICHVALUE\" count=\"{values.Length + 1}\">{Block(999)}{string.Concat(values.Select((_, i) => Block(i)))}</futureMetadata>" +
            $"<valueMetadata count=\"{values.Length}\">{string.Concat(values.Select((_, i) => $"<bk><rc t=\"2\" v=\"{i + 1}\"/></bk>"))}</valueMetadata></metadata>";
        book.Parts["xl/richData/rdrichvalue.xml"] = $"<rvData xmlns=\"{Rich}\" count=\"{values.Length}\">{string.Concat(values)}</rvData>";
        book.Parts["xl/richData/rdrichvaluestructure.xml"] = $"<rvStructures xmlns=\"{Rich}\">{structures}</rvStructures>";
        book.Parts["xl/richData/richValueRel.xml"] =
            "<richValueRels xmlns=\"http://schemas.microsoft.com/office/spreadsheetml/2022/richvaluerel\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><rel r:id=\"rId1\"/><rel r:id=\"rId2\"/></richValueRels>";
        book.Parts["xl/richData/_rels/richValueRel.xml.rels"] = Relationships(("rId1", Office + "image", "../media/image1.png"), ("rId2", Office + "image", "../media/image2.png"));
        book.Parts["xl/richData/rdRichValueWebImage.xml"] =
            "<webImagesSrd xmlns=\"http://schemas.microsoft.com/office/spreadsheetml/2020/richdatawebimage\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
            "<webImageSrd><address r:id=\"rId1\"/><blip r:id=\"rId2\"/></webImageSrd><webImageSrd><address r:id=\"rId1\"/></webImageSrd></webImagesSrd>";
        book.Parts["xl/richData/_rels/rdRichValueWebImage.xml.rels"] = Relationships(("rId1", Office + "hyperlink", "https://example.com/a.png"), ("rId2", Office + "image", "../media/image2.png"));
        book.Media["xl/media/image1.png"] = Png(SKColors.Red, 40, 20);
        book.Media["xl/media/image2.png"] = Png(SKColors.Blue, 20, 20);
        return book;
    }

    private static string Local(int relationship) => $"<rv s=\"0\"><v>{relationship}</v><v>5</v></rv>";

    private static string Web(int image, int sizing = 0, int height = 0, int width = 0) => $"<rv s=\"1\"><v>{image}</v><v>1</v><v>{sizing}</v><v>{height}</v><v>{width}</v></rv>";

    /// <summary>A workbook as WPS writes it: the pictures of cells in the cellimages part, by name.</summary>
    private static XlsxBuilder WpsBook(string rows, bool related = true)
    {
        var book = new XlsxBuilder();
        book.Sheet("Data", rows, "<cols><col min=\"1\" max=\"2\" width=\"20\" customWidth=\"1\"/></cols>");
        book.Parts["xl/_rels/workbook.xml.rels"] = related
            ? WorkbookRelationships(("rIdC", "http://www.wps.cn/officeDocument/2020/cellImage", "cellimages.xml"))
            : WorkbookRelationships();
        string Picture(string id, string embed) => $"<etc:cellImage><xdr:pic><xdr:nvPicPr><xdr:cNvPr id=\"2\" name=\"{id}\"/><xdr:cNvPicPr/></xdr:nvPicPr><xdr:blipFill><a:blip r:embed=\"{embed}\"/></xdr:blipFill><xdr:spPr/></xdr:pic></etc:cellImage>";
        book.Parts["xl/cellimages.xml"] = "<etc:cellImages xmlns:etc=\"http://www.wps.cn/officeDocument/2017/etCustomData\" xmlns:xdr=\"http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing\" " +
            "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
            Picture("ID_0A", "rId1") + Picture("ID_0B", "rId2") + Picture("ID_0C", "rId9") + "</etc:cellImages>";
        book.Parts["xl/_rels/cellimages.xml.rels"] = Relationships(("rId1", Office + "image", "media/image1.png"), ("rId2", Office + "image", "media/image2.png"));
        book.Media["xl/media/image1.png"] = Png(SKColors.Red, 40, 20);
        book.Media["xl/media/image2.png"] = Png(SKColors.Blue, 20, 20);
        return book;
    }

    private string Save(XlsxBuilder book, string name = "book.xlsx") => book.Save(Path.Combine(fx.NewFolder(), name));

    private static (Workbook Book, SKBitmap Page, string Text) Print(string path)
    {
        var book = XlsxReader.Read(path);
        var pdf = SheetPrinter.ToPdf(book, new SheetPrintSource("book.xlsx", "C:\\"), TestContext.Current.CancellationToken);
        using var document = PdfDocument.Open(pdf);
        using var printed = SheetPrinter.Print(book, new SheetPrintSource("book.xlsx", "C:\\"), DocumentLimits.Default, DateTime.Now, null, default);
        return (book, printed.Pages[0].Render(72), string.Concat(document.GetPages().Select(p => p.Text)));
    }

    /// <summary>The pixels (points) of a colour on the page: left, top, right, bottom.</summary>
    private static SKRectI Bounds(SKBitmap page, SKColor color)
    {
        var bounds = new SKRectI(int.MaxValue, int.MaxValue, -1, -1);
        for (var y = 0; y < page.Height; y++)
        {
            for (var x = 0; x < page.Width; x++)
            {
                var pixel = page.GetPixel(x, y);
                if (Math.Abs(pixel.Red - color.Red) + Math.Abs(pixel.Green - color.Green) + Math.Abs(pixel.Blue - color.Blue) < 60)
                    bounds = new SKRectI(Math.Min(bounds.Left, x), Math.Min(bounds.Top, y), Math.Max(bounds.Right, x + 1), Math.Max(bounds.Bottom, y + 1));
            }
        }
        Assert.True(bounds.Right > 0, $"no {color} on the page");
        return bounds;
    }

    private static void Near(SKRect expected, SKRectI actual) =>
        Assert.True(Math.Abs(expected.Left - actual.Left) <= 1.5 && Math.Abs(expected.Top - actual.Top) <= 1.5
            && Math.Abs(expected.Right - actual.Right) <= 1.5 && Math.Abs(expected.Bottom - actual.Bottom) <= 1.5, $"expected {expected}, got {actual}");

    /// <summary>The page's top-left printable corner in points, and column A's width at 20 characters (its digits are 7 px or 8 px wide).</summary>
    private const float Left = 0.7f * 72, Top = 0.75f * 72;

    private const string Wide = "<cols><col min=\"1\" max=\"2\" width=\"20\" customWidth=\"1\"/></cols>";

    private static float ColumnWidth(Workbook book)
    {
        using var fonts = new SheetFonts();
        return (float)SheetPagination.Widths(book.Sheets[0], 2, fonts.Pixels(book.DefaultFontName, book.DefaultFontSize))[0];
    }

    [Fact]
    public void A_picture_placed_in_a_cell_fits_it_with_its_proportions_and_no_error_text()
    {
        var (book, page, text) = Print(Save(RichBook(TallRow(1, 60, RichCell("A1", 1), Number("B1", 7)), [Local(0)], Wide)));
        using var _ = page;

        Assert.DoesNotContain("#VALUE!", text, StringComparison.Ordinal);
        var cell = book.Sheets[0].Get(0, 0)!;
        Assert.Equal("", cell.Text);
        Assert.False(cell.IsError);
        Assert.Equal((40, 20), (cell.Picture!.Width, cell.Picture.Height));
        Assert.Equal(0, book.CellPicturesLeftOut);
        // 2:1 in a cell about 110 × 60 pt: as wide as the cell, in the middle of its height.
        var width = ColumnWidth(book);
        var inner = Math.Min(width - 1.5f, (60 - 1.5f) * 2);
        Near(SKRect.Create(Left + (width - inner) / 2, Top + 30 - inner / 4, inner, inner / 2), Bounds(page, SKColors.Red));
    }

    [Fact]
    public void A_picture_fills_the_merged_area_it_is_in()
    {
        var rows = TallRow(1, 40, RichCell("A1", 1)) + TallRow(2, 40) + TallRow(3, 40, Number("A3", 1));
        var (book, page, _) = Print(Save(RichBook(rows, [Local(1)], Wide, "<mergeCells count=\"1\"><mergeCell ref=\"A1:B2\"/></mergeCells>")));
        using var __ = page;

        // A square in two columns and two rows of 40 pt.
        Near(SKRect.Create(Left + ColumnWidth(book) - 39.25f, Top + 0.75f, 78.5f, 78.5f), Bounds(page, SKColors.Blue));
    }

    [Theory]
    [InlineData(0, 0, 0, 38.5f, 38.5f)]
    [InlineData(1, 0, 0, 0, 38.5f)] // stretched over the cell
    [InlineData(2, 0, 0, 15, 15)] // its own 20 px
    [InlineData(3, 16, 40, 30, 12)]
    [InlineData(3, 4000, 4000, 0, 38.5f)] // larger than the cell, which cuts it off
    public void The_saved_picture_of_the_IMAGE_function_is_sized_as_the_function_says(int sizing, int height, int width, float shownWidth, float shownHeight)
    {
        var formula = "<f>_xlfn.IMAGE(\"https://example.com/a.png\")</f>";
        var (book, page, text) = Print(Save(RichBook(TallRow(1, 40, RichCell("A1", 1, formula)) + TallRow(2, 40, Number("B2", 1)), [Web(0, sizing, height, width)], Wide)));
        using var _ = page;

        Assert.DoesNotContain("#VALUE!", text, StringComparison.Ordinal);
        var column = ColumnWidth(book);
        var shown = shownWidth > 0 ? shownWidth : column - 1.5f;
        Near(SKRect.Create(Left + (column - shown) / 2, Top + 20 - shownHeight / 2, shown, shownHeight), Bounds(page, SKColors.Blue));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_picture_WPS_keeps_in_a_cell_is_drawn_instead_of_its_formula(bool related)
    {
        var rows = TallRow(1, 40, WpsCell("A1", "ID_0A"), WpsCell("B1", "ID_0B", "#NAME?"));
        var (book, page, text) = Print(Save(WpsBook(rows, related)));
        using var _ = page;

        Assert.DoesNotContain("DISPIMG", text, StringComparison.Ordinal);
        Assert.DoesNotContain("#NAME?", text, StringComparison.Ordinal);
        var width = ColumnWidth(book);
        Near(SKRect.Create(Left + (width - 77) / 2, Top + 0.75f, 77, 38.5f), Bounds(page, SKColors.Red));
        Near(SKRect.Create(Left + width + (width - 38.5f) / 2, Top + 0.75f, 38.5f, 38.5f), Bounds(page, SKColors.Blue));
    }

    [Fact]
    public void A_picture_that_is_not_in_the_file_leaves_the_cell_empty_and_is_counted()
    {
        var rich = XlsxReader.Read(Save(RichBook(Row(1, RichCell("A1", 1), RichCell("B1", 2), RichCell("C1", 3), Number("D1", 7)), [Web(1), Local(77), Web(-5)])));
        Assert.Equal(3, rich.CellPicturesLeftOut);
        Assert.Null(rich.Sheets[0].Get(0, 0));
        Assert.Equal("7", rich.Sheets[0].Get(0, 3)!.Text);

        var wps = XlsxReader.Read(Save(WpsBook(Row(1, WpsCell("A1", "ID_0C"), WpsCell("B1", "ID_unknown"), Number("C1", 7)))));
        Assert.Equal(2, wps.CellPicturesLeftOut);
        Assert.Null(wps.Sheets[0].Get(0, 1));
    }

    [Fact]
    public void Other_rich_values_and_records_that_are_not_there_keep_their_text()
    {
        var book = XlsxReader.Read(Save(RichBook(Row(1, RichCell("A1", 1), RichCell("B1", 2), RichCell("C1", 4_000_000), RichCell("D1", 3)),
            ["<rv s=\"2\"><v>8</v></rv>", "<rv s=\"50\"><v>0</v></rv>"])));
        Assert.Equal(0, book.CellPicturesLeftOut);
        Assert.All(new[] { 0, 1, 2, 3 }, c => Assert.Equal("#VALUE!", book.Sheets[0].Get(0, c)!.Text));

        // Text about the function isn't a picture.
        var text = XlsxReader.Read(Save(WpsBook(Row(1, "<c r=\"A1\" t=\"str\"><v>DISPIMG(\"ID_0A\",1)</v></c>", "<c r=\"B1\" t=\"str\"><v>=DISPIMG(\"ID_0A\",1) is odd</v></c>"))));
        Assert.Equal("DISPIMG(\"ID_0A\",1)", text.Sheets[0].Get(0, 0)!.Text);
        Assert.StartsWith("=DISPIMG", text.Sheets[0].Get(0, 1)!.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("xl/metadata.xml")]
    [InlineData("xl/richData/rdrichvalue.xml")]
    [InlineData("xl/richData/richValueRel.xml")]
    public void A_damaged_part_leaves_the_sheet_readable(string part)
    {
        var file = RichBook(Row(1, RichCell("A1", 1), Number("B1", 7)), [Local(0)]);
        file.Parts[part] = "<broken";
        Assert.Equal("7", XlsxReader.Read(Save(file)).Sheets[0].Get(0, 1)!.Text);
    }

    [Fact]
    public void A_picture_that_claims_a_huge_size_is_not_decoded()
    {
        var file = RichBook(Row(1, RichCell("A1", 1), Number("B1", 7)), [Local(0)]);
        var png = Png(SKColors.Red, 4, 4);
        // The header's width and height, with its checksum.
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), 100_000);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), 100_000);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29), Crc32(png.AsSpan(12, 17)));
        file.Media["xl/media/image1.png"] = png;
        var book = XlsxReader.Read(Save(file));
        Assert.Equal(1, book.CellPicturesLeftOut);
        Assert.Null(book.Sheets[0].Get(0, 0));
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = uint.MaxValue;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xEDB88320 : 0);
        }
        return ~crc;
    }

    [Fact]
    public void Text_does_not_run_over_a_picture_and_a_shared_picture_is_one_file()
    {
        var rows = TallRow(1, 40, "<c r=\"A1\" t=\"str\"><v>A long line that would run over the next cell</v></c>", RichCell("B1", 1)) + TallRow(2, 40, RichCell("A2", 1));
        var path = Save(RichBook(rows, [Local(0)], "<cols><col min=\"1\" max=\"1\" width=\"5\" customWidth=\"1\"/></cols>"));
        var book = XlsxReader.Read(path);
        Assert.Same(book.Sheets[0].Get(0, 1)!.Picture!.Data, book.Sheets[0].Get(1, 0)!.Picture!.Data);
        Assert.Equal(1, new SheetIndex(book.Sheets[0]).NextFilled(0, 0, 1, 10));

        var output = Path.Combine(fx.NewFolder(), "out.xlsx");
        XlsxWriter.Write(book, output);
        using var zip = ZipFile.OpenRead(output);
        Assert.Single(zip.Entries, e => e.FullName.StartsWith("xl/media/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("ods")]
    public void The_picture_is_written_over_its_cell(string format)
    {
        var book = XlsxReader.Read(Save(RichBook(TallRow(1, 60, Number("A1", 1), RichCell("B1", 1)), [Local(0)], Wide)));
        var output = Path.Combine(fx.NewFolder(), "out." + format);
        if (format == "xlsx")
            XlsxWriter.Write(book, output);
        else
            OdsWriter.Write(book, output);

        var sheet = Assert.Single((format == "xlsx" ? XlsxReader.Read(output) : OdsReader.Read(output)).Sheets);
        var picture = Assert.IsType<SheetPicture>(Assert.Single(sheet.Drawings));
        Assert.Equal((0, 1), (picture.Row, picture.Column));
        Assert.InRange(picture.Width / picture.Height, 1.95, 2.05);
        Assert.InRange(picture.Height, 40, 60);
        Assert.Equal(book.Sheets[0].Get(0, 1)!.Picture!.Data, picture.Data);
        Assert.Null(SheetCapabilities.FirstUnsupported(output, format));
    }

    [Fact]
    public void A_document_gets_the_picture_in_its_table_cell()
    {
        var media = fx.NewFolder();
        var book = XlsxReader.Read(Save(WpsBook(TallRow(1, 60, WpsCell("A1", "ID_0A"), Number("B1", 7)))));
        var table = Assert.IsType<HTable>(Assert.Single(Assert.Single(SheetDocument.Build(book, media).Sections).Blocks));
        var picture = Assert.IsType<HImage>(Assert.Single(Assert.IsType<HParagraph>(Assert.Single(table.Rows[0].Cells[0].Blocks)).Inlines));
        Assert.InRange((double)picture.Width!.Value / picture.Height!.Value, 1.95, 2.05);
        Assert.InRange(picture.Height.Value, 3000, 6000);
        Assert.True(File.Exists(picture.Path));
    }

    [Theory]
    [InlineData("docx", 0)]
    [InlineData("html", 0)]
    [InlineData("ods", 0)]
    [InlineData("csv", 1)]
    public async Task Conversions_keep_the_picture_or_say_that_it_is_left_out(string target, int leftOut)
    {
        var source = Save(RichBook(TallRow(1, 60, RichCell("A1", 1), Number("B1", 7)), [Local(0)], Wide));
        var job = await fx.ConvertAsync([source], new Preset { TargetFormat = target });
        var file = Assert.Single(job.Files);
        Assert.True(file.State == FileState.Done, file.ErrorDetail);
        var output = Assert.Single(file.Outputs);
        Assert.Equal(leftOut, file.LeftOut?.Parts.Sum(p => p.Count) ?? 0);
        switch (target)
        {
            case "html":
                Assert.Contains("<img", File.ReadAllText(output), StringComparison.Ordinal);
                break;
            case "csv":
                Assert.DoesNotContain("#VALUE!", File.ReadAllText(output), StringComparison.Ordinal);
                break;
            default:
                using (var zip = ZipFile.OpenRead(output))
                    Assert.Contains(zip.Entries, e => e.FullName.EndsWith(".png", StringComparison.Ordinal));
                break;
        }
    }
}
