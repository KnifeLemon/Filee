// PDF → editable slides for PdfSlidesConverter (PdfOptions.EditableSlides, #1150): the text of each page as text boxes
// at its place and its pictures as pictures of their own, so a slide can be edited like one made in PowerPoint. What is
// left of the page (lines, shapes, fills, gradients) is not read here: PdfSlidesConverter renders the page without its
// text and pictures (PdfSlideEraser) and puts that under them as one picture.
//
// - Words → lines → paragraphs as for PDF → DOCX (PdfDocumentReader.Layout); each paragraph is one text box with the
//   PDF's fonts, sizes, colours, bold / italic, links and line pitch. A paragraph of one line does not wrap (a font
//   that is a little wider than the PDF's must not push a word onto a second line); longer paragraphs wrap in a box a
//   little wider than the PDF's lines, so the text can be edited and still flows. Running headers, page numbers and
//   ruled tables are not taken apart as for documents: on a slide they are text like any other.
// - Text at an angle (a label along a chart's axis, a turned page title) is turned level, read the same way and put
//   back turned: every letter the eraser takes away comes back as text.
// - Invisible text (the OCR layer of a scan) is left out: the scan itself is the page's picture. So is text painted
//   before an opaque picture and under it (PdfSlidePainting), which the PDF hides.
// - Text a text box can't show stays in the background, where the eraser leaves it (PdfSlidePainting.Page.Staying: a
//   watermark, text filled with a pattern, a font without characters). So do the text-showing operators of the page's
//   own content stream with glyphs that have no character, when there are more than a few (a form's are erased
//   wherever it is drawn: there the page stays a picture).
// - Pictures keep their place, size and angle (a picture flipped in the PDF is shown unflipped). Image masks (a shape
//   painted through a one-bit picture) stay in the background, which is where the eraser leaves them. A picture
//   PdfPig can't decode is cut out of the page rendered without its text. A picture stays in the background when
//   PdfSlidePainting says it can't lie over it (something painted over it, cropped or transparent), when text that
//   stays in the background is painted over it, or when a picture that stays is painted over it; all of the page's
//   pictures do when it has too many, or when one can't be cut out.

using System.Text.RegularExpressions;
using Filee.Engines.Hwp.Hwpx;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Exceptions;

namespace Filee.Engines.Pdf;

internal sealed partial class PdfDocumentReader
{
    /// <summary>Pictures a slide takes at most; a page with more keeps them in its background.</summary>
    internal const int MaxSlidePictures = 200;

    /// <summary>How much wider than the PDF's lines a wrapping text box is, so a slightly wider font still fits.</summary>
    private const double WrapSlack = 0.02;

    /// <summary>Slides have no headings: a text box keeps the PDF's size and weight, nothing else.</summary>
    private static readonly Dictionary<double, int> NoHeadings = new();

    /// <summary>
    /// A text box: one paragraph. <paramref name="Left"/>, <paramref name="Top"/>, <paramref name="Width"/> and
    /// <paramref name="Height"/> are in points from the top-left corner of the page as shown, for the box before it is
    /// turned by <paramref name="Rotation"/> degrees clockwise about its centre. <paramref name="MarginLeft"/> and
    /// <paramref name="Indent"/> (points) place the lines in the box like DrawingML's marL and indent;
    /// <paramref name="LinePitch"/> is the distance between baselines.
    /// </summary>
    internal sealed record SlideText(double Left, double Top, double Width, double Height, double Rotation, HAlign Align,
        bool Wrap, double LinePitch, double MarginLeft, double Indent, bool RightToLeft, IReadOnlyList<HInline> Inlines);

    /// <summary>A picture file, placed like <see cref="SlideText"/>; <paramref name="FlipV"/> mirrors it top to bottom before it is turned.</summary>
    internal sealed record SlidePicture(double Left, double Top, double Width, double Height, double Rotation, bool FlipV, string Path);

