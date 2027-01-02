// A toolbar profile decides which presets the donut shows for a given set of source files.

using System.Text.Json.Serialization;
using Filee.Core.Formats;
using Filee.Core.Presets;

namespace Filee.Core.Profiles;

/// <summary>
/// A donut toolbar layout for one family of source files (e.g. "Images" for jpg/png/...).
/// </summary>
public sealed class ToolbarProfile
{
    /// <summary>Maximum number of slices on one donut ring.</summary>
    public const int MaxSlices = 12;

    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];

    /// <summary>User-defined name. When empty, <see cref="NameKey"/> is localized instead.</summary>
    public string Name { get; set; } = "";

    public string? NameKey { get; set; }

    /// <summary>
    /// Source extensions (without dot). For a normal profile: the files it is used for. For a mixed-selection profile
    /// (<see cref="IsFallback"/>): the extensions a mixed selection must stay within ("every selected file is one
    /// of ..."); empty means any mixed selection.
    /// </summary>
    public List<string> Extensions { get; set; } = [];

    /// <summary>
    /// A "mixed files" profile: used when the dropped files span several profiles (or match none). Several may exist,
    /// each limited to its <see cref="Extensions"/>; one with no extensions takes every other mixed selection
    /// (see <see cref="ProfileSelector.Select"/>). The name is kept for compatibility with saved profiles.
    /// </summary>
    public bool IsFallback { get; set; }

    /// <summary>Preset ids in donut order, clockwise starting at 12 o'clock.</summary>
    public List<string> PresetIds { get; set; } = [];

    /// <summary>
    /// Preset ids of the back face, which Tab flips the open donut to: less common conversions and tools, in the same
    /// order and up to the same <see cref="MaxSlices"/> as <see cref="PresetIds"/>. Empty: the donut doesn't flip.
    /// Null only as read from a file without back faces (a Filee from before settings schema 30, or one that saved
    /// the library since): loading gives a built-in donut its default back face then, and any other none.
    /// </summary>
    public List<string>? BackPresetIds { get; set; }

    /// <summary>What its slices show where their preset doesn't say (<see cref="Preset.Show"/>). Null: Auto.</summary>
    [JsonConverter(typeof(LabelShowJsonConverter))]
    public LabelShow? LabelShow { get; set; }

    /// <summary>
    /// How large its slices' names and icons are, from <see cref="MinLabelScale"/> to <see cref="MaxLabelScale"/> in
    /// steps of <see cref="LabelScaleStep"/>: 1 is 13 px names on a donut of the default size. They also grow and
    /// shrink with the donut.
    /// </summary>
    public double LabelScale { get; set; } = 1;

    public const double MinLabelScale = 0.8, MaxLabelScale = 1.6, LabelScaleStep = 0.05;

    /// <summary>
    /// <paramref name="scale"/> within the allowed range, on a step; 1 for a value that isn't a number.
    /// </summary>
    public static double ClampLabelScale(double scale) =>
        double.IsFinite(scale)
            ? Math.Round(Math.Round(Math.Clamp(scale, MinLabelScale, MaxLabelScale) / LabelScaleStep) * LabelScaleStep, 2)
            : 1;

    /// <summary>Returns true if the extension (with or without dot) belongs to this profile.</summary>
    public bool Matches(string extension) =>
        Extensions.Contains(extension.TrimStart('.'), StringComparer.OrdinalIgnoreCase);

    public ToolbarProfile Clone() => new()
    {
        Id = Id,
        Name = Name,
        NameKey = NameKey,
        Extensions = [.. Extensions],
        IsFallback = IsFallback,
        PresetIds = [.. PresetIds],
        BackPresetIds = BackPresetIds is null ? null : [.. BackPresetIds],
        LabelShow = LabelShow,
        LabelScale = LabelScale,
    };
}

/// <summary>Chooses the profile for a set of dropped files.</summary>
public static class ProfileSelector
{
    /// <summary>
    /// Picks the profile for the given files, in this order:
    /// <list type="number">
    /// <item>the first normal profile that has every file's extension;</item>
    /// <item>otherwise the first mixed-selection profile (list order) whose extensions include every file's;</item>
    /// <item>otherwise the catch-all (see <see cref="CatchAll"/>).</item>
    /// </list>
    /// </summary>
    public static ToolbarProfile? Select(IReadOnlyList<ToolbarProfile> profiles, IEnumerable<string> filePaths)
    {
        var files = filePaths.ToList();
        var extensions = files
            .Select(FormatRegistry.ExtensionOf)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (extensions.Count > 0)
        {
            // Shared extensions (.dat, .jpx, .pcd, .spx, .tap, .exp, .max, ...) are checked by content so a
            // non-embroidery file never opens the embroidery donut, mixed drops still fall back to the mixed profile,
            // and a user's own profile claiming an extension always wins in list order. Installer programs (.exe)
            // open the archives donut; other programs and libraries keep opening the images donut for their icon.
            var checkedFiles = files
                .Select(p =>
                {
                    var ext = FormatRegistry.ExtensionOf(p);
                    var shared = EmbroiderySniff.IsSharedExtension(ext);
                    var detected = (shared || ext.Equals("exe", StringComparison.OrdinalIgnoreCase)) && DetectFormats([p]) is [{ } format]
                        ? format.Id : null;
                    var isEmbroidery = detected is not null && FormatRegistry.IsEmbroidery(detected);
                    var unlistedEmbroidery = detected is "emb-dat" or "emb-jpx" or "emb-pcd" or "emb-spx" or "emb-tap";
                    var isInstaller = detected == FormatRegistry.Installer;
                    return (Ext: ext, Shared: shared, IsEmbroidery: isEmbroidery, UnlistedEmbroidery: unlistedEmbroidery, IsInstaller: isInstaller);
                })
                .ToList();

            bool ProfileMatches(ToolbarProfile p) => checkedFiles.All(f =>
                f.IsInstaller ? p.Id == "archives" || (p.Id != "images" && p.Matches(f.Ext))
                : !f.Shared ? p.Matches(f.Ext)
                : f.IsEmbroidery ? p.Matches(f.Ext) || (f.UnlistedEmbroidery && !p.IsFallback && p.Id == "embroidery")
                : p.Id != "embroidery" && p.Matches(f.Ext));

            var match = profiles.FirstOrDefault(p => !p.IsFallback && ProfileMatches(p))
                        ?? profiles.FirstOrDefault(p => p.IsFallback && p.Extensions.Count > 0 && extensions.All(p.Matches));
            if (match is not null)
                return match;
        }

        return CatchAll(profiles);
    }

    /// <summary>
    /// The profile used for selections no other profile takes: the first mixed-selection profile with no extensions.
    /// If the user limited every mixed profile to some extensions, the first mixed profile is still better than an
    /// unrelated single-type donut; the first profile is the last resort (no mixed profile at all).
    /// </summary>
    public static ToolbarProfile? CatchAll(IReadOnlyList<ToolbarProfile> profiles) =>
        profiles.FirstOrDefault(p => p.IsFallback && p.Extensions.Count == 0)
        ?? profiles.FirstOrDefault(p => p.IsFallback)
        ?? profiles.FirstOrDefault();

    /// <summary>Formats of the given files that Filee recognises.</summary>
    public static IReadOnlyList<FileFormat> DetectFormats(IEnumerable<string> filePaths) =>
        filePaths.Select(FormatRegistry.Detect).OfType<FileFormat>().Distinct().ToList();
}
