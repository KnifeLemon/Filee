// PDF → HDocument with PdfPig (Apache-2.0), so PDF → DOCX / HWPX / TXT needs no Word or LibreOffice.
//
// Every page's words (with their positions, fonts, sizes and colours) become lines, lines become paragraphs, and the
// paragraphs and pictures are put in reading order, also on two-column pages (PdfDocumentReader.Layout). Headings
// come from font sizes, bold / italic from the fonts, page size and margins from the page. Running headers and
// footers (also those that change with the chapter), page numbers and a logo repeated at the top or bottom of the
// pages are left out. A page without text (a scan) becomes the rendered page as a picture (PDFium via PDFtoImage), so
// the result is complete. With "Recognize text" (PdfOptions.Ocr) Tesseract reads the scans first, and their invisible
// OCR layer is the page's text (ReadWithOcrLayer).
//
// A page turned with /Rotate is read as it is shown: landscape pages that printer drivers (PScript5, Acrobat
// Distiller) write as a portrait page turned by 90° keep their text, tables and pictures. Only a page whose text runs
// sideways as shown (a portrait page turned in a viewer) has no lines to read and becomes the rendered page.
//
// Rows laid out with tab stops (a number, a label and a date far to the right) stay one line with tabs at the PDF's
// positions, and a line that ends early although the next line's first word would have fitted (an address) keeps its
// line break.
//
// Tables drawn with lines become tables (PdfDocumentReader.Tables). Not converted: tables without rules (their cells
// come out as paragraphs in reading order), other vector drawings on text pages, annotations other than links, form
// fields. Text light enough to be invisible without such a drawing behind it (white on a dark band) is written in the
// automatic colour, so it stays readable on the white paper.

using System.Text;
using System.Text.RegularExpressions;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Infrastructure;
using PDFtoImage;
using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;
using UglyToad.PdfPig.Exceptions;
using UglyToad.PdfPig.Graphics.Colors;
using UglyToad.PdfPig.Tokens;

// PDFtoImage marks its API for the platforms PDFium ships for; Filee only targets desktop platforms, all covered.
#pragma warning disable CA1416

namespace Filee.Engines.Pdf;

/// <summary>Reads a PDF into the document model (HWPX / DOCX writers, plain text).</summary>
internal sealed partial class PdfDocumentReader
{
    /// <summary>Resolution of rendered scans and of pictures PdfPig cannot decode.</summary>
    private const int RenderDpi = 150;

    /// <summary>HWPUNIT per point.</summary>
    private const double Unit = 100;

    private static readonly Regex SubsetPrefix = new("^[A-Z]{6}\\+", RegexOptions.Compiled);

