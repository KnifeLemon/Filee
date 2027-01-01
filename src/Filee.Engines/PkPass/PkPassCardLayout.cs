// Lays out one side of an Apple Wallet pass as a card 375 CSS pixels wide: the branding row (logo, logo text and
// thumbnail), header, primary, secondary and auxiliary fields in columns, the strip and footer pictures, and the
// barcode in its white box (or the message text when the barcode cannot be drawn). Heights are measured with the same
// faces that draw the text, so the card grows to fit every line and image.

using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Filee.Engines.PkPass;

/// <summary>A picture placed on the card: fit inside its box, or cover it for the background.</summary>
internal sealed record PkPassImagePlacement(SKBitmap Bitmap, SKRect Dest, bool Cover = false);

/// <summary>The barcode box of the card: its rounded white rectangle, the code inside and the optional alt text.</summary>
internal sealed class PkPassBarcodePlacement
{
    public required SKRect Box { get; init; }
    public required PkPassBarcode Barcode { get; init; }
    public PkPassBarcodeMatrix? Matrix { get; init; }
    public SKRect CodeRect { get; init; }
    public PkPassBarcodeResult Result { get; init; } = null!;
}

/// <summary>The laid out front of a pass card.</summary>
internal sealed class PkPassCardLayout
{
    public const float CardWidth = 375f;
    public const float CardPadding = 18f;
    public const float CardCornerRadius = 16f;

    public float Width { get; } = CardWidth;
    public float Height { get; set; }
    public required PkPassColor BackgroundColor { get; init; }
    public PkPassImagePlacement? Background { get; set; }
    public PkPassImagePlacement? Strip { get; set; }
    public PkPassImagePlacement? Logo { get; set; }
    public PkPassImagePlacement? Thumbnail { get; set; }
    public PkPassImagePlacement? Footer { get; set; }
    public List<PkPassTextBlock> Texts { get; } = [];
    public PkPassBarcodePlacement? Barcode { get; set; }

    private sealed record RowStyle(float ValueSize, float LabelSize, float GapAfter);

