// What a signature is once it has been created: a filled outline in one colour, or a picture with a transparent
// background, and where it goes on a page.

using System.Globalization;

namespace Filee.Engines.Pdf.Signing;

/// <summary>An opaque ink colour.</summary>
public readonly record struct InkColor(byte R, byte G, byte B)
{
    /// <summary>The blue of a ballpoint pen, so a signature stands out from the printed text.</summary>
    public static readonly InkColor Blue = new(0x1B, 0x3F, 0xB5);
    public static readonly InkColor Black = new(0, 0, 0);

    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    /// <exception cref="FormatException">The text is not <c>#RRGGBB</c>.</exception>
    public static InkColor FromHex(string hex)
    {
        if (hex.Length != 7 || hex[0] != '#')
            throw new FormatException("Expected #RRGGBB.");
        var value = int.Parse(hex.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        return new((byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }
}

/// <summary>A signature ready to be placed. Sizes are its own units; only the ratio matters.</summary>
public abstract record SignatureArt(double Width, double Height)
{
    /// <summary>The same signature in another colour.</summary>
    public abstract SignatureArt WithInk(InkColor ink);
}

/// <summary>A filled outline (drawn or typed), with its top left corner at (0, 0). Written to the PDF as curves.</summary>
public sealed record VectorSignature(string PathData, string Ink, double Width, double Height) : SignatureArt(Width, Height)
{
    public override SignatureArt WithInk(InkColor ink) => this with { Ink = ink.ToHex() };

    /// <summary>Moves the path to the origin and measures it. Returns null for an empty path.</summary>
    public static VectorSignature? FromPath(SignaturePath path, InkColor ink)
    {
        var bounds = path.Bounds();
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return null;
        var moved = path.Map(p => new(p.X - bounds.X, p.Y - bounds.Y));
        return new(moved.ToSvg(), ink.ToHex(), bounds.Width, bounds.Height);
    }
}

/// <summary>A PNG picture of the ink taken from a photo, with a transparent background. A picture that keeps its own
/// colours has no ink to change: it is drawn as it was photographed.</summary>
public sealed record RasterSignature(byte[] Png, double Width, double Height, string? Ink = null, bool OwnColors = false)
    : SignatureArt(Width, Height)
{
    public override SignatureArt WithInk(InkColor ink) =>
        OwnColors ? this : this with { Png = PhotoSignature.Recolor(Png, ink), Ink = ink.ToHex() };
}

/// <summary>
/// A signature placed on a page. <paramref name="Bounds"/> is in fractions (0 to 1) of the page as it is shown, from
/// its top left corner, so it does not depend on the size the page was previewed at, nor on its /Rotate or crop box.
/// </summary>
public sealed record PlacedSignature(int PageIndex, RectD Bounds, SignatureArt Art);
