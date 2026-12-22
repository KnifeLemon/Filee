// Conversion engines: optional downloads, availability and priority order. Filee only uses its own engine copies,
// so there are no paths to configure.

using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.App.Services;
using Filee.Core.Conversion;
using Filee.Core.Localization;
using Filee.Core.Settings;
using Filee.Engines.Infrastructure;

namespace Filee.App.ViewModels.Pages;

/// <summary>Colour of an engine's status tag and dot.</summary>
public enum EngineTone { Neutral, Ok, Warn, Danger }

public sealed partial class EngineItemViewModel(IConverter converter, EngineStatus status, ILocalizer loc) : ObservableObject
{
    /// <summary>Being dragged to a new place in the priority order.</summary>
    [ObservableProperty] private bool _isDragging;

    public IConverter Converter { get; } = converter;
    public bool IsTranslator => Converter.Id == "translator";
    /// <summary>Manage Ollama is for Ollama only: an OpenAI-compatible server manages its models itself (#1722).</summary>
    public bool ShowManageOllama => IsTranslator && !Filee.Engines.Translation.AiServer.IsOpenAi;
    /// <summary>Localized descriptive name, retaining the engine's technical name for unregistered engines.</summary>
    public string Name
    {
        get
        {
            var key = $"engine.{Converter.Id}.name";
            return loc[key] is var text && text != key ? text : Converter.DisplayName;
        }
    }
    public bool IsAvailable { get; } = status.IsAvailable;
    /// <summary>How the status tag and dot are coloured (Border.status in Soft.axaml).</summary>
    public EngineTone Tone { get; } = ToneOf(status);
    public bool StatusIsOk => Tone == EngineTone.Ok;
    public bool StatusIsWarn => Tone == EngineTone.Warn;
    public bool StatusIsDanger => Tone == EngineTone.Danger;
    public bool StatusIsNeutral => Tone == EngineTone.Neutral;

    /// <summary>
    /// Green when ready, red when the check failed, amber for the reasons it can't run here (other platform, needs
    /// Ollama or Perl, needs another engine). A missing optional engine isn't an error, so it stays neutral.
    /// </summary>
    public static EngineTone ToneOf(EngineStatus status) => status.IsAvailable ? EngineTone.Ok : status.ReasonKey switch
    {
        null or "engine.reason.error" => EngineTone.Danger,
        "engine.reason.not_installed" => EngineTone.Neutral,
        _ => EngineTone.Warn,
    };
    public string StatusText { get; } = status.IsAvailable ? loc["engines.available"] : loc[status.ReasonKey ?? "engines.unavailable"];

    /// <summary>Path of the program or other technical detail, shown as a tooltip.</summary>
    public string? Detail { get; } = status.Detail;

    /// <summary>"Markdig 1.4.0", "0.8.6" — what the engine reports; empty for engines that aren't installed.</summary>
    public string? Version { get; } = status.Version;

    /// <summary>What the engine converts (engine.&lt;id&gt;.description), or null when there is no text for it.</summary>
    public string? Description { get; } = Describe(loc, converter.Id);

    /// <summary>Pairs of formats; an engine may offer one pair twice (a direct conversion and a step towards others).</summary>
    public string Conversions { get; } = loc.Format("engines.conversions", converter.Edges.Select(e => (e.From, e.To)).Distinct().Count());

    private static string? Describe(ILocalizer loc, string id)
    {
        var key = $"engine.{id}.description";
        var text = loc[key];
        return text == key ? null : text;
    }
}

public sealed partial class EnginesPageViewModel : ObservableObject, IDisposable
{
    private readonly UserDataStore _store;
    private readonly ConverterCatalog _catalog;
    private readonly ILocalizer _loc;
    private readonly EngineDownloadService _downloads;

    public EnginesPageViewModel(UserDataStore store, ConverterCatalog catalog, ILocalizer loc, EngineDownloadService downloads)
    {
        _store = store;
        _catalog = catalog;
        _loc = loc;
        _downloads = downloads;
        _libreOfficeForSlides = store.Settings.LibreOfficeForSlides;
        _libreOfficeForDocuments = store.Settings.LibreOfficeForDocuments;
        _libreOfficeForSheets = store.Settings.LibreOfficeForSheets;
        _useFileeRenderer = store.Settings.FileeRenderer;
        _useOpenAiServer = store.Settings.AiServer == AiServerKind.OpenAiCompatible;
        _openAiServerUrl = store.Settings.OpenAiServerUrl;
        _aiServerTimeoutMinutes = Math.Clamp(store.Settings.AiServerTimeoutMinutes, AppSettings.MinAiServerTimeoutMinutes, AppSettings.MaxAiServerTimeoutMinutes);
        _whisperExtraArguments = store.Settings.WhisperExtraArguments;
        _catalog.Changed += OnCatalogChanged;
        Reload();
    }

    /// <summary>
    /// Presentations → PDF through LibreOffice instead of the slide renderer when it is installed (App.ApplySettings
    /// re-checks the engines).
    /// </summary>
    [ObservableProperty] private bool _libreOfficeForSlides;

