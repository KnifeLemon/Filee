// How the pages of a PDF are painted, in order, for PdfSlidesConverter's editable slides (#1150). The pictures of an
// editable slide lie over a background holding everything else the page paints, so a picture taken out of the page
// only looks right when nothing is painted over it and when it is drawn whole and opaque. A page keeps its pictures in
// the background (PdfDocumentReader.SlidePage.PicturesKept) when
// - something is painted after a picture over it: a box, a chart or a logo drawn over a full-page photo, an image mask
//   or a shading, also from a form, and annotations, which PDFium paints over the page;
// - a picture is cropped: drawn under a clipping path that isn't a rectangle holding all of it (a round avatar, a
//   photo cut to a frame, text used as a clip);
// - a picture lets what is under it show through: a soft mask or a colour-key mask of its own, or drawn with
//   transparency (a constant alpha below 1, a soft mask or a blend mode in the graphics state).
// Text painted before an opaque, whole picture and under it is hidden in the PDF (the text layer some OCR tools put
// behind the scan): each picture records how many text-showing operators ran before it, which PdfPig numbers its
// letters by (Letter.TextSequence), so PdfDocumentReader.ReadSlides leaves those letters out.
//
// Only the bounding boxes of paths are followed (a curve's control points included), so a shape near a picture but
// not on it may count as over it: the page then keeps its pictures, which looks like the PDF. A page whose drawing
// can't be followed (forms too deep) is not sure: it keeps its pictures and all its text.

using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Pdf;

internal static class PdfSlidePainting
{
    /// <summary>Forms drawing forms deeper than this are not followed.</summary>
    private const int MaxDepth = 12;

    /// <summary>Forms followed per page at most, against forms drawing each other many times over.</summary>
    private const int MaxForms = 20_000;

    /// <summary>Points two boxes must share across and up to overlap: a line drawn along a picture's edge touches it.</summary>
    private const double Touch = 0.5;

    /// <summary>Annotation flags (PDF 32000-1, 12.5.3): not shown.</summary>
    private const int Hidden = 2, NoView = 32;

    /// <summary>
    /// A picture as the page paints it (image masks included, in the order PdfPig lists the page's images):
    /// <paramref name="TextShown"/> text-showing operators ran before it, and <paramref name="Covers"/> says it hides
    /// what is under it (whole, opaque, not an image mask).
    /// </summary>
    internal sealed record Picture(int TextShown, bool Covers);

    /// <summary>
    /// How a page is painted: whether its pictures must stay in the background, its pictures in order, and how many
    /// text-showing operators it runs. Not <paramref name="Sure"/>: the drawing couldn't be followed to the end.
    /// </summary>
    internal sealed record Page(bool KeepPictures, bool Sure, int TextShows, IReadOnlyList<Picture> Pictures);

    /// <summary>How <paramref name="pages"/> (zero-based) of <paramref name="pdf"/> are painted. Throws when PDFsharp can't read it.</summary>
    public static IReadOnlyDictionary<int, Page> Read(byte[] pdf, IEnumerable<int> pages)
    {
        using var input = new MemoryStream(pdf, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Import);
        var result = new Dictionary<int, Page>();
        foreach (var index in pages.Where(p => p >= 0 && p < document.PageCount).Distinct())
        {
            var page = document.Pages[index];
            var painter = new Painter();
            if (PdfSlideEraser.Content(page) is { } content)
                painter.Paint(content, PdfSlideEraser.Resources(page), 0);
            painter.Annotations(page);
            result[index] = painter.Result();
        }
        return result;
    }

    /// <summary>How a content stream without resources is painted (inline images only), for the tests.</summary>
    internal static Page ReadContent(byte[] content)
    {
        var painter = new Painter();
        painter.Paint(content, null, 0);
        return painter.Result();
    }

    /// <summary>A transformation: x' = a·x + c·y + e, y' = b·x + d·y + f.</summary>
    private readonly record struct Matrix(double A, double B, double C, double D, double E, double F)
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
    private readonly record struct Box(double Left, double Bottom, double Right, double Top)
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

        public bool SeeThrough => Alpha < 0.999 || SoftMask || Blend;

