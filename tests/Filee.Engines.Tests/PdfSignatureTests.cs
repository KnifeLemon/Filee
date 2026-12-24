// The PDF side of signing (#2290): a signature lands where it was placed on the page as it is shown, whatever the
// page's /Rotate and crop box; drawn and typed signatures go in as vector curves and photos as one picture; the page's
// own text stays text; the original file is never written; PDFs that need a password or carry a certificate signature
// are recognised.

using Filee.Engines.Pdf;
using Filee.Engines.Pdf.Signing;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using SkiaSharp;

namespace Filee.Engines.Tests;

public class PdfSignatureTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    /// <summary>A filled square in the signature blue: easy to find in a rendered page.</summary>
    private static readonly VectorSignature Square = new("M0 0 L10 0 L10 10 L0 10 Z", InkColor.Blue.ToHex(), 10, 10);

    /// <summary>Where the signatures go on the page as it is shown: off-centre, so a wrong turn or flip shows.</summary>
    private static readonly RectD Spot = new(0.6, 0.15, 0.2, 0.1);

    private static string TextPdf(string folder, string name = "contract.pdf")
    {
        var builder = new PdfBuilder().NewPage();
        return builder.Line("Terms of the contract", 14, builder.Font(), 72, 100).Save(Path.Combine(folder, name));
    }

    [Theory]
    [InlineData(0, false, 0)]
    [InlineData(90, false, 0)]
    [InlineData(180, false, 0)]
    [InlineData(270, false, 0)]
    [InlineData(90, true, 0)]
    [InlineData(270, true, 0)]
    [InlineData(0, false, 40)]
    [InlineData(90, false, 40)]
    public void A_signature_lands_where_it_was_placed_on_the_page_as_shown(int rotate, bool drawTurned, double inset)
    {
        var folder = fx.NewFolder();
        var source = TextPdf(folder);
        PdfBuilder.Turn(source, rotate, drawTurned, inset);
        var output = Path.Combine(folder, "signed.pdf");

        PdfSignatureStamper.Stamp(source, output, [new PlacedSignature(0, Spot, Square)], TestContext.Current.CancellationToken);

        AssertInkAt(output, Spot);
    }

    [Fact]
    public void A_media_box_that_does_not_start_at_the_origin_is_followed()
    {
        var folder = fx.NewFolder();
        var source = Path.Combine(folder, "offset.pdf");
        using (var document = new PdfDocument())
        {
            var page = document.AddPage();
            page.Elements.SetRectangle("/MediaBox", new PdfRectangle(new XPoint(-300, 150), new XPoint(295, 992)));
            page.Elements.SetRectangle("/CropBox", new PdfRectangle(new XPoint(-250, 200), new XPoint(245, 942)));
            page.Rotate = 90;
            document.Save(source);
        }
        var output = Path.Combine(folder, "signed.pdf");

        PdfSignatureStamper.Stamp(source, output, [new PlacedSignature(0, Spot, Square)], TestContext.Current.CancellationToken);

        AssertInkAt(output, Spot);
    }

    [Fact]
    public void A_photographed_signature_goes_in_as_one_picture_in_its_place()
    {
        var folder = fx.NewFolder();
        var source = TextPdf(folder);
        PdfBuilder.Turn(source, 90, drawTurned: false);
        var output = Path.Combine(folder, "signed.pdf");
        var photo = new RasterSignature(BluePng(40, 20), 40, 20);

        PdfSignatureStamper.Stamp(source, output, [new PlacedSignature(0, Spot, photo), new PlacedSignature(0, Spot with { Width = 0.1 }, photo)], TestContext.Current.CancellationToken);

        AssertInkAt(output, Spot);
        using var document = PdfReader.Open(output, PdfDocumentOpenMode.Import);
        var images = document.Internals.GetAllObjects().OfType<PdfDictionary>()
            .Count(d => d.Elements.GetName("/Subtype") == "/Image" && d.Elements.ContainsKey("/Width"));
        Assert.Equal(1, images);
    }

    [Fact]
    public void The_text_stays_text_the_ink_is_curves_and_the_original_is_untouched()
    {
        var folder = fx.NewFolder();
        var source = TextPdf(folder);
        var before = File.ReadAllBytes(source);
        var output = Path.Combine(folder, "signed.pdf");
        var stroke = new InkStroke(usesPressure: false);
        for (var i = 0; i < 40; i++)
            stroke.Add(new InkSample(i * 5, 20 + Math.Sin(i / 4.0) * 15, 0, i * 16));
        var drawn = InkStroke.ToArtwork([stroke], InkColor.Black)!;

        PdfSignatureStamper.Stamp(source, output, [new PlacedSignature(0, Spot, drawn)], TestContext.Current.CancellationToken);

        Assert.Equal(before, File.ReadAllBytes(source));
        using var read = UglyToad.PdfPig.PdfDocument.Open(output);
        var page = read.GetPage(1);
        Assert.Contains("Terms of the contract", page.Text);
        Assert.NotEmpty(page.Paths);
        Assert.Empty(page.GetImages());
    }

    [Fact]
    public void A_typed_name_is_written_as_curves_without_a_font()
    {
        var typed = TypedSignature.Create("Ana López", SKTypeface.Default, InkColor.Blue);

        Assert.NotNull(typed);
        Assert.True(typed.Width > typed.Height);
        var folder = fx.NewFolder();
        var output = Path.Combine(folder, "signed.pdf");
        PdfSignatureStamper.Stamp(TextPdf(folder), output, [new PlacedSignature(0, Spot, typed)], TestContext.Current.CancellationToken);
        using var read = UglyToad.PdfPig.PdfDocument.Open(output);
        Assert.DoesNotContain("López", read.GetPage(1).Text);
        Assert.Single(read.GetPage(1).Letters.Select(letter => letter.FontName).Distinct());
    }

    [Fact]
    public void Typed_names_are_offered_in_installed_handwriting_fonts_and_always_one_font()
    {
        var families = TypedSignature.InstalledFamilies(["Arial", "ink free", "Segoe Script", "Comic Neue"]);

        Assert.Equal(["Segoe Script", "Ink Free", "Comic Neue"], families.Take(3));
        Assert.Equal(SKTypeface.Default.FamilyName, families[^1]);
        Assert.Equal([SKTypeface.Default.FamilyName], TypedSignature.InstalledFamilies([]));
    }

    [Fact]
    public void The_signed_copy_never_replaces_the_original()
    {
        var folder = fx.NewFolder();
        var source = TextPdf(folder);

        Assert.Throws<ArgumentException>(() =>
            PdfSignatureStamper.Stamp(source, Path.Combine(folder, ".", "contract.pdf"), [new PlacedSignature(0, Spot, Square)], TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_pdf_that_needs_a_password_to_open_says_so()
    {
        var folder = fx.NewFolder();
        var source = TextPdf(folder);
        PdfBuilder.Protect(source, "secret");

        var error = Assert.Throws<InvalidOperationException>(() =>
            PdfSignatureStamper.Stamp(source, Path.Combine(folder, "signed.pdf"), [new PlacedSignature(0, Spot, Square)], TestContext.Current.CancellationToken));
        Assert.Contains("password", error.Message);
        Assert.Throws<InvalidOperationException>(() => PdfSignatureStamper.HasCertificateSignature(source));
        Assert.Equal(SigningCheck.PasswordProtected, PdfSignatureStamper.Check(source));
    }

    [Fact]
    public void A_pdf_that_only_forbids_changes_is_signed_too()
    {
        var folder = fx.NewFolder();
        var source = TextPdf(folder);
        using (var document = PdfReader.Open(source, PdfDocumentOpenMode.Modify))
        {
            document.SecuritySettings.OwnerPassword = "owner-only";
            document.SecuritySettings.PermitModifyDocument = false;
            document.Save(source);
        }
        var output = Path.Combine(folder, "signed.pdf");

        PdfSignatureStamper.Stamp(source, output, [new PlacedSignature(0, Spot, Square)], TestContext.Current.CancellationToken);

        AssertInkAt(output, Spot);
        Assert.False(PdfSignatureStamper.HasCertificateSignature(source));
        Assert.Equal(SigningCheck.Ready, PdfSignatureStamper.Check(source));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_certificate_signature_is_recognised(bool signed, bool writtenIntoTheField)
    {
        var folder = fx.NewFolder();
        var source = Path.Combine(folder, "form.pdf");
        using (var document = new PdfDocument())
        {
            document.AddPage();
            if (signed)
            {
                var signature = new PdfDictionary(document);
                signature.Elements.SetName("/Type", "/Sig");
                signature.Elements["/ByteRange"] = new PdfArray(document, new PdfInteger(0), new PdfInteger(10), new PdfInteger(20), new PdfInteger(30));
                signature.Elements.SetString("/Contents", "0000");
                var field = new PdfDictionary(document);
                field.Elements.SetName("/FT", "/Sig");
                if (writtenIntoTheField)
                {
                    field.Elements["/V"] = signature;
                }
                else
                {
                    document.Internals.AddObject(signature);
                    field.Elements["/V"] = signature.Reference;
                }
                document.Internals.AddObject(field);
                var form = new PdfDictionary(document);
                form.Elements["/Fields"] = new PdfArray(document, field.Reference!);
                document.Internals.AddObject(form);
                document.Internals.Catalog.Elements["/AcroForm"] = form.Reference;
            }
            document.Save(source);
        }

        Assert.Equal(signed, PdfSignatureStamper.HasCertificateSignature(source));
        Assert.Equal(signed ? SigningCheck.CertificateSigned : SigningCheck.Ready, PdfSignatureStamper.Check(source));
    }

    [Fact]
    public void A_drawn_stroke_is_smoothed_without_moving_its_ends()
    {
        var stroke = new InkStroke(usesPressure: false);
        var random = new Random(4);
        for (var i = 0; i <= 60; i++)
            stroke.Add(new InkSample(i * 4, 50 + random.NextDouble() * 6, 0, i * 16));

        var shaky = InkStroke.ToArtwork([stroke], InkColor.Black)!;
        var smooth = InkStroke.ToArtwork([stroke.Smoothed(1)], InkColor.Black)!;

        Assert.InRange(smooth.Width, shaky.Width - 4, shaky.Width + 1);
        Assert.True(smooth.Height < shaky.Height);
        Assert.Null(InkStroke.ToArtwork([], InkColor.Black));
    }

    [Fact]
    public void A_photo_of_a_signature_on_paper_keeps_only_the_ink()
    {
        using var surface = SKSurface.Create(new SKImageInfo(400, 200));
        surface.Canvas.Clear(new SKColor(235, 230, 215));
        using (var pen = new SKPaint { Color = new SKColor(30, 30, 60), StrokeWidth = 6, IsAntialias = true, Style = SKPaintStyle.Stroke })
            surface.Canvas.DrawLine(120, 80, 280, 120, pen);
        using var jpeg = surface.Snapshot().Encode(SKEncodedImageFormat.Jpeg, 90);

        using var photo = PhotoSignature.Open(jpeg.ToArray());
        var ink = photo!.Extract(InkColor.Blue);

        Assert.NotNull(ink);
        Assert.InRange(ink.Width, 160, 180);
        Assert.InRange(ink.Height, 40, 60);
        using var bitmap = SKBitmap.Decode(ink.Png);
        Assert.Equal(0, bitmap.GetPixel(0, bitmap.Height - 1).Alpha);
        Assert.Null(PhotoSignature.Open("not a picture"u8.ToArray()));
    }

    [Fact]
    public void A_photo_asked_to_keep_its_own_colours_is_not_painted_one_ink()
    {
        using var surface = SKSurface.Create(new SKImageInfo(400, 200));
        surface.Canvas.Clear(new SKColor(235, 230, 215));
        using (var pen = new SKPaint { Color = new SKColor(190, 40, 50), StrokeWidth = 6, IsAntialias = true, Style = SKPaintStyle.Stroke })
            surface.Canvas.DrawLine(120, 80, 280, 120, pen);
        using var jpeg = surface.Snapshot().Encode(SKEncodedImageFormat.Jpeg, 90);

        using var photo = PhotoSignature.Open(jpeg.ToArray());
        var ink = photo!.Extract(InkColor.Blue, keepColors: true);

        Assert.NotNull(ink);
        Assert.True(ink.OwnColors);
        using var bitmap = SKBitmap.Decode(ink.Png);
        var kept = false;
        for (var y = 0; y < bitmap.Height && !kept; y++)
            for (var x = 0; x < bitmap.Width && !kept; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                kept = pixel.Alpha > 200 && pixel.Red > 120 && pixel.Green < 110;
            }
        Assert.True(kept, "The ink came out in one colour.");
    }

    [Fact]
    public void A_signature_that_keeps_its_own_colours_keeps_them_when_the_ink_changes()
    {
        var raster = new RasterSignature(BluePng(40, 20), 40, 20, OwnColors: true);

        Assert.Same(raster, raster.WithInk(InkColor.Black));
    }

    /// <summary>Renders the first page as a viewer shows it and checks the blue ink fills <paramref name="expected"/>.</summary>
    private static void AssertInkAt(string pdf, RectD expected)
    {
        var preview = PdfPreviewSource.Open(pdf).Preview(0, 800);
        using var bitmap = SKBitmap.Decode(preview.Png);
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (var y = 0; y < bitmap.Height; y++)
            for (var x = 0; x < bitmap.Width; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.Blue < 140 || pixel.Red > 90 || pixel.Green > 110)
                    continue;
                (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
            }
        Assert.True(right >= 0, "No ink on the page.");
        double width = bitmap.Width, height = bitmap.Height;
        const double Tolerance = 0.015;
        Assert.InRange(left / width, expected.X - Tolerance, expected.X + Tolerance);
        Assert.InRange(top / height, expected.Y - Tolerance, expected.Y + Tolerance);
        Assert.InRange((right + 1) / width, expected.Right - Tolerance, expected.Right + Tolerance);
        Assert.InRange((bottom + 1) / height, expected.Bottom - Tolerance, expected.Bottom + Tolerance);
    }

    private static byte[] BluePng(int width, int height)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        bitmap.Erase(new SKColor(InkColor.Blue.R, InkColor.Blue.G, InkColor.Blue.B));
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }
}
