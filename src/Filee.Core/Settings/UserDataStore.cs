// Loads and saves settings.json, presets.json, profiles.json and history.json.
// Writes are atomic (temp file + replace) so a crash never leaves a half-written file.

using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Filee.Core.Formats;
using Filee.Core.History;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Filee.Core.Settings;

/// <summary>
/// In-memory copy of all user data plus persistence. The app keeps exactly one instance.
/// </summary>
public sealed class UserDataStore
{
    private readonly ILogger _log;
    private readonly object _saveLock = new();
    private int _batchHistoryGeneration;

    public UserDataStore(string directory, ILogger<UserDataStore>? log = null)
    {
        Directory = directory;
        _log = log ?? (ILogger)NullLogger.Instance;
    }

    /// <summary>
    /// Environment variable that moves all of Filee's per-user data (settings, logs, downloaded engines) to another
    /// folder and gives that copy its own single instance: a development or test copy then never touches, or talks
    /// to, the Filee the user runs. A copy started with it also leaves the system integration alone.
    /// </summary>
    public const string DirectoryVariable = "FILEE_DATA_DIR";

    /// <summary>The folder <see cref="DirectoryVariable"/> points to (full path), or null when it is not set.</summary>
    public static string? OverrideDirectory => DirectoryFrom(Environment.GetEnvironmentVariable(DirectoryVariable));

    /// <summary>
    /// Default data directory: %APPDATA%\Filee on Windows, ~/Library/Application Support/Filee on macOS, or the
    /// folder in <see cref="DirectoryVariable"/>.
    /// </summary>
    public static string DefaultDirectory =>
        OverrideDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Filee");

    internal static string? DirectoryFrom(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(value.Trim()));

    public string Directory { get; }

    public AppSettings Settings { get; private set; } = new();
    public List<Preset> Presets { get; private set; } = BuiltInData.CreatePresets();
    public List<ToolbarProfile> Profiles { get; private set; } = BuiltInData.CreateProfiles();
    public List<HistoryEntry> History { get; private set; } = [];

    /// <summary>Raised after settings were saved.</summary>
    public event EventHandler? SettingsChanged;

    /// <summary>Raised after presets or profiles were saved.</summary>
    public event EventHandler? LibraryChanged;

    /// <summary>Raised after a history entry was added or changed, or the history cleared.</summary>
    public event EventHandler? HistoryChanged;

    /// <summary>
    /// The folder in the data folder that keeps the copies of watermark logos (<see cref="WatermarkLogos"/>).
    /// </summary>
    public const string WatermarkFolderName = "watermarks";

    /// <summary>Where this data folder keeps the copies of watermark logos.</summary>
    public string WatermarkFolder => Path.Combine(Directory, WatermarkFolderName);

    /// <summary>
    /// Makes this data folder's copies the watermark logos every conversion of this process reads
    /// (<see cref="WatermarkLogos.Folder"/>): the app and the command line, each at its start.
    /// </summary>
    public void UseWatermarkLogos() => WatermarkLogos.Folder = WatermarkFolder;

    /// <summary>
    /// Removes the copies of watermark logos no preset and no history entry uses (a logo replaced, a preset deleted)
    /// and that nothing used in the last 30 days (<see cref="WatermarkLogos.RemoveUnused"/>). Run once at start, before
    /// any conversion: a conversion started before a logo was replaced still reads the old one. Nothing is removed when
    /// the presets or the history couldn't be read: read as the defaults they name no copy, and restored they would
    /// name ones gone.
    /// </summary>
    public void RemoveUnusedWatermarkLogos()
    {
        if (_unreadable.Contains(PresetsPath) || _unreadable.Contains(HistoryPath))
            return;
        WatermarkLogos.RemoveUnused(WatermarkFolder, Presets.Concat(History.Select(entry => entry.Preset).OfType<Preset>())
            .Select(preset => preset.Image.Watermark?.Logo));
    }

    /// <summary>
    /// The files <see cref="Load"/> found but couldn't read (kept as <c>.broken</c>; the defaults used instead).
    /// </summary>
    private readonly HashSet<string> _unreadable = [];

    private string SettingsPath => Path.Combine(Directory, "settings.json");
    private string PresetsPath => Path.Combine(Directory, "presets.json");
    private string ProfilesPath => Path.Combine(Directory, "profiles.json");
    private string HistoryPath => Path.Combine(Directory, "history.json");

    /// <summary>Starts a recovery journal beside history.json, only while recent conversions are enabled.</summary>
    public BatchProgressJournal? StartBatchProgress(Preset preset, IReadOnlyList<BatchProgressSource> sources)
        => StartBatchProgress(preset, sources, default, null);

    internal BatchProgressJournal? StartBatchProgress(Preset preset, IReadOnlyList<BatchProgressSource> sources,
        DateTime createdAt, string? presetDisplayName)
    {
        lock (_saveLock)
            return BatchProgressJournal.Start(Directory, preset, sources, BatchHistoryAllowed(), createdAt, presetDisplayName);
    }

    internal BatchProgressJournal? ReopenBatchProgress(Guid id, out SavedBatchProgress? saved)
    {
        lock (_saveLock)
            return BatchProgressJournal.Reopen(BatchProgressPath(id), BatchHistoryAllowed(), out saved);
    }

    internal string BatchProgressPath(Guid id) => Path.Combine(Directory, $"batch-progress-{id:N}.journal");

