// PDF → PDF with "Grayscale" (#1930): Ghostscript rewrites the file in gray before every PDF option, so text stays
// text, the picture becomes gray, and a coloured annotation stays an annotation. The PDF is built in the test.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Pdf;
using Filee.Engines.Vector;
using ImageMagick;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Annotations;
using PdfSharp.Pdf.IO;
using PigColorSpace = UglyToad.PdfPig.Graphics.Colors.ColorSpace;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace Filee.Engines.Tests;

public class PdfGrayscaleTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Sentence = "Coloured report";
    private const string NoGhostscript = "Ghostscript is not installed (pwsh build/fetch-engines.ps1 -Only ghostscript).";

    private static bool GhostscriptInstalled => GhostscriptConverter.Locate() is not null;

    /// <summary>Red text, a blue bar, an RGB photo and a red note annotation on one page.</summary>
    private static string ColourPdf(string folder)
    {
        var pdf = new PdfBuilder();
        pdf.NewPage();
        pdf.Line(Sentence, 14, pdf.Font(), 72, 72, (200, 20, 20));
        pdf.Bar(72, 120, 200, 40, (20, 40, 220));
        pdf.Picture(PdfBuilder.Photo(folder, "photo.jpg", MagickFormat.Jpeg), 72, 200, 200, 120);
        var path = pdf.Save(Path.Combine(folder, "colour.pdf"));

        using (var document = PdfReader.Open(path, PdfDocumentOpenMode.Modify))
        {
            document.Pages[0].Annotations.Add(new PdfTextAnnotation
            {
                Title = "Note",
                Contents = "Check this",
                Color = XColors.Red,
                Rectangle = new PdfSharp.Pdf.PdfRectangle(new XRect(300, 300, 20, 20)),
            });
            document.Save(path);
        }
        return path;
    }

    private static Preset Gray(Action<Preset>? change = null)
    {
        var preset = new Preset { TargetFormat = "pdf", Image = { Grayscale = true }, Output = { FileNamePattern = "{name}_gray" } };
        change?.Invoke(preset);
        return preset;
    }

    private static void AssertDone(ConversionJob job)
    {
        var errors = string.Join("; ", job.Files.Where(f => f.State == FileState.Failed).Select(f => $"{f.ErrorKey} {f.ErrorDetail}"));
        Assert.True(job.State == JobState.Completed, $"{job.State}: {errors}");
    }

    /// <summary>Text, shapes and pictures are all gray, the text still reads, and the annotation is still there.</summary>
    private static void AssertGray(string path)
    {
        using var pdf = PigDocument.Open(path);
        var page = pdf.GetPage(1);
        Assert.Contains(Sentence, page.Text);
        Assert.All(page.Letters, l => Assert.Equal(PigColorSpace.DeviceGray, l.Color.ColorSpace));
        Assert.All(page.Paths.Where(p => p.FillColor is not null), p => Assert.Equal(PigColorSpace.DeviceGray, p.FillColor!.ColorSpace));
        var picture = Assert.Single(page.GetImages());
        Assert.Equal(PigColorSpace.DeviceGray, picture.ColorSpaceDetails!.BaseType);
        var note = Assert.Single(page.GetAnnotations(), a => a.Type == UglyToad.PdfPig.Annotations.AnnotationType.Text);
        // Its colour is gray too (one value, or three equal ones), so a viewer doesn't draw it red.
        if (note.AnnotationDictionary.TryGet(UglyToad.PdfPig.Tokens.NameToken.C, out UglyToad.PdfPig.Tokens.ArrayToken? colour))
        {
            var values = colour.Data.OfType<UglyToad.PdfPig.Tokens.NumericToken>().Select(n => Math.Round(n.Double, 3)).ToList();
            Assert.True(values.Count == 1 || values.Distinct().Count() == 1, $"note colour [{string.Join(' ', values)}]");
        }
    }

    [Fact]
    public async Task A_pdf_comes_out_gray_with_its_text_and_annotation()
    {
        Assert.SkipUnless(GhostscriptInstalled, NoGhostscript);
        var dir = fx.NewFolder();
        var job = await fx.ConvertAsync([ColourPdf(dir)], Gray());

        AssertDone(job);
        AssertGray(job.Outputs.Single());
    }

    /// <summary>Compression is given the gray file, so a colour candidate can't win as the smallest.</summary>
    [Fact]
    public async Task A_compressed_pdf_is_gray_too()
    {
        Assert.SkipUnless(GhostscriptInstalled, NoGhostscript);
        var dir = fx.NewFolder();
        var job = await fx.ConvertAsync([ColourPdf(dir)], Gray(p => p.Pdf.Compression = PdfCompression.Ebook));

        AssertDone(job);
        AssertGray(job.Outputs.Single());
    }

    /// <summary>
    /// PDF/A turns colours into RGB for its sRGB output intent, so the operators aren't gray any more: the page still
    /// looks gray (every pixel has R = G = B, give or take rounding).
    /// </summary>
    [Fact]
    public async Task A_gray_pdf_a_still_looks_gray()
    {
        Assert.SkipUnless(GhostscriptInstalled, NoGhostscript);
        var dir = fx.NewFolder();
        var job = await fx.ConvertAsync([ColourPdf(dir)], Gray(p => p.Document.PdfA = true));
        AssertDone(job);

        var png = await fx.ConvertAsync([job.Outputs.Single()], new Preset { TargetFormat = "png" });
        AssertDone(png);
        using var image = new MagickImage(png.Outputs.First());
        image.Alpha(AlphaAction.Off);
        var pixels = image.GetPixels().ToByteArray(PixelMapping.RGB)!;
        var worst = 0;
        for (var i = 0; i < pixels.Length; i += 3)
            worst = Math.Max(worst, Math.Max(Math.Abs(pixels[i] - pixels[i + 1]), Math.Abs(pixels[i + 1] - pixels[i + 2])));
        Assert.True(worst <= 3, $"a pixel is {worst} levels away from gray");
    }

    /// <summary>A locked PDF keeps the clear "password-protected" message, with Ghostscript or without.</summary>
    [Fact]
    public async Task A_locked_pdf_says_it_is_password_protected()
    {
        var dir = fx.NewFolder();
        var path = ColourPdf(dir);
        using (var document = PdfReader.Open(path, PdfDocumentOpenMode.Modify))
        {
            document.SecuritySettings.UserPassword = "secret";
            document.SecuritySettings.OwnerPassword = "owner";
            document.Save(path);
        }

        var job = await fx.ConvertAsync([path], Gray());

        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Failed, file.State);
        Assert.Contains(PdfDocumentReader.PasswordProtected().Message, file.ErrorDetail);
    }

    [Fact]
    public async Task Without_ghostscript_the_file_fails_instead_of_staying_in_colour()
    {
        Assert.SkipWhen(GhostscriptInstalled, "Ghostscript is installed here.");
        var dir = fx.NewFolder();
        var job = await fx.ConvertAsync([ColourPdf(dir)], Gray());

        Assert.Equal("error.grayscale_needs_ghostscript", Assert.Single(job.Files).ErrorKey);
    }
}
