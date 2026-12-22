// Issue #2406: a page whose /Annots and the catalog's /AcroForm /Fields name an object the file does not have (a Chinese
// e-invoice points them at its own xref stream) made PDFsharp throw KeyNotFoundException when the page was imported.

using System.Text;
using Filee.Engines.Pdf;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Tests;

[Collection(nameof(PdfMergeStructureCollection))]
public class PdfMergeDanglingRefTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    [Fact]
    public void Merge_DropsAnnotationsAndFieldsThatPointAtMissingObjects_KeepsValidOnes()
    {
        var folder = fx.NewFolder();
        // Object 5 is the one the page and the form name; the file has no such object.
        var dangling = RawPdf.Write(Path.Combine(folder, "dangling.pdf"),
        [
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R 4 0 R] >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Annots [5 0 R 4 0 R] >>",
            "<< /Type /Annot /Subtype /Text /Rect [10 10 20 20] /Contents (kept) >>",
        ]);
        var plain = RawPdf.Write(Path.Combine(folder, "plain.pdf"),
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Annots [4 0 R] >>",
            "<< /Type /Annot /Subtype /Text /Rect [30 30 40 40] /Contents (other) >>",
        ]);
        var output = Path.Combine(folder, "merged.pdf");

        PdfSharpConverter.Merge([new(dangling, "a"), new(plain, "b")], output, false, null, TestContext.Current.CancellationToken);

        using var merged = PdfReader.Open(output, PdfDocumentOpenMode.Import);
        Assert.Equal(2, merged.PageCount);
        foreach (var page in merged.Pages)
        {
            var annots = Assert.IsType<PdfArray>(Resolve(page.Elements["/Annots"]));
            Assert.Single(annots.Elements);
            Assert.Equal("Text", ((PdfName)Resolve(((PdfDictionary)Resolve(annots.Elements[0])!).Elements["/Subtype"])!).Value.TrimStart('/'));
        }
    }

    [Fact]
    public void Merge_DropsAnnotationsAndFieldsThatPointAtTheFilesOwnXrefStream()
    {
        var folder = fx.NewFolder();
        var invoice = Path.Combine(folder, "invoice.pdf");
        File.WriteAllBytes(invoice, XrefStreamPdf());
        var output = Path.Combine(folder, "merged.pdf");

        PdfSharpConverter.Merge([new(invoice, "a"), new(invoice, "b")], output, false, null, TestContext.Current.CancellationToken);

        using var merged = PdfReader.Open(output, PdfDocumentOpenMode.Import);
        Assert.Equal(2, merged.PageCount);
    }

    // The shape from #2406: the page's /Annots and the form's /Fields both name object 5, the cross-reference stream.
    private static byte[] XrefStreamPdf()
    {
        string[] bodies =
        [
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R] >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R /Annots [5 0 R] >>",
            "<< /Length 0 >>\nstream\n\nendstream",
        ];
        using var pdf = new MemoryStream();
        void Put(string text) => pdf.Write(Encoding.Latin1.GetBytes(text));
        Put("%PDF-1.5\n");
        var offsets = new List<int>();
        for (var i = 0; i < bodies.Length; i++)
        {
            offsets.Add((int)pdf.Length);
            Put($"{i + 1} 0 obj\n{bodies[i]}\nendobj\n");
        }
        var xref = (int)pdf.Length;
        offsets.Add(xref);
        var rows = new List<byte> { 0, 0, 0, 255 };
        foreach (var offset in offsets)
            rows.AddRange([1, (byte)(offset >> 8), (byte)offset, 0]);
        Put($"5 0 obj\n<< /Type /XRef /Size 6 /W [1 2 1] /Root 1 0 R /Length {rows.Count} >>\nstream\n");
        pdf.Write(rows.ToArray());
        Put($"\nendstream\nendobj\nstartxref\n{xref}\n%%EOF\n");
        return pdf.ToArray();
    }

    private static PdfItem? Resolve(PdfItem? item) => item is PdfReference reference ? reference.Value : item;
}