    internal IEnumerable<Guid> BatchProgressIds()
    {
        if (!System.IO.Directory.Exists(Directory))
            yield break;
        foreach (var path in System.IO.Directory.EnumerateFiles(Directory, "batch-progress-*.journal"))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (Guid.TryParseExact(name["batch-progress-".Length..], "N", out var id))
                yield return id;
        }
    }

    private Func<bool> BatchHistoryAllowed()
    {
        var generation = _batchHistoryGeneration;
        return () => Settings.KeepHistory && Volatile.Read(ref _batchHistoryGeneration) == generation;
    }

    /// <summary>Loads everything from disk, falling back to defaults for missing or corrupt files.</summary>
    public void Load()
    {
        System.IO.Directory.CreateDirectory(Directory);
        // A new install is told by the file missing, not by Read returning null: a settings file that can't be read is an
        // existing user's, who keeps every field on. Only a new install gets the fields that are off by default.
        var fresh = !File.Exists(SettingsPath);
        Settings = Read(SettingsPath, FileeJsonContext.Default.AppSettings) ?? new AppSettings();
        Settings.TurnedOffFields ??= [];
        if (fresh)
            Settings.TurnedOffFields = FormatFields.All.Where(f => f.CanTurnOff && !f.OnByDefault).Select(f => f.Id).ToList();
        Presets = Read(PresetsPath, FileeJsonContext.Default.ListPreset) ?? BuiltInData.CreatePresets();
        Profiles = Read(ProfilesPath, FileeJsonContext.Default.ListToolbarProfile) ?? BuiltInData.CreateProfiles();
        History = Read(HistoryPath, FileeJsonContext.Default.ListHistoryEntry) ?? [];

        var schema = Settings.SchemaVersion;
        SettingsMigrations.Apply(Settings);
        if (PortableMode.IsEnabled)
            PortableMode.DisableIntegration(Settings);
        var libraryChanged = File.Exists(ProfilesPath) && SettingsMigrations.ApplyToLibrary(schema, Presets, Profiles);
        EnsureConsistency();

        // Persist upgrades right away so they run once, even if the user never changes a setting.
        if (schema < AppSettings.CurrentSchemaVersion && File.Exists(SettingsPath))
            Write(SettingsPath, Settings, FileeJsonContext.Default.AppSettings);
        if (libraryChanged)
        {
            Write(PresetsPath, Presets, FileeJsonContext.Default.ListPreset);
            Write(ProfilesPath, Profiles, FileeJsonContext.Default.ListToolbarProfile);
        }
    }

    public void SaveSettings()
    {
        if (PortableMode.IsEnabled)
            PortableMode.DisableIntegration(Settings);
        if (!Settings.KeepHistory)
        {
            lock (_saveLock)
                ClearBatchProgress();
        }
        Write(SettingsPath, Settings, FileeJsonContext.Default.AppSettings);
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Remembers the window zoom (<see cref="AppSettings.UiScale"/>) without raising <see cref="SettingsChanged"/>:
    /// the zoom is already applied, and nothing else changed that would have to be applied again.
    /// </summary>
    public void SaveUiScale(double scale)
    {
        Settings.UiScale = scale;
        Write(SettingsPath, Settings, FileeJsonContext.Default.AppSettings);
    }

    /// <summary>
    /// Remembers the donut's look (<see cref="AppSettings.Donut"/>: size, hole, opacity, output format, group ring) and
    /// where its preview was dragged (<see cref="AppSettings.DonutPreviewPlace"/>), quietly as
    /// <see cref="SaveUiScale"/>: the donut reads its look each time it opens, and the theme, triggers and integration
    /// that <see cref="SettingsChanged"/> applies again haven't changed.
    /// </summary>
    public void SaveDonutLook() => Write(SettingsPath, Settings, FileeJsonContext.Default.AppSettings);

    /// <summary>
    /// Keeps a choice that only its own window reads (the export of marked frames: PDF or PNGs), quietly as
    /// <see cref="SaveUiScale"/>: nothing else re-applies the settings for it.
    /// </summary>
    public void SaveQuietly() => Write(SettingsPath, Settings, FileeJsonContext.Default.AppSettings);

    /// <summary>The Annotate tool as saved in the library, or the built-in one when it isn't there.</summary>
    public Preset AnnotateTool() => FindPreset(BuiltInData.AnnotateId) is { IsAnnotateTool: true } saved ? saved : BuiltInData.AnnotatePresets().Single();

    /// <summary>
    /// The Annotate tool with the app-wide output settings applied (<see cref="AppSettings.WithDefaultOutput"/>), as a
    /// save with it runs: where its copies are written.
    /// </summary>
    public Preset AnnotateToolAsSaved() => Settings.WithDefaultOutput(AnnotateTool());

    /// <summary>
    /// Remembers where the main window was (<see cref="AppSettings.MainWindow"/>), quietly as <see cref="SaveUiScale"/>:
    /// nothing else depends on it.
    /// </summary>
    public void SaveMainWindow(WindowBounds bounds)
    {
        Settings.MainWindow = bounds;
        Write(SettingsPath, Settings, FileeJsonContext.Default.AppSettings);
    }

    /// <summary>
    /// Remembers where the Metadata window was (<see cref="AppSettings.MetadataWindow"/>), quietly as
    /// <see cref="SaveUiScale"/>: nothing else depends on it.
    /// </summary>
    public void SaveMetadataWindow(WindowBounds bounds)
    {
        Settings.MetadataWindow = bounds;
        Write(SettingsPath, Settings, FileeJsonContext.Default.AppSettings);
    }

    /// <summary>
    /// Remembers whether the main window's navigation is collapsed (<see cref="AppSettings.NavCollapsed"/>), quietly as
    /// <see cref="SaveUiScale"/>: the window already shows it.
    /// </summary>
    public void SaveNavCollapsed(bool collapsed)
    {
        Settings.NavCollapsed = collapsed;
        Write(SettingsPath, Settings, FileeJsonContext.Default.AppSettings);
    }

    public void SaveLibrary()
    {
        EnsureConsistency();
        Write(PresetsPath, Presets, FileeJsonContext.Default.ListPreset);
        Write(ProfilesPath, Profiles, FileeJsonContext.Default.ListToolbarProfile);
        LibraryChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// A copy of <see cref="History"/> to walk on another thread: a conversion that finishes adds to the list itself
    /// while the window lists it.
    /// </summary>
    public List<HistoryEntry> HistorySnapshot()
    {
        lock (_saveLock)
            return [.. History];
    }

    /// <summary>Records a finished conversion, unless the user turned the history off (<see cref="AppSettings.KeepHistory"/>).</summary>
    public void AddHistory(HistoryEntry entry)
    {
        if (!Settings.KeepHistory)
            return;
        // A lowered limit drops the oldest entries here, with the next conversion.
        var limit = Settings.EffectiveHistoryLimit;
        lock (_saveLock)
        {
            History.Insert(0, entry);
            if (History.Count > limit)
                History.RemoveRange(limit, History.Count - limit);
        }
        Write(HistoryPath, History, FileeJsonContext.Default.ListHistoryEntry);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Saves a change to an entry already in <see cref="History"/> (Undo marks results moved, and the entry undone).
    /// <paramref name="notify"/> false leaves the list as it is shown, so the card can say why it stopped.
    /// </summary>
    public void SaveHistory(bool notify = true)
    {
        Write(HistoryPath, History, FileeJsonContext.Default.ListHistoryEntry);
        if (notify)
            HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearHistory()
    {
        lock (_saveLock)
        {
            History.Clear();
            ClearBatchProgress();
        }
        Write(HistoryPath, History, FileeJsonContext.Default.ListHistoryEntry);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClearBatchProgress()
    {
        Interlocked.Increment(ref _batchHistoryGeneration);
        try
        {
            foreach (var id in BatchProgressIds())
            {
                try { File.Delete(BatchProgressPath(id)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _log.LogWarning(ex, "Could not remove batch progress from history");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "Could not list batch progress to clear history");
        }
    }

    /// <summary>
    /// Drops one finished conversion from the history (the card's X in Recent conversions). The files it made stay where
    /// they are: this only forgets the entry, unlike <see cref="ClearHistory"/> which forgets all of them.
    /// </summary>
    /// <returns>Whether the entry was in the history and has been removed.</returns>
    public bool RemoveHistory(HistoryEntry entry)
    {
        bool removed;
        lock (_saveLock)
            removed = History.Remove(entry);
        if (!removed)
            return false;
        Write(HistoryPath, History, FileeJsonContext.Default.ListHistoryEntry);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Replaces presets and profiles with factory defaults.</summary>
    public void ResetLibrary()
    {
        Presets = BuiltInData.CreatePresets();
        Profiles = BuiltInData.CreateProfiles();
        SaveLibrary();
    }

    /// <summary>
    /// Whether <see cref="ResetProfile"/> can put <paramref name="profile"/> back: only a built-in donut has a default
    /// state, and not when the reset would leave no profile for mixed selections (a built-in normal donut the user made
    /// the only mixed one).
    /// </summary>
    public bool CanResetProfile(ToolbarProfile profile) =>
        Profiles.Contains(profile)
        && BuiltInData.CreateProfiles().FirstOrDefault(p => p.Id == profile.Id) is { } builtIn
        && (builtIn.IsFallback || !profile.IsFallback || Profiles.Count(p => p.IsFallback) > 1);

    /// <summary>
    /// Puts one built-in donut back as a new library has it (name, slices of both faces and their order, extensions,
    /// normal or mixed) and leaves the other donuts alone. So no file type opens two donuts, an extension another normal donut takes
    /// now stays there. Presets are shared by every donut: the ones this donut drops stay in the library, edited ones
    /// keep their settings, and a built-in preset of its default slices that the user deleted comes back. A donut that
    /// changes kind moves to the border between the normal profiles and the mixed ones, the built-in mixed donut back
    /// to the head of the mixed ones (the catch-all).
    /// </summary>
    /// <returns>False when the profile can't be reset (<see cref="CanResetProfile"/>).</returns>
    public bool ResetProfile(ToolbarProfile profile)
    {
        if (!CanResetProfile(profile))
            return false;
        var builtIn = BuiltInData.CreateProfiles().Single(p => p.Id == profile.Id);
        RestoreBuiltInPresets([.. builtIn.PresetIds, .. builtIn.BackPresetIds ?? []]);

        // Extensions checked on a mixed-selection profile only limit that profile; they don't claim files.
        var claimed = Profiles.Where(p => p != profile && !p.IsFallback)
            .SelectMany(p => p.Extensions)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        profile.Name = builtIn.NameKey is null ? builtIn.Name : "";
        profile.NameKey = builtIn.NameKey;
        profile.Extensions = builtIn.IsFallback ? builtIn.Extensions : builtIn.Extensions.Where(e => !claimed.Contains(e)).ToList();
        profile.PresetIds = builtIn.PresetIds;
        profile.BackPresetIds = builtIn.BackPresetIds ?? [];
        if (profile.IsFallback != builtIn.IsFallback)
        {
            profile.IsFallback = builtIn.IsFallback;
            Profiles.Remove(profile);
            var index = Profiles.FindIndex(p => p.IsFallback);
            Profiles.Insert(index < 0 ? Profiles.Count : index, profile);
        }
        SaveLibrary();
        return true;
    }

    /// <summary>Adds back the built-in presets among <paramref name="ids"/> that the library no longer has, and those a
    /// built-in group among them fans out, each after the built-in preset before it (as a new library orders them).</summary>
    private void RestoreBuiltInPresets(IEnumerable<string> ids)
    {
        var defaults = BuiltInData.CreatePresets();
        var members = ids.SelectMany(id => defaults.FirstOrDefault(p => p.Id == id) is { IsGroup: true } group ? group.SubPresetIds : []);
        foreach (var id in ids.Concat(members).Distinct().Where(id => FindPreset(id) is null).ToList())
        {
            var at = defaults.FindIndex(p => p.Id == id);
            if (at < 0)
                continue;
            var after = defaults.Take(at).Select(p => Presets.FindIndex(existing => existing.Id == p.Id)).LastOrDefault(i => i >= 0, -1);
            Presets.Insert(after + 1, defaults[at]);
        }
    }

    public Preset? FindPreset(string id) => Presets.FirstOrDefault(p => p.Id == id);

    /// <summary>The preset <paramref name="id"/> when it converts (a group or tool doesn't), for every place that runs one.</summary>
    public Preset? FindConversion(string id) => Presets.FirstOrDefault(p => p.Id == id && !p.IsGroup && !p.IsTool);

    /// <summary>
    /// Exports presets and profiles to a shareable JSON file, without PDF passwords or paths to one's own pictures.
    /// </summary>
    public void Export(string path) => Export(path, BundleParts.Library);

    /// <summary>
    /// Exports the chosen <paramref name="parts"/> to a JSON file: the presets and toolbars (as above) and/or the app
    /// settings, only the ones <see cref="BundleSettings"/> lists, never those tied to this PC.
    /// </summary>
    public void Export(string path, BundleParts parts)
    {
        var library = parts.HasFlag(BundleParts.Library);
        Write(path, new PresetBundle
        {
            SettingsSchema = AppSettings.CurrentSchemaVersion,
            Presets = library ? Presets.Select(p => p.ForSharing()).ToList() : [],
            Profiles = library ? Profiles : [],
            Settings = parts.HasFlag(BundleParts.Settings) ? BundleSettings.From(Settings) : null,
        }, FileeJsonContext.Default.PresetBundle);
    }

    /// <summary>Reads a bundle file without importing it, to see which parts it has (<see cref="PartsOf"/>).</summary>
    public static PresetBundle ReadBundle(string path)
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize(stream, FileeJsonContext.Default.PresetBundle)
               ?? throw new InvalidDataException("Empty preset bundle.");
    }

    /// <summary>The parts <paramref name="bundle"/> has: presets or toolbars, and app settings.</summary>
    public static BundleParts PartsOf(PresetBundle bundle) =>
        (bundle.Presets is { Count: > 0 } || bundle.Profiles is { Count: > 0 } ? BundleParts.Library : BundleParts.None)
        | (bundle.Settings is not null ? BundleParts.Settings : BundleParts.None);

    /// <summary>
    /// Imports the presets and toolbars of a bundle (the app settings it may carry are not read). Items with an
    /// existing id are replaced, new ones added.
    /// </summary>
    /// <returns>Number of imported presets + profiles.</returns>
    public int Import(string path) => Import(path, BundleParts.Library).Items;

    /// <summary>
    /// Imports the chosen <paramref name="parts"/> of a bundle. Presets and toolbars: items with an existing id are
    /// replaced, new ones added. App settings: the theme, donut look, shortcuts, language, engine priority and
    /// turned-off fields replace the ones here, the excluded apps are added to them.
    /// </summary>
    /// <exception cref="SettingsFromNewerFileeException">The settings are from a newer Filee; nothing was changed.</exception>
    public ImportResult Import(string path, BundleParts parts)
    {
        var bundle = ReadBundle(path);
        var settings = parts.HasFlag(BundleParts.Settings) ? bundle.Settings : null;
        var settingsSchema = bundle.SettingsSchema ?? AppSettings.CurrentSchemaVersion;
        // Looked at before anything is changed: settings from a newer Filee may mean what this one can't read.
        if (settings is not null && settingsSchema > AppSettings.CurrentSchemaVersion)
            throw new SettingsFromNewerFileeException();

        var items = parts.HasFlag(BundleParts.Library) ? ImportLibrary(bundle) : 0;
        if (settings is not null)
        {
            settings.ApplyTo(Settings, settingsSchema);
            SaveSettings();
        }
        return new ImportResult(items, settings is not null);
    }

    private int ImportLibrary(PresetBundle bundle)
    {
        foreach (var preset in bundle.Presets)
        {
            // A path to a picture in someone else's bundle is not one of ours to open (a network share, say).
            preset.Image.ForgetBackdropPictures();
            // A watermark logo is a copy in the Filee folder of the computer that made the bundle.
            preset.ForgetWatermarkLogo();
            // Sending originals to the Recycle Bin / Trash is on only where this user ticked it on this PC (#1387).
            preset.Output.TrashOriginalAfterConvert = false;
            Presets.RemoveAll(p => p.Id == preset.Id);
            Presets.Add(preset);
        }
        // A bundle from a Filee before back faces has none: a built-in donut gets its default one, as on loading.
        SettingsMigrations.AddBackFaces(Presets, bundle.Profiles);
        // A bundle from a Filee before editable slides keeps its picture slides, as a library does on loading.
        if (bundle.SettingsSchema is null or < SettingsMigrations.EditableSlidesSchema)
            SettingsMigrations.KeepPictureSlides(bundle.Presets);
        // Mixed-selection profiles stay mixed: several may exist, and the catch-all is the first one with nothing
        // checked, so an imported one added at the end never replaces ours.
        foreach (var profile in bundle.Profiles)
        {
            Profiles.RemoveAll(p => p.Id == profile.Id);
            Profiles.Add(profile);
        }
        SaveLibrary();
        return bundle.Presets.Count + bundle.Profiles.Count;
    }

    /// <summary>Removes dangling preset references and guarantees at least one mixed-selection profile.</summary>
    private void EnsureConsistency()
    {
        Settings.Donut.GroupRingSize = DonutSettings.ClampGroupRingSize(Settings.Donut.GroupRingSize);
        Settings.Donut.GroupRingSpread = DonutSettings.ClampGroupRingSpread(Settings.Donut.GroupRingSpread);
        var ids = Presets.Select(p => p.Id).ToHashSet();
        foreach (var profile in Profiles)
        {
            profile.PresetIds = profile.PresetIds.Where(ids.Contains).Distinct().Take(ToolbarProfile.MaxSlices).ToList();
            // No back face known by now (a donut the user made, read from an older file): it has none.
            profile.BackPresetIds = (profile.BackPresetIds ?? []).Where(ids.Contains).Distinct().Take(ToolbarProfile.MaxSlices).ToList();
            // A hand-edited or out-of-range label size: back within the slider's range, on one of its steps.
            profile.LabelScale = ToolbarProfile.ClampLabelScale(profile.LabelScale);
        }
        // A Filee from before groups drops "kind" (and the presets) when it saves a group, which comes back as a
        // conversion to "group": still a group, now an empty one, rather than a conversion that can never run.
        foreach (var preset in Presets.Where(p => !p.IsGroup && p.TargetFormat == Preset.GroupTarget))
            preset.Kind = PresetKind.Group;
        // A group fans out conversions and tools (but never another group), each once, at most MaxSubPresets, and has no
        // target format an older Filee could run it with.
        var actions = Presets.Where(p => !p.IsGroup).Select(p => p.Id).ToHashSet();
        foreach (var group in Presets.Where(p => p.IsGroup))
        {
            group.SubPresetIds = group.SubPresetIds.Where(actions.Contains).Distinct().Take(Preset.MaxSubPresets).ToList();
            group.TargetFormat = Preset.GroupTarget;
        }

        // Several mixed profiles are fine (each limited to the extensions checked on it); none is not.
        if (!Profiles.Any(p => p.IsFallback))
        {
            var mixed = BuiltInData.CreateProfiles().First(p => p.IsFallback);
            mixed.PresetIds = mixed.PresetIds.Where(ids.Contains).ToList();
            mixed.BackPresetIds = (mixed.BackPresetIds ?? []).Where(ids.Contains).ToList();
            Profiles.Add(mixed);
        }
    }

    private T? Read<T>(string path, JsonTypeInfo<T> type) where T : class
    {
        if (!File.Exists(path))
            return null;
        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize(stream, type);
        }
        catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException)
        {
            // Keep the broken file for inspection and continue with defaults.
            _log.LogWarning(ex, "Could not read {Path}; using defaults", path);
            _unreadable.Add(path);
            try
            {
                File.Copy(path, path + ".broken", overwrite: true);
            }
            catch (IOException) { }
            return null;
        }
    }

    private void Write<T>(string path, T value, JsonTypeInfo<T> type)
    {
        lock (_saveLock)
        {
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            using (var stream = File.Create(temp))
                JsonSerializer.Serialize(stream, value, type);
            File.Move(temp, path, overwrite: true);
        }
    }
}

/// <summary>Upgrades settings written by older versions. Add one step per schema bump.</summary>
internal static class SettingsMigrations
{
    /// <summary>The schema that brought editable slides (#1150): presets saved before it keep their picture slides.</summary>
    internal const int EditableSlidesSchema = 140;

    /// <summary>
    /// The steps of the built-in engines (Filee 3.0) start at 200, so 2.x has the numbers up to 199 for its own. Builds of
    /// their branch had them at 150 to 168 until 2026-12-25 and saved schemas up to 168: these numbers say what the ones
    /// 50 higher do (<see cref="Renumbered"/>), and main's steps from 150 on haven't run. No released Filee has saved
    /// them. 150 to 157 are main's; when a release takes more numbers, this range starts after them.
    /// </summary>
    private static bool HasBranchNumbers(int schema) => schema is >= 158 and <= 168;

    /// <summary>
    /// Builds of the branch from before main's 147–149 (Filee 2.8.0) had steps of their own under those numbers and saved
    /// schemas 163–165 (2026-12-22 to 12-24): three more lower, and main's three steps haven't run either.
    /// </summary>
    private static bool HasEarlierNumbers(int schema) => schema is >= 163 and <= 165;

    /// <summary>The schema <paramref name="schema"/> is by today's numbers.</summary>
    private static int Renumbered(int schema) => HasEarlierNumbers(schema) ? schema + 53 : HasBranchNumbers(schema) ? schema + 50 : schema;

    /// <summary>
    /// Forgets an engine Filee no longer uses: its place in the order (the others keep theirs), the user's own copy and
    /// the update notice already shown.
    /// </summary>
    private static void RemoveEngine(AppSettings settings, string engine)
    {
        bool Is(string id) => id.Equals(engine, StringComparison.OrdinalIgnoreCase);
        settings.EnginePriority.RemoveAll(Is);
        foreach (var id in settings.EngineOwnCopies.Keys.Where(Is).ToList())
            settings.EngineOwnCopies.Remove(id);
        foreach (var id in settings.NotifiedEngineVersions.Keys.Where(Is).ToList())
            settings.NotifiedEngineVersions.Remove(id);
    }

    public static void Apply(AppSettings settings)
    {
        // v2: engines "pandoc-hwpx" (HWPX without Hancom Office, placed before "hancom" so HWPX saving needs
        //     no approval dialog) and "pandoc" (Markdown) were added.
        if (settings.SchemaVersion < 2)
        {
            InsertBefore(settings.EnginePriority, "pandoc-hwpx", "hancom");
            InsertBefore(settings.EnginePriority, "pandoc", "libreoffice");
        }

        // v3: the Hancom Office engine was removed (HWP <-> HWPX needs no approval dialog of 한글 any more)
        //     and "pandoc-hwpx" became "hwpx-writer" (DOCX is read without Pandoc).
        if (settings.SchemaVersion < 3)
        {
            settings.EnginePriority.Remove("hancom");
            var index = settings.EnginePriority.IndexOf("pandoc-hwpx");
            if (index >= 0)
                settings.EnginePriority[index] = "hwpx-writer";
        }

        // v4: built-in "markdown" engine (Markdig, no Pandoc needed); the "text" toolbar profile is added by
        //     ApplyToLibrary.
        if (settings.SchemaVersion < 4)
            InsertBefore(settings.EnginePriority, "markdown", "hwpx-writer");

        // v5: Microsoft Word automation was removed (Filee no longer uses software installed on the system) and the
        //     built-in "spreadsheet" engine (XLSX <-> CSV) was added; profiles are split by ApplyToLibrary.
        if (settings.SchemaVersion < 5)
        {
            settings.EnginePriority.Remove("word");
            InsertBefore(settings.EnginePriority, "spreadsheet", "hwpx-writer");
        }

        // v6: engines for the rest of the format catalog. Built-in ones go before Pandoc, optional downloads
        //     before LibreOffice (the fallback that stays last).
        if (settings.SchemaVersion < 6)
        {
            InsertBefore(settings.EnginePriority, "ooxml", "hwpx-writer");
            foreach (var id in new[] { "docx-writer", "pdf-text", "email", "vector", "icns", "font", "cad", "archive", "ebook", "ffmpeg" })
                InsertBefore(settings.EnginePriority, id, "pandoc");
            foreach (var id in new[] { "ghostscript", "calibre" })
                InsertBefore(settings.EnginePriority, id, "libreoffice");
        }

        // v12: built-in "subtitle" engine (SRT, ASS, WebVTT, SAMI, LRC, TTML, ...), before FFmpeg.
        if (settings.SchemaVersion < 12)
            InsertBefore(settings.EnginePriority, "subtitle", "ffmpeg");

        // v14: built-in "data" engine (JSON, YAML, TOML, XML, CSV, vCard), next to the e-mail engine.
        if (settings.SchemaVersion < 14 && !settings.EnginePriority.Contains("data"))
        {
            var email = settings.EnginePriority.IndexOf("email");
            if (email >= 0)
                settings.EnginePriority.Insert(email + 1, "data");
            else
                InsertBefore(settings.EnginePriority, "data", "pandoc");
        }

        // v15: built-in "model3d" engine (3D models: GLB, glTF, STL, OBJ, 3MF, PLY), after the CAD engine (else before
        //      the archive engine, else before Pandoc like the other built-in engines).
        if (settings.SchemaVersion < 15 && !settings.EnginePriority.Contains("model3d"))
        {
            var cad = settings.EnginePriority.IndexOf("cad");
            if (cad >= 0)
                settings.EnginePriority.Insert(cad + 1, "model3d");
            else
                InsertBefore(settings.EnginePriority, "model3d", settings.EnginePriority.Contains("archive") ? "archive" : "pandoc");
        }

        // v25: built-in "geo" engine (GeoJSON, KML, KMZ, GPX, Shapefile and CSV points), after the 3D models engine (else
        //      before the archive engine, else before Pandoc).
        if (settings.SchemaVersion < 25 && !settings.EnginePriority.Contains("geo"))
        {
            var models = settings.EnginePriority.IndexOf("model3d");
            if (models >= 0)
                settings.EnginePriority.Insert(models + 1, "geo");
            else
                InsertBefore(settings.EnginePriority, "geo", settings.EnginePriority.Contains("archive") ? "archive" : "pandoc");
        }

        // v18: built-in "pdf-slides" engine (PDF → PPTX, a picture of each page per slide), after "pdf-text".
        if (settings.SchemaVersion < 18 && !settings.EnginePriority.Contains("pdf-slides"))
        {
            var text = settings.EnginePriority.IndexOf("pdf-text");
            if (text >= 0)
                settings.EnginePriority.Insert(text + 1, "pdf-slides");
            else
                InsertBefore(settings.EnginePriority, "pdf-slides", "pandoc");
        }

        // v21: built-in "wic" engine (JPEG XR through the Windows Imaging Component), after the other built-in engines:
        //      no other engine reads JPEG XR, and higher up it would push the HWPX writer out of the ranks that win
        //      ties. (Schema 21 may be renumbered if another change takes it first.)
        if (settings.SchemaVersion < 21)
            InsertBefore(settings.EnginePriority, "wic", settings.EnginePriority.Contains("ffmpeg") ? "ffmpeg" : "pandoc");

        var from = Renumbered(settings.SchemaVersion);

        // v200: Unhwp is gone; the built-in "hwp-text" engine (HWP / HWPX → TXT, Markdown, HTML) takes its place in the
        //       order, so every other engine keeps its rank. (Built-in engines branch; was schema 58, then 89, then 95,
        //       then 100, then 102, then 147, then 150, there. May be renumbered again if another change
        //       takes it first.)
        if (from < 200)
            ReplaceEngine(settings.EnginePriority, "unhwp", "hwp-text");

        // v201 and v202 set the switch for Filee's renderer, which is always on since v219.

        // v219: rhwp is gone: Filee reads, writes and draws HWP and HWPX itself. Its id leaves the engine order (the
        //       others keep theirs), the user's own copies and the update notices already shown. Its two switches ("Use
        //       the Filee renderer", and LibreOffice for HWP before it) are no settings any more: what a file still says
        //       of them is ignored and not written back.
        if (from < 219)
            RemoveEngine(settings, "rhwp");

        // v220: 7-Zip is gone: Filee reads the archives it was for itself.
        if (from < 220)
            RemoveEngine(settings, "7zip");

        if (settings.Triggers.Count == 0)
            settings.Triggers = TriggerGesture.Defaults();

        settings.SchemaVersion = AppSettings.CurrentSchemaVersion;
    }

    /// <summary>Upgrades presets and profiles written with settings schema <paramref name="from"/>.</summary>
    /// <returns>True when something was added.</returns>
    public static bool ApplyToLibrary(int from, List<Preset> presets, List<ToolbarProfile> profiles)
    {
        var (earlierNumbers, branchNumbers) = (HasEarlierNumbers(from), HasBranchNumbers(from));
        from = Renumbered(from);
        var changed = false;
        // The fronts as read, before the steps below add slots to them: AddBackFaces compares these with the new defaults.
        var storedFronts = new Dictionary<string, List<string>>();
        foreach (var profile in profiles)
            storedFronts.TryAdd(profile.Id, [.. profile.PresetIds]);
        // v4: Markdown / TXT / HTML files get their own donut instead of the "mixed files" fallback. Skipped when
        //     the user already routes Markdown through a profile of their own.
        if (from < 4 && !profiles.Any(p => p.Id == "text" || (!p.IsFallback && p.Extensions.Contains("md", StringComparer.OrdinalIgnoreCase))))
        {
            var text = BuiltInData.ProfilesSchema58().Single(p => p.Id == "text");
            var ids = presets.Select(p => p.Id).ToHashSet();
            text.PresetIds = text.PresetIds.Where(ids.Contains).ToList();
            var fallback = profiles.FindIndex(p => p.IsFallback);
            profiles.Insert(fallback < 0 ? profiles.Count : fallback, text);
            changed = true;
        }

        // v5: spreadsheets and presentations get their own donuts (with XLSX / CSV targets) instead of sharing the
        //     documents donut, and the PDF donut drops targets only Word could produce (PDF → DOCX / HWPX / TXT).
        if (from < 5)
        {
            foreach (var preset in BuiltInData.SpreadsheetPresets().Where(p => presets.All(existing => existing.Id != p.Id)))
            {
                presets.Add(preset);
                changed = true;
            }

            var office = profiles.FirstOrDefault(p => p.Id == "office");
            var insertAt = office is null ? profiles.FindIndex(p => p.IsFallback) : profiles.IndexOf(office) + 1;
            var ids = presets.Select(p => p.Id).ToHashSet();
            foreach (var split in BuiltInData.ProfilesSchema58().Where(p => p.Id is "spreadsheets" or "presentations"))
            {
                if (profiles.Any(p => p.Id == split.Id))
                    continue;
                split.PresetIds = split.PresetIds.Where(ids.Contains).ToList();
                // The new donut takes over these extensions from the built-in documents donut, but not from
                // profiles the user made.
                changed |= office?.Extensions.RemoveAll(split.Extensions.Contains) > 0;
                if (profiles.Any(p => !p.IsFallback && p.Extensions.Intersect(split.Extensions, StringComparer.OrdinalIgnoreCase).Any()))
                    continue;
                insertAt = insertAt < 0 ? profiles.Count : insertAt;
                profiles.Insert(insertAt++, split);
                changed = true;
            }

            if (profiles.FirstOrDefault(p => p.Id == "pdf") is { } pdf)
                changed |= pdf.PresetIds.RemoveAll(id => id is "to-docx" or "to-hwpx" or "to-txt") > 0;
        }

        // v6: the rest of the format catalog (video, audio, e-books, archives, vector, CAD, fonts, more image and
        //     office formats). Built-in donuts learn their new extensions unless another donut already has them, the
        //     new donuts follow "text", PDF → DOCX is back on the PDF donut (built in now) and the mixed-files donut
        //     gets "compress into one ZIP".
        if (from < 6)
            changed |= AddCatalog(presets, profiles);

        // v7: conversions that already worked through another format but were on no donut. HWP as a target (through
        //     HWPX), PDF → Markdown / EPUB (through DOCX), Word → PNG, HWP → JPG / EPUB (through PDF / DOCX).
        if (from < 7)
        {
            foreach (var preset in BuiltInData.HwpPresets().Where(p => presets.All(existing => existing.Id != p.Id)))
            {
                presets.Add(preset);
                changed = true;
            }
            foreach (var (profile, preset, after) in Version7Offers)
                changed |= Offer(presets, profiles, profile, preset, after);
        }

        // v8: Settings → General has a default save location. "Same folder as the source" was the default until now,
        //     so presets still on it follow the new setting, which starts as the same folder: nothing moves until the
        //     user picks another default.
        if (from < 8)
        {
            foreach (var preset in presets.Where(p => p.Output.Location == OutputLocation.SameFolder))
            {
                preset.Output.Location = OutputLocation.Default;
                changed = true;
            }
        }

        // v9: PDF → one tall image (all pages stacked), on the PDF donut after JPG (issue #50), and a HEIC preset
        //     (written with FFmpeg), on no donut like AVIF.
        if (from < 9)
        {
            foreach (var id in new[] { "pdf-long-image", "to-heic" })
            {
                if (presets.Any(p => p.Id == id))
                    continue;
                presets.Add(BuiltInData.CreatePresets().Single(p => p.Id == id));
                changed = true;
            }
            changed |= Offer(presets, profiles, "pdf", "pdf-long-image", "to-jpg");
        }

        // v10: "Remove background" (signatures, stamps, logos → transparent PNG), on no donut like HEIC: users add it
        //      in Settings → Toolbar.
        if (from < 10 && presets.All(p => p.Id != "remove-background"))
        {
            presets.Add(BuiltInData.CreatePresets().Single(p => p.Id == "remove-background"));
            changed = true;
        }

        // v11: more document formats (Org, AsciiDoc, Typst, ... through Pandoc; flat OpenDocument, templates,
        //      ClarisWorks, ... through LibreOffice; KEPUB built in). Built-in donuts learn the new extensions unless
        //      another donut already has them, and the e-books donut gets KEPUB after MOBI.
        if (from < 11)
        {
            if (presets.All(p => p.Id != "to-kepub"))
            {
                presets.Add(BuiltInData.CreatePresets().Single(p => p.Id == "to-kepub"));
                changed = true;
                changed |= Offer(presets, profiles, "ebooks", "to-kepub", "to-mobi");
            }
            changed |= LearnExtensions(profiles, out _);
        }

        // v12: HEVC / AV1 video, ALAC and the new audio formats (WavPack, TTA, APE, DSD, ...), and a subtitles donut
        //      after the audio donut. The video donut offers "MP4 HEVC" and "Extract subtitles".
        if (from < 12)
            changed |= AddCodecsAndSubtitles(presets, profiles);

        // v13: more image formats (APNG, MNG, QOI, DDS, DICOM, OpenEXR, …, Fujifilm's .hif): the images donut learns
        //      their extensions unless another donut already has them.
        if (from < 13)
            changed |= LearnExtensions(profiles, out _);

        // v14: structured data (JSON, YAML, TOML, XML, vCard) gets its own donut after "fonts", Outlook MSG joins
        //      the documents donut next to EML, and the spreadsheets donut gets JSON after CSV.
        if (from < 14)
            changed |= AddData(presets, profiles);

        // v15: 3D models (GLB, glTF, STL, OBJ, 3MF, PLY) get presets and their own donut after "data" (else after
        //      "fonts", else before the mixed-files one), with the extensions no donut of the user takes yet.
        if (from < 15)
            changed |= AddModels(presets, profiles);

        // v16: raster → SVG tracing ("Trace to SVG" in colour, "Line art to SVG" in black), on the images donut after
        //      PDF.
        if (from < 16)
        {
            foreach (var preset in BuiltInData.TracePresets().Where(p => presets.All(existing => existing.Id != p.Id)))
            {
                presets.Add(preset);
                changed = true;
            }
            changed |= Offer(presets, profiles, "images", "trace-svg", "to-pdf");
            changed |= Offer(presets, profiles, "images", "trace-line-art", "trace-svg");
        }

        // v17: rotate / flip presets and the "Rotate" / "Flip" groups that fan them out, on no donut, after "Remove
        // background" as in a new library. Present already but saved since by a Filee before 17 (it reads and writes
        // an older schema, so back and forth between versions comes here again): that one dropped what it didn't
        // know, the rotation and the group, and left a preset that re-encodes unturned. Those parts are put back, the
        // user's own changes (name, quality, file names) stay.
        if (from < 17)
        {
            var at = presets.FindIndex(p => p.Id == "remove-background");
            at = at < 0 ? presets.Count : at + 1;
            foreach (var tool in BuiltInData.ImageToolPresets())
            {
                if (presets.FirstOrDefault(p => p.Id == tool.Id) is not { } existing)
                {
                    presets.Insert(Math.Min(at++, presets.Count), tool);
                    changed = true;
                }
                else if (tool.IsGroup && !existing.IsGroup)
                {
                    existing.Kind = PresetKind.Group;
                    existing.SubPresetIds = [.. tool.SubPresetIds];
                    existing.TargetFormat = tool.TargetFormat;
                    changed = true;
                }
                else if (!tool.IsGroup && !existing.Image.TurnsOrMirrors)
                {
                    existing.Image.Rotation = tool.Image.Rotation;
                    existing.Image.Flip = tool.Image.Flip;
                    changed = true;
                }
            }
        }

        // v18: PDF → PPTX ("PPTX (slides)", a picture of each page per slide), on the PDF donut after DOCX. The default
        //      PDF donut is full: one the user never changed takes it in place of TIFF, as a new library has it; a donut
        //      the user changed gets it when it has room.
        if (from < 18)
            changed |= AddPdfSlides(presets, profiles);
        // v19: "Extract frames" (every frame of a video as PNG or JPG pictures in a folder), on no donut, after "PPTX
        //      (slides)" or "Split PDF" as in a new library: a long video gives thousands of files, so users add them in
        //      Settings → Toolbar.
        if (from < 19)
        {
            var at = presets.FindIndex(p => p.Id == "pdf-slides");
            if (at < 0)
                at = presets.FindIndex(p => p.Id == "pdf-split");
            at = at < 0 ? presets.Count : at + 1;
            foreach (var preset in BuiltInData.FramePresets())
            {
                if (presets.Any(p => p.Id == preset.Id))
                    continue;
                presets.Insert(Math.Min(at++, presets.Count), preset);
                changed = true;
            }
        }
        // v20: "Compress PDF" (PDF → a smaller PDF), after "Split PDF" as in a new library, on no donut: the PDF donut
        //      is full. Present already but saved since by a Filee before 20 (back and forth between versions): that
        //      one dropped the compression level and left a preset that copies the pages, so the level is put back.
        if (from < 20)
        {
            foreach (var compress in BuiltInData.PdfCompressionPresets())
            {
                if (presets.FirstOrDefault(p => p.Id == compress.Id) is { } existing)
                {
                    if (existing.Pdf.Compression == PdfCompression.None && existing.TargetFormat == compress.TargetFormat)
                    {
                        existing.Pdf.Compression = compress.Pdf.Compression;
                        changed = true;
                    }
                    continue;
                }
                var split = presets.FindIndex(p => p.Id == "pdf-split");
                presets.Insert(split < 0 ? presets.Count : split + 1, compress);
                changed = true;
            }
        }
        // v21: JPEG XR (.jxr, .wdp, .hdp; HDR screenshots of Windows): the images donut learns the extensions unless
        //      another donut already has them.
        if (from < 21)
            changed |= LearnExtensions(profiles, out _, ["jxr", "wdp", "hdp"]);
        // v22: FBX models (read only) open from the 3D donut: it learns ".fbx" unless a donut of the user already
        //      takes it. Other extensions the user removed from a built-in donut stay removed.
        if (from < 22)
            changed |= LearnExtensions(profiles, out _, ["fbx"]);
        // v23: MHTML web archives (.mhtml, .mht; read only) open from the text donut next to HTML, unless a donut of
        //      the user already takes them.
        if (from < 23)
            changed |= LearnExtensions(profiles, out _, ["mhtml", "mht"]);
        // v24: macro-enabled PowerPoint templates (.potm) open from the presentation donut next to POTX, unless a donut
        //      of the user already takes them.
        if (from < 24)
            changed |= LearnExtensions(profiles, out _, ["potm"]);
        // v25: geospatial vector data (Shapefile, GeoJSON, KML, KMZ, GPX) gets presets and its own donut after "models"
        //      (else after "data", else after "fonts"), with the extensions no donut of the user takes yet.
        if (from < 25)
            changed |= AddGeo(presets, profiles);
        // v26: interactive "Crop" tool, after "Remove background" as in a new library, on no donut: users add it in
        //      Settings → Toolbar. Present already but saved since by a Filee before 26: that one read the unknown
        //      kind as a Group, dropped the target format and left an empty group. Kind and target format are put back,
        //      the user's own changes (name, file name pattern) stay.
        if (from < 26)
        {
            if (BuiltInData.CreatePresets().FirstOrDefault(p => p.Id == "tool-crop") is { } crop)
            {
                if (presets.FirstOrDefault(p => p.Id == "tool-crop") is not { } existing)
                {
                    var at = presets.FindIndex(p => p.Id == "remove-background");
                    presets.Insert(at < 0 ? presets.Count : at + 1, crop);
                    changed = true;
                }
                else if (existing.Kind != PresetKind.Tool)
                {
                    existing.Kind = PresetKind.Tool;
                    existing.TargetFormat = crop.TargetFormat;
                    existing.SubPresetIds = [];
                    changed = true;
                }
            }
        }
        // v27: OFD documents (.ofd; read only: e-invoices, official documents) open from the office donut, unless a
        //      donut of the user already takes them.
        if (from < 27)
            changed |= LearnExtensions(profiles, out _, ["ofd"]);
        // v28: "One ZIP" on the archives donut after "Extract", to pack several archives into one. A donut
        //      the user filled up, or a library without the preset, stays as it is.
        if (from < 28)
            changed |= Offer(presets, profiles, "archives", "zip-all", "extract");
        // v29: "Extract live video" (the video of a Live / Motion Photo as MP4), after "Extract frames" as in a new
        //      library, on no donut: the images donut is full. Present already but saved since by a Filee before 29:
        //      that one dropped the option and left a plain MP4 preset, so it is put back. The images donut learns
        //      ".livp" (iPhone Live Photos downloaded from iCloud) unless a donut of the user already takes it.
        if (from < 29)
        {
            foreach (var motion in BuiltInData.MotionPhotoPresets())
            {
                if (presets.FirstOrDefault(p => p.Id == motion.Id) is { } existing)
                {
                    if (!existing.Media.ExtractMotionPhoto && existing.TargetFormat == motion.TargetFormat)
                    {
                        existing.Media.ExtractMotionPhoto = true;
                        changed = true;
                    }
                    continue;
                }
                var at = presets.FindIndex(p => p.Id == "extract-frames-jpg");
                presets.Insert(at < 0 ? presets.Count : at + 1, motion);
                changed = true;
            }
            changed |= LearnExtensions(profiles, out _, ["livp"]);
        }
        // v30: every donut gets a back face, which Tab (or the mouse wheel) flips the open donut to. A built-in donut
        //      whose front as read is still exactly the new default front gets the new default back face (except
        //      presentations, CAD, mixed and text, see AddBackFaces), any other built-in donut the schema 58 one (both
        //      with the presets the library still has), a donut the user made none; no front changes. Also at a later
        //      schema when a donut has no back face at all, not even an empty one: a Filee before 30 saved the library
        //      since and dropped what it didn't know, so the built-in back faces come back. One the user emptied is
        //      saved empty and stays so.
        if (from < 30 || profiles.Any(p => p.BackPresetIds is null))
            changed |= AddBackFaces(presets, profiles, storedFronts);
        // v31: "Live Photo (iPhone)" and "Motion Photo (Android)" (a clip of a video as a moving photo), after "Extract
        //      Live Photo video" as in a new library, and on the back of the video donut after "Extract frames" when it
        //      has room and the user hasn't put them elsewhere on it. Present already but saved since by a Filee before
        //      31: that one dropped the option and left a plain JPG preset, so it is put back.
        if (from < 31)
        {
            if (profiles.FirstOrDefault(p => p.Id == "video") is { BackPresetIds: { } back })
            {
                var missing = BuiltInData.LivePhotoPresets().Select(p => p.Id).Where(id => !back.Contains(id)).ToList();
                if (missing.Count > 0 && back.Count + missing.Count <= ToolbarProfile.MaxSlices)
                {
                    var after = back.IndexOf("extract-frames-jpg");
                    back.InsertRange(after < 0 ? back.Count(id => id != "zip-all") : after + 1, missing);
                    changed = true;
                }
            }
            foreach (var live in BuiltInData.LivePhotoPresets())
            {
                if (presets.FirstOrDefault(p => p.Id == live.Id) is { } existing)
                {
                    if (existing.Media.LivePhoto == LivePhotoKind.None && existing.TargetFormat == live.TargetFormat)
                    {
                        existing.Media.LivePhoto = live.Media.LivePhoto;
                        changed = true;
                    }
                    continue;
                }
                var at = presets.FindLastIndex(p => p.Id is "extract-motion" or "live-photo-iphone" or "extract-frames-jpg");
                presets.Insert(at < 0 ? presets.Count : at + 1, live);
                changed = true;
            }
        }
        // v32: logs and script source, Video CD DAT and Workbench archives learn their donuts; custom claims stay put.
        if (from < 32)
            changed |= LearnExtensions(profiles, out _, ["log", "py", "pac", "bat", "command", "dat", "wbpz"]);
        // v33: HAR network logs and raw H.265 / H.264 camera streams learn their donuts (custom claims stay put), and
        //      "Trim transparent borders" comes in after "Remove background".
        if (from < 33)
        {
            changed |= LearnExtensions(profiles, out _, ["har", "h265", "265", "hevc", "h264", "264"]);
            // "Trim transparent borders" after "Remove background", in the library and on the images donut's back face
            // when it has room and the user hasn't put it there.
            if (BuiltInData.TrimPresets().Single() is var trim && presets.All(p => p.Id != trim.Id))
            {
                var at = presets.FindIndex(p => p.Id == "remove-background");
                presets.Insert(at < 0 ? presets.Count : at + 1, trim);
                changed = true;
            }
            if (profiles.FirstOrDefault(p => p.Id == "images") is { BackPresetIds: { } back } images
                && !back.Contains("trim-transparent") && !images.PresetIds.Contains("trim-transparent")
                && back.Count < ToolbarProfile.MaxSlices)
            {
                var after = back.IndexOf("remove-background");
                back.Insert(after < 0 ? back.Count(id => id != "zip-all") : after + 1, "trim-transparent");
                changed = true;
            }
        }
        // v34: Lua scripts and CSS style sheets learn the text donut; custom claims stay put.
        if (from < 34)
            changed |= LearnExtensions(profiles, out _, ["lua", "css"]);
        // v35: HP-GL plot files learn their donut; custom claims stay put.
        if (from < 35)
            changed |= LearnExtensions(profiles, out _, ["plt", "hpgl", "hpg", "hgl"]);
        // v36: iCalendar (.ics, .ical) on the data donut, and "iCalendar" (CSV → ICS) after "vCard" on the back of the
        //      spreadsheets donut when it has room; custom claims stay put.
        if (from < 36)
        {
            changed |= LearnExtensions(profiles, out _, ["ics", "ical"]);
            changed |= AddCalendarPreset(presets, profiles);
        }
        // v37: everyday tools (compress image / video / audio, video from images, extract audio, merge videos / audio,
        //      remove metadata), after "Motion Photo (Android)" as in a new library, and on the back faces of the
        //      built-in donuts before "One ZIP" where they have room and the user hasn't put them there already.
        //      "Extract audio" replaces the plain M4A slice on the video donut's back.
        if (from < 37)
            changed |= AddMediaTools(presets, profiles);
        // v38 taught the vector donut Tajima embroidery designs (.dst); v143 gives them a donut of their own.
        // v39: PowerShell scripts (.ps1) learn the text donut; custom claims stay put.
        if (from < 39)
            changed |= LearnExtensions(profiles, out _, ["ps1"]);
        // v40: "Searchable PDF" (text recognition), after "Compress PDF" as in a new library, on no donut.
        if (from < 40 && !presets.Any(p => p.Id == "searchable-pdf"))
        {
            var at = presets.FindIndex(p => p.Id == "compress-pdf");
            presets.Insert(at < 0 ? presets.Count : at + 1, BuiltInData.OcrPresets().Single());
            changed = true;
        }
        // v41: PNG/JPEG download aliases learn the images donut; custom claims stay put.
        if (from < 41)
            changed |= LearnExtensions(profiles, out _, ["png_large", "jpg_large"]);
        // v42: the print studio for XLSX → PDF (a tool), after "Crop" as in a new library, and first on the back of the
        //      spreadsheets donut when it has room and the user hasn't put it on either face.
        if (from < 42)
        {
            const string id = "tool-sheet-studio";
            if (presets.All(p => p.Id != id))
            {
                var at = presets.FindIndex(p => p.Id == "tool-crop");
                presets.Insert(at < 0 ? presets.Count : at + 1, BuiltInData.CreatePresets().Single(p => p.Id == id));
                changed = true;
            }
            if (profiles.FirstOrDefault(p => p.Id == "spreadsheets") is { BackPresetIds: { } back } spreadsheets
                && !back.Contains(id) && !spreadsheets.PresetIds.Contains(id) && back.Count < ToolbarProfile.MaxSlices)
            {
                back.Insert(0, id);
                changed = true;
            }
        }
        // v43: FITS astronomy pictures (.fits, .fts) learn the images donut; custom claims stay put. (Schema 43 may be
        //      renumbered if another change takes it first.)
        if (from < 43)
            changed |= LearnExtensions(profiles, out _, ["fits", "fts"]);
        // v44: CRI USM game videos (.usm) learn the video donut; custom claims stay put.
        if (from < 44)
            changed |= LearnExtensions(profiles, out _, ["usm"]);
        // v45: "Cut a clip" (a part of a video as a file of its own), after "Motion Photo (Android)" as in a new library,
        //      and first on the back of the video donut in place of FLAC (which stays in the library), when the user
        //      hasn't put it elsewhere on the donut and the face has room.
        //      Present already but saved since by a Filee before 45: that one dropped the tool's name, which made it a
        //      crop, so it is put back. The user's own changes (name, file name pattern) stay.
        if (from < 45)
            changed |= AddClipTool(presets, profiles);
        // v46: one "Edit" slice on the back of the PDF donut fans out the common lossless page tools. Existing
        //      customised backs keep their layout; the group is offered at the start when there is room.
        if (from < 46)
        {
            var ids = new[] { "tool-pdf-crop", "tool-pdf-pages", "tool-pdf-add", "pdf-rotate-left", "pdf-rotate-right", "pdf-edit" };
            var defaults = BuiltInData.CreatePresets();
            foreach (var id in ids.Where(id => presets.All(p => p.Id != id)))
            {
                var item = defaults.Single(p => p.Id == id);
                var at = defaults.FindIndex(p => p.Id == id);
                var after = defaults.Take(at).Select(p => presets.FindIndex(existing => existing.Id == p.Id)).LastOrDefault(i => i >= 0, -1);
                presets.Insert(after + 1, item);
                changed = true;
            }
            if (profiles.FirstOrDefault(p => p.Id == "pdf") is { BackPresetIds: { } back } pdf
                && !pdf.PresetIds.Contains("pdf-edit") && !back.Contains("pdf-edit")
                && back.Count < ToolbarProfile.MaxSlices)
            {
                back.Insert(0, "pdf-edit");
                changed = true;
            }
        }
        // v47: .fit learns the geospatial donut and .fon the fonts donut; custom claims stay put.
        if (from < 47)
            changed |= LearnExtensions(profiles, out _, ["fit", "fon"]);
        // v48: fragmented MP4 pieces (.m4s) learn the video donut; custom claims stay put.
        if (from < 48)
            changed |= LearnExtensions(profiles, out _, ["m4s"]);
        // v49: SQL (#607, which came without a migration), AutoHotkey, INI, RouterOS exports and .cmd batch scripts learn
        //      the text donut; custom claims stay put.
        if (from < 49)
            changed |= LearnExtensions(profiles, out _, ["sql", "ahk", "ini", "rsc", "cmd"]);
        // v50: Dahua DVR recordings (.dav) learn the video donut; custom claims stay put.
        if (from < 50)
            changed |= LearnExtensions(profiles, out _, ["dav"]);
        // v51: "Edit pictures" (size, format, turn and colour chosen each time, #584), after "Crop" as in a new library,
        //      and on the front of the images donut after "Half size" when that is there, the user hasn't put the tool
        //      elsewhere on the donut and the face has room.
        //      Present already but saved since by a Filee before 45 (2.0): that one dropped the tool's name, which made it
        //      a crop, so it is put back. 2.1 keeps the name (the slice is greyed out there, as a tool it doesn't know).
        if (from < 51)
            changed |= AddImageEditTool(presets, profiles);
        // v52: "Pixelate / blur", after "Edit pictures" (else "Crop") as in a new library, and on the images donut after
        //      "Half size" (after "Edit pictures" when that follows it) when the front has room, else at the end of the
        //      back face when that has room. A front without "Half size" was laid out by the user and is left alone (the
        //      tool is in the library); one who put the tool somewhere on the donut keeps it there.
        //      Present already but saved since by a Filee before 45 (2.0): that one dropped the tool's name, which made it
        //      a crop, so it is put back. 2.1 keeps the name (the slice is greyed out there, as a tool it doesn't know).
        if (from < 52)
            changed |= AddHideTool(presets, profiles);
        // v53: "Merge images" (#645), after "Merge audio" as in a new library, and on the back of the images donut before
        //      "Merge PDF" when the user hasn't put it on either face: in a free slot, or in place of "GIF" (which stays in
        //      the library) on a full face. Present already but saved since by a Filee before 53: that one dropped the option and left a
        //      plain "same format" preset, so it is put back.
        if (from < 53)
            changed |= AddMergeImages(presets, profiles);
        // v54: the first part of split archives and files (.001, .7z.001, .zip.001, .tar.001, #653) learns the archive
        //      donut; custom claims stay put.
        if (from < 54)
            changed |= LearnExtensions(profiles, out _, ["001", "7z.001", "zip.001", "tar.001"]);
        // v55: Apple Voice Memos recordings (.qta, #646) learn the audio donut; custom claims stay put.
        if (from < 55)
            changed |= LearnExtensions(profiles, out _, ["qta"]);
        // v56: Bink videos (.bik, #751) learn the video donut; custom claims stay put.
        if (from < 56)
            changed |= LearnExtensions(profiles, out _, ["bik"]);
        // v57: "Caption" preset (Whisper AI) outputs SRT directly; added to Video and Audio donut profiles
        if (from < 57)
            changed |= AddCaptionPreset(presets, profiles);
        // v58: C, C++ and C# source files (#864, #828) learn the text donut; custom claims stay put. (Schema 58 may be
        //      renumbered if another change takes it first.)
        if (from < 58)
            changed |= LearnExtensions(profiles, out _, ["c", "h", "cpp", "cc", "cxx", "hpp", "hh", "hxx", "cs"]);
        // v59: "Crop video" (#830): its group and presets join the library after "Cut a clip". No donut gets a slot (#806:
        //      new defaults are for new installs); the user places it from the palette. (Schema 59 may be renumbered if
        //      another change takes it first.)
        if (from < 59)
            changed |= AddCropVideo(presets);
        // v60: the "Annotate" tool, in the palette only, after "Pixelate / blur" as in a new library (at the end
        //      without it).
        if (from < 60 && presets.All(p => p.Id != BuiltInData.AnnotateId))
        {
            var hide = presets.FindIndex(p => p.Id == BuiltInData.HidePresets().Single().Id);
            presets.InsertRange(hide < 0 ? presets.Count : hide + 1, BuiltInData.AnnotatePresets());
            changed = true;
        }
        // v61: Dart and HiveQL sources (#980, #997) learn the text donut, Krita files (#903) the images donut; custom
        //      claims stay put.
        if (from < 61)
            changed |= LearnExtensions(profiles, out _, ["dart", "hql", "kra"]);
        // v62: Minecraft packs and Modrinth modpacks (#824, #898): their presets join the library after "TAR" (no donut gets
        //      a slot, #806), and the archives donut learns their extensions; custom claims stay put.
        if (from < 62)
        {
            changed |= AddGamePacks(presets);
            changed |= LearnExtensions(profiles, out _, ["mcpack", "mcaddon", "mcworld", "mctemplate", "mrpack"]);
        }
        // v63: "Pages per sheet" (#737): its group and presets join the library after the PDF "Edit" group (no donut gets
        //      a slot, #806). (Schema 63 may be renumbered if another change takes it first.)
        if (from < 63)
            changed |= AddPdfSheets(presets);
        // v64: the "Add background" tool, in the palette only, after "Annotate" as in a new library (at the end
        //      without it). (Schema 64 may be renumbered if another change takes it first.)
        if (from < 64 && presets.All(p => p.Id != BuiltInData.BackgroundId))
        {
            var annotate = presets.FindIndex(p => p.Id == BuiltInData.AnnotateId);
            presets.InsertRange(annotate < 0 ? presets.Count : annotate + 1, BuiltInData.BackgroundPresets());
            changed = true;
        }
        // v65: DBML database schemas (#854) learn the text donut; custom claims stay put. (Schema 65 may be renumbered if
        //      another change takes it first.)
        if (from < 65)
            changed |= LearnExtensions(profiles, out _, ["dbml"]);
        // v66: Krita's backups (.kra~, #1077) learn the images donut; custom claims stay put. (Schema 66 may be renumbered
        //      if another change takes it first.)
        if (from < 66)
            changed |= LearnExtensions(profiles, out _, ["kra~"]);
        // v67: FLIC animations (.flc, .fli, #940) learn the video donut; custom claims stay put. (Schema 67 may be
        //      renumbered if another change takes it first.)
        if (from < 67)
            changed |= LearnExtensions(profiles, out _, ["flc", "fli"]);
        // v68: signed files (.p7m, #1010) learn the documents donut; custom claims stay put. (Schema 68 may be
        //      renumbered if another change takes it first.)
        if (from < 68)
            changed |= LearnExtensions(profiles, out _, ["p7m"]);
        // v69: the Translate preset (#1160), which no step brought to libraries saved before it existed, after the
        //      built-in preset before it as in a new library; no donut gets a slot (#806). (Schema 69 may be renumbered
        //      if another change takes it first.)
        if (from < 69 && presets.All(p => p.Id != "translate"))
            changed |= AddTranslatePreset(presets);
        // v70: JPEG .jif files (#1184) learn the images donut without taking custom claims.
        if (from < 70)
            changed |= LearnExtensions(profiles, out _, ["jif"]);
        // v71: Java source files (#1176) learn the text donut; custom claims stay put.
        if (from < 71)
            changed |= LearnExtensions(profiles, out _, ["java"]);
        // v72: the "Metadata" tool, in the palette only, after "Add background" as in a new library (at the end
        //      without it). (Schema 72 may be renumbered if another change takes it first.)
        if (from < 72 && presets.All(p => p.Id != BuiltInData.MetadataId))
        {
            var background = presets.FindIndex(p => p.Id == BuiltInData.BackgroundId);
            presets.InsertRange(background < 0 ? presets.Count : background + 1, BuiltInData.MetadataPresets());
            changed = true;
        }
        // v73: the "Upscale" tool, in the palette only, after "Metadata" (or "Add background") as in a new library (at
        //      the end without either, #806).
        if (from < 73 && presets.All(p => p.Id != BuiltInData.UpscaleId))
        {
            var after = presets.FindIndex(p => p.Id == BuiltInData.MetadataId);
            if (after < 0)
                after = presets.FindIndex(p => p.Id == BuiltInData.BackgroundId);
            presets.InsertRange(after < 0 ? presets.Count : after + 1, BuiltInData.UpscalePresets());
            changed = true;
        }
        // v74: folder inputs have their own small ISO donut; existing archive donuts remain untouched. (Schema 74 may
        //      be renumbered if another change takes it first.)
        if (from < 74)
        {
            var hadIsoPreset = presets.Any(p => p.Id == "to-iso");
            if (presets.All(p => p.Id != "to-iso"))
            {
                var at = presets.FindIndex(p => p.Id == "zip-all");
                presets.Insert(at >= 0 ? at : presets.Count, BuiltInData.CreatePresets().Single(p => p.Id == "to-iso"));
                changed = true;
            }
            // A library already containing our ISO preset may have deliberately removed its Folders donut.
            if (!hadIsoPreset && profiles.All(p => p.Id != "folders"))
            {
                var at = profiles.FindIndex(p => p.Id == "archives");
                if (at >= 0) at++;
                else { at = profiles.FindIndex(p => p.IsFallback); if (at < 0) at = profiles.Count; }
                profiles.Insert(at, BuiltInData.CreateProfiles().Single(p => p.Id == "folders"));
                changed = true;
            }
        }
        // v75: property lists (#1256) learn the data donut; custom claims stay put.
        if (from < 75)
            changed |= LearnExtensions(profiles, out _, ["plist"]);
        // v76: QuickTime movies saved as .quicktime (#1283) learn the video donut and Insta360 .insp photos (#711) the
        //      images donut; custom claims stay put.
        if (from < 76)
            changed |= LearnExtensions(profiles, out _, ["quicktime", "insp"]);
        // v77: OpenStreetMap XML (.osm, #713) learns the geospatial donut; custom claims stay put.
        if (from < 77)
            changed |= LearnExtensions(profiles, out _, ["osm"]);
        // v78: Windows programs and libraries (.exe, .dll, #1188), read as their icon, learn the images donut; custom
        //      claims stay put.
        if (from < 78)
            changed |= LearnExtensions(profiles, out _, ["exe", "dll"]);
        // v79: iPhone ringtones (#1291): M4R files learn the audio donut (custom claims stay put), and the "iPhone
        //      ringtone" preset comes to libraries saved before it existed, after the built-in preset before it as in a
        //      new library; no donut gets a slot (#806).
        if (from < 79)
        {
            changed |= LearnExtensions(profiles, out _, ["m4r"]);
            if (presets.All(p => p.Id != BuiltInData.RingtoneId))
                changed |= AddLikeNewLibrary(presets, BuiltInData.RingtoneId);
        }
        // v80: the "PDF/A" preset (#1367) comes to libraries saved before it existed, after the built-in preset before it
        //      as in a new library; no donut gets a slot. (Schema 80 may be renumbered if another change takes it first.)
        if (from < 80 && presets.All(p => p.Id != BuiltInData.PdfAId))
            changed |= AddLikeNewLibrary(presets, BuiltInData.PdfAId);
        // v81: tracker modules (.xm, .it, .s3m, #1376) learn the audio donut; custom claims stay put. (Schema 81 may be
        //      renumbered if another change takes it first.)
        if (from < 81)
            changed |= LearnExtensions(profiles, out _, ["xm", "it", "s3m"]);
        // v82: Adobe extension packages (.zxp, #1382) learn the archives donut; custom claims stay put. (Schema 82 may be
        //      renumbered if another change takes it first.)
        if (from < 82)
            changed |= LearnExtensions(profiles, out _, ["zxp"]);
        // v83: MP4 videos saved as .mpg4 (#1397) learn the video donut; custom claims stay put. (Schema 83 may be
        //      renumbered if another change takes it first.)
        if (from < 83)
            changed |= LearnExtensions(profiles, out _, ["mpg4"]);
        // v84: restore folder compression (#1345) on the unchanged ISO-only default, preserving custom layouts.
        if (from < 84 && profiles.FirstOrDefault(p => p.Id == "folders") is { } folders
            && folders.PresetIds.SequenceEqual(new[] { "to-iso" }) && (folders.BackPresetIds?.Count ?? 0) == 0)
        {
            foreach (var id in new[] { "to-zip", "zip-all" })
                if (presets.Any(p => p.Id == id)) { folders.PresetIds.Add(id); changed = true; }
        }
        // v85: Windows animated cursors (.ani, #1365) learn the images donut; custom claims stay put.
        if (from < 85)
            changed |= LearnExtensions(profiles, out _, ["ani"]);
        // v86: Paint.NET pictures (.pdn) learn the images donut; custom claims stay put.
        if (from < 86)
            changed |= LearnExtensions(profiles, out _, ["pdn"]);
        // v87: Arduino and Processing sketches (.ino, .pde) learn the text donut; custom claims stay put. (Schema 87 may
        //      be renumbered if another change takes it first.)
        if (from < 87)
            changed |= LearnExtensions(profiles, out _, ["ino", "pde"]);
        // v88: NuGet packages (.nupkg, .snupkg, #1465), split-APK containers (.apks, .xapk, .apkm) and Android App
        //      Bundles (.aab, #1464) learn the archives donut; custom claims stay put. (Schema 88 may be renumbered if
        //      another change takes it first.)
        if (from < 88)
            changed |= LearnExtensions(profiles, out _, ["nupkg", "snupkg", "apks", "xapk", "apkm", "aab"]);
        // v89: KuGou lyrics (.krc, #1296) learn the subtitles donut; custom claims stay put. (Schema 89 may be renumbered
        //      if another change takes it first.)
        if (from < 89)
            changed |= LearnExtensions(profiles, out _, ["krc"]);
        // v90: Wisenet WAVE / Nx Witness exports (.nov) learn the video donut; custom claims stay put.
        if (from < 90)
            changed |= LearnExtensions(profiles, out _, ["nov"]);
        // v91: Gerber PCB layers learn the CAD donut; custom claims stay put.
        if (from < 91)
            changed |= LearnExtensions(profiles, out _, ["gbr", "ger", "gtl", "gbl", "gto", "gbo", "gts", "gbs", "gtp", "gbp", "gko", "gm1"]);
        // v92: Obsidian's boards (.canvas, JSON Canvas) learn the vector donut; custom claims stay put.
        if (from < 92)
            changed |= LearnExtensions(profiles, out _, ["canvas"]);
        // v93: G-code toolpaths (.gcode, .gco, .ngc) learn the CAD donut; custom claims stay put.
        if (from < 93)
            changed |= LearnExtensions(profiles, out _, ["gcode", "gco", "ngc"]);
        // v94: Valve textures (.vtf) learn the images donut; custom claims stay put.
        if (from < 94)
            changed |= LearnExtensions(profiles, out _, ["vtf"]);
        // v95: Windows app packages and bundles learn the archives donut, without taking custom claims (#1521).
        if (from < 95)
            changed |= LearnExtensions(profiles, out _, ["msix", "appx", "msixbundle", "appxbundle"]);
        // v96: Source engine files: Garry's Mod addons (.gma), Valve paks (.vpk) and maps (.bsp, for the files packed into
        //      them) learn the archives donut; custom claims stay put.
        if (from < 96)
            changed |= LearnExtensions(profiles, out _, ["gma", "vpk", "bsp"]);
        // v97: "GMA" (packing a folder into a Garry's Mod addon) joins the game packs in the palette, not a donut; the
        //      game packs the user removed stay removed.
        if (from < 97)
            changed |= AddGma(presets);
        // v98: "VTF" (any picture to a Valve texture) joins the palette after HEIC, not a donut.
        if (from < 98 && presets.All(p => p.Id != BuiltInData.VtfId))
            changed |= AddLikeNewLibrary(presets, BuiltInData.VtfId);
        // v99: CrossOver logs (.cxlog, #1383) learn the text donut; custom claims stay put.
        if (from < 99)
            changed |= LearnExtensions(profiles, out _, ["cxlog"]);
        // v100: Source engine models (.mdl) and studiomdl data (.smd) learn the 3D models donut and "SMD" joins the 3D
        //       models in the palette after glTF; custom claims stay put.
        if (from < 100)
        {
            changed |= AddSourcePresets(presets);
            changed |= LearnExtensions(profiles, out _, ["mdl", "smd"]);
        }
        // v101: "QC + SMD" (decompiling a Source engine model into its QC and SMDs) joins the palette after "SMD", not a
        //       donut.
        if (from < 101 && presets.All(p => p.Id != BuiltInData.DecompileModelId))
            changed |= AddLikeNewLibrary(presets, BuiltInData.DecompileModelId);
        // v102: SRTM elevation tiles (.hgt, #1793) learn the images donut; custom claims stay put.
        if (from < 102)
            changed |= LearnExtensions(profiles, out _, ["hgt"]);
        // v103: JavaServer Pages (.jsp, #1789) learn the text donut; custom claims stay put. (Schema 103 may be renumbered if
        //       another change takes it first.)
        if (from < 103)
            changed |= LearnExtensions(profiles, out _, ["jsp"]);
        // v104: Sequence alignments (NEXUS, FASTA, PHYLIP, #1798) learn the data donut and their "FASTA", "PHYLIP" and
        //       "NEXUS" presets join the palette after the data presets, not a donut; custom claims stay put.
        if (from < 104)
        {
            foreach (var id in new[] { "to-fasta", "to-phy", "to-nex" })
                if (presets.All(p => p.Id != id))
                    changed |= AddLikeNewLibrary(presets, id);
            changed |= LearnExtensions(profiles, out _, ["nex", "nxs", "nexus", "fasta", "fa", "fas", "fna", "faa", "phy", "phylip"]);
        }
        // v105: Blizzard textures (.blp, #644) learn the images donut; custom claims stay put.
        if (from < 105)
            changed |= LearnExtensions(profiles, out _, ["blp"]);
        // v106: "CBR" (a RAR of pictures copied as a comic, #1482) joins the palette after "CBZ", not a donut.
        if (from < 106 && presets.All(p => p.Id != "to-cbr"))
            changed |= AddLikeNewLibrary(presets, "to-cbr");
        // v107: Colour-mapped PNG previews of single-band rasters (#155) join the palette after the geospatial presets,
        //       not a donut.
        if (from < 107)
        {
            foreach (var id in new[] { "geo-colours-terrain", "geo-colours-viridis" })
                if (presets.All(p => p.Id != id))
                    changed |= AddLikeNewLibrary(presets, id);
        }
        // v108: Word backup copies (.wbk, #1840) learn the documents donut; custom claims stay put.
        if (from < 108)
            changed |= LearnExtensions(profiles, out _, ["wbk"]);
        // v109: 3D Studio models (.3ds, #1895) learn the 3D donut; custom claims stay put.
        if (from < 109)
            changed |= LearnExtensions(profiles, out _, ["3ds"]);
        // v110: Adobe Illustrator templates (.ait, #1726) learn the vector donut; custom claims stay put.
        if (from < 110)
            changed |= LearnExtensions(profiles, out _, ["ait"]);
        // v111: macro-enabled PowerPoint slide shows (.ppsm, #1950) learn the presentations donut; custom claims stay put.
        if (from < 111)
            changed |= LearnExtensions(profiles, out _, ["ppsm"]);
        // v112: jamovi data files (.omv, #1818) learn the spreadsheets donut; custom claims stay put.
        if (from < 112)
            changed |= LearnExtensions(profiles, out _, ["omv"]);
        // v113: Windows Installer packages (.msi, #1960) learn the archives donut; custom claims stay put.
        if (from < 113)
            changed |= LearnExtensions(profiles, out _, ["msi"]);
        // v114: Blu-ray picture subtitles (.sup, #1872) learn the subtitles donut; custom claims stay put.
        if (from < 114)
            changed |= LearnExtensions(profiles, out _, ["sup"]);
        // v115: GeoTIFF band split and stack (#155) join the palette after the colour-mapped raster presets, not a donut.
        if (from < 115)
        {
            foreach (var id in new[] { "geo-split-bands", "geo-stack-bands" })
                if (presets.All(p => p.Id != id))
                    changed |= AddLikeNewLibrary(presets, id);
        }
        // v116: "Clean scan" (#1512), after "PDF/A" as in a new library, on no donut.
        if (from < 116 && presets.All(p => p.Id != "clean-scan"))
            changed |= AddLikeNewLibrary(presets, "clean-scan");
        // v117: AI agent skill packages (.skill, #2014) learn the archives donut; custom claims stay put.
        if (from < 117)
            changed |= LearnExtensions(profiles, out _, ["skill"]);
        // v118: "Frames to video" (#2033), after the media tools as in a new library, on no donut.
        if (from < 118 && presets.All(p => p.Id != BuiltInData.FramesToVideoId))
            changed |= AddLikeNewLibrary(presets, BuiltInData.FramesToVideoId);
        // v119: Excel binary workbooks (.xlsb, #1535) learn the spreadsheets donut; custom claims stay put.
        if (from < 119)
            changed |= LearnExtensions(profiles, out _, ["xlsb"]);
        // v120: Outlook mailbox files (.pst, #1056) learn the documents donut; custom claims stay put.
        if (from < 120)
            changed |= LearnExtensions(profiles, out _, ["pst"]);
        // v121: MDL MOL V2000 chemical structures (.mol, #954) learn the vector donut; custom claims stay put.
        if (from < 121)
            changed |= LearnExtensions(profiles, out _, ["mol"]);
        // v122: XMind mind maps (.xmind, #1004) learn the vector donut; custom claims stay put.
        if (from < 122)
            changed |= LearnExtensions(profiles, out _, ["xmind"]);
        // v123: "Double size" (#2143), after "Half size" as in a new library, on no donut.
        if (from < 123 && presets.All(p => p.Id != "double-size"))
            changed |= AddLikeNewLibrary(presets, "double-size");
        // v124: React components (.jsx, #2233) learn the text donut; custom claims stay put.
        if (from < 124)
            changed |= LearnExtensions(profiles, out _, ["jsx"]);
        // v125: CALS raster drawings (.cal, .cals, #2175) learn the images donut; custom claims stay put.
        if (from < 125)
            changed |= LearnExtensions(profiles, out _, ["cal", "cals"]);
        // v126: Microsoft Access Jet 4 databases (.mdb, #1467) learn the data donut; custom claims stay put.
        if (from < 126)
            changed |= LearnExtensions(profiles, out _, ["mdb"]);
        // v127: generic backup copies (.bak, #1085) learn the documents donut; custom claims stay put.
        if (from < 127)
            changed |= LearnExtensions(profiles, out _, ["bak"]);
        // v128: Sogou Pinyin dictionaries (.scel, #2211) learn the data donut; custom claims stay put.
        if (from < 128)
            changed |= LearnExtensions(profiles, out _, ["scel"]);
        // v129: satellite receiver recordings (.trp, #1649) learn the video donut; custom claims stay put.
        if (from < 129)
            changed |= LearnExtensions(profiles, out _, ["trp"]);
        // v130: OGC GeoPackage (.gpkg, #1007) learns the geospatial donut; custom claims stay put.
        if (from < 130)
            changed |= LearnExtensions(profiles, out _, ["gpkg"]);
        // v131: ECDIS routes (.rtz, #1998) learn the geospatial donut (custom claims stay put) and "RTZ" joins the
        //       palette after the geospatial presets, not a donut.
        if (from < 131)
        {
            changed |= LearnExtensions(profiles, out _, ["rtz"]);
            if (presets.All(p => p.Id != BuiltInData.RtzId))
                changed |= AddLikeNewLibrary(presets, BuiltInData.RtzId);
        }
        // v132: DVD-Video folders (.ifo, #2173) learn the video donut; custom claims stay put.
        if (from < 132)
            changed |= LearnExtensions(profiles, out _, ["ifo"]);
        // v133: XPS and OpenXPS documents (.xps, .oxps, #613) learn the office donut; custom claims stay put.
        if (from < 133)
            changed |= LearnExtensions(profiles, out _, ["xps", "oxps"]);
        // v134: local HLS playlists (.m3u8, #689) learn the video donut; custom claims stay put.
        if (from < 134)
            changed |= LearnExtensions(profiles, out _, ["m3u8"]);
        // v135: Final Cut Pro XML timelines (.fcpxml, #588) learn the data donut and "FCP7 XML" joins the palette;
        //       custom claims stay put.
        if (from < 135)
        {
            if (presets.All(p => p.Id != "to-fcp7xml"))
                changed |= AddLikeNewLibrary(presets, "to-fcp7xml");
            changed |= LearnExtensions(profiles, out _, ["fcpxml"]);
        }
        // v136: Standard MIDI files (.mid, .midi) and MusicXML (.musicxml, #382) learn the audio donut and "MusicXML"
        //       joins the palette after the audio presets, not a donut; custom claims stay put.
        if (from < 136)
        {
            if (presets.All(p => p.Id != "to-musicxml"))
                changed |= AddLikeNewLibrary(presets, "to-musicxml");
            changed |= LearnExtensions(profiles, out _, ["mid", "midi", "musicxml"]);
        }
        // v137: draw.io diagrams (.drawio, .dio, #1220) learn the vector donut; custom claims stay put.
        if (from < 137)
            changed |= LearnExtensions(profiles, out _, ["drawio", "dio"]);
        // v138: "Flatten PDF" (#2140), after "Clean scan" as in a new library, on no donut.
        if (from < 138 && presets.All(p => p.Id != BuiltInData.FlattenPdfId))
            changed |= AddLikeNewLibrary(presets, BuiltInData.FlattenPdfId);
        // v139: "Clean" (redact, remove metadata, shrink to a size), after "Pixelate / blur" as in a new library, on no
        //      donut.
        if (from < 139 && presets.All(p => p.Id != BuiltInData.CleanId))
            changed |= AddLikeNewLibrary(presets, BuiltInData.CleanId);
        // v140: editable slides (#1150) are on in new presets and in the built-in ones as they ship; a PPTX preset
        //      somebody made or changed keeps its picture slides, so no one's results change by surprise.
        if (from < 140)
            changed |= KeepPictureSlides(presets);
        // v141: "Sign PDF" (#2290), after the PDF page tools as in a new library, on no donut.
        if (from < 141 && presets.All(p => p.Id != BuiltInData.PdfSignId))
            changed |= AddLikeNewLibrary(presets, BuiltInData.PdfSignId);
        // v142: TypeScript React components (.tsx) learn the text donut like .jsx did in v124, and Deluxe Paint pictures
        // (.lbm, .ilbm, .iff, #2264) the images donut; custom claims stay put.
        if (from < 142)
            changed |= LearnExtensions(profiles, out _, ["tsx", "lbm", "ilbm", "iff"]);
        // v142: SnapGene DNA files (.dna, #2259) learn the data donut and "GenBank" joins the palette; custom claims stay put.
        if (from < 142)
        {
            if (presets.All(p => p.Id != "to-gb"))
                changed |= AddLikeNewLibrary(presets, "to-gb");
            changed |= LearnExtensions(profiles, out _, ["dna"]);
        }
        // v143: embroidery designs get their own donut with DST, JEF and PES. It takes the extensions no other donut
        //      claims, those of the vector donut included; a library from before 2.6.0 never learnt .jef and .pes, so
        //      what the vector donut lists doesn't say which. A custom donut that took one keeps it, and so does a
        //      vector donut with a slice of the user's own, which the new donut wouldn't have.
        if (from < 143)
        {
            foreach (var preset in BuiltInData.EmbroideryPresets().Where(p => presets.All(existing => existing.Id != p.Id)))
                changed |= AddLikeNewLibrary(presets, preset.Id);
            if (profiles.All(p => p.Id != "embroidery"))
            {
                var vector = profiles.FirstOrDefault(p => p.Id == "vector");
                var embroidery = BuiltInData.CreateProfiles().Single(p => p.Id == "embroidery");
                if (vector is not null && HasOwnSlices(vector, embroidery))
                    vector = null;
                var claimed = profiles.Where(p => !p.IsFallback && p != vector)
                    .SelectMany(p => p.Extensions).ToHashSet(StringComparer.OrdinalIgnoreCase);
                embroidery.Extensions = embroidery.Extensions.Where(e => !claimed.Contains(e)).ToList();
                vector?.Extensions.RemoveAll(e => embroidery.Extensions.Contains(e, StringComparer.OrdinalIgnoreCase));
                if (embroidery.Extensions.Count > 0)
                {
                    var ids = presets.Select(p => p.Id).ToHashSet();
                    embroidery.PresetIds = embroidery.PresetIds.Where(ids.Contains).ToList();
                    embroidery.BackPresetIds = embroidery.BackPresetIds?.Where(ids.Contains).ToList();
                    var at = profiles.FindIndex(p => p.Id == "vector");
                    if (at < 0)
                        at = profiles.FindIndex(p => p.IsFallback);
                    profiles.Insert(at < 0 ? profiles.Count : at, embroidery);
                    changed = true;
                }
            }
        }
        // v144: Aseprite sprites (.aseprite, #2351) learn the images donut; custom claims stay put.
        if (from < 144)
            changed |= LearnExtensions(profiles, out _, ["aseprite"]);
        // v145: font collections (.ttc, .otc, #2385) learn the fonts donut; custom claims stay put.
        if (from < 145)
            changed |= LearnExtensions(profiles, out _, ["ttc", "otc"]);
        // v146: DWFx drawings (.dwfx, #999) learn the office donut like XPS did in v133; custom claims stay put.
        if (from < 146)
            changed |= LearnExtensions(profiles, out _, ["dwfx"]);
        // v147: "Rasterize PDF" (#2417), after "Flatten PDF" as in a new library, on no donut.
        if ((from < 147 || earlierNumbers) && presets.All(p => p.Id != BuiltInData.RasterizePdfId))
            changed |= AddLikeNewLibrary(presets, BuiltInData.RasterizePdfId);
        // v148: "Clean up PDF" (#2091), after "Rasterize PDF" as in a new library, on no donut.
        if ((from < 148 || earlierNumbers) && presets.All(p => p.Id != BuiltInData.CleanUpPdfId))
            changed |= AddLikeNewLibrary(presets, BuiltInData.CleanUpPdfId);
        // v149: "Shift dates" (#2094), after "Upscale" as in a new library, in the palette only.
        if ((from < 149 || earlierNumbers) && presets.All(p => p.Id != BuiltInData.ShiftDatesId))
            changed |= AddLikeNewLibrary(presets, BuiltInData.ShiftDatesId);
        // v150: DPX film frames (.dpx, #2057) learn the images donut; custom claims stay put.
        if (from < 150 || branchNumbers)
            changed |= LearnExtensions(profiles, out _, ["dpx"]);
        // v151: Y4M, IVF and NUT video production formats (#2057) learn the video donut; custom claims stay put.
        if (from < 151 || branchNumbers)
            changed |= LearnExtensions(profiles, out _, ["y4m", "ivf", "nut"]);
        // v152: OpenRaster art (.ora, #2057) learns the images donut; custom claims stay put.
        if (from < 152 || branchNumbers)
            changed |= LearnExtensions(profiles, out _, ["ora"]);
        // v153: VBScript files (#2510) and patches (#2500) learn the text donut; custom claims stay put.
        if (from < 153 || branchNumbers)
            changed |= LearnExtensions(profiles, out _, ["vbs", "patch", "diff"]);
        // v154: STEP models (#793) learn the 3D models donut; custom claims stay put.
        if (from < 154 || branchNumbers)
            changed |= LearnExtensions(profiles, out _, ["step", "stp"]);
        // v155: Excalidraw drawings (.excalidraw, #2480) learn the vector donut; custom claims stay put.
        if (from < 155 || branchNumbers)
            changed |= LearnExtensions(profiles, out _, ["excalidraw"]);
        // v156: Audacity projects (.aup4, .aup3, #1767) learn the audio donut; custom claims stay put.
        if (from < 156 || branchNumbers)
            changed |= LearnExtensions(profiles, out _, ["aup4", "aup3"]);
        // v157: RIS references (.ris, #2386) learn the data donut; custom claims stay put.
        if (from < 157 || branchNumbers)
            changed |= LearnExtensions(profiles, out _, ["ris"]);
        // v203: UYAP documents (.udf, #1338) learn their documents donut; custom claims stay put.
        if (from < 203)
            changed |= LearnExtensions(profiles, out _, ["udf"]);
        // v204: Zstandard files (.zst, .tar.zst, .tzst, #1646) learn the archives donut; custom claims stay put.
        if (from < 204)
            changed |= LearnExtensions(profiles, out _, ["tar.zst", "tzst", "zst"]);
        // v205: XPS and OpenXPS documents (.xps, .oxps, #613) learn their documents donut; custom claims stay put.
        if (from < 205)
            changed |= LearnExtensions(profiles, out _, ["xps", "oxps"]);
        // v206: Excel binary workbooks (.xlsb, #1535) learn the spreadsheets donut; custom claims stay put.
        if (from < 206)
            changed |= LearnExtensions(profiles, out _, ["xlsb"]);
        // v208: mind maps (.mm, .xmind; #1543, #1004) learn the documents donut; custom claims stay put.
        if (from < 208)
            changed |= LearnExtensions(profiles, out _, ["mm", "xmind"]);
        // v209: Excel chart templates (.crtx, #1354) learn the vector donut; custom claims stay put.
        if (from < 209)
            changed |= LearnExtensions(profiles, out _, ["crtx"]);
        // v211: OpenDocument drawing templates (.otg) learn the vector donut; custom claims stay put.
        if (from < 211)
            changed |= LearnExtensions(profiles, out _, ["otg"]);
        // v212: DjVu documents (.djvu, .djv, #346) learn the documents donut; custom claims stay put.
        if (from < 212)
            changed |= LearnExtensions(profiles, out _, ["djvu", "djv"]);
        // v215: interactive whiteboard and SMART Notebook files (.iwb, .notebook, #1665) learn the presentations donut;
        // custom claims stay put.
        if (from < 215)
            changed |= LearnExtensions(profiles, out _, ["iwb", "notebook"]);
        // v216: standalone DjVu IW44 pictures (.iw4, .iw44) learn the documents donut with DjVu; custom claims stay put.
        if (from < 216)
            changed |= LearnExtensions(profiles, out _, ["iw4", "iw44"]);
        // v217: StarOffice / OpenOffice.org 1.x files and templates (#2057) learn the donuts of their kinds (documents,
        // spreadsheets, presentations, vector); custom claims stay put.
        if (from < 217)
            changed |= LearnExtensions(profiles, out _, ["sxw", "stw", "sxc", "stc", "sxi", "sti", "sxd", "std"]);
        // v218: MindManager maps and templates (.mmap, .mmat, #2375) learn the documents donut; custom claims stay put.
        if (from < 218)
            changed |= LearnExtensions(profiles, out _, ["mmap", "mmat"]);
        return changed;
    }

    /// <summary>Whether <paramref name="vector"/> has a slice that neither the vector donut Filee ships nor <paramref name="embroidery"/> has.</summary>
    private static bool HasOwnSlices(ToolbarProfile vector, ToolbarProfile embroidery)
    {
        static IEnumerable<string> Slices(ToolbarProfile p) => p.PresetIds.Concat(p.BackPresetIds ?? []);
        var shipped = BuiltInData.CreateProfiles().Concat(BuiltInData.ProfilesSchema58()).Where(p => p.Id == "vector").Append(embroidery)
            .SelectMany(Slices).ToHashSet(StringComparer.Ordinal);
        return Slices(vector).Any(id => id.Length > 0 && !shipped.Contains(id));
    }

    /// <summary>
    /// Turns <see cref="PdfOptions.EditableSlides"/> off in the PPTX presets of a library or bundle saved before the
    /// option (#1150), except those still exactly as Filee ships them.
    /// </summary>
    internal static bool KeepPictureSlides(IEnumerable<Preset> presets)
    {
        var shipped = BuiltInData.CreatePresets().ToDictionary(p => p.Id, StringComparer.Ordinal);
        var changed = false;
        foreach (var preset in presets)
        {
            if (!string.Equals(preset.TargetFormat, "pptx", StringComparison.OrdinalIgnoreCase) || !preset.Pdf.EditableSlides)
                continue;
            if (shipped.TryGetValue(preset.Id, out var builtIn) && Json(preset) == Json(builtIn))
                continue;
            preset.Pdf.EditableSlides = false;
            changed = true;
        }
        return changed;

        static string Json(Preset preset) => JsonSerializer.Serialize([preset], FileeJsonContext.Default.ListPreset);
    }

    private static bool AddTranslatePreset(List<Preset> presets) => AddLikeNewLibrary(presets, "translate");

    /// <summary>Adds the built-in preset <paramref name="id"/> after the built-in preset before it in a new library.</summary>
    private static bool AddLikeNewLibrary(List<Preset> presets, string id)
    {
        var defaults = BuiltInData.CreatePresets();
        var at = defaults.FindIndex(p => p.Id == id);
        var after = defaults.Take(at).Select(p => presets.FindIndex(existing => existing.Id == p.Id)).LastOrDefault(i => i >= 0, -1);
        presets.Insert(after + 1, defaults[at]);
        return true;
    }

    private static bool AddPdfSheets(List<Preset> presets)
    {
        var at = presets.FindIndex(p => p.Id == "pdf-edit");
        at = at < 0 ? presets.Count : at + 1;
        var changed = false;
        foreach (var preset in BuiltInData.PdfSheetPresets())
        {
            if (presets.FirstOrDefault(p => p.Id == preset.Id) is { } existing)
            {
                // Saved since by an older Filee, which dropped the option and left a plain PDF preset.
                if (preset.Pdf.MakesSheets && !existing.Pdf.MakesSheets && existing.TargetFormat == preset.TargetFormat)
                {
                    existing.Pdf.PagesPerSheet = preset.Pdf.PagesPerSheet;
                    changed = true;
                }
                at = presets.IndexOf(existing) + 1;
                continue;
            }
            presets.Insert(at++, preset);
            changed = true;
        }
        return changed;
    }

    private static bool AddGamePacks(List<Preset> presets)
    {
        var at = presets.FindIndex(p => p.Id == "to-tar");
        at = at < 0 ? presets.Count : at + 1;
        var changed = false;
        foreach (var preset in BuiltInData.GamePackPresets())
        {
            if (presets.FirstOrDefault(p => p.Id == preset.Id) is { } existing)
            {
                at = presets.IndexOf(existing) + 1;
                continue;
            }
            presets.Insert(at++, preset);
            changed = true;
        }
        return changed;
    }

    /// <summary>
    /// "GMA" after the last game pack of the library (else after "TAR", else at the end); the game packs the user removed
    /// stay removed.
    /// </summary>
    private static bool AddGma(List<Preset> presets)
    {
        if (presets.Any(p => p.Id == "to-gma"))
            return false;
        var packs = BuiltInData.GamePackPresets().Select(p => p.Id).ToHashSet();
        var at = presets.FindLastIndex(p => packs.Contains(p.Id));
        if (at < 0)
            at = presets.FindIndex(p => p.Id == "to-tar");
        presets.Insert(at < 0 ? presets.Count : at + 1, BuiltInData.GamePackPresets().Single(p => p.Id == "to-gma"));
        return true;
    }

    /// <summary>"SMD" after the last 3D model preset of the library (glTF), or at the end.</summary>
    private static bool AddSourcePresets(List<Preset> presets)
    {
        var changed = false;
        // Only "SMD": "QC + SMD" came a step later.
        foreach (var preset in BuiltInData.SourceModelPresets().Where(p => p.Id == "to-smd" && presets.All(existing => existing.Id != p.Id)))
        {
            var models = BuiltInData.ModelPresets().Select(p => p.Id).ToHashSet();
            var last = presets.FindLastIndex(p => models.Contains(p.Id));
            presets.Insert(last < 0 ? presets.Count : last + 1, preset);
            changed = true;
        }
        return changed;
    }

    private static bool AddCropVideo(List<Preset> presets)
    {
        var at = presets.FindIndex(p => p.Id == "tool-clip");
        at = at < 0 ? presets.Count : at + 1;
        var changed = false;
        foreach (var preset in BuiltInData.CropVideoPresets())
        {
            if (presets.FirstOrDefault(p => p.Id == preset.Id) is { } existing)
            {
                // Saved since by an older Filee, which dropped the option and left a plain "same format" preset.
                if (preset.CropsVideo && !existing.CropsVideo && existing.TargetFormat == preset.TargetFormat)
                {
                    existing.Media.CropFrame = preset.Media.CropFrame;
                    changed = true;
                }
                at = presets.IndexOf(existing) + 1;
                continue;
            }
            presets.Insert(at++, preset);
            changed = true;
        }
        return changed;
    }

    private static bool AddCaptionPreset(List<Preset> presets, List<ToolbarProfile> profiles)
    {
        var changed = false;
        var caption = BuiltInData.CreatePresets().First(p => p.Id == "caption-video");
        if (presets.FirstOrDefault(p => p.Id == caption.Id) is { } existing)
        {
            if (!existing.Media.Caption && existing.TargetFormat == caption.TargetFormat)
            {
                existing.Media.Caption = true;
                changed = true;
            }
        }
        else
        {
            var at = presets.FindLastIndex(p => p.Id is "extract-audio" or "to-mp3");
            presets.Insert(at < 0 ? presets.Count : at + 1, caption);
            changed = true;
        }
        changed |= Offer(presets, profiles, "video", caption.Id, "extract-subtitles");
        changed |= Offer(presets, profiles, "audio", caption.Id, "to-aac");
        return changed;
    }

    private static bool AddMergeImages(List<Preset> presets, List<ToolbarProfile> profiles)
    {
        var changed = false;
        var merge = BuiltInData.MergeImagesPresets().Single();
        if (presets.FirstOrDefault(p => p.Id == merge.Id) is { } existing)
        {
            if (!existing.Image.JoinIntoOne && existing.TargetFormat == merge.TargetFormat)
            {
                existing.Image.JoinIntoOne = true;
                changed = true;
            }
        }
        else
        {
            var at = presets.FindLastIndex(p => p.Id is "remove-metadata" or "merge-audio" or "merge-videos");
            presets.Insert(at < 0 ? presets.Count : at + 1, merge);
            changed = true;
        }
        if (profiles.FirstOrDefault(p => p.Id == "images") is not { BackPresetIds: { } back } images
            || back.Contains(merge.Id) || images.PresetIds.Contains(merge.Id))
            return changed;
        if (back.Count < ToolbarProfile.MaxSlices)
        {
            InsertBefore(back, merge.Id, back.Contains("merge-pdf") ? "merge-pdf" : "zip-all");
            return true;
        }
        var gif = back.IndexOf("to-gif");
        if (gif < 0)
            return changed;
        back[gif] = merge.Id;
        return true;
    }

    private static bool AddCalendarPreset(List<Preset> presets, List<ToolbarProfile> profiles)
    {
        var changed = false;
        if (presets.All(p => p.Id != "to-ics"))
        {
            var preset = BuiltInData.DataPresets().Single(p => p.Id == "to-ics");
            var after = presets.FindIndex(p => p.Id == "to-vcf");
            presets.Insert(after < 0 ? presets.Count : after + 1, preset);
            changed = true;
        }

        if (profiles.FirstOrDefault(p => p.Id == "spreadsheets") is { BackPresetIds: { } back }
            && !back.Contains("to-ics") && back.Count < ToolbarProfile.MaxSlices)
        {
            var after = back.IndexOf("to-vcf");
            var beforeZip = back.IndexOf("zip-all");
            back.Insert(after >= 0 ? after + 1 : beforeZip >= 0 ? beforeZip : back.Count, "to-ics");
            changed = true;
        }
        return changed;
    }

    /// <summary>Where schema 37 offers its tools: (donut, presets for its back face).</summary>
    private static readonly (string Profile, string[] Presets)[] Version37Offers =
    [
        ("images", ["compress-image", "remove-metadata"]),
        ("pdf", ["remove-metadata"]),
        ("video", ["compress-video", "merge-videos", "extract-audio"]),
        ("audio", ["compress-audio", "merge-audio", "remove-metadata"]),
    ];

    private static bool AddMediaTools(List<Preset> presets, List<ToolbarProfile> profiles)
    {
        var changed = false;
        var at = presets.FindLastIndex(p => p.Id is "motion-photo-android" or "live-photo-iphone" or "extract-motion");
        at = at < 0 ? presets.Count : at + 1;
        foreach (var tool in BuiltInData.MediaToolPresets())
        {
            if (presets.Any(p => p.Id == tool.Id))
                continue;
            presets.Insert(Math.Min(at++, presets.Count), tool);
            changed = true;
        }
        foreach (var (profileId, ids) in Version37Offers)
        {
            if (profiles.FirstOrDefault(p => p.Id == profileId) is not { BackPresetIds: { } back } profile)
                continue;
            // "Extract audio" writes the same M4A as the plain M4A slice, copying the sound where it can: it takes that
            // slice's place on the video donut's back, or comes in with the other tools when there is room.
            if (profileId == "video" && !back.Contains("extract-audio") && !profile.PresetIds.Contains("extract-audio")
                && presets.Any(p => p.Id == "extract-audio"))
            {
                var m4a = back.IndexOf("to-m4a");
                if (m4a >= 0)
                {
                    back[m4a] = "extract-audio";
                    changed = true;
                }
            }
            foreach (var id in ids)
            {
                if (back.Contains(id) || profile.PresetIds.Contains(id) || back.Count >= ToolbarProfile.MaxSlices
                    || presets.All(p => p.Id != id))
                    continue;
                InsertBefore(back, id, "zip-all");
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>
    /// Gives each built-in donut without a back face (<see cref="ToolbarProfile.BackPresetIds"/> null) one, with only the
    /// presets in <paramref name="presets"/>: the new default back face when its front is exactly the new default front
    /// (same ids, same order) and no existing library can have that front by default, the schema 58 one otherwise. The
    /// front is the one in <paramref name="storedFronts"/> (as read, before migrations added slots), else the current
    /// one. Donuts the user made are left for <see cref="UserDataStore"/> to give an empty one. Returns true when one
    /// was added.
    /// </summary>
    internal static bool AddBackFaces(List<Preset> presets, IEnumerable<ToolbarProfile> profiles,
        IReadOnlyDictionary<string, List<string>>? storedFronts = null)
    {
        var frozen = BuiltInData.ProfilesSchema58().ToDictionary(p => p.Id);
        var current = BuiltInData.CreateProfiles().ToDictionary(p => p.Id);
        var ids = presets.Select(p => p.Id).ToHashSet();
        var changed = false;
        foreach (var profile in profiles.Where(p => p.BackPresetIds is null && current.ContainsKey(p.Id)))
        {
            var front = storedFronts?.GetValueOrDefault(profile.Id) ?? profile.PresetIds;
            var fresh = current[profile.Id];
            if (!frozen.TryGetValue(profile.Id, out var old))
            {
                // A donut added after schema 58: its current back face is the only one it ever had.
                profile.BackPresetIds = (fresh.BackPresetIds ?? []).Where(ids.Contains).ToList();
                changed = true;
                continue;
            }
            // Presentations, CAD and mixed have the same front in both layouts, so the front can't tell a new library
            // from an existing one. Text: the Filee 1.0.1 front plus HWP from schema 7 is exactly the new text front.
            // Their schema 58 back faces hold every slot of the new ones.
            var isNew = front.SequenceEqual(fresh.PresetIds)
                        && !fresh.PresetIds.SequenceEqual(old.PresetIds)
                        && profile.Id != "text";
            profile.BackPresetIds = ((isNew ? fresh : old).BackPresetIds ?? []).Where(ids.Contains).ToList();
            changed = true;
        }
        return changed;
    }

    private static bool AddClipTool(List<Preset> presets, List<ToolbarProfile> profiles)
    {
        var changed = false;
        var clip = BuiltInData.ClipPresets().Single();
        if (presets.FirstOrDefault(p => p.Id == clip.Id) is { } existing)
        {
            if (!existing.IsClipTool)
            {
                existing.Kind = PresetKind.Tool;
                existing.Tool = Preset.ClipTool;
                existing.TargetFormat = clip.TargetFormat;
                existing.SubPresetIds = [];
                changed = true;
            }
        }
        else
        {
            var at = presets.FindLastIndex(p => p.Id is "motion-photo-android" or "live-photo-iphone" or "extract-motion");
            presets.Insert(at < 0 ? presets.Count : at + 1, clip);
            changed = true;
        }
        if (profiles.FirstOrDefault(p => p.Id == "video") is { BackPresetIds: { } back } video
            && !back.Contains(clip.Id) && !video.PresetIds.Contains(clip.Id))
        {
            changed |= back.Remove("to-flac");
            if (back.Count < ToolbarProfile.MaxSlices)
            {
                back.Insert(0, clip.Id);
                changed = true;
            }
        }
        return changed;
    }

    private static bool AddImageEditTool(List<Preset> presets, List<ToolbarProfile> profiles)
    {
        var changed = false;
        var edit = BuiltInData.ImageEditPresets().Single();
        if (presets.FirstOrDefault(p => p.Id == edit.Id) is { } existing)
        {
            if (!existing.IsImageEditTool)
            {
                existing.Kind = PresetKind.Tool;
                existing.Tool = Preset.ImageEditTool;
                existing.SubPresetIds = [];
                if (existing.TargetFormat == Preset.GroupTarget)
                    existing.TargetFormat = edit.TargetFormat;
                changed = true;
            }
        }
        else
        {
            var at = presets.FindIndex(p => p.Id == "tool-crop");
            presets.Insert(at < 0 ? presets.Count : at + 1, edit);
            changed = true;
        }
        // Next to "Half size", the resize it does more of: a front without it was laid out by the user and stays so.
        if (profiles.FirstOrDefault(p => p.Id == "images") is { } images
            && images.PresetIds.IndexOf("half-size") is >= 0 and var half
            && !images.PresetIds.Contains(edit.Id) && images.BackPresetIds?.Contains(edit.Id) != true
            && images.PresetIds.Count < ToolbarProfile.MaxSlices)
        {
            images.PresetIds.Insert(half + 1, edit.Id);
            changed = true;
        }
        return changed;
    }

    private static bool AddHideTool(List<Preset> presets, List<ToolbarProfile> profiles)
    {
        var changed = false;
        var hide = BuiltInData.HidePresets().Single();
        if (presets.FirstOrDefault(p => p.Id == hide.Id) is { } existing)
        {
            if (!existing.IsHideTool)
            {
                existing.Kind = PresetKind.Tool;
                existing.Tool = Preset.HideTool;
                existing.SubPresetIds = [];
                if (existing.TargetFormat == Preset.GroupTarget)
                    existing.TargetFormat = hide.TargetFormat;
                changed = true;
            }
        }
        else
        {
            var at = presets.FindIndex(p => p.Id == "tool-image-edit") is >= 0 and var edit
                ? edit
                : presets.FindIndex(p => p.Id == "tool-crop");
            presets.Insert(at < 0 ? presets.Count : at + 1, hide);
            changed = true;
        }
        if (profiles.FirstOrDefault(p => p.Id == "images") is not { } images
            || images.PresetIds.Contains(hide.Id) || images.BackPresetIds?.Contains(hide.Id) == true)
            return changed;
        var front = images.PresetIds;
        // Next to the other everyday edits: "Half size", and "Edit pictures" when it follows it. A front without "Half
        // size" was laid out by the user and stays so, with the back face.
        var after = front.IndexOf("half-size");
        if (after < 0)
            return changed;
        if (after + 1 < front.Count && front[after + 1] == "tool-image-edit")
            after++;
        if (front.Count < ToolbarProfile.MaxSlices)
        {
            front.Insert(after + 1, hide.Id);
            return true;
        }
        if (images.BackPresetIds is { } back && back.Count < ToolbarProfile.MaxSlices)
        {
            InsertBefore(back, hide.Id, "zip-all");
            return true;
        }
        return changed;
    }

    private static bool AddGeo(List<Preset> presets, List<ToolbarProfile> profiles)
    {
        var changed = false;
        foreach (var preset in BuiltInData.GeoPresets().Where(p => presets.All(existing => existing.Id != p.Id)))
        {
            presets.Add(preset);
            changed = true;
        }
        // Only the geospatial extensions: others a user removed from a built-in donut stay removed.
        changed |= LearnExtensions(profiles, out var claimed, BuiltInData.GeoProfile().Extensions);
        if (profiles.Any(p => p.Id == "geo"))
            return changed;

        var geo = BuiltInData.ProfilesSchema58().Single(p => p.Id == "geo");
        // Only the extensions no donut of the user takes yet.
        geo.Extensions = geo.Extensions.Where(claimed.Add).ToList();
        if (geo.Extensions.Count == 0)
            return changed;
        var ids = presets.Select(p => p.Id).ToHashSet();
        geo.PresetIds = geo.PresetIds.Where(ids.Contains).ToList();
        var after = profiles.FindIndex(p => p.Id == "models");
        if (after < 0)
            after = profiles.FindIndex(p => p.Id == "data");
        if (after < 0)
            after = profiles.FindIndex(p => p.Id == "fonts");
        var insertAt = after >= 0 ? after + 1 : profiles.FindIndex(p => p.IsFallback);
        profiles.Insert(insertAt < 0 ? profiles.Count : insertAt, geo);
        return true;
    }

    private static bool AddPdfSlides(List<Preset> presets, List<ToolbarProfile> profiles)
    {
        var changed = false;
        if (presets.All(p => p.Id != "pdf-slides"))
        {
            var at = presets.FindIndex(p => p.Id == "pdf-split");
            presets.Insert(at < 0 ? presets.Count : at + 1, BuiltInData.PdfSlidesPresets().Single());
            changed = true;
        }
        if (profiles.FirstOrDefault(p => p.Id == "pdf") is { } pdf && pdf.PresetIds.SequenceEqual(BuiltInData.PdfDonutBefore18))
        {
            pdf.PresetIds = [.. BuiltInData.PdfDonut];
            return true;
        }
        return Offer(presets, profiles, "pdf", "pdf-slides", "to-docx") || changed;
    }

    private static bool AddData(List<Preset> presets, List<ToolbarProfile> profiles)
    {
        var changed = false;
        foreach (var preset in BuiltInData.DataPresets().Where(p => presets.All(existing => existing.Id != p.Id)))
        {
            presets.Add(preset);
            changed = true;
        }
        changed |= LearnExtensions(profiles, out var claimed);

        if (profiles.All(p => p.Id != "data"))
        {
            var data = BuiltInData.ProfilesSchema58().Single(p => p.Id == "data");
            // Only the extensions no donut of the user takes yet.
            data.Extensions = data.Extensions.Where(claimed.Add).ToList();
            if (data.Extensions.Count > 0)
            {
                var presetIds = presets.Select(p => p.Id).ToHashSet();
                data.PresetIds = data.PresetIds.Where(presetIds.Contains).ToList();
                var fonts = profiles.FindIndex(p => p.Id == "fonts");
                var insertAt = fonts >= 0 ? fonts + 1 : profiles.FindIndex(p => p.IsFallback);
                profiles.Insert(insertAt < 0 ? profiles.Count : insertAt, data);
                changed = true;
            }
        }

        changed |= Offer(presets, profiles, "spreadsheets", "to-json", "to-csv");
        return changed;
    }

    private static bool AddCodecsAndSubtitles(List<Preset> presets, List<ToolbarProfile> profiles)
    {
        var changed = false;
        foreach (var preset in BuiltInData.CodecAndSubtitlePresets().Where(p => presets.All(existing => existing.Id != p.Id)))
        {
            presets.Add(preset);
            changed = true;
        }
        changed |= LearnExtensions(profiles, out var claimed);

        if (profiles.All(p => p.Id != "subtitles"))
        {
            var subtitles = BuiltInData.ProfilesSchema58().Single(p => p.Id == "subtitles");
            subtitles.Extensions = subtitles.Extensions.Where(claimed.Add).ToList();
            if (subtitles.Extensions.Count > 0)
            {
                var ids = presets.Select(p => p.Id).ToHashSet();
                subtitles.PresetIds = subtitles.PresetIds.Where(ids.Contains).ToList();
                var audio = profiles.FindIndex(p => p.Id == "audio");
                var insertAt = audio >= 0 ? audio + 1 : profiles.FindIndex(p => p.IsFallback);
                profiles.Insert(insertAt < 0 ? profiles.Count : insertAt, subtitles);
                changed = true;
            }
        }

        changed |= Offer(presets, profiles, "video", "mp4-hevc", "mp4-720");
        changed |= Offer(presets, profiles, "video", "extract-subtitles", "to-mp3");
        return changed;
    }

    /// <summary>
    /// Adds the default extensions of the built-in donuts that no donut of the user takes yet.
    /// </summary>
    /// <param name="claimed">Every extension a donut takes afterwards.</param>
    /// <param name="only">Learn only these (the ones a version added), not others the user removed from a donut since.</param>
    private static bool LearnExtensions(List<ToolbarProfile> profiles, out HashSet<string> claimed, IReadOnlyCollection<string>? only = null)
    {
        var changed = false;
        // Extensions checked on a mixed-selection profile only limit that profile; they don't claim files.
        claimed = profiles.Where(p => !p.IsFallback).SelectMany(p => p.Extensions).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var defaults = BuiltInData.CreateProfiles().ToDictionary(p => p.Id);
        foreach (var profile in profiles.Where(p => !p.IsFallback && defaults.ContainsKey(p.Id)))
        {
            foreach (var extension in defaults[profile.Id].Extensions.Where(e => only is null || only.Contains(e)).Where(claimed.Add))
            {
                profile.Extensions.Add(extension);
                changed = true;
            }
        }
        return changed;
    }

    private static bool AddModels(List<Preset> presets, List<ToolbarProfile> profiles)
    {
        var changed = false;
        foreach (var preset in BuiltInData.ModelPresets().Where(p => presets.All(existing => existing.Id != p.Id)))
        {
            presets.Add(preset);
            changed = true;
        }
        changed |= LearnExtensions(profiles, out var claimed);
        if (profiles.Any(p => p.Id == "models"))
            return changed;

        var models = BuiltInData.ProfilesSchema58().Single(p => p.Id == "models");
        // Only the extensions no donut of the user takes yet.
        models.Extensions = models.Extensions.Where(claimed.Add).ToList();
        if (models.Extensions.Count == 0)
            return changed;
        var ids = presets.Select(p => p.Id).ToHashSet();
        models.PresetIds = models.PresetIds.Where(ids.Contains).ToList();
        var after = profiles.FindIndex(p => p.Id == "data");
        if (after < 0)
            after = profiles.FindIndex(p => p.Id == "fonts");
        var insertAt = after >= 0 ? after + 1 : profiles.FindIndex(p => p.IsFallback);
        profiles.Insert(insertAt < 0 ? profiles.Count : insertAt, models);
        return true;
    }

    private static bool AddCatalog(List<Preset> presets, List<ToolbarProfile> profiles)
    {
        var changed = false;
        foreach (var preset in BuiltInData.CatalogPresets().Where(p => presets.All(existing => existing.Id != p.Id)))
        {
            presets.Add(preset);
            changed = true;
        }
        var presetIds = presets.Select(p => p.Id).ToHashSet();
        changed |= LearnExtensions(profiles, out var claimed);

        var text = profiles.FindIndex(p => p.Id == "text");
        var insertAt = text >= 0 ? text + 1 : profiles.FindIndex(p => p.IsFallback);
        insertAt = insertAt < 0 ? profiles.Count : insertAt;
        foreach (var profile in BuiltInData.ProfilesSchema58().Where(p => p.Id is "ebooks" or "video" or "audio" or "vector" or "archives" or "cad" or "fonts")
                     .Where(p => profiles.All(existing => existing.Id != p.Id)))
        {
            // Only the extensions no donut of the user takes yet.
            profile.Extensions = profile.Extensions.Where(claimed.Add).ToList();
            if (profile.Extensions.Count == 0)
                continue;
            profile.PresetIds = profile.PresetIds.Where(presetIds.Contains).ToList();
            profiles.Insert(insertAt++, profile);
            changed = true;
        }

        changed |= Offer(presets, profiles, "pdf", "to-docx", "to-jpg");
        changed |= Offer(presets, profiles, profiles.FirstOrDefault(p => p.IsFallback)?.Id ?? "mixed", "zip-all", "merge-pdf");
        return changed;
    }

    /// <summary>Presets that settings schema 7 puts on the built-in donuts: (donut, preset, after which preset).</summary>
    private static readonly (string Profile, string Preset, string After)[] Version7Offers =
    [
        ("pdf", "to-md", "to-txt"), ("pdf", "to-epub", "to-md"), ("pdf", "to-hwp", "to-hwpx"),
        ("office", "to-hwp", "to-hwpx"), ("office", "to-png", "to-epub"),
        ("hwp", "to-hwp", "to-hwpx"), ("hwp", "to-jpg", "to-png"), ("hwp", "to-epub", "to-md"),
        ("spreadsheets", "to-hwp", "to-hwpx"), ("presentations", "to-hwp", "to-hwpx"),
        ("text", "to-hwp", "to-hwpx"), ("ebooks", "to-hwp", "to-hwpx"),
    ];

    /// <summary>
    /// Puts a preset on a donut after <paramref name="after"/> (or at the end), unless the donut is missing, full or
    /// has it already. Returns true when it was added.
    /// </summary>
    private static bool Offer(List<Preset> presets, List<ToolbarProfile> profiles, string profileId, string presetId, string? after)
    {
        if (profiles.FirstOrDefault(p => p.Id == profileId) is not { } profile
            || profile.PresetIds.Contains(presetId) || profile.PresetIds.Count >= ToolbarProfile.MaxSlices
            || presets.All(p => p.Id != presetId))
            return false;
        var index = after is null ? -1 : profile.PresetIds.IndexOf(after);
        profile.PresetIds.Insert(index < 0 ? profile.PresetIds.Count : index + 1, presetId);
        return true;
    }

    /// <summary>Puts <paramref name="replacement"/> where <paramref name="id"/> was (or drops <paramref name="id"/> when the list has both).</summary>
    private static void ReplaceEngine(List<string> list, string id, string replacement)
    {
        var index = list.FindIndex(e => string.Equals(e, id, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
            return;
        if (list.Contains(replacement, StringComparer.OrdinalIgnoreCase))
            list.RemoveAt(index);
        else
            list[index] = replacement;
    }

    private static void InsertBefore(List<string> list, string id, string before)
    {
        if (list.Contains(id))
            return;
        var index = list.IndexOf(before);
        if (index < 0)
            list.Add(id);
        else
            list.Insert(index, id);
    }
}
