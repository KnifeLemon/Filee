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

    [Fact]
    public void A_shape_of_another_form_filled_with_a_picture_is_named_as_not_drawn()
    {
        var path = Save(FilledShape.Replace("prst=\"rect\"", "prst=\"ellipse\""), cells: "");

        Assert.Equal("picture fills", SheetCapabilities.FirstUnsupported(path, "xlsx"));
    }

    private string Save(string shape, string cells, string format = "png")
    {
        using var png = new MagickImage(MagickColors.Red, 40, 20);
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
