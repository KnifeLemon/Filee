// "Clean": a cleaned copy has no EXIF, GPS, camera, XMP or embedded thumbnail (pictures), and no author, creator,
// producer, title or XMP (PDFs). The original is never changed.

using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using ImageMagick;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace Filee.Engines.Tests;

public class CleanMetadataTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Camera = "FileeTestCam";
    private const string Person = "Jane Q. Leaky";

    private RoutePlanner Planner() => new(fx.Converters);

    private static Preset Tool() => BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.CleanId);

    internal static string MakeTaggedJpeg(string folder)
    {
        using var image = new MagickImage("gradient:#7F77DD-#1D9E75", 400, 300);
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.Make, Camera);
        exif.SetValue(ExifTag.Model, Camera + " Pro");
        exif.SetValue(ExifTag.Artist, Person);
        exif.SetValue(ExifTag.GPSLatitudeRef, "N");
        exif.SetValue(ExifTag.GPSLatitude, [new Rational(37, 1), new Rational(46, 1), new Rational(30, 1)]);
        exif.SetValue(ExifTag.GPSLongitudeRef, "W");
        exif.SetValue(ExifTag.GPSLongitude, [new Rational(122, 1), new Rational(25, 1), new Rational(10, 1)]);
        image.SetProfile(exif);
        var xmp = $"""
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:creator>{Person}</dc:creator></rdf:Description>
            </rdf:RDF></x:xmpmeta>
            """;
        image.SetProfile(new XmpProfile(Encoding.UTF8.GetBytes(xmp)));
        image.Comment = Person;
        var path = Path.Combine(folder, "photo.jpg");
        image.Write(path, MagickFormat.Jpeg);
        return path;
    }

    [Fact]
    public async Task A_cleaned_photo_has_no_exif_gps_camera_or_xmp()
    {
        var dir = fx.NewFolder();
        var source = MakeTaggedJpeg(dir);
        var before = await File.ReadAllBytesAsync(source, TestContext.Current.CancellationToken);
        Assert.Contains(Camera, Encoding.Latin1.GetString(before));

        var preset = CleanTool.ConversionOf(Tool(), "jpg", Planner(), []);
        var job = await fx.ConvertAsync([source], preset);
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var output = Assert.Single(job.Outputs);

        Assert.Equal("photo.clean.jpg", Path.GetFileName(output));
        using var cleaned = new MagickImage(output);
        Assert.Null(cleaned.GetExifProfile());
        Assert.Null(cleaned.GetXmpProfile());
        Assert.Null(cleaned.GetIptcProfile());
        var text = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));
        Assert.DoesNotContain(Camera, text);
        Assert.DoesNotContain(Person, text);
        Assert.DoesNotContain("Exif\0\0", text); // no APP1 EXIF block, so no thumbnail either
        // The original is untouched.
        Assert.Equal(before, await File.ReadAllBytesAsync(source, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// A PDF written by hand: one page per entry of <paramref name="pages"/>, its lines in Helvetica 12 from the top,
    /// with an author, creator, producer, title and an XMP packet naming the same person.
    /// </summary>
    internal static string MakeTaggedPdf(string folder, string name = "doc.pdf", params string[][] pages)
    {
        if (pages.Length == 0)
            pages = [["Hello"]];
        const string nl = "\n";
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R /Metadata 4 0 R >>",
            "", // pages, below
            $"<< /Author ({Person}) /Creator (LeakyWriter 9) /Producer (LeakyWriter PDF engine) /Title (Salary of {Person}) >>",
        };
        var xmp = $"<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:creator>{Person}</dc:creator></rdf:Description></rdf:RDF></x:xmpmeta>";
        objects.Add($"<< /Type /Metadata /Subtype /XML /Length {xmp.Length} >>{nl}stream{nl}{xmp}{nl}endstream");
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"); // 5
        var kids = new List<string>();
        foreach (var lines in pages)
        {
            var content = new StringBuilder();
            for (var i = 0; i < lines.Length; i++)
                content.Append($"BT /F1 12 Tf 50 {780 - i * 20} Td ({lines[i].Replace("\\", "\\\\")}) Tj ET{nl}");
            objects.Add($"<< /Length {content.Length} >>{nl}stream{nl}{content}endstream");
            var contentId = objects.Count;
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents {contentId} 0 R /Resources << /Font << /F1 5 0 R >> >> >>");
            kids.Add($"{objects.Count} 0 R");
        }
        objects[1] = $"<< /Type /Pages /Kids [{string.Join(' ', kids)}] /Count {kids.Count} >>";
        var pdf = new StringBuilder("%PDF-1.4" + nl);
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{i + 1} 0 obj{nl}{objects[i]}{nl}endobj{nl}");
        }
        var xref = pdf.Length;
        pdf.Append($"xref{nl}0 {objects.Count + 1}{nl}0000000000 65535 f {nl}");
        foreach (var offset in offsets)
            pdf.Append($"{offset:D10} 00000 n {nl}");
        pdf.Append($"trailer{nl}<< /Size {objects.Count + 1} /Root 1 0 R /Info 3 0 R >>{nl}startxref{nl}{xref}{nl}%%EOF{nl}");
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, Encoding.Latin1.GetBytes(pdf.ToString()));
        return path;
    }

    [Fact]
    public async Task A_cleaned_pdf_has_no_author_creator_producer_or_xmp()
    {
        var dir = fx.NewFolder();
        var source = MakeTaggedPdf(dir);
        var preset = CleanTool.ConversionOf(Tool(), "pdf", Planner(), null);
        var job = await fx.ConvertAsync([source], preset);
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var output = Assert.Single(job.Outputs);
        Assert.Equal("doc.clean.pdf", Path.GetFileName(output));

        using (var pdf = PigDocument.Open(output))
        {
            var info = pdf.Information;
            Assert.True(string.IsNullOrWhiteSpace(info.Author), $"author: {info.Author}");
            Assert.True(string.IsNullOrWhiteSpace(info.Creator), $"creator: {info.Creator}");
            Assert.True(string.IsNullOrWhiteSpace(info.Title), $"title: {info.Title}");
            Assert.True(string.IsNullOrWhiteSpace(info.Producer), $"producer: {info.Producer}");
        }
        var text = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));
        Assert.DoesNotContain(Person, text);
        Assert.DoesNotContain("LeakyWriter", text);
        Assert.DoesNotContain("PDFsharp", text);
        // Blanking PDFsharp's name keeps the file whole: its producer holds parentheses of its own.
        using var reopened = Filee.Engines.Pdf.PdfSharpConverter.Open(output, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import, TestContext.Current.CancellationToken);
        Assert.Equal(1, reopened.PageCount);
    }
}
