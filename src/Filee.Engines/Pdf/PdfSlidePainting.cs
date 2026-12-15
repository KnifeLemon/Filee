// How the pages of a PDF are painted, in order, for PdfSlidesConverter's editable slides (#1150). The pictures of an
// editable slide lie over a background holding everything else the page paints, so a picture taken out of the page
// only looks right when nothing is painted over it and when it is drawn whole and opaque. A picture stays in the
// background (Picture.Stays), and the page's other pictures still become pictures of their own, when
// - something is painted after it over it: a box, a chart or a logo drawn over a full-page photo, an image mask or a
//   shading, also from a form, and annotations, which PDFium paints over the page;
// - it is cropped: drawn under a clipping path that isn't a rectangle holding all of it (a round avatar, a photo cut
//   to a frame, text used as a clip);
// - it lets what is under it show through: a soft mask or a colour-key mask of its own, or drawn with transparency (a
//   constant alpha below 1, a soft mask or a blend mode in the graphics state);
// - a picture painted after it over it stays in the background (Settle): lying over the background, it would cover it.
// A page with more pictures than a slide takes keeps them all in the background.
// Text painted before an opaque, whole picture and under it is hidden in the PDF (the text layer some OCR tools put
// behind the scan): each picture records how many text-showing operators ran before it, which PdfPig numbers its
// letters by (Letter.TextSequence), so PdfDocumentReader.ReadSlides leaves those letters out.
//
// What the PDF hides stays hidden: letters under an opaque picture or rectangle painted later (a correction, a black
// bar), outside the box they are clipped to, or on a layer that is off are no text of the slide (Page.Hides).
// Text that a text box can't show stays in the background (Page.Staying): the eraser leaves those text-showing
// operators where they are, and the rest of the page's text still becomes text boxes. That is text as a clip (a
// picture or gradient seen through letters), text filled with a pattern, faint text (a watermark, which would cover
// the page as a text box), and a font whose codes say nothing about characters. A form is erased once for every page
// that draws it, so its text that stays where one page draws it stays wherever it is drawn. A picture on a layer that
// is off stays in the background, where it stays hidden.
//
// Each text-showing operator and picture also knows the content stream it is in (Part: the page's own, or a form's)
// and its place there, by which PdfSlideEraser leaves it or takes it out.
//
// Only the bounding boxes of paths are followed (a curve's control points included), so a shape near a picture but
// not on it may count as over it: the page then keeps its pictures, which looks like the PDF. A page whose drawing
// can't be followed (forms too deep) is not sure: it becomes a picture slide.

using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using UglyToad.PdfPig.Fonts;

namespace Filee.Engines.Pdf;

internal static class PdfSlidePainting
{
    /// <summary>Forms drawing forms deeper than this are not followed.</summary>
    private const int MaxDepth = 12;

    /// <summary>Forms followed per page at most, against forms drawing each other many times over.</summary>
    private const int MaxForms = 20_000;

    /// <summary>Points two boxes must share across and up to overlap: a line drawn along a picture's edge touches it.</summary>
    private const double Touch = 0.5;

    /// <summary>Rectangles and pictures remembered as hiding text, per page at most; text under further ones is shown.</summary>
    private const int MaxCovers = 5_000;

    /// <summary>Text painted fainter than this would look wrong as a text box, which is opaque.</summary>
    private const double Faint = 0.5;

    /// <summary>Annotation flags (PDF 32000-1, 12.5.3): not shown.</summary>
    private const int Hidden = 2, NoView = 32;

    /// <summary>
    /// A content stream: a page's own (<see cref="Form"/> false, <see cref="Number"/> the page's index) or a form's
    /// (its object number and generation, the same in every copy of the file PDFsharp opens).
    /// </summary>
    internal readonly record struct Part(bool Form, int Number, int Generation)
    {
        /// <summary>A form that isn't an object of its own, which can't be told apart: everything in it stays.</summary>
        public static readonly Part Unknown = new(true, -1, -1);

        public static Part Page(int index) => new(false, index, 0);

        public static Part Of(PdfDictionary form) => form.Reference is { } reference ? new(true, reference.ObjectNumber, reference.GenerationNumber) : Unknown;
    }

    /// <summary>
    /// A picture as the page paints it (image masks included, in the order PdfPig lists the page's images):
    /// <paramref name="TextShown"/> text-showing operators ran before it, <paramref name="Covers"/> says it hides what
    /// is under it (whole, opaque, not an image mask), and <paramref name="Stays"/> that it must stay in the background
    /// (image masks always do).
    /// </summary>
    internal sealed record Picture(int TextShown, bool Covers, bool Stays)
    {
        /// <summary>The part of the page it is seen in, as the page is shown.</summary>
        public Box Box { get; init; } = Box.None;

