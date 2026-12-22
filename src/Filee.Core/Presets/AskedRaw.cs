// "Adjust each picture before converting" (#1551): which drops open the "Develop RAW" window, and the preset as it runs
// for one RAW once its settings are chosen there.

using Filee.Core.Formats;

namespace Filee.Core.Presets;

public static class AskedRaw
{
    /// <summary>
    /// The preset develops camera RAW files into pictures and asks for each one's settings
    /// (<see cref="ImageOptions.AdjustEachRaw"/>). A preset that makes one file of all of them (a multi-page TIFF,
    /// joined pictures) doesn't: each picture adjusted would be converted on its own, a file of its own.
    /// </summary>
    public static bool Asks(Preset preset) =>
        !preset.IsGroup && preset.DevelopsRaw && preset.Image.AdjustEachRaw && !AskedLocation.MakesOneResult(preset, 2);

    /// <summary>True for a camera RAW file among the dropped files.</summary>
    public static bool IsRaw(string path) => FormatRegistry.Detect(path)?.Id == "raw";

    /// <summary>
    /// The preset as it runs with <paramref name="options"/>, without asking again. A copy; the saved preset and
    /// <paramref name="options"/> are left alone.
    /// </summary>
    public static Preset Apply(Preset preset, RawDevelopOptions options)
    {
        var copy = preset.Clone();
        copy.Image.Raw = options.Clone();
        copy.Image.AdjustEachRaw = false;
        return copy;
    }
}
