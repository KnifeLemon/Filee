// Root settings object persisted to settings.json.

using System.Text.Json;
using System.Text.Json.Serialization;
using Filee.Core.Presets;

namespace Filee.Core.Settings;

public enum ThemeMode
{
    System,
    Light,
    Dark,
}

public enum ThemeStyle
{
    Soft,
    MaterialYou,
}

/// <summary>Which local AI server translation talks to (Settings → Engines → AI server, #1722).</summary>
public enum AiServerKind
{
    /// <summary>Ollama's own API (/api/tags, /api/generate), at OLLAMA_HOST or 127.0.0.1:11434.</summary>
    Ollama,

    /// <summary>An OpenAI-compatible API (/v1/models, /v1/chat/completions): llama.cpp, LM Studio, vLLM, …</summary>
    OpenAiCompatible,
}

/// <summary>How the donut's progress ring looks while a conversion runs (Settings → Theme).</summary>
public enum ProgressRingStyle
{
    /// <summary>A round arc that grows around the percentage.</summary>
    Arc,

    /// <summary>A dial of 60 short ticks that light up clockwise.</summary>
    Ticks,
}

/// <summary>What closing the main window does (Settings → General).</summary>
public enum CloseAction
{
    /// <summary>Ask, with "Don't ask again" (which saves the answer).</summary>
    Ask,

    /// <summary>Hide the window; Filee keeps running in the tray.</summary>
    Tray,

    /// <summary>Quit Filee.</summary>
    Quit,
}

/// <summary>Look and feel.</summary>
public sealed class ThemeSettings
{
    public ThemeStyle Style { get; set; } = ThemeStyle.Soft;

    public ThemeMode Mode { get; set; } = ThemeMode.System;

    /// <summary>Accent colour as <c>#RRGGBB</c>.</summary>
    public string Accent { get; set; } = "#7F77DD";

    /// <summary>Active curated preset key (e.g. "mint", "peach") when a coordinated light/dark pair is used; null for custom choices.</summary>
    public string? PresetKey { get; set; }

    /// <summary>Base corner radius in pixels. Larger = "softer" UI.</summary>
    public double CornerRadius { get; set; } = 16;

    /// <summary>
    /// Disables animations (for low-end PCs or motion sensitivity).
    /// <c>null</c> follows the operating system setting.
    /// </summary>
    public bool? ReduceMotion { get; set; }

    /// <summary>
    /// Draws the UI in the system's own font (Segoe UI on Windows, San Francisco on macOS, fontconfig's default on
    /// Linux) instead of the embedded Noto fonts, which still draw what it lacks. Off as before it existed; a missing
    /// value reads as off, so it needs no schema step.
    /// </summary>
    public bool UseSystemFont { get; set; }

    /// <summary>
    /// The look of the donut's progress ring: the arc as before, or a dial of ticks. A missing value (settings from
    /// before it) reads as the arc, so it needs no schema step.
    /// </summary>
    public ProgressRingStyle ProgressRing { get; set; } = ProgressRingStyle.Arc;

    /// <summary>The seconds the progress ring stays at the cursor, unless the user changes it.</summary>
    public const int DefaultProgressRingSeconds = 5;

    /// <summary>The choices Settings → Theme offers for <see cref="ProgressRingSeconds"/>, in the order shown (0 = always).</summary>
    public static readonly IReadOnlyList<int> ProgressRingSecondsChoices = [DefaultProgressRingSeconds, 10, 15, 0];

    /// <summary>
    /// How long the donut's progress ring stays at the cursor while a conversion runs, before the progress card at the
    /// bottom right takes over: 5, 10 or 15 seconds, or 0 to keep the ring until the job finishes. A missing value
    /// (settings from before it) reads as 5, today's time, so it needs no schema step. Any other number (a hand-edited
    /// file) also reads as 5.
    /// </summary>
    public int ProgressRingSeconds { get; set; } = DefaultProgressRingSeconds;

