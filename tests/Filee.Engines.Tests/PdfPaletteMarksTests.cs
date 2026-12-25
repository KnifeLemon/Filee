using System.Text;
using Filee.Engines.Pdf;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using UglyToad.PdfPig.Graphics.Colors;

namespace Filee.Engines.Tests;

/// <summary>PDFsharp takes a palette that starts with a byte order mark for text and writes other colours: they go back in.</summary>
public class PdfPaletteMarksTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    public static TheoryData<string, bool, string> Palettes()
    {
        var data = new TheoryData<string, bool, string>();
        foreach (var first in new[] { "FFFEFA", "FEFF10", "EFBBBF", "FFFFFF", "0FFE10" })
        {
            foreach (var space in new[] { "/DeviceRGB", "[/CalRGB <</WhitePoint [0.95 1 1.09]>>]" })
            {
                data.Add(first, true, space);
                data.Add(first, false, space);
            }
        }
        return data;
    }

    /// <summary>A page with a 5 × 1 picture whose five colours start with <paramref name="first"/>.</summary>
    private static (string Path, byte[] Palette) Picture(string folder, string first, bool hex, string space)
    {
        // An odd number of bytes, a parenthesis, a backslash, line ends and bytes UTF-8 can't have.
        var palette = Convert.FromHexString(first + "0D0A28" + "5C2980" + "D8DC00" + "C3FF0D");
        var text = new StringBuilder();
        foreach (var b in palette)
            text.Append(b is (byte)'(' or (byte)')' or (byte)'\\' ? "\\" + (char)b : b is 0x0D ? "\\r" : b is 0xFE ? "\\376" : ((char)b).ToString());
        var written = hex ? $"<{Convert.ToHexString(palette)}>" : $"({text})";

        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        void Object(string body)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{offsets.Count} 0 obj\n{body}\nendobj\n");
        }
        const string draw = "100 0 0 20 0 0 cm /P Do";
        Object("<</Type/Catalog/Pages 2 0 R>>");
        Object("<</Type/Pages/Kids[3 0 R]/Count 1>>");
        Object("<</Type/Page/Parent 2 0 R/MediaBox[0 0 100 20]/Resources<</XObject<</P 5 0 R>>>>/Contents 4 0 R>>");
        Object($"<</Length {draw.Length}>>stream\n{draw}\nendstream");
        Object($"<</Type/XObject/Subtype/Image/Width 5/Height 1/BitsPerComponent 8/ColorSpace[/Indexed {space} 4 {written}]/Length 5>>stream\n\0\u0001\u0002\u0003\u0004\nendstream");
        var xref = pdf.Length;
        pdf.Append($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append($"{offset:0000000000} 00000 n \n");
        pdf.Append($"trailer\n<</Size {offsets.Count + 1}/Root 1 0 R>>\nstartxref\n{xref}\n%%EOF\n");
        var path = Path.Combine(folder, "palette.pdf");
        File.WriteAllBytes(path, Encoding.Latin1.GetBytes(pdf.ToString()));
        return (path, palette);
    }

    private static byte[] PaletteOf(string pdf)
    {
        using var document = UglyToad.PdfPig.PdfDocument.Open(pdf);
        var image = Assert.Single(document.GetPage(1).GetImages());
        return [.. Assert.IsType<IndexedColorSpaceDetails>(image.ColorSpaceDetails).ColorTable];
    }

    [Theory]
    [MemberData(nameof(Palettes))]
    public void A_palette_keeps_its_colours(string first, bool hex, string space)
    {
        var folder = fx.NewFolder();
        var (path, palette) = Picture(folder, first, hex, space);
        Assert.Equal(palette, PaletteOf(path));

        var changed = Path.Combine(folder, "changed.pdf");
        using (var document = PdfSharpConverter.Open(path, PdfDocumentOpenMode.Modify, TestContext.Current.CancellationToken))
            document.Save(changed);
        Assert.Equal(palette, PaletteOf(changed));

        var copied = Path.Combine(folder, "copied.pdf");
        using (var document = PdfSharpConverter.Open(path, PdfDocumentOpenMode.Import, TestContext.Current.CancellationToken))
        using (var copy = new PdfDocument())
        {
            copy.AddPage(document.Pages[0]);
            copy.Save(copied);
        }
        Assert.Equal(palette, PaletteOf(copied));
    }

    [Fact]
    public void A_palette_is_found_wherever_it_is_in_the_file()
    {
        const int window = 1024 * 1024;
        foreach (var before in new[] { 0, window - 20, window - 1, window, window + 8 * 1024 - 5, 2 * window - 9 })
        {
            using var file = new MemoryStream();
            file.Write(new byte[before]);
            file.Write("/Indexed /DeviceRGB 1 <FFFE41004200>"u8);
            file.Position = 0;
            var found = Assert.Single(PdfPaletteMarks.Find(file, TestContext.Current.CancellationToken));
            Assert.Equal(("AB", "\u00ff\u00feA\0B\0"), (found.Key, found.Value));
        }
    }
}