    /// <summary>PostScript names of common fonts → the family names Word and 한글 know.</summary>
    private static readonly Dictionary<string, string> KnownFonts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Helvetica"] = "Arial",
        ["Arial"] = "Arial",
        ["ArialMT"] = "Arial",
        ["ArialNarrow"] = "Arial Narrow",
        ["Times"] = "Times New Roman",
        ["TimesNewRoman"] = "Times New Roman",
        ["TimesNewRomanPS"] = "Times New Roman",
        ["TimesNewRomanPSMT"] = "Times New Roman",
        ["Courier"] = "Courier New",
        ["CourierNew"] = "Courier New",
        ["CourierNewPS"] = "Courier New",
        ["CourierNewPSMT"] = "Courier New",
        ["MalgunGothic"] = "Malgun Gothic",
        ["MicrosoftYaHei"] = "Microsoft YaHei",
        ["MicrosoftYaHeiUI"] = "Microsoft YaHei UI",
        ["MicrosoftJhengHei"] = "Microsoft JhengHei",
        ["MicrosoftJhengHeiUI"] = "Microsoft JhengHei UI",
        ["YuGothic"] = "Yu Gothic",
        ["YuMincho"] = "Yu Mincho",
        ["SegoeUI"] = "Segoe UI",
        ["TrebuchetMS"] = "Trebuchet MS",
        ["CenturyGothic"] = "Century Gothic",
        ["BookAntiqua"] = "Book Antiqua",
        ["ComicSansMS"] = "Comic Sans MS",
        ["LucidaConsole"] = "Lucida Console",
        ["PalatinoLinotype"] = "Palatino Linotype",
        ["MicrosoftSansSerif"] = "Microsoft Sans Serif",
        // Fonts for scripts that need shaping, as Word and LibreOffice name them in PDFs.
        ["ArialUnicodeMS"] = "Arial Unicode MS",
        ["NirmalaUI"] = "Nirmala UI",
        ["NirmalaText"] = "Nirmala Text",
        ["LeelawadeeUI"] = "Leelawadee UI",
        ["KhmerUI"] = "Khmer UI",
        ["LaoUI"] = "Lao UI",
        ["MyanmarText"] = "Myanmar Text",
        ["IskoolaPota"] = "Iskoola Pota",
        ["TraditionalArabic"] = "Traditional Arabic",
        ["SimplifiedArabic"] = "Simplified Arabic",
        ["SimplifiedArabicFixed"] = "Simplified Arabic Fixed",
        ["ArabicTypesetting"] = "Arabic Typesetting",
        ["SakkalMajalla"] = "Sakkal Majalla",
        ["UrduTypesetting"] = "Urdu Typesetting",
        ["AngsanaNew"] = "Angsana New",
        ["AngsanaUPC"] = "AngsanaUPC",
        ["BrowalliaNew"] = "Browallia New",
        ["CordiaNew"] = "Cordia New",
    };

    /// <summary>
    /// Families whose PostScript names are the family name without spaces ("NotoSansGujarati", "LiberationSerif",
    /// "DejaVuSans"): split again before each capital ("Noto Sans Gujarati").
    /// </summary>
    private static readonly Regex SpacedFamily = new("^(Noto|Liberation|DejaVu)[A-Z]", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Where a space goes in such a name: before a capital that follows a small letter or a digit, and between "UI" and a word.</summary>
    private static readonly Regex WordStart = new("(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly string _path;
    private readonly string _mediaFolder;
    private readonly bool _textOnly;
    private readonly bool _ocrLayer;
    private byte[]? _pdfBytes;

    /// <summary>What pictures PdfPig can't decode are cut out of instead of the PDF itself (the slides' PDF without its text).</summary>
    private Func<byte[]>? _renderSource;
    private int _pictures;

    private PdfDocumentReader(string path, string mediaFolder, bool textOnly, bool ocrLayer = false)
    {
        _path = path;
        _mediaFolder = mediaFolder;
        _textOnly = textOnly;
        _ocrLayer = ocrLayer;
    }

    /// <summary>Reads <paramref name="path"/> with pictures (extracted into <paramref name="mediaFolder"/>) and scans.</summary>
    public static HDocument Read(string path, string mediaFolder) => new PdfDocumentReader(path, mediaFolder, textOnly: false).ReadDocument();

    /// <summary>
    /// Like <see cref="Read"/>, but the invisible text of a scan (its OCR layer, PdfOptions.Ocr) is the page's text:
    /// the words become paragraphs and the scan under them is left out.
    /// </summary>
    public static HDocument ReadWithOcrLayer(string path, string mediaFolder) =>
        new PdfDocumentReader(path, mediaFolder, textOnly: false, ocrLayer: true).ReadDocument();

    /// <summary>
    /// Reads only the text, including invisible text (the OCR layer of scanned PDFs); pictures and scans are left out.
    /// </summary>
    public static HDocument ReadText(string path) => new PdfDocumentReader(path, "", textOnly: true).ReadDocument();

    /// <summary>Plain text extracted from a PDF together with the first emitted paragraph index of each page (-1 if empty).</summary>
    internal sealed record ExtractedPdfText(string Text, int[] PageStarts, int ParagraphCount);

    /// <summary>
    /// Like <see cref="ReadText"/> followed by <see cref="PlainText"/>, also recording which paragraph starts each PDF page.
    /// </summary>
    public static ExtractedPdfText ReadTextWithPages(string path)
    {
        var reader = new PdfDocumentReader(path, "", textOnly: true);
        var paragraphPages = new Dictionary<HParagraph, int>(ReferenceEqualityComparer.Instance);
        var document = reader.ReadDocument(paragraphPages, out var pageCount);
        return PlainTextWithPages(document, paragraphPages, pageCount);
    }

    // ───────────────────────── Model of a page ─────────────────────────

    /// <summary>
    /// A word with its box (points, y upwards from the bottom of the visible page) and formatting.
    /// <paramref name="DrawnForward"/>: its page draws right-to-left text left to right in reading order (PageWord).
    /// </summary>
    private sealed record TextWord(string Text, double Left, double Right, double Top, double Bottom, double Baseline, double Size, HCharFormat Format, string? Link,
        bool DrawnForward = false)
    {
        /// <summary>
        /// The width that has to fit at the end of a line for the word to start there: all of it, or in Chinese and
        /// Japanese text, which wraps between any two characters, its first two characters (a punctuation mark may not
        /// start a line, so one alone moves on with the character before it).
        /// </summary>
        public double Start { get; init; } = Right - Left;

        /// <summary>The word of the page this is a piece of, and which: the pieces of one word are joined without a space.</summary>
        public (int Word, int Index)? Piece { get; init; }

        /// <summary>How many of its first characters are read as they are drawn, brackets included, with the Latin words around them (MoveEdgeNeutrals).</summary>
        public int Kept { get; init; }

        /// <summary>
        /// Whether its leftmost character was drawn right after its digits, as in the "1-" of right-to-left text. An amount
        /// ("-1", ".5") looks the same, but is drawn from its sign on or in one go, or by Word with a space between two cells.
        /// </summary>
        public bool DigitsFirst { get; init; }

        public bool Continues(TextWord other) =>
            Piece is { } piece && other.Piece is { } before && piece.Word == before.Word && Math.Abs(piece.Index - before.Index) == 1;
    }

    /// <summary>A text line (or the part of it in one column).</summary>
    private sealed class TextLine(List<TextWord> words, int row = 0)
    {
        public List<TextWord> Words { get; } = words;

        /// <summary>The row of the page the line is on: the parts of a line split at wide gaps share it.</summary>
        public int Row { get; } = row;

        /// <summary>Indexes of the words a tab leads to (the start of each part after the first of a tabbed row).</summary>
        public List<int> Tabs { get; } = [];

        private int? _leaderIndex;

        /// <summary>Index of the word holding the dot leader of a table-of-contents entry ("Title.....12"), -1 for other lines.</summary>
        public int LeaderIndex => _leaderIndex ??= FindLeader(Words);

        public double Left => Words[0].Left;
        public double Right => Words[^1].Right;
        public double Top => Words.Max(w => w.Top);
        public double Bottom => Words.Min(w => w.Bottom);
        public double Baseline => Words[0].Baseline;
        public double Size => Words.Max(w => w.Size);

        private double? _mainSize;

        /// <summary>
        /// Size of most of the line's characters (rounded to half points), like <see cref="Item.Size"/>: one larger word
        /// (an emphasised word or a name) does not change it, a line that is larger throughout does.
        /// </summary>
        public double MainSize => _mainSize ??= Words.GroupBy(w => Math.Round(w.Size * 2) / 2)
            .OrderByDescending(g => g.Sum(w => w.Text.Length)).ThenByDescending(g => g.Key).Select(g => g.Key).First();

        public string Text => string.Join(' ', Words.Select(w => w.Text));

        private bool? _rightToLeft;

        /// <summary>Mostly Arabic or Hebrew: read from right to left, so its first word is the rightmost one.</summary>
        public bool RightToLeft => _rightToLeft ??= ComplexScripts.Direction(string.Concat(Words.Select(w => w.Text))) < 0;

        /// <summary>Whether the line starts, at its right end, with the marker of a right-to-left list item. See MarkRightToLeftItems.</summary>
        public bool RightToLeftMarker { get; set; }

        /// <summary>
        /// Whether the line, judged alone, starts at its right end with the bullet or number of a right-to-left list and the
        /// gap of a tab: without the gap, "3." or "(15)" may stand in a sentence and "-1" may be a negative number. In a line of
        /// mostly Latin text only a number drawn from the right counts: "(3)" may be the line's end. Such a line is no item where
        /// that would change the order of its numbers and Latin words ("Total: 2 450.50").
        /// </summary>
        public bool LooksMarked => EndsWithDrawnMarker && Words.Count > 1
            && (RightToLeft || Words[^1].Text[0] is '.' or '۔' or ')')
            && GapBeforeLastWord(0.8)
            && Words.Any(w => ComplexScripts.Direction(w.Text) < 0)
            && (RightToLeft || !MovesNumbers(Words.GetRange(0, Words.Count - 1)));

        /// <summary>
        /// Beside a marked list, whether this line reads from the right without the marks. Only set where its text depends on
        /// it ("-25", "2 450.50 درهم", "Offer valid until May."): it keeps that side. See MarkRightToLeftItems.
        /// </summary>
        public bool? FromRight { get; set; }

        /// <summary>Whether the rightmost word looks like the bullet or number of a right-to-left list, and is drawn like one.</summary>
        public bool EndsWithDrawnMarker => !Words[^1].DrawnForward && Words[^1].DigitsFirst && DrawnListMarker.IsMatch(Words[^1].Text);

        /// <summary>Whether the last word stands off by more than this many em, and by more than the line's usual gap (justified text).</summary>
        public bool GapBeforeLastWord(double em)
        {
            var gap = Words[^1].Left - Words[^2].Right;
            var others = Words.Zip(Words.Skip(1), (a, b) => b.Left - a.Right).SkipLast(1).Order().ToList();
            return gap > em * Words[^1].Size && (others.Count == 0 || gap > 1.2 * others[others.Count / 2]);
        }

        /// <summary>The word the line starts with in reading order.</summary>
        public TextWord First => RightToLeft ? Words[^1] : Words[0];

        /// <summary>The word the line ends with in reading order.</summary>
        public TextWord Last => RightToLeft ? Words[0] : Words[^1];
    }

    /// <summary>A paragraph, a picture or a ruled table on a page, the unit of reading order.</summary>
    private sealed class Item
    {
        public List<TextLine> Lines { get; } = [];
        public string? PicturePath { get; init; }
        public PdfRectangle? PictureBounds { get; init; }

        /// <summary>The page's text sits on this picture (a watermark or stamp drawn first): it floats behind the text.</summary>
        public bool Behind { get; init; }

        /// <summary>
        /// The picture lies across a ruled table's cells without belonging to one (a stamp set over the table): it
        /// floats in front of the table at its place on the paper, since any cell would push it out of place.
        /// </summary>
        public bool OnTable { get; set; }
        public RuledTable? Table { get; init; }

        private PdfRectangle? Box => PictureBounds ?? Table?.Bounds;

        public double Left => Box?.Left ?? Lines.Min(l => l.Left);
        public double Right => Box?.Right ?? Lines.Max(l => l.Right);
        public double Top => Box?.Top ?? Lines[0].Top;
        public double Bottom => Box?.Bottom ?? Lines[^1].Bottom;

        /// <summary>
        /// The top that reading order compares: a text item's first line about 0.95 em above its baseline (as in
        /// <see cref="SpaceBefore"/>), and a picture or table's own top. A formula's or superscript's font box can reach
        /// far higher than its glyphs, which would lift a line below the line it follows (#1829).
        /// </summary>
        public double ReadingTop => Lines.Count == 0 ? Top : Lines[0].Baseline + 0.95 * Size;
        public double Width => Right - Left;
        public bool IsPicture => PicturePath is not null;
        public bool IsTable => Table is not null;

        /// <summary>Size of most of the text (by characters).</summary>
        public double Size => Lines.SelectMany(l => l.Words).GroupBy(w => Math.Round(w.Size * 2) / 2)
            .OrderByDescending(g => g.Sum(w => w.Text.Length)).Select(g => g.Key).FirstOrDefault(10);

        public string Text => Table?.Text ?? string.Join(' ', Lines.Select(l => l.Text));

        /// <summary>A paragraph of mostly right-to-left lines, or an item of a right-to-left list, however much Latin text it has.</summary>
        public bool RightToLeft => !IsPicture && !IsTable && (FromRight ?? Lines.Count(l => l.RightToLeft) * 2 > Lines.Count);

        /// <summary>The side an item of a right-to-left list, or a line that says so, is read from.</summary>
        public bool? FromRight => Lines[0].RightToLeftMarker && Lines[0].Words.Count > 1 ? true : Lines.FirstOrDefault(l => l.FromRight is not null)?.FromRight;

        /// <summary>Left and right edges of the column (or the text area) the item sits in, set by the reading order.</summary>
        public double ContainerLeft { get; set; }
        public double ContainerRight { get; set; }
    }

    private sealed class PageContent(int index, double width, double height)
    {
        public int Index { get; } = index;
        public double Width { get; } = width;
        public double Height { get; } = height;
        public List<Item> Items { get; set; } = [];
        public bool Scanned { get; set; }
        public string? ScanPath { get; set; }
    }

    // ───────────────────────── Document ─────────────────────────

    private HDocument ReadDocument(Dictionary<HParagraph, int>? paragraphPages = null) =>
        ReadDocument(paragraphPages, out _);

    private HDocument ReadDocument(Dictionary<HParagraph, int>? paragraphPages, out int pageCount)
    {
        PdfPreflight.Check(_path, forPdfPig: true);
        using (var pdf = Open(_path))
        {
            _pdf = pdf;
            var pages = new List<PageContent>();
            try
            {
                foreach (var page in pdf.GetPages())
                    pages.Add(ReadPage(page));
            }
            catch (PdfDocumentEncryptedException)
            {
                throw PasswordProtected();
            }

            pageCount = pages.Count;
            RemoveRepeatedHeadersAndFooters(pages);
            foreach (var page in pages.Where(p => !p.Scanned))
                page.Items = ReadingOrder(page.Items);
            var title = NullIfBlank(pdf.Information.Title);
            return Build(pages, title, paragraphPages);
        }
    }

    /// <summary>
    /// Opens <paramref name="path"/> with PdfPig. A file PdfPig can't parse but PDFsharp opens without a password is
    /// read from a copy of its pages that PDFsharp writes without encryption (#2470: RC4 files that keep the objects
    /// PdfPig needs first in encrypted object streams, as Aspose.Pdf writes them). The file on disk is never changed.
    /// </summary>
    internal static PdfDocument Open(string path)
    {
        var options = new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true };
        try
        {
            return PdfDocument.Open(path, options);
        }
        catch (PdfDocumentEncryptedException)
        {
            throw PasswordProtected();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (PlainCopy(path) is not { } copy)
                throw;
            // The first check saw this file's objects encrypted, so what they hold is checked here.
            return PdfDocument.Open(PdfPreflight.Checked(copy, forPdfPig: true), options);
        }
    }

    /// <summary>The pages of <paramref name="path"/> in a new PDF without encryption, or null when PDFsharp can't open it.</summary>
    private static byte[]? PlainCopy(string path)
    {
        try
        {
            using var source = PdfSharpConverter.Open(path, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
            using var copy = new PdfSharp.Pdf.PdfDocument();
            foreach (var page in source.Pages)
                copy.AddPage(page);
            using var stream = new MemoryStream();
            PdfSharpConverter.SaveDated(copy, stream, closeStream: false);
            return stream.ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    internal static InvalidOperationException PasswordProtected() =>
        new("The PDF is password-protected. Open it with its password and save a copy without one, then convert that copy.");

    /// <summary>
    /// The text of each page in <paramref name="pages"/> (zero-based), read like <see cref="ReadText"/> (reading order,
    /// invisible OCR text included) but page by page, with running heads and page numbers kept: "" for a page without
    /// text. Paragraphs are separated by an empty line, lines end with CR LF.
    /// </summary>
    public static IReadOnlyList<string> PageTexts(string path, IReadOnlyList<int> pages, CancellationToken cancellationToken = default)
    {
        PdfPreflight.Check(path, cancellationToken, forPdfPig: true);
        var reader = new PdfDocumentReader(path, "", textOnly: true);
        try
        {
            using var pdf = Open(path);
            reader._pdf = pdf;
            var texts = new List<string>(pages.Count);
            foreach (var index in pages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = reader.ReadPage(pdf.GetPage(index + 1));
                if (page.Scanned)
                {
                    texts.Add("");
                    continue;
                }
                page.Items = ReadingOrder(page.Items);
                texts.Add(PlainText(reader.Build([page], null)).TrimEnd());
            }
            return texts;
        }
        catch (PdfDocumentEncryptedException)
        {
            throw PasswordProtected();
        }
    }

    private PageContent ReadPage(Page page)
    {
        // PdfPig gives every position (letters, lines, pictures, links) on the page as it is shown: turned by its
        // /Rotate and measured from the bottom-left corner of its visible part (the crop box). Page.Width and Height
        // are that part's size, width and height swapped on a page turned by 90°, as PDFium renders it.
        var content = new PageContent(page.Number - 1, page.Width, page.Height);
        NoteEmbeddedStyles(page);

        var pageLetters = Levelled(ContentLetters(page), new PdfPoint(page.Width / 2, page.Height / 2));
        List<Rule> rules = [];
        List<(PdfRectangle Bounds, string Color)> shades = [];
        if (!_textOnly)
            (rules, shades) = PageRules(page.Paths);
        var words = TextWords(pageLetters, Links(page), rules.Where(r => !r.Horizontal).ToList());

        if (words.Count == 0)
        {
            // A scan, a page of drawings, or a page whose text runs sideways as shown (a portrait page turned by
            // /Rotate): the rendered page keeps everything.
            content.Scanned = true;
            if (!_textOnly)
                content.ScanPath = RenderScan(page.Number - 1);
            return content;
        }

        // Plain text (TXT, page texts for slides) keeps table cells as paragraphs in reading order.
        List<RuledTable> tables = [];
        if (!_textOnly)
        {
            tables = RuledTables(rules, shades, words);
            var backgrounds = new Lazy<List<PdfRectangle>>(() => Backgrounds(page));
            DarkenLightText(words, backgrounds);
            // A cell without a fill is as white as the page (its table lay on a band or a page-wide background).
            foreach (var cell in tables.SelectMany(t => t.Cells).Where(c => c.Fill is null))
                DarkenLightText(cell.Words, backgrounds);
            UnderlineWordsOverRules(words, rules);
        }
        content.Items = words.Count > 0 ? TextItems(words) : [];
        content.Items.AddRange(tables.Select(t => new Item { Table = t }));
        // A picture in a table cell goes into that cell, the others stay pictures of the page.
        if (!_textOnly)
            content.Items.AddRange(PlacePictures(tables, Pictures(page, content)));
        return content;
    }

    /// <summary>The page's links to web pages and e-mail addresses, with their boxes.</summary>
    private static List<(PdfRectangle Bounds, string Uri)> Links(Page page) =>
        page.GetHyperlinks()
            .Where(h => h.Uri is { } uri && (uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)))
            .Select(h => (h.Bounds, Uri: h.Uri!))
            .ToList();

    /// <summary>
    /// The horizontal words of <paramref name="pageLetters"/> with their boxes and formatting, linked where they lie in
    /// one of <paramref name="links"/>. A word that runs across one of <paramref name="vertical"/> (a table's column
    /// edge, where the wrapped texts of two cells were joined without a space) is cut in two there, so each side can
    /// go to the cell it belongs to. Invisible text (an OCR layer) only when the text is read or OCR was asked for.
    /// </summary>
    private List<TextWord> TextWords(List<Letter> pageLetters, List<(PdfRectangle Bounds, string Uri)> links, List<Rule> vertical)
    {
        // Text that needs shaping (Arabic, Indic, ...) is read in content-stream order (PdfDocumentReader.ComplexText).
        var pageWords = HasComplexText(pageLetters)
            ? ComplexWords(pageLetters)
            : NearestNeighbourWordExtractor.Instance.GetWords(pageLetters.Where(l => l.Value.Length > 0).ToList())
                .Where(w => w.TextOrientation == TextOrientation.Horizontal && w.Letters.Count > 0)
                .Select(w => new PageWord(w.Text, w.BoundingBox, w.Letters, w.Letters[0]));

        var words = new List<TextWord>();
        var source = 0;
        foreach (var word in pageWords)
        {
            // Only words of real characters or no-break spaces are read; a word of plain blanks is dropped.
            if (word.Text.All(ch => ch != '\u00A0' && char.IsWhiteSpace(ch)))
                continue;
            // A no-break space is a width on the page (a form's placeholders line up with them): keep it, so the
            // line's right edge stays where the PDF puts it; plain spaces and other blanks are dropped.
            var letters = word.Letters.Where(l => l.Value.Length > 0 && !(l.Value.Length == 1 && char.IsWhiteSpace(l.Value[0]) && l.Value[0] != '\u00A0')).ToList();
            if (letters.Count == 0)
                continue;
            // Invisible text is the OCR layer of a scan: part of the text, not of the page's look (unless OCR was asked for).
            var invisible = letters.All(l => l.RenderingMode == TextRenderingMode.Neither);
            if (!_textOnly && !_ocrLayer && invisible)
                continue;

            static bool DigitsFirst(List<Letter> part)
            {
                var digits = part.Where(l => l.Value.Any(char.IsDigit)).Select(l => l.TextSequence).ToList();
                return digits.Count == 0 || part.MinBy(l => l.StartBaseLine.X)!.TextSequence == digits.Max() + 1;
            }

            void Add(List<Letter> part, string text, bool wholeWord, (int, int)? piece = null)
            {
                var lead = wholeWord && !string.IsNullOrWhiteSpace(word.Lead.Value) ? word.Lead : part[0];
                var box = wholeWord ? word.Box : Bounds(part);
                var size = Median(part.Select(LetterSize));
                var center = new PdfPoint((box.Left + box.Right) / 2, (box.Top + box.Bottom) / 2);
                var link = links.FirstOrDefault(l => Inside(l.Bounds, center)).Uri;
                var format = Format(lead, size);
                // An OCR layer's font only places the words (Tesseract's GlyphLessFont): the document's own font is used.
                if (invisible)
                    format = format with { Font = null, Bold = false, Italic = false };
                words.Add(new TextWord(CleanText(text), box.Left, box.Right, box.Top, box.Bottom,
                    lead.StartBaseLine.Y, Math.Max(1, size), format, link, word.DrawnForward)
                { Start = StartWidth(part, box), Piece = piece, DigitsFirst = DigitsFirst(part) });
            }

            // A word whose letters differ in colour (a dark label glued to a white entry: CJK text without spaces
            // is one word to the extractor) is written as several words; the first letter's colour would paint
            // over the rest, a white entry would come out dark. A word cut by a column edge is split there first.
            // The word's own text is in reading order; the letters of a split piece are only its own characters.
            var pieces = 0;
            foreach (var part in SplitAtRules(letters, vertical))
            {
                var runs = ColourRuns(part);
                if (part == letters && runs.Count == 1)
                    Add(letters, word.Text, true);
                else
                    foreach (var run in runs)
                        Add(run, string.Concat(run.Select(l => l.Value)), false, (source, pieces++));
            }
            source++;
        }
        // Nothing but no-break spaces: a page without text (a scan, a drawing).
        return words.TrueForAll(w => string.IsNullOrWhiteSpace(w.Text)) ? [] : words;
    }

    /// <summary>
    /// The pieces of <paramref name="letters"/> between the page's vertical rules: a rule that falls in the gap
    /// between two letters (a table's column edge, where the wrapped texts of two cells join without a space) cuts
    /// the word, so each side can go to the cell it belongs to. The gap must be wider than the word's others: letters
    /// at an even distance are one text that runs on over the rule (#1311) and stays whole. Without a cut,
    /// <paramref name="letters"/> comes back.
    /// </summary>
    internal static List<List<Letter>> SplitAtRules(List<Letter> letters, List<Rule> vertical)
    {
        var parts = new List<List<Letter>>();
        var start = 0;
        double Gap(int i) => letters[i].BoundingBox.Left - letters[i - 1].BoundingBox.Right;
        var usual = vertical.Count > 0 && letters.Count > 2 ? Math.Max(0, Median(Enumerable.Range(1, letters.Count - 1).Select(Gap))) : 0;
        for (var i = 1; i < letters.Count; i++)
        {
            var (prev, letter) = (letters[i - 1], letters[i]);
            var cut = Gap(i) > usual + 1 && vertical.Any(v => v.Position > prev.BoundingBox.Right + 0.5
                                        && v.Position < letter.BoundingBox.Left - 0.5
                                        && v.Start < prev.BoundingBox.Top && v.End > prev.BoundingBox.Bottom);
            if (!cut)
                continue;
            parts.Add(letters[start..i]);
            start = i;
        }
        if (start == 0)
            return [letters];
        parts.Add(letters[start..]);
        return parts;
    }

    /// <summary>
    /// The runs of consecutive letters of <paramref name="letters"/> that share a colour. Most words are one run
    /// (of the same <see cref="IColor"/> instance), which costs nothing.
    /// </summary>
    internal static List<List<Letter>> ColourRuns(List<Letter> letters)
    {
        var runs = new List<List<Letter>> { new() };
        runs[0].Add(letters[0]);
        var color = Color(letters[0].Color);
        for (var i = 1; i < letters.Count; i++)
        {
            var letter = letters[i];
            var next = ReferenceEquals(letter.Color, letters[i - 1].Color) ? color : Color(letter.Color);
            if (next == color)
                runs[^1].Add(letter);
            else
            {
                runs.Add([letter]);
                color = next;
            }
        }
        return runs;
    }

    /// <summary>The box around all of <paramref name="letters"/>.</summary>
    private static PdfRectangle Bounds(List<Letter> letters)
    {
        var box = letters[0].BoundingBox;
        for (var i = 1; i < letters.Count; i++)
        {
            var b = letters[i].BoundingBox;
            box = new PdfRectangle(Math.Min(box.Left, b.Left), Math.Min(box.Bottom, b.Bottom),
                Math.Max(box.Right, b.Right), Math.Max(box.Top, b.Top));
        }
        return box;
    }

    /// <summary>Words → lines → paragraphs, with tabbed rows joined.</summary>
    private static List<Item> TextItems(List<TextWord> words)
    {
        var lines = Lines(words);
        MarkRightToLeftItems(lines);
        return Grouped(lines);
    }

    private static List<Item> Grouped(List<TextLine> lines)
    {
        var items = Paragraphs(lines);
        return JoinTabbedRows(lines, items) is { } joined ? Paragraphs(joined) : items;
    }

    private static bool Inside(PdfRectangle box, PdfPoint point) =>
        point.X >= box.Left && point.X <= box.Right && point.Y >= box.Bottom && point.Y <= box.Top;

    // ───────────────────────── OCR layer at an angle ─────────────────────────

    /// <summary>
    /// Invisible text turned by less than this many degrees is the OCR layer of a page scanned or photographed at an
    /// angle; turned further, it runs sideways (a page on its side), which is not read as lines.
    /// </summary>
    private const double MaxOcrSkew = 45;

    /// <summary>
    /// The letters with the invisible ones that are turned by a small angle turned back about <paramref name="center"/>,
    /// so they lie level. Tesseract writes each line of a skewed scan along its slanted baseline (a turned text matrix,
    /// #1538): read as they lie, its words are not horizontal and were all left out ("The PDF contains no text"), and
    /// even if they were taken, a line falling by a few degrees drifts by more than its height from one end to the
    /// other and would break into a line per word. Visible text keeps its place, so born-digital pages read as before.
    /// </summary>
    private static List<Letter> Levelled(List<Letter> letters, PdfPoint center)
    {
        List<Letter>? result = null;
        for (var i = 0; i < letters.Count; i++)
        {
            var letter = letters[i];
            var angle = letter.RenderingMode == TextRenderingMode.Neither && letter.TextOrientation == TextOrientation.Other
                ? letter.BoundingBox.Rotation
                : 0;
            if (angle == 0 || Math.Abs(angle) >= MaxOcrSkew)
            {
                result?.Add(letter);
                continue;
            }
            result ??= letters.Take(i).ToList();
            result.Add(Turned(letter, -angle, center));
        }
        return result ?? letters;
    }

    /// <summary><paramref name="letter"/> turned by <paramref name="degrees"/> (counter-clockwise) about <paramref name="center"/>.</summary>
    private static Letter Turned(Letter letter, double degrees, PdfPoint center)
    {
        var cos = Math.Cos(degrees * Math.PI / 180);
        var sin = Math.Sin(degrees * Math.PI / 180);
        PdfPoint Turn(PdfPoint p) => new(center.X + (p.X - center.X) * cos - (p.Y - center.Y) * sin,
            center.Y + (p.X - center.X) * sin + (p.Y - center.Y) * cos);

        var box = letter.BoundingBox;
        PdfPoint[] corners = [Turn(box.BottomLeft), Turn(box.BottomRight), Turn(box.TopLeft), Turn(box.TopRight)];
        var level = new PdfRectangle(corners.Min(c => c.X), corners.Min(c => c.Y), corners.Max(c => c.X), corners.Max(c => c.Y));
        return new Letter(letter.Value, level, level, Turn(letter.StartBaseLine), Turn(letter.EndBaseLine), letter.Width, letter.FontSize,
            letter.FontDetails, letter.RenderingMode, letter.StrokeColor, letter.FillColor, letter.PointSize, letter.TextSequence);
    }

    /// <summary>
    /// Text too light for the white paper (white, yellow, "#D9D9D9" and lighter: luminance ≥ 0.85) that was drawn
    /// against a background a text page never writes (<see cref="Backgrounds"/>: a colour band, a picture) would come
    /// out invisible, so it is written in the automatic colour instead: readable and editable, though the band is lost
    /// as it is for every page. Light text with nothing behind it (a placeholder for a stamp or a signature, say) was
    /// drawn not to be seen and stays invisible, as in the PDF. Runs after
    /// <see cref="RuledTables"/>, so words in a shaded cell keep their colour (the fill is written with them).
    /// </summary>
    private static void DarkenLightText(List<TextWord> words, Lazy<List<PdfRectangle>> backgrounds)
    {
        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i];
            if (word.Format.Color is { } color && Luminance(color) >= LightText && OnBackground(word))
                words[i] = word with { Format = word.Format with { Color = null } };
        }

        bool OnBackground(TextWord word)
        {
            var center = new PdfPoint((word.Left + word.Right) / 2, (word.Top + word.Bottom) / 2);
            return backgrounds.Value.Any(b => Inside(b, center));
        }
    }

    /// <summary>Text (and shapes) this bright can't be seen on white paper.</summary>
    private const double LightText = 0.85;

    /// <summary>
    /// The words a thin horizontal rule runs right under are underlined when the rule starts and ends with them (a
    /// signature line under a placeholder): it is their underline. A longer one is a line of the page, such as the one
    /// under a running head. The words of tables are already taken out.
    /// </summary>
    private static void UnderlineWordsOverRules(List<TextWord> words, List<Rule> rules)
    {
        foreach (var rule in rules)
        {
            if (!rule.Horizontal || rule.Thickness > 4)
                continue;
            // The words that sit on the rule: from a descender's depth below it to a little above it.
            var over = Enumerable.Range(0, words.Count).Where(i => words[i] is var word
                && word.Bottom - rule.Position > -0.3 * word.Size && word.Bottom - rule.Position < 0.5 * word.Size
                && word.Baseline > rule.Position && word.Left >= rule.Start - 2 && word.Right <= rule.End + 2).ToList();
            if (over.Count == 0)
                continue;
            var slack = over.Max(i => words[i].Size);
            if (over.Min(i => words[i].Left) - rule.Start > slack || rule.End - over.Max(i => words[i].Right) > slack)
                continue;
            foreach (var i in over)
                words[i] = words[i] with { Format = words[i].Format with { Underline = true } };
        }
    }

    /// <summary>The perceived brightness of a "#RRGGBB" colour, 0 (black) to 1 (white); 0 for colours without RGB.</summary>
    private static double Luminance(string color)
    {
        if (color.Length != 7 || color[0] != '#')
            return 0;
        try
        {
            return (0.299 * Convert.ToInt32(color[1..3], 16)
                  + 0.587 * Convert.ToInt32(color[3..5], 16)
                  + 0.114 * Convert.ToInt32(color[5..7], 16)) / 255;
        }
        catch (FormatException)
        {
            return 0;
        }
    }

    // ───────────────────────── Text formatting ─────────────────────────

    private HCharFormat Format(Letter letter, double size)
    {
        var name = letter.FontName ?? letter.FontDetails?.Name ?? "";
        var bold = letter.FontDetails?.IsBold == true || letter.RenderingMode == TextRenderingMode.FillThenStroke
                   || Regex.IsMatch(name, "Bold|Black|Heavy|Semibold|SemiBold|Demi", RegexOptions.CultureInvariant);
        var italic = letter.FontDetails?.IsItalic == true || Regex.IsMatch(name, "Italic|Oblique", RegexOptions.CultureInvariant);
        // The embedded font is the plain one, whatever it is called (issue #1311).
        if (_embeddedStyles.GetValueOrDefault(name) is { } style)
        {
            bold &= style.Bold || letter.RenderingMode == TextRenderingMode.FillThenStroke;
            italic &= style.Italic || IsSlanted(letter);
        }
        return new HCharFormat(
            Bold: bold,
            Italic: italic,
            Size: (int)(Math.Round(size * 2) * 50),
            Font: FontFamily(name),
            Color: Color(letter.Color));
    }

    /// <summary>"ABCDEF+TimesNewRomanPS-BoldMT" → "Times New Roman"; null for names that are no family (F1, T3Font_0).</summary>
    internal static string? FontFamily(string postScriptName)
    {
        var name = SubsetPrefix.Replace(postScriptName, "");
        var cut = name.IndexOfAny(['-', ',']);
        if (cut > 0)
            name = name[..cut];
        foreach (var suffix in new[] { "PSMT", "MT", "PS" })
        {
            if (name.Length > suffix.Length + 2 && name.EndsWith(suffix, StringComparison.Ordinal))
            {
                if (KnownFonts.TryGetValue(name, out var mapped))
                    return mapped;
                name = name[..^suffix.Length];
            }
        }
        if (KnownFonts.TryGetValue(name, out var known))
            return known;
        if (SpacedFamily.IsMatch(name))
        {
            // "NotoSansCJKkr" → "Noto Sans CJK KR"
            var cjk = Regex.Match(name, "CJK(kr|jp|sc|tc|hk)$", RegexOptions.CultureInvariant);
            var spaced = WordStart.Replace(cjk.Success ? name[..cjk.Index] : name, " ").Replace("Deja Vu", "DejaVu", StringComparison.Ordinal);
            return cjk.Success ? $"{spaced} CJK {cjk.Groups[1].Value.ToUpperInvariant()}" : spaced;
        }
        return name.Length < 3 || Regex.IsMatch(name, "^(F|T3Font_?|Font)\\d+$", RegexOptions.CultureInvariant) ? null : name;
    }

    /// <summary>
    /// "#RRGGBB" of a text colour, black included: heading styles of the HWPX template are coloured, the PDF's text
    /// was not.
    /// </summary>
    private static string? Color(IColor? color)
    {
        if (color is null)
            return null;
        try
        {
            var (r, g, b) = color.ToRGBValues();
            return $"#{Channel(r):X2}{Channel(g):X2}{Channel(b):X2}";
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException or IndexOutOfRangeException)
        {
            return null; // pattern and other colours without an RGB value
        }

        static int Channel(double value) => (int)Math.Round(Math.Clamp(value, 0, 1) * 255);
    }

    /// <summary>
    /// Latin ligatures (ﬁ, ﬂ, ...) and the presentation forms of Arabic and Hebrew (a font's positional shapes and
    /// ligatures such as ﻻ, which some PDFs map their glyphs to) as letters, so the text can be searched and edited.
    /// </summary>
    private static string CleanText(string text)
    {
        if (!text.Any(IsPresentationForm))
            return text;
        var sb = new StringBuilder(text.Length + 4);
        foreach (var ch in text)
            // A spacing form of a vowel sign (ﹰ) comes back with a space in front of the sign.
            sb.Append(IsPresentationForm(ch) ? ch.ToString().Normalize(NormalizationForm.FormKC).TrimStart(' ') : ch.ToString());
        return sb.ToString();
    }

    /// <summary>The blocks of Alphabetic and Arabic Presentation Forms, without the noncharacters in them.</summary>
    /// <summary><see cref="TextWord.Start"/> of a word made of <paramref name="letters"/>, left to right.</summary>
    private static double StartWidth(List<Letter> letters, PdfRectangle box)
    {
        var han = 0;
        foreach (var letter in letters)
        {
            if (letter.Value.Length > 0 && IsCjk(letter.Value[0]) && ++han == 2)
                return Math.Clamp(letter.GlyphRectangle.Right - box.Left, 0, box.Right - box.Left);
        }
        return box.Right - box.Left;
    }

    private static bool IsPresentationForm(char ch) => ch is >= 'ﬀ' and <= 'ﬆ' or >= 'יִ' and <= '﷏' or >= 'ﷰ' and <= '﷿' or >= 'ﹰ' and <= 'ﻼ';

    // ───────────────────────── Pictures ─────────────────────────

    /// <summary>Pictures of a text page. A picture covering the page behind text is the scan under an OCR layer: skipped.</summary>
    private IEnumerable<Item> Pictures(Page page, PageContent content)
    {
        var result = new List<Item>();
        SKBitmap? rendered = null;
        try
        {
            foreach (var image in page.GetImages().Take(200))
            {
                var box = image.BoundingBox;
                var bounds = new PdfRectangle(Math.Max(0, box.Left), Math.Max(0, box.Bottom), Math.Min(content.Width, box.Right), Math.Min(content.Height, box.Top));
                if (bounds.Width < 6 || bounds.Height < 6 || image.IsImageMask)
                    continue;
                if (bounds.Width * bounds.Height > 0.85 * content.Width * content.Height)
                    continue;

                string? path = null;
                if (IsPlainJpeg(image))
                {
                    path = NewMediaPath("jpg");
                    File.WriteAllBytes(path, image.RawMemory.ToArray());
                }
                else if (image.TryGetPng(out var png))
                {
                    path = NewMediaPath("png");
                    File.WriteAllBytes(path, png);
                }
                else
                {
                    // JPEG 2000, CCITT, unusual colour spaces ...: cut the picture out of the rendered page.
                    rendered ??= Render(content.Index);
                    path = Crop(rendered, bounds, content);
                }
                if (path is not null)
                    result.Add(new Item { PicturePath = path, PictureBounds = bounds, Behind = SitsUnderText(bounds, content) });
            }
        }
        finally
        {
            rendered?.Dispose();
        }
        return result;

        /// <summary>
        /// True when the page's words sit on the picture (a watermark or a stamp drawn first, the text over it): as an
        /// inline picture it would push those words apart, so it floats behind the text instead.
        /// </summary>
        static bool SitsUnderText(PdfRectangle bounds, PageContent content)
        {
            IEnumerable<PdfRectangle> Boxes() => content.Items
                .SelectMany(i => i.Lines.Select(l => new PdfRectangle(l.Left, l.Bottom, l.Right, l.Top))
                    .Concat((i.Table?.Cells ?? []).SelectMany(c => c.Words)
                        .Select(w => new PdfRectangle(w.Left, w.Bottom, w.Right, w.Top))));
            var covered = Boxes().Sum(l => Intersection(l, bounds));
            return covered > 200 && covered > 0.15 * bounds.Width * bounds.Height;
        }
    }

    /// <summary>A DCT (JPEG) stream in grey or RGB without a decode array: the bytes are a JPEG file as they are.</summary>
    private static bool IsPlainJpeg(IPdfImage image)
    {
        var dictionary = image.ImageDictionary;
        if (!dictionary.TryGet(NameToken.Filter, out var filter))
            return false;
        var name = filter switch
        {
            NameToken single => single.Data,
            ArrayToken { Data.Count: 1 } array when array.Data[0] is NameToken only => only.Data,
            _ => null,
        };
        if (name is not ("DCTDecode" or "DCT") || dictionary.ContainsKey(NameToken.Decode))
            return false;
        var components = image.ColorSpaceDetails?.NumberOfColorComponents ?? 3;
        return components is 1 or 3;
    }

    private string NewMediaPath(string extension)
    {
        Directory.CreateDirectory(_mediaFolder);
        return Path.Combine(_mediaFolder, $"pdf-{++_pictures}.{extension}");
    }

    private SKBitmap Render(int pageIndex)
    {
        _pdfBytes ??= PdfPreflight.Checked(_renderSource?.Invoke() ?? File.ReadAllBytes(_path));
        return Conversion.ToImage(_pdfBytes, pageIndex, null,
            new RenderOptions(Dpi: RenderDpi, WithAnnotations: true, WithFormFill: true, BackgroundColor: SKColors.White));
    }

    /// <summary>The whole page as a JPEG, the format of scans.</summary>
    private string RenderScan(int pageIndex)
    {
        using var bitmap = Render(pageIndex);
        var path = NewMediaPath("jpg");
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 85);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private string? Crop(SKBitmap page, PdfRectangle bounds, PageContent content)
    {
        var scaleX = page.Width / content.Width;
        var scaleY = page.Height / content.Height;
        var rect = SKRectI.Round(new SKRect(
            (float)(bounds.Left * scaleX), (float)((content.Height - bounds.Top) * scaleY),
            (float)(bounds.Right * scaleX), (float)((content.Height - bounds.Bottom) * scaleY)));
        rect.Intersect(new SKRectI(0, 0, page.Width, page.Height));
        if (rect.Width < 2 || rect.Height < 2)
            return null;
        using var part = new SKBitmap();
        if (!page.ExtractSubset(part, rect))
            return null;
        var path = NewMediaPath("png");
        using var image = SKImage.FromBitmap(part);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    // ───────────────────────── Headers and footers ─────────────────────────

    private static readonly Regex PageNumber = new(
        "^[\\s\\-–—(\\[]*(page|p\\.|페이지|第)?\\s*\\d+\\s*(/|of|페이지|쪽|页)?\\s*\\d*[\\s\\-–—)\\]]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Page numbers in roman numerals ("iv", "- XII -"), as front matter is often numbered.</summary>
    private static readonly Regex RomanPageNumber = new(
        "^[\\s\\-–—(\\[]*(?=[ivxlcdm])m{0,3}(cm|cd|d?c{0,3})(xc|xl|l?x{0,3})(ix|iv|v?i{0,3})[\\s\\-–—)\\]]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Leaves out what sits at the top or bottom edge of the pages only because it is a page (running heads, footers,
    /// page numbers), so text exports read on without it:
    /// <list type="bullet">
    /// <item>paragraphs that repeat on most pages (digits are ignored, so "Page 3" matches "Page 4");</item>
    /// <item>running heads that change with the chapter: the same text at the same height on three pages or more,
    /// no larger than the body text (a heading that starts several pages is larger, and stays);</item>
    /// <item>bare page numbers ("12", "- 12 -", "Page 3 of 10", "iv");</item>
    /// <item>the same picture (a logo) at the same place on most pages.</item>
    /// </list>
    /// </summary>
    private static void RemoveRepeatedHeadersAndFooters(List<PageContent> pages)
    {
        var textPages = pages.Where(p => !p.Scanned).ToList();
        if (textPages.Count < 2)
            return;
        bool AtEdge(Item item, PageContent page) => item.Top > page.Height * 0.9 || item.Bottom < page.Height * 0.1;
        static string Key(Item item) => Regex.Replace(item.Text, "\\d+", "#").Trim();
        static (string Key, long Top) Place(Item item) => (Key(item), (long)Math.Round(item.Top / 2));

        var edgeText = textPages.SelectMany(p => p.Items.Where(i => !i.IsPicture && AtEdge(i, p)).Select(i => (Page: p.Index, Item: i))).ToList();
        var counts = edgeText.Select(x => (x.Page, Key: Key(x.Item))).Distinct()
            .GroupBy(x => x.Key)
            .ToDictionary(g => g.Key, g => g.Count());
        var placeCounts = edgeText.Select(x => (x.Page, Place: Place(x.Item))).Distinct()
            .GroupBy(x => x.Place)
            .ToDictionary(g => g.Key, g => g.Count());
        var bodySize = BodySize([.. textPages.SelectMany(p => p.Items.Where(i => !i.IsPicture))]);
        var needed = Math.Max(2, (int)Math.Ceiling(textPages.Count * 0.5));

        bool RunningText(Item item) =>
            item.Lines.Count <= 2
            && (counts.GetValueOrDefault(Key(item)) >= needed
                || (placeCounts.GetValueOrDefault(Place(item)) >= 3 && item.Size <= bodySize + 0.5)
                || PageNumber.IsMatch(item.Text) || RomanPageNumber.IsMatch(item.Text));

        var pictureKeys = textPages.SelectMany(p => p.Items.Where(i => i.IsPicture && AtEdge(i, p))).ToDictionary(i => i, PictureKey);
        var pictureCounts = textPages
            .SelectMany(p => p.Items.Where(pictureKeys.ContainsKey).Select(i => (Page: p.Index, Key: pictureKeys[i])).Distinct())
            .GroupBy(x => x.Key)
            .ToDictionary(g => g.Key, g => g.Count());

        foreach (var page in textPages)
        {
            page.Items.RemoveAll(i => AtEdge(i, page) && (i.IsPicture
                ? pictureCounts.GetValueOrDefault(pictureKeys[i]) >= needed
                : RunningText(i)));
        }
    }

    /// <summary>A picture's place (to 2 points) and content: the same logo on every page has the same key.</summary>
    private static string PictureKey(Item item)
    {
        var bounds = item.PictureBounds!.Value;
        var bytes = File.ReadAllBytes(item.PicturePath!);
        return FormattableString.Invariant($"{Math.Round(bounds.Left / 2)},{Math.Round(bounds.Top / 2)},{Math.Round(bounds.Width / 2)},{Math.Round(bounds.Height / 2)}:")
               + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
    }

    // ───────────────────────── Building the document ─────────────────────────

    private HDocument Build(List<PageContent> pages, string? title, Dictionary<HParagraph, int>? paragraphPages = null)
    {
        var document = new HDocument { Title = title };
        var items = pages.SelectMany(p => p.Items.Where(i => !i.IsPicture && !i.IsTable)).ToList();
        var bodySize = BodySize(items);
        var headingLevels = HeadingLevels(items, bodySize);
        var (left, right, top, bottom) = Margins(pages);
        var lineRatio = TypicalLineRatio(items);

        HSection? section = null;
        foreach (var page in pages)
        {
            var hpage = new HPage(Hwp(page.Width), Hwp(page.Height), Hwp(left), Hwp(right), Hwp(top), Hwp(bottom), 0, 0, 0);
            var newSection = section is null || section.Page != hpage;
            if (newSection)
            {
                section = new HSection { Page = hpage };
                document.Sections.Add(section);
            }
            var blocks = section!.Blocks;
            var first = blocks.Count;

            if (page.Scanned)
            {
                if (page.ScanPath is { } scan)
                {
                    // Floating behind the (empty) paragraph at the paper's corner: the page image never pushes text.
                    var picture = new HImage(scan)
                    {
                        Width = hpage.Width,
                        Height = hpage.Height,
                        Anchor = new HAnchor("PAPER", "LEFT", 0, "PAPER", "TOP", 0, "BEHIND_TEXT", AllowOverlap: true),
                    };
                    var paragraph = new HParagraph { MarkFormat = new HCharFormat(Size: 100) };
                    paragraph.Inlines.Add(picture);
                    blocks.Add(paragraph);
                }
                else
                {
                    blocks.Add(new HParagraph());
                }
            }
            else
            {
                // The floating pictures hang out of paragraphs at the page's top: the pages flow without explicit
                // breaks, so from further down they could drift onto the next page (and take their anchored place,
                // which is relative to the page, with them).
                var floats = page.Items.Where(i => i.IsPicture && (i.Behind || i.OnTable)).ToList();
                foreach (var item in floats)
                    blocks.Add(FloatPictureParagraph(item, page, item.OnTable ? "IN_FRONT_OF_TEXT" : "BEHIND_TEXT"));
                Item? previous = null;
                // A page packed to the bottom: the flow of a Word processor takes a little more room than the PDF
                // (every line at least its distance, nothing takes the surplus back), so the page's last block
                // slips onto the next page. Its text lines get their exact distance, enough for the font whenever
                // the PDF's distance is; rows, pictures and lines taller than their distance stay as they are (#2624).
                var packed = page.Items.Count > 0 && page.Items.Min(i => i.Bottom) <= bottom + 18;
                foreach (var item in page.Items)
                {
                    if (floats.Contains(item))
                        continue;
                    blocks.Add(item.IsPicture ? PictureParagraph(item, previous)
                        : item.IsTable ? TableBlock(item, lineRatio, packed)
                        : TextParagraph(item, previous, headingLevels, lineRatio, packed));
                    previous = item;
                }
                if (blocks.Count == first)
                    blocks.Add(new HParagraph());
            }

            // A table cannot start a page in every format: a tiny empty paragraph before it carries the page break.
            if (!newSection && blocks[first] is HTable)
                blocks.Insert(first, new HParagraph { MarkFormat = new HCharFormat(Size: 100) });
            if (!newSection && blocks[first] is HParagraph startOfPage)
                startOfPage.PageBreakBefore = true;

            if (paragraphPages is not null)
            {
                for (var i = first; i < blocks.Count; i++)
                {
                    if (blocks[i] is HParagraph paragraph)
                        paragraphPages[paragraph] = page.Index;
                }
            }
        }
        if (document.Sections.Count == 0)
        {
            var empty = new HSection();
            empty.Blocks.Add(new HParagraph());
            document.Sections.Add(empty);
        }
        return document;
    }

    private static int Hwp(double points) => (int)Math.Round(points * Unit);

    /// <summary>The size of most body text (by characters, rounded to half points).</summary>
    private static double BodySize(List<Item> items) =>
        items.SelectMany(i => i.Lines).SelectMany(l => l.Words).GroupBy(w => Math.Round(w.Size * 2) / 2)
            .OrderByDescending(g => g.Sum(w => w.Text.Length)).Select(g => g.Key).FirstOrDefault(10);

    /// <summary>Heading level by size: short paragraphs clearly larger than the body text, the largest size first.</summary>
    private static Dictionary<double, int> HeadingLevels(List<Item> items, double bodySize)
    {
        var sizes = items.Where(i => IsHeadingCandidate(i, bodySize)).Select(i => Math.Round(i.Size)).Distinct().OrderByDescending(s => s).ToList();
        var levels = new Dictionary<double, int>();
        for (var i = 0; i < sizes.Count; i++)
            levels[sizes[i]] = Math.Min(6, i + 1);
        return levels;
    }

    private static bool IsHeadingCandidate(Item item, double bodySize) =>
        !item.IsPicture && item.Lines.Count <= 3 && item.Text.Length <= 200 && item.Size >= bodySize * 1.15 && item.Size >= bodySize + 1
        && !item.Lines.Any(l => l.LeaderIndex >= 0); // a table-of-contents entry is no heading

    /// <summary>Margins shared by the text pages: the smallest distances from the paper edges to any text or picture.</summary>
    private static (double Left, double Right, double Top, double Bottom) Margins(List<PageContent> pages)
    {
        const double Min = 18, Max = 108, Default = 72;
        double? left = null, right = null, top = null, bottom = null;
        foreach (var page in pages.Where(p => !p.Scanned && p.Items.Count > 0))
        {
            left = Math.Min(left ?? double.MaxValue, page.Items.Min(i => i.Left));
            right = Math.Min(right ?? double.MaxValue, page.Width - page.Items.Max(i => i.Right));
            top = Math.Min(top ?? double.MaxValue, page.Height - page.Items.Max(i => i.Top));
            bottom = Math.Min(bottom ?? double.MaxValue, page.Items.Min(i => i.Bottom));
        }
        static double Clamp(double? value) => Math.Clamp(value ?? Default, Min, Max);
        return (Clamp(left), Clamp(right), Clamp(top), Clamp(bottom));
    }

    /// <summary>Distance between baselines relative to the font size in multi-line paragraphs (1.2 when unknown).</summary>
    private static double TypicalLineRatio(List<Item> items)
    {
        var ratios = items.Where(i => i.Lines.Count >= 2).Select(i => Pitch(i) / i.Size).Where(r => r is > 0.8 and < 3).ToList();
        return ratios.Count == 0 ? 1.2 : Median(ratios);
    }

    private static double Pitch(Item item)
    {
        var gaps = new List<double>();
        for (var i = 1; i < item.Lines.Count; i++)
            gaps.Add(item.Lines[i - 1].Baseline - item.Lines[i].Baseline);
        return gaps.Count == 0 ? item.Size * 1.2 : Median(gaps);
    }

    private static HParagraph PictureParagraph(Item item, Item? previous) => PictureParagraph([item], previous, double.MaxValue);

    /// <summary>
    /// A picture that keeps its place on the paper (a watermark the words sit on, a stamp set over a table): floats
    /// <paramref name="wrap"/>-anchored to its place from an empty paragraph that pushes nothing.
    /// </summary>
    private static HParagraph FloatPictureParagraph(Item item, PageContent page, string wrap)
    {
        var bounds = item.PictureBounds!.Value;
        var paragraph = new HParagraph { MarkFormat = new HCharFormat(Size: 100) };
        paragraph.Inlines.Add(new HImage(item.PicturePath!)
        {
            Width = Hwp(bounds.Width),
            Height = Hwp(bounds.Height),
            Anchor = new HAnchor("PAPER", "LEFT", Hwp(bounds.Left), "PAPER", "TOP", Hwp(page.Height - bounds.Top), wrap, AllowOverlap: true),
        });
        return paragraph;
    }

    /// <summary>
    /// A paragraph with pictures side by side (one on the page, more in a table cell), shrunk together to fit in
    /// <paramref name="maxWidth"/> points (a cell's inner width).
    /// </summary>
    private static HParagraph PictureParagraph(List<Item> pictures, Item? previous, double maxWidth)
    {
        const double Gap = 4; // points between pictures side by side (the space written between them)
        var (left, right) = (pictures.Min(p => p.Left), pictures.Max(p => p.Right));
        var first = pictures[0];
        var paragraph = new HParagraph();
        var containerWidth = first.ContainerRight - first.ContainerLeft;
        var snug = Math.Max(6, containerWidth * 0.05);
        var free = right - left < containerWidth * 0.9;
        var containerCenter = (first.ContainerLeft + first.ContainerRight) / 2;
        var centered = Math.Abs((left + right) / 2 - containerCenter) < snug && free;
        // A picture that hugs the right edge of its container (a stamp, a QR code in a cell's corner) stays there.
        var righted = !centered && free && Math.Abs(first.ContainerRight - right) < snug;
        paragraph.Format = new HParaFormat(Align: centered ? HAlign.Center : righted ? HAlign.Right : HAlign.Left, Before: SpaceBefore(pictures.MaxBy(p => p.Top)!, previous), After: 0,
            // Word's single line spacing (130 % in the model): a smaller multiple would cut off the top of the picture.
            LineSpacing: new HLineSpacing(HLineSpacingKind.Percent, 130));
        var widths = pictures.Sum(p => p.Width);
        var scale = Math.Min(1, Math.Max(6, maxWidth - Gap * (pictures.Count - 1)) / widths);
        foreach (var picture in pictures)
        {
            if (paragraph.Inlines.Count > 0)
                paragraph.Inlines.Add(new HText(" ", default));
            var bounds = picture.PictureBounds!.Value;
            paragraph.Inlines.Add(new HImage(picture.PicturePath!) { Width = Hwp(bounds.Width * scale), Height = Hwp(bounds.Height * scale) });
        }
        return paragraph;
    }

    /// <param name="leaders">A table-of-contents entry's dot leader becomes a tab with a dot leader; off, the dots stay text (slides).</param>
    /// <param name="packed">
    /// The page is full to the bottom (#2624): the lines get their exact distance from the PDF, so the page keeps the
    /// PDF's height in Word — but only where that distance holds the font (a taller line keeps "at least", so nothing
    /// is cut off).
    /// </param>
    private static HParagraph TextParagraph(Item item, Item? previous, Dictionary<double, int> headingLevels, double lineRatio, bool packed = false, bool leaders = true)
    {
        var size = item.Size;
        var paragraph = new HParagraph();
        var rightToLeft = item.RightToLeft;
        // A table-of-contents entry: title, dot leader and page number on one line. It becomes a left-aligned paragraph
        // (indented like the PDF's level) with a right tab with dot leader at the right edge of the text.
        var entry = leaders && !rightToLeft && item.Lines.Count == 1 && item.Lines[0].LeaderIndex >= 0;
        if (!entry && headingLevels.TryGetValue(Math.Round(size), out var level) && item.Lines.Count <= 3 && item.Text.Length <= 200)
            paragraph.HeadingLevel = level;

        // Alignment and indents relative to the column (or text area) the paragraph is in. A right-to-left paragraph
        // starts at the right: its alignment and indents are measured from that side (HParaFormat.RightToLeft).
        var containerWidth = Math.Max(1, item.ContainerRight - item.ContainerLeft);
        var lefts = item.Lines.Select(l => l.Left - item.ContainerLeft).ToList();
        var rights = item.Lines.Select(l => item.ContainerRight - l.Right).ToList();
        var (starts, ends) = rightToLeft ? (rights, lefts) : (lefts, rights);
        var tolerance = Math.Max(3, containerWidth * 0.03);
        HAlign align;
        if (entry)
            align = HAlign.Left;
        else if (item.Lines.All(l => Math.Abs((l.Left - item.ContainerLeft) - (item.ContainerRight - l.Right)) < tolerance) && lefts.Min() > containerWidth * 0.04)
            align = HAlign.Center;
        else if (ends.All(r => r < 3) && starts.Min() > containerWidth * 0.15)
            align = HAlign.Right;
        else if (item.Lines.Count >= 2 && ends.Take(ends.Count - 1).All(r => r < 2.5) && item.Width > containerWidth * 0.5)
            align = HAlign.Justify;
        else
            align = HAlign.Left;

        int? start = null, firstLine = null;
        if (align is HAlign.Left or HAlign.Justify)
        {
            var body = item.Lines.Count > 1 ? starts.Skip(1).Min() : starts[0];
            if (body > 2)
                start = Hwp(body);
            var first = starts[0] - Math.Max(0, body);
            if (Math.Abs(first) > 2)
                firstLine = Hwp(first);
        }

        // A tabbed row: a left tab stop where each part starts in the PDF.
        var tabs = rightToLeft ? [] : item.Lines.SelectMany(l => l.Tabs.Select(t => Hwp(l.Words[t].Left - item.ContainerLeft))).Distinct().Order()
            .Select(position => new HTabStop(position, HTabKind.Left, "NONE")).ToList();
        if (entry)
        {
            tabs.Add(new HTabStop(Hwp(item.Right - item.ContainerLeft), HTabKind.Right, "DOT"));
            tabs = [.. tabs.OrderBy(t => t.Position)];
        }

        var pitch = item.Lines.Count >= 2 ? Pitch(item) : size * lineRatio;
        // Exact only where the PDF's distance holds the letters: Word cuts off what sticks out of an exact line, so a
        // line without that room keeps "at least". A single line takes the document's typical distance.
        var exact = packed && item.Lines.SelectMany(l => l.Words).All(w => pitch >= w.Size * RoomForLetters(w.Text));
        paragraph.Format = new HParaFormat(
            Align: align,
            Left: start,
            FirstLine: firstLine,
            Tabs: tabs.Count > 0 ? tabs : null,
            Before: SpaceBefore(item, previous, exact ? pitch / size : lineRatio),
            After: 0,
            // "At least" the PDF's line distance: close to the original and never cuts off a larger font.
            LineSpacing: exact
                ? new HLineSpacing(HLineSpacingKind.Fixed, Hwp(Math.Clamp(pitch, size, size * 3)))
                : new HLineSpacing(HLineSpacingKind.AtLeast, Hwp(Math.Clamp(pitch, size, size * 3))),
            RightToLeft: rightToLeft ? true : null);
        paragraph.MarkFormat = new HCharFormat(Size: (int)(Math.Round(size * 2) * 50));
        Runs(item, paragraph.Inlines, rightToLeft, leaders);
        return paragraph;
    }

    /// <summary>
    /// The line distance, in font sizes, in which Word shows this text whole: 1 for plain Latin letters, more for
    /// letters that reach higher (accented capitals, Chinese, Japanese and Korean), and none is sure to be enough for
    /// scripts that stack marks (Arabic, Thai, the Indic scripts), which depends on the font.
    /// </summary>
    internal static double RoomForLetters(string text)
    {
        var room = 1.0;
        foreach (var c in text)
        {
            if (c is (>= '\u0590' and < '\u10A0') or (>= '\u1780' and < '\u18B0') or (>= '\uFB1D' and < '\uFE00') or (>= '\uFE70' and < '\uFEFF'))
                return double.PositiveInfinity;
            if (c >= '\u00C0' && char.IsLetter(c))
                room = 1.15;
        }
        return room;
    }

    /// <summary>
    /// Extra space above an item: its distance to the item right above it (in the same column) minus what a line
    /// (or a picture's own height) takes anyway. Items at the top of a column get none.
    /// </summary>
    private static int SpaceBefore(Item item, Item? previous, double lineRatio = 1.2)
    {
        if (previous is null || previous.Bottom <= item.Top - 1 || previous.Right <= item.Left || previous.Left >= item.Right)
            return 0;
        // Edges of the line boxes: a text line reaches about 0.25 em below its baseline and 0.95 em above it.
        var above = previous.Lines.Count == 0 ? previous.Bottom : previous.Lines[^1].Baseline - 0.25 * previous.Size;
        var top = item.Lines.Count == 0 ? item.Top : item.Lines[0].Baseline + 0.95 * item.Size;
        var normal = item.Lines.Count == 0 || previous.Lines.Count == 0 ? 0 : (lineRatio - 1.2) * item.Size;
        var extra = above - top - normal;
        return extra > 1 ? Hwp(Math.Min(extra, 72)) : 0;
    }

    /// <summary>
    /// Words joined into runs of equal formatting, with a space between words (not between two CJK words); line ends
    /// become spaces (not inside CJK text or after a hyphen), or
    /// line breaks where the line ended early on purpose. Tabs of a tabbed row stay tabs.
    /// </summary>
    private static void Runs(Item item, List<HInline> output, bool rightToLeft, bool leaders = true)
    {
        var pieces = new List<(string Text, HCharFormat Format, string? Link)>();
        var kept = new Dictionary<int, int>(); // piece → how many of its first characters stay as they are drawn
        for (var l = 0; l < item.Lines.Count; l++)
        {
            var line = item.Lines[l];
            // Words in reading order: a tabbed row keeps its parts where they are, from the right in right-to-left text.
            var (words, lineTabs) = line.Tabs.Count == 0 ? (InReadingOrder(line.Words, rightToLeft), line.Tabs)
                : rightToLeft ? PartsFromTheRight(line)
                : (line.Words, line.Tabs);
            // The dot leader of a table-of-contents entry becomes a tab (the paragraph has a right tab with dot leader).
            var leaderIndex = leaders && !rightToLeft && ReferenceEquals(words, line.Words) ? line.LeaderIndex : -1;
            for (var w = 0; w < words.Count; w++)
            {
                var word = words[w];
                var text = word.Text;
                string? leaderPage = null;
                if (w == leaderIndex)
                {
                    var leader = LeaderWord.Match(text);
                    text = leader.Groups["title"].Value.TrimEnd();
                    leaderPage = leader.Groups["page"].Value;
                }
                if (text.Length == 0)
                {
                    // No title in this word: the tab, then the page number if it is in this word too.
                    pieces.Add(("\t", word.Format, null));
                    if (!string.IsNullOrEmpty(leaderPage))
                        pieces.Add((leaderPage, word.Format, null));
                    continue;
                }
                if (pieces.Count > 0)
                {
                    var (previousText, previousFormat, previousLink) = pieces[^1];
                    if (w > 0 && lineTabs.Contains(w))
                    {
                        pieces.Add(("\t", word.Format, null));
                    }
                    else if (w > 0)
                    {
                        // Not between two Chinese or Japanese words: an OCR layer (Tesseract's) puts a space after
                        // every word it found, also inside a sentence of Han characters (#691). Korean keeps them.
                        if (previousText != "\t" && !(IsCjk(previousText[^1]) && IsCjk(text[0])) && !word.Continues(words[w - 1]))
                            pieces[^1] = (previousText + " ", previousFormat, previousLink);
                    }
                    else if (previousText.EndsWith('-') && previousText.Length > 1 && char.IsLetter(previousText[^2]) && text.Length > 0 && char.IsLower(text[0]))
                    {
                        pieces[^1] = (previousText[..^1], previousFormat, previousLink); // hyphenated at the line end
                    }
                    else if (EndedEarly(item, l, rightToLeft))
                    {
                        pieces.Add(("\n", word.Format, null));
                    }
                    else if (!(IsCjk(previousText[^1]) || IsCjk(text[0])))
                    {
                        pieces[^1] = (previousText + " ", previousFormat, previousLink);
                    }
                }
                if (word.Kept > 0)
                    kept[pieces.Count] = word.Kept;
                pieces.Add((text, word.Format, word.Link));
                if (leaderPage is not null)
                {
                    pieces.Add(("\t", word.Format, null));
                    if (leaderPage.Length > 0)
                        pieces.Add((leaderPage, word.Format, null));
                }
            }
        }

        if (rightToLeft)
        {
            // A list marker's brackets are checked apart from those of its text: "1)" pairs with none of them.
            var marker = item.Lines[0].RightToLeftMarker ? 1 : 0;
            TurnMirroredBrackets(pieces, kept, 0, marker);
            TurnMirroredBrackets(pieces, kept, marker, pieces.Count);
        }

        HLink? link = null;
        foreach (var group in Merge(pieces))
        {
            if (group.Text is "\t" or "\n")
            {
                link = null;
                output.Add(group.Text == "\t" ? new HTab(group.Format) : new HLineBreak(group.Format));
                continue;
            }
            var text = new HText(group.Text, group.Format);
            if (group.Link is null)
            {
                link = null;
                output.Add(text);
            }
            else
            {
                if (link is null || link.Target != group.Link)
                {
                    link = new HLink(group.Link);
                    output.Add(link);
                }
                link.Content.Add(text);
            }
        }
    }

    /// <summary>
    /// Whether line <paramref name="l"/> - 1 of the item ended although the first word of line <paramref name="l"/>
    /// would have fitted after it: a line break the author made (an address, a poem). Wrapped text never ends like
    /// that within its own width; past it only when the paragraph is clearly narrower than its column (an indented
    /// block of short lines), not a quote with a right indent.
    /// </summary>
    private static bool EndedEarly(Item item, int l, bool rightToLeft)
    {
        var previous = item.Lines[l - 1];
        var line = item.Lines[l];
        if (previous.Last.Text.EndsWith('-'))
            return false;
        var em = line.Size;
        var column = item.ContainerRight - item.ContainerLeft;
        var firstWord = line.First.Start;
        if (rightToLeft)
        {
            // Mirrored: right-to-left lines end at the left.
            var start = previous.Left - 0.3 * em - firstWord;
            if (start > item.Left + 0.5 * em)
                return true;
            return start > item.ContainerLeft + 0.5 * em && item.Left - item.ContainerLeft > 0.25 * column;
        }
        var end = previous.Right + 0.3 * em + firstWord;
        if (end < item.Right - 0.5 * em)
            return true;
        return end < item.ContainerRight - 0.5 * em && item.ContainerRight - item.Right > 0.25 * column;
    }

    /// <summary>
    /// A line's words (left to right) in reading order: from right to left in a right-to-left paragraph, with numbers
    /// and Latin words in it kept left to right, and Arabic or Hebrew words in a left-to-right line turned around.
    /// A page that draws its right-to-left text in reading order has them in that order already.
    /// </summary>
    private static List<TextWord> InReadingOrder(List<TextWord> words, bool rightToLeft)
    {
        if (words[0].DrawnForward || (!rightToLeft && !words.Any(w => ComplexScripts.Direction(w.Text) < 0)))
            return words;
        var ordered = rightToLeft ? Enumerable.Reverse(words).ToList() : [.. words];
        var other = rightToLeft ? 1 : -1;
        for (var i = 0; i < ordered.Count; i++)
        {
            if (ComplexScripts.Direction(ordered[i].Text) != other)
                continue;
            // A run of the other direction: its words are turned around, also over neutral words between them.
            var end = i;
            for (var j = i + 1; j < ordered.Count; j++)
            {
                var direction = ComplexScripts.Direction(ordered[j].Text);
                if (direction == -other || (direction == other && rightToLeft && EndsRun(ordered[end].Text, ordered[j].Text)))
                    break;
                if (direction == other)
                    end = j;
            }
            ordered.Reverse(i, end - i + 1);
            MoveEdgeNeutrals(ordered, i, end);
            i = end;
        }
        return ordered;
    }

    /// <summary>Whether the words have a number, and those with a digit or without right-to-left letters read otherwise in a right-to-left line than in a left-to-right one.</summary>
    private static bool MovesNumbers(List<TextWord> words) => words.Any(w => w.Text.Any(char.IsDigit))
        && ReadsOtherwise(words, t => ComplexScripts.Direction(t) >= 0 || t.Any(char.IsDigit));

    private static bool ReadsOtherwise(List<TextWord> words, Func<string, bool> counts)
    {
        return !Read(rightToLeft: true).SequenceEqual(Read(rightToLeft: false));

        IEnumerable<string> Read(bool rightToLeft) => InReadingOrder(words, rightToLeft).Select(w => w.Text).Where(counts);
    }

    /// <summary>
    /// Whether two neighbouring left-to-right words of a right-to-left line belong to separate runs, <paramref name="right"/>
    /// being drawn on the right of <paramref name="left"/>. Numbers alone don't make a run (bidi rule N1: 10, 20 are read
    /// from the right like the text around them), and a bracket that is drawn mirrored belongs to that text, not to the run.
    /// </summary>
    private static bool EndsRun(string right, string left) =>
        (!right.Any(char.IsLetter) && !left.Any(char.IsLetter))
        || (Mirrored.IndexOf(right[0]) is var closing && closing >= 0 && closing % 2 == 1)
        || (Mirrored.IndexOf(left[^1]) is var opening && opening >= 0 && opening % 2 == 0);

    /// <summary>
    /// Punctuation at the edges of a run of the other direction usually belongs to the text around it (the bidi algorithm's
    /// rule for neutrals), so it is drawn on the run's far side: "(1)" in Arabic text is drawn ")1(", "2024." as ".2024".
    /// What is drawn at one edge of the words <paramref name="first"/> to <paramref name="last"/> goes back to the other,
    /// nearest to the run first.
    /// </summary>
    private static void MoveEdgeNeutrals(List<TextWord> words, int first, int last)
    {
        var head = words[first].Text;
        var lead = 0;
        while (lead < head.Length && IsEdgeNeutral(head, lead, lead + 1))
            lead++;
        var tail = words[last].Text;
        var trail = 0;
        while (trail < tail.Length && IsEdgeNeutral(tail, tail.Length - 1 - trail, tail.Length - 2 - trail))
            trail++;
        // In a right-to-left line, trailing groups keep their Latin run's direction when Latin letters
        // precede them and are inside them (bidi rule N0), as in Deputy Director Finance (DDF).
        for (var end = last; TrailingLatinBracketGroup(words, first, end) is >= 0 and var group; end = group - 1)
        {
            for (var w = group; w <= end; w++)
                words[w] = words[w] with { Kept = words[w].Text.Length };
            trail = 0;
        }
        if (lead == 0 && trail == 0)
            return;
        var after = new string([.. head[..lead].Reverse()]);
        var before = new string([.. tail[^trail..].Reverse()]);
        if (first == last)
        {
            words[first] = words[first] with { Text = before + head[lead..^trail] + after };
            return;
        }
        words[first] = words[first] with { Text = before + head[lead..] };
        words[last] = words[last] with { Text = tail[..^trail] + after };
    }

    /// <summary>The first word of a paired group at the drawn right edge of a Latin run, or -1.</summary>
    private static int TrailingLatinBracketGroup(List<TextWord> words, int first, int last)
    {
        var closing = words[last].Text is { Length: > 0 } tail ? Mirrored.IndexOf(tail[^1]) : -1;
        if (closing < 0 || closing % 2 == 0)
            return -1;

        var preceding = words.FindIndex(first, last - first, word => IsLatin(word.Text));
        if (preceding < 0)
            return -1;

        for (var group = last; group > preceding; group--)
        {
            var opening = words[group].Text.AsSpan().IndexOfAny(Mirrored);
            if (opening < 0 || words[group].Text[opening] != Mirrored[closing - 1])
                continue;
            var text = string.Concat(words.Skip(group).Take(last - group + 1).Select(w => w.Text));
            var inside = text[(opening + 1)..^1];
            if (IsLatin(inside) && BracketsPair(inside))
                return group;
        }
        return -1;

        static bool IsLatin(string text) => ComplexScripts.Direction(text) > 0 && text.Any(char.IsLetter);
    }

    /// <summary>
    /// Whether the character at <paramref name="index"/> is punctuation that takes the direction of the text around it.
    /// A sign that belongs to a number (50%, $5, 20°) stays with the digit <paramref name="inner"/> next to it.
    /// </summary>
    private static bool IsEdgeNeutral(string text, int index, int inner)
    {
        var ch = text[index];
        if (char.IsLetterOrDigit(ch) || char.IsSurrogate(ch) || IsMark(ch.ToString()))
            return false;
        return !(NumberSigns.Contains(ch) && inner >= 0 && inner < text.Length && char.IsDigit(text[inner]));
    }

    /// <summary>What the bidi algorithm counts as part of a number next to its digits (class ET).</summary>
    private const string NumberSigns = "#$%°±¢£¤¥€₪٪‰‱";

    /// <summary>The parts of a tabbed right-to-left row from the right, each in reading order, and where each part starts.</summary>
    private static (List<TextWord> Words, List<int> Tabs) PartsFromTheRight(TextLine line)
    {
        var words = new List<TextWord>();
        var tabs = new List<int>();
        for (var part = line.Tabs.Count; part >= 0; part--)
        {
            var start = part == 0 ? 0 : line.Tabs[part - 1];
            var end = part == line.Tabs.Count ? line.Words.Count : line.Tabs[part];
            if (words.Count > 0)
                tabs.Add(words.Count);
            words.AddRange(InReadingOrder(line.Words.GetRange(start, end - start), rightToLeft: true));
        }
        return (words, tabs);
    }

    /// <summary>
    /// Right to left a bracket is drawn mirrored, and a PDF's ToUnicode entry may name the glyph it draws instead of the
    /// character it stands for: the paragraph then reads ")text(". Brackets that only pair up the other way round are
    /// turned around; other unpaired ones ("1)") stay. Pairs already read with a Latin run are left out of this check.
    /// </summary>
    private static void TurnMirroredBrackets(List<(string Text, HCharFormat Format, string? Link)> pieces,
        Dictionary<int, int> kept, int first, int end)
    {
        var text = string.Concat(pieces.Take(first..end).Select((p, i) => p.Text[kept.GetValueOrDefault(first + i)..]));
        if (!text.Any(c => Mirrored.Contains(c)) || BracketsPair(text) || !BracketsPair(Turned(text)))
            return;
        for (var i = first; i < end; i++)
        {
            var from = kept.GetValueOrDefault(i);
            pieces[i] = pieces[i] with { Text = pieces[i].Text[..from] + Turned(pieces[i].Text[from..]) };
        }

        static string Turned(string value) => string.Create(value.Length, value, (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
            {
                var at = Mirrored.IndexOf(source[i]);
                span[i] = at < 0 ? source[i] : Mirrored[at ^ 1];
            }
        });
    }

    /// <summary>Opening and closing brackets, two by two.</summary>
    private const string Mirrored = "()[]{}«»‹›";

    private static bool BracketsPair(string text)
    {
        var open = new Stack<char>();
        foreach (var ch in text)
        {
            var at = Mirrored.IndexOf(ch);
            if (at < 0)
                continue;
            if (at % 2 == 0)
                open.Push(ch);
            else if (open.Count == 0 || Mirrored.IndexOf(open.Pop()) != at - 1)
                return false;
        }
        return open.Count == 0;
    }

    private static IEnumerable<(string Text, HCharFormat Format, string? Link)> Merge(List<(string Text, HCharFormat Format, string? Link)> pieces)
    {
        var sb = new StringBuilder();
        HCharFormat format = default;
        string? link = null;
        var open = false;
        foreach (var piece in pieces)
        {
            if (open && (piece.Format != format || piece.Link != link || piece.Text is "\t" or "\n" || sb.ToString() is "\t" or "\n"))
            {
                yield return (sb.ToString(), format, link);
                sb.Clear();
            }
            sb.Append(piece.Text);
            (format, link, open) = (piece.Format, piece.Link, true);
        }
        if (open)
            yield return (sb.ToString() is "\t" or "\n" ? sb.ToString() : sb.ToString().TrimEnd(), format, link);
    }

    /// <summary>Chinese and Japanese text has no spaces between words (Korean does).</summary>
    internal static bool IsCjk(char ch) => ch is >= '぀' and <= 'ヿ' or >= '㐀' and <= '鿿' or >= '豈' and <= '﫿' or >= '＀' and <= '｠' or >= '　' and <= '〿';

    // ───────────────────────── Helpers ─────────────────────────

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        return sorted.Count == 0 ? 0 : sorted[sorted.Count / 2];
    }

    private static string? NullIfBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>Plain text of a document read by <see cref="ReadText"/>: paragraphs separated by an empty line.</summary>
    public static string PlainText(HDocument document)
    {
        var sb = new StringBuilder();
        foreach (var paragraph in document.Sections.SelectMany(s => s.Blocks).OfType<HParagraph>())
        {
            var text = ParagraphPlainText(paragraph);
            if (text.Length == 0)
                continue;
            if (sb.Length > 0)
                sb.Append("\r\n\r\n");
            sb.Append(text);
        }
        return sb.Length == 0 ? "" : sb.Append("\r\n").ToString();
    }

    private static ExtractedPdfText PlainTextWithPages(HDocument document, Dictionary<HParagraph, int> paragraphPages, int pageCount)
    {
        var pageStarts = new int[pageCount];
        Array.Fill(pageStarts, -1);
        var sb = new StringBuilder();
        var paragraphIndex = 0;
        foreach (var paragraph in document.Sections.SelectMany(s => s.Blocks).OfType<HParagraph>())
        {
            var text = ParagraphPlainText(paragraph);
            if (text.Length == 0)
                continue;
            if (paragraphPages.TryGetValue(paragraph, out var page) && page >= 0 && page < pageCount && pageStarts[page] < 0)
                pageStarts[page] = paragraphIndex;
            if (sb.Length > 0)
                sb.Append("\r\n\r\n");
            sb.Append(text);
            paragraphIndex += PlainTextParagraphCount(text);
        }
        var result = sb.Length == 0 ? "" : sb.Append("\r\n").ToString();
        return new ExtractedPdfText(result, pageStarts, paragraphIndex);
    }

    private static string ParagraphPlainText(HParagraph paragraph) =>
        string.Concat(paragraph.Inlines.SelectMany(i => i is HLink link ? link.Content : [i]).Select(i => i switch
        {
            HText t => t.Text,
            HTab => "\t",
            HLineBreak => "\r\n",
            _ => "",
        })).Trim();

    /// <summary>Counts paragraphs as <see cref="Ebooks.PlainText.ToDocument"/> splits them, in case a PDF glyph carries blank lines.</summary>
    private static int PlainTextParagraphCount(string text)
    {
        var count = 0;
        var inParagraph = false;
        foreach (var line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (line.Trim().Length == 0)
            {
                inParagraph = false;
            }
            else if (!inParagraph)
            {
                count++;
                inParagraph = true;
            }
        }
        return count;
    }
}