    /// <summary>The value <see cref="ProgressRingSeconds"/> stands for: itself when it is one of the choices, else 5.</summary>
    public static int NormalizeProgressRingSeconds(int seconds) =>
        ProgressRingSecondsChoices.Contains(seconds) ? seconds : DefaultProgressRingSeconds;

    public ThemeSettings Clone() => (ThemeSettings)MemberwiseClone();
}

/// <summary>Geometry and appearance of the donut toolbar.</summary>
public sealed class DonutSettings
{
    /// <summary>Outer radius in logical pixels.</summary>
    public double OuterRadius { get; set; } = 150;

    /// <summary>Inner (hole) radius as a fraction of the outer radius (0.2 - 0.7).</summary>
    public double HoleRatio { get; set; } = 0.42;

    /// <summary>Background opacity of the slices (<see cref="MinOpacity"/> - 1); labels and outlines stay opaque.</summary>
    public double Opacity { get; set; } = 0.96;

    /// <summary>The lowest <see cref="Opacity"/> the Theme and Donut toolbar pages offer.</summary>
    public const double MinOpacity = 0.1;

    /// <summary>
    /// The small line under a slice's name saying what it makes ("SVG" under Trace, the file's own format under a
    /// preset that keeps it, "Group of N" under a group). Off, the name stands alone in the middle of its slice; a
    /// group is still marked by its chevron. A folder slice keeps its "Move" or "Copy", which says what it does, and
    /// two slices of one name keep theirs, the only thing that tells them apart.
    /// On as before it existed; a missing value (settings from before it) reads as on, so it needs no schema step.
    /// </summary>
    public bool ShowCaptions { get; set; } = true;

    /// <summary>
    /// How large the ring a group fans out is, against its size on a donut of the same radius before this setting (<see
    /// cref="MinGroupRingSize"/> to <see cref="MaxGroupRingSize"/>): its depth, its gap from the donut and its labels.
    /// A missing value reads as 1, today's ring, so it needs no schema step.
    /// </summary>
    public double GroupRingSize { get; set; } = 1;

    /// <summary>
    /// How wide the ring a group fans out spreads, against the default fan (the group's slice and a quarter of each
    /// neighbour): <see cref="MinGroupRingSpread"/> to <see cref="MaxGroupRingSpread"/>. Wider slices have room for
    /// longer names. A missing value reads as 1.
    /// </summary>
    public double GroupRingSpread { get; set; } = 1;

    public const double MinGroupRingSize = 0.75, MaxGroupRingSize = 1.5, GroupRingSizeStep = 0.05;
    public const double MinGroupRingSpread = 1, MaxGroupRingSpread = 3, GroupRingSpreadStep = 0.1;

    /// <summary>
    /// <paramref name="size"/> within the allowed range, on a step; 1 for a value that isn't a number.
    /// </summary>
    public static double ClampGroupRingSize(double size) => OnStep(size, MinGroupRingSize, MaxGroupRingSize, GroupRingSizeStep);

    /// <summary>
    /// <paramref name="spread"/> within the allowed range, on a step; 1 for a value that isn't a number.
    /// </summary>
    public static double ClampGroupRingSpread(double spread) =>
        OnStep(spread, MinGroupRingSpread, MaxGroupRingSpread, GroupRingSpreadStep);

    private static double OnStep(double value, double min, double max, double step) =>
        double.IsFinite(value) ? Math.Round(Math.Round(Math.Clamp(value, min, max) / step) * step, 2) : 1;

    /// <summary>The flip key unless the user picks another one (Settings → Shortcuts).</summary>
    public const string DefaultFlipKey = "Tab";

    /// <summary>
    /// The key that flips the open donut to its other face, as a SharpHook key name without "Vc" ("Tab", "F2", "Q");
    /// empty for none. See <see cref="EffectiveFlipKey"/>.
    /// </summary>
    public string FlipKey { get; set; } = DefaultFlipKey;

    /// <summary>A turn of the mouse wheel flips the open donut to its other face.</summary>
    public bool FlipWithWheel { get; set; } = true;

