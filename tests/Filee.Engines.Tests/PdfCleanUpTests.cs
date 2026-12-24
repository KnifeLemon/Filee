// "Clean up PDF" (#2091, PdfCleanUp): a PDF loses what isn't drawn on its pages (metadata, attachments, scripts and
// actions, links, comments, form values, earlier saved versions) and keeps its pages, empty form fields and bookmarks
// that jump inside it. A signed PDF is cleaned only when the user agreed; a locked one says it lost its lock; the
// check refuses a file with anything left.

using System.Globalization;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Pdf;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace Filee.Engines.Tests;

public class PdfCleanUpTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Person = "Jane Q. Leaky";

    private static Preset CleanUp() => BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.CleanUpPdfId).Clone();

    /// <summary>The objects of a one-page PDF with a visible line and, around it, every kind of hidden data.</summary>
    private static List<string> LeakyObjects()
    {
        var xmp = $"<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:creator>{Person}</dc:creator></rdf:Description></rdf:RDF></x:xmpmeta>";
        return
        [
            // 1 catalog
            "<< /Type /Catalog /Pages 2 0 R /Metadata 5 0 R /OpenAction 13 0 R /AA << /WC 13 0 R >> /Outlines 15 0 R"
                + " /Names << /EmbeddedFiles 10 0 R /JavaScript 12 0 R /Dests 14 0 R >> /AcroForm << /Fields [8 0 R 9 0 R] /DA (/F1 10 Tf 0 g) >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", // 2
            // 3 the page: a link, a comment, a text field and a check box, and an action when it opens
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 20 0 R >> >>"
                + " /Annots [6 0 R 7 0 R 8 0 R 9 0 R] /AA << /O 13 0 R >> >>",
            RawPdf.Stream("", "BT /F1 12 Tf 50 780 Td (Visible text) Tj ET"), // 4
            RawPdf.Stream("/Type /Metadata /Subtype /XML", xmp), // 5
            "<< /Type /Annot /Subtype /Link /Rect [50 700 200 720] /A << /S /URI /URI (https://leak.example/jane) >> >>", // 6
            $"<< /Type /Annot /Subtype /Text /Rect [50 650 70 670] /Contents (Secret note by {Person}) >>", // 7
            $"<< /Type /Annot /Subtype /Widget /FT /Tx /T (name) /V ({Person}) /Rect [50 600 250 620] /P 3 0 R /AP << /N 16 0 R >>"
                + " /AA << /K 13 0 R >> >>", // 8
            "<< /Type /Annot /Subtype /Widget /FT /Btn /T (agree) /V /Yes /AS /Yes /Rect [50 560 70 580] /P 3 0 R"
                + " /AP << /N << /Yes 17 0 R /Off 17 0 R >> >> >>", // 9
            "<< /Names [(salary.txt) 11 0 R] >>", // 10
            "<< /Type /Filespec /F (salary.txt) /EF << /F 18 0 R >> >>", // 11
            "<< /Names [(hello) 13 0 R] >>", // 12
            "<< /S /JavaScript /JS (app.alert\\('watching'\\)) >>", // 13
            "<< /Names [(top) [3 0 R /XYZ 0 842 0]] >>", // 14
            "<< /Type /Outlines /First 19 0 R /Last 21 0 R /Count 2 >>", // 15
            RawPdf.Stream("/Type /XObject /Subtype /Form /BBox [0 0 200 20] /Resources << /Font << /F1 20 0 R >> >>",
                $"BT /F1 10 Tf 2 5 Td ({Person}) Tj ET"), // 16
            RawPdf.Stream("/Type /XObject /Subtype /Form /BBox [0 0 20 20]", "0 0 20 20 re S"), // 17
            RawPdf.Stream("/Type /EmbeddedFile", "Salary 123456"), // 18
            "<< /Title (Top) /Parent 15 0 R /Next 21 0 R /A << /S /GoTo /D (top) >> >>", // 19
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>", // 20
            "<< /Title (Website) /Parent 15 0 R /Prev 19 0 R /A << /S /URI /URI (https://leak.example/bookmark) >> >>", // 21
            $"<< /Author ({Person}) /Title (Salary of {Person}) /Creator (LeakyWriter 9) >>", // 22
        ];
    }

    private static string LeakyPdf(string folder) => RawPdf.Write(Path.Combine(folder, "leaky.pdf"), LeakyObjects(), "/Info 22 0 R");

    private static string Failures(ConversionJob job) => string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}"));

    private static string Latin1(string path) => Encoding.Latin1.GetString(File.ReadAllBytes(path));

    private static PdfItem? Resolve(PdfItem? item) => item is PdfReference reference ? reference.Value : item;

    [Fact]
    public async Task Hidden_data_goes_and_the_page_stays()
    {
        var source = LeakyPdf(fx.NewFolder());

        var job = await fx.ConvertAsync([source], CleanUp());

        Assert.True(job.State == JobState.Completed, Failures(job));
        var output = Assert.Single(job.Outputs);
        Assert.Equal("leaky_clean.pdf", Path.GetFileName(output));
        var text = Latin1(output);
        foreach (var leak in new[] { "Leaky", "leak.example", "app.alert", "watching", "Salary", "salary.txt", "Secret note", "LeakyWriter", "PDFsharp" })
            Assert.DoesNotContain(leak, text);
        using (var pdf = PigDocument.Open(output))
        {
            Assert.Equal(1, pdf.NumberOfPages);
            Assert.Contains("Visible text", pdf.GetPage(1).Text);
        }
        Assert.Null(PdfCleanUp.Leftover(output, TestContext.Current.CancellationToken));
        Assert.Contains(Person, Latin1(source)); // the original is untouched
    }

    [Fact]
    public async Task The_form_stays_empty_and_bookmarks_that_jump_inside_stay()
    {
        var source = LeakyPdf(fx.NewFolder());

        var job = await fx.ConvertAsync([source], CleanUp());

        Assert.True(job.State == JobState.Completed, Failures(job));
        using var document = PdfSharpConverter.Open(job.Outputs.Single(), PdfDocumentOpenMode.Import, TestContext.Current.CancellationToken);
        var catalog = document.Internals.Catalog;

        var form = Assert.IsType<PdfDictionary>(Resolve(catalog.Elements["/AcroForm"]));
        var fields = Assert.IsType<PdfArray>(Resolve(form.Elements["/Fields"])).Elements.Select(Resolve).Cast<PdfDictionary>().ToList();
        Assert.Equal(2, fields.Count);
        Assert.All(fields, f => Assert.False(f.Elements.ContainsKey("/V")));
        Assert.All(fields, f => Assert.False(f.Elements.ContainsKey("/AA")));
        var name = fields.Single(f => f.Elements.GetString("/T") == "name");
        Assert.False(name.Elements.ContainsKey("/AP")); // the drawing of the value went with it
        Assert.True(form.Elements.GetBoolean("/NeedAppearances"));
        var agree = fields.Single(f => f.Elements.GetString("/T") == "agree");
        Assert.Equal("/Off", agree.Elements.GetName("/AS"));
        Assert.True(agree.Elements.ContainsKey("/AP")); // a check box keeps its drawings for on and off

        // The page keeps its two fields; the link and the comment are gone.
        var annots = Assert.IsType<PdfArray>(Resolve(document.Pages[0].Elements["/Annots"]));
        Assert.Equal(2, annots.Elements.Count);

        var outlines = Assert.IsType<PdfDictionary>(Resolve(catalog.Elements["/Outlines"]));
        var top = Assert.IsType<PdfDictionary>(Resolve(outlines.Elements["/First"]));
        Assert.Equal("Top", top.Elements.GetString("/Title"));
        Assert.Equal("/GoTo", Assert.IsType<PdfDictionary>(Resolve(top.Elements["/A"])).Elements.GetName("/S"));
        var website = Assert.IsType<PdfDictionary>(Resolve(top.Elements["/Next"]));
        Assert.False(website.Elements.ContainsKey("/A")); // a link out of the document, on a bookmark too
        var names = Assert.IsType<PdfDictionary>(Resolve(catalog.Elements["/Names"]));
        Assert.Equal(["/Dests"], names.Elements.Keys);
        Assert.False(catalog.Elements.ContainsKey("/OpenAction"));
        Assert.False(catalog.Elements.ContainsKey("/AA"));
    }

    [Fact]
    public async Task Earlier_saved_versions_go()
    {
        var dir = fx.NewFolder();
        var path = RawPdf.Write(Path.Combine(dir, "edited.pdf"),
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            RawPdf.Stream("", "BT /F1 12 Tf 50 780 Td (Old salary 999999) Tj ET"),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        ]);
        AppendUpdate(path, 4, RawPdf.Stream("", "BT /F1 12 Tf 50 780 Td (New text) Tj ET"), size: 6);
        Assert.Contains("Old salary", Latin1(path));

        var job = await fx.ConvertAsync([path], CleanUp());

        Assert.True(job.State == JobState.Completed, Failures(job));
        var output = job.Outputs.Single();
        Assert.DoesNotContain("Old salary", Latin1(output));
        using var pdf = PigDocument.Open(output);
        Assert.Contains("New text", pdf.GetPage(1).Text);
    }

    [Fact]
    public async Task A_signed_pdf_is_refused_unless_the_user_agreed()
    {
        var dir = fx.NewFolder();
        var objects = LeakyObjects();
        // The text field becomes a signature, with the signer's name in its signature dictionary.
        objects[7] = "<< /Type /Annot /Subtype /Widget /FT /Sig /T (signature) /V 23 0 R /Rect [50 600 250 620] /P 3 0 R >>";
        objects.Add($"<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached /ByteRange [0 10 20 30] /Contents <0000> /Name ({Person}) >>");
        var source = RawPdf.Write(Path.Combine(dir, "signed.pdf"), objects, "/Info 22 0 R");

        var refused = await fx.ConvertAsync([source], CleanUp());

        Assert.Equal(JobState.Failed, refused.State);
        Assert.Equal("error.pdf_clean_signed", refused.Files.Single().ErrorKey);
        Assert.Empty(refused.Outputs);
        Assert.False(File.Exists(Path.Combine(dir, "signed_clean.pdf"))); // nothing is written

        var agreed = CleanUp();
        agreed.Pdf.RemoveSignatures = true;
        var job = await fx.ConvertAsync([source], agreed);

        Assert.True(job.State == JobState.Completed, Failures(job));
        var text = Latin1(job.Outputs.Single());
        Assert.DoesNotContain("ByteRange", text);
        Assert.DoesNotContain("Leaky", text);
    }

    [Fact]
    public async Task A_pdf_locked_against_changes_is_cleaned_and_says_it_lost_its_lock()
    {
        var dir = fx.NewFolder();
        var source = LeakyPdf(dir);
        using (var document = PdfReader.Open(source, PdfDocumentOpenMode.Modify))
        {
            document.SecuritySettings.OwnerPassword = "owner-only";
            document.SecuritySettings.PermitModifyDocument = false;
            document.Save(source);
        }

        var job = await fx.ConvertAsync([source], CleanUp());

        Assert.True(job.State == JobState.Completed, Failures(job));
        Assert.Equal("notice.pdf_clean_unlocked", job.Files.Single().NoticeKey);
        var output = job.Outputs.Single();
        Assert.Null(PdfCleanUp.Leftover(output, TestContext.Current.CancellationToken));
        Assert.DoesNotContain("Leaky", Latin1(output));
    }

    [Fact]
    public async Task A_watermark_after_cleaning_doesnt_bring_the_producer_back()
    {
        var preset = CleanUp();
        preset.Pdf.Watermark = "COPY";

        var job = await fx.ConvertAsync([LeakyPdf(fx.NewFolder())], preset);

        Assert.True(job.State == JobState.Completed, Failures(job));
        var output = job.Outputs.Single();
        Assert.DoesNotContain("PDFsharp", Latin1(output));
        Assert.Null(PdfCleanUp.Leftover(output, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void The_check_says_what_is_left()
    {
        var dir = fx.NewFolder();
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal("document information (Author)", PdfCleanUp.Leftover(LeakyPdf(dir), ct));

        var linked = RawPdf.Write(Path.Combine(dir, "linked.pdf"),
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Annots [4 0 R] >>",
            "<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /A << /S /URI /URI (https://example.com) >> >>",
        ]);
        Assert.Equal("a link on page 1", PdfCleanUp.Leftover(linked, ct));

        var updated = RawPdf.Write(Path.Combine(dir, "updated.pdf"),
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>",
        ]);
        AppendUpdate(updated, 3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 800] >>", size: 4);
        Assert.Equal("earlier saved versions", PdfCleanUp.Leftover(updated, ct));
    }

    [Fact]
    public void The_check_finds_an_xmp_packet_on_a_page_or_a_picture()
    {
        var ct = TestContext.Current.CancellationToken;
        // The page names its own packet, as pictures placed by Adobe apps do.
        var path = RawPdf.Write(Path.Combine(fx.NewFolder(), "xmp.pdf"),
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Metadata 4 0 R >>",
            RawPdf.Stream("/Type /Metadata /Subtype /XML", $"<x>{Person}</x>"),
        ], "");

        Assert.Equal("XMP metadata", PdfCleanUp.Leftover(path, ct));

        PdfCleanUp.Clean(path, removeSignatures: false, ct);
        Assert.Null(PdfCleanUp.Leftover(path, ct));
        Assert.DoesNotContain(Person, Latin1(path));
    }

    /// <summary>Appends an incremental update to <paramref name="path"/> that replaces one object.</summary>
    private static void AppendUpdate(string path, int number, string body, int size)
    {
        var text = Latin1(path);
        var last = text.LastIndexOf("startxref", StringComparison.Ordinal);
        var previous = text[(last + "startxref".Length)..].Trim().Split('\n')[0].Trim();
        var update = new StringBuilder();
        var offset = Encoding.Latin1.GetByteCount(text);
        update.Append(number).Append(" 0 obj\n").Append(body).Append("\nendobj\n");
        var xref = offset + Encoding.Latin1.GetByteCount(update.ToString());
        update.Append("xref\n0 1\n0000000000 65535 f \n").Append(number).Append(" 1\n")
            .Append(offset.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n")
            .Append("trailer\n<< /Size ").Append(size).Append(" /Root 1 0 R /Prev ").Append(previous).Append(" >>\n")
            .Append("startxref\n").Append(xref).Append("\n%%EOF\n");
        File.AppendAllText(path, update.ToString(), Encoding.Latin1);
    }
}
