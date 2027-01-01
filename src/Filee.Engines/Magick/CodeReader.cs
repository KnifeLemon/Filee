// Reads QR, Aztec, Data Matrix and PDF417 codes in pictures with ZXing.Net, after opening the picture as a conversion
// would (ImageMagick, first frame, upright, at most 3000 px a side, transparency on white). Nothing leaves the computer.
// Several passes handle rotation, inversion, small, blurred and low-contrast codes, and more than one code per picture.

using System.Text;
using Filee.Core.Platform;
using ImageMagick;
using ZXing;
using ZXing.Common;

namespace Filee.Engines.Magick;

/// <summary>Decodes the four 2D barcode symbologies Read QR code supports.</summary>
public static class CodeReader
{
    /// <summary>Widest and tallest picture handed to ZXing.Net.</summary>
    public const int MaxSide = 3000;

    /// <summary>Most pixels handed to ZXing.Net in one pass (a 3000 x 3000 picture is 9 MP).</summary>
    public const int MaxPixels = 12_000_000;

    /// <summary>Smallest side below which the picture is enlarged before trying again.</summary>
    private const int SmallSide = 900;

    /// <summary>Most codes returned from one picture.</summary>
    public const int MaxCodes = 64;

    private static readonly BarcodeFormat[] Supported =
    [
        BarcodeFormat.QR_CODE, BarcodeFormat.AZTEC, BarcodeFormat.DATA_MATRIX, BarcodeFormat.PDF_417,
    ];

    /// <summary>Reads all distinct codes in <paramref name="path"/>, or an empty list when there are none.</summary>
    public static IReadOnlyList<DecodedCode> Read(string path, CancellationToken cancellationToken = default)
    {
        var settings = new MagickReadSettings { FrameIndex = 0, FrameCount = 1 };
        settings.SetDefine(MagickFormat.Tiff, "ignore-layers", "true");
        using var images = new MagickImageCollection();
        images.Read(path, settings);
        if (images.Count == 0)
            return [];
        using var image = images[0];
        image.AutoOrient();
        if (image.HasAlpha)
        {
            image.BackgroundColor = MagickColors.White;
            image.Alpha(AlphaAction.Remove);
        }
        ScaleTo(image);
        var gray = GrayBytes(image);
        return ReadGrayscale(gray, (int)image.Width, (int)image.Height, cancellationToken);
    }