    public static PkPassCardLayout Build(PkPassFile pass, PkPassCardDrawing drawing)
    {
        var layout = new PkPassCardLayout { BackgroundColor = pass.BackgroundColor };
        var width = CardWidth;
        var padding = CardPadding;
        var left = padding;
        var right = width - padding;
        var contentWidth = right - left;
        var labelColor = ToColor(pass.LabelColor);
        var valueColor = ToColor(pass.ForegroundColor);
        var y = padding;

        if (drawing.Background is not null)
            layout.Background = new PkPassImagePlacement(drawing.Background, new SKRect(0, 0, width, 0), Cover: true);

        // Branding row: logo, logo text and the thumbnail on the right.
        var thumbnailW = 0f;
        var thumbnailH = 0f;
        if (drawing.Thumbnail is not null)
        {
            const float maxThumb = 72f;
            var scale = Math.Min(1f, Math.Min(maxThumb / drawing.Thumbnail.Width, maxThumb / drawing.Thumbnail.Height));
            thumbnailW = drawing.Thumbnail.Width * scale;
            thumbnailH = drawing.Thumbnail.Height * scale;
        }
        var reserveRight = drawing.Thumbnail is not null ? 72f + 12f : 0f;
        var leftWidth = Math.Max(40f, contentWidth - reserveRight);
        var logoText = pass.LogoText;
        var logoRect = default(SKRect);
        var logoHeight = 0f;
        var logoWidth = 0f;
        var textBlock = (PkPassTextBlock?)null;
        var logoTextWidth = 0f;
        if (!string.IsNullOrWhiteSpace(logoText))
        {
            logoTextWidth = Math.Min(PkPassText.Measure(logoText, PkPassText.Bold, 18f), leftWidth * 0.65f);
            if (drawing.Logo is not null)
                logoTextWidth = Math.Min(PkPassText.Measure(logoText, PkPassText.Bold, 18f), Math.Max(40f, leftWidth - 60f));
        }
        if (drawing.Logo is not null)
        {
            var maxLogoW = Math.Min(150f, leftWidth - (string.IsNullOrWhiteSpace(logoText) ? 0f : logoTextWidth + 8f));
            var maxLogoH = 36f;
            var scale = Math.Min(maxLogoW / drawing.Logo.Width, maxLogoH / drawing.Logo.Height);
            if (scale > 0)
            {
                logoWidth = drawing.Logo.Width * scale;
                logoHeight = drawing.Logo.Height * scale;
                logoRect = new SKRect(left, y, left + logoWidth, y + logoHeight);
                layout.Logo = new PkPassImagePlacement(drawing.Logo, logoRect);
            }
        }
        var textLeft = drawing.Logo is not null ? left + logoWidth + (string.IsNullOrWhiteSpace(logoText) ? 0f : 8f) : left;
        var textWidth = Math.Max(20f, leftWidth - (textLeft - left));
        if (!string.IsNullOrWhiteSpace(logoText))
        {
            textBlock = PkPassText.Place(textLeft, y, textWidth, logoText!, PkPassText.Bold, 18f, valueColor, PkPassTextAlignment.Left, 1.15f);
            layout.Texts.Add(textBlock);
        }
        var brandingHeight = Math.Max(Math.Max(logoHeight, textBlock?.Height ?? 0f), thumbnailH);
        if (drawing.Thumbnail is not null && thumbnailW > 0 && thumbnailH > 0)
            layout.Thumbnail = new PkPassImagePlacement(drawing.Thumbnail,
                new SKRect(right - thumbnailW, y + Math.Max(0, (brandingHeight - thumbnailH) / 2f), right, y + Math.Max(0, (brandingHeight - thumbnailH) / 2f) + thumbnailH));
        if (brandingHeight > 0)
            y += brandingHeight + 10f;

        var header = new RowStyle(17f, 10.5f, 8f);
        var primary = new RowStyle(pass.Style switch
        {
            PkPassStyle.BoardingPass => 31f,
            PkPassStyle.Coupon => 28f,
            PkPassStyle.StoreCard => 26f,
            PkPassStyle.EventTicket => 24f,
            _ => 24f,
        }, 10.5f, 10f);
        var secondary = new RowStyle(16.5f, 10.5f, 8f);
        var auxiliary = new RowStyle(13.5f, 10f, 8f);

        y = LayoutRow(pass.HeaderFields, y, left, contentWidth, header, layout, labelColor, valueColor);

        if (drawing.Strip is not null)
        {
            var stripHeight = Math.Min(160f, width * drawing.Strip.Height / drawing.Strip.Width);
            layout.Strip = new PkPassImagePlacement(drawing.Strip, new SKRect(0, y, width, y + stripHeight), Cover: true);
            y += stripHeight + 10f;
        }

        y = LayoutRow(pass.PrimaryFields, y, left, contentWidth, primary, layout, labelColor, valueColor);
        y = LayoutRow(pass.SecondaryFields, y, left, contentWidth, secondary, layout, labelColor, valueColor);
        y = LayoutRow(pass.AuxiliaryFields, y, left, contentWidth, auxiliary, layout, labelColor, valueColor);

        if (drawing.Footer is not null)
        {
            var scale = Math.Min(contentWidth / drawing.Footer.Width, 18f / drawing.Footer.Height);
            if (scale > 0)
            {
                var w = drawing.Footer.Width * scale;
                var h = drawing.Footer.Height * scale;
                var x = left + ((contentWidth - w) / 2f);
                layout.Footer = new PkPassImagePlacement(drawing.Footer, new SKRect(x, y, x + w, y + h));
                y += h + 8f;
            }
        }

        var (barcode, matrix, result) = SelectBarcode(pass.Barcodes);
        if (barcode is not null)
        {
            var boxX = left;
            var boxW = contentWidth;
            if (matrix is not null)
            {
                var codePadding = 12f;
                var maxCodeW = boxW - (codePadding * 2);
                float codeW, codeH;
                if (barcode.Kind is PkPassBarcodeKind.Qr or PkPassBarcodeKind.Aztec)
                {
                    codeW = Math.Min(136f, maxCodeW);
                    codeH = codeW * matrix.Height / matrix.Width;
                }
                else if (barcode.Kind == PkPassBarcodeKind.Pdf417)
                {
                    var scale = Math.Min(maxCodeW / matrix.Width, 96f / matrix.Height);
                    if (scale <= 0)
                        scale = maxCodeW / matrix.Width;
                    codeW = matrix.Width * scale;
                    codeH = matrix.Height * scale;
                }
                else
                {
                    codeW = maxCodeW;
                    codeH = 48f;
                }
                var codeX = boxX + ((boxW - codeW) / 2f);
                var codeY = y + codePadding;
                var alt = barcode.AltText;
                PkPassTextBlock? altBlock = null;
                if (!string.IsNullOrWhiteSpace(alt))
                {
                    altBlock = PkPassText.Place(boxX + codePadding, codeY + codeH + 5f, boxW - (codePadding * 2), alt!, PkPassText.Bold, 11.5f,
                        SKColors.Black, PkPassTextAlignment.Center, 1.2f);
                    layout.Texts.Add(altBlock);
                }
                var boxH = codePadding + codeH + (altBlock is not null ? 5f + altBlock.Height : 0f) + codePadding;
                var placement = new PkPassBarcodePlacement
                {
                    Box = new SKRect(boxX, y, boxX + boxW, y + boxH),
                    Barcode = barcode,
                    Matrix = matrix,
                    CodeRect = new SKRect(codeX, codeY, codeX + codeW, codeY + codeH),
                    Result = result,
                };
                layout.Barcode = placement;
                y += boxH;
            }
            else
            {
                var codePadding = 12f;
                var textX = boxX + codePadding;
                var textW = boxW - (codePadding * 2);
                var current = y + codePadding;
                var label = PkPassText.Place(textX, current, textW, barcode.KindName, PkPassText.Bold, 10.5f, SKColor.Parse("#555555"),
                    PkPassTextAlignment.Left, 1.15f);
                layout.Texts.Add(label);
                current += label.Height + 3f;
                var message = PkPassText.Place(textX, current, textW, barcode.Message, PkPassText.Regular, 12.5f, SKColors.Black,
                    PkPassTextAlignment.Left, 1.2f);
                layout.Texts.Add(message);
                current += message.Height;
                if (!string.IsNullOrWhiteSpace(barcode.AltText) && barcode.AltText != barcode.Message)
                {
                    var alt = PkPassText.Place(textX, current + 3f, textW, barcode.AltText!, PkPassText.Regular, 11f, SKColor.Parse("#555555"),
                        PkPassTextAlignment.Left, 1.2f);
                    layout.Texts.Add(alt);
                    current += 3f + alt.Height;
                }
                var boxH = (current - y) + codePadding;
                layout.Barcode = new PkPassBarcodePlacement
                {
                    Box = new SKRect(boxX, y, boxX + boxW, y + boxH),
                    Barcode = barcode,
                    Matrix = null,
                    Result = result,
                };
                y += boxH;
            }
        }

        layout.Height = Math.Max(120f, y + padding);
        if (layout.Background is { } background)
            layout.Background = background with { Dest = new SKRect(0, 0, width, layout.Height) };
        return layout;
    }

