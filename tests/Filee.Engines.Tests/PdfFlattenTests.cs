// PDF → PDF with "Flatten" (#2140): PDFium draws the annotations and form fields a PDF shows into its pages. The PDFs
// are built in the test.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Pdf;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace Filee.Engines.Tests;

public class PdfFlattenTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Font = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";

    private static string Words(string text, string words) =>
        RawPdf.Stream("/Type /XObject /Subtype /Form /BBox [0 0 250 24] /Resources << /Font << /Helv 13 0 R >> >>",
            $"0 G 0.5 0.5 249 23 re S BT /Helv 12 Tf 0 g 4 7 Td ({words}) Tj ET");

    /// <summary>
    /// One page with a stamp, a hidden stamp, a popup, a link and a filled text field (objects 5 … 9), each drawn by an
    /// appearance (10 … 12) but the link and popup, and a visible stamp that doesn't print (14, drawn by 15).
    /// </summary>
    private static string Marked(string folder) =>
        RawPdf.Write(Path.Combine(folder, "marked.pdf"),
        [
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [9 0 R] /DR << /Font << /Helv 13 0 R >> >> /DA (/Helv 0 Tf 0 g) >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /Helv 13 0 R >> >> /Annots [5 0 R 6 0 R 7 0 R 8 0 R 9 0 R 14 0 R] >>",
            RawPdf.Stream("", "BT /Helv 12 Tf 72 400 Td (PAGE-TEXT) Tj ET"),
            "<< /Type /Annot /Subtype /Stamp /Rect [50 700 300 724] /F 4 /AP << /N 10 0 R >> /Popup 7 0 R >>",
            "<< /Type /Annot /Subtype /Stamp /Rect [50 650 300 674] /F 2 /AP << /N 11 0 R >> >>",
            "<< /Type /Annot /Subtype /Popup /Rect [320 700 500 760] /Parent 5 0 R >>",
            "<< /Type /Annot /Subtype /Link /Rect [72 390 200 414] /A << /S /URI /URI (https://example.com/) >> >>",
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (name) /V (FILLED-ALPHA) /Rect [50 600 300 624] /AP << /N 12 0 R >> >>",
            Words("stamp", "STAMPED-GAMMA"),
            Words("hidden", "HIDDEN-DELTA"),
            Words("field", "FILLED-ALPHA"),
            Font,
            "<< /Type /Annot /Subtype /Stamp /Rect [50 550 300 574] /F 0 /AP << /N 15 0 R >> >>",
            Words("screen", "ONSCREEN-EPSILON"),
        ]);

    private static Preset Flat(Action<Preset>? change = null)
    {
        var preset = new Preset { TargetFormat = "pdf", Pdf = { Flatten = true }, Output = { FileNamePattern = "{name}_flat" } };
        change?.Invoke(preset);
        return preset;
    }

    private static void AssertDone(ConversionJob job)
    {
        var errors = string.Join("; ", job.Files.Where(f => f.State == FileState.Failed).Select(f => $"{f.ErrorKey} {f.ErrorDetail}"));
        Assert.True(job.State == JobState.Completed, $"{job.State}: {errors}");
    }

    private static List<string> Subtypes(string path)
    {
        using var pdf = PigDocument.Open(path);
        return [.. pdf.GetPage(1).GetAnnotations().Select(a => a.Type.ToString())];
    }

    private static void AssertFlat(string path)
    {
        using (var pdf = PigDocument.Open(path))
        {
            var text = pdf.GetPage(1).Text;
            Assert.Contains("PAGE-TEXT", text);
            Assert.Contains("STAMPED-GAMMA", text);
            Assert.Contains("FILLED-ALPHA", text);
            Assert.Contains("ONSCREEN-EPSILON", text); // shown on screen, though its print flag is off
            Assert.DoesNotContain("HIDDEN-DELTA", text);
        }
        // Nothing is left to move or fill in (PDFium keeps no annotation, a link neither).
        Assert.Empty(Subtypes(path));
        using var document = PdfReader.Open(path, PdfDocumentOpenMode.Import);
        var fields = (document.Internals.Catalog.Elements.GetDictionary("/AcroForm"))?.Elements.GetArray("/Fields");
        Assert.True(fields is null || fields.Elements.Count == 0, "the form still has fields");
    }

    [Fact]
    public async Task Stamps_and_filled_fields_become_page_content_and_hidden_ones_go()
    {
        var job = await fx.ConvertAsync([Marked(fx.NewFolder())], Flat());

        AssertDone(job);
        AssertFlat(job.Outputs.Single());
    }

    /// <summary>
    /// A form filled in by a script has the value and /NeedAppearances, but nothing drawn (/AP): PDFium's flatten would drop
    /// the field, and what was typed with it.
    /// </summary>
    [Fact]
    public async Task A_field_without_a_drawn_appearance_keeps_its_text()
    {
        var path = RawPdf.Write(Path.Combine(fx.NewFolder(), "script-filled.pdf"),
        [
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [6 0 R] /NeedAppearances true /DR << /Font << /Helv 5 0 R >> >> /DA (/Helv 0 Tf 0 g) >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /Helv 5 0 R >> >> /Annots [6 0 R] >>",
            RawPdf.Stream("", "BT /Helv 12 Tf 72 400 Td (PAGE-TEXT) Tj ET"),
            Font,
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (name) /V (FILLED-BETA) /Rect [50 600 300 624] >>",
        ]);

        var job = await fx.ConvertAsync([path], Flat());

        AssertDone(job);
        using var pdf = PigDocument.Open(job.Outputs.Single());
        var text = pdf.GetPage(1).Text;
        Assert.Contains("PAGE-TEXT", text);
        Assert.Contains("FILLED-BETA", text);
        Assert.Empty(Subtypes(job.Outputs.Single()));
    }

    /// <summary>Every other PDF option works on the flat file.</summary>
    [Fact]
    public async Task A_compressed_page_range_is_flat_too()
    {
        var job = await fx.ConvertAsync([Marked(fx.NewFolder())], Flat(p => (p.Pdf.Compression, p.Pdf.PageRange) = (PdfCompression.Ebook, "1")));

        AssertDone(job);
        AssertFlat(job.Outputs.Single());
    }

    [Fact]
    public async Task A_pdf_without_annotations_keeps_its_text()
    {
        var dir = fx.NewFolder();
        var path = RawPdf.Write(Path.Combine(dir, "plain.pdf"),
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /Helv 5 0 R >> >> >>",
            RawPdf.Stream("", "BT /Helv 12 Tf 72 400 Td (PAGE-TEXT) Tj ET"),
            Font,
        ]);

        var job = await fx.ConvertAsync([path], Flat());

        AssertDone(job);
        using var pdf = PigDocument.Open(job.Outputs.Single());
        Assert.Contains("PAGE-TEXT", pdf.GetPage(1).Text);
        Assert.Empty(Subtypes(job.Outputs.Single()));
    }

    [Fact]
    public async Task A_locked_pdf_says_it_is_password_protected()
    {
        var path = Marked(fx.NewFolder());
        using (var document = PdfReader.Open(path, PdfDocumentOpenMode.Modify))
        {
            document.SecuritySettings.UserPassword = "secret";
            document.SecuritySettings.OwnerPassword = "owner";
            document.Save(path);
        }

        var job = await fx.ConvertAsync([path], Flat());

        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Failed, file.State);
        Assert.Contains(PdfDocumentReader.PasswordProtected().Message, file.ErrorDetail);
    }

    /// <summary>PDFium isn't thread-safe: flattening takes the lock PDFtoImage renders under, a newer PDFtoImage too.</summary>
    [Fact]
    public void Flattening_shares_the_lock_pdftoimage_renders_under()
    {
        var methods = typeof(PDFtoImage.Conversion).Assembly.GetType("PDFtoImage.Internals.NativeMethods");
        var field = methods?.GetField("LockString", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(field);
        Assert.Same(field.GetValue(null), PdfFlattener.PdfiumLock);
    }
}