    /// <summary>
    /// A page as an editable slide, its size in points as shown. What the eraser leaves in its background:
    /// <paramref name="KeptTexts"/>, the text-showing operators (counted from 1, as PdfSlidePainting.Page.Texts), and
    /// <paramref name="KeptPictures"/>, the pictures (counted from 0, as PdfSlidePainting.Page.Pictures).
    /// </summary>
    internal sealed record SlidePage(double Width, double Height, IReadOnlyList<SlideText> Texts, IReadOnlyList<SlidePicture> Pictures,
        IReadOnlySet<int> KeptTexts, IReadOnlySet<int> KeptPictures);

    /// <summary>
    /// Reads <paramref name="pages"/> (zero-based) of <paramref name="path"/> as editable slides, their pictures
    /// written into <paramref name="mediaFolder"/>. A page PdfPig can't read is null: it becomes a picture of the page.
    /// <paramref name="paintings"/> says how each page is painted (<see cref="PdfSlidePainting.Read"/>), and
    /// <paramref name="textless"/> gives the PDF with the text of these pages erased, to cut pictures out of.
    /// </summary>
    public static IReadOnlyList<SlidePage?> ReadSlides(string path, string mediaFolder, IReadOnlyList<int> pages,
        IReadOnlyDictionary<int, PdfSlidePainting.Page> paintings, Func<byte[]> textless, CancellationToken cancellationToken = default)
    {
        var reader = new PdfDocumentReader(path, mediaFolder, textOnly: false) { _renderSource = textless };
        PdfDocument pdf;
        PdfPreflight.Check(path, cancellationToken, forPdfPig: true);
        try
        {
            pdf = PdfDocument.Open(path, new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true });
        }
        catch (PdfDocumentEncryptedException)
        {
            throw PasswordProtected();
        }

