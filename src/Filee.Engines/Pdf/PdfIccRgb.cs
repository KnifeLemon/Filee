// RGB ICC profiles of three curves and a matrix (Adobe RGB, Display P3, ProPhoto RGB …; ICC.1 F.3) as sRGB, for what
// PdfPig gives in the profile's own RGB: its colour of an ICCBased space is the space's Alternate, DeviceRGB, and so is
// that of the Indexed, Separation, DeviceN and Pattern spaces over one. The recorder (PdfSlideDrawing) finds the
// profile of a colour space from the PDF's own objects and notes it for PdfPig's (Attach / Of).
//
// Curves → matrix → D50 XYZ → sRGB, colours outside sRGB cut off channel by channel (relative colorimetric, as PDFium
// shows them). A profile that is sRGB itself, damaged, or made of tables instead gives null: its colours stay as they are.

using System.Runtime.CompilerServices;
using Filee.Engines.Xps;
using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Graphics.Colors;
using UglyToad.PdfPig.Tokenization.Scanner;
using UglyToad.PdfPig.Tokens;

namespace Filee.Engines.Pdf;

/// <summary>From an RGB profile's colours to sRGB (see the top).</summary>
internal sealed class PdfIccRgb
{
    /// <summary>The largest profile read, and the profiles of one PDF read at most: colours in more are taken as sRGB.</summary>
    private const int MaxProfileBytes = 4 * 1024 * 1024, MaxProfiles = 64;

    /// <summary>Colour spaces inside each other looked into at most.</summary>
    private const int MaxNesting = 8;

    /// <summary>How far (of 255) a profile may lie from sRGB and still be it.</summary>
    private const double SameTolerance = 1.5;

    /// <summary>Entries of the table linear light is written through sRGB's curve with, for pictures.</summary>
    private const int EncodeSteps = 1 << 14;

    /// <summary>The JPEG quality of a photo written again in sRGB.</summary>
    internal const int JpegQuality = 95;

    /// <summary>D50 XYZ → linear sRGB (Bradford-adapted).</summary>
    private static readonly double[] FromXyz = [3.1338561, -1.6168667, -0.4906146, -0.9787684, 1.9161415, 0.0334540, 0.0719453, -0.2289914, 1.4052427];

    private static readonly Lazy<byte[]> Encoded = new(() => [.. Enumerable.Range(0, EncodeSteps + 1).Select(i => PdfShadings.Byte(PdfGray.Encode(i / (double)EncodeSteps)))]);

    private static readonly ConditionalWeakTable<IPdfTokenScanner, Dictionary<IndirectReference, PdfIccRgb?>> Known = [];
    private static readonly ConditionalWeakTable<ColorSpaceDetails, PdfIccRgb> Spaces = [];

    private readonly Func<double, double>[] _curves;
    private readonly double[] _toXyz;
    private readonly double[] _toRgb = new double[9];

    private PdfIccRgb(Func<double, double>[] curves, double[] toXyz)
    {
        (_curves, _toXyz) = (curves, toXyz);
        for (var i = 0; i < 9; i++)
            _toRgb[i] = Enumerable.Range(0, 3).Sum(k => FromXyz[i / 3 * 3 + k] * toXyz[k * 3 + i % 3]);
    }

    /// <summary>The profile <paramref name="icc"/>; null when its colours are taken as they are.</summary>
    public static PdfIccRgb? Create(byte[] icc)
    {
        if (XpsIccTransform.Matrix(icc) is not var (curves, toXyz))
            return null;
        var profile = new PdfIccRgb(curves, toXyz);
        for (var i = 0; i < 125; i++)
        {
            var (r, g, b) = (i / 25 / 4.0, i / 5 % 5 / 4.0, i % 5 / 4.0);
            var (x, y, z) = profile.Convert(r, g, b);
            if (Math.Max(Math.Abs(x - r), Math.Max(Math.Abs(y - g), Math.Abs(z - b))) * 255 > SameTolerance)
                return profile;
        }
        return null;
    }

    /// <summary>The sRGB colour (0–1 each) of the profile's.</summary>
    public (double R, double G, double B) Convert(double r, double g, double b)
    {
        var (x, y, z) = Linear(r, g, b);
        double Srgb(int row) => PdfGray.Encode(Math.Clamp(_toRgb[row] * x + _toRgb[row + 1] * y + _toRgb[row + 2] * z, 0, 1));
        return (Srgb(0), Srgb(3), Srgb(6));
    }

    public SKColor Convert(SKColor color)
    {
        var (r, g, b) = Convert(color.Red / 255.0, color.Green / 255.0, color.Blue / 255.0);
        return new SKColor(PdfShadings.Byte(r), PdfShadings.Byte(g), PdfShadings.Byte(b), color.Alpha);
    }

    /// <summary>The luminance (Y, 0–1) of the profile's colour.</summary>
    public double Luminance(double r, double g, double b)
    {
        var (x, y, z) = Linear(r, g, b);
        return Math.Clamp(_toXyz[3] * x + _toXyz[4] * y + _toXyz[5] * z, 0, 1);
    }

    private (double R, double G, double B) Linear(double r, double g, double b)
    {
        double Light(int channel, double value) => _curves[channel](double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0) is var light && double.IsFinite(light) ? light : 0;
        return (Light(0, r), Light(1, g), Light(2, b));
    }

