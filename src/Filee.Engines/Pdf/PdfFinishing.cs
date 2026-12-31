// The last touch on a PDF a preset writes (PdfOptions.FinishesPdf): a watermark across every page, page numbers at
// the bottom, a header and a footer, Bates numbers, and a password it opens with. Text is drawn as glyph outlines (GlyphOutlines, HarfBuzz), so any
// language works with the fonts on the PC and no font is embedded; the password encrypts with AES-256.
// Runs after whichever engine made the PDF (JobQueue), once for a merged PDF.

using System.Globalization;
using Filee.Core.Presets;
using Filee.Engines.Annotations;
using Filee.Engines.Fonts;
using Filee.Engines.Vector;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using SkiaSharp;

namespace Filee.Engines.Pdf;

internal static class PdfFinishing
{
    private const double PointsPerMm = 72 / 25.4;

    /// <summary>The most UTF-8 bytes of a password readers use (AES-256, revision 6): longer ones can't be opened.</summary>
    public const int MaxPasswordBytes = 127;

    /// <summary>
    /// Rewrites <paramref name="path"/> cleaned up (PdfCleanUp), then with the watermark, page numbers, header, footer,
    /// Bates numbers and password <paramref name="options"/> ask for.
    /// </summary>
    public static void Finish(string path, PdfOptions options, string fileName, CancellationToken ct)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(options.Password) > MaxPasswordBytes)
            throw new ArgumentException($"The PDF password is longer than {MaxPasswordBytes} bytes, so PDF readers couldn't open the file with it.");
        // First, and checked on its own: the stamps and the password add nothing that isn't on the pages.
        if (options.CleanUp)
        {
            PdfCleanUp.Clean(path, options.RemoveSignatures, ct);
            if (string.IsNullOrWhiteSpace(options.Watermark) && !options.PageNumbers && !options.HasMarginText && options.BatesNumber.Length == 0 && options.Password.Length == 0)
                return;
        }
        var finished = path + ".finished";
        try
        {
            using (var document = PdfSharpConverter.OpenForChanges(path))
            using (var glyphs = new GlyphOutlines())
            {
                // The packet the cleaning's own save wrote: PDFsharp writes a new one and would leave this one behind.
                if (options.CleanUp)
                    document.Internals.Catalog.Elements.Remove("/Metadata");
                var watermark = options.Watermark.Trim();
                var date = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                for (var i = 0; i < document.PageCount; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var number = options.PageNumbers ? $"{i + 1} / {document.PageCount}" : "";
                    // Page numbers and a footer in the middle share its place.
                    var middle = string.Join("   ", new[] { Fill(options.FooterCenter), number }.Where(t => t.Length > 0));
                    var bates = options.BatesNumber.Length > 0 ? BatesNumbers.After(options.BatesNumber, i) : "";
                    var right = string.Join("   ", new[] { Fill(options.FooterRight), bates }.Where(t => t.Length > 0));
                    Stamp(document.Pages[i], glyphs, watermark,
                        [Fill(options.HeaderLeft), Fill(options.HeaderCenter), Fill(options.HeaderRight)],
                        [Fill(options.FooterLeft), middle, right]);

                    // The file's name last: what looks like a field in it stays as it is.
                    string Fill(string text) => text.Trim().Replace("{pages}", $"{document.PageCount}").Replace("{page}", $"{i + 1}")
                        .Replace("{date}", date).Replace("{file}", fileName);
                }
                if (options.Password.Length > 0)
                {
                    document.SecuritySettings.UserPassword = options.Password;
                    document.SecuritySettings.OwnerPassword = options.Password;
                    document.SecurityHandler.SetEncryptionToV5();
                }
                PdfSharpConverter.SaveDated(document, finished);
            }
            // Saved again by PDFsharp, which names itself again. An encrypted file's strings can't be blanked in place:
            // its producer stays, encrypted.
            if (options.CleanUp && options.Password.Length == 0)
                PdfScrub.BlankProducer(finished);
            File.Move(finished, path, overwrite: true);
        }
        finally
        {
            // Nothing is left next to the user's file when saving fails.
            File.Delete(finished);
        }
    }

    /// <summary>
    /// Draws the stamps on one page as it is shown: inside its crop box and the right way up for its /Rotate. The page
    /// is drawn on unturned (PDFsharp's own handling of turned pages puts the stamps elsewhere) and turned back.
    /// </summary>
    private static void Stamp(PdfPage page, GlyphOutlines glyphs, string watermark, string[] header, string[] footer)
    {
        if (watermark.Length == 0 && header.Concat(footer).All(t => t.Length == 0))
            return;
        var media = page.MediaBox;
        var crop = page.Elements.ContainsKey("/CropBox") ? page.CropBox : media;
        // The visible part in drawing units: x from the media box's left edge, y down from its top edge.
        var left = Math.Max(crop.X1, media.X1) - media.X1;
        var top = media.Y2 - Math.Min(crop.Y2, media.Y2);
        var width = Math.Min(crop.X2, media.X2) - Math.Max(crop.X1, media.X1);
        var height = Math.Min(crop.Y2, media.Y2) - Math.Max(crop.Y1, media.Y1);
        if (width <= 0 || height <= 0)
            return;
        var rotate = page.Rotate;
        var orientation = page.Orientation;
        page.Rotate = 0;
        // PDFsharp swaps width and height of a page whose orientation doesn't match its media box: drawn on unturned, it
        // must match, or a landscape page is drawn on as if it were portrait.
        page.Orientation = media.Width > media.Height ? PdfSharp.PageOrientation.Landscape : PdfSharp.PageOrientation.Portrait;
        try
        {
            using var graphics = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
            graphics.TranslateTransform(left, top);
            // Shown turned clockwise by /Rotate: map the shown page (x right, y down) onto the unturned one.
            var (shownWidth, shownHeight) = (((rotate % 360) + 360) % 360) switch
            {
                90 => Turn(graphics, new XMatrix(0, -1, 1, 0, 0, height), height, width),
                180 => Turn(graphics, new XMatrix(-1, 0, 0, -1, width, height), width, height),
                270 => Turn(graphics, new XMatrix(0, 1, -1, 0, width, 0), height, width),
                _ => (width, height),
            };
            if (watermark.Length > 0)
                DrawWatermark(graphics, glyphs, watermark, shownWidth, shownHeight);
            DrawLine(graphics, glyphs, header, shownWidth, shownHeight, atTop: true);
            DrawLine(graphics, glyphs, footer, shownWidth, shownHeight, atTop: false);
        }
        finally
        {
            page.Orientation = orientation;
            page.Rotate = rotate;
        }

        static (double, double) Turn(XGraphics graphics, XMatrix matrix, double shownWidth, double shownHeight)
        {
            graphics.MultiplyTransform(matrix);
            return (shownWidth, shownHeight);
        }
    }

    /// <summary>Large, faint grey text along the page's diagonal, over the content.</summary>
    private static void DrawWatermark(XGraphics graphics, GlyphOutlines glyphs, string text, double width, double height)
    {
        using var outline = Outline(glyphs, text, 100, bold: true);
        if (outline.IsEmpty)
            return;
        var bounds = outline.TightBounds;
        var diagonal = Math.Sqrt(width * width + height * height);
        var scale = 0.7 * diagonal / bounds.Width;
        // Short text isn't blown up to cover the page: at most 1/4 of the short side high.
        scale = Math.Min(scale, Math.Min(width, height) / 4 / bounds.Height);
        var state = graphics.Save();
        graphics.TranslateTransform(width / 2, height / 2);
        graphics.RotateTransform(-Math.Atan2(height, width) * 180 / Math.PI);
        graphics.ScaleTransform(scale);
        graphics.TranslateTransform(-bounds.MidX, -bounds.MidY);
        graphics.DrawPath(new XSolidBrush(XColor.FromArgb(56, 128, 128, 128)), ToXPath(outline));
        graphics.Restore(state);
    }

    /// <summary>
    /// The left, centre and right text of a header or footer, 9 pt dark grey, 10 mm from the edges ("3 / 10" is the
    /// footer's centre). A text too wide for its part of the line is made smaller, so none runs into another.
    /// </summary>
    private static void DrawLine(XGraphics graphics, GlyphOutlines glyphs, string[] texts, double width, double height, bool atTop)
    {
        const float size = 9;
        var margin = Math.Min(10 * PointsPerMm, width / 10);
        var parts = texts[1].Length > 0 && (texts[0].Length > 0 || texts[2].Length > 0) ? 3
            : texts[0].Length > 0 && texts[2].Length > 0 ? 2 : 1;
        var room = (width - 2 * margin - (parts - 1) * size) / parts;
        for (var place = 0; place < 3; place++)
        {
            if (texts[place].Length == 0)
                continue;
            using var outline = LineOutline(glyphs, texts[place], size);
            if (outline.IsEmpty)
                continue;
            var bounds = outline.TightBounds;
            var scale = Math.Min(1, room / bounds.Width);
            var x = place switch
            {
                0 => margin - bounds.Left * scale,
                1 => width / 2 - bounds.MidX * scale,
                _ => width - margin - bounds.Right * scale,
            };
            var state = graphics.Save();
            graphics.TranslateTransform(x, atTop ? 10 * PointsPerMm + size * 0.75 : height - 10 * PointsPerMm);
            graphics.ScaleTransform(scale);
            graphics.DrawPath(new XSolidBrush(XColor.FromArgb(96, 96, 96)), ToXPath(outline));
            graphics.Restore(state);
        }
    }

    /// <summary>
    /// A header or footer text's outlines. The file's name, a date and page numbers can stand next to any script, so
    /// other than Latin text is laid out in parts: each in a font that has it, and numbers and Latin words in their own
    /// order inside Arabic or Hebrew.
    /// </summary>
    internal static SKPath LineOutline(GlyphOutlines glyphs, string text, float size)
    {
        if (text.All(c => c <= 0x24F))
            return Outline(glyphs, text, size, bold: false);
        var path = new SKPath { FillType = SKPathFillType.Winding };
        LabelText.Outline(text, size, bold: false, path, pictures: [], x: 0, baseline: 0);
        return path;
    }

    /// <summary>
    /// The text's glyph outlines at <paramref name="size"/> points, baseline at y = 0 (y down). The font is one the PC
    /// has for the text's first non-Latin character, else Arial or the system's default face.
    /// </summary>
    internal static SKPath Outline(GlyphOutlines glyphs, string text, float size, bool bold)
    {
        var style = bold ? SKFontStyle.Bold : SKFontStyle.Normal;
        var other = text.EnumerateRunes().FirstOrDefault(r => r.Value > 0x24F);
        // Not disposed: Skia shares one object per face, and the fallback caches hold it.
        var typeface = (other.Value > 0 ? GlyphFallback.Match(other.Value, style) : null)
                             ?? SKFontManager.Default.MatchFamily("Arial", style)
                             ?? SKTypeface.CreateDefault();
        using var font = new SKFont(typeface, size);
        var path = new SKPath { FillType = SKPathFillType.Winding };
        glyphs.AppendShaped(path, text, font, 0, 0, SKTextAlign.Left);
        return path;
    }

    /// <summary>A Skia path as a PDFsharp path; quadratic curves become cubic ones.</summary>
    internal static XGraphicsPath ToXPath(SKPath path)
    {
        var result = new XGraphicsPath { FillMode = XFillMode.Winding };
        using var iterator = path.CreateRawIterator();
        var points = new SKPoint[4];
        SKPathVerb verb;
        while ((verb = iterator.Next(points)) != SKPathVerb.Done)
        {
            switch (verb)
            {
                case SKPathVerb.Move:
                    result.StartFigure();
                    break;
                case SKPathVerb.Line:
                    result.AddLine(X(points[0]), X(points[1]));
                    break;
                case SKPathVerb.Quad or SKPathVerb.Conic:
                    var (p0, p1, p2) = (points[0], points[1], points[2]);
                    result.AddBezier(X(p0), X(p0 + Third(p1 - p0)), X(p2 + Third(p1 - p2)), X(p2));
                    break;
                case SKPathVerb.Cubic:
                    result.AddBezier(X(points[0]), X(points[1]), X(points[2]), X(points[3]));
                    break;
                case SKPathVerb.Close:
                    result.CloseFigure();
                    break;
            }
        }
        return result;

        static XPoint X(SKPoint p) => new(p.X, p.Y);
        static SKPoint Third(SKPoint v) => new(v.X * 2 / 3, v.Y * 2 / 3);
    }
}