    /// <summary>Word documents → PDF through LibreOffice instead of the built-in route.</summary>
    [ObservableProperty] private bool _libreOfficeForDocuments;

    /// <summary>Spreadsheets → PDF through LibreOffice instead of the built-in route.</summary>
    [ObservableProperty] private bool _libreOfficeForSheets;

    /// <summary>Filee's own renderer lays documents and decks out to PDF (on by default).</summary>
    [ObservableProperty] private bool _useFileeRenderer;

    partial void OnUseFileeRendererChanged(bool value)
    {
        _store.Settings.FileeRenderer = value;
        _store.SaveSettings();
    }

    partial void OnLibreOfficeForSlidesChanged(bool value)
    {
        _store.Settings.LibreOfficeForSlides = value;
        _store.SaveSettings();
    }

    partial void OnLibreOfficeForDocumentsChanged(bool value)
    {
        _store.Settings.LibreOfficeForDocuments = value;
        _store.SaveSettings();
    }

    partial void OnLibreOfficeForSheetsChanged(bool value)
    {
        _store.Settings.LibreOfficeForSheets = value;
        _store.SaveSettings();
    }

    /// <summary>Extra whisper-cli arguments, e.g. <c>--vad</c>; the next transcription uses them (App.ApplySettings).</summary>
    [ObservableProperty] private string _whisperExtraArguments;

    // Saved after a short pause in typing, like the server address below: each save applies all the settings.
    private DispatcherTimer? _whisperExtraArgumentsSave;

    partial void OnWhisperExtraArgumentsChanged(string value)
    {
        if (_whisperExtraArgumentsSave is null)
        {
            _whisperExtraArgumentsSave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            _whisperExtraArgumentsSave.Tick += (_, _) => SaveWhisperExtraArguments();
        }
        _whisperExtraArgumentsSave.Stop();
        _whisperExtraArgumentsSave.Start();
    }

    /// <summary>Saves the typed whisper-cli arguments now, if they changed.</summary>
    internal void SaveWhisperExtraArguments()
    {
        _whisperExtraArgumentsSave?.Stop();
        var keep = WhisperExtraArguments?.Trim() ?? "";
        if (keep == _store.Settings.WhisperExtraArguments)
            return;
        _store.Settings.WhisperExtraArguments = keep;
        _store.SaveSettings();
    }

    /// <summary>Translation talks to an OpenAI-compatible server (/v1) instead of Ollama (#1722).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpenAiServerUrlRefused))]
    private bool _useOpenAiServer;

    /// <summary>The OpenAI-compatible server's address, e.g. http://localhost:8080/v1.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpenAiServerUrlRefused))]
    private string? _openAiServerUrl;

    /// <summary>The typed address isn't on this computer (or can't be read), so it isn't used.</summary>
    public bool OpenAiServerUrlRefused => UseOpenAiServer && !string.IsNullOrWhiteSpace(OpenAiServerUrl)
                                          && Filee.Engines.Translation.OllamaEndpoint.ParseOpenAiBase(OpenAiServerUrl) is null;

    partial void OnUseOpenAiServerChanged(bool value)
    {
        _store.Settings.AiServer = value ? AiServerKind.OpenAiCompatible : AiServerKind.Ollama;
        _store.SaveSettings(); // App.ApplySettings re-checks the translator
    }

    // Saved after a short pause in typing, not on every key: each save makes the app ask the server again.
    private DispatcherTimer? _openAiServerUrlSave;

    partial void OnOpenAiServerUrlChanged(string? value)
    {
        if (_openAiServerUrlSave is null)
        {
            _openAiServerUrlSave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            _openAiServerUrlSave.Tick += (_, _) =>
            {
                _openAiServerUrlSave.Stop();
                SaveOpenAiServerUrl();
            };
        }
        _openAiServerUrlSave.Stop();
        _openAiServerUrlSave.Start();
    }

    /// <summary>Saves the typed /v1 address now (only its parsed base, or the text without a password).</summary>
    internal void SaveOpenAiServerUrl()
    {
        _openAiServerUrlSave?.Stop();
        var keep = Filee.Engines.Translation.OllamaEndpoint.OpenAiAddressToKeep(OpenAiServerUrl);
        if (keep == _store.Settings.OpenAiServerUrl)
            return;
        _store.Settings.OpenAiServerUrl = keep;
        _store.SaveSettings();
    }

    /// <summary>How many minutes one request to the AI server may take to answer, 1 to 60 (#2222).</summary>
    [ObservableProperty] private int _aiServerTimeoutMinutes;

    partial void OnAiServerTimeoutMinutesChanged(int value)
    {
        var minutes = Math.Clamp(value, AppSettings.MinAiServerTimeoutMinutes, AppSettings.MaxAiServerTimeoutMinutes);
        if (minutes != value)
        {
            AiServerTimeoutMinutes = minutes; // runs this again with the clamped value, which saves
            return;
        }
        _store.Settings.AiServerTimeoutMinutes = minutes;
        _store.SaveSettings(); // App.ApplySettings hands it to the translator
    }

