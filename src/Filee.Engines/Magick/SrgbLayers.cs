// Laying sRGB layers (annotation marks, a watermark's logo) on a picture in the picture's own colours.

using ImageMagick;

namespace Filee.Engines.Magick;

internal static class SrgbLayers
{
    /// <summary>
    /// Makes a greyscale <paramref name="image"/> a colour one, so layers on it keep their colours: through its own
    /// grey profile when it has one, so its greys stay as they were seen. An RGB profile it has stays, as the picture
    /// is then read through it. Other pictures are left as they are.
    /// </summary>
    public static void MakeColour(IMagickImage<byte> image)
    {
        if (image.ColorSpace is not (ColorSpace.Gray or ColorSpace.LinearGray))
            return;
        var profile = image.GetColorProfile();
        if (profile?.ColorSpace is ColorSpace.Gray or ColorSpace.LinearGray)
        {
            image.TransformColorSpace(profile, ColorProfiles.SRGB);
            profile = null;
        }
        image.ColorSpace = ColorSpace.sRGB;
        image.ColorType = image.HasAlpha ? ColorType.TrueColorAlpha : ColorType.TrueColor;
        if (profile is not null && profile.ColorSpace == ColorSpace.sRGB && image.GetColorProfile() is null)
            image.SetProfile(profile);
    }

    /// <summary>
    /// The profile layers are brought into <paramref name="image"/>'s colours through: its own, when it is of the
    /// picture's colour space and isn't sRGB (a phone's Display P3, a print CMYK). Null when there is none.
    /// </summary>
    public static IColorProfile? Through(IMagickImage<byte> image) =>
        image.GetColorProfile() is { } profile && profile.ColorSpace == image.ColorSpace
        && profile.Description?.Contains("sRGB", StringComparison.OrdinalIgnoreCase) != true ? profile : null;

    /// <summary>
    /// Brings an sRGB <paramref name="layer"/> into the colours of a picture in <paramref name="space"/>: through
    /// <paramref name="through"/> (see <see cref="Through"/>) when there is one, else by formula. Copied channel by
    /// channel, red came out teal on CMYK, and too vivid where a viewer applies a wide-gamut profile.
    /// </summary>
    public static void ToPictureColours(IMagickImage<byte> layer, ColorSpace space, IColorProfile? through)
    {
        if (through is not null)
        {
            layer.RenderingIntent = RenderingIntent.Relative;
            layer.TransformColorSpace(ColorProfiles.SRGB, through);
        }
        else if (space != ColorSpace.sRGB)
        {
            layer.ColorSpace = space;
        }
    }
}
