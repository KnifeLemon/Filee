// PDFs whose structure the PDF libraries can't take, built in code: arrays and dictionaries a million levels deep (in an
// object, the trailer, an object stream, and in places a reading from front to back would miss), page trees that are
// too deep, contain themselves, multiply into millions of pages or claim them, and streams that unpack to gigabytes.
// Each must be refused before PDFsharp, PdfPig or PDFium reads it, with error.document_too_complex for its structure
// (nesting, a tree too deep or that contains itself) and error.document_too_large for its size, on a small stack (a
// regression overflows it and ends the test run), and files built as real ones still open.

using System.Globalization;
using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Pdf;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Tests;

public class PdfPreflightTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const int Deep = 1_000_000;

    private const string TooLarge = "error.document_too_large";

    /// <summary>The refusal of a file for its structure; its message says it is nested too deeply.</summary>
    private const string TooComplex = "error.document_too_complex";

    // ───────────────────────── Helpers ─────────────────────────

    private static string Nest(int levels) => new string('[', levels) + new string(']', levels);

    private static byte[] Latin1(string text) => Encoding.Latin1.GetBytes(text);

    private static byte[] Deflate(byte[] data)
    {
        var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(data);
        return packed.ToArray();
    }

    /// <summary>
    /// A PDF from object bodies (object 1 is the catalog); a body that is a byte array is written as a stream with
    /// <c>/Length</c> and the dictionary entries before it (a "dictionary|data" pair).
    /// </summary>
    private static byte[] Pdf(IReadOnlyList<object> objects, string trailer = "", string prefix = "")
    {
        var output = new MemoryStream();
        void Write(string text) => output.Write(Latin1(text));
        Write("%PDF-1.4\n" + prefix);
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(output.Position);
            Write($"{i + 1} 0 obj\n");
            switch (objects[i])
            {
                case (string dictionary, byte[] data):
                    Write($"<<{dictionary}/Length {data.Length}>>\nstream\n");
                    output.Write(data);
                    Write("\nendstream");
                    break;
                case string body:
                    Write(body);
                    break;
            }
            Write("\nendobj\n");
        }
        var xref = output.Position;
        Write($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            Write($"{offset:D10} 00000 n \n");
        Write($"trailer\n<</Size {objects.Count + 1}/Root 1 0 R{trailer}>>\nstartxref\n{xref}\n%%EOF\n");
        return output.ToArray();
    }

    private const string Catalog = "<</Type/Catalog/Pages 2 0 R>>";

    private static string Page(string extra = "", int parent = 2) =>
        $"<</Type/Page/Parent {parent} 0 R/MediaBox[0 0 100 100]/Resources<<>>{extra}>>";

    /// <summary>A one-page PDF whose object 4 is <paramref name="object4"/>.</summary>
    private static byte[] OnePage(object object4, string trailer = "") =>
        Pdf([Catalog, "<</Type/Pages/Kids[3 0 R]/Count 1>>", Page("/X 4 0 R"), object4], trailer);

    /// <summary>A page tree of <paramref name="levels"/> nodes, each the only kid of the one above, over one page.</summary>
    private static byte[] Chain(int levels)
    {
        var objects = new List<object> { Catalog };
        for (var i = 0; i < levels; i++)
            objects.Add($"<</Type/Pages/Kids[{i + 3} 0 R]/Count 1{(i > 0 ? $"/Parent {i + 1} 0 R" : "")}>>");
        objects.Add(Page(parent: levels + 1));
        return Pdf(objects);
    }

    /// <summary>
    /// A PDF 1.5 file whose object 4 (<paramref name="value"/>) lives in object stream 5, found through a
    /// cross-reference stream (object 6). Object 7 holds the stream's /Length when <paramref name="indirect"/>.
    /// </summary>
    private static byte[] ObjectStream(string value, bool deflate = true, bool typed = true, bool indirect = false, string first = "4 0 ",
        string pages = "<</Type/Pages/Kids[3 0 R]/Count 1>>")
    {
        var output = new MemoryStream();
        void Write(string text) => output.Write(Latin1(text));
        var offsets = new long[9];
        Write("%PDF-1.5\n");
        offsets[1] = output.Position;
        Write($"1 0 obj\n{Catalog}\nendobj\n");
        offsets[2] = output.Position;
        Write($"2 0 obj\n{pages}\nendobj\n");
        offsets[3] = output.Position;
        Write($"3 0 obj\n{Page("/X 4 0 R")}\nendobj\n");

        var data = Latin1(first + value);
        if (deflate)
            data = Deflate(data);
        offsets[5] = output.Position;
        var length = indirect ? "7 0 R" : data.Length.ToString(CultureInfo.InvariantCulture);
        Write($"5 0 obj\n<<{(typed ? "/Type/ObjStm" : "")}/N 1/First {first.Length}{(deflate ? "/Filter/FlateDecode" : "")}/Length {length}>>\nstream\n");
        output.Write(data);
        Write("\nendstream\nendobj\n");
        offsets[7] = output.Position;
        Write($"7 0 obj\n{data.Length}\nendobj\n");
        offsets[8] = output.Position;
        Write("8 0 obj\nnull\nendobj\n");

        offsets[6] = output.Position;
        var rows = new MemoryStream();
        void Row(int type, long field2, int field3) =>
            rows.Write([(byte)type, (byte)(field2 >> 24), (byte)(field2 >> 16), (byte)(field2 >> 8), (byte)field2, (byte)(field3 >> 8), (byte)field3]);
        Row(0, 0, 65535);
        for (var n = 1; n <= 8; n++)
        {
            if (n == 4)
                Row(2, 5, 0);
            else
                Row(1, offsets[n], 0);
        }
        var table = rows.ToArray();
        Write($"6 0 obj\n<</Type/XRef/Size 9/W[1 4 2]/Root 1 0 R/Length {table.Length}>>\nstream\n");
        output.Write(table);
        Write($"\nendstream\nendobj\nstartxref\n{offsets[6]}\n%%EOF\n");
        return output.ToArray();
    }

    /// <summary>
    /// Runs <paramref name="action"/> on a thread with a quarter of the smallest stack a conversion gets (1 MB), and
    /// returns what it threw.
    /// </summary>
    private static Exception? OnSmallStack(Action action, int stack = 256 * 1024)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        }, stack)
        { IsBackground = true };
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(120)), "Still running after two minutes");
        return error;
    }

    private static ConversionRefusedException Refused(Action action, string key = TooLarge)
    {
        var refusal = Assert.IsType<ConversionRefusedException>(OnSmallStack(action));
        Assert.Equal(key, refusal.ErrorKey);
        return refusal;
    }

    private static ConversionRefusedException RefusedTooComplex(Action action) => Refused(action, TooComplex);

    private string Save(byte[] pdf, string name = "crafted.pdf")
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, pdf);
        return path;
    }

    // ───────────────────────── Nesting ─────────────────────────

    public static readonly TheoryData<string> Hiding =
    [
        "object", "dictionary", "trailer", "after an unclosed string", "inside stream data", "closed in strings",
        "object stream", "plain object stream", "untyped object stream of indirect length",
    ];

    private static byte[] DeeplyNested(string where) => where switch
    {
        "object" => OnePage(Nest(Deep)),
        "dictionary" => OnePage(string.Concat(Enumerable.Repeat("<</A ", Deep / 10)) + "1" + string.Concat(Enumerable.Repeat(">>", Deep / 10))),
        "trailer" => OnePage("null", trailer: "/X " + Nest(Deep)),
        // Read from front to back, the "(" makes everything after it a string; PDFsharp jumps to object 4 all the same.
        "after an unclosed string" => Pdf([Catalog, "<</Type/Pages/Kids[3 0 R]/Count 1>>", Page(), "(", Nest(Deep)], prefix: "% (\n"),
        // Object 5 is inside the data of stream 4, which a reading from front to back skips.
        "inside stream data" => OnePage(("", Latin1($"\n5 0 obj\n{Nest(Deep)}\nendobj\n"))),
        // Every "]" is inside a string, so the parser nests a level per "[(])".
        "closed in strings" => OnePage(string.Concat(Enumerable.Repeat("[(])", Deep / 4))),
        "object stream" => ObjectStream(Nest(Deep)),
        "plain object stream" => ObjectStream(Nest(Deep), deflate: false),
        "untyped object stream of indirect length" => ObjectStream(Nest(Deep), typed: false, indirect: true),
        _ => throw new ArgumentOutOfRangeException(nameof(where)),
    };

    [Theory]
    [MemberData(nameof(Hiding))]
    public void Nesting_too_deep_for_PDFsharp_is_refused_before_it_parses_the_file(string where)
    {
        var path = Save(DeeplyNested(where));
        var refusal = RefusedTooComplex(() => PdfSharpConverter.Open(path, PdfDocumentOpenMode.Import, TestContext.Current.CancellationToken).Dispose());
        Assert.Contains("nests", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Nesting_just_past_the_limit_is_refused_and_at_the_limit_opens_on_a_small_stack()
    {
        var ct = TestContext.Current.CancellationToken;
        PdfPreflight.Check(ObjectStream(Nest(PdfPreflight.MaxDepth)), ct);
        Assert.Throws<ConversionRefusedException>(() => PdfPreflight.Check(OnePage(Nest(PdfPreflight.MaxDepth + 1)), ct));
        Assert.Throws<ConversionRefusedException>(() => PdfPreflight.Check(ObjectStream(Nest(PdfPreflight.MaxDepth + 1)), ct));

        var path = Save(OnePage(Nest(PdfPreflight.MaxDepth)));
        Assert.Null(OnSmallStack(() =>
        {
            using var document = PdfSharpConverter.Open(path, PdfDocumentOpenMode.Import, ct);
            Assert.Equal(1, document.PageCount);
        }));
        Assert.Null(OnSmallStack(() => Assert.Single(PdfDocumentReader.PageTexts(path, [0], ct))));
    }

    // ───────────────────────── Page trees ─────────────────────────

    [Fact]
    public void A_page_tree_too_deep_for_PDFsharp_or_PdfPig_is_refused_and_one_at_the_limit_opens()
    {
        var ct = TestContext.Current.CancellationToken;
        // About 3,000 levels overflowed a 1 MB stack in PDFsharp, about 10,000 in PdfPig.
        var deep = Save(Chain(20_000), "deep.pdf");
        Assert.Contains("page tree", RefusedTooComplex(() => PdfPageTools.PageCount(deep)).Message, StringComparison.Ordinal);
        RefusedTooComplex(() => PdfDocumentReader.PageTexts(deep, [0], ct));
        RefusedTooComplex(() => PdfPreflight.Check(Chain(PdfPreflight.MaxPageTreeDepth + 1), ct));

        var limit = Save(Chain(PdfPreflight.MaxPageTreeDepth), "limit.pdf");
        Assert.Null(OnSmallStack(() => Assert.Equal(1, PdfPageTools.PageCount(limit))));
        Assert.Null(OnSmallStack(() => Assert.Single(PdfDocumentReader.PageTexts(limit, [0], ct))));
    }

    [Fact]
    public void A_page_tree_that_contains_itself_is_refused()
    {
        var path = Save(Pdf([Catalog, "<</Type/Pages/Kids[3 0 R 4 0 R]/Count 2>>", Page(), "<</Type/Pages/Parent 2 0 R/Kids[2 0 R]/Count 1>>"]));
        Assert.Contains("contains itself", RefusedTooComplex(() => PdfPageTools.PageCount(path)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_page_tree_that_names_one_node_many_times_is_refused_before_it_multiplies()
    {
        // Four levels of a hundred kids that are all the same node: PDFsharp made 100 million pages of it.
        var objects = new List<object> { Catalog };
        for (var i = 0; i < 4; i++)
            objects.Add($"<</Type/Pages/Kids[{string.Concat(Enumerable.Repeat($"{i + 3} 0 R ", 100))}]/Count 1>>");
        objects.Add(Page(parent: 5));
        var path = Save(Pdf(objects));
        Assert.Contains("makes more than", Refused(() => PdfPageTools.PageCount(path)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_page_count_PDFium_would_render_blank_a_million_times_is_refused()
    {
        var path = Save(Pdf([Catalog, "<</Type/Pages/Kids[3 0 R]/Count 1000000>>", Page()]));
        Assert.Contains("says it has", Refused(() => PdfPreviewSource.Open(path)).Message, StringComparison.Ordinal);
        Refused(() => PdfPreviewDocument.Open(path));
    }

    [Fact]
    public void A_page_tree_in_an_object_stream_is_followed()
    {
        // Object 4 in the stream is a node whose kid is itself, so the tree contains itself only through the stream.
        var pdf = ObjectStream("<</Type/Pages/Kids[4 0 R]/Count 1>>", pages: "<</Type/Pages/Kids[3 0 R 4 0 R]/Count 2>>");
        Assert.Contains("contains itself", Assert.Throws<ConversionRefusedException>(() => PdfPreflight.Check(pdf, TestContext.Current.CancellationToken)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Other_trees_are_no_page_tree()
    {
        // A field tree and a number tree that contain themselves are Filee's own code's to read (it drops them).
        PdfPreflight.Check(Pdf(["<</Type/Catalog/Pages 2 0 R/AcroForm<</Fields[4 0 R]>>/PageLabels 5 0 R>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>", Page(),
            "<</T(a)/Kids[4 0 R]>>", "<</Kids[5 0 R]>>"]), TestContext.Current.CancellationToken, forPdfPig: true);
    }

    /// <summary>A name tree for /Dests of <paramref name="levels"/> nodes, each the only kid of the one above.</summary>
    private static byte[] NameChain(int levels)
    {
        var objects = new List<object> { "<</Type/Catalog/Pages 2 0 R/Names<</Dests 4 0 R>>>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>", Page() };
        for (var i = 0; i < levels; i++)
            objects.Add(i == levels - 1 ? "<</Names[(a)[3 0 R/Fit]]>>" : $"<</Kids[{i + 5} 0 R]>>");
        return Pdf(objects);
    }

    [Fact]
    public void A_name_tree_PdfPig_would_overflow_on_is_refused_where_PdfPig_reads_the_file()
    {
        var ct = TestContext.Current.CancellationToken;
        var cycle = Save(Pdf(["<</Type/Catalog/Pages 2 0 R/Names<</Dests 4 0 R>>>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>", Page(), "<</Kids[4 0 R]>>"]), "cycle.pdf");
        Assert.Contains("name tree contains itself", RefusedTooComplex(() => PdfDocumentReader.PageTexts(cycle, [0], ct)).Message, StringComparison.Ordinal);
        // PDFsharp doesn't read name trees when it opens a file, and merging drops a broken one (PdfMergeStructure).
        Assert.Null(OnSmallStack(() => PdfSharpConverter.Open(cycle, PdfDocumentOpenMode.Import, ct).Dispose()));

        // About 20,000 levels overflowed a 1 MB stack in PdfPig.
        RefusedTooComplex(() => PdfDocumentReader.PageTexts(Save(NameChain(20_000), "deep.pdf"), [0], ct));
        var limit = Save(NameChain(PdfPreflight.MaxDepth), "limit.pdf");
        Assert.Null(OnSmallStack(() => Assert.Single(PdfDocumentReader.PageTexts(limit, [0], ct))));
    }

    [Fact]
    public void Flattening_and_editable_slides_refuse_such_files_too()
    {
        var ct = TestContext.Current.CancellationToken;
        var claims = Save(Pdf([Catalog, "<</Type/Pages/Kids[3 0 R]/Count 1000000>>", Page()]), "claims.pdf");
        Refused(() => PdfFlattener.Flatten(claims, claims + ".flat.pdf", ct));
        Assert.False(File.Exists(claims + ".flat.pdf"));

        var cycle = Save(Pdf(["<</Type/Catalog/Pages 2 0 R/Names<</Dests 4 0 R>>>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>", Page(), "<</Kids[4 0 R]>>"]), "slides.pdf");
        RefusedTooComplex(() => PdfDocumentReader.ReadSlides(cycle, _ => [0], cycle + ".media", 150, _ => { }, ct));
    }

    // ───────────────────────── Streams ─────────────────────────

    /// <summary>What reads a PDF besides PDFsharp's own tools: every route off PDF, and the PDF ones that rewrite it.</summary>
    [Theory]
    [InlineData("svg")]
    [InlineData("ps")]
    [InlineData("eps")]
    [InlineData("pptx")]
    [InlineData("docx")]
    [InlineData("hwpx")]
    [InlineData("txt")]
    [InlineData("md")]
    [InlineData("csv")]
    [InlineData("xlsx")]
    [InlineData("png")]
    [InlineData("cbz")]
    [InlineData("epub")]
    [InlineData("pdf")]
    [InlineData("pdf", true)]
    [InlineData("pdf", false, true)]
    public async Task Every_route_refuses_such_a_file(string target, bool gray = false, bool archive = false)
    {
        var claims = Save(Pdf([Catalog, "<</Type/Pages/Kids[3 0 R]/Count 1000000>>", Page()]));
        var job = await fx.ConvertAsync([claims], new Preset { TargetFormat = target, Image = { Grayscale = gray }, Document = { PdfA = archive } });
        Assert.Equal((JobState.Failed, TooLarge), (job.State, job.Files.Single().ErrorKey));
        Assert.Empty(job.Outputs);
    }

    [Fact]
    public void Streams_that_unpack_to_too_much_are_refused_before_a_library_holds_them()
    {
        var ct = TestContext.Current.CancellationToken;
        var bomb = Deflate(new byte[64 * 1024 * 1024]); // 64 MB of zeros in about 64 KB

        var content = Save(Pdf([Catalog, "<</Type/Pages/Kids[3 0 R]/Count 1>>", Page("/Contents 4 0 R"), ("/Filter/FlateDecode", bomb)]), "content.pdf");
        Assert.Contains("unpack", Refused(() => PdfPreviewSource.Open(content)).Message, StringComparison.Ordinal);
        Refused(() => PdfDocumentReader.PageTexts(content, [0], ct));
        Refused(() => PdfSharpConverter.Open(content, PdfDocumentOpenMode.Import, ct).Dispose());

        // A form XObject and an object stream (whose header is never reached) count as well.
        Refused(() => PdfPreflight.Check(OnePage(("/Type/XObject/Subtype/Form/BBox[0 0 1 1]/Filter/FlateDecode", bomb)), ct));
        Refused(() => PdfPreflight.Check(OnePage(("/Type/ObjStm/N 1/First 4/Filter/FlateDecode", bomb)), ct));
        // Content split over an array of streams adds up.
        var half = Deflate(new byte[20 * 1024 * 1024]);
        Refused(() => PdfPreflight.Check(Pdf([Catalog, "<</Type/Pages/Kids[3 0 R]/Count 1>>", Page("/Contents[4 0 R 5 0 R]"),
            ("/Filter/FlateDecode", half), ("/Filter/FlateDecode", half)]), ct));
    }

    [Fact]
    public void Pictures_are_not_counted_and_ordinary_content_passes()
    {
        var ct = TestContext.Current.CancellationToken;
        // A large flat picture is no structure; ordinary content is far below the budget.
        var picture = Deflate(new byte[64 * 1024 * 1024]);
        PdfPreflight.Check(Pdf([Catalog, "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            Page("/Contents 4 0 R/Resources<</XObject<</Im0 5 0 R>>>>"),
            ("/Filter/FlateDecode", Deflate(Latin1("q 100 0 0 100 0 0 cm /Im0 Do Q"))),
            ("/Type/XObject/Subtype/Image/Width 8192/Height 8192/ColorSpace/DeviceGray/BitsPerComponent 8/Filter/FlateDecode", picture)]), ct);
    }

    [Fact]
    public void A_PDF_written_by_PDFsharp_with_many_pages_passes()
    {
        var ct = TestContext.Current.CancellationToken;
        var path = Path.Combine(fx.NewFolder(), "ordinary.pdf");
        using (var document = new PdfSharp.Pdf.PdfDocument())
        {
            for (var i = 0; i < 300; i++)
            {
                var page = document.AddPage();
                using var gfx = PdfSharp.Drawing.XGraphics.FromPdfPage(page);
                gfx.DrawRectangle(PdfSharp.Drawing.XBrushes.SteelBlue, 10, 10, 50 + i % 50, 40);
            }
            document.Save(path);
        }
        PdfPreflight.Check(path, ct);
        using var reopened = PdfSharpConverter.Open(path, PdfDocumentOpenMode.Import, ct);
        Assert.Equal(300, reopened.PageCount);
        Assert.Equal(300, PdfPreviewSource.Open(path).PageCount);
    }

    // ───────────────────────── Decoders ─────────────────────────

    [Fact]
    public void The_decoders_unpack_as_the_PDF_reference_describes()
    {
        // The LZW example of the PDF reference (7.4.4.2): "-----A---B".
        Assert.Equal("-----A---B", Encoding.Latin1.GetString(PdfPreflight.Decoders.Lzw([0x80, 0x0B, 0x60, 0x50, 0x22, 0x0C, 0x0C, 0x85, 0x01], 100, earlyChange: true)));
        Assert.Equal("Man sure.", Encoding.Latin1.GetString(PdfPreflight.Decoders.Ascii85(Latin1("9jqo^F*2M7/c~>"), 100)));
        Assert.Equal(new byte[8], PdfPreflight.Decoders.Ascii85(Latin1("zz~>"), 100));
        Assert.Equal(new byte[] { 0x90, 0x1F, 0xA0 }, PdfPreflight.Decoders.AsciiHex(Latin1("90 1f A>"), 100));
        Assert.Equal(Latin1("abcxxxx"), PdfPreflight.Decoders.RunLength([2, (byte)'a', (byte)'b', (byte)'c', 253, (byte)'x', 128], 100));
        Assert.Equal(Latin1("hello"), PdfPreflight.Decoders.Inflate(Deflate(Latin1("hello")), 100));
        // PNG "Up" rows: the second row adds the first.
        Assert.Equal(new byte[] { 1, 2, 3, 2, 4, 6 }, PdfPreflight.Decoders.Png([2, 1, 2, 3, 2, 1, 2, 3], 1, 8, 3));

        Assert.Throws<ConversionRefusedException>(() => PdfPreflight.Decoders.Inflate(Deflate(new byte[1000]), 999));
        Assert.Throws<ConversionRefusedException>(() => PdfPreflight.Decoders.Ascii85(Latin1("zzz~>"), 11));
        Assert.Throws<ConversionRefusedException>(() => PdfPreflight.Decoders.RunLength([129, 0, 129, 0], 200));
    }
}
