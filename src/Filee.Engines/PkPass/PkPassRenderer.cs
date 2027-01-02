// Draws a laid-out pass card to Skia canvases, a PNG for documents, a Magick image for the image engines, and a PDF
// (the card, plus a second details page when the pass has back fields or an NFC payload).

using ImageMagick;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Filee.Engines.PkPass;

/// <summary>Renders Wallet pass cards to images and PDF.</summary>
internal static class PkPassRenderer
{
    private const float PointsPerCssPixel = 72f / 96f;
    private const float DocumentScale = 2f;

    /// <summary>Renders the card as PNG bytes at <paramref name="scale"/> pixels per CSS pixel.</summary>
    public static byte[] RenderPng(PkPassFile pass, float scale, ILogger? logger, out int pixelWidth, out int pixelHeight)
    {
        using var drawing = PkPassCardDrawing.Load(pass, logger);
        var layout = PkPassCardLayout.Build(pass, drawing);
        layout.LogFallback(logger);
        using var bitmap = RenderBitmap(layout, scale);
        pixelWidth = bitmap.Width;
        pixelHeight = bitmap.Height;
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>Renders the card as a picture at the usual document scale, for the document writers.</summary>
    public static byte[] RenderDocumentPng(PkPassFile pass, ILogger? logger, out int pixelWidth, out int pixelHeight) =>
        RenderPng(pass, DocumentScale, logger, out pixelWidth, out pixelHeight);

    /// <summary>Renders a laid-out card as a Magick image at <paramref name="scale"/> pixels per CSS pixel.</summary>
    public static MagickImage RenderMagick(PkPassCardLayout layout, float scale)
    {
        using var premul = RenderBitmap(layout, scale);
        var width = premul.Width;
        var height = premul.Height;
        using var straight = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        using (var source = premul.PeekPixels())
        using (var target = straight.PeekPixels())
        {
            if (!source.ReadPixels(target))
                throw new InvalidOperationException("Could not read the rendered pass card.");
        }
        var pixels = straight.GetPixelSpan().ToArray();
        var image = new MagickImage();
        image.ReadPixels(pixels, new PixelReadSettings((uint)width, (uint)height, StorageType.Char, PixelMapping.RGBA));
        var dpi = 96f * scale;
        image.Density = new Density(dpi, dpi, DensityUnit.PixelsPerInch);
        return image;
    }

    /// <summary>Writes the card as a PDF, plus a details page when the pass has back fields or NFC.</summary>
    public static void WritePdf(PkPassFile pass, string output, string title, bool pdfA, ILogger? logger)
    {
        var metadata = SKDocumentPdfMetadata.Default;
        metadata.Title = title;
        metadata.Creator = "Filee";
        metadata.Producer = "Filee (Skia PDF)";
        metadata.Creation = DateTime.Now;
        metadata.Modified = DateTime.Now;
        metadata.PdfA = pdfA;
        using var drawing = PkPassCardDrawing.Load(pass, logger);
        var layout = PkPassCardLayout.Build(pass, drawing);
        layout.LogFallback(logger);
        PkPassDetailsLayout? details = pass.BackFields.Count > 0 || pass.Nfc is not null ? PkPassDetailsLayout.Build(pass) : null;
        using (var stream = File.Create(output))
        using (var document = SKDocument.CreatePdf(stream, metadata))
        {
            var canvas = document.BeginPage(layout.Width * PointsPerCssPixel, layout.Height * PointsPerCssPixel);
            canvas.Scale(PointsPerCssPixel);
            DrawCard(canvas, layout);
            document.EndPage();
            if (details is not null)
            {
                var back = document.BeginPage(PkPassDetailsLayout.PageWidth * PointsPerCssPixel, details.Height * PointsPerCssPixel);
                back.Scale(PointsPerCssPixel);
                PkPassDetailsLayout.Draw(back, details);
                document.EndPage();
            }
            document.Close();
        }
        if (new FileInfo(output).Length == 0)
            throw new InvalidOperationException("Skia could not write the PDF.");
    }

    private static SKBitmap RenderBitmap(PkPassCardLayout layout, float scale)
    {
        var width = Math.Max(1, (int)Math.Ceiling(layout.Width * scale));
        var height = Math.Max(1, (int)Math.Ceiling(layout.Height * scale));
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        canvas.Scale(scale);
        DrawCard(canvas, layout);
        return bitmap;
    }

    /// <summary>Draws a laid out card onto <paramref name="canvas"/> in CSS pixel coordinates.</summary>
    internal static void DrawCard(SKCanvas canvas, PkPassCardLayout layout)
    {
        var card = new SKRect(0, 0, layout.Width, layout.Height);
        using var path = new SKPath();
        path.AddRoundRect(card, PkPassCardLayout.CardCornerRadius, PkPassCardLayout.CardCornerRadius);
        canvas.Save();
        canvas.ClipPath(path, antialias: true);
        using (var background = new SKPaint { Color = PkPassCardLayout.ToColor(layout.BackgroundColor), IsAntialias = true })
            canvas.DrawRect(card, background);
        if (layout.Background is { } backgroundImage)
            DrawPlacedImage(canvas, backgroundImage);
        if (layout.Strip is { } strip)
            DrawPlacedImage(canvas, strip);
        if (layout.Logo is { } logo)
            DrawPlacedImage(canvas, logo);
        if (layout.Thumbnail is { } thumbnail)
            DrawPlacedImage(canvas, thumbnail);
        if (layout.Footer is { } footer)
            DrawPlacedImage(canvas, footer);
        if (layout.Barcode is { } barcode)
        {
            using var boxPaint = new SKPaint { Color = SKColors.White, IsAntialias = true };
            using var boxPath = new SKPath();
            boxPath.AddRoundRect(barcode.Box, 8f, 8f);
            canvas.DrawPath(boxPath, boxPaint);
            if (barcode.Matrix is { } matrix)
                DrawBarcode(canvas, matrix, barcode.CodeRect);
        }
        canvas.Restore();
        foreach (var text in layout.Texts)
            PkPassText.Draw(canvas, text);
    }

    private static void DrawPlacedImage(SKCanvas canvas, PkPassImagePlacement placement)
    {
        using var image = SKImage.FromBitmap(placement.Bitmap);
        using var paint = new SKPaint { IsAntialias = true };
        var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
        if (!placement.Cover)
        {
            canvas.DrawImage(image, placement.Dest, sampling, paint);
            return;
        }
        var bitmap = placement.Bitmap;
        var scale = Math.Max(placement.Dest.Width / bitmap.Width, placement.Dest.Height / bitmap.Height);
        var sourceWidth = placement.Dest.Width / scale;
        var sourceHeight = placement.Dest.Height / scale;
        var source = new SKRect(
            (bitmap.Width - sourceWidth) / 2f,
            (bitmap.Height - sourceHeight) / 2f,
            (bitmap.Width + sourceWidth) / 2f,
            (bitmap.Height + sourceHeight) / 2f);
        canvas.DrawImage(image, source, placement.Dest, sampling, paint);
    }

    private static void DrawBarcode(SKCanvas canvas, PkPassBarcodeMatrix matrix, SKRect rect)
    {
        if (matrix.Width <= 0 || matrix.Height <= 0 || rect.Width <= 0 || rect.Height <= 0)
            return;
        var moduleWidth = rect.Width / matrix.Width;
        var moduleHeight = rect.Height / matrix.Height;
        using var path = new SKPath();
        for (var y = 0; y < matrix.Height; y++)
        {
            var x = 0;
            while (x < matrix.Width)
            {
                if (!matrix[x, y])
                {
                    x++;
                    continue;
                }
                var start = x;
                while (x < matrix.Width && matrix[x, y])
                    x++;
                var left = rect.Left + (start * moduleWidth);
                var right = rect.Left + (x * moduleWidth);
                var top = rect.Top + (y * moduleHeight);
                var bottom = top + moduleHeight;
                path.AddRect(new SKRect(left, top, right, bottom));
            }
        }
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = false };
        canvas.DrawPath(path, paint);
    }
}
