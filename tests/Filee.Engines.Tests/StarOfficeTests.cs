// StarOffice / OpenOffice.org 1.x files (.sxw, .sxc, .sxi, .sxd; #2057) read as the OpenDocument packages their XML
// translates into (Odf/StarOfficePackage, Odf/StarOfficeXml): text, formatting, lists, notes, tables, frames, sheets,
// slides and drawings arrive; every target ODT has is reached without LibreOffice; other, encrypted and hostile files are
// refused. Every input is built in code (StarOfficeBuilder).

using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Documents;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Hwp.Hwpx.Odt;
using Filee.Engines.Odf;
using Filee.Engines.Office;
using Filee.Engines.Slides;
using SkiaSharp;
using static Filee.Engines.Tests.MarkupTestKit;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace Filee.Engines.Tests;

[Collection("EngineEnvironment")]
public class StarOfficeTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly XNamespace Office = OdfNamespaces.Office;
    private static readonly XNamespace Style = OdfNamespaces.Style;
    private static readonly XNamespace Fo = OdfNamespaces.Fo;

    private static class OdfNamespaces
    {
        public static readonly XNamespace Office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
        public static readonly XNamespace Style = "urn:oasis:names:tc:opendocument:xmlns:style:1.0";
        public static readonly XNamespace Fo = "urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0";
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Save(byte[] file, string name)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, file);
        return path;
    }

    private HDocument ReadText(byte[] file)
    {
        var folder = fx.NewFolder();
        var path = Save(file, "letter.sxw");
        return OdfVariants.Read(path, "sxw", folder, package => OdtReader.Read(package, Path.Combine(folder, "media")), Token);
    }

    private static HParagraph Paragraph(HDocument document, string start) =>
        Paragraphs(document).First(p => InlineText(p.Inlines).StartsWith(start, StringComparison.Ordinal));

    private static HText Run(HParagraph paragraph, string text) => paragraph.Inlines.OfType<HText>().First(t => t.Text.Contains(text, StringComparison.Ordinal));

    private static byte[] Text(string body, string styles = "") =>
        StarOfficeBuilder.Package("writer", StarOfficeBuilder.Content("text", styles, body), StarOfficeBuilder.TextStyles());

    // ───────────────────────── Text ─────────────────────────

    [Fact]
    public void A_text_keeps_its_headings_formatting_and_paragraph_layout()
    {
        var document = ReadText(StarOfficeBuilder.Writer());

        Assert.Equal("Work day", document.Title);
        Assert.Equal([1, 2], Paragraphs(document).Where(p => p.HeadingLevel > 0).Select(p => p.HeadingLevel));
        var heading = Run(Paragraph(document, "Spring work day"), "Spring");
        Assert.Equal((true, 1800, "#1F4E79"), (heading.Format.Bold, heading.Format.Size, heading.Format.Color));

        var meet = Paragraph(document, "Meet at");
        Assert.True(Run(meet, "north gate").Format.Bold);
        Assert.True(Run(meet, "gloves").Format.Underline);
        Assert.True(Run(meet, "no dogs").Format.Strike);
        var hat = Run(meet, "a hat").Format;
        Assert.Equal((true, "#0000FF"), (hat.Italic, hat.Color));
        Assert.Equal("http://example.org/plan", meet.Inlines.OfType<HLink>().Single().Target);

        // 0.5 inch and 0.0835 inch in HWPUNIT (1/7200 inch).
        var centred = Paragraph(document, "Centred on yellow").Format;
        Assert.Equal(HAlign.Center, centred.Align);
        Assert.Equal((3600, "#FFF2CC"), (centred.Left, centred.Fill));
        Assert.Contains(Paragraph(document, "Seeds").Inlines, i => i is HTab);
    }

    [Fact]
    public void Its_lists_notes_table_and_pictures_arrive()
    {
        var document = ReadText(StarOfficeBuilder.Writer());
        var texts = Texts(document);
        foreach (var text in new[] { "Dig the beds", "by the fence", "Paint the shed", "Spades", "Bed", "Planting", "7", "Beans", "Peas", "Tea at four", "The south gate stays closed.", "Thanks to all" })
            Assert.Contains(texts, t => t.Contains(text, StringComparison.Ordinal));

        Assert.Equal(["Dig the beds", "by the fence", "Paint the shed", "Spades", "Brushes"],
            Paragraphs(document).Where(p => p.List is not null).Select(p => InlineText(p.Inlines)));
        Assert.Equal([0, 1, 0, 0, 0], Paragraphs(document).Where(p => p.List is not null).Select(p => p.List!.Level));

        var notes = Paragraphs(document).SelectMany(p => p.Inlines).OfType<HNote>().ToList();
        Assert.Equal([false, true], notes.Select(n => n.Endnote));

        var table = document.Sections.SelectMany(s => s.Blocks).OfType<HTable>().Single();
        Assert.Equal((2, 2), (table.Rows.Count, table.Rows[0].Cells.Count));
        Assert.Single(table.Rows[1].Cells[1].Blocks.OfType<HTable>()); // the table in the cell
    }

    [Theory]
    [InlineData("work day.sxw", "writer")]
    [InlineData("work day.stw", "writer.template")]
    public async Task A_text_reaches_every_target_without_libreoffice_or_pandoc(string name, string type)
    {
        var source = Save(StarOfficeBuilder.Writer(type), name);
        await ConvertsEverywhereWithoutPandocAsync(fx, source, "Spring work day", "Paint the shed", "Peas", "Tea at four");
        foreach (var target in new[] { "odt", "ott", "fodt", "rtf", "txt", "epub", "pptx", "xlsx" })
            Assert.True(new FileInfo(await ConvertAsync(WithoutPandoc(fx), source, target)).Length > 0, target);
    }

    [Fact]
    public void Odt_from_a_text_is_opendocument_throughout()
    {
        var source = Save(StarOfficeBuilder.Writer(), "work.sxw");
        var odt = Path.Combine(fx.NewFolder(), "work.odt");
        OdfVariants.Convert(source, "sxw", odt, "odt", cancellationToken: Token);

        using var zip = ZipFile.OpenRead(odt);
        Assert.Equal("mimetype", zip.Entries[0].FullName);
        Assert.Equal(["META-INF/manifest.xml", "Pictures/beds.png", "content.xml", "meta.xml", "mimetype", "styles.xml"], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        foreach (var part in new[] { "content.xml", "styles.xml", "meta.xml", "META-INF/manifest.xml" })
        {
            using var reader = new StreamReader(zip.GetEntry(part)!.Open());
            var xml = reader.ReadToEnd();
            Assert.DoesNotContain("openoffice.org/200", xml.Replace("http://openoffice.org/2004/calc", "", StringComparison.Ordinal), StringComparison.Ordinal);
            Assert.DoesNotContain("<!DOCTYPE", xml, StringComparison.Ordinal);
            Assert.DoesNotContain("inch", xml, StringComparison.Ordinal);
            Assert.DoesNotContain("style:properties", xml, StringComparison.Ordinal);
        }
        using var content = zip.GetEntry("content.xml")!.Open();
        var root = XDocument.Load(content).Root!;
        Assert.Equal("text", Assert.Single(root.Element(Office + "body")!.Elements()).Name.LocalName);
        var underlined = root.Descendants(Style + "style").Single(s => (string?)s.Attribute(Style + "name") == "T2").Element(Style + "text-properties")!;
        Assert.Equal(("wave", "bold", "#ff0000"), ((string?)underlined.Attribute(Style + "text-underline-style"), (string?)underlined.Attribute(Style + "text-underline-width"),
            (string?)underlined.Attribute(Style + "text-underline-color")));
        var cell = root.Descendants(Style + "style").Single(s => (string?)s.Attribute(Style + "name") == "Table1.A1").Element(Style + "table-cell-properties")!;
        Assert.Equal(("middle", "0.0139in solid #1f4e79"), ((string?)cell.Attribute(Style + "vertical-align"), (string?)cell.Attribute(Fo + "border")));
    }

    [Fact]
    public void Every_underline_and_strikethrough_word_is_known()
    {
        string[] words =
        [
            "none", "single", "double", "dotted", "dash", "long-dash", "dot-dash", "dot-dot-dash", "wave", "bold", "bold-dotted", "bold-dash", "bold-long-dash",
            "bold-dot-dash", "bold-dot-dot-dash", "bold-wave", "double-wave", "small-wave",
        ];
        var styles = string.Concat(words.Select((w, i) => $"<style:style style:name=\"U{i}\" style:family=\"text\"><style:properties style:text-underline=\"{w}\"/></style:style>"));
        var document = ReadText(Text("<text:p>" + string.Concat(words.Select((w, i) => $"<text:span text:style-name=\"U{i}\">{w}!</text:span>")) + "</text:p>", styles));
        var runs = Paragraphs(document).Single().Inlines.OfType<HText>().ToList();
        Assert.NotEqual(true, runs.First(r => r.Text.StartsWith("none", StringComparison.Ordinal)).Format.Underline);
        Assert.All(runs.Where(r => !r.Text.StartsWith("none", StringComparison.Ordinal)), r => Assert.True(r.Format.Underline, r.Text));
    }

    // ───────────────────────── Sheets, slides, drawings ─────────────────────────

    [Fact]
    public async Task A_sheet_keeps_its_values_formats_and_sheets()
    {
        var source = Save(StarOfficeBuilder.Calc(), "fees.sxc");
        var book = SpreadsheetConverter.Read(source, "sxc", Token);
        Assert.Equal(["Fees", "Notes"], book.Sheets.Select(s => s.Name));

        // A CSV per sheet.
        var csv = await fx.ConvertAsync([source], new Preset { TargetFormat = "csv" });
        Assert.Equal(2, csv.Outputs.Count());
        var text = await File.ReadAllTextAsync(csv.Outputs.First(), Token);
        Assert.Contains("North 7", text);
        Assert.Contains("12.50", text);
        Assert.Contains("05/01/2004", text);
        foreach (var target in new[] { "xlsx", "ods", "pdf", "html" })
            Assert.True(new FileInfo(await ConvertAsync(WithoutPandoc(fx), source, target)).Length > 0, target);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_slide_and_a_drawing_page_are_drawn_where_the_file_puts_things(bool presentation)
    {
        var path = Save(StarOfficeBuilder.Slide(presentation), presentation ? "garden.sxi" : "garden.sxd");
        var deck = Odf.Draw.OdfDrawReader.Read(path, cancellationToken: Token);
        Assert.Equal((11.0236 * 72, 8.2677 * 72), (deck.Width, deck.Height), (a, b) => Math.Abs(a.Item1 - b.Item1) < 0.5 && Math.Abs(a.Item2 - b.Item2) < 0.5);

        using var shaper = new Typesetting.Shaper();
        using var renderer = new SlideRenderer(new Typesetting.FontResolver(), shaper, Token);
        using var bitmap = new SKBitmap((int)deck.Width, (int)deck.Height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            renderer.Render(deck, deck.Slides[0]).Draw(canvas);
        }
        // The red box at (6.5, 2.5) inch is half see-through; the picture under it runs from light to dark green.
        var red = bitmap.GetPixel((int)(6.7 * 72), (int)(3.8 * 72));
        Assert.True(red.Red > 240 && red.Green is > 100 and < 155 && red.Blue is > 100 and < 155, red.ToString());
        var picture = bitmap.GetPixel((int)(7.5 * 72), (int)(5.1 * 72));
        Assert.True(picture.Green > picture.Red + 20 && picture.Green > picture.Blue + 20, picture.ToString());
        Assert.Equal(SKColors.White, bitmap.GetPixel(5, 5));
    }

    [Theory]
    [InlineData(true, "Garden year")]
    [InlineData(false, "Garden plan")]
    public async Task Slides_and_drawings_convert_without_libreoffice(bool presentation, string title)
    {
        var source = Save(StarOfficeBuilder.Slide(presentation), presentation ? "garden.sxi" : "garden.sxd");
        var catalog = WithoutPandoc(fx);
        var renderer = Infrastructure.EngineEnvironment.FileeRenderer;
        Infrastructure.EngineEnvironment.FileeRenderer = true;
        try
        {
            catalog.Refresh();
            foreach (var target in presentation ? new[] { "pdf", "png", "odp", "docx" } : ["pdf", "png", "svg", "odg"])
            {
                var output = await ConvertAsync(catalog, source, target);
                Assert.True(new FileInfo(output).Length > 0, target);
                if (target == "pdf")
                {
                    using var pdf = PigDocument.Open(output);
                    Assert.Contains(title.Replace(" ", "", StringComparison.Ordinal), pdf.GetPage(1).Text.Replace(" ", "", StringComparison.Ordinal), StringComparison.Ordinal);
                }
            }
        }
        finally
        {
            Infrastructure.EngineEnvironment.FileeRenderer = renderer;
            fx.Catalog.Refresh();
        }
    }

    // ───────────────────────── Other files ─────────────────────────

    [Fact]
    public void Other_kinds_encrypted_and_damaged_files_are_refused_with_the_reason()
    {
        string Refused(byte[] file) => Assert.Throws<InvalidDataException>(() => ReadText(file)).Message;

        Assert.Contains("holds a spreadsheet", Refused(StarOfficeBuilder.Calc()));
        Assert.Contains("not a ZIP", Refused("plain text"u8.ToArray()));
        Assert.Contains("content.xml", Refused(StarOfficeBuilder.Package("writer", null)));
        Assert.Contains("not valid XML", Refused(StarOfficeBuilder.Package("writer", "<office:document-content")));
        Assert.Contains("application/x-other", Refused(Repack(StarOfficeBuilder.Writer(), "mimetype", "application/x-other")));
        Assert.Contains("password", Refused(Repack(StarOfficeBuilder.Writer(), "META-INF/manifest.xml",
            "<manifest:manifest xmlns:manifest=\"http://openoffice.org/2001/manifest\"><manifest:file-entry manifest:full-path=\"content.xml\"><manifest:encryption-data/></manifest:file-entry></manifest:manifest>")));
    }

    [Fact]
    public void An_opendocument_file_named_sxw_is_read_as_it_is()
    {
        var odt = OdtTests.DocumentBuilder().Save(Path.Combine(fx.NewFolder(), "doc.odt"));
        Assert.Equal(Texts(OdtReader.Read(odt, Path.Combine(fx.NewFolder(), "media"))), Texts(ReadText(File.ReadAllBytes(odt))));
    }

    [Fact]
    public void An_entity_of_the_dtd_is_never_expanded()
    {
        var content = StarOfficeBuilder.Content("text", "", "<text:p>&boom;</text:p>")
            .Replace("\"office.dtd\">", "\"office.dtd\" [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY boom \"&a;&a;&a;\"><!ENTITY file SYSTEM \"file:///c:/windows/win.ini\">]>", StringComparison.Ordinal);
        Assert.Contains("not valid XML", Assert.Throws<InvalidDataException>(() => ReadText(StarOfficeBuilder.Package("writer", content))).Message);
        // Declared and not used, the DTD is passed over.
        Assert.Contains("fine", Texts(ReadText(StarOfficeBuilder.Package("writer", content.Replace("&boom;", "fine", StringComparison.Ordinal)))));
    }

    [Fact]
    public void Deep_wide_and_large_files_stay_within_the_limits()
    {
        var limits = DocumentLimits.Default;
        var deep = Text(string.Concat(Enumerable.Repeat("<text:section>", limits.MaxXmlDepth + 10)) + string.Concat(Enumerable.Repeat("</text:section>", limits.MaxXmlDepth + 10)));
        Assert.Equal("error.document_too_complex", Assert.Throws<ConversionRefusedException>(() => ReadText(deep)).ErrorKey);

        // A hundred thousand frames in one paragraph translate in time that grows with their number, not its square.
        var frames = Text("<text:p>" + string.Concat(Enumerable.Repeat("<draw:text-box svg:width=\"1inch\"><text:p>x</text:p></draw:text-box>", 100_000)) + "</text:p>");
        var source = Save(frames, "frames.sxw");
        var started = DateTime.UtcNow;
        OdfVariants.Convert(source, "sxw", source + ".odt", "odt", cancellationToken: Token);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(20), $"took {DateTime.UtcNow - started}");

        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => OdfVariants.Convert(source, "sxw", source + ".2.odt", "odt", cancellationToken: cancel.Token));
        Assert.False(File.Exists(source + ".2.odt"));
    }

    [Fact]
    public void Mutated_files_are_read_or_refused()
    {
        new FuzzHarness(fx, 60, 20261222).Files("staroffice", "sxw", [StarOfficeBuilder.Writer(), Text("<text:p>short</text:p>")], FuzzHarness.Packages,
            (input, media) => OdfVariants.Read(input, "sxw", media, package => OdtReader.Read(package, Path.Combine(media, "m"))));
    }

    [Fact]
    public void The_formats_are_read_only_and_take_only_built_in_engines()
    {
        var planner = fx.Catalog.CreatePlanner([]);
        foreach (var id in new[] { "sxw", "sxc", "sxi", "sxd" })
        {
            Assert.False(FormatRegistry.Get(id).Writable);
            Assert.DoesNotContain(fx.Converters.Where(c => c is not IEnvelopeOpener).SelectMany(c => c.Edges), e => e.To == id);
            Assert.DoesNotContain(fx.Converters.Where(c => c.Id is "libreoffice" or "pandoc").SelectMany(c => c.Edges), e => e.From == id);
        }
        Assert.Equal(["odf-variants"], planner.Plan("sxw", "odt")!.Steps.Select(s => s.Converter.Id));
        Assert.Equal(["odf-variants"], planner.Plan("sxc", "ods")!.Steps.Select(s => s.Converter.Id));
        Assert.Equal(["odf-variants"], planner.Plan("sxi", "odp")!.Steps.Select(s => s.Converter.Id));
        Assert.Equal(["odf-variants"], planner.Plan("sxd", "odg")!.Steps.Select(s => s.Converter.Id));
    }

    private static byte[] Repack(byte[] file, string part, string content)
    {
        using var stream = new MemoryStream();
        stream.Write(file);
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            zip.GetEntry(part)!.Delete();
            using var entry = zip.CreateEntry(part).Open();
            entry.Write(Encoding.UTF8.GetBytes(content));
        }
        return stream.ToArray();
    }
}