    /// <summary>The picture <paramref name="source"/>, whose pixels are the profile's, in sRGB.</summary>
    public SKBitmap Convert(SKBitmap source)
    {
        // Its samples as they are: a profile inside the picture's own file doesn't count in a PDF.
        var bitmap = new SKBitmap(new SKImageInfo(source.Width, source.Height, SKColorType.Rgba8888, source.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Unpremul));
        using (var pixmap = source.PeekPixels())
            pixmap.WithColorSpace(null).ReadPixels(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes, 0, 0);
        var light = new float[3][];
        for (var c = 0; c < 3; c++)
            light[c] = [.. Enumerable.Range(0, 256).Select(i => Linear(i / 255.0, i / 255.0, i / 255.0) is var l && c == 0 ? (float)l.R : c == 1 ? (float)l.G : (float)l.B)];
        var m = Array.ConvertAll(_toRgb, v => (float)v);
        var encoded = Encoded.Value;
        var pixels = bitmap.GetPixelSpan();
        for (var i = 0; i + 3 < pixels.Length; i += 4)
        {
            var (r, g, b) = (light[0][pixels[i]], light[1][pixels[i + 1]], light[2][pixels[i + 2]]);
            pixels[i] = encoded[(int)(Math.Clamp(m[0] * r + m[1] * g + m[2] * b, 0, 1) * EncodeSteps + 0.5f)];
            pixels[i + 1] = encoded[(int)(Math.Clamp(m[3] * r + m[4] * g + m[5] * b, 0, 1) * EncodeSteps + 0.5f)];
            pixels[i + 2] = encoded[(int)(Math.Clamp(m[6] * r + m[7] * g + m[8] * b, 0, 1) * EncodeSteps + 0.5f)];
        }
        return bitmap;
    }

    // ───────────────────────── Colour spaces ─────────────────────────

    /// <summary>The profile noted for PdfPig's <paramref name="space"/>; null for none.</summary>
    public static PdfIccRgb? Of(ColorSpaceDetails? space) => space is not null && Spaces.TryGetValue(space, out var profile) ? profile : null;

    /// <summary>
    /// Notes the profile the colours of <paramref name="space"/> are in, which the PDF writes as <paramref name="token"/>
    /// (a name of the resources or an array), and returns it; null for none.
    /// </summary>
    public static PdfIccRgb? Attach(ColorSpaceDetails? space, IToken? token, IPdfTokenScanner scanner, ILookupFilterProvider filters, IResourceStore resources)
    {
        // PdfPig shares the device spaces' objects between documents.
        if (space is null or { Type: ColorSpace.DeviceGray or ColorSpace.DeviceRGB or ColorSpace.DeviceCMYK })
            return null;
        if (Of(space) is { } known)
            return known;
        if (Find(token, scanner, filters, resources) is { } profile)
            Spaces.AddOrUpdate(space, profile);
        return Of(space);
    }

    private static PdfIccRgb? Find(IToken? token, IPdfTokenScanner scanner, ILookupFilterProvider filters, IResourceStore resources)
    {
        for (var depth = 0; depth < MaxNesting; depth++)
        {
            switch (Resolved(token, scanner))
            {
                case NameToken name when depth == 0 && resources.TryGetNamedColorSpace(name, out var named):
                    token = named.Data;
                    break;
                case ArrayToken { Data: [var kind, var second, ..] } array:
                    switch ((Resolved(kind, scanner) as NameToken)?.Data)
                    {
                        case "ICCBased":
                            return second is IndirectReferenceToken { Data: var reference } ? Read(reference, scanner, filters) : null;
                        case "Indexed" or "I" or "Pattern":
                            token = second;
                            break;
                        case "Separation" or "DeviceN" when array.Length > 2:
                            token = array.Data[2];
                            break;
                        default:
                            return null;
                    }
                    break;
                default:
                    return null;
            }
        }
        return null;
    }

    private static IToken? Resolved(IToken? token, IPdfTokenScanner scanner) => token is IndirectReferenceToken reference ? scanner.Get(reference.Data)?.Data : token;

    private static PdfIccRgb? Read(IndirectReference reference, IPdfTokenScanner scanner, ILookupFilterProvider filters)
    {
        var known = Known.GetOrCreateValue(scanner);
        lock (known)
        {
            if (known.TryGetValue(reference, out var profile))
                return profile;
            if (known.Count >= MaxProfiles)
                return null;
            try
            {
                // Another Alternate than DeviceRGB: PdfPig's colour isn't in the profile's numbers.
                if (scanner.Get(reference)?.Data is StreamToken { StreamDictionary: var dictionary } stream && stream.Data.Length <= MaxProfileBytes
                    && dictionary.TryGet(NameToken.N, scanner, out NumericToken? n) && n.Int == 3
                    && (!dictionary.TryGet(NameToken.Alternate, scanner, out IToken? alternate) || alternate is NameToken { Data: "DeviceRGB" })
                    && stream.Decode(filters, scanner) is { Length: <= MaxProfileBytes } icc)
                    profile = Create(icc.ToArray());
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                // A damaged stream: its colours are taken as they are.
            }
            return known[reference] = profile;
        }
    }
}
