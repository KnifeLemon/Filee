// The Filee that first reads each part of a shared preset.json (#1530): a field the allow-list (SharedPresetRules)
// gained, a format or an extension FormatRegistry gained, a newer settings schema. An older Filee fails a preset.json
// that has any of them (field.unknown, preset.target_unknown, profile.extension_unknown, field.range on settingsSchema),
// so the gallery must not list it as installable there: the check's minVersion is the newest version a part needs.
// A field counts as soon as it is written, whatever its value, since an export writes every field (false and "" too).
// A field, format or extension added to the app goes in here with the version it ships in; at a release, that version's
// settings schema joins Schemas and Next moves on. Juanvert removed whole feature areas (media, archives, CAD, data,
// models, music, video and the like): their fields, formats and extensions are not listed, because the check refuses
// a preset.json that carries them (field.left_out, preset.target_unknown, profile.extension_unknown) before any
// version is derived from it.

using System.Text.Json;
using Filee.Core.Formats;
using Filee.Core.Settings;

namespace Filee.Core.Gallery;

/// <summary>The lowest Filee that can install a shared preset.json, from what it holds.</summary>
internal static class SharedPresetVersions
{
    /// <summary>The first Filee with the gallery: it reads everything not listed below.</summary>
    public const string First = "2.5.0";

    /// <summary>The Filee being made now, the one a settings schema newer than every released one comes with.</summary>
    public const string Next = "2.8.0";

    /// <summary>The newest settings schema each released Filee reads (settingsSchema's range there), oldest first.</summary>
    public static readonly IReadOnlyList<(string Version, int Schema)> Schemas = [(First, 94), ("2.6.0", 119), ("2.7.0", 141)];

