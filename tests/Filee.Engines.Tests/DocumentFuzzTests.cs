// Mutation fuzzing of the document readers (HWPX for conversion and for layout, DOCX, HWP, DOC, and the older e-book
// formats CHM, PDB, TCR, RB, SNB with the LZX decoder on its own) and of the PostScript writer's PDF translation:
// seeds are written in code, DocumentFuzzer (packages), HwpFuzzer (HWP records and compound files), DocFuzzer (DOC
// streams), BinaryFuzzer (binary containers) or PdfStreamFuzzer (PDF streams) changes them, and every input must be
// read or refused with InvalidDataException / ConversionRefusedException, in time. The loop is FuzzHarness's: a short,
// fixed run normally, FILEE_FUZZ_SECONDS for a longer random one, FILEE_FUZZ_SEED to repeat, FILEE_FUZZ_OUT to keep
// failing inputs. Readers added later keep their own fuzz file (OdtFuzzTests, RtfFuzzTests, ...) on the same harness.

using System.Globalization;
using Filee.Engines.Ebooks;
using Filee.Engines.Hwp.Binary;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Hwp.Hwpx.Doc;
using Filee.Engines.Hwp.Hwpx.Docx;
using Filee.Engines.Hwp.Hwpx.Markup;
using Filee.Engines.Office.Sheets;
using static Filee.Engines.Tests.DocxBuilder;

namespace Filee.Engines.Tests;