        public State Copy() => (State)MemberwiseClone();
    }

    private sealed class Painter
    {
        private State _state = new();
        private readonly Stack<State> _saved = new();
        private readonly List<Picture> _pictures = [];
        private readonly List<Box> _pictureBoxes = [];
        private readonly List<List<(double X, double Y)>> _path = [];
        private bool _curves;
        private bool _clipPending;
        private bool _textClip;
        private int _textShows;
        private int _forms;
        private bool _keep;
        private bool _sure = true;

        public Page Result() => new(_keep || !_sure, _sure, _textShows, _pictures);

        public void Paint(byte[] content, PdfDictionary? resources, int depth)
        {
            var floor = _saved.Count;
            PdfContentTokens.Walk(content, op => Run(op, resources, depth, floor));
            while (_saved.Count > floor)
                _state = _saved.Pop();
        }

        /// <summary>Annotations PDFium paints over the page: their rectangles (links and pop-ups aren't drawn, hidden ones neither).</summary>
        public void Annotations(PdfPage page)
        {
            if (PdfCompressor.Resolve(page.Elements["/Annots"]) is not PdfArray annotations)
                return;
            _state = new State();
            foreach (var annotation in annotations.Elements.Select(PdfCompressor.Resolve).OfType<PdfDictionary>())
            {
                var subtype = PdfCompressor.Resolve(annotation.Elements["/Subtype"]) is PdfName name ? name.Value : null;
                var flags = (int)(Number(annotation.Elements["/F"]) ?? 0);
                if (subtype is "/Link" or "/Popup" || (flags & (Hidden | NoView)) != 0)
                    continue;
                if (Numbers(annotation.Elements["/Rect"], 4) is { } rect)
                    Painted(Box.Of(Matrix.Identity, rect[0], rect[1], rect[2], rect[3]));
            }
        }

        private void Run(PdfContentTokens.Operator op, PdfDictionary? resources, int depth, int floor)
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
                    EndPath(paint: false, stroke: false);
                    break;
                case "f" or "F" or "f*":
                    EndPath(paint: true, stroke: false);
                    break;
                case "S" or "s" or "B" or "B*" or "b" or "b*":
                    EndPath(paint: true, stroke: true);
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
                    _textShows++;
                    if (_state.TextMode >= 4)
                        _textClip = true;
                    break;

                // Pictures, image masks and forms.
                case "BI":
                    Image(op.InlineMask, seeThrough: false);
                    break;
                case "Do" when op.LastName is { } name && PdfSlideEraser.XObject(resources, name) is { } xObject:
                    var subtype = PdfCompressor.Resolve(xObject.Elements["/Subtype"]) is PdfName n ? n.Value : null;
                    if (subtype == "/Image")
                        Image(PdfSlideEraser.IsMask(xObject), SeeThrough(xObject));
                    else if (subtype == "/Form")
                        Form(xObject, resources, depth + 1);
                    break;
            }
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

        private void EndPath(bool paint, bool stroke)
        {
            var box = PathBox();
            if (paint)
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

        /// <summary>Something other than a picture is painted in <paramref name="box"/>: over a picture, the page keeps its pictures.</summary>
        private void Painted(Box box)
        {
            var seen = box.Intersect(_state.Clip);
            if (!seen.IsEmpty && _pictureBoxes.Any(p => p.Overlaps(seen)))
                _keep = true;
        }

        private void Image(bool mask, bool seeThrough)
        {
            var box = Box.Of(_state.Ctm, 0, 0, 1, 1);
            if (mask)
            {
                // A shape painted through a one-bit picture: in the background, as any shape.
                Painted(box);
                _pictures.Add(new Picture(_textShows, Covers: false));
                return;
            }
            var cropped = !_state.ClipExact || !_state.Clip.Contains(box, 1);
            var through = seeThrough || _state.SeeThrough;
            if (cropped || through)
                _keep = true;
            _pictures.Add(new Picture(_textShows, Covers: !cropped && !through));
            var seen = box.Intersect(_state.Clip);
            if (!seen.IsEmpty)
                _pictureBoxes.Add(seen);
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
            if (Numbers(form.Elements["/Matrix"], 6) is { } m)
                _state.Ctm = new Matrix(m[0], m[1], m[2], m[3], m[4], m[5]).Then(_state.Ctm);
            if (Numbers(form.Elements["/BBox"], 4) is { } b)
            {
                _state.Clip = _state.Clip.Intersect(Box.Of(_state.Ctm, b[0], b[1], b[2], b[3]));
                _state.ClipExact &= _state.Ctm.Straight;
            }
            var resources = PdfCompressor.Resolve(form.Elements["/Resources"]) as PdfDictionary ?? inherited;
            Paint(form.Stream.UnfilteredValue, resources, depth);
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
        resources is not null && PdfCompressor.Resolve(resources.Elements[kind]) is PdfDictionary entries
            ? PdfCompressor.Resolve(entries.Elements[name]) as PdfDictionary
            : null;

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
