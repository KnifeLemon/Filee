// The app settings an Export file may carry next to the presets and toolbars (Settings → General → Export…, Import…, #issue).
//
// A class of its own with only the fields below, not AppSettings: a setting added to AppSettings later stays out of
// the file until somebody adds it here on purpose. Left out on purpose: everything tied to one PC (window places,
// folders, proxy, AI server, engine locations, Whisper's extra arguments), what a file from someone else must not
// decide (Browser drops, Start with system, the context menu entry, default save locations), UI scale (it depends on
// the screen) and what the app keeps for itself (update and first-run state, counters).
//
// Every field may be missing, which on import means "leave this one as it is": a file from a Filee that knew fewer
// settings, or one edited by hand, changes only what it names.

using System.Text.RegularExpressions;
using Filee.Core.Formats;
using Filee.Core.Gallery;

namespace Filee.Core.Settings;

/// <summary>The parts of a bundle file: the presets and toolbars, and the app settings.</summary>
[Flags]
public enum BundleParts
{
    None = 0,
    Library = 1,
    Settings = 2,
    All = Library | Settings,
}

/// <summary>The theme fields an export carries.</summary>
public sealed class BundleTheme
{
    public ThemeStyle? Style { get; set; }
    public ThemeMode? Mode { get; set; }

    /// <summary>The accent colour as <c>#RRGGBB</c>; travels with <see cref="PresetKey"/>, which says whether it came from a preset.</summary>
    public string? Accent { get; set; }

    public string? PresetKey { get; set; }
    public double? CornerRadius { get; set; }
    public bool? UseSystemFont { get; set; }
    public ProgressRingStyle? ProgressRing { get; set; }
    public int? ProgressRingSeconds { get; set; }
}

/// <summary>The donut fields an export carries: its look, the flip key and the wheel switch.</summary>
public sealed class BundleDonut
{
    public double? OuterRadius { get; set; }
    public double? HoleRatio { get; set; }
    public double? Opacity { get; set; }
    public bool? ShowCaptions { get; set; }
    public double? GroupRingSize { get; set; }
    public double? GroupRingSpread { get; set; }
    public string? FlipKey { get; set; }
    public bool? FlipWithWheel { get; set; }
}

/// <summary>
/// The app settings of a bundle (<see cref="PresetBundle.Settings"/>). On import the theme, donut look, shortcuts and
/// gestures, language, engine priority and turned-off fields <b>replace</b> the ones here; the excluded apps are
/// <b>added</b> to the ones already there.
/// </summary>
public sealed partial class BundleSettings
{
    /// <summary>At most this many gestures are read from a file (Settings → Shortcuts has far fewer).</summary>
    public const int MaxTriggers = 32;

    private const int MaxListItems = 200;

    public BundleTheme? Theme { get; set; }
    public BundleDonut? Donut { get; set; }
    public List<TriggerGesture>? Triggers { get; set; }
    public string? Language { get; set; }
    public List<string>? EnginePriority { get; set; }
    public List<string>? TurnedOffFields { get; set; }
    public List<string>? ExcludedProcesses { get; set; }

    /// <summary>What an export writes: the allowed fields of <paramref name="settings"/>, copied.</summary>
    public static BundleSettings From(AppSettings settings) => new()
    {
        Theme = new BundleTheme
        {
            Style = settings.Theme.Style,
            Mode = settings.Theme.Mode,
            Accent = settings.Theme.Accent,
            PresetKey = settings.Theme.PresetKey,
            CornerRadius = settings.Theme.CornerRadius,
            UseSystemFont = settings.Theme.UseSystemFont,
            ProgressRing = settings.Theme.ProgressRing,
            ProgressRingSeconds = settings.Theme.ProgressRingSeconds,
        },
        Donut = new BundleDonut
        {
            OuterRadius = settings.Donut.OuterRadius,
            HoleRatio = settings.Donut.HoleRatio,
            Opacity = settings.Donut.Opacity,
            ShowCaptions = settings.Donut.ShowCaptions,
            GroupRingSize = settings.Donut.GroupRingSize,
            GroupRingSpread = settings.Donut.GroupRingSpread,
            FlipKey = settings.Donut.FlipKey,
            FlipWithWheel = settings.Donut.FlipWithWheel,
        },
        Triggers = [.. settings.Triggers.Select(t => t.Clone())],
        Language = settings.Language,
        EnginePriority = [.. settings.EnginePriority],
        TurnedOffFields = [.. settings.TurnedOffFields],
        ExcludedProcesses = [.. settings.ExcludedProcesses],
    };