    /// <summary>
    /// Fields added to the allow-list after <see cref="First"/>, by their path in preset.json (as
    /// <see cref="SharedPresetRules.Paths"/> gives them for <see cref="SharedPresetRules.BundleFields"/>).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Fields = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["presets[].image.rasterColours"] = "2.6.0",
        ["presets[].image.rasterBands"] = "2.6.0",
        ["presets[].image.cleanScan"] = "2.6.0",
        ["presets[].image.resizeFilter"] = "2.6.0",
        ["presets[].image.frame"] = "2.6.0",
        ["presets[].image.frameCaption"] = "2.6.0",
        ["presets[].image.frameVideo"] = "2.6.0",
        ["presets[].output.browserSaveFolder"] = "2.6.0",
        ["presets[].document.mergedCells"] = "2.6.0",
        // "Clean": the release after 2.6.0 (2.6.0 is frozen).
        ["presets[].image.targetSizeBytes"] = "2.7.0",
        ["presets[].clean"] = "2.7.0",
        ["presets[].clean.mode"] = "2.7.0",
        ["presets[].clean.style"] = "2.7.0",
        ["presets[].clean.disabledDetectors"] = "2.7.0",
        ["presets[].clean.targetSize"] = "2.7.0",
        ["presets[].pdf.jpegAboveWidth"] = "2.6.0",
        ["presets[].pdf.insertBlankPageBetweenFiles"] = "2.7.0",
        ["presets[].pdf.flatten"] = "2.7.0",
        ["presets[].pdf.splitRanges"] = "2.7.0",
        ["presets[].image.raw"] = "2.7.0",
        ["presets[].image.raw.picture"] = "2.7.0",
        ["presets[].image.raw.whiteBalance"] = "2.7.0",
        ["presets[].image.raw.temperature"] = "2.7.0",
        ["presets[].image.raw.tint"] = "2.7.0",
        ["presets[].image.raw.exposure"] = "2.7.0",
        ["presets[].image.raw.contrast"] = "2.7.0",
        ["presets[].image.raw.highlights"] = "2.7.0",
        ["presets[].image.raw.shadows"] = "2.7.0",
        ["presets[].image.raw.whites"] = "2.7.0",
        ["presets[].image.raw.blacks"] = "2.7.0",
        ["presets[].image.raw.saturation"] = "2.7.0",
        ["presets[].image.raw.sharpening"] = "2.7.0",
        ["presets[].image.raw.noiseReduction"] = "2.7.0",
        ["presets[].image.raw.demosaic"] = "2.7.0",
        ["presets[].image.adjustEachRaw"] = "2.7.0",
        ["presets[].trace.limitPathCommands"] = "2.7.0",
        ["presets[].pdf.editableSlides"] = "2.7.0",
        // Juanvert Fase 3 ("Hapus Background AI", RMBG-1.4): ships with Next, so a preset.json that
        // carries the field at all (an export always writes it) needs that version, not 2.5.0-2.7.0,
        // which would refuse it as field.unknown.
        ["presets[].image.removeBackgroundAi"] = "2.8.0",
    };

    /// <summary>Formats added after <see cref="First"/>, by id: a preset's target, or a donut's extension of theirs.</summary>
    public static readonly IReadOnlyDictionary<string, string> Formats = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["hgt"] = "2.6.0",
        ["blp"] = "2.6.0",
        ["xps"] = "2.7.0",
        ["oxps"] = "2.7.0",
        ["wbk"] = "2.6.0",
        ["ppsm"] = "2.6.0",
        ["omv"] = "2.6.0",
        ["xlsb"] = "2.6.0",
        ["pst"] = "2.7.0",
        ["cal"] = "2.7.0",
        ["bak"] = "2.7.0",
        ["ilbm"] = "2.8.0",
    };

    /// <summary>The first Filee that reads <c>odd</c>, <c>even</c> and <c>reverse</c> in a page range (#2298).</summary>
    public const string PageRangeWords = "2.7.0";

    /// <summary>The first Filee that reads the HAP video codecs (<see cref="Presets.VideoCodec.Hap"/>, …; #2331).</summary>
    public const string HapVideoCodec = "2.7.0";

    /// <summary>Extensions added after <see cref="First"/> to a format it already knew (a new format's come with it).</summary>
    public static readonly IReadOnlyDictionary<string, string> Extensions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["cxlog"] = "2.6.0",
        ["jsp"] = "2.6.0",
        ["ait"] = "2.6.0",
        ["jsx"] = "2.7.0",
        ["tsx"] = "2.8.0",
    };

    /// <summary>The first Filee that knows every field written in <paramref name="root"/>, a preset.json that passed the allow-list.</summary>
    public static Version OfFields(JsonElement root)
    {
        var needed = new Version(First);
        Walk(root, "");
        return needed;

        void Walk(JsonElement value, string path)
        {
            if (value.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in value.EnumerateArray())
                    Walk(item, path + "[]");
            }
            else if (value.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in value.EnumerateObject())
                {
                    var at = path.Length == 0 ? property.Name : $"{path}.{property.Name}";
                    needed = Newest(needed, Fields.GetValueOrDefault(at));
                    Walk(property.Value, at);
                }
            }
        }
    }

    /// <summary>
    /// The first Filee that installs <paramref name="bundle"/>: <paramref name="fields"/> (<see cref="OfFields"/>), its
    /// settings schema, its presets' targets and its donut's extensions.
    /// </summary>
    public static string Of(PresetBundle bundle, Version fields)
    {
        var needed = fields;
        if (bundle.SettingsSchema is { } schema)
            needed = Newest(needed, Schemas.FirstOrDefault(s => schema <= s.Schema).Version ?? Next);
        foreach (var preset in bundle.Presets)
        {
            needed = Newest(needed, Formats.GetValueOrDefault(preset.TargetFormat));
            // An older Filee reads "odd", "even" or "reverse" as every page (#2298)
            if (Conversion.PageRange.UsesWords(preset.Pdf.PageRange))
                needed = Newest(needed, PageRangeWords);
        }
        foreach (var extension in bundle.Profiles.SelectMany(p => p.Extensions))
        {
            needed = Newest(needed, Extensions.GetValueOrDefault(extension));
            if (FormatRegistry.FindByExtension(extension) is { } format)
                needed = Newest(needed, Formats.GetValueOrDefault(format.Id));
        }
        return needed.ToString(3);
    }

    private static Version Newest(Version needed, string? version) =>
        version is not null && Version.Parse(version) is var other && other > needed ? other : needed;
}
