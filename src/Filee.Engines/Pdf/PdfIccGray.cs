// How light the colours of an ICC profile with lookup tables are, for PdfGrayscale (press CMYK profiles, scanner and
// "preference" RGB profiles). Such a profile has a table for each rendering intent (AToB0 perceptual, AToB1
// colorimetric, AToB2 saturation, ICC.1 9.2); the one the PDF asks for is read (XpsIccTransform), else AToB0, and
// sampled once into a lattice of grays.
//
// The luminance of the profile's Lab or XYZ value is written through sRGB's curve, as PdfGray does, after black point
// compensation: a CMYK profile's black ink alone becomes 0, so black text stays black and isn't a press's dark gray,
// and bare paper is white. That holds for the absolute intent too: the paper's tint would gray the page.
//
// A profile of curves and a matrix (Adobe RGB, Display P3) has one look for every intent, its luminance through the two
// (PdfIccRgb). The colours of sRGB itself, and of a profile that is damaged or whose colour space isn't the one the PDF
// gives, are taken as device colours.

using System.Runtime.CompilerServices;
using Filee.Engines.Pdf.PostScript;
using Filee.Engines.Xps;
using PdfSharp.Pdf;

namespace Filee.Engines.Pdf;

/// <summary>The rendering intents of a PDF (ISO 32000-1 8.6.5.8).</summary>
internal enum PdfIntent
{
    RelativeColorimetric,
    AbsoluteColorimetric,
    Perceptual,
    Saturation,
}

/// <summary>The grays of an RGB or CMYK profile for one rendering intent.</summary>
internal sealed class PdfIccGray
{
    /// <summary>The largest profile read, and the profiles of one PDF read at most: colours in more are device colours.</summary>
    private const int MaxProfileBytes = 32 * 1024 * 1024, MaxProfiles = 64;

    /// <summary>Lattice points per channel.</summary>
    private const int RgbSteps = 33, CmykSteps = 17;

    /// <summary>What was read for each document: a null for sRGB or a profile that can't be read.</summary>
    private static readonly ConditionalWeakTable<PdfDocument, Dictionary<(PdfDictionary Profile, PdfIntent Intent), PdfIccGray?>> Known = [];

    private readonly int _channels, _steps;

    /// <summary>The gray (0–1) of each lattice point, the first channel varying slowest.</summary>
    private readonly float[] _grays;

    private PdfIccGray(int channels, int steps, float[] grays)
    {
        _channels = channels;
        _steps = steps;
        _grays = grays;
    }

    /// <summary>The intent <paramref name="name"/> names; an unknown one is relative colorimetric, as the standard asks.</summary>
    public static PdfIntent Intent(string? name) => name switch
    {
        "Perceptual" => PdfIntent.Perceptual,
        "Saturation" => PdfIntent.Saturation,
        "AbsoluteColorimetric" => PdfIntent.AbsoluteColorimetric,
        _ => PdfIntent.RelativeColorimetric,
    };

    /// <summary>The grays of an ICCBased space's <paramref name="profile"/> stream; null when its colours are taken as device colours.</summary>
    public static PdfIccGray? Of(PdfDictionary profile, int channels, PdfIntent intent)
    {
        if (profile.Owner is not { } document)
            return null;
        if (intent == PdfIntent.AbsoluteColorimetric)
            intent = PdfIntent.RelativeColorimetric; // the same table
        var known = Known.GetOrCreateValue(document);
        lock (known)
        {
            if (!known.TryGetValue((profile, intent), out var grays))
                known[(profile, intent)] = grays = known.Count < MaxProfiles ? Read(profile, channels, intent) : null;
            return grays;
        }
    }

    private static PdfIccGray? Read(PdfDictionary profile, int channels, PdfIntent intent)
    {
        byte[] icc;
        try
        {
            if (profile.Stream is null)
                return null;
            icc = PdfStreams.Decode(profile, MaxProfileBytes);
        }
        catch (InvalidDataException)
        {
            return null;
        }
        return Create(icc, channels, intent);
    }

    /// <summary>The grays of a profile of 3 (RGB) or 4 (CMYK) channels; null for sRGB and any other.</summary>
    internal static PdfIccGray? Create(byte[] icc, int channels, PdfIntent intent)
    {
        var tag = intent switch { PdfIntent.Perceptual => "A2B0", PdfIntent.Saturation => "A2B2", _ => "A2B1" };
        if (channels is not (3 or 4))
            return null;
        var lab = XpsIccTransform.Table(icc, channels == 3 ? "RGB " : "CMYK", channels, tag);
        var matrix = lab is null && channels == 3 ? PdfIccRgb.Create(icc) : null;
        if (lab is null && matrix is null)
            return null;
        double Luminance(ReadOnlySpan<float> values)
        {
            if (lab is null)
                return matrix!.Luminance(values[0], values[1], values[2]);
            var l = lab(values).L;
            return !double.IsFinite(l) ? 0 : l > 8 ? Math.Pow((l + 16) / 116, 3) : l * 27 / 24389;
        }
        var (white, black) = channels == 3 ? (1, Luminance([0, 0, 0])) : (Luminance([0, 0, 0, 0]), Luminance([0, 0, 0, 1]));
        if (white - black < 0.2)
            return null; // no profile of light on a screen or ink on paper

        var steps = channels == 3 ? RgbSteps : CmykSteps;
        var grays = new float[channels == 3 ? steps * steps * steps : steps * steps * steps * steps];
        Span<float> point = stackalloc float[channels];
        for (var i = 0; i < grays.Length; i++)
        {
            var rest = i;
            for (var c = channels - 1; c >= 0; c--)
            {
                point[c] = rest % steps / (float)(steps - 1);
                rest /= steps;
            }
            grays[i] = (float)PdfGray.Encode((Luminance(point) - black) / (white - black));
        }
        return new PdfIccGray(channels, steps, grays);
    }

    /// <summary>The gray of a colour (0–1 each), linear between the lattice points around it.</summary>
    public double Gray(ReadOnlySpan<double> components)
    {
        Span<int> low = stackalloc int[_channels];
        Span<double> part = stackalloc double[_channels];
        for (var c = 0; c < _channels; c++)
        {
            var value = c < components.Length && double.IsFinite(components[c]) ? Math.Clamp(components[c], 0, 1) : 0;
            var at = value * (_steps - 1);
            low[c] = Math.Min((int)at, _steps - 2);
            part[c] = at - low[c];
        }
        var gray = 0.0;
        for (var corner = 0; corner < 1 << _channels; corner++)
        {
            var (weight, index) = (1.0, 0);
            for (var c = 0; c < _channels; c++)
            {
                var high = corner >> c & 1;
                weight *= high == 1 ? part[c] : 1 - part[c];
                index = index * _steps + low[c] + high;
            }
            if (weight > 0)
                gray += weight * _grays[index];
        }
        return gray;
    }
}