    /// <summary>
    /// Runs the decode passes on 8-bit grayscale pixels (one byte per pixel). Separated from <see cref="Read"/> so
    /// tests can exercise rotations, inversion, enlargement and payload handling without a picture file.
    /// </summary>
    internal static IReadOnlyList<DecodedCode> ReadGrayscale(byte[] gray, int width, int height,
        CancellationToken cancellationToken = default)
    {
        if (gray.Length < width * height || width <= 0 || height <= 0)
            return [];
        var found = new Dictionary<string, DecodedCode>(StringComparer.Ordinal);
        var reader = Reader(tryInverted: true);
        TryDecode(reader, gray, width, height, found, cancellationToken);

        // A second pass with harder binarization catches damaged and low-contrast codes, and a rotated or inverted one.
        cancellationToken.ThrowIfCancellationRequested();
        var enhanced = Enhance(gray, width, height);
        var hard = Reader(tryInverted: false);
        foreach (var (pixels, w, h) in Rotations(enhanced, width, height))
        {
            cancellationToken.ThrowIfCancellationRequested();
            TryDecode(hard, pixels, w, h, found, cancellationToken);
            if (found.Count >= MaxCodes)
                break;
        }

        // Small codes (a screenshot thumbnail, a code in a Document camera photo) often need enlargement.
        if (found.Count == 0 && Math.Min(width, height) < SmallSide)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var scale = Math.Min(3, SmallSide / Math.Max(1, Math.Min(width, height)));
            var larger = Enlarge(enhanced, width, height, scale);
            TryDecode(reader, larger.Pixels, larger.Width, larger.Height, found, cancellationToken);
        }
        return found.Values.ToList();
    }

    private static BarcodeReaderGeneric Reader(bool tryInverted) => new()
    {
        AutoRotate = false,
        Options = new DecodingOptions
        {
            TryHarder = true,
            TryInverted = tryInverted,
            PossibleFormats = Supported,
        },
    };

    private static void TryDecode(BarcodeReaderGeneric reader, byte[] gray, int width, int height,
        Dictionary<string, DecodedCode> found, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Result[]? results;
        try
        {
            results = reader.DecodeMultiple(gray, width, height, RGBLuminanceSource.BitmapFormat.Gray8);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IndexOutOfRangeException)
        {
            // A malformed or unsupported pixel buffer must not fail the whole drop.
            return;
        }
        if (results is null)
            return;
        foreach (var result in results)
        {
            if (found.Count >= MaxCodes)
                break;
            var code = Payload(result);
            if (code is not null && !found.ContainsKey(code.Text))
                found.Add(code.Text, code);
        }
    }

    /// <summary>Converts ZXing's result to displayable text, handling ECI, UTF-8, Latin-1 and binary payloads.</summary>
    private static DecodedCode? Payload(Result result)
    {
        var symbology = result.BarcodeFormat switch
        {
            BarcodeFormat.QR_CODE => CodeSymbology.Qr,
            BarcodeFormat.AZTEC => CodeSymbology.Aztec,
            BarcodeFormat.DATA_MATRIX => CodeSymbology.DataMatrix,
            BarcodeFormat.PDF_417 => CodeSymbology.Pdf417,
            _ => (CodeSymbology?)null,
        };
        if (symbology is null)
            return null;

        var text = result.Text?.TrimEnd('\r', '\n') ?? "";
        var raw = result.RawBytes;
        var isBinary = IsBinary(text, raw);
        if ((text.Length == 0 || isBinary) && raw is { Length: > 0 })
            (text, isBinary) = TextOf(raw);
        if (text.Length == 0)
            return null;
        if (isBinary)
            text = Convert.ToHexString(raw!);
        return new DecodedCode(text, symbology.Value, isBinary);
    }

    /// <summary>
    /// ZXing.Net decodes ECI designators into <see cref="Result.Text"/>; byte-mode payloads without an ECI are decoded
    /// as UTF-8, with Latin-1 as the fallback for legacy codes. Anything that is still not text is shown as hex.
    /// </summary>
    private static (string Text, bool Binary) TextOf(byte[] raw)
    {
        try
        {
            var utf8 = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(raw);
            if (!IsBinary(utf8, raw))
                return (utf8, false);
        }
        catch (DecoderFallbackException)
        {
        }
        var latin1 = Encoding.Latin1.GetString(raw);
        if (!IsBinary(latin1, raw))
            return (latin1, false);
        return ("", true);
    }

    private static bool IsBinary(string text, byte[]? raw)
    {
        if (raw is null)
            return false;
        if (text.Contains('\uFFFD'))
            return true;
        return text.Any(c => char.IsControl(c) && c is not ('\t' or '\r' or '\n'));
    }

    private static void ScaleTo(IMagickImage<byte> image)
    {
        var scale = Math.Min(1, Math.Min((double)MaxSide / image.Width, (double)MaxSide / image.Height));
        scale = Math.Min(scale, Math.Sqrt((double)MaxPixels / ((double)image.Width * image.Height)));
        if (scale < 1)
            image.Resize((uint)Math.Max(1, Math.Round(image.Width * scale)),
                (uint)Math.Max(1, Math.Round(image.Height * scale)));
    }

    private static byte[] GrayBytes(IMagickImage<byte> image) => PixelBytes.Read(image, "Gray8") ?? [];

    private static byte[] Enhance(byte[] gray, int width, int height)
    {
        using var image = new MagickImage(gray, (uint)width, (uint)height, MagickFormat.Gray);
        image.AutoLevel();
        image.Sharpen();
        return PixelBytes.Read(image, "Gray8") ?? gray;
    }

    private static (byte[] Pixels, int Width, int Height) Enlarge(byte[] gray, int width, int height, int scale)
    {
        using var image = new MagickImage(gray, (uint)width, (uint)height, MagickFormat.Gray);
        image.FilterType = FilterType.Point;
        image.Resize((uint)(width * scale), (uint)(height * scale));
        return (PixelBytes.Read(image, "Gray8") ?? gray, width * scale, height * scale);
    }

    /// <summary>Upright, 90, 180 and 270 degrees, and inverted variants of each.</summary>
    private static IEnumerable<(byte[] Pixels, int Width, int Height)> Rotations(byte[] gray, int width, int height)
    {
        yield return (gray, width, height);
        yield return (Invert(gray), width, height);
        if (width == height)
            yield break;
        for (var turn = 1; turn <= 3; turn++)
        {
            var rotated = Rotate(gray, width, height, turn);
            yield return (rotated.Pixels, rotated.Width, rotated.Height);
            yield return (Invert(rotated.Pixels), rotated.Width, rotated.Height);
        }
    }

    private static byte[] Invert(byte[] gray)
    {
        var result = new byte[gray.Length];
        for (var i = 0; i < gray.Length; i++)
            result[i] = (byte)(255 - gray[i]);
        return result;
    }

    private static (byte[] Pixels, int Width, int Height) Rotate(byte[] gray, int width, int height, int turns)
    {
        var rotate = turns % 4;
        var dstWidth = rotate is 1 or 3 ? height : width;
        var dstHeight = rotate is 1 or 3 ? width : height;
        var result = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (nx, ny) = rotate switch
                {
                    1 => (height - 1 - y, x),
                    2 => (width - 1 - x, height - 1 - y),
                    _ => (y, width - 1 - x),
                };
                result[ny * dstWidth + nx] = gray[y * width + x];
            }
        }
        return (result, dstWidth, dstHeight);
    }
}
