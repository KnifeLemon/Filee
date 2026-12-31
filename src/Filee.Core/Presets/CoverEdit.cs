// A cover change prepared once for an album and carried only by its conversion job.

using System.Text.Json.Serialization;

namespace Filee.Core.Presets;

/// <summary>A transient audio cover replacement or removal.</summary>
public sealed class CoverEdit
{
    /// <summary>Prepared image bytes, or null to remove every picture.</summary>
    [JsonIgnore]
    public byte[]? Bytes { get; init; }

    /// <summary>Image MIME type.</summary>
    public string MimeType { get; init; } = "image/jpeg";

    /// <summary>Prepared image width.</summary>
    public int Width { get; init; }

    /// <summary>Prepared image height.</summary>
    public int Height { get; init; }
}

/// <summary>Builds the same-format conversion used by the cover editor window.</summary>
public static class CoverArtTool
{
    /// <summary>Creates a queue conversion carrying the prepared picture or removal.</summary>
    public static Preset ConversionOf(Preset tool, CoverEdit edit, bool replaceOriginal)
    {
        var preset = tool.Clone();
        preset.Kind = PresetKind.Convert;
        preset.Tool = null;
        preset.SubPresetIds = [];
        preset.TargetFormat = BuiltInData.SameAsSource;
        preset.CoverEdit = edit;
        preset.Output.ReplaceOriginal = replaceOriginal;
        preset.Output.OnlyIfSmaller = false;
        return preset;
    }

    /// <summary>Reads the remembered replace-original preference.</summary>
    public static bool ReplacesOriginal(Preset tool) => tool.Output.ReplaceOriginal;

    /// <summary>Remembers the replace-original preference for the next opening.</summary>
    public static void Remember(Preset tool, bool replaceOriginal) => tool.Output.ReplaceOriginal = replaceOriginal;
}
