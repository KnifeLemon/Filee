// The drawings of a sheet as shapes of the slide model, whose OpenDocument writer (OdpWriter) then writes them into a
// spreadsheet: outlines from the preset or the shape's own, fill, line, text in the drawing's own box.

using System.Globalization;
using Filee.Engines.Charts;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Slides;
using SkiaSharp;

namespace Filee.Engines.Office.Sheets;

internal static class SheetSlides
{
    private const double EmuPerPoint = 12700;

    /// <summary>A drawing as a shape, <paramref name="box"/> being its own before it is turned; null for a kind it doesn't know.</summary>
    public static SlideShape? Shape(Workbook book, SheetDrawing drawing, SheetDrawingPlaces.Box box)
    {
        var bounds = SKRect.Create((float)box.X, (float)box.Y, (float)box.Width, (float)box.Height);
        SlideShape? shape = drawing switch
        {
            SheetPicture picture => Picture(book, picture, bounds),
            SheetShape own => Outlined(book, own, box),
            SheetChart chart => new SlideShape { Chart = chart.Chart, Paths = [Whole(bounds)], Fill = new SolidFill(SKColors.White) },
            _ => null,
        };
        if (shape is null)
            return null;
        shape.Bounds = bounds;
        shape.Rotation = (float)drawing.Rotation;
        shape.FlipHorizontal = drawing.FlipH;
        shape.FlipVertical = drawing.FlipV;
        shape.Name = drawing.Name;
        shape.Description = drawing.Description;
        return shape;
    }

    /// <summary>A chart as a picture of itself, where it can't be written as a chart; null when it can't be drawn.</summary>
    public static SheetPicture? Drawn(SheetChart chart, SheetDrawingPlaces.Box box)
    {
        if (!(box.Width > 0 && box.Height > 0) || ChartPicture.Png(chart.Chart, (float)box.Width, (float)box.Height) is not { } png)
            return null;
        return new SheetPicture(png, chart.Row, chart.Column, chart.OffsetX, chart.OffsetY, chart.Width, chart.Height)
        {
            To = chart.To,
            KeepsSize = chart.KeepsSize,
            Part = chart.Part,
            Name = chart.Name,
            Description = chart.Description,
            Hidden = chart.Hidden,
            NotPrinted = chart.NotPrinted,
            Order = chart.Order,
        };
    }

