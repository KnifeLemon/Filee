// RGB -> CMYK output for print (#1027): converts an RGB or grey picture into the selected CMYK ICC print profile
// (Coated FOGRA39, U.S. Web Coated (SWOP), the first profile installed on the computer or an ICC file of one's own)
// and leaves a picture that already is CMYK as it is, its ink values and embedded profile kept.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using ImageMagick;

namespace Filee.Engines.Magick;

internal static class CmykConversion
{
    /// <summary>True for a target format that can store CMYK (<see cref="ImageOptions.CmykTargets"/>).</summary>
    public static bool SupportsTarget(string targetFormat) => ImageOptions.CmykTargets.Contains(targetFormat);

    /// <summary>
    /// Converts <paramref name="image"/> to CMYK when <paramref name="options"/> ask for it; nothing for RGB. A CMYK
    /// picture keeps its ink values and its embedded profile. An RGB or grey picture is transformed through its own
    /// ICC profile (or sRGB when it has none) into the chosen CMYK profile, which the picture then carries.
    /// </summary>
    /// <exception cref="ConversionRefusedException">
    /// The target can't hold CMYK (error.cmyk_target), no installed profile was found for "auto"
    /// (error.cmyk_no_profile), the profile file is missing or can't be read (error.cmyk_profile_missing) or isn't a
    /// CMYK ICC profile (error.cmyk_profile_invalid).
    /// </exception>
    public static void Apply(IMagickImage<byte> image, ImageOptions options, string targetFormat)
    {
        if (options.ColorMode != ImageColorMode.Cmyk)
            return;
        if (!SupportsTarget(targetFormat))
            throw new ConversionRefusedException("error.cmyk_target", targetFormat.ToUpperInvariant());
        if (image.ColorSpace == ColorSpace.CMYK)
            return;

        var profile = options.CmykProfile;
        var target = Resolve(profile);
        image.RenderingIntent = RenderingIntent.Relative;

        // Grey becomes sRGB first (through its own grey profile when it has one), so the transform below has a colour
        // source profile and the greys keep their lightness.
        if (image.ColorSpace is ColorSpace.Gray or ColorSpace.LinearGray)
            SrgbLayers.MakeColour(image);

        var source = image.GetColorProfile();
        bool transformed;
        try
        {
            if (source is not null && IsRgbProfile(source))
            {
                transformed = image.TransformColorSpace(source, target);
            }
            else
            {
                // An RGB-colourspace picture without a profile, or a profile of another kind: read it as sRGB.
                if (source is not null)
                    image.RemoveProfile("icc");
                if (image.ColorSpace is ColorSpace.RGB or ColorSpace.scRGB)
                    image.ColorSpace = ColorSpace.sRGB;
                transformed = image.TransformColorSpace(ColorProfiles.SRGB, target);
            }
        }
        catch (MagickException)
        {
            throw new ConversionRefusedException("error.cmyk_profile_invalid", PrinterProfiles.FileNameFor(profile));
        }
        if (!transformed || image.ColorSpace != ColorSpace.CMYK)
            throw new ConversionRefusedException("error.cmyk_profile_invalid", PrinterProfiles.FileNameFor(profile));
    }

    private static bool IsRgbProfile(IColorProfile profile) => profile.ColorSpace is ColorSpace.sRGB or ColorSpace.RGB
        or ColorSpace.Adobe98 or ColorSpace.DisplayP3 or ColorSpace.ProPhoto or ColorSpace.scRGB;

    /// <summary>The chosen print profile: a built-in one from Magick.NET, or a CMYK ICC file read from disk.</summary>
    private static IColorProfile Resolve(string selection)
    {
        var choice = PrinterProfiles.Normalize(selection);
        if (choice.Equals(PrinterProfiles.Fogra39, StringComparison.OrdinalIgnoreCase))
            return ColorProfiles.CoatedFOGRA39;
        if (choice.Equals(PrinterProfiles.Swop, StringComparison.OrdinalIgnoreCase))
            return ColorProfiles.USWebCoatedSWOP;
        if (choice.Equals(PrinterProfiles.Auto, StringComparison.OrdinalIgnoreCase))
        {
            var installed = PrinterProfiles.AutomaticPath();
            if (installed is null)
                throw new ConversionRefusedException("error.cmyk_no_profile");
            return Read(installed, PrinterProfiles.FileNameFor(installed));
        }
        return Read(choice, PrinterProfiles.FileNameFor(choice));
    }

    private static IColorProfile Read(string path, string shown)
    {
        if (!PrinterProfiles.TryRead(path, out var data, out _, out var state) || data is null)
        {
            throw state is ProfileFileState.Invalid or ProfileFileState.NotCmyk
                ? new ConversionRefusedException("error.cmyk_profile_invalid", shown)
                : new ConversionRefusedException("error.cmyk_profile_missing", shown);
        }
        try
        {
            return new ColorProfile(data);
        }
        catch (Exception ex) when (ex is MagickException or ArgumentException)
        {
            throw new ConversionRefusedException("error.cmyk_profile_invalid", shown);
        }
    }
}
