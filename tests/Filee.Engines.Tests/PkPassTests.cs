// End-to-end Wallet pass conversions (PDF, images, HTML, DOCX, HWPX, TXT, Markdown), card drawing (colours, images,
// barcode fallback), layout wrapping and generated pass covers for every style.

using System.Globalization;
using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.PkPass;
using ImageMagick;
using PdfSharp.Pdf.IO;
using SkiaSharp;

namespace Filee.Engines.Tests;

public class PkPassTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string RichPassJson = """
        {
          "formatVersion": 1, "passTypeIdentifier": "pass.test.event", "serialNumber": "EV-42", "teamIdentifier": "TESTTEAM01",
          "organizationName": "Example Events", "description": "Summer Concert", "logoText": "Example Events",
          "backgroundColor": "rgb(20, 40, 90)", "foregroundColor": "rgb(255, 255, 255)", "labelColor": "rgb(255, 200, 80)",
          "barcodes": [{"format": "PKBarcodeFormatQR", "message": "TICKET-EV-42", "messageEncoding": "iso-8859-1", "altText": "EV-42"}],
          "eventTicket": {
            "headerFields": [{"key": "doors", "label": "Doors", "value": "19:30"}],
            "primaryFields": [{"key": "event", "label": "Event", "value": "Summer Concert"}],
            "secondaryFields": [
              {"key": "attendee", "label": "Attendee", "value": "Ada Lovelace"},
              {"key": "venue", "label": "Venue", "value": "Main Hall"}
            ],
            "auxiliaryFields": [
              {"key": "seat", "label": "Seat", "value": "A-12"},
              {"key": "price", "label": "Price", "value": 25, "currencyCode": "USD"}
            ],
            "backFields": [
              {"key": "terms", "label": "Terms", "value": "No refunds or exchanges."},
              {"key": "site", "label": "Website", "attributedValue": "<a href=\"https://example.com\">example.com</a>"}
            ]
          }
        }
        """;

    private string MakeRichPass(string? json = null, string name = "concert.pkpass")
    {
        return new PkPassBuilder()
            .WithJson(json ?? RichPassJson)
            .AddPng("logo@2x.png", 300, 90, "#F53003")
            .AddPng("background@2x.png", 750, 800, "#14285A")
            .AddPng("thumbnail@2x.png", 120, 120, "#00A080")
            .Save(fx.NewFolder(), name);
    }

    private async Task<string> ConvertOk(string input, string target, Preset? preset = null)
    {
        var job = await fx.ConvertAsync([input], preset ?? new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return job.Outputs.Single();
    }

    [Fact]
    public void Routes_use_the_built_in_pass_engines()
    {
        var planner = new RoutePlanner(fx.Converters);
        foreach (var target in new[] { "pdf", "png", "jpg", "html", "txt", "md" })
            Assert.Equal("pkpass", planner.Plan("pkpass", target)!.Steps[0].Converter.Id);
        Assert.Equal("docx-writer", planner.Plan("pkpass", "docx")!.Steps[0].Converter.Id);
        Assert.Equal("hwpx-writer", planner.Plan("pkpass", "hwpx")!.Steps[0].Converter.Id);
        Assert.NotNull(planner.Plan("pkpass", "epub"));
    }

    [Fact]
    public async Task Wallet_pass_converts_to_pdf_images_and_documents_without_optional_engines()
    {
        var input = MakeRichPass();

        var pdf = await ConvertOk(input, "pdf");
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(File.ReadAllBytes(pdf), 0, 5));
        using (var document = PdfReader.Open(pdf, PdfDocumentOpenMode.Import))
            Assert.Equal(2, document.PageCount); // the card and the back of the pass

        var png = await ConvertOk(input, "png");
        using (var image = new MagickImage(png))
        {
            Assert.True(image.Width >= 700, $"png width {image.Width}");
            Assert.True(image.Height > 300);
            var pixel = Pixel(image, 0.01, 0.5);
            Assert.True(pixel.R < 80 && pixel.G < 100 && pixel.B > 50, $"centre pixel should be the dark blue card, was {pixel}");
        }
        foreach (var target in new[] { "jpg", "webp", "tiff", "bmp" })
        {
            var path = await ConvertOk(input, target);
            using var image = new MagickImage(path);
            Assert.True(image.Width > 300 && image.Height > 200);
        }

        var html = await ConvertOk(input, "html");
        var htmlText = File.ReadAllText(html);
        Assert.Contains("<!DOCTYPE html>", htmlText);
        Assert.Contains("data:image/png;base64,", htmlText);
        Assert.Contains("Summer Concert", htmlText);
        Assert.Contains("Ada Lovelace", htmlText);
        Assert.Contains("No refunds or exchanges.", htmlText);
        Assert.Contains("TICKET-EV-42", htmlText);
        Assert.Contains("https://example.com", htmlText);

        var docx = await ConvertOk(input, "docx");
        using (var zip = ZipFile.OpenRead(docx))
        {
            var documentXml = ZipEntryText(zip, "word/document.xml");
            Assert.Contains("Summer Concert", documentXml);
            Assert.Contains("Ada Lovelace", documentXml);
            Assert.Contains("No refunds or exchanges.", documentXml);
            Assert.Contains("TICKET-EV-42", documentXml);
            Assert.Contains(zip.Entries, e => e.FullName.StartsWith("word/media/", StringComparison.Ordinal));
        }

        var hwpx = await ConvertOk(input, "hwpx");
        using (var zip = ZipFile.OpenRead(hwpx))
        {
            Assert.Contains(zip.Entries, e => e.FullName == "mimetype");
            var sectionText = string.Concat(zip.Entries.Where(e => e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                .Select(e => TryReadEntry(e)));
            Assert.Contains("Summer Concert", sectionText);
            Assert.Contains("Ada Lovelace", sectionText);
            Assert.Contains("TICKET-EV-42", sectionText);
        }

        var txt = await ConvertOk(input, "txt");
        var plain = File.ReadAllText(txt);
        Assert.Contains("Summer Concert", plain);
        Assert.Contains("Ada Lovelace", plain);
        Assert.Contains("No refunds or exchanges.", plain);
        Assert.Contains("TICKET-EV-42", plain);
        Assert.Contains("QR", plain);

        var md = await ConvertOk(input, "md");
        var markdown = File.ReadAllText(md);
        Assert.Contains("Summer Concert", markdown);
        Assert.Contains("Ada Lovelace", markdown);
        Assert.Contains("No refunds or exchanges.", markdown);
        Assert.Contains("![", markdown);
        Assert.Contains("TICKET-EV-42", markdown);
        var mdFolder = Path.Combine(Path.GetDirectoryName(md)!, Path.GetFileNameWithoutExtension(md) + "_files");
        Assert.True(Directory.Exists(mdFolder) && Directory.EnumerateFiles(mdFolder).Any(), "the card picture folder should exist next to the Markdown");
    }

    [Fact]
    public async Task All_five_pass_styles_convert_to_png_and_pdf()
    {
        var styles = new (string Name, string Style, string Field)[]
        {
            ("boarding", "boardingPass", "\"transitType\":\"PKTransitTypeAir\",\"headerFields\":[{\"key\":\"flight\",\"label\":\"Flight\",\"value\":\"AB123\"}],\"primaryFields\":[{\"key\":\"from\",\"label\":\"From\",\"value\":\"CDG\"},{\"key\":\"to\",\"label\":\"To\",\"value\":\"JFK\"}],\"secondaryFields\":[{\"key\":\"seat\",\"label\":\"Seat\",\"value\":\"12A\"}],\"auxiliaryFields\":[{\"key\":\"gate\",\"label\":\"Gate\",\"value\":\"K42\"}]"),
            ("coupon", "coupon", "\"primaryFields\":[{\"key\":\"offer\",\"label\":\"Offer\",\"value\":\"20% off\"}],\"auxiliaryFields\":[{\"key\":\"code\",\"label\":\"Code\",\"value\":\"SAVE20\"}]"),
            ("event", "eventTicket", "\"primaryFields\":[{\"key\":\"event\",\"label\":\"Event\",\"value\":\"The Show\"}],\"secondaryFields\":[{\"key\":\"venue\",\"label\":\"Venue\",\"value\":\"Hall\"}]"),
            ("store", "storeCard", "\"headerFields\":[{\"key\":\"points\",\"label\":\"Points\",\"value\":\"120\"}],\"primaryFields\":[{\"key\":\"balance\",\"label\":\"Balance\",\"value\":\"$15.00\"}],\"backFields\":[{\"key\":\"terms\",\"label\":\"Terms\",\"value\":\"Use anywhere.\"}]"),
            ("generic", "generic", "\"primaryFields\":[{\"key\":\"name\",\"label\":\"Member\",\"value\":\"Ada\"}],\"backFields\":[{\"key\":\"note\",\"label\":\"Note\",\"value\":\"Welcome\"}]"),
        };
        foreach (var (name, style, fields) in styles)
        {
            var json = $$$"""
                {"formatVersion":1,"organizationName":"Example","description":"{{{name}}} pass",
                 "backgroundColor":"rgb(30, 60, 120)","foregroundColor":"rgb(255,255,255)","labelColor":"rgb(220,230,255)",
                 "barcodes":[{"format":"PKBarcodeFormatQR","message":"{{{name}}}-123","messageEncoding":"iso-8859-1","altText":"{{{name}}} alt"}],
                 "{{{style}}}":{ {{{fields}}} }}
                """;
            var input = new PkPassBuilder().WithJson(json).AddPng("logo.png", 120, 40, "#FFFFFF").Save(fx.NewFolder(), $"{name}.pkpass");
            var png = await ConvertOk(input, "png");
            using (var image = new MagickImage(png))
                Assert.True(image.Width > 300 && image.Height > 200, $"{name} rendered {image.Width}x{image.Height}");
            var pdf = await ConvertOk(input, "pdf");
            using var document = PdfReader.Open(pdf, PdfDocumentOpenMode.Import);
            Assert.Equal(name is "store" or "generic" ? 2 : 1, document.PageCount);
            var txt = await ConvertOk(input, "txt");
            Assert.Contains($"{name} pass", File.ReadAllText(txt));
        }
    }

    [Fact]
    public void Card_background_colour_images_thumbnail_and_barcode_are_drawn()
    {
        var folder = fx.NewFolder();
        var colorOnly = new PkPassBuilder().WithJson("""
            {"formatVersion":1,"organizationName":"Org","description":"Colour","backgroundColor":"rgb(200, 30, 40)","foregroundColor":"rgb(255,255,255)","generic":{}}
            """).Save(folder, "colour.pkpass");
        var png = PkPassRenderer.RenderPng(PkPassReader.Read(colorOnly, CultureInfo.GetCultureInfo("en-US")), 1f, null, out var width, out var height);
        using (var bitmap = SKBitmap.Decode(png))
        {
            Assert.Equal((375, 120), (width, height));
            Assert.Equal(0, bitmap.GetPixel(0, 0).Alpha); // rounded transparent corner
            Assert.Equal(new SKColor(200, 30, 40), bitmap.GetPixel(187, 60));
            Assert.Equal(new SKColor(200, 30, 40), bitmap.GetPixel(187, 115));
        }

        var stripedJson = """
            {"formatVersion":1,"organizationName":"Org","description":"Striped","backgroundColor":"rgb(200, 30, 40)",
             "foregroundColor":"rgb(20,20,20)","labelColor":"rgb(20,20,20)",
             "coupon":{"primaryFields":[{"key":"offer","label":"Offer","value":"Sale"}]}}
            """;
        var striped = new PkPassBuilder().WithJson(stripedJson)
            .AddPng("background.png", 100, 100, "#FFFF00")
            .AddPng("logo.png", 100, 30, "#0000FF")
            .AddPng("strip.png", 300, 100, "#00C000")
            .AddPng("thumbnail.png", 60, 60, "#FF00FF")
            .Save(folder, "striped.pkpass");
        var pass = PkPassReader.Read(striped, CultureInfo.GetCultureInfo("en-US"));
        var rendered = PkPassRenderer.RenderPng(pass, 1f, null, out _, out _);
        using (var bitmap = SKBitmap.Decode(rendered))
        {
            Assert.Equal(new SKColor(255, 255, 0), bitmap.GetPixel(300, 80)); // background picture covers the card
            Assert.Equal(new SKColor(0, 0, 255), bitmap.GetPixel(30, 30)); // logo at the top left
            Assert.Equal(new SKColor(0, 192, 0), bitmap.GetPixel(100, 100)); // strip below the branding row
            Assert.Equal(new SKColor(255, 0, 255), bitmap.GetPixel(340, 40)); // thumbnail top right
        }

        // A barcode that cannot be drawn leaves its message in the card instead of an empty box.
        var fallbackJson = """
            {"formatVersion":1,"organizationName":"Org","description":"Fallback","backgroundColor":"rgb(255,255,255)",
             "barcodes":[{"format":"PKBarcodeFormatMaxiCode","message":"SHOW-THIS-TEXT","messageEncoding":"iso-8859-1","altText":"alt"}],
             "generic":{"primaryFields":[{"key":"name","label":"Name","value":"Ada"}]}}
            """;
        var fallback = new PkPassBuilder().WithJson(fallbackJson).Save(folder, "fallback.pkpass");
        var layout = LayoutOf(PkPassReader.Read(fallback, CultureInfo.GetCultureInfo("en-US")));
        Assert.Null(layout.Barcode!.Matrix);
        Assert.Contains("SHOW-THIS-TEXT", layout.Texts.SelectMany(t => t.Lines));
        Assert.Contains(layout.Texts, t => t.Lines.Contains("MaxiCode"));
        Assert.Null(PkPassBarcodes.Encode(layout.Barcode.Barcode).Matrix);
    }

    [Fact]
    public void Multiple_barcodes_pick_the_first_drawable_one()
    {
        var encoded = new PkPassBuilder().WithJson("""
            {"formatVersion":1,"organizationName":"Org","description":"Codes",
             "barcodes":[
               {"format":"PKBarcodeFormatUnknown","message":"BAD","messageEncoding":"iso-8859-1"},
               {"format":"PKBarcodeFormatAztec","message":"AZTEC-DATA","messageEncoding":"iso-8859-1"}
             ],
             "generic":{"primaryFields":[{"key":"name","label":"Name","value":"Ada"}]}}
            """).Save(fx.NewFolder(), "codes.pkpass");
        var layout = LayoutOf(PkPassReader.Read(encoded, CultureInfo.GetCultureInfo("en-US")));
        Assert.NotNull(layout.Barcode!.Matrix);
        Assert.Equal(PkPassBarcodeKind.Aztec, layout.Barcode.Barcode.Kind);

        var onlyLong = new PkPassBuilder().WithJson($$$"""
            {"formatVersion":1,"organizationName":"Org","description":"Long",
             "barcodes":[{"format":"PKBarcodeFormatQR","message":"{{{new string('A', 5000)}}}","messageEncoding":"iso-8859-1"}],
             "generic":{"primaryFields":[{"key":"name","label":"Name","value":"Ada"}]}}
            """).Save(fx.NewFolder(), "long.pkpass");
        var longLayout = LayoutOf(PkPassReader.Read(onlyLong, CultureInfo.GetCultureInfo("en-US")));
        Assert.Null(longLayout.Barcode!.Matrix);
        Assert.NotEmpty(longLayout.Barcode.Result.Error ?? "");
    }

    [Fact]
    public async Task Long_text_corrupt_pictures_and_odd_optional_fields_still_convert()
    {
        var json = $$$"""
            {"formatVersion":1,"organizationName":"Org","description":"Odd pass",
             "generic":{
               "primaryFields":[{"key":"long","label":"Long","value":"{{{new string('W', 120)}}} and a long sentence that wraps over several lines"},
                 {"key":"missing-label","value":"A value without a label"}],
               "backFields":[{"key":"empty","label":"","value":""}]
             }}
            """;
        var input = new PkPassBuilder().WithJson(json)
            .Add("logo.png", [1, 2, 3, 4, 5])
            .Add("strip.png", [])
            .Add("background.png", PngHeaderOnly())
            .Save(fx.NewFolder(), "odd.pkpass");
        var pass = PkPassReader.Read(input, CultureInfo.GetCultureInfo("en-US"));
        Assert.Equal(2, pass.PrimaryFields.Count);
        Assert.Empty(pass.BackFields); // the empty field is dropped
        var layout = LayoutOf(pass);
        Assert.True(layout.Height > 150);
        var png = await ConvertOk(input, "png");
        using var image = new MagickImage(png);
        Assert.True(image.Width > 300 && image.Height > 200);
        var txt = await ConvertOk(input, "txt");
        Assert.Contains("A value without a label", File.ReadAllText(txt));
    }

    [Fact]
    public void Localized_pass_renders_localized_text_in_the_converted_document()
    {
        var input = new PkPassBuilder().WithJson("""
            {"formatVersion":1,"organizationName":"org_key","description":"desc_key",
             "barcodes":[{"format":"PKBarcodeFormatQR","message":"X1","messageEncoding":"iso-8859-1","altText":"alt_key"}],
             "generic":{"primaryFields":[{"key":"name","label":"name_label","value":"name_value"}]}}
            """)
            .AddStrings("fr", "\"desc_key\" = \"Billet\";\n\"org_key\" = \"Mon Organisme\";\n\"name_label\" = \"Nom\";\n\"name_value\" = \"Ada\";\n\"alt_key\" = \"Code\";", Encoding.Unicode)
            .Save(fx.NewFolder(), "fr.pkpass");
        var pass = PkPassReader.Read(input, CultureInfo.GetCultureInfo("fr-FR"));
        var media = Path.Combine(fx.NewFolder(), "media");
        var document = PkPassDocument.Build(pass, media);
        var plain = Filee.Engines.Hwp.Hwpx.PlainTextWriter.Write(document);
        Assert.Contains("Billet", plain);
        Assert.Contains("Mon Organisme", plain);
        Assert.Contains("Nom", plain);
        Assert.Contains("Code", plain);
        Assert.True(File.Exists(Path.Combine(media, "pass-card.png")));
    }

    private static PkPassCardLayout LayoutOf(PkPassFile pass)
    {
        using var drawing = PkPassCardDrawing.Load(pass, null);
        return PkPassCardLayout.Build(pass, drawing);
    }

    private static byte[] PngHeaderOnly() => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0, 0, 0, 0, 0];

    private static IMagickColor<byte> Pixel(MagickImage image, double fx, double fy)
    {
        var x = (int)((image.Width - 1) * fx);
        var y = (int)((image.Height - 1) * fy);
        return image.GetPixels().GetPixel(x, y)!.ToColor()!;
    }

    private static string ZipEntryText(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name);
        Assert.NotNull(entry);
        using var reader = new StreamReader(entry!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string TryReadEntry(ZipArchiveEntry entry)
    {
        try
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch (InvalidDataException)
        {
            return "";
        }
    }
}