    /// <summary>
    /// Keys that never flip the donut: Esc closes it, Enter and Space convert or open a group, the arrows move between
    /// slices and Backspace folds a group's ring.
    /// </summary>
    public static readonly IReadOnlySet<string> ReservedFlipKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Escape", "Enter", "Space", "Left", "Right", "Up", "Down", "Backspace",
    };

    /// <summary>
    /// Whether <paramref name="key"/> may flip the donut: not a key the donut uses (<see cref="ReservedFlipKeys"/>), nor
    /// the key of a keyboard shortcut in <paramref name="gestures"/>. While a drag holds its modifier that shortcut would
    /// fire too, and open the donut for the selected files instead.
    /// </summary>
    public static bool IsFlipKeyAllowed(string key, IEnumerable<TriggerGesture> gestures) =>
        !string.IsNullOrWhiteSpace(key) && !ReservedFlipKeys.Contains(key) &&
        !gestures.Any(g => g.Kind == TriggerKind.KeyChord && string.Equals(g.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The key that flips the donut now: none when the user cleared it; Tab in place of one that isn't allowed (a file
    /// edited by hand, or a keyboard shortcut that took the key since), or none when Tab isn't either.
    /// </summary>
    public string? EffectiveFlipKey(IEnumerable<TriggerGesture> gestures)
    {
        if (string.IsNullOrWhiteSpace(FlipKey))
            return null;
        var list = gestures as IReadOnlyCollection<TriggerGesture> ?? gestures.ToList();
        if (IsFlipKeyAllowed(FlipKey.Trim(), list))
            return FlipKey.Trim();
        return IsFlipKeyAllowed(DefaultFlipKey, list) ? DefaultFlipKey : null;
    }

    public DonutSettings Clone() => (DonutSettings)MemberwiseClone();
}

/// <summary>All user settings except presets and profiles (which have their own files).</summary>
public sealed class AppSettings
{
    /// <summary>Current schema version. Increase when the format changes and add a migration.</summary>
    public const int CurrentSchemaVersion = 164;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary><c>"auto"</c>, <c>"en"</c>, <c>"ko"</c> or <c>"zh-CN"</c>.</summary>
    public string Language { get; set; } = "auto";

    public bool StartWithSystem { get; set; } = true;

    /// <summary>Show the Explorer "Convert with Filee" context menu entry.</summary>
    public bool ContextMenuEnabled { get; set; } = true;

    public bool CheckForUpdates { get; set; } = true;

    /// <summary>
    /// The proxy Filee's downloads go through (Settings → General → Network), such as <c>http://127.0.0.1:7890</c> or
    /// <c>socks5://host:1080</c>; see <see cref="Web.ProxySetting"/>. Null or empty: the system proxy and HTTPS_PROXY.
    /// Missing in older settings, which reads as empty, so it needs no schema step.
    /// </summary>
    public string? Proxy { get; set; }

    /// <summary>What closing the main window does. A value from a newer Filee reads as <see cref="CloseAction.Ask"/>.</summary>
    [JsonConverter(typeof(LenientEnumJsonConverter<CloseAction>))]
    public CloseAction CloseAction { get; set; } = CloseAction.Ask;

    /// <summary>Record finished conversions in the history (home page). Off: nothing new is recorded.</summary>
    public bool KeepHistory { get; set; } = true;

    /// <summary>
    /// Marked video frames (#1205) are exported as one PDF (true) or a folder of PNGs (false), as chosen last. Missing
    /// in older settings, which reads as a PDF, so it needs no schema step.
    /// </summary>
    public bool FrameExportAsPdf { get; set; } = true;

    /// <summary>
    /// How many finished conversions the history keeps, newest first (<see cref="MinHistoryLimit"/> to
    /// <see cref="MaxHistoryLimit"/>; a value outside is taken as the nearest end). The home page lists the latest
    /// ones and searches all of them.
    /// </summary>
    public int HistoryLimit { get; set; } = 200;

    public const int MinHistoryLimit = 50;
    public const int MaxHistoryLimit = 2000;

    /// <summary><see cref="HistoryLimit"/> within its range.</summary>
    [JsonIgnore]
    public int EffectiveHistoryLimit => Math.Clamp(HistoryLimit, MinHistoryLimit, MaxHistoryLimit);

    /// <summary>Whether the macOS Dock shows Filee.</summary>
    [JsonConverter(typeof(IconPreferenceJsonConverter))]
    public bool ShowInDock { get; set; } = true;

    /// <summary>Whether the macOS menu bar or the Windows/Linux system tray shows Filee's icon.</summary>
    [JsonConverter(typeof(IconPreferenceJsonConverter))]
    public bool ShowMenuBarIcon { get; set; } = true;

    /// <summary>
    /// Whether the macOS menu bar icon keeps the coloured donut. Off by default: a one-colour template icon that macOS
    /// paints white or black to match the bar, like the system's own icons.
    /// </summary>
    public bool ColoredMenuBarIcon { get; set; }

    /// <summary>Newest version the user was already told about, so the update notice shows once per release.</summary>
    public string? NotifiedUpdateVersion { get; set; }

    /// <summary>The version whose update card the user turned down with Skip this version; a newer one shows again.</summary>
    public string? SkippedUpdateVersion { get; set; }

    /// <summary>The version whose update card the user put off with Later, and when it comes back.</summary>
    public string? SnoozedUpdateVersion { get; set; }

    /// <inheritdoc cref="SnoozedUpdateVersion"/>
    public DateTimeOffset? SnoozedUpdateUntil { get; set; }

    /// <summary>
    /// The version whose "What's new" slides were last shown (or that was installed fresh, which needs none). Null in
    /// settings from before the slides existed: Filee was updated from an older version.
    /// </summary>
    public string? WhatsNewSeenVersion { get; set; }

    /// <summary>Engine package id → the new version the engine update notice was shown for (once per version).</summary>
    public Dictionary<string, string> NotifiedEngineVersions { get; set; } = [];

    /// <summary>Temporarily disable all trigger gestures (tray "Pause").</summary>
    public bool Paused { get; set; }

    public ThemeSettings Theme { get; set; } = new();

    public DonutSettings Donut { get; set; } = new();

    public List<TriggerGesture> Triggers { get; set; } = TriggerGesture.Defaults();

    /// <summary>Process names (without .exe) in which gestures never trigger.</summary>
    public List<string> ExcludedProcesses { get; set; } = [];

    /// <summary>Engine ids in preferred order (see <see cref="Conversion.ConverterCatalog.Priority"/>).</summary>
    public List<string> EnginePriority { get; set; } =
    [
        "magick", "pdfium", "pdfsharp", "rhwp", "hwp-text", "markdown", "spreadsheet", "ooxml", "hwpx-writer", "docx-writer",
        "pdf-text", "pdf-slides", "email", "data", "vector", "icns", "font", "cad", "model3d", "geo", "archive", "ebook",
        "subtitle", "wic", "ffmpeg", "pandoc", "ghostscript", "calibre", "libreoffice",
    ];

    /// <summary>Set once the first-run welcome has been shown.</summary>
    public bool FirstRunCompleted { get; set; }

    /// <summary>Conversions that succeeded completely, counted until the feedback card has been shown.</summary>
    public int SuccessfulConversions { get; set; }

    /// <summary>Set once the "Is Filee helping you?" card (GitHub star / feedback) has been shown.</summary>
    public bool FeedbackPromptShown { get; set; }

    /// <summary>macOS: set once Filee has shown the system's Accessibility alert, which it shows only once (#316).</summary>
    public bool AccessibilityPromptShown { get; set; }

    /// <summary>Folders whose new files are converted automatically (Settings → Watch folders).</summary>
    public List<Watching.WatchRule> WatchFolders { get; set; } = [];

    /// <summary>Where presets set to "Default" save (Settings → General).</summary>
    public DefaultOutputSettings DefaultOutput { get; set; } = new();

    /// <summary>Where files dragged from a web browser are saved (Settings → General).</summary>
    public BrowserDropSettings BrowserDrops { get; set; } = new();

    /// <summary>
    /// Optional engines the user already has: package id ("ffmpeg", "calibre", …) → the program they picked. Used
    /// instead of Filee's download (Settings → Engines).
    /// </summary>
    public Dictionary<string, string> EngineOwnCopies { get; set; } = [];

    /// <summary>Extra arguments for whisper-cli, such as <c>--vad</c> (Settings → Engines → Whisper).</summary>
    public string WhisperExtraArguments { get; set; } = "";

    /// <summary>
    /// With LibreOffice installed, presentations (PPTX, PPT, ODP) → PDF go through it instead of Filee's slide renderer.
    /// Off by default since schema 149, which turned it off once for everyone: the slide renderer keeps backgrounds and
    /// shape positions, which the route it used to replace (HWPX writer and rhwp) lost.
    /// </summary>
    public bool LibreOfficeForSlides { get; set; }

    /// <summary>Active local model for offline translation (e.g. "llama3.2", "qwen2.5").</summary>
    public string? PreferredOllamaModel { get; set; }

    /// <summary>The local AI server translation uses. Ollama unless the user switches (#1722).</summary>
    public AiServerKind AiServer { get; set; }

    /// <summary>
    /// The OpenAI-compatible server's base address, e.g. <c>http://localhost:8080/v1</c>. Only an address on this
    /// computer is used; anything else is refused and shown.
    /// </summary>
    public string? OpenAiServerUrl { get; set; }

    /// <summary>The fewest and most minutes <see cref="AiServerTimeoutMinutes"/> is used as (#2222).</summary>
    public const int MinAiServerTimeoutMinutes = 1, MaxAiServerTimeoutMinutes = 60;

    /// <summary>
    /// How long Filee waits for the AI server's answer to one request (one chunk of text) before it gives up (#2222).
    /// A slow model on a long file needs more than the default 2 minutes. Used within 1 to 60 (a hand-edited value
    /// outside that is clamped, not an error).
    /// </summary>
    public int AiServerTimeoutMinutes { get; set; } = 2;

    /// <summary><see cref="AiServerTimeoutMinutes"/> as it is used: clamped to 1 to 60 minutes.</summary>
    [JsonIgnore]
    public TimeSpan AiServerTimeout =>
        TimeSpan.FromMinutes(Math.Clamp(AiServerTimeoutMinutes, MinAiServerTimeoutMinutes, MaxAiServerTimeoutMinutes));

    /// <summary>
    /// The model a translation uses when its preset names none: the one picked in Manage Ollama, or none (the
    /// server's own pick) with an OpenAI-compatible server, whose model names differ from Ollama's.
    /// </summary>
    [JsonIgnore]
    public string? PreferredTranslateModel => AiServer == AiServerKind.Ollama ? PreferredOllamaModel : null;

    /// <summary>
    /// Settings before schema 148 only: HWP / HWPX → PDF through LibreOffice and H2Orestart instead of rhwp. LibreOffice
    /// no longer opens HWP; the migration turns <see cref="FileeRenderer"/> on for whoever chose this (the other way
    /// around rhwp) and clears it, so it is never written again.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LibreOfficeForHwp { get; set; }

    /// <summary>
    /// Filee's own renderer lays HWP, HWPX, documents read into Filee's document model and PowerPoint decks out to PDF
    /// (on by default; schema 149 turned it on once for everyone). Off, they go through the HWPX writer and rhwp. Files
    /// with what it doesn't draw yet keep that route either way.
    /// </summary>
    public bool FileeRenderer { get; set; } = true;

    /// <summary>
    /// With LibreOffice installed, Word documents (DOCX, DOC, ODT, RTF) → PDF go through it instead of the built-in
    /// route: Chinese punctuation and line-start rules, fonts the built-in route lacks.
    /// </summary>
    public bool LibreOfficeForDocuments { get; set; }

    /// <summary>
    /// With LibreOffice installed, spreadsheets (XLSX, XLS, ODS, CSV) → PDF go through it: print areas, page setup and
    /// page breaks as Excel prints them.
    /// </summary>
    public bool LibreOfficeForSheets { get; set; }

    /// <summary>Every conversion keeps the created and modified dates of the original, whatever the preset says.</summary>
    public bool KeepFileDates { get; set; }

    /// <summary>
    /// Files dropped or picked on the Home page wait in its list (<c>true</c>), instead of opening the donut for each drop.
    /// </summary>
    public bool CollectDroppedFiles { get; set; } = false;

    /// <summary>Every geospatial conversion is saved as a ZIP, whatever the preset says (see <see cref="OutputRule.ZipResult"/>).</summary>
    public bool ZipGeoResults { get; set; }

    /// <summary>
    /// Maximum ImageMagick picture conversions running at once (Settings → General, #2102): 0 means Auto (up to one
    /// per logical core, waiting while free physical memory is low); a positive number caps concurrent ImageMagick
    /// conversions at that count. Missing in older settings, which reads as 0 (Auto), so it needs no schema step.
    /// </summary>
    public int ImageParallelism { get; set; }

    /// <summary>The value <see cref="ImageParallelism"/> stands for: 0 (Auto) for 0 or negative, else itself.</summary>
    public static int NormalizeImageParallelism(int value) => value > 0 ? value : 0;

    /// <summary>
    /// Choices Settings → General offers for <see cref="ImageParallelism"/> on a computer with
    /// <paramref name="processorCount"/> logical cores: Auto (0), then fixed powers of two up to the core count (plus
    /// <paramref name="current"/> if a hand-edited or migrated setting picked another positive count).
    /// </summary>
    public static IReadOnlyList<int> ImageParallelismChoices(int processorCount, int current = 0)
    {
        var cores = Math.Max(1, processorCount);
        int[] presets = [1, 2, 4, 8, 16];
        var choices = new List<int> { 0 };
        foreach (var count in presets)
        {
            if (count <= cores)
                choices.Add(count);
        }
        var normalized = NormalizeImageParallelism(current);
        if (normalized > 0 && !choices.Contains(normalized))
            choices.Add(normalized);
        return choices;
    }

    /// <summary>
    /// How large Filee's windows draw everything (Theme → Window size; Ctrl + mouse wheel, Ctrl + plus / minus, Ctrl + 0):
    /// 1 as designed, 0.7 to 1.8. A missing value (settings from before it) reads as 1, so it needs no schema step.
    /// </summary>
    public double UiScale { get; set; } = 1;

    /// <summary>
    /// The main window's navigation is collapsed to an icon rail (the button at its bottom). A missing value (settings from
    /// before it) reads as expanded, so it needs no schema step.
    /// </summary>
    public bool NavCollapsed { get; set; }

    /// <summary>
    /// Where the main window was when it last closed, so the next start opens it there (#586). Null until it has closed
    /// once. A Filee from before it skips the property, so it needs no schema step.
    /// </summary>
    public WindowBounds? MainWindow { get; set; }

    /// <summary>
    /// Where the Metadata tool window was when it last closed, so the next time opens it there (#2139). Null until it
    /// has closed once. A Filee from before it skips the property, so it needs no schema step.
    /// </summary>
    public WindowBounds? MetadataWindow { get; set; }

    /// <summary>
    /// Where the Donut toolbar page's donut on screen was dragged to: its centre against the main window's top-left
    /// corner, in screen pixels (points on macOS) (<see cref="WindowBounds.X"/>, <see cref="WindowBounds.Y"/>), so it
    /// opens there beside the window again. Null until it has been dragged, and again once it is dropped onto the
    /// window. A Filee from before it skips the property, so it needs no schema step.
    /// </summary>
    public WindowBounds? DonutPreviewPlace { get; set; }

    /// <summary>
    /// The fields turned off on the Fields page (ids of <see cref="Formats.FormatFields.All"/>): a format that belongs only to
    /// them is left out of the donut and the preset lists. An empty list and a missing value both mean every field is on, so
    /// settings from before it read as every field on and need no schema step. A new install gets its defaults from
    /// <see cref="UserDataStore.Load"/>.
    /// </summary>
    public List<string> TurnedOffFields { get; set; } = [];

    /// <summary><see cref="TurnedOffFields"/> as a set that ignores case, for <see cref="Formats.FormatFields.IsShown(string, IReadOnlySet{string})"/>.</summary>
    public IReadOnlySet<string> TurnedOffFieldSet() => TurnedOffFields.ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Returns <paramref name="preset"/> itself, or a copy with the app-wide output settings applied: it saves to
    /// <see cref="DefaultOutput"/> when the preset's location is <see cref="OutputLocation.Default"/>, and keeps the
    /// original dates when <see cref="KeepFileDates"/> is on and is saved as a ZIP when <see cref="ZipGeoResults"/> is on and the
    /// target is geospatial. Name pattern and conflict handling stay the preset's.
    /// </summary>
    public Preset WithDefaultOutput(Preset preset)
    {
        var location = preset.Output.Location == OutputLocation.Default;
        var dates = KeepFileDates && !preset.Output.KeepDates;
        var zip = ZipGeoResults && !preset.Output.ZipResult && Formats.FormatRegistry.FindById(preset.TargetFormat)?.Category == Formats.FormatCategory.Geo;
        if (!location && !dates && !zip)
            return preset;
        var copy = preset.Clone();
        if (location)
        {
            copy.Output.Location = DefaultOutput.Location == OutputLocation.Default ? OutputLocation.SameFolder : DefaultOutput.Location;
            copy.Output.SubfolderName = DefaultOutput.SubfolderName;
            copy.Output.SubfolderOnlyForSeveralFiles = false;
            copy.Output.CustomFolder = DefaultOutput.CustomFolder;
        }
        if (dates)
            copy.Output.KeepDates = true;
        if (zip)
            copy.Output.ZipResult = true;
        return copy;
    }
}

/// <summary>Reads unexpected icon preference values as enabled while preserving valid booleans.</summary>
internal sealed class IconPreferenceJsonConverter : JsonConverter<bool>
{
    public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType is JsonTokenType.True or JsonTokenType.False)
            return reader.GetBoolean();

        reader.Skip();
        return true;
    }

    public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) =>
        writer.WriteBooleanValue(value);
}