    /// <summary>Optional engines that are downloaded on demand.</summary>
    public IReadOnlyList<EnginePackageState> Packages => _downloads.Packages;

    public ObservableCollection<EngineItemViewModel> Engines { get; } = [];

    // Any number of rows can be clicked; the service queues them and installs one at a time (#819).
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task Install(EnginePackageState package) => _downloads.InstallAsync(package);

    [RelayCommand]
    private void Cancel(EnginePackageState package) => _downloads.Cancel(package);

    /// <summary>Installs a package from files the user downloaded elsewhere (#447); a failure shows on its card.</summary>
    public Task InstallFromFilesAsync(EnginePackageState package, IReadOnlyList<string> files) => _downloads.InstallAsync(package, files);

    /// <summary>Saves a package's downloads in <paramref name="folder"/> for a computer without internet (#447).</summary>
    public Task<(bool Saved, string? Error)> SaveFilesAsync(EnginePackageState package, string folder) => _downloads.SaveFilesAsync(package, folder);

    /// <summary>Name, URL and SHA-256 of each of a package's downloads, to fetch them elsewhere (#447).</summary>
    public static string DownloadLinks(EnginePackageState package) => EngineDownloads.DownloadList(package.Package, EngineDownloads.Components);

    /// <summary>Removes a package (after the view asked for confirmation). False when its files are in use.</summary>
    /// <summary>Removes a package: null when it's gone, else the key of the reason (see <see cref="EngineDownloadService.Uninstall"/>).</summary>
    public string? Remove(EnginePackageState package) => _downloads.Uninstall(package);

    /// <summary>
    /// Uses the copy on the PC instead of Filee's download (<see cref="EngineDownloadService.UseOtherCopyAsync"/>).
    /// </summary>
    public Task<string?> UseOtherCopyAsync(EnginePackageState package, string folder) =>
        _downloads.UseOtherCopyAsync(package, folder);

    /// <summary>
    /// Uses the user's own copy of a package from <paramref name="path"/> (a program they picked). Returns false when
    /// that folder doesn't have the package's programs; nothing is saved then.
    /// </summary>
    public bool UseOwnCopy(EnginePackageState package, string path)
    {
        if (EngineEnvironment.FolderWithPrograms(package.Package.Id, path) is null)
            return false;
        _store.Settings.EngineOwnCopies[package.Package.Id] = path;
        _store.SaveSettings(); // App.ApplySettings re-checks the engines
        return true;
    }

    /// <summary>Goes back to Filee's download (or no engine) for <paramref name="package"/>.</summary>
    public void StopUsingOwnCopy(EnginePackageState package)
    {
        if (_store.Settings.EngineOwnCopies.Remove(package.Package.Id))
            _store.SaveSettings();
    }

    // Installing or removing an engine changes the list below (status, supported conversions).
    private void OnCatalogChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Reload);

    public void Dispose()
    {
        _catalog.Changed -= OnCatalogChanged;
        // Another page was opened, or the window closed, right after typing.
        if (_whisperExtraArgumentsSave is { IsEnabled: true })
            SaveWhisperExtraArguments();
    }

    private void Reload()
    {
        Engines.Clear();
        foreach (var converter in _catalog.Ordered)
            Engines.Add(new EngineItemViewModel(converter, _catalog.StatusOf(converter), _loc));
    }

    [RelayCommand]
    private void MoveUp(EngineItemViewModel item) => Move(item, -1);

    [RelayCommand]
    private void MoveDown(EngineItemViewModel item) => Move(item, +1);

    /// <summary>The check can be over in a blink; the arrow on "Check again" keeps turning for at least this long so it reads as checking.</summary>
    private static readonly TimeSpan MinimumRecheckTime = TimeSpan.FromMilliseconds(900);

    [RelayCommand]
    private async Task Recheck()
    {
        // With "Reduce animations" on there is no arrow turning, so there is nothing to hold the result back for.
        var minimumSpin = Task.Delay(Motion.Enabled ? MinimumRecheckTime : TimeSpan.Zero);
        EngineEnvironment.ForgetSystemCopies(); // a tool installed meanwhile is found
        _downloads.RefreshStatus();
        _ = Task.Run(Filee.Engines.Translation.TranslatorConverter.PerformCheck);
        _catalog.Refresh();
        _ = _catalog.CheckInBackgroundAsync();
        await minimumSpin;
    }

    private void Move(EngineItemViewModel item, int delta)
    {
        if (MoveTo(item, Engines.IndexOf(item) + delta))
            SavePriority();
    }

    /// <summary>Moves <paramref name="item"/> to <paramref name="index"/> in the list (while dragging); false when it stays.</summary>
    public bool MoveTo(EngineItemViewModel item, int index)
    {
        var from = Engines.IndexOf(item);
        if (from < 0 || index < 0 || index >= Engines.Count || index == from)
            return false;
        Engines.Move(from, index);
        return true;
    }

    /// <summary>Saves the order of the list as the engine priority.</summary>
    public void SavePriority()
    {
        _store.Settings.EnginePriority = Engines.Select(e => e.Converter.Id).ToList();
        _store.SaveSettings();
    }
}