[Trait("Category", "Fuzz")]
public class DocumentFuzzTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    /// <summary>Inputs per reader in a normal test run.</summary>
    private const int QuickIterations = 50;

    [Fact]
    public void HwpxReader_reads_or_refuses_every_mutated_package() =>
        Fuzz("hwpx", "hwpx", HwpxSeeds(), (path, media) => HwpxReader.Read(path, media));

    [Fact]
    public void HwpxReader_for_layout_reads_or_refuses_every_mutated_package() =>
        Fuzz("hwpx-layout", "hwpx", HwpxSeeds(), (path, media) => HwpxReader.ReadForLayout(path, media));

    /// <summary>한글's equation script: the parser, the walks over its tree, and the layout and its drawing.</summary>
    [Fact]
    public void EquationParser_reads_every_mutated_script() =>
        Fuzz("equation", "txt", [System.Text.Encoding.UTF8.GetBytes(EquationSeed)], (path, _) =>
        {
            var tree = EquationParser.Parse(File.ReadAllText(path));
            EquationScript.Script(tree);
            EquationScript.Linear(tree);
            EquationScript.BreakLines(tree, 20_000, 1000);
            using var shaper = new Typesetting.Shaper();
            var box = new Typesetting.MathLayout(new Typesetting.FontResolver(), shaper).Layout(tree, 10, SkiaSharp.SKColors.Black);
            box.Paint(new Rendering.PageContent(200, 200), 0, 0, 1);
        }, FuzzHarness.Text(["{", "}", "{a over b}", " over ", " atop ", "sqrt ", "root 3 of ", "rm ", "it ", "bold ", "rmA", "^", "_", " sup ",
                        " sub ", "#", "&", "~", "`", "\"x\"", "LEFT ( ", " RIGHT )", "LEFT . ", "matrix {", "pmatrix {", "cases {", "pile {",
                        "SUM from ", " to ", "int _", "lim from ", "hat ", "vec ", "not ", "color {1 0 0} ", "binom ", "big ", "alpha",
                        "LEQ", "<=", "->", "...", "1.5"]));

    /// <summary>A script with each kind of structure the parser reads.</summary>
    private const string EquationSeed =
        "f(x)= {cases{x-2&(x>2)#x+3&(x LEQ2)}} + {a+b} over {sqrt {x ^{2} _{i}}} + root 3 of {rm A} + LEFT ( SUM from {i=1} to n i RIGHT ) " +
        "+ int _0 ^1 x dx + lim from {x -> 0} pmatrix{1&0#0&1} + vec AB + hat x + \"if\" ~ x + a atop b + pile{a#b}";

    [Fact]
    public void DocxReader_reads_or_refuses_every_mutated_package() =>
        Fuzz("docx", "docx", DocxSeeds(), (path, media) => DocxReader.Read(path, media));

    [Fact]
    public void HwpReader_reads_or_refuses_every_mutated_file() =>
        Fuzz("hwp", "hwp", HwpSeeds(), (path, media) => HwpReader.ReadForLayout(path, media), (seed, random) => new HwpFuzzer(seed, random).Next);

    /// <summary>
    /// The PostScript writer (PDF → PS): PDFs built in code whose streams PdfStreamFuzzer changes; a page it can't
    /// translate is left empty here (in use it becomes a picture), so only the translation is fuzzed.
    /// </summary>
    [Fact]
    public void PostScriptWriter_translates_or_refuses_every_mutated_pdf() =>
        Fuzz("pdf-ps", "pdf", PostScriptSeeds(), (path, media) =>
        {
            Directory.CreateDirectory(media);
            var writer = new Filee.Engines.Pdf.PostScript.PdfToPostScript(path, 150, null, CancellationToken.None) { RasterFallback = false };
            writer.Write([.. Enumerable.Range(0, Math.Min(writer.PageCount, 4))], Path.Combine(media, "out.ps"), eps: false, media);
        }, (seed, random) => new PdfStreamFuzzer(seed, random).Next);

    /// <summary>The slide reader, the slide capability check and the slide renderer on mutated decks.</summary>
    [Fact]
    public void Slide_reader_reads_or_refuses_every_mutated_deck() =>
        Fuzz("pptx-slides", "pptx", SlideSeeds(), (path, _) =>
        {
            Slides.SlideCapabilities.FirstUnsupported(path);
            var deck = Slides.PptxSlideReader.Read(path);
            using var shaper = new Typesetting.Shaper();
            using var renderer = new Slides.SlideRenderer(new Typesetting.FontResolver(), shaper);
            foreach (var slide in deck.Slides)
            {
                using var bitmap = renderer.Render(deck, slide).Render(12);
            }
        });

    /// <summary>A deck with placeholders, preset and custom shapes, a connector, a picture, a table and a group.</summary>
    private List<byte[]> SlideSeeds()
    {
        var deck = new SlideDeckBuilder();
        var picture = deck.Media(SlideDeckBuilder.TestPicture(16, 10));
        deck.Slide(deck.Placeholder("ctrTitle", SlideDeckBuilder.Paragraph("제목")) + deck.Placeholder("subTitle", SlideDeckBuilder.Paragraph("Subtitle"), 1),
                SlideDeckBuilder.Layout.Title)
            .Slide(deck.Shape("wedgeRoundRectCallout", 10, 10, 200, 100, paragraphs: SlideDeckBuilder.Paragraph("Callout")) +
                   deck.Connector("bentConnector3", 220, 10, 100, 80, "<a:ln w=\"12700\"><a:solidFill><a:srgbClr val=\"000000\"/></a:solidFill><a:tailEnd type=\"triangle\"/></a:ln>") +
                   deck.Picture("rIdPic", 10, 200, 160, 100, "<a:srcRect l=\"10000\"/>") +
                   deck.Table(300, 200, [80, 80], 30, [SlideDeckBuilder.Cell("A") + SlideDeckBuilder.Cell("B")]) +
                   deck.Group(500, 10, 100, 100, 0.5, deck.Shape("star5", 0, 0, 200, 200, styled: true)), SlideDeckBuilder.Layout.Content,
                pictures: new Dictionary<string, string> { ["rIdPic"] = picture });
        var path = deck.Save(Path.Combine(fx.NewFolder(), "seed.pptx"));
        return [File.ReadAllBytes(path)];
    }

    [Fact]
    public void SheetPrinter_prints_or_refuses_every_mutated_xlsx() =>
        Fuzz("xlsx-print", "xlsx", [File.ReadAllBytes(SheetPrintTests.RichXlsx(fx.NewFolder())),
                File.ReadAllBytes(XlsbFuzzTests.NotesAndTables().SaveXlsx(Path.Combine(fx.NewFolder(), "notes.xlsx"))),
                File.ReadAllBytes(XlsbFuzzTests.PivotsAndShapeText().SaveXlsx(Path.Combine(fx.NewFolder(), "pivots.xlsx"))),
                File.ReadAllBytes(SheetConditionalFormatTests.EveryXlsxRule(fx.NewFolder()))],
            (path, _) => SheetPrinter.ToPdf(XlsxReader.Read(path), SheetPrintSource.Of(path)));

    /// <summary>XLS as Filee's own writer makes it (BIFF8 in a compound file), mutated byte by byte, read and printed.</summary>
    [Fact]
    public void SheetPrinter_prints_or_refuses_every_mutated_xls_from_the_writer() =>
        Fuzz("xls-print", "xls", [XlsSeed(XlsWriterTests.Rich()), XlsSeed(XlsxReader.Read(SheetPrintTests.RichXlsx(fx.NewFolder()))),
                File.ReadAllBytes(SheetConditionalFormatTests.EveryXlsRule(fx.NewFolder()))],
            (path, _) => SheetPrinter.ToPdf(XlsReader.Read(path), SheetPrintSource.Of(path)), FuzzHarness.Bytes);

    /// <summary>The records of every version from Excel 2 on, without a compound file around them that most changes would break.</summary>
    [Fact]
    public void XlsReader_reads_or_refuses_every_mutated_stream_of_records() =>
        Fuzz("xls-records", "xls", [.. ((int[])[2, 3, 4, 5, 8]).Select(version => XlsCases.Records(version).Build()),
                XlsCases.Build("split strings").Build(), XlsCases.Build("formula texts").Build(), XlsCases.Build("sheets").Build()],
            (path, _) => XlsReader.Read(path), FuzzHarness.Bytes);

    [Fact]
    public void XlsReader_reads_or_refuses_every_mutated_encrypted_workbook() =>
        Fuzz("xls-encrypted", "xls", [XlsCases.Records(2, BiffEncryption.Xor).Build(), XlsCases.Records(8, BiffEncryption.Xor).Build(),
                XlsCases.Records(8, BiffEncryption.Rc4).Build(), XlsCases.Records(8, BiffEncryption.Rc4CryptoApi).Build(), EncryptedPackage(true), EncryptedPackage(false)],
            (path, _) => XlsReader.Read(path), FuzzHarness.Bytes);

    private byte[] EncryptedPackage(bool agile)
    {
        var folder = fx.NewFolder();
        var xlsx = Path.Combine(folder, "seed.xlsx");
        XlsxWriter.Write(XlsWriterTests.Rich(), xlsx);
        return File.ReadAllBytes(OoxmlEncryption.Save(File.ReadAllBytes(xlsx), BiffBuilder.DefaultPassword, agile, Path.Combine(folder, "seed.xls")));
    }

    private byte[] XlsSeed(Workbook book)
    {
        var path = Path.Combine(fx.NewFolder(), "seed.xls");
        XlsWriter.Write(book, path, cancellationToken: TestContext.Current.CancellationToken);
        return File.ReadAllBytes(path);
    }

    [Fact]
    public void SheetPrinter_prints_or_refuses_every_mutated_ods() =>
        Fuzz("ods-print", "ods", [File.ReadAllBytes(SheetPrintTests.RichOds(fx.NewFolder())), File.ReadAllBytes(OdfChartTests.SpreadsheetWithChart(fx.NewFolder(), OdfChartBuilder.Columns())),
                File.ReadAllBytes(SheetConditionalFormatTests.EveryOdsRule(fx.NewFolder()))],
            (path, _) => SheetPrinter.ToPdf(OdsReader.Read(path), SheetPrintSource.Of(path)));

    [Fact]
    public void DocReader_reads_or_refuses_every_mutated_file() =>
        Fuzz("doc", "doc", DocSeeds(), (path, media) => DocReader.Read(path, media), (seed, random) => new DocFuzzer(seed, random).Next);

    [Fact]
    public void ChmReader_reads_or_refuses_every_mutated_file() =>
        Fuzz("chm", "chm", [LegacyEbookBuilders.Chm(), LegacyEbookBuilders.Chm(new LegacyEbookBuilders.ChmOptions(ResetFrames: 0, WindowBits: 15))],
            Book(ChmReader.Read), FuzzHarness.Bytes);

    [Fact]
    public void LzxDecoder_decodes_or_refuses_every_mutated_stream()
    {
        var data = LegacyEbookTests.LzxSample(70_000);
        List<byte[]> seeds =
        [
            LzxEncoder.Compress(data, new LzxEncoder.Options(16, 2)).Data,
            LzxEncoder.Compress(data, new LzxEncoder.Options(16, 2, BlockSize: 7_000, Kinds: [LzxEncoder.BlockKind.Aligned, LzxEncoder.BlockKind.Uncompressed], E8FileSize: 1_000_000)).Data,
        ];
        Fuzz("lzx", "lzx", seeds, (path, _) => LegacyEbookTests.Decode(File.ReadAllBytes(path), 16, 2, data.Length), FuzzHarness.Bytes);
    }

    [Fact]
    public void Legacy_e_book_readers_read_or_refuse_every_mutated_file()
    {
        Fuzz("pdb", "pdb", [LegacyEbookBuilders.PalmDoc(LegacyEbookBuilders.StoryText), LegacyEbookBuilders.Ztxt(LegacyEbookBuilders.StoryText)], Book(PdbReader.Read), FuzzHarness.Bytes);
        Fuzz("tcr", "tcr", [LegacyEbookBuilders.Tcr(LegacyEbookBuilders.StoryText)], Book(TcrReader.Read), FuzzHarness.Bytes);
        Fuzz("rb", "rb", [LegacyEbookBuilders.RocketBook()], Book(RocketBookReader.Read), FuzzHarness.Bytes);
        Fuzz("snb", "snb", [LegacyEbookBuilders.Snb()], Book(SnbReader.Read), FuzzHarness.Bytes);
    }

    /// <summary>An e-book reader; a refusal for DRM (or an eReader book) counts as a refusal.</summary>
    private static Action<string, string> Book(Func<string, string, HDocument> read) => (path, media) =>
    {
        try
        {
            read(path, media);
        }
        catch (InvalidOperationException ex) when (ex.Message is EbookFiles.DrmMessage or PdbReader.EreaderMessage)
        {
            throw new InvalidDataException(ex.Message, ex);
        }
    };

    [Fact]
    public void NotebookReader_reads_or_refuses_every_mutated_notebook() =>
        Fuzz("ipynb", "ipynb", [System.Text.Encoding.UTF8.GetBytes(NotebookTests.Analysis())], (path, media) => NotebookReader.Read(path, media),
            FuzzHarness.Json(["{", "}", "[", "]", ",", ":", "\"cells\"", "\"source\"", "\"outputs\"", "\"cell_type\": \"code\"", "\"cell_type\": \"markdown\"",
                  "\"output_type\": \"stream\"", "\"data\"", "\"image/png\"", "\"text/html\"", "\"attachments\"", "\"worksheets\"", "\\u001b[31m",
                  "\\n", "# ", "**", "![x](attachment:chart.png)", "<table><tr><td>", "1e999"]));

    [Fact]
    public void OpmlReader_reads_or_refuses_every_mutated_outline() =>
        Fuzz("opml", "opml", [System.Text.Encoding.UTF8.GetBytes(OpmlTests.Plan)], (path, media) => OpmlReader.Read(path, media),
            FuzzHarness.Xml(["<outline text=\"x\">", "</outline>", "<outline/>", " type=\"link\" url=\"", " type=\"rss\" xmlUrl=\"", " _note=\"",
                         "&#10;", "&lt;b&gt;", "&amp;", "<!DOCTYPE opml [<!ENTITY a \"aaaa\">]>", "&a;", "<![CDATA[", "]]>", "<head>", "<body>"]));

    [Fact]
    public void TextileReader_reads_or_refuses_every_mutated_page() =>
        Fuzz("textile", "textile", [System.Text.Encoding.UTF8.GetBytes(TextileTests.Page)], (path, media) => TextileReader.Read(path, media),
            FuzzHarness.Text(["h1. ", "p. ", "bq. ", "bc. ", "bc.. ", "fn1. ", "###. ", "notextile. ", "* ", "** ", "# ", "|", "|_. ", "|\\2. ",
                         "|/3. ", "table. ", "\"text\":http://x", "[\"t\":u]", "!img.png!", "[1]", "*", "_", "-", "+", "^", "~", "@", "%", "==",
                         "??", "(class)", "{color:red}", "[en]", "&#42;", "<br>", "- term := def"]));

    [Fact]
    public void MediaWikiReader_reads_or_refuses_every_mutated_page() =>
        Fuzz("mediawiki", "wiki", [System.Text.Encoding.UTF8.GetBytes(MediaWikiTests.Page)], (path, media) => MediaWikiReader.Read(path, media),
            FuzzHarness.Text(["{|", "|}", "|-", "|+", "!", "!!", "||", "| colspan=\"99999\" |", "rowspan=\"2147483647\"", "{{", "}}", "[[", "]]",
                         "[[File:x.png|thumb]]", "[http://x y]", "''", "'''", "'''''", "== ", " ==", "* ", "# ", ": ", "; ", "----", "<ref>",
                         "</ref>", "<ref name=\"a\" />", "<nowiki>", "</nowiki>", "<pre>", "</pre>", "<blockquote>", "</blockquote>",
                         "<!--", "-->", "<b>", "</b>", "<sup>", "&lt;", "__TOC__", "[[Category:x]]"]));

    [Fact]
    public void RstReader_reads_or_refuses_every_mutated_document() =>
        Fuzz("rst", "rst", [System.Text.Encoding.UTF8.GetBytes(RstTests.Guide)], (path, media) => RstReader.Read(path, media),
            FuzzHarness.Text(["\n", "\n\n", "    ", "  ", "=====", "-----", "~~~~", "+---+---+", "+===+", "| a | b |", "===  ===", "- ", "* ", "#. ",
                         "1. ", "(a) ", "i) ", ".. ", ".. code-block:: python\n\n   ", ".. image:: x.png", ".. note::\n\n   ", ".. [#] ",
                         ".. _t: http://x", ".. |s| replace:: x", ".. list-table::\n   :header-rows: 1\n\n   * - a\n     - b", "::", "**", "*", "``", "`",
                         "`x <http://y>`__", "name_", "[#]_", "[1]_", "|s|", ":sub:`x`", "\\", ">>> ", "| ", ":field: "]));

    [Fact]
    public void OrgReader_reads_or_refuses_every_mutated_file() =>
        Fuzz("org", "org", [System.Text.Encoding.UTF8.GetBytes(OrgTests.Notes)], (path, media) => OrgReader.Read(path, media),
            FuzzHarness.Text(["\n", "\n\n", "* ", "** ", "*** ", "- ", "  - ", "1. ", "+ ", "[X] ", " :: ", "#+BEGIN_SRC\n", "#+END_SRC\n",
                         "#+BEGIN_QUOTE\n", "#+END_QUOTE\n", "#+TITLE: ", ": ", "| a | b |\n", "|---+---|\n", "-----", "[fn:1]", "[fn::x]",
                         "[[http://x][y]]", "[[file:x.png]]", "*", "/", "_", "+", "=", "~", "^{", "_{", "}", "\\\\", ":PROPERTIES:\n", ":END:\n",
                         "SCHEDULED: ", "\u200B"]));

    [Fact]
    public void DocBookReader_reads_or_refuses_every_mutated_article() =>
        Fuzz("dbk", "dbk", [System.Text.Encoding.UTF8.GetBytes(DocBookTests.Article)], (path, media) => DocBookReader.Read(path, media),
            FuzzHarness.Xml(["c1", "c2", "c99", "-1", "2147483647", "1000000", "loweralpha", "upperroman", "bold", "strikethrough", "#use", "use",
                        "https://example.invalid/", "x.png", "../../etc/passwd", "monospaced", "sect9", "<!DOCTYPE article [<!ENTITY a \"a\">]>",
                        "&a;", "&nbsp;", "<section>", "</para>", "<![CDATA[x]]>"]));

    // ───────────────────────── Seeds ─────────────────────────

    /// <summary>The PostScript writer's samples with fonts of every kind, pictures, shadings and patterns.</summary>
    private List<byte[]> PostScriptSeeds()
    {
        var folder = fx.NewFolder();
        return [.. ((string[])["text-truetype", "text-type1", "text-cff", "text-type3", "images", "shadings", "patterns"])
            .Select(name => File.ReadAllBytes(PostScriptSamples.Make(name, folder)))];
    }

    /// <summary>
    /// DOC files built in code: plain text in 8-bit pieces, and one with what the reader turns into more than text:
    /// styles, a list, a table with a nested table, a section with a header, notes, fields, a bookmark, an inline and a
    /// floating picture and a text box.
    /// </summary>
    private static List<byte[]> DocSeeds()
    {
        var plain = new DocBuilder { Compressed = true };
        plain.Paragraph(DocBuilder.R("Plain text, 8-bit")).Paragraph(DocBuilder.R("둘째 문단"));
        return [plain.Build(), RichDoc().Build()];
    }

    internal static DocBuilder RichDoc()
    {
        var png = TinyPng(4, 3);
        var builder = new DocBuilder { Title = "rich", FacingPages = true };
        var list = builder.List(7, [new DocBuilder.Level(0, "\u0000.", 1, DocBuilder.Sprm(0x845E, (short)720)), new DocBuilder.Level(23, "\uF0B7", 1, null, DocBuilder.Sprm(0x4A4F, (ushort)1))]);
        var single = DocBuilder.Brc80(4, 1);
        var tap = (byte[])[.. DocBuilder.DefTable([-108, 2000, 4000], [1, 2]), .. DocBuilder.Sprm(0x9602, (short)108),
            .. DocBuilder.Sprm(0xD605, single, single, single, single, single, single), .. DocBuilder.Sprm(0x3404, (byte)1)];
        builder.Bookmark("top", 2)
            .Paragraph(1, [], DocBuilder.R("제목"))
            .Paragraph(0, [.. DocBuilder.Sprm(0x460B, (short)list)], DocBuilder.R("항목 "), DocBuilder.R("굵게", DocBuilder.Sprm(0x0835, (byte)1)))
            .Row(tap, [DocBuilder.R("병합")], [])
            .NestedRow(2, [.. DocBuilder.DefTable([0, 1000]), .. DocBuilder.Sprm(0x9602, (short)50)], [DocBuilder.R("안쪽")])
            .Row([.. DocBuilder.DefTable([-108, 2000, 4000]), .. DocBuilder.Sprm(0x9602, (short)108)], [DocBuilder.R("칸")], [DocBuilder.R("칸")])
            .Paragraph(DocBuilder.R("본문"), builder.Footnote("각주"), builder.Footnote("미주", endnote: true), builder.Picture(png, 720, 540),
                builder.TextBox(2049, "글상자"), builder.FloatingPicture(2050, png, 0, 0, 720, 540),
                DocBuilder.R("\u0013 HYPERLINK \\l \"top\" \u0014링크\u0015 \u0013 PAGE \u00141\u0015"))
            .EndSection([.. DocBuilder.Sprm(0x500B, (ushort)1), .. DocBuilder.Sprm(0x300A, (byte)1)], DocBuilder.R("구역 끝"))
            .Paragraph(DocBuilder.R("다음 구역"))
            .Header(0, 1, DocBuilder.R("머리말 "), DocBuilder.R("\u0013 PAGE \u00141\u0015"))
            .Header(0, 3, DocBuilder.R("꼬리말"));
        return builder;
    }

    /// <summary>
    /// HWP files built in code (an HWP seed is the builder, so the fuzzer changes records and rebuilds the compound
    /// file): a plain document, one with a table, a note and a picture, and a compressed one.
    /// </summary>
    private static List<byte[]> HwpSeeds()
    {
        var plain = new HwpBuilder().PlainDocInfo().SectionStart().Paragraph("첫 문단").Paragraph("둘째 문단");
        var compressed = new HwpBuilder { Flags = 1 }.PlainDocInfo().SectionStart().Paragraph("압축된 문단");
        return [plain.Build(), HwpFuzzer.Rich().Build(), compressed.Build()];
    }

    private List<byte[]> HwpxSeeds()
    {
        var folder = fx.NewFolder();
        var hangul = HwpxReaderTests.HangulStylePackage(folder);
        // DOCX read and written as HWPX: what Filee's own writer makes.
        var written = Path.Combine(folder, "written.hwpx");
        HwpxWriter.Write(DocxReader.Read(RichDocx(folder), Path.Combine(folder, "media-docx")), written, cancellationToken: TestContext.Current.CancellationToken);
        // The 한글-style package with the equation seed in place of its "x over y".
        var equation = Path.Combine(folder, "equation.hwpx");
        File.Copy(hangul, equation);
        using (var zip = System.IO.Compression.ZipFile.Open(equation, System.IO.Compression.ZipArchiveMode.Update))
        {
            var entry = zip.GetEntry("Contents/section0.xml")!;
            string xml;
            using (var reader = new StreamReader(entry.Open()))
                xml = reader.ReadToEnd();
            Assert.Contains("<hp:script>x over y</hp:script>", xml, StringComparison.Ordinal);
            using var writer = new StreamWriter(entry.Open());
            writer.BaseStream.SetLength(0);
            writer.Write(xml.Replace("<hp:script>x over y</hp:script>", $"<hp:script>{System.Security.SecurityElement.Escape(EquationSeed)}</hp:script>", StringComparison.Ordinal));
        }
        // The 한글-style package with its hp:chart drawn from an OOXML chart part.
        var chart = ChartTests.HwpxChartPackage(fx.NewFolder(), ChartBuilder.Columns());
        return [File.ReadAllBytes(hangul), File.ReadAllBytes(written), File.ReadAllBytes(equation), File.ReadAllBytes(chart)];
    }

    private List<byte[]> DocxSeeds()
    {
        var folder = fx.NewFolder();
        var rich = RichDocx(folder);
        // The 한글-style package written as DOCX: what Filee's own writer makes.
        var written = Path.Combine(folder, "written.docx");
        DocxWriter.Write(HwpxReader.Read(HwpxReaderTests.HangulStylePackage(folder), Path.Combine(folder, "media-hwpx")), written);
        return [File.ReadAllBytes(rich), File.ReadAllBytes(written)];
    }

    /// <summary>
    /// A DOCX with most of what the reader handles: styles based on styles, a numbered list, a nested table with
    /// merged cells, inline and floating pictures, a text box with a VML fallback, a group, fields, a hyperlink,
    /// notes, a header and footer, math, a content control, a VML picture and a symbol.
    /// </summary>
    internal static string RichDocx(string folder)
    {
        var builder = new DocxBuilder
        {
            Numbering = """
                <w:abstractNum w:abstractNumId="0"><w:lvl w:ilvl="0"><w:start w:val="1"/><w:numFmt w:val="decimal"/><w:lvlText w:val="%1."/><w:pPr><w:ind w:left="720" w:hanging="360"/></w:pPr></w:lvl>
                <w:lvl w:ilvl="1"><w:start w:val="1"/><w:numFmt w:val="bullet"/><w:lvlText w:val=""/><w:rPr><w:rFonts w:ascii="Symbol"/></w:rPr></w:lvl></w:abstractNum>
                <w:num w:numId="1"><w:abstractNumId w:val="0"/></w:num>
                """,
            Settings = "<w:evenAndOddHeaders/><w:noLineBreaksBefore w:lang=\"ko-KR\" w:val=\"!%),.:;?]}\"/>",
        };
        builder.Styles += """
            <w:style w:type="paragraph" w:styleId="Quote"><w:name w:val="Quote"/><w:basedOn w:val="Heading1"/><w:pPr><w:ind w:left="400"/><w:jc w:val="center"/></w:pPr><w:rPr><w:i/></w:rPr></w:style>
            <w:style w:type="paragraph" w:styleId="Loop"><w:name w:val="Loop"/><w:basedOn w:val="Loop2"/></w:style>
            <w:style w:type="paragraph" w:styleId="Loop2"><w:name w:val="Loop2"/><w:basedOn w:val="Loop"/></w:style>
            """;
        var png = builder.Image(TinyPng(4, 3));
        var link = builder.Hyperlink("https://example.invalid/page");
        var header = builder.Header(P(R("머리말 ") + Field("PAGE", "1")));
        var footer = builder.Footer(P(R("꼬리말 ") + Field("NUMPAGES", "3")));
        builder.Footnotes("<w:footnote w:id=\"1\"><w:p><w:r><w:footnoteRef/></w:r>" + R(" 각주 본문") + "</w:p></w:footnote>");
        builder.Endnotes("<w:endnote w:id=\"1\"><w:p><w:r><w:endnoteRef/></w:r>" + R(" 미주 본문") + "</w:p></w:endnote>");
        builder.SectionProperties = $"<w:headerReference w:type=\"default\" r:id=\"{header}\"/><w:footerReference w:type=\"default\" r:id=\"{footer}\"/>" +
                                    DefaultPage + "<w:cols w:num=\"2\" w:space=\"720\"/><w:docGrid w:type=\"lines\" w:linePitch=\"360\"/><w:titlePg/>";

        const string Cell = "<w:tc><w:tcPr><w:tcW w:w=\"2000\" w:type=\"dxa\"/></w:tcPr>{0}</w:tc>";
        var inner = "<w:tbl><w:tblPr><w:tblStyle w:val=\"TableGrid\"/></w:tblPr><w:tblGrid><w:gridCol w:w=\"1000\"/></w:tblGrid><w:tr>" +
                    string.Format(CultureInfo.InvariantCulture, Cell, P(R("안쪽 표"))) + "</w:tr></w:tbl>";
        var table = "<w:tbl><w:tblPr><w:tblStyle w:val=\"TableGrid\"/><w:tblLook w:firstRow=\"1\"/></w:tblPr><w:tblGrid><w:gridCol w:w=\"2000\"/><w:gridCol w:w=\"2000\"/><w:gridCol w:w=\"2000\"/></w:tblGrid>" +
                    "<w:tr><w:trPr><w:tblHeader/><w:trHeight w:val=\"400\"/></w:trPr>" +
                    "<w:tc><w:tcPr><w:gridSpan w:val=\"2\"/><w:shd w:val=\"clear\" w:fill=\"FFFF00\"/></w:tcPr>" + P(R("병합")) + "</w:tc>" +
                    "<w:tc><w:tcPr><w:vMerge w:val=\"restart\"/><w:vAlign w:val=\"center\"/></w:tcPr>" + P(R("세로")) + "</w:tc></w:tr>" +
                    "<w:tr><w:trPr><w:cantSplit/></w:trPr>" + string.Format(CultureInfo.InvariantCulture, Cell, inner + P("")) +
                    string.Format(CultureInfo.InvariantCulture, Cell, P(R("칸"))) + "<w:tc><w:tcPr><w:vMerge/></w:tcPr>" + P("") + "</w:tc></w:tr></w:tbl>";
        var textBox = "<w:r><mc:AlternateContent><mc:Choice Requires=\"wps\"><w:drawing><wp:anchor distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\" simplePos=\"0\" relativeHeight=\"3\" behindDoc=\"0\" locked=\"0\" layoutInCell=\"1\" allowOverlap=\"1\">" +
                      "<wp:simplePos x=\"0\" y=\"0\"/><wp:positionH relativeFrom=\"column\"><wp:posOffset>100</wp:posOffset></wp:positionH><wp:positionV relativeFrom=\"paragraph\"><wp:align>top</wp:align></wp:positionV>" +
                      "<wp:extent cx=\"914400\" cy=\"457200\"/><wp:wrapSquare wrapText=\"bothSides\"/><wp:docPr id=\"3\" name=\"tb\"/><a:graphic><a:graphicData uri=\"" + ShapeUri + "\">" +
                      "<wps:wsp><wps:spPr><a:xfrm rot=\"5400000\"><a:off x=\"0\" y=\"0\"/><a:ext cx=\"914400\" cy=\"457200\"/></a:xfrm><a:prstGeom prst=\"roundRect\"/><a:solidFill><a:srgbClr val=\"DDEEFF\"/></a:solidFill><a:ln w=\"12700\"><a:solidFill><a:schemeClr val=\"accent1\"/></a:solidFill></a:ln></wps:spPr>" +
                      "<wps:txbx><w:txbxContent>" + P(R("글상자")) + "</w:txbxContent></wps:txbx><wps:bodyPr lIns=\"0\" tIns=\"45720\" anchor=\"ctr\"/></wps:wsp></a:graphicData></a:graphic></wp:anchor></w:drawing></mc:Choice>" +
                      "<mc:Fallback><w:pict><v:rect style=\"position:absolute;width:72pt;height:36pt;z-index:2\" fillcolor=\"#ddeeff\" strokecolor=\"red\" strokeweight=\"1pt\"><v:textbox><w:txbxContent>" + P(R("VML 글상자")) + "</w:txbxContent></v:textbox></v:rect></w:pict></mc:Fallback></mc:AlternateContent></w:r>";
        var group = Anchor("http://schemas.microsoft.com/office/word/2010/wordprocessingGroup",
            "<wpg:wgp><wpg:cNvGrpSpPr/><wpg:grpSpPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"1828800\" cy=\"914400\"/><a:chOff x=\"0\" y=\"0\"/><a:chExt cx=\"1828800\" cy=\"914400\"/></a:xfrm></wpg:grpSpPr>" +
            Picture(png, 914400, 914400).Replace("<pic:pic>", "<pic:pic xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">", StringComparison.Ordinal) +
            "<wps:wsp><wps:spPr><a:xfrm><a:off x=\"914400\" y=\"0\"/><a:ext cx=\"914400\" cy=\"914400\"/></a:xfrm><a:prstGeom prst=\"ellipse\"/></wps:spPr><wps:bodyPr/></wps:wsp>" +
            "<wpg:grpSp><wpg:grpSpPr><a:xfrm><a:off x=\"0\" y=\"457200\"/><a:ext cx=\"914400\" cy=\"457200\"/><a:chOff x=\"0\" y=\"0\"/><a:chExt cx=\"914400\" cy=\"457200\"/></a:xfrm></wpg:grpSpPr>" +
            "<wps:wsp><wps:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"457200\" cy=\"457200\"/></a:xfrm><a:prstGeom prst=\"rect\"/></wps:spPr><wps:txbx><w:txbxContent>" + P(R("묶음 안")) + "</w:txbxContent></wps:txbx><wps:bodyPr/></wps:wsp></wpg:grpSp></wpg:wgp>",
            1828800, 914400, "<wp:positionH relativeFrom=\"page\"><wp:align>center</wp:align></wp:positionH>", "<wp:positionV relativeFrom=\"page\"><wp:posOffset>914400</wp:posOffset></wp:positionV>");

        builder.Paragraph(P(R("제목") + "<w:bookmarkStart w:id=\"0\" w:name=\"top\"/><w:bookmarkEnd w:id=\"0\"/>", "<w:pStyle w:val=\"Heading1\"/>"))
            .Paragraph(P(R("인용", "<w:b/><w:color w:val=\"FF0000\"/><w:highlight w:val=\"yellow\"/>"), "<w:pStyle w:val=\"Quote\"/><w:spacing w:before=\"120\" w:after=\"240\" w:line=\"360\" w:lineRule=\"auto\"/>"))
            .Paragraph(P(R("고리"), "<w:pStyle w:val=\"Loop\"/>"))
            .Paragraph(P(R("첫째"), "<w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"1\"/></w:numPr>"))
            .Paragraph(P(R("둘째"), "<w:numPr><w:ilvl w:val=\"1\"/><w:numId w:val=\"1\"/></w:numPr>"))
            .Paragraph(table)
            .Paragraph(P(InlinePicture(png, 381000, 285750) + textBox + group))
            .Paragraph(P($"<w:hyperlink r:id=\"{link}\">{R("링크", "<w:rStyle w:val=\"Hyperlink\"/>")}</w:hyperlink>" +
                         "<w:hyperlink w:anchor=\"top\">" + R("책갈피") + "</w:hyperlink>" +
                         Field("HYPERLINK \"https://example.invalid/field\" \\o \"tip\"", "필드 링크") +
                         "<w:fldSimple w:instr=\" PAGE \">" + R("1") + "</w:fldSimple>" +
                         "<w:r><w:footnoteReference w:id=\"1\"/></w:r><w:r><w:endnoteReference w:id=\"1\"/></w:r>" +
                         "<w:r><w:sym w:font=\"Wingdings\" w:char=\"F0FC\"/><w:tab/><w:br/><w:t>끝</w:t><w:br w:type=\"column\"/></w:r>"))
            .Paragraph(P("<m:oMath><m:f><m:num><m:r><m:t>x</m:t></m:r></m:num><m:den><m:sSup><m:e><m:r><m:t>y</m:t></m:r></m:e><m:sup><m:r><m:t>2</m:t></m:r></m:sup></m:sSup></m:den></m:f><m:rad><m:radPr><m:degHide m:val=\"1\"/></m:radPr><m:deg/><m:e><m:r><m:t>z</m:t></m:r></m:e></m:rad></m:oMath>"))
            .Paragraph("<w:sdt><w:sdtPr/><w:sdtContent>" + P(R("내용 컨트롤")) + "</w:sdtContent></w:sdt>")
            .Paragraph(P($"<w:r><w:pict><v:shape style=\"width:30pt;height:20pt\"><v:imagedata r:id=\"{png}\"/></v:shape><v:line from=\"0,0\" to=\"10pt,20pt\" strokecolor=\"#0000ff\"/></w:pict></w:r>" +
                         "<w:r><w:br w:type=\"page\"/></w:r>" + R("다음 쪽", "<w:rFonts w:ascii=\"Arial\" w:eastAsia=\"바탕\"/><w:sz w:val=\"28\"/><w:spacing w:val=\"20\"/><w:w w:val=\"90\"/><w:vertAlign w:val=\"superscript\"/>")))
            .Paragraph("<w:p><w:pPr><w:sectPr>" + DefaultPage + "<w:type w:val=\"continuous\"/></w:sectPr></w:pPr></w:p>");
        return builder.Save(Path.Combine(folder, "rich.docx"));
    }

    /// <summary>A valid PNG of <paramref name="width"/> × <paramref name="height"/> grey pixels.</summary>
    internal static byte[] TinyPng(int width, int height)
    {
        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        void Chunk(string type, byte[] data)
        {
            var length = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
            output.Write(length);
            var body = System.Text.Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
            output.Write(body);
            var crc = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(crc, Filee.Engines.Archives.Crc32.Compute(body));
            output.Write(crc);
        }
        var header = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header, width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8; // bit depth
        header[9] = 0; // greyscale
        Chunk("IHDR", header);
        using (var pixels = new MemoryStream())
        {
            using (var zlib = new System.IO.Compression.ZLibStream(pixels, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            {
                for (var y = 0; y < height; y++)
                {
                    zlib.WriteByte(0); // no filter
                    for (var x = 0; x < width; x++)
                        zlib.WriteByte(0x80);
                }
            }
            Chunk("IDAT", pixels.ToArray());
        }
        Chunk("IEND", []);
        return output.ToArray();
    }

    // ───────────────────────── Running ─────────────────────────

    /// <param name="name">Names the kept inputs.</param>
    /// <param name="mutator">Makes the mutated inputs of one seed; ZIP packages (DocumentFuzzer) when null.</param>
    private void Fuzz(string name, string extension, List<byte[]> seeds, Action<string, string> read, Func<byte[], Random, Func<byte[]>>? mutator = null) =>
        new FuzzHarness(fx, QuickIterations, 20261028).Files(name, extension, seeds, mutator ?? FuzzHarness.Packages, read);
}