    private static float LayoutRow(IReadOnlyList<PkPassField> fields, float y, float x, float width, RowStyle style,
        PkPassCardLayout layout, SKColor labelColor, SKColor valueColor)
    {
        if (fields.Count == 0)
            return y;
        const float gap = 8f;
        var cellWidth = (width - (gap * (fields.Count - 1))) / fields.Count;
        var height = 0f;
        for (var i = 0; i < fields.Count; i++)
        {
            var field = fields[i];
            var align = ResolveAlignment(field.Alignment, i, fields.Count, field.Value);
            var cellX = x + (i * (cellWidth + gap));
            var current = y;
            if (!string.IsNullOrWhiteSpace(field.Label))
            {
                var label = PkPassText.Place(cellX, current, cellWidth, field.Label, PkPassText.Bold, style.LabelSize, labelColor, align, 1.15f);
                layout.Texts.Add(label);
                current += label.Height + 1.5f;
            }
            if (!string.IsNullOrWhiteSpace(field.Value))
            {
                var value = PkPassText.Place(cellX, current, cellWidth, field.Value, PkPassText.Bold, style.ValueSize, valueColor, align, 1.16f);
                layout.Texts.Add(value);
                current += value.Height;
            }
            height = Math.Max(height, current - y);
        }
        return y + height + style.GapAfter;
    }

    private static PkPassTextAlignment ResolveAlignment(PkPassTextAlignment alignment, int index, int count, string? text)
    {
        if (alignment != PkPassTextAlignment.Natural)
            return alignment;
        if (PkPassText.IsRightToLeft(text))
            return PkPassTextAlignment.Right;
        if (count <= 1)
            return PkPassTextAlignment.Left;
        if (index == 0)
            return PkPassTextAlignment.Left;
        if (index == count - 1)
            return PkPassTextAlignment.Right;
        return PkPassTextAlignment.Center;
    }

    private static (PkPassBarcode? Barcode, PkPassBarcodeMatrix? Matrix, PkPassBarcodeResult Result) SelectBarcode(IReadOnlyList<PkPassBarcode> barcodes)
    {
        PkPassBarcodeResult? firstResult = null;
        foreach (var barcode in barcodes)
        {
            var result = PkPassBarcodes.Encode(barcode);
            firstResult ??= result;
            if (result.Matrix is not null)
                return (barcode, result.Matrix, result);
        }
        return barcodes.Count > 0 ? (barcodes[0], null, firstResult!) : (null, null, null!);
    }

    public static SKColor ToColor(PkPassColor color) => new(color.R, color.G, color.B);

    public void LogFallback(ILogger? logger)
    {
        if (Barcode is { Matrix: null, Result.Error: { } error } barcode)
            logger?.LogWarning("Pass barcode {Format} was not drawn ({Error}); its message is shown instead.", barcode.Barcode.Format, error);
    }
}