        using (pdf)
        {
            reader._pdf = pdf;
            var slides = new List<SlidePage?>(pages.Count);
            foreach (var index in pages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    slides.Add(reader.ReadSlide(pdf.GetPage(index + 1), paintings.GetValueOrDefault(index)));
                }
                catch (PdfDocumentEncryptedException)
                {
                    throw PasswordProtected();
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                {
                    slides.Add(null);
                }
            }
            return slides;
        }
    }

    /// <summary>
    /// The page as a slide, or null when it must stay a picture: the eraser takes away the glyphs it doesn't leave in
    /// the background, so text that can't come back in a text box (no characters for it, or drawn in a way a text box
    /// can't show) would be lost where it can't stay.
    /// </summary>
    private SlidePage? ReadSlide(Page page, PdfSlidePainting.Page? painting)
    {
        var content = new PageContent(page.Number - 1, page.Width, page.Height);
        NoteEmbeddedStyles(page);
        var center = new PdfPoint(page.Width / 2, page.Height / 2);
        var links = Links(page);
        var texts = new List<SlideText>();

        // The painting is followed apart from PdfPig: every text-showing operator it sees must have given PdfPig letters.
        var read = page.Letters.Select(l => l.TextSequence).ToHashSet();
        if (painting is not { Sure: true } || read.Any(n => n > painting.TextShows) || !painting.SeenTexts.All(read.Contains))
            return null;
        var staying = new HashSet<int>(painting.Staying);
        var pageLetters = ContentLetters(page).Where(l => !staying.Contains(l.TextSequence)).ToList();
        var images = page.GetImages().ToList();
        // Its pictures are used only when both see the same ones.
        var known = painting.Pictures.Count == images.Count;
        if (known)
            pageLetters = Uncovered(pageLetters, images, painting);
        if (Math.Abs(painting.Width - page.Width) < 0.5 && Math.Abs(painting.Height - page.Height) < 0.5)
            pageLetters = pageLetters.Where(l => l.BoundingBox.Centroid is var at && !painting.Hides(l.TextSequence, at.X, at.Y)).ToList();
        var visible = pageLetters.Where(l => l.RenderingMode != TextRenderingMode.Neither).ToList();
        // Scripts that need shaping have glyphs without characters of their own (ContentLetters): there a few may be missing.
        // A glyph that is wide but has no height is most likely a space its font's Unicode map leaves out.
        var unreadable = visible.Where(HasNoCharacter).ToList();
        var blank = unreadable.Count(l => l.BoundingBox is { Width: > 0.01, Height: <= 0.01 });
        if (unreadable.Count - blank > (HasComplexText(pageLetters) ? Math.Max(2, visible.Count / 20) : 0) || blank > Math.Max(2, visible.Count / 4))
        {
            // Their text-showing operators stay in the background, when they are the page's own.
            var shows = unreadable.Select(l => l.TextSequence).ToHashSet();
            if (shows.Any(n => n < 1 || n > painting.Texts.Count || painting.Texts[n - 1].Part.Form))
                return null;
            staying.UnionWith(shows);
            pageLetters = pageLetters.Where(l => !shows.Contains(l.TextSequence)).ToList();
        }

        // Letters by the angle they are drawn at: level text as it is, the rest turned level to be read, then turned back.
        foreach (var group in pageLetters.GroupBy(Angle).OrderBy(g => g.Key))
        {
            var angle = group.Key;
            var letters = group.Select(l => l.TextOrientation == TextOrientation.Horizontal ? l : Turned(l, -l.BoundingBox.Rotation, center)).ToList();
            var words = TextWords(letters, angle == 0 ? links : []);
            if (words.Count == 0)
                continue;
            var items = ReadingOrder(Paragraphs(Lines(words)));
            var lineRatio = TypicalLineRatio(items);
            foreach (var item in items)
                texts.Add(TextBox(item, angle, center, page.Height, lineRatio));
        }

        // The pictures that lie over the background: those PdfSlidePainting lets go, without text that stays in the
        // background painted over them, nor a picture that stays painted over them.
        var moving = new bool[painting.Pictures.Count];
        if (known)
        {
            var over = page.Letters.Where(l => staying.Contains(l.TextSequence)).Select(l => (l.TextSequence, Box: Level(l.BoundingBox))).ToList();
            var boxes = images.Select(i => Level(i.BoundingBox)).ToList();
            var stays = painting.Pictures.Select((picture, i) => picture.Stays || images[i].IsImageMask
                || over.Any(o => o.TextSequence > picture.TextShown && o.Box.Overlaps(boxes[i]))).ToArray();
            PdfSlidePainting.Settle(stays, boxes);
            moving = stays.Select(s => !s).ToArray();
        }
        var (pictures, cut) = moving.Any(m => m) ? SlidePictures(images, moving, content) : ([], true);
        if (!cut)
            moving = new bool[painting.Pictures.Count];
        var kept = Enumerable.Range(0, moving.Length).Where(i => !moving[i]).ToHashSet();
        return new SlidePage(page.Width, page.Height, texts, pictures, staying, kept);
    }

    /// <summary>The level box around <paramref name="box"/>, a rectangle that may be turned or mirrored.</summary>
    private static PdfSlidePainting.Box Level(PdfRectangle box) =>
        PdfSlidePainting.Box.None.Add((box.BottomLeft.X, box.BottomLeft.Y)).Add((box.BottomRight.X, box.BottomRight.Y))
            .Add((box.TopLeft.X, box.TopLeft.Y)).Add((box.TopRight.X, box.TopRight.Y));

    /// <summary>Symbol fonts that come with Windows and Office, whose characters are in the private use area.</summary>
    internal static readonly Regex SymbolFont = new("Symbol|Wingdings|Webdings|Marlett", RegexOptions.CultureInvariant);

    /// <summary>
    /// A letter with no character for it: none at all, or one for private use in a font that other computers don't have
    /// (an icon font).
    /// </summary>
    private static bool HasNoCharacter(Letter letter)
    {
        if (letter.Value.Any(c => c is >= '\uE000' and <= '\uF8FF'))
            return !SymbolFont.IsMatch(letter.FontName ?? "");
        return letter.Value.Length == 0 || letter.Value.Any(c => c == '\uFFFD' || (char.IsControl(c) && c is not ('\t' or '\n' or '\r')));
    }

    /// <summary>
    /// <paramref name="letters"/> without those painted before an opaque picture (<paramref name="images"/>, in the
    /// order <paramref name="painting"/> lists them) and under it.
    /// </summary>
    private static List<Letter> Uncovered(List<Letter> letters, List<IPdfImage> images, PdfSlidePainting.Page painting)
    {
        var covers = painting.Pictures.Select((picture, i) => (picture, Box: images[i].BoundingBox)).Where(c => c.picture.Covers).ToList();
        if (covers.Count == 0)
            return letters;
        return letters.Where(letter =>
        {
            var center = letter.BoundingBox.Centroid;
            return !covers.Any(c => letter.TextSequence <= c.picture.TextShown && Inside(center, c.Box));
        }).ToList();
    }

    /// <summary><paramref name="point"/> lies in <paramref name="box"/>, a rectangle that may be turned or mirrored.</summary>
    private static bool Inside(PdfPoint point, PdfRectangle box)
    {
        var (origin, across, up) = (box.BottomLeft, box.BottomRight, box.TopLeft);
        var (ax, ay, ux, uy) = (across.X - origin.X, across.Y - origin.Y, up.X - origin.X, up.Y - origin.Y);
        var determinant = ax * uy - ay * ux;
        if (Math.Abs(determinant) < 1e-9)
            return false;
        var (px, py) = (point.X - origin.X, point.Y - origin.Y);
        var s = (px * uy - py * ux) / determinant;
        var t = (ax * py - ay * px) / determinant;
        return s is >= 0 and <= 1 && t is >= 0 and <= 1;
    }

    /// <summary>The angle a letter is drawn at, counter-clockwise in whole degrees (-179..180); 0 for level text.</summary>
    private static int Angle(Letter letter)
    {
        if (letter.TextOrientation == TextOrientation.Horizontal)
            return 0;
        var angle = (int)Math.Round(letter.BoundingBox.Rotation) % 360;
        return angle switch
        {
            > 180 => angle - 360,
            <= -180 => angle + 360,
            _ => angle,
        };
    }

    /// <summary>
    /// The text box of a paragraph read level after turning its letters by -<paramref name="angle"/> degrees about
    /// <paramref name="center"/>: placed where the level box lies, then turned back.
    /// </summary>
    private static SlideText TextBox(Item item, int angle, PdfPoint center, double pageHeight, double lineRatio)
    {
        var paragraph = TextParagraph(item, null, NoHeadings, lineRatio, leaders: false);
        // A right-to-left paragraph's alignment names its start and end sides (HParaFormat.RightToLeft).
        var align = paragraph.Format.Align ?? HAlign.Left;
        var rightToLeft = paragraph.Format.RightToLeft == true;
        var size = item.Size;
        var lines = item.Lines.Count;
        var pitch = lines >= 2 ? Math.Clamp(Pitch(item), size, size * 3) : size * lineRatio;

        // Lines: the first one's start against the others' (a first-line indent or a hanging bullet), in reading direction.
        double left = item.Left, right = item.Right;
        double margin = 0, indent = 0;
        if (lines >= 2 && align is HAlign.Left or HAlign.Justify)
        {
            if (rightToLeft)
            {
                var first = right - item.Lines[0].Right;
                var body = item.Lines.Skip(1).Min(l => right - l.Right);
                (margin, indent) = (body, first - body);
            }
            else
            {
                var first = item.Lines[0].Left - left;
                var body = item.Lines.Skip(1).Min(l => l.Left) - left;
                (margin, indent) = (body, first - body);
            }
        }

        // A wrapping box a little wider than the lines, growing away from the side the text is aligned to.
        var wrap = lines >= 2;
        if (wrap)
        {
            var extra = (right - left) * WrapSlack + 1;
            var atRight = align == HAlign.Right != rightToLeft;
            if (align == HAlign.Center)
                (left, right) = (left - extra / 2, right + extra / 2);
            else if (atRight)
                left -= extra;
            else
                right += extra;
        }

        // PowerPoint puts a line's baseline about 0.8 of the line pitch below the line's top (exact line spacing).
        var top = item.Lines[0].Baseline + 0.8 * pitch;
        var height = lines * pitch;
        var width = right - left;
        var (x, y) = ((left + right) / 2, top - height / 2);
        if (angle != 0)
        {
            var radians = angle * Math.PI / 180;
            var (cos, sin) = (Math.Cos(radians), Math.Sin(radians));
            (x, y) = (center.X + (x - center.X) * cos - (y - center.Y) * sin, center.Y + (x - center.X) * sin + (y - center.Y) * cos);
        }
        return new SlideText(x - width / 2, pageHeight - y - height / 2, width, height, -angle, align, wrap, pitch,
            margin, indent, rightToLeft, paragraph.Inlines);
    }

    /// <summary>
    /// The page's pictures that are <paramref name="moving"/> out of the background (the eraser takes the same ones
    /// away), or none and false when the page's pictures must all stay there: too many, or one that can't be cut out.
    /// </summary>
    private (List<SlidePicture> Pictures, bool Cut) SlidePictures(List<IPdfImage> pageImages, bool[] moving, PageContent content)
    {
        if (pageImages.Count(i => !i.IsImageMask) > MaxSlidePictures)
            return ([], false);
        var images = pageImages.Where((image, i) => moving[i] && !image.IsImageMask).ToList();

        var pictures = new List<SlidePicture>(images.Count);
        SkiaSharp.SKBitmap? rendered = null;
        try
        {
            foreach (var image in images)
            {
                // The corners the picture's own bottom-left, bottom-right and top-left corners are drawn at: its size,
                // angle and whether it is mirrored (drawn flipped to undo rows stored bottom to top, for one).
                var box = image.BoundingBox;
                var (origin, across, up) = (box.BottomLeft, box.BottomRight, box.TopLeft);
                var (ax, ay, ux, uy) = (across.X - origin.X, across.Y - origin.Y, up.X - origin.X, up.Y - origin.Y);
                var (width, height) = (Math.Sqrt(ax * ax + ay * ay), Math.Sqrt(ux * ux + uy * uy));
                if (width < 0.5 || height < 0.5)
                    continue; // nothing to see
                var mirrored = ax * uy - ay * ux < 0;
                var rotation = Math.Round(Math.Atan2(ay, ax) * 180 / Math.PI, 2);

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
                    // JPEG 2000, CCITT, unusual colour spaces ...: the part of the page (without its text) it covers.
                    var bounds = new PdfRectangle(Math.Max(0, box.Left), Math.Max(0, box.Bottom), Math.Min(content.Width, box.Right), Math.Min(content.Height, box.Top));
                    rendered ??= Render(content.Index);
                    path = bounds.Width >= 1 && bounds.Height >= 1 ? Crop(rendered, bounds, content) : null;
                    if (path is null)
                        return ([], false);
                    pictures.Add(new SlidePicture(bounds.Left, content.Height - bounds.Top, bounds.Width, bounds.Height, 0, false, path));
                    continue;
                }

                var (cx, cy) = ((across.X + up.X) / 2, (across.Y + up.Y) / 2);
                pictures.Add(new SlidePicture(cx - width / 2, content.Height - cy - height / 2, width, height, -rotation, mirrored, path));
            }
        }
        finally
        {
            rendered?.Dispose();
        }
        return (pictures, true);
    }
}
