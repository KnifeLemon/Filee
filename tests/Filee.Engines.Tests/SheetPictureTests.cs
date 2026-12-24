// Pictures on a sheet (#2461): a sheet that holds only a picture, or a picture pasted into a shape, became a blank PDF
// or DOCX. The PDF is printed from the sheet (SheetPrinter); DOCX, HWPX and ODT get the pictures from SheetDocument.

using Filee.Engines.Documents;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Office.Sheets;
using ImageMagick;
using SkiaSharp;

namespace Filee.Engines.Tests;

public class SheetPictureTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Ns = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";
    private const string DrawingNs = "xmlns:xdr=\"http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";

    // 5 cm x 2.5 cm
    private const long Width = 1_800_000, Height = 900_000;

    private const string Picture =
        "<xdr:pic><xdr:nvPicPr><xdr:cNvPr id=\"2\" name=\"Picture 1\"/><xdr:cNvPicPr/></xdr:nvPicPr>" +
        "<xdr:blipFill><a:blip r:embed=\"rIdImg\"/><a:stretch><a:fillRect/></a:stretch></xdr:blipFill>" +
        "<xdr:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"1800000\" cy=\"900000\"/></a:xfrm><a:prstGeom prst=\"rect\"/></xdr:spPr></xdr:pic>";

    // What Excel saves for a picture pasted into a shape: the shape keeps its geometry and gets a picture fill.
    private const string FilledShape =
        "<xdr:sp><xdr:nvSpPr><xdr:cNvPr id=\"3\" name=\"Rectangle 2\"/><xdr:cNvSpPr/></xdr:nvSpPr>" +
        "<xdr:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"1800000\" cy=\"900000\"/></a:xfrm><a:prstGeom prst=\"rect\"/>" +
        "<a:blipFill><a:blip r:embed=\"rIdImg\"/><a:stretch><a:fillRect/></a:stretch></a:blipFill></xdr:spPr></xdr:sp>";

    [Theory]
    [InlineData(Picture)]
    [InlineData(FilledShape)]
    public void A_sheet_with_only_a_picture_is_not_blank(string shape)
    {
        var path = Save(shape, cells: "");

        var document = SheetDocument.Build(XlsxReader.Read(path), fx.NewFolder());

        var image = document.Sections.Single().Blocks.OfType<HParagraph>().SelectMany(p => p.Inlines).OfType<HImage>().Single();
        Assert.True(File.Exists(image.Path));
        Assert.Equal((int)Math.Round(Width / 127.0), image.Width);
        Assert.Equal((int)Math.Round(Height / 127.0), image.Height);
    }

    [Fact]
    public void A_picture_follows_the_table_and_is_left_out_without_a_folder()
    {
        var path = Save(Picture, cells: "<row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>Total</t></is></c></row>");

        var blocks = SheetDocument.Build(XlsxReader.Read(path), fx.NewFolder()).Sections.Single().Blocks;
        Assert.IsType<HTable>(blocks[0]);
        Assert.Single(blocks.OfType<HParagraph>().SelectMany(p => p.Inlines).OfType<HImage>());

        var without = SheetDocument.Build(XlsxReader.Read(path)).Sections.Single().Blocks;
        Assert.Empty(without.OfType<HParagraph>().SelectMany(p => p.Inlines).OfType<HImage>());
    }

    [Theory]
    [InlineData(Picture, "png")]
    [InlineData(FilledShape, "png")]
    [InlineData(Picture, "tiff")]
    [InlineData(FilledShape, "tiff")]
    public void A_picture_is_printed(string shape, string format)
    {
        var book = XlsxReader.Read(Save(shape, cells: "", format));

        Assert.Null(SheetCapabilities.FirstUnsupported(Save(shape, cells: "", format), "xlsx"));
        using var printed = SheetPrinter.Print(book, new SheetPrintSource("pictures.xlsx", "C:\\"), DocumentLimits.Default, DateTime.Now, null, TestContext.Current.CancellationToken);
        using var page = printed.Pages[0].Render(72);
        Assert.Contains(page.Pixels, p => p == SKColors.Red);
    }

    private const string Ellipse = "prst=\"ellipse\"", Rect = "prst=\"rect\"";

    private static SKBitmap Page(string path)
    {
        var book = XlsxReader.Read(path);
        using var printed = SheetPrinter.Print(book, new SheetPrintSource("pictures.xlsx", "C:\\"), DocumentLimits.Default, DateTime.Now, null, TestContext.Current.CancellationToken);
        return printed.Pages[0].Render(72);
    }

    /// <summary>The box the red (or blue) pixels of a page take.</summary>
    private static SKRectI Drawn(SKBitmap page)
    {
        var box = SKRectI.Empty;
        for (var y = 0; y < page.Height; y++)
            for (var x = 0; x < page.Width; x++)
                if (page.GetPixel(x, y) is var p && (p == SKColors.Red || p == SKColors.Blue))
                    box = box.IsEmpty ? new SKRectI(x, y, x + 1, y + 1) : SKRectI.Union(box, new SKRectI(x, y, x + 1, y + 1));
        return box;
    }

    [Fact]
    public void A_picture_fill_is_cut_to_the_shape()
    {
        var path = Save(FilledShape.Replace(Rect, Ellipse), cells: "");

        Assert.Null(SheetCapabilities.FirstUnsupported(path, "xlsx"));
        using var page = Page(path);
        var box = Drawn(page);
        Assert.Equal(SKColors.Red, page.GetPixel(box.MidX, box.MidY));
        Assert.Equal(SKColors.White, page.GetPixel(box.Left + 3, box.Top + 3));
        Assert.Equal(SKColors.White, page.GetPixel(box.Right - 4, box.Bottom - 4));

        // The documents get the picture as the shape cuts it.
        var image = Images(path).Single();
        using var cut = SKBitmap.Decode(image.Path);
        Assert.Equal(0, cut.GetPixel(1, 1).Alpha);
        Assert.Equal(SKColors.Red, cut.GetPixel(cut.Width / 2, cut.Height / 2));
        Assert.Equal((int)Math.Round(Width / 127.0), image.Width);
    }

    /// <summary>A freeform shape: a diamond with a square hole in a space of 100 × 100.</summary>
    private const string Diamond = "<a:custGeom><a:avLst/><a:pathLst><a:path w=\"100\" h=\"100\">" +
        "<a:moveTo><a:pt x=\"50\" y=\"0\"/></a:moveTo><a:lnTo><a:pt x=\"100\" y=\"50\"/></a:lnTo><a:lnTo><a:pt x=\"50\" y=\"100\"/></a:lnTo><a:lnTo><a:pt x=\"0\" y=\"50\"/></a:lnTo><a:close/>" +
        "<a:moveTo><a:pt x=\"40\" y=\"40\"/></a:moveTo><a:lnTo><a:pt x=\"60\" y=\"40\"/></a:lnTo><a:lnTo><a:pt x=\"60\" y=\"60\"/></a:lnTo><a:lnTo><a:pt x=\"40\" y=\"60\"/></a:lnTo><a:close/></a:path></a:pathLst></a:custGeom>";

    [Fact]
    public void A_picture_fill_is_cut_to_a_freeform_shape()
    {
        var path = Save(FilledShape.Replace($"<a:prstGeom {Rect}/>", Diamond), cells: "");

        Assert.Null(SheetCapabilities.FirstUnsupported(path, "xlsx"));
        using var page = Page(path);
        var box = Drawn(page);
        Assert.Equal(SKColors.White, page.GetPixel(box.Left + 5, box.Top + 5));
        Assert.Equal(SKColors.White, page.GetPixel(box.MidX, box.MidY));
        Assert.Equal(SKColors.Red, page.GetPixel(box.MidX, box.Top + box.Height / 5));

        // Word, HWPX and ODT get the picture as the shape cuts it.
        var image = Images(path).Single();
        using var cut = SKBitmap.Decode(image.Path);
        Assert.Equal((0, 0), (cut.GetPixel(2, 2).Alpha, cut.GetPixel(cut.Width / 2, cut.Height / 2).Alpha));
        Assert.Equal(SKColors.Red, cut.GetPixel(cut.Width / 2, cut.Height / 5));
        Assert.Equal((int)Math.Round(Width / 127.0), image.Width);
    }

    [Fact]
    public void Freeform_shapes_print_in_their_colour_and_very_detailed_ones_are_named()
    {
        var plain = System.Text.RegularExpressions.Regex.Replace(FilledShape.Replace($"<a:prstGeom {Rect}/>", Diamond), "<a:blipFill>.*</a:blipFill>",
            "<a:solidFill><a:srgbClr val=\"0000FF\"/></a:solidFill>");
        var path = Save(plain, cells: "");
        Assert.Null(SheetCapabilities.FirstUnsupported(path, "xlsx"));
        using var page = Page(path);
        var box = Drawn(page);
        Assert.Equal(SKColors.White, page.GetPixel(box.MidX, box.MidY));
        Assert.Equal(SKColors.Blue, page.GetPixel(box.MidX, box.Top + box.Height / 5));

        var detailed = plain.Replace("<a:close/></a:path>", string.Concat(Enumerable.Repeat("<a:lnTo><a:pt x=\"1\" y=\"1\"/></a:lnTo>", 100_001)) + "</a:path>", StringComparison.Ordinal);
        Assert.Equal("very detailed freeform shapes", SheetCapabilities.FirstUnsupported(Save(detailed, cells: ""), "xlsx"));
    }

    [Theory]
    [InlineData("none", 96, 15)]
    [InlineData("none", 192, 7.5)]  // the file's resolution gives the tile its size
    [InlineData("x", 96, 15)]
    public void A_tiled_picture_fill_repeats_at_the_pictures_size(string flip, int dpi, double half)
    {
        // Red on the left, blue on the right, 40 x 20 pixels.
        using var picture = new MagickImage(MagickColors.Red, 40, 20) { Density = new Density(dpi) };
        using (var blue = new MagickImage(MagickColors.Blue, 20, 20))
            picture.Composite(blue, 20, 0, CompositeOperator.Over);
        var path = Save(FilledShape.Replace("<a:stretch><a:fillRect/></a:stretch>", $"<a:tile tx=\"0\" ty=\"0\" sx=\"100000\" sy=\"100000\" flip=\"{flip}\" algn=\"tl\"/>"),
            cells: "", picture: picture);

        Assert.Null(SheetCapabilities.FirstUnsupported(path, "xlsx"));
        using var page = Page(path);
        var box = Drawn(page);
        SKColor At(double tile) => page.GetPixel((int)(box.Left + tile * half), box.MidY);
        Assert.Equal(SKColors.Red, At(0.5));
        Assert.Equal(SKColors.Blue, At(1.5));
        Assert.Equal(flip == "x" ? SKColors.Blue : SKColors.Red, At(2.5));
        Assert.Equal(flip == "x" ? SKColors.Red : SKColors.Blue, At(3.5));
    }

    [Theory]
    [InlineData("1", false)]
    [InlineData("0", true)]
    public void A_picture_fill_turns_with_the_shape_or_stays_upright(string rotateWithShape, bool redOnTop)
    {
        // Red above blue, in a shape turned upside down.
        using var picture = new MagickImage(MagickColors.Red, 40, 20);
        using (var blue = new MagickImage(MagickColors.Blue, 40, 10))
            picture.Composite(blue, 0, 10, CompositeOperator.Over);
        var path = Save(FilledShape.Replace("<a:xfrm>", "<a:xfrm rot=\"10800000\">").Replace("<a:blipFill>", $"<a:blipFill rotWithShape=\"{rotateWithShape}\">"),
            cells: "", picture: picture);

        using var page = Page(path);
        var box = Drawn(page);
        Assert.Equal(redOnTop ? SKColors.Red : SKColors.Blue, page.GetPixel(box.MidX, box.Top + 5));
        Assert.Equal(redOnTop ? SKColors.Blue : SKColors.Red, page.GetPixel(box.MidX, box.Bottom - 6));
    }

    [Fact]
    public void Pictures_in_a_group_reach_the_documents_at_their_share_of_its_size()
    {
        // The group is 5 cm x 2.5 cm over a child space twice that; the inner group halves its child once more.
        const string Transform = "<a:off x=\"0\" y=\"0\"/><a:ext cx=\"1800000\" cy=\"900000\"/><a:chOff x=\"0\" y=\"0\"/>";
        static string Group(string transform, string children) =>
            $"<xdr:grpSp><xdr:nvGrpSpPr><xdr:cNvPr id=\"9\" name=\"Group\"/><xdr:cNvGrpSpPr/></xdr:nvGrpSpPr><xdr:grpSpPr><a:xfrm>{transform}</a:xfrm></xdr:grpSpPr>{children}</xdr:grpSp>";
        var path = Save(Group(Transform + "<a:chExt cx=\"3600000\" cy=\"1800000\"/>",
            Picture + Group(Transform + "<a:chExt cx=\"3600000\" cy=\"1800000\"/>", FilledShape)), cells: "");

        Assert.Equal([(7087, 3543), (3543, 1772)], Images(path).Select(i => (i.Width!.Value, i.Height!.Value)));
    }

    private List<HImage> Images(string path) =>
        [.. SheetDocument.Build(XlsxReader.Read(path), fx.NewFolder()).Sections.Single().Blocks.OfType<HParagraph>().SelectMany(p => p.Inlines).OfType<HImage>()];

    private string Save(string shape, string cells, string format = "png", MagickImage? picture = null)
    {
        using var red = new MagickImage(MagickColors.Red, 40, 20);
        var png = picture ?? red;
        var path = Path.Combine(fx.NewFolder(), "pictures.xlsx");
        OpcWriter.Save(path, new Dictionary<string, string>
        {
            ["_rels/.rels"] = OpcWriter.Relationships([("rId1", "officeDocument", "xl/workbook.xml")]),
            ["xl/workbook.xml"] = $"<workbook {Ns}><sheets><sheet name=\"Sheet1\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>",
            ["xl/_rels/workbook.xml.rels"] = OpcWriter.Relationships([("rId1", "worksheet", "worksheets/sheet1.xml")]),
            ["xl/worksheets/sheet1.xml"] = $"<worksheet {Ns}><sheetData>{cells}</sheetData><drawing r:id=\"rIdD\"/></worksheet>",
            ["xl/worksheets/_rels/sheet1.xml.rels"] = OpcWriter.Relationships([("rIdD", "drawing", "../drawings/drawing1.xml")]),
            ["xl/drawings/drawing1.xml"] = $"<xdr:wsDr {DrawingNs}><xdr:twoCellAnchor editAs=\"oneCell\">" +
                                           "<xdr:from><xdr:col>1</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>2</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:from>" +
                                           "<xdr:to><xdr:col>4</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>7</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:to>" +
                                           $"{shape}<xdr:clientData/></xdr:twoCellAnchor></xdr:wsDr>",
            ["xl/drawings/_rels/drawing1.xml.rels"] = OpcWriter.Relationships([("rIdImg", "image", $"../media/image1.{format}")]),
            ["[Content_Types].xml"] = OpcWriter.ContentTypes([
                ("xl/workbook.xml", "spreadsheetml.sheet.main"),
                ("xl/worksheets/sheet1.xml", "spreadsheetml.worksheet"),
                ("xl/drawings/drawing1.xml", "drawing")]),
        }, new Dictionary<string, byte[]> { [$"xl/media/image1.{format}"] = png.ToByteArray(format == "png" ? MagickFormat.Png : MagickFormat.Tiff) });
        return path;
    }
}