    /// <summary>
    /// A shape with its text as a picture of itself, for a format that can't have its outline, and the box of the picture:
    /// the shape's with room for its line and arrowheads. The picture is turned like the shape and has its text as the
    /// description. Null when there is nothing to draw.
    /// </summary>
    public static (SheetPicture Picture, SheetDrawingPlaces.Box Box)? Drawn(Workbook book, SheetShape shape, SheetDrawingPlaces.Box box)
    {
        const double MaxPixels = 8_000_000, MaxSide = 100_000;
        var room = shape.Line is null || !double.IsFinite(shape.LineWidth) ? 0
            : Math.Clamp(shape.LineWidth, 0, 1584) * (shape.Head.Kind == LineEndKind.None && shape.Tail.Kind == LineEndKind.None ? 1 : 5);
        var (width, height) = (box.Width + 2 * room, box.Height + 2 * room);
        if (!(width > 0 && height > 0 && width <= MaxSide && height <= MaxSide))
            return null;
        var deck = new SlideDeck { Width = (float)width, Height = (float)height };
        var slide = new Slide();
        slide.Elements.Add(Shape(book, shape with { Rotation = 0 }, new SheetDrawingPlaces.Box(room, room, box.Width, box.Height))!);
        using var shaper = new Typesetting.Shaper();
        using var renderer = new SlideRenderer(new Typesetting.FontResolver(), shaper, CancellationToken.None);
        var page = renderer.Render(deck, slide, withBackground: false);
        var scale = Math.Min(3, Math.Sqrt(MaxPixels / (width * height)));
        using var bitmap = new SKBitmap(Math.Clamp((int)Math.Ceiling(width * scale), 1, 20_000), Math.Clamp((int)Math.Ceiling(height * scale), 1, 20_000), SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale((float)(bitmap.Width / width), (float)(bitmap.Height / height));
            page.Draw(canvas);
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        if (data is null)
            return null;
        var text = shape.Text is { } words ? string.Join('\n', words.Paragraphs.Select(p => string.Concat(p.Runs.Select(run => run.Text)))) : "";
        var picture = new SheetPicture(data.ToArray(), shape.Row, shape.Column, shape.OffsetX, shape.OffsetY, width, height)
        {
            To = shape.To,
            KeepsSize = shape.KeepsSize,
            Rotation = shape.Rotation,
            Name = shape.Name,
            Description = shape.Description ?? (text.Trim().Length > 0 ? text : null),
            Hidden = shape.Hidden,
            NotPrinted = shape.NotPrinted,
            Order = shape.Order,
        };
        return (picture, new SheetDrawingPlaces.Box(box.X - room, box.Y - room, width, height));
    }

    private static SlidePath Whole(SKRect bounds)
    {
        var path = new SKPath();
        path.AddRect(new SKRect(0, 0, bounds.Width, bounds.Height));
        return new SlidePath(path);
    }

    private static SlideShape Picture(Workbook book, SheetPicture picture, SKRect bounds)
    {
        var (left, top, right, bottom) = picture.Crop;
        // A metafile isn't drawn again without the parts cut off: it shows them.
        if (picture.Crop != default && Metafiles.Metafile.Detect(picture.Data.AsSpan(0, Math.Min(picture.Data.Length, 64))) is not null)
            book.LeaveOut(SheetDrawingLosses.DetailsPart);
        return new SlideShape
        {
            IsPicture = true,
            Paths = [Whole(bounds)],
            Fill = new PictureFill(new SlideImage(picture.Data), new SKRect((float)left, (float)top, (float)right, (float)bottom), SKRect.Empty),
        };
    }

    private static SlideShape Outlined(Workbook book, SheetShape shape, SheetDrawingPlaces.Box box)
    {
        GeometryResult geometry;
        if (shape.Geometry is { } outline)
            geometry = outline(box.Width, box.Height);
        else if ((PresetShapes.Find(shape.Preset) ?? PresetShapes.Find("rect")) is { } definition)
            geometry = ShapeGeometry.Evaluate(definition, box.Width * EmuPerPoint, box.Height * EmuPerPoint, shape.Adjust, 1 / EmuPerPoint);
        else
            geometry = new GeometryResult([], null);
        SlideFill? fill = shape.Picture is { } picture ? picture
            : shape.Gradient is { Stops.Count: > 0 } gradient ? gradient
            : shape.Fill is { } color ? new SolidFill(color) : null;
        return new SlideShape
        {
            Paths = geometry.Paths,
            Fill = fill,
            Line = shape.Line is { } line ? new SlideLine(new SolidFill(line), (float)shape.LineWidth, shape.Dash, Head: shape.Head, Tail: shape.Tail) : null,
            Text = shape.Text is { } text ? Text(book, text, geometry.TextRect) : null,
        };
    }

    private static SlideTextFrame Text(Workbook book, ShapeText text, SKRect? area)
    {
        // OpenDocument has no text whose Latin letters stand upright one over the other.
        if (text.Flow == ShapeTextFlow.Stacked)
            book.LeaveOut(SheetDrawingLosses.DetailsPart);
        var frame = new SlideTextFrame
        {
            Area = area,
            InsetLeft = (float)text.Insets.Left,
            InsetTop = (float)text.Insets.Top,
            InsetRight = (float)text.Insets.Right,
            InsetBottom = (float)text.Insets.Bottom,
            Anchor = text.Anchor switch { CellVerticalAlign.Top => TextAnchor.Top, CellVerticalAlign.Bottom => TextAnchor.Bottom, _ => TextAnchor.Middle },
            Wrap = text.Wrap,
            Direction = text.Flow switch { ShapeTextFlow.Across => TextDirection.Horizontal, ShapeTextFlow.Up => TextDirection.Up, _ => TextDirection.Down },
            Upright = text.Flow == ShapeTextFlow.EastAsian ? Typesetting.UprightGlyphs.EastAsian : Typesetting.UprightGlyphs.None,
        };
        frame.Paragraphs.AddRange(text.Paragraphs.Select(p => Paragraph(book, text.Font, p)));
        return frame;
    }

    /// <summary>A paragraph as the slide model has it: its bullet or number is the text it starts with, before a tab or a space.</summary>
    public static HParagraph Paragraph(Workbook book, CellStyle font, ShapeParagraph paragraph)
    {
        static int Hundredths(double points) => (int)Math.Round(Math.Clamp(double.IsFinite(points) ? points : 0, -10_000, 10_000) * 100);
        var result = new HParagraph
        {
            Format = new HParaFormat(
                Align: paragraph.Align switch { CellAlign.Center => HAlign.Center, CellAlign.Right => HAlign.Right, _ => HAlign.Left },
                Left: Hundredths(paragraph.Left),
                FirstLine: Hundredths(paragraph.Indent),
                // 한글's percent, which the model counts in, is of the font's size: 130 are single lines.
                LineSpacing: paragraph.LineHeight is { } exact ? new HLineSpacing(HLineSpacingKind.Fixed, Hundredths(exact))
                    : Math.Abs(paragraph.LineSpacing - 1) > 0.001 ? new HLineSpacing(HLineSpacingKind.Percent, (int)Math.Round(paragraph.LineSpacing * 130)) : null),
            MarkFormat = Format(book, font, paragraph.Runs.LastOrDefault() ?? new CellRun("")),
        };
        if (paragraph.Bullet is { Text.Length: > 0 } bullet)
        {
            var format = Format(book, font, bullet);
            result.Inlines.Add(new HText(bullet.Text, format));
            result.Inlines.Add(paragraph.Indent < 0 ? new HTab(format) : new HText(" ", format));
        }
        foreach (var run in paragraph.Runs)
        {
            var format = Format(book, font, run);
            var lines = run.Text.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (i > 0)
                    result.Inlines.Add(new HLineBreak(format));
                if (lines[i].Length > 0)
                    result.Inlines.Add(new HText(lines[i], format));
            }
        }
        return result;
    }

    /// <summary>A run's font: its own over the shape's over the workbook's.</summary>
    private static HCharFormat Format(Workbook book, CellStyle font, CellRun run) => new(
        Bold: run.Bold ?? font.Bold,
        Italic: run.Italic ?? font.Italic,
        Underline: run.Underline ?? font.Underline,
        Strike: run.Strike ?? font.Strike,
        Superscript: run.Script > 0 ? true : null,
        Subscript: run.Script < 0 ? true : null,
        Size: (int)Math.Round(Math.Clamp(run.FontSize ?? font.FontSize ?? book.DefaultFontSize, 1, 1638) * 100),
        Font: run.FontName ?? font.FontName ?? book.DefaultFontName,
        Color: Hex(run.Color) ?? Hex(font.Color) ?? "#000000");

    private static string? Hex(string? color) => color is not null && SKColor.TryParse(color, out var value)
        ? string.Create(CultureInfo.InvariantCulture, $"#{value.Red:X2}{value.Green:X2}{value.Blue:X2}") : null;
}