/// <summary>
/// A window's place (<see cref="AppSettings.MainWindow"/>, <see cref="AppSettings.MetadataWindow"/>): its top-left
/// corner in screen pixels and its size in device-independent pixels, as Avalonia gives them; a part not known is null.
/// Maximized keeps the size it had before.
/// </summary>
public sealed class WindowBounds
{
    public int? X { get; set; }
    public int? Y { get; set; }
    public double? Width { get; set; }
    public double? Height { get; set; }
    public bool Maximized { get; set; }
}

/// <summary>The save location presets set to "Default" use. Starts as "next to the source file", as before 1.4.</summary>
public sealed class DefaultOutputSettings
{
    /// <summary><see cref="OutputLocation.SameFolder"/>, <see cref="OutputLocation.Subfolder"/> or <see cref="OutputLocation.CustomFolder"/>.</summary>
    public OutputLocation Location { get; set; } = OutputLocation.SameFolder;

    public string SubfolderName { get; set; } = "converted";

    public string CustomFolder { get; set; } = "";
}

/// <summary>Files dragged out of a web browser (Settings → General).</summary>
public sealed class BrowserDropSettings
{
    /// <summary>Where they are saved; empty means the user's Downloads folder (looked up each time, as it can move).</summary>
    public string Folder { get; set; } = "";

    /// <summary>Keep only the converted file: the original goes into a work folder and is deleted after the conversion.</summary>
    public bool SaveOnlyConverted { get; set; }

    /// <summary>
    /// Links may lead to this computer and the local network (an intranet, a NAS). Off: a web page could otherwise make
    /// Filee send requests to the router or other devices at home or at work.
    /// </summary>
    public bool AllowLocalNetwork { get; set; }
}
