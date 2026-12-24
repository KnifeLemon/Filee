// "Watermark" runs as an ordinary conversion once its window has the options: the tool preset becomes a conversion
// in the picture's own format with ImageOptions.Watermark applied. The last options are kept in the tool preset.

namespace Filee.Core.Presets;

public static class WatermarkTool
{
    public static ImageWatermarkOptions DefaultOptions => new();

    public static ImageWatermarkOptions OptionsOf(Preset tool) =>
        (tool.Image.WatermarkLook ?? DefaultOptions).Clamped();

    public static Preset ConversionOf(Preset tool, string targetFormat, ImageWatermarkOptions options)
    {
        var preset = tool.Clone();
        preset.Kind = PresetKind.Convert;
        preset.Tool = null;
        preset.SubPresetIds = [];
        preset.TargetFormat = targetFormat;
        preset.Image.Watermark = options.Clamped();
        preset.Image.WatermarkLook = null;
        preset.Output.OnlyIfSmaller = false;
        return preset;
    }

    public static void Remember(Preset tool, ImageWatermarkOptions options)
    {
        tool.Image.WatermarkLook = options.Clamped();
    }
}
