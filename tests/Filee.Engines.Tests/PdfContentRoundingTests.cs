// Compress PDF shortens the numbers of drawn paths (#2405): drawings exported with 4 to 6 decimals per coordinate are
// most of some brochures. Only path coordinates change, to a hundredth of a point where they are drawn; text, strings,
// matrices and inline images stay byte for byte.

using System.Text;
using System.Text.RegularExpressions;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Pdf;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Tests;

public class PdfContentRoundingTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static string Round(string content, int decimals = 2) =>
        Encoding.Latin1.GetString(PdfContentRounding.Round(Encoding.Latin1.GetBytes(content), decimals, 1));

    [Fact]
    public void Only_path_coordinates_are_rounded()
    {
        var rounded = Round("q 1 0 0 1 10.12345 20.6789 cm 0.123456 -1.98765 m 3.333333 4.004 l 0.004 0 -0.004 2 5.5 6.25 c h f Q\n" +
            "BT /F1 12 Tf 1.23456 2.34567 Td (3.14159 2.71828 l) Tj ET\n0.123456 0.5 0.25 rg");

        Assert.Equal("q\n1 0 0 1 10.12345 20.6789 cm\n.12 -1.99 m\n3.33 4 l\n0 0 0 2 5.5 6.25 c\nh\nf\nQ\n" +
            "BT\n/F1 12 Tf\n1.23456 2.34567 Td\n(3.14159 2.71828 l) Tj\nET\n0.123456 0.5 0.25 rg\n", rounded);
    }

    [Fact]
    public void Hairlines_drawn_as_thin_rectangles_keep_their_thickness()
    {
        var rounded = Round("10.12345 20.56789 100.98765 0.00412 re f 10.12345 20.56789 -0.00312 50.55555 re f 1.23456 0.00412 7.5 0 re f");

        Assert.Equal("10.12 20.57 100.99 0.00412 re\nf\n10.12 20.57 -0.00312 50.56 re\nf\n1.23 0 7.5 0 re\nf\n", rounded);
    }

    [Fact]
    public void Paths_drawn_enlarged_keep_more_decimals()
    {
        var rounded = Round("q 10 0 0 10 0 0 cm 1.23456 2.34567 m Q 1.23456 2.34567 l");

        Assert.Contains("1.235 2.346 m", rounded);
        Assert.Contains("1.23 2.35 l", rounded);
    }

    [Fact]
    public void Scale_factors_text_matrices_and_font_sizes_keep_every_digit()
    {
        // Drawn at 0.0012 of their size, the path's coordinates need no decimals; the matrix itself must stay exact.
        var rounded = Round("q 0.0012 0 0 0.0012 0 0 cm 12345.678 98765.4321 m Q BT 0.0012 0 0 0.0012 5.5 6.6 Tm /F1 0.75 Tf ET");

        Assert.Equal("q\n0.0012 0 0 0.0012 0 0 cm\n12346 98765 m\nQ\nBT\n0.0012 0 0 0.0012 5.5 6.6 Tm\n/F1 0.75 Tf\nET\n", rounded);
    }

    [Fact]
    public void Inline_images_stay_as_they_are()
    {
        var image = "BI /W 2 /H 1 /BPC 8 /CS /G ID \x01\x02 1.234567 l EI";

        Assert.Contains(image, Round("0.123456 0 m " + image + " 1.987654 0 l"));
    }

    [Fact]
    public async Task Curves_in_a_form_get_shorter()
    {
        var dir = fx.NewFolder();
        var source = Path.Combine(dir, "drawing.pdf");
        using (var document = new PdfDocument())
        {
            var page = document.AddPage();
            var form = new XForm(document, XUnit.FromPoint(500), XUnit.FromPoint(500));
            using (var graphics = XGraphics.FromForm(form))
            {
                var random = new Random(1);
                for (var i = 0; i < 2000; i++)
                    graphics.DrawBezier(XPens.Black, random.NextDouble() * 500, random.NextDouble() * 500, random.NextDouble() * 500,
                        random.NextDouble() * 500, random.NextDouble() * 500, random.NextDouble() * 500, random.NextDouble() * 500, random.NextDouble() * 500);
            }
            using (var graphics = XGraphics.FromPdfPage(page))
                graphics.DrawImage(form, 50, 100, 500, 500);
            document.Save(source);
        }

        var job = await fx.ConvertAsync([source], new Preset
        {
            TargetFormat = "pdf",
            Pdf = { Compression = PdfCompression.Ebook },
            Output = { FileNamePattern = "{name}_compressed" },
        });

        Assert.Equal(JobState.Completed, job.State);
        var output = job.Outputs.Single();
        Assert.True(new FileInfo(output).Length < new FileInfo(source).Length * 0.85, $"{new FileInfo(output).Length} of {new FileInfo(source).Length}");
        using (var pdf = PdfReader.Open(output, PdfDocumentOpenMode.Import))
        {
            var forms = pdf.Internals.GetAllObjects().OfType<PdfDictionary>()
                .Where(d => d.Elements.GetName("/Subtype") == "/Form" && d.Stream is not null).ToList();
            var content = Encoding.Latin1.GetString(Assert.Single(forms).Stream.UnfilteredValue);
            Assert.Contains(" c\n", content);
            Assert.DoesNotMatch(new Regex(@"\.\d{3}"), content);
        }
    }
}