        /// <summary>The content stream it is in, and how many pictures that stream painted before it.</summary>
        public Part Part { get; init; }
        public int Local { get; init; }
    }

    /// <summary>
    /// How a page is painted: its pictures in order, and how many text-showing operators it runs. Not
    /// <paramref name="Sure"/>: the drawing couldn't be followed to the end.
    /// </summary>
    internal sealed record Page(bool Sure, int TextShows, IReadOnlyList<Picture> Pictures)
    {
        /// <summary>The text-showing operators (counted from 1) whose text a text box can't show: it stays in the background.</summary>
        public IReadOnlySet<int> Staying { get; init; } = new HashSet<int>();

        /// <summary>The page's size as shown, in points; <see cref="Hides"/> counts from its bottom-left corner.</summary>
        public double Width { get; init; }
        public double Height { get; init; }

        internal IReadOnlyList<TextShow> Texts { get; init; } = [];
        internal IReadOnlyList<(int TextShown, Box Box)> Covers { get; init; } = [];

        /// <summary>The text-showing operators (counted from 1) with characters that someone looking at the page can see.</summary>
        public IEnumerable<int> SeenTexts => Enumerable.Range(1, Texts.Count).Where(n => Texts[n - 1].Seen);

        /// <summary>A letter of text-showing operator <paramref name="text"/> with its centre here can't be seen.</summary>
        public bool Hides(int text, double x, double y)
        {
            if (text >= 1 && text <= Texts.Count && (Texts[text - 1].Off || !Texts[text - 1].Clip.Grow(Touch).Has(x, y)))
                return true;
            foreach (var (shown, box) in Covers)
            {
                if (shown >= text && box.Has(x, y))
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// A text-showing operator: the box it is clipped to, whether it is on a layer that is off, whether it shows
    /// characters, whether it shows them as a text box can't (<paramref name="Stays"/>), and the content stream it is in
    /// with how many text-showing operators that stream ran before it.
    /// </summary>
    internal readonly record struct TextShow(Box Clip, bool Off, bool Seen, bool Stays, Part Part, int Local);

    /// <summary>How <paramref name="pages"/> (zero-based) of <paramref name="pdf"/> are painted. Throws when PDFsharp can't read it.</summary>
    public static IReadOnlyDictionary<int, Page> Read(byte[] pdf, IEnumerable<int> pages, CancellationToken cancellationToken = default)
    {
        using var input = new MemoryStream(pdf, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Import);
        var layers = new Layers(document);
        var fonts = new Dictionary<PdfDictionary, bool>(ReferenceEqualityComparer.Instance);
        var result = new Dictionary<int, Page>();
        foreach (var index in pages.Where(p => p >= 0 && p < document.PageCount).Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = document.Pages[index];
            var (shown, width, height) = AsShown(page);
            var painter = new Painter(shown, layers, fonts);
            if (PdfSlideEraser.Content(page) is { } content)
                painter.Paint(content, PdfSlideEraser.Resources(page), 0, Part.Page(index));
            painter.Annotations(page);
            result[index] = painter.Result() with { Width = width, Height = height };
        }

        // The text of a form that stays where one page draws it stays wherever a page draws it: the eraser erases a form once.
        var forms = result.Values.SelectMany(p => p.Texts).Where(t => t.Stays && t.Part.Form).Select(t => (t.Part, t.Local)).ToHashSet();
        foreach (var (index, page) in result.ToList())
            result[index] = page with { Staying = Staying(page.Texts, forms) };
        return result;
    }

    /// <summary>How a content stream without resources is painted (inline images only), for the tests.</summary>
    internal static Page ReadContent(byte[] content)
    {
        var painter = new Painter(Matrix.Identity, null, []);
        painter.Paint(content, null, 0, Part.Page(0));
        var page = painter.Result();
        return page with { Staying = Staying(page.Texts, []) };
    }

    private static HashSet<int> Staying(IReadOnlyList<TextShow> texts, HashSet<(Part, int)> forms) =>
        Enumerable.Range(1, texts.Count).Where(n => texts[n - 1] is var text && (text.Stays || (text.Part.Form && forms.Contains((text.Part, text.Local))))).ToHashSet();

    /// <summary>
    /// Pictures (in the order they are painted, seen in <paramref name="boxes"/>) that stay in the background make the
    /// pictures painted before them and under them stay too: lying over the background, those would cover them.
    /// </summary>
    internal static void Settle(bool[] stays, IReadOnlyList<Box> boxes)
    {
        for (var i = stays.Length - 1; i > 0; i--)
        {
            if (!stays[i] || boxes[i].IsEmpty)
                continue;
            for (var j = 0; j < i; j++)
                stays[j] |= boxes[j].Overlaps(boxes[i]);
        }
    }

    /// <summary>From the page's user space to the page as it is shown (cropped and turned, where PdfPig places its letters), and its size.</summary>
    private static (Matrix Shown, double Width, double Height) AsShown(PdfPage page)
    {
        var media = Corners(Inherited(page, "/MediaBox")) ?? new Box(0, 0, 612, 792);
        var crop = Corners(Inherited(page, "/CropBox")) is { } box && media.Overlaps(box) ? media.Intersect(box) : media;
        var (width, height) = (crop.Right - crop.Left, crop.Top - crop.Bottom);
        return (((int)(Number(Inherited(page, "/Rotate")) ?? 0) % 360 + 360) % 360) switch
        {
            90 => (new Matrix(0, -1, 1, 0, -crop.Bottom, crop.Right), height, width),
            180 => (new Matrix(-1, 0, 0, -1, crop.Right, crop.Top), width, height),
            270 => (new Matrix(0, 1, -1, 0, crop.Top, -crop.Left), height, width),
            _ => (new Matrix(1, 0, 0, 1, -crop.Left, -crop.Bottom), width, height),
        };

        static Box? Corners(PdfItem? item) => Numbers(item, 4) is { } r ? Box.Of(Matrix.Identity, r[0], r[1], r[2], r[3]) : null;
    }

    /// <summary>An entry of the page, or of the page tree above it.</summary>
    private static PdfItem? Inherited(PdfPage page, string key)
    {
        PdfDictionary? node = page;
        for (var depth = 0; node is not null && depth < 64; depth++)
        {
            if (node.Elements[key] is { } item)
                return item;
            node = PdfCompressor.Resolve(node.Elements["/Parent"]) as PdfDictionary;
        }
        return null;
    }

    /// <summary>Which layers (optional content) aren't shown when the document is opened.</summary>
    private sealed class Layers
    {
        private readonly bool _off; // unless listed as on
        private readonly HashSet<int> _listed = [];

        public Layers(PdfDocument document)
        {
            if (PdfCompressor.Resolve(document.Internals.Catalog.Elements["/OCProperties"]) is not PdfDictionary properties
                || PdfCompressor.Resolve(properties.Elements["/D"]) is not PdfDictionary configuration)
                return;
            _off = PdfCompressor.Resolve(configuration.Elements["/BaseState"]) is PdfName { Value: "/OFF" };
            if (PdfCompressor.Resolve(configuration.Elements[_off ? "/ON" : "/OFF"]) is PdfArray listed)
                _listed.UnionWith(listed.Elements.OfType<PdfReference>().Select(r => r.ObjectNumber));
        }

        /// <summary>Content marked with <paramref name="item"/> (a layer, or a rule over several) isn't shown.</summary>
        public bool Hides(PdfItem? item)
        {
            if (PdfCompressor.Resolve(item) is not PdfDictionary content)
                return false;
            if (PdfCompressor.Resolve(content.Elements["/Type"]) is not PdfName { Value: "/OCMD" })
                return IsOff(item);
            List<PdfItem> groups = PdfCompressor.Resolve(content.Elements["/OCGs"]) switch
            {
                PdfArray many => [.. many.Elements],
                PdfDictionary => [content.Elements["/OCGs"]!],
                _ => [],
            };
            if (groups.Count == 0)
                return false;
            return (PdfCompressor.Resolve(content.Elements["/P"]) as PdfName)?.Value switch
            {
                "/AllOn" => groups.Any(IsOff),
                "/AnyOff" => !groups.Any(IsOff),
                "/AllOff" => !groups.All(IsOff),
                _ => groups.All(IsOff),
            };
        }

        private bool IsOff(PdfItem? group) => group is PdfReference reference && _listed.Contains(reference.ObjectNumber) != _off;
    }

    /// <summary>
    /// The font's codes say nothing about characters: no Unicode map, and codes that are only glyph numbers, or glyph
    /// names of its own. PdfPig then takes the code for the character, which reads as other letters.
    /// </summary>
    private static bool HasNoCharacters(PdfDictionary font)
    {
        if (PdfCompressor.Resolve(font.Elements["/ToUnicode"]) is not null)
            return false;
        var subtype = (PdfCompressor.Resolve(font.Elements["/Subtype"]) as PdfName)?.Value;
        var encoding = PdfCompressor.Resolve(font.Elements["/Encoding"]);
        if (subtype == "/Type0")
        {
            return PdfCompressor.Resolve(font.Elements["/DescendantFonts"]) is PdfArray { Elements.Count: > 0 } descendants
                && PdfCompressor.Resolve(descendants.Elements[0]) is PdfDictionary descendant
                && PdfCompressor.Resolve(descendant.Elements["/CIDSystemInfo"]) is PdfDictionary system
                && system.Elements.GetString("/Ordering") == "Identity";
        }
        if (encoding is null)
        {
            // A subset of a TrueType font without an encoding numbers its glyphs as it likes.
            return subtype == "/TrueType" && PdfCompressor.Resolve(font.Elements["/BaseFont"]) is PdfName { Value: ['/', _, _, _, _, _, _, '+', ..] }
                && PdfCompressor.Resolve(font.Elements["/FontDescriptor"]) is PdfDictionary descriptor && ((int)(Number(descriptor.Elements["/Flags"]) ?? 0) & 4) != 0;
        }
        if (encoding is not PdfDictionary own || PdfCompressor.Resolve(own.Elements["/Differences"]) is not PdfArray differences)
            return false;
        var first = (int)(Number(font.Elements["/FirstChar"]) ?? 0);
        var widths = PdfCompressor.Resolve(font.Elements["/Widths"]) as PdfArray;
        var code = 0;
        foreach (var item in differences.Elements.Select(PdfCompressor.Resolve))
        {
            if (Number(item) is { } start)
            {
                code = (int)start;
                continue;
            }
            // Only glyphs the font has: a subset's other widths are 0.
            var has = widths is null || (code >= first && code - first < widths.Elements.Count && Number(widths.Elements[code - first]) is > 0);
            if (has && item is PdfName { Value: { Length: > 1 } name } && name != "/.notdef" && !IsKnownGlyph(name[1..]))
                return true;
            code++;
        }
        return false;
    }

    private static bool IsKnownGlyph(string name)
    {
        try
        {
            return !string.IsNullOrEmpty(GlyphList.AdobeGlyphList.NameToUnicode(name)) || !string.IsNullOrEmpty(GlyphList.ZapfDingbats.NameToUnicode(name));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false; // "uni" without a number after it
        }
    }

    /// <summary>A transformation: x' = a·x + c·y + e, y' = b·x + d·y + f.</summary>
    internal readonly record struct Matrix(double A, double B, double C, double D, double E, double F)
    {
        public static readonly Matrix Identity = new(1, 0, 0, 1, 0, 0);

        /// <summary>This transformation applied first, then <paramref name="outer"/> (PDF's "this × outer").</summary>
        public Matrix Then(Matrix outer) => new(A * outer.A + B * outer.C, A * outer.B + B * outer.D, C * outer.A + D * outer.C,
            C * outer.B + D * outer.D, E * outer.A + F * outer.C + outer.E, E * outer.B + F * outer.D + outer.F);

        public (double X, double Y) Apply(double x, double y) => (A * x + C * y + E, B * x + D * y + F);

        /// <summary>Keeps rectangles level (turned by a quarter at most, or mirrored).</summary>
        public bool Straight => (Math.Abs(B) < 1e-9 && Math.Abs(C) < 1e-9) || (Math.Abs(A) < 1e-9 && Math.Abs(D) < 1e-9);

        public double Scale => Math.Sqrt(Math.Abs(A * D - B * C));
    }

    /// <summary>A level box in the page's default user space.</summary>
    internal readonly record struct Box(double Left, double Bottom, double Right, double Top)
    {
        public static readonly Box All = new(double.NegativeInfinity, double.NegativeInfinity, double.PositiveInfinity, double.PositiveInfinity);
        public static readonly Box None = new(double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);

        public bool IsEmpty => Right < Left || Top < Bottom;

        public Box Add((double X, double Y) point) =>
            new(Math.Min(Left, point.X), Math.Min(Bottom, point.Y), Math.Max(Right, point.X), Math.Max(Top, point.Y));

        public Box Intersect(Box other) =>
            new(Math.Max(Left, other.Left), Math.Max(Bottom, other.Bottom), Math.Min(Right, other.Right), Math.Min(Top, other.Top));

        public Box Grow(double by) => IsEmpty ? this : new(Left - by, Bottom - by, Right + by, Top + by);

        public bool Overlaps(Box other) => Intersect(other) is var shared && shared.Right - shared.Left > Touch && shared.Top - shared.Bottom > Touch;

        public bool Has(double x, double y) => x >= Left && x <= Right && y >= Bottom && y <= Top;

        public bool Contains(Box other, double slack) =>
            other.Left >= Left - slack && other.Bottom >= Bottom - slack && other.Right <= Right + slack && other.Top <= Top + slack;

        /// <summary>The level box around the rectangle (<paramref name="x0"/>, <paramref name="y0"/>)–(<paramref name="x1"/>, <paramref name="y1"/>) transformed by <paramref name="m"/>.</summary>
        public static Box Of(Matrix m, double x0, double y0, double x1, double y1) =>
            None.Add(m.Apply(x0, y0)).Add(m.Apply(x1, y0)).Add(m.Apply(x1, y1)).Add(m.Apply(x0, y1));
    }

    /// <summary>The part of the graphics state that decides how a picture looks: where it is, what clips it, what shows through.</summary>
    private sealed class State
    {
        public Matrix Ctm = Matrix.Identity;
        public Box Clip = Box.All;

        /// <summary>The clip is exactly <see cref="Clip"/>, not something smaller inside it (a curve, a turned box, text).</summary>
        public bool ClipExact = true;

        public double LineWidth = 1;
        public int TextMode;
        public double Alpha = 1;
        public bool SoftMask;
        public bool Blend;

        /// <summary>The fill colour is a pattern.</summary>
        public bool Pattern;

        /// <summary>The font's codes can't be turned into characters (<see cref="HasNoCharacters"/>).</summary>
        public bool NoCharacters;

        /// <summary>How the forms this is drawn in are drawn themselves, which nothing set inside them undoes.</summary>
        public double FormAlpha = 1;
        public bool FormMasked;
        public bool FormBlend;

        public bool Masked => SoftMask || FormMasked;
        public bool SeeThrough => Alpha * FormAlpha < 0.999 || Masked || Blend || FormBlend;

        public State Copy() => (State)MemberwiseClone();
    }

    /// <summary>A content stream being painted: which one, and how many text-showing operators and pictures it has run.</summary>
    private sealed class Drawing(Part part)
    {
        public Part Part { get; } = part;
        public int Texts;
        public int Pictures;
    }

    private sealed class Painter(Matrix shown, Layers? layers, Dictionary<PdfDictionary, bool> fonts)
    {
        private State _state = new() { Ctm = shown };
        private readonly Stack<State> _saved = new();
        private readonly List<Picture> _pictures = [];
        private readonly List<bool> _stays = [];
        private readonly List<int> _moving = []; // pictures that don't stay (yet), which something painted later may cover
        private int _shown; // pictures (not image masks) that are seen
        private readonly List<List<(double X, double Y)>> _path = [];
        private readonly List<TextShow> _texts = [];
        private readonly List<(int TextShown, Box Box)> _covers = [];
        private readonly Stack<bool> _marked = new();
        private int _off; // layers that are off around what is drawn now
        private bool _curves;
        private bool _clipPending;
        private bool _textClip;
        private int _forms;
        private bool _allStay;
        private bool _sure = true;

        public Page Result()
        {
            var stays = _stays.Select(s => s || _allStay || !_sure).ToArray();
            Settle(stays, _pictures.Select(p => p.Box).ToList());
            var pictures = _pictures.Select((picture, i) => picture with { Stays = stays[i] }).ToList();
            return new(_sure, _texts.Count, pictures) { Texts = _texts, Covers = _covers };
        }

        public void Paint(byte[] content, PdfDictionary? resources, int depth, Part part)
        {
            var (floor, marks) = (_saved.Count, _marked.Count);
            var drawing = new Drawing(part);
            PdfContentTokens.Walk(content, op => Run(op, resources, depth, floor, marks, drawing));
            while (_saved.Count > floor)
                _state = _saved.Pop();
            while (_marked.Count > marks)
                EndMarked();
        }

        private void Marked(bool off)
        {
            _marked.Push(off);
            _off += off ? 1 : 0;
        }

        private void EndMarked() => _off -= _marked.Pop() ? 1 : 0;

        /// <summary>Annotations PDFium paints over the page: their rectangles (links and pop-ups aren't drawn, hidden ones neither).</summary>
        public void Annotations(PdfPage page)
        {
            if (PdfCompressor.Resolve(page.Elements["/Annots"]) is not PdfArray annotations)
                return;
            _state = new State { Ctm = shown };
            foreach (var annotation in annotations.Elements.Select(PdfCompressor.Resolve).OfType<PdfDictionary>())
            {
                var subtype = PdfCompressor.Resolve(annotation.Elements["/Subtype"]) is PdfName name ? name.Value : null;
                var flags = (int)(Number(annotation.Elements["/F"]) ?? 0);
                if (subtype is "/Link" or "/Popup" || (flags & (Hidden | NoView)) != 0)
                    continue;
                if (Numbers(annotation.Elements["/Rect"], 4) is { } rect)
                    Painted(Box.Of(shown, rect[0], rect[1], rect[2], rect[3]));
            }
        }

        private void Run(PdfContentTokens.Operator op, PdfDictionary? resources, int depth, int floor, int marks, Drawing drawing)
        {
            switch (op.Name)
            {
                case "q":
                    _saved.Push(_state.Copy());
                    break;
                case "Q":
                    if (_saved.Count > floor)
                        _state = _saved.Pop();
                    break;
                case "cm" when op.Numbers(6) is { } m:
                    _state.Ctm = new Matrix(m[0], m[1], m[2], m[3], m[4], m[5]).Then(_state.Ctm);
                    break;
                case "w" when op.Numbers(1) is { } w:
                    _state.LineWidth = w[0];
                    break;
                case "gs" when op.LastName is { } name:
                    GraphicsState(Resource(resources, "/ExtGState", name));
                    break;

                // Layers: what is marked with one that is off isn't shown.
                case "BDC":
                    Marked(op.Operands is [{ Name: "/OC" }, ..] && op.LastName is { } layer && layers?.Hides(Entry(resources, "/Properties", layer)) == true);
                    break;
                case "BMC":
                    Marked(false);
                    break;
                case "EMC":
                    if (_marked.Count > marks)
                        EndMarked();
                    break;

                // The fill colour: only whether it is a pattern.
                case "g" or "rg" or "k":
                    _state.Pattern = false;
                    break;
                case "cs":
                    _state.Pattern = op.LastName == "/Pattern";
                    break;
                case "scn" or "sc" when op.LastName is not null:
                    _state.Pattern = true;
                    break;

                // Paths: their points as drawn, then painted, clipped or dropped.
                case "m" when op.Numbers(2) is { } p:
                    _path.Add([_state.Ctm.Apply(p[0], p[1])]);
                    break;
                case "l" when op.Numbers(2) is { } p:
                    LineTo(p[0], p[1]);
                    break;
                case "c" when op.Numbers(6) is { } p:
                    _curves = true;
                    LineTo(p[0], p[1]);
                    LineTo(p[2], p[3]);
                    LineTo(p[4], p[5]);
                    break;
                case "v" or "y" when op.Numbers(4) is { } p:
                    _curves = true;
                    LineTo(p[0], p[1]);
                    LineTo(p[2], p[3]);
                    break;
                case "re" when op.Numbers(4) is { } r:
                    _path.Add([_state.Ctm.Apply(r[0], r[1])]);
                    LineTo(r[0] + r[2], r[1]);
                    LineTo(r[0] + r[2], r[1] + r[3]);
                    LineTo(r[0], r[1] + r[3]);
                    break;
                case "W" or "W*":
                    _clipPending = true;
                    break;
                case "n":
                    EndPath(fill: false, stroke: false);
                    break;
                case "f" or "F" or "f*":
                    EndPath(fill: true, stroke: false);
                    break;
                case "S" or "s":
                    EndPath(fill: false, stroke: true);
                    break;
                case "B" or "B*" or "b" or "b*":
                    EndPath(fill: true, stroke: true);
                    break;
                case "sh":
                    Painted(Box.All);
                    break;

                // Text: counted as PdfPig counts it; text that clips makes the clip uncertain.
                case "BT":
                    _textClip = false;
                    break;
                case "ET":
                    if (_textClip)
                        _state.ClipExact = false;
                    _textClip = false;
                    break;
                case "Tr" when op.Numbers(1) is { } mode:
                    _state.TextMode = (int)mode[0];
                    break;
                case "Tj" or "TJ" or "'" or "\"":
                    Text(op.Operands.Any(o => o is { Number: null, Name: null } && o.End - o.Start > 2), drawing);
                    break;
                case "Tf" when op.Operands is [.., { Name: { } font }, _]:
                    _state.NoCharacters = Resource(resources, "/Font", font) is { } dictionary && NoCharacters(dictionary);
                    break;

                // Pictures, image masks and forms.
                case "BI":
                    Image(op.InlineMask, seeThrough: false, drawing);
                    break;
                case "Do" when op.LastName is { } name && PdfSlideEraser.XObject(resources, name) is { } xObject:
                    var subtype = PdfCompressor.Resolve(xObject.Elements["/Subtype"]) is PdfName n ? n.Value : null;
                    Marked(layers?.Hides(xObject.Elements["/OC"]) == true);
                    if (subtype == "/Image")
                        Image(PdfSlideEraser.IsMask(xObject), SeeThrough(xObject), drawing);
                    else if (subtype == "/Form")
                        Form(xObject, resources, depth + 1);
                    EndMarked();
                    break;
            }
        }

        /// <summary>A text-showing operator, with characters to show or only empty strings.</summary>
        private void Text(bool characters, Drawing drawing)
        {
            var mode = _state.TextMode;
            var seen = characters && mode != 3 && _off == 0 && !_state.Clip.IsEmpty;
            var stays = drawing.Part == Part.Unknown
                || (seen && (mode >= 4 || (_state.Pattern && mode != 1) || _state.Alpha * _state.FormAlpha < Faint || _state.Masked || _state.NoCharacters));
            _texts.Add(new TextShow(_state.Clip, _off > 0, seen, stays, drawing.Part, drawing.Texts++));
            if (mode >= 4)
                _textClip = true;
        }

        private bool NoCharacters(PdfDictionary font)
        {
            if (!fonts.TryGetValue(font, out var none))
                fonts[font] = none = HasNoCharacters(font);
            return none;
        }

        /// <summary><paramref name="box"/> is filled with something opaque, as far as it isn't clipped: text under it is hidden.</summary>
        private void Covered(Box box)
        {
            if (_texts.Count == 0 || _off > 0 || _covers.Count >= MaxCovers || !_state.ClipExact || _state.SeeThrough)
                return;
            var seen = box.Intersect(_state.Clip);
            if (!seen.IsEmpty)
                _covers.Add((_texts.Count, seen));
        }

        private void LineTo(double x, double y)
        {
            var point = _state.Ctm.Apply(x, y);
            if (_path.Count == 0)
                _path.Add([point]);
            else
                _path[^1].Add(point);
        }

        private Box PathBox()
        {
            var box = Box.None;
            foreach (var point in _path.SelectMany(s => s))
                box = box.Add(point);
            return box;
        }

        /// <summary>The path is one level rectangle (from "re", or four lines along its sides).</summary>
        private bool PathIsRectangle()
        {
            if (_curves || _path.Count != 1)
                return false;
            var points = new List<(double X, double Y)>();
            foreach (var point in _path[0])
            {
                if (points.Count == 0 || !Same(points[^1], point))
                    points.Add(point);
            }
            if (points.Count == 5 && Same(points[0], points[4]))
                points.RemoveAt(4);
            if (points.Count != 4)
                return false;
            for (var k = 0; k < 4; k++)
            {
                var (a, b) = (points[k], points[(k + 1) % 4]);
                if (Math.Abs(a.X - b.X) > 0.01 && Math.Abs(a.Y - b.Y) > 0.01)
                    return false;
            }
            return true;

            static bool Same((double X, double Y) a, (double X, double Y) b) => Math.Abs(a.X - b.X) <= 0.01 && Math.Abs(a.Y - b.Y) <= 0.01;
        }

        private void EndPath(bool fill, bool stroke)
        {
            var box = PathBox();
            if (fill && !_state.Pattern && PathIsRectangle())
                Covered(box);
            if (fill || stroke)
                Painted(stroke ? box.Grow(_state.LineWidth * _state.Ctm.Scale / 2 + Touch) : box);
            if (_clipPending)
            {
                _state.ClipExact &= PathIsRectangle();
                _state.Clip = _state.Clip.Intersect(box);
            }
            _clipPending = false;
            _path.Clear();
            _curves = false;
        }

        /// <summary>Something other than a picture is painted in <paramref name="box"/>: the pictures under it stay in the background.</summary>
        private void Painted(Box box)
        {
            if (_moving.Count == 0 || _off > 0)
                return;
            var seen = box.Intersect(_state.Clip);
            if (seen.IsEmpty)
                return;
            _moving.RemoveAll(i =>
            {
                if (!_pictures[i].Box.Overlaps(seen))
                    return false;
                _stays[i] = true;
                return true;
            });
        }

        private void Image(bool mask, bool seeThrough, Drawing drawing)
        {
            var box = Box.Of(_state.Ctm, 0, 0, 1, 1);
            var picture = new Picture(_texts.Count, Covers: false, Stays: true) { Part = drawing.Part, Local = drawing.Pictures++ };
            if (_off > 0)
            {
                // Not shown: it stays in the background, which doesn't show it either.
                Add(picture);
                return;
            }
            var seen = box.Intersect(_state.Clip);
            if (mask)
            {
                // A shape painted through a one-bit picture: in the background, as any shape.
                Painted(box);
                Add(picture with { Box = seen });
                return;
            }
            var cropped = !_state.ClipExact || !_state.Clip.Contains(box, 1);
            var through = seeThrough || _state.SeeThrough;
            var stays = cropped || through || drawing.Part == Part.Unknown;
            Add(picture with { Covers = !cropped && !through, Stays = stays, Box = seen });
            if (!through && _state.Ctm.Straight)
                Covered(box); // also the part of a cropped picture that shows
            if (!seen.IsEmpty)
                _shown++;
            // More than a slide takes: they all stay, so nothing painted later needs comparing with them all.
            if (_shown > PdfDocumentReader.MaxSlidePictures)
            {
                _allStay = true;
                _moving.Clear();
            }
        }

        private void Add(Picture picture)
        {
            if (!picture.Stays && !_allStay && !picture.Box.IsEmpty)
                _moving.Add(_pictures.Count);
            _pictures.Add(picture);
            _stays.Add(picture.Stays);
        }

        private void Form(PdfDictionary form, PdfDictionary? inherited, int depth)
        {
            if (depth > MaxDepth || ++_forms > MaxForms)
            {
                _sure = false;
                return;
            }
            if (form.Stream is null)
                return;
            _saved.Push(_state.Copy());
            _state.FormAlpha *= _state.Alpha;
            _state.FormMasked |= _state.SoftMask;
            _state.FormBlend |= _state.Blend;
            (_state.Alpha, _state.SoftMask, _state.Blend) = (1, false, false);
            if (Numbers(form.Elements["/Matrix"], 6) is { } m)
                _state.Ctm = new Matrix(m[0], m[1], m[2], m[3], m[4], m[5]).Then(_state.Ctm);
            if (Numbers(form.Elements["/BBox"], 4) is { } b)
            {
                _state.Clip = _state.Clip.Intersect(Box.Of(_state.Ctm, b[0], b[1], b[2], b[3]));
                _state.ClipExact &= _state.Ctm.Straight;
            }
            var resources = PdfCompressor.Resolve(form.Elements["/Resources"]) as PdfDictionary ?? inherited;
            Paint(form.Stream.UnfilteredValue, resources, depth, Part.Of(form));
            _state = _saved.Pop();
        }

        private void GraphicsState(PdfDictionary? gs)
        {
            if (gs is null)
                return;
            if (Number(gs.Elements["/ca"]) is { } alpha)
                _state.Alpha = alpha;
            if (Number(gs.Elements["/LW"]) is { } width)
                _state.LineWidth = width;
            switch (PdfCompressor.Resolve(gs.Elements["/SMask"]))
            {
                case PdfName { Value: "/None" }:
                    _state.SoftMask = false;
                    break;
                case PdfDictionary:
                    _state.SoftMask = true;
                    break;
            }
            var blend = PdfCompressor.Resolve(gs.Elements["/BM"]) switch
            {
                PdfName name => name.Value,
                PdfArray { Elements.Count: > 0 } modes => PdfCompressor.Resolve(modes.Elements[0]) is PdfName first ? first.Value : null,
                _ => null,
            };
            if (blend is not null)
                _state.Blend = blend is not ("/Normal" or "/Compatible");
        }

        /// <summary>A picture with a soft mask or a colour-key mask of its own, or JPEG 2000 with its transparency in the data.</summary>
        private static bool SeeThrough(PdfDictionary image) =>
            PdfCompressor.Resolve(image.Elements["/SMask"]) is PdfDictionary
            || PdfCompressor.Resolve(image.Elements["/Mask"]) is PdfDictionary or PdfArray
            || Number(image.Elements["/SMaskInData"]) is > 0;
    }

    private static PdfDictionary? Resource(PdfDictionary? resources, string kind, string name) =>
        PdfCompressor.Resolve(Entry(resources, kind, name)) as PdfDictionary;

    private static PdfItem? Entry(PdfDictionary? resources, string kind, string name) =>
        resources is not null && PdfCompressor.Resolve(resources.Elements[kind]) is PdfDictionary entries ? entries.Elements[name] : null;

    private static double? Number(PdfItem? item) => PdfCompressor.Resolve(item) switch
    {
        PdfInteger n => n.Value,
        PdfReal n => n.Value,
        PdfIntegerObject n => n.Value,
        PdfRealObject n => n.Value,
        _ => null,
    };

    private static double[]? Numbers(PdfItem? item, int count)
    {
        var resolved = PdfCompressor.Resolve(item);
        if (resolved is PdfRectangle rect && count == 4)
            return [rect.X1, rect.Y1, rect.X2, rect.Y2];
        if (resolved is not PdfArray array || array.Elements.Count < count)
            return null;
        var numbers = new double[count];
        for (var k = 0; k < count; k++)
        {
            if (Number(array.Elements[k]) is not { } number)
                return null;
            numbers[k] = number;
        }
        return numbers;
    }
}
