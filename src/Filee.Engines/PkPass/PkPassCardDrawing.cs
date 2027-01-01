// Decoded images of a pass card. A picture that is damaged or absurdly large is left out with a warning in the log,
// never failing the whole pass, as the picture is decoration the fields, colours and barcode do not depend on.

using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Filee.Engines.PkPass;

/// <summary>The decoded images of one pass, disposed after drawing.</summary>
internal sealed class PkPassCardDrawing : IDisposable
{
    private const int MaxSide = 8192;
    private const long MaxPixels = 40_000_000;

    public SKBitmap? Logo { get; private init; }
    public SKBitmap? Strip { get; private init; }
    public SKBitmap? Background { get; private init; }
    public SKBitmap? Thumbnail { get; private init; }
    public SKBitmap? Footer { get; private init; }

    public static PkPassCardDrawing Load(PkPassFile pass, ILogger? logger) => new()
    {
        Logo = Decode(pass, "logo", logger),
        Strip = Decode(pass, "strip", logger),
        Background = Decode(pass, "background", logger),
        Thumbnail = Decode(pass, "thumbnail", logger),
        Footer = Decode(pass, "footer", logger),
    };

    private static SKBitmap? Decode(PkPassFile pass, string name, ILogger? logger)
    {
        if (!pass.Images.TryGetValue(name, out var bytes) || bytes.Length == 0)
            return null;
        try
        {
            using var stream = new SKMemoryStream(bytes);
            using var codec = SKCodec.Create(stream);
            if (codec is null)
            {
                logger?.LogWarning("The pass image {Image} can't be read and is left out.", name);
                return null;
            }
            var info = codec.Info;
            if (info.Width <= 0 || info.Height <= 0 || info.Width > MaxSide || info.Height > MaxSide
                || (long)info.Width * info.Height > MaxPixels)
            {
                logger?.LogWarning("The pass image {Image} is {Width}x{Height}, too large to draw, and is left out.",
                    name, info.Width, info.Height);
                return null;
            }
            var bitmap = new SKBitmap(new SKImageInfo(info.Width, info.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
            var result = codec.GetPixels(bitmap.Info, bitmap.GetPixels());
            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            {
                bitmap.Dispose();
                logger?.LogWarning("The pass image {Image} can't be decoded and is left out.", name);
                return null;
            }
            return bitmap;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger?.LogWarning(ex, "The pass image {Image} can't be decoded and is left out.", name);
            return null;
        }
    }

    public void Dispose()
    {
        Logo?.Dispose();
        Strip?.Dispose();
        Background?.Dispose();
        Thumbnail?.Dispose();
        Footer?.Dispose();
    }
}
