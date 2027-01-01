// The Filee that first reads each part of a shared preset.json (#1530): a field the allow-list (SharedPresetRules)
// gained, a format or an extension FormatRegistry gained, a tool it may share, a newer settings schema. An older Filee
// fails a preset.json that has any of them (field.unknown, preset.target_unknown, preset.tool_not_allowed,
// profile.extension_unknown, field.range on settingsSchema), so the gallery must not list it as installable there: the
// check's minVersion is the newest version a part needs. A field counts as soon as it is written, whatever its value,
// since an export writes every field (false and "" too). A field, format, extension or tool added to the app goes in
// here with the version it ships in; at a release, that version's settings schema joins Schemas and Next moves on.

using System.Text.Json;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Gallery;

/// <summary>The lowest Filee that can install a shared preset.json, from what it holds.</summary>
internal static class SharedPresetVersions
{
    /// <summary>The first Filee with the gallery: it reads everything not listed below.</summary>
    public const string First = "2.5.0";

    /// <summary>The Filee being made now, the one a settings schema newer than every released one comes with.</summary>
    public const string Next = "2.9.0";

    /// <summary>The newest settings schema each released Filee reads (settingsSchema's range there), oldest first.</summary>
    public static readonly IReadOnlyList<(string Version, int Schema)> Schemas = [(First, 94), ("2.6.0", 119), ("2.7.0", 141), ("2.8.0", 149)];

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
        ["presets[].media.turnUpright"] = "2.6.0",
        ["presets[].media.videoBitrateKbps"] = "2.6.0",
        ["presets[].media.constantBitrate"] = "2.6.0",
        ["presets[].media.translateCaptions"] = "2.6.0",
        ["presets[].media.keepOriginalCaptions"] = "2.6.0",
        ["presets[].output.browserSaveFolder"] = "2.6.0",
        ["presets[].media.clip.music.loop"] = "2.6.0",
        ["presets[].media.clip.music.songs"] = "2.7.0",
        ["presets[].media.clip.music.songs[].path"] = "2.7.0",
        ["presets[].media.clip.music.songs[].length"] = "2.7.0",
        ["presets[].media.dvd"] = "2.6.0",
        ["presets[].archive.isoVolumeLabel"] = "2.6.0",
        ["presets[].archive.askIsoVolumeLabel"] = "2.6.0",
        ["presets[].upscale.tileSize"] = "2.6.0",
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
        ["presets[].pdf.rasterize"] = "2.8.0",
        ["presets[].pdf.cleanUp"] = "2.8.0",
        ["presets[].media.frameSequence"] = "2.6.0",
        ["presets[].media.sequenceFrameRate"] = "2.6.0",
        ["presets[].media.pictureAudioVideo"] = Next,
        ["presets[].media.cropPosition"] = "2.7.0",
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
        ["presets[].media.readPictureSubtitles"] = "2.8.0",
        ["presets[].pdf.interleaveBacks"] = Next,
        ["presets[].pdf.headerLeft"] = Next,
        ["presets[].pdf.headerCenter"] = Next,
        ["presets[].pdf.headerRight"] = Next,
        ["presets[].pdf.footerLeft"] = Next,
        ["presets[].pdf.footerCenter"] = Next,
        ["presets[].pdf.footerRight"] = Next,
        ["presets[].media.hdrVideo"] = Next,
        ["presets[].model"] = Next,
        ["presets[].model.meshQuality"] = Next,
        ["presets[].model.fileUnit"] = Next,
        // The logo watermark (#2093).
        ["presets[].image.watermark"] = Next,
        ["presets[].image.watermark.logo"] = Next,
        ["presets[].image.watermark.logoName"] = Next,
        ["presets[].image.watermark.position"] = Next,
        ["presets[].image.watermark.size"] = Next,
        ["presets[].image.watermark.margin"] = Next,
        ["presets[].image.watermark.opacity"] = Next,
        ["presets[].image.watermark.colour"] = Next,
        ["presets[].action"] = Next,
    };

    /// <summary>Formats added after <see cref="First"/>, by id: a preset's target, or a donut's extension of theirs.</summary>
    public static readonly IReadOnlyDictionary<string, string> Formats = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["hgt"] = "2.6.0",
        ["blp"] = "2.6.0",
        ["xps"] = "2.7.0",
        ["oxps"] = "2.7.0",
        ["jef"] = "2.6.0",
        ["pes"] = "2.6.0",
        ["pal"] = "2.6.0",
        ["gpl"] = "2.6.0",
        ["act"] = "2.6.0",
        ["nex"] = "2.6.0",
        ["fasta"] = "2.6.0",
        ["phy"] = "2.6.0",
        ["tzst"] = "2.6.0",
        ["zst"] = "2.6.0",
        ["msix"] = "2.6.0",
        ["gma"] = "2.6.0",
        ["vpk"] = "2.6.0",
        ["bsp"] = "2.6.0",
        ["cue"] = "2.6.0",
        ["mdl"] = "2.6.0",
        ["smd"] = "2.6.0",
        ["wbk"] = "2.6.0",
        ["3ds"] = "2.6.0",
        ["step"] = Next,
        ["ppsm"] = "2.6.0",
        ["omv"] = "2.6.0",
        ["msi"] = "2.6.0",
        ["sup"] = "2.6.0",
        ["xlsb"] = "2.6.0",
        ["pst"] = "2.7.0",
        ["mol"] = "2.7.0",
        ["xmind"] = "2.7.0",
        ["cal"] = "2.7.0",
        ["mdb"] = "2.7.0",
        ["bak"] = "2.7.0",
        ["scel"] = "2.7.0",
        ["gpkg"] = "2.7.0",
        ["rtz"] = "2.7.0",
        ["ifo"] = "2.7.0",
        ["m3u8"] = "2.7.0",
        ["fcpxml"] = "2.7.0",
        ["fcp7xml"] = "2.7.0",
        ["mid"] = "2.7.0",
        ["musicxml"] = "2.7.0",
        ["mxl"] = Next,
        ["drawio"] = "2.7.0",
        ["ilbm"] = "2.8.0",
        ["dna"] = "2.8.0",
        ["gb"] = "2.8.0",
        ["aseprite"] = "2.8.0",
        ["dwfx"] = "2.8.0",
        ["ttc"] = "2.8.0",
        ["dpx"] = Next,
        ["y4m"] = Next,
        ["ivf"] = Next,
        ["nut"] = Next,
        ["ora"] = Next,
        ["excalidraw"] = Next,
        ["aup4"] = Next,
        ["ris"] = Next,
        ["sbv"] = Next,
        ["gsm"] = Next,
        ["bib"] = Next,
        ["idx"] = Next,
    };

    /// <summary>
    /// Formats written since a later Filee than the one that first read them (<see cref="First"/> or
    /// <see cref="Formats"/>): a preset's target only, which an older Filee fails (preset.target_unknown).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Targets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["dst"] = "2.8.0",
        ["jef"] = "2.8.0",
        ["pes"] = "2.8.0",
        ["mid"] = Next,
    };

    /// <summary>The first Filee that reads <c>odd</c>, <c>even</c> and <c>reverse</c> in a page range (#2298).</summary>
    public const string PageRangeWords = "2.7.0";

    /// <summary>The first Filee that makes booklets (<see cref="Presets.PdfSheetOrder.Booklet"/>, #2298).</summary>
    public const string BookletOrder = Next;

    /// <summary>The first Filee that reads the HAP video codecs (<see cref="Presets.VideoCodec.Hap"/>, …; #2331).</summary>
    public const string HapVideoCodec = "2.7.0";

    /// <summary>The first Filee that reads the <see cref="PdfCompression.Pages"/> compression level (#2405).</summary>
    public const string PagesCompression = Next;

    /// <summary>Extensions added after <see cref="First"/> to a format it already knew (a new format's come with it).</summary>
    public static readonly IReadOnlyDictionary<string, string> Extensions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["cxlog"] = "2.6.0",
        ["jsp"] = "2.6.0",
        ["ait"] = "2.6.0",
        ["skill"] = "2.6.0",
        ["jsx"] = "2.7.0",
        ["trp"] = "2.7.0",
        ["tsx"] = "2.8.0",
        ["vbs"] = Next,
        ["patch"] = Next,
        ["diff"] = Next,
        ["xsr"] = Next,
    };

    /// <summary>Tools added to <see cref="SharedPresetRules.Tools"/> after <see cref="First"/>, by name.</summary>
    public static readonly IReadOnlyDictionary<string, string> Tools = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Preset.CleanTool] = "2.7.0",
        [Preset.ShiftDatesTool] = "2.8.0",
        [Preset.CoverArtTool] = "2.9.0",
        [Preset.ReadCodeAction] = Next,
    };

    /// <summary>The first Filee that reads <see cref="PresetKind.Action"/> (an older one reads it as a group).</summary>
    public const string ActionKind = Next;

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
    /// settings schema, its presets' targets and tools and its donut's extensions.
    /// </summary>
    public static string Of(PresetBundle bundle, Version fields)
    {
        var needed = fields;
        if (bundle.SettingsSchema is { } schema)
            needed = Newest(needed, Schemas.FirstOrDefault(s => schema <= s.Schema).Version ?? Next);
        foreach (var preset in bundle.Presets)
        {
            needed = Newest(needed, Formats.GetValueOrDefault(preset.TargetFormat));
            needed = Newest(needed, Targets.GetValueOrDefault(preset.TargetFormat));
            // An older Filee reads "odd", "even" or "reverse" as every page (#2298)
            if (Conversion.PageRange.UsesWords(preset.Pdf.PageRange))
                needed = Newest(needed, PageRangeWords);
            // An older Filee puts a booklet's pages in reading order (#2298)
            if (preset.Pdf.SheetOrder == Presets.PdfSheetOrder.Booklet)
                needed = Newest(needed, BookletOrder);
            // An older Filee rejects the HAP video codec values (#2331)
            if (Presets.MediaCodecs.IsHap(preset.Media.VideoCodec))
                needed = Newest(needed, HapVideoCodec);
            // An older Filee rejects the "Pages" compression level (#2405)
            if (preset.Pdf.Compression == PdfCompression.Pages)
                needed = Newest(needed, PagesCompression);
            if (preset.Tool is { } tool)
                needed = Newest(needed, Tools.GetValueOrDefault(tool));
            if (preset.IsAction)
                needed = Newest(needed, ActionKind);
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