    /// <summary>
    /// Applies the file's settings to <paramref name="target"/>, with the checks and limits a settings file gets on
    /// loading (the schema steps, an empty shortcut list read as the defaults, the donut's ranges) and a few more for
    /// a file that comes from someone else.
    /// </summary>
    /// <param name="target">The settings to change.</param>
    /// <param name="schema">The settings schema of the Filee that wrote the file.</param>
    public void ApplyTo(AppSettings target, int schema)
    {
        // An older file's engine order and shortcuts are brought up to date as a settings file's are on loading: the
        // schema steps run on a copy that holds only what the file names, and nothing else of it is used.
        var probe = new AppSettings { SchemaVersion = schema };
        if (EnginePriority is { } order)
            probe.EnginePriority = [.. order.Where(id => id is not null)];
        if (Triggers is { } gestures)
            probe.Triggers = [.. gestures.Where(g => g is not null)];
        SettingsMigrations.Apply(probe);

        if (Theme is { } theme)
            ApplyTheme(theme, target.Theme);
        if (Donut is { } donut)
            ApplyDonut(donut, target.Donut);
        if (Triggers is not null)
            target.Triggers = CleanTriggers(probe.Triggers);
        if (Language is { } language && (language == "auto" || SharedPresetFolderCheck.Languages.Contains(language)))
            target.Language = language;
        if (EnginePriority is not null)
            target.EnginePriority = CleanEnginePriority(probe.EnginePriority, target.EnginePriority);
        if (TurnedOffFields is { } off)
        {
            var known = FormatFields.All.Where(f => f.CanTurnOff).Select(f => f.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            target.TurnedOffFields = off.Where(id => id is not null && known.Contains(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        if (ExcludedProcesses is { } excluded)
            AddExcluded(excluded, target.ExcludedProcesses);
    }

    private static void ApplyTheme(BundleTheme source, ThemeSettings to)
    {
        if (source.Style is { } style && Enum.IsDefined(style))
            to.Style = style;
        if (source.Mode is { } mode && Enum.IsDefined(mode))
            to.Mode = mode;
        // The accent and the preset it came from go together: a preset key left behind would keep drawing its own colours.
        if (source.Accent is { } accent && AccentColor().IsMatch(accent))
        {
            to.Accent = accent.ToUpperInvariant();
            to.PresetKey = source.PresetKey is { Length: > 0 and <= 32 } key && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? key : null;
        }
        if (source.CornerRadius is { } radius && double.IsFinite(radius))
            to.CornerRadius = Math.Round(Math.Clamp(radius, 0, 28));
        if (source.UseSystemFont is { } systemFont)
            to.UseSystemFont = systemFont;
        if (source.ProgressRing is { } ring && Enum.IsDefined(ring))
            to.ProgressRing = ring;
        if (source.ProgressRingSeconds is { } seconds)
            to.ProgressRingSeconds = ThemeSettings.NormalizeProgressRingSeconds(seconds);
    }

    private static void ApplyDonut(BundleDonut source, DonutSettings to)
    {
        if (source.OuterRadius is { } outer && double.IsFinite(outer))
            to.OuterRadius = Math.Clamp(outer, 100, 240);
        if (source.HoleRatio is { } hole && double.IsFinite(hole))
            to.HoleRatio = Math.Clamp(hole, 0.2, 0.7);
        if (source.Opacity is { } opacity && double.IsFinite(opacity))
            to.Opacity = Math.Clamp(opacity, DonutSettings.MinOpacity, 1);
        if (source.ShowCaptions is { } captions)
            to.ShowCaptions = captions;
        if (source.GroupRingSize is { } size)
            to.GroupRingSize = DonutSettings.ClampGroupRingSize(size);
        if (source.GroupRingSpread is { } spread)
            to.GroupRingSpread = DonutSettings.ClampGroupRingSpread(spread);
        // Whether the key may flip the donut is decided where it is used (DonutSettings.EffectiveFlipKey), against the
        // shortcuts then; an empty one means no flip key.
        if (source.FlipKey is { } flipKey && flipKey.Length <= 16)
            to.FlipKey = flipKey.Trim();
        if (source.FlipWithWheel is { } wheel)
            to.FlipWithWheel = wheel;
    }

    /// <summary>The gestures of a file, each checked, at most <see cref="MaxTriggers"/>; the defaults when none is left, as on loading.</summary>
    private static List<TriggerGesture> CleanTriggers(IEnumerable<TriggerGesture> gestures)
    {
        const ModifierKeys allModifiers = ModifierKeys.Ctrl | ModifierKeys.Alt | ModifierKeys.Shift | ModifierKeys.Meta;
        var clean = new List<TriggerGesture>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in gestures)
        {
            if (clean.Count >= MaxTriggers)
                break;
            if (!Enum.IsDefined(source.Kind) || !Enum.IsDefined(source.Button) || !Enum.IsDefined(source.Scope) || !Enum.IsDefined(source.Face)
                || (source.Modifiers & ~allModifiers) != ModifierKeys.None)
                continue;
            var gesture = source.Clone();
            gesture.Key = string.IsNullOrWhiteSpace(gesture.Key) || gesture.Key.Length > 32 ? null : gesture.Key.Trim();
            // A keyboard shortcut is nothing without its key.
            if (gesture.Kind == TriggerKind.KeyChord && gesture.Key is null)
                continue;
            gesture.DragThreshold = Math.Clamp(gesture.DragThreshold, 0, 200);
            gesture.HoldMilliseconds = Math.Clamp(gesture.HoldMilliseconds, 150, 3000);
            // No two gestures share an id ("none appear twice"): a missing or repeated one gets a new one.
            if (string.IsNullOrWhiteSpace(gesture.Id) || gesture.Id.Length > 32 || !ids.Add(gesture.Id))
            {
                do
                    gesture.Id = Guid.NewGuid().ToString("N")[..8];
                while (!ids.Add(gesture.Id));
            }
            clean.Add(gesture);
        }
        return clean.Count == 0 ? TriggerGesture.Defaults() : clean;
    }

    /// <summary>The file's order, without blanks or repeats; the engines this Filee has that it doesn't name stay last.</summary>
    private static List<string> CleanEnginePriority(IEnumerable<string> fromFile, IEnumerable<string> current)
    {
        var order = fromFile
            .Select(id => id.Trim())
            .Where(id => id.Length is > 0 and <= 64)
            .Distinct(StringComparer.Ordinal)
            .Take(MaxListItems)
            .ToList();
        foreach (var id in current)
            if (!order.Contains(id))
                order.Add(id);
        return order;
    }

    /// <summary>Adds the program names of a file that aren't in <paramref name="current"/> yet (ignoring case); a name with a path, or none, is skipped.</summary>
    private static void AddExcluded(IEnumerable<string> fromFile, List<string> current)
    {
        foreach (var raw in fromFile.Take(MaxListItems))
        {
            var name = raw?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > 128 || name.Any(c => char.IsControl(c) || c is '/' or '\\'))
                continue;
            if (current.Count < MaxListItems && !current.Contains(name, StringComparer.OrdinalIgnoreCase))
                current.Add(name);
        }
    }

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$", RegexOptions.CultureInvariant)]
    private static partial Regex AccentColor();
}

/// <summary>The settings of a file come from a newer Filee than this one: they are not read, so none is half applied.</summary>
public sealed class SettingsFromNewerFileeException() : Exception("The settings in this file are from a newer Filee.");

/// <summary>What <see cref="UserDataStore.Import(string, BundleParts)"/> did.</summary>
/// <param name="Items">The presets and toolbars imported.</param>
/// <param name="SettingsApplied">Whether the app settings of the file were applied.</param>
public readonly record struct ImportResult(int Items, bool SettingsApplied);
