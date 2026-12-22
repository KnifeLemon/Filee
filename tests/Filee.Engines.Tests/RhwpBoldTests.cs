// Bold text in a font without a bold style (SimSun, SimHei, KaiTi, FangSong): rhwp draws an outline of 2 % of the font
// size around each letter, too thin to see (issue #2346). RhwpBold widens exactly those outlines.

using System.Text;
using Filee.Engines.Hwp;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Tests;

public class RhwpBoldTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static string Letter(string width, string size, int mode = 2) =>
        $"q\nq\n/cs0 cs\n/cs0 CS\n0 0 0 scn\n0 0 0 SCN\n{width} w\n4 M\n0 J\n1 j\n[] 0 d\n{mode} Tr\nq\nBT\n" +
        $"1 0 0 -1 96 153.33333 Tm\n/fo0 {size} Tf\n(\\000\\001) Tj\nET\nQ\nQ\nQ\n";

    private static string? Widen(string content) =>
        RhwpBold.WidenContent(Encoding.Latin1.GetBytes(content)) is { } bytes ? Encoding.Latin1.GetString(bytes) : null;

    [Fact]
    public void The_imitated_bold_gets_an_outline_that_shows()
    {
        Assert.Equal(Letter("1.0667", "26.666666"), Widen(Letter("0.5333333", "26.666666")));
        Assert.Equal(Letter("0.5333", "13.333333") + Letter("2", "50"), Widen(Letter("0.26666665", "13.333333") + Letter("1", "50")));
    }

    [Fact]
    public void Other_outlines_and_plain_text_stay()
    {
        Assert.Null(Widen(Letter("1.5", "26.666666")));           // an outline the document asks for
        Assert.Null(Widen(Letter("0.5333333", "26.666666", 1)));  // outlined letters, not filled
        Assert.Null(Widen("BT\n1 0 0 -1 96 118 Tm\n/fo0 26.666666 Tf\n(\\000\\001) Tj\nET\n"));
        Assert.Null(Widen("0.5333333 w\n4 M\n0 J\n1 j\n[] 0 d\n96 96 m\n200 96 l\nS\n")); // a line
    }

    [Fact]
    public void Only_a_pdf_with_such_bold_is_written_again()
    {
        var bold = Pdf("bold.pdf", Letter("0.5333333", "26.666666"));
        RhwpBold.Widen(bold, TestContext.Current.CancellationToken);
        using (var document = PdfReader.Open(bold, PdfDocumentOpenMode.Import))
        {
            var form = document.Internals.GetAllObjects().OfType<PdfDictionary>().Single(d => d.Elements.GetName("/Subtype") == "/Form");
            Assert.Contains("1.0667 w", Encoding.Latin1.GetString(form.Stream.UnfilteredValue));
        }

        var plain = Pdf("plain.pdf", Letter("1.5", "26.666666"));
        var before = File.ReadAllBytes(plain);
        RhwpBold.Widen(plain, TestContext.Current.CancellationToken);
        Assert.Equal(before, File.ReadAllBytes(plain));

        var broken = Path.Combine(fx.NewFolder(), "broken.pdf");
        File.WriteAllText(broken, "not a PDF");
        RhwpBold.Widen(broken, TestContext.Current.CancellationToken);
        Assert.Equal("not a PDF", File.ReadAllText(broken));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(broken)!));
    }

    /// <summary>A page that places a form with the text in it, as rhwp writes one.</summary>
    private string Pdf(string name, string content)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        using var document = new PdfDocument();
        var page = document.AddPage();
        var form = new PdfDictionary(document);
        form.Elements.SetName("/Type", "/XObject");
        form.Elements.SetName("/Subtype", "/Form");
        form.Elements["/BBox"] = new PdfArray(document, new PdfInteger(0), new PdfInteger(0), new PdfInteger(1), new PdfInteger(1));
        form.CreateStream(Encoding.Latin1.GetBytes(content));
        document.Internals.AddObject(form);
        var forms = new PdfDictionary(document);
        forms.Elements["/S1"] = form.Reference;
        page.Resources.Elements["/XObject"] = forms;
        page.Contents.AppendContent().CreateStream("595.3 0 0 841.9 0 0 cm\n/S1 Do"u8.ToArray());
        document.Save(path);
        return path;
    }
}
