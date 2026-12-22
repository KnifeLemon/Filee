// Optional engine downloads for the UI: one observable state per package, one install at a time, and a catalog
// refresh when an engine appears or disappears so donut slices and routes update immediately.

using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Filee.App.ViewModels;
using Filee.Core.Conversion;
using Filee.Core.Localization;
using Filee.Engines.Infrastructure;
using Filee.Engines.Office;
using Microsoft.Extensions.Logging;

namespace Filee.App.Services;

public enum EnginePackageStatus
{
    NotInstalled,
    Queued,
    Downloading,
    /// <summary>Copying and checking files the user brought (Install from downloaded files, #447).</summary>
    Copying,
    Unpacking,
    Installed,
    Failed,
    /// <summary>The user's own copy (Settings → Engines) or one found on the PC is used, nothing downloaded.</summary>
    OwnCopy,
}

/// <summary>Install state of one optional engine package, bound by the Engines page and the first-run setup.</summary>
public sealed partial class EnginePackageState : ObservableObject
{
    private readonly ILocalizer _loc;

    public EnginePackageState(EnginePackage package, ILocalizer loc)
    {
        Package = package;
        _loc = loc;
    }

    public EnginePackage Package { get; }
    public string Name => _loc[$"engines.package.{Package.Id}.name"];

    /// <summary>Whether the package card has a Settings button (LibreOffice: which conversions to PDF it takes over).</summary>
    public bool HasSettings => Package.Id == "libreoffice";

    /// <summary>Whisper's card has a field for extra whisper-cli arguments.</summary>
    public bool IsWhisper => Package.Id == "whisper";
    public string Description => _loc[$"engines.package.{Package.Id}.description"];

    public string Sizes => EngineDownloads.CanDownload(Package)
        ? _loc.Format("engines.package.size", FormatBytes(EngineDownloads.DownloadSize(Package)), FormatBytes(Package.InstalledSize))
        : _loc["engines.package.system_required"];

    /// <summary>
    /// How to get an engine Filee doesn't download on this system (FFmpeg and Ghostscript from Homebrew on macOS,
    /// the distribution's packages on Linux), in the app's language; null when Filee can download it or the engine is
    /// there already.
    /// </summary>
    public string? InstallGuidance
    {
        get
        {
            if (EngineDownloads.CanDownload(Package) || IsInstalled)
                return null;
            var system = OperatingSystem.IsMacOS() ? "macos" : OperatingSystem.IsLinux() ? "linux" : "windows";
            var key = $"engines.guidance.{system}.{Package.Id}";
            var text = _loc[key];
            return text != key ? text : _loc.Format($"engines.guidance.{system}", Name);
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsInstalled), nameof(IsBusy), nameof(CanInstall), nameof(CanRemove),
        nameof(UsesOwnCopy), nameof(CanUseOwnCopy), nameof(CanUpdate), nameof(HasOfflineMenu), nameof(CanInstallFromFiles),
        nameof(SourceText), nameof(UpdateText), nameof(InstallGuidance), nameof(HasOtherCopy), nameof(OtherCopyText), nameof(OffersInstall), nameof(InstallsOverCopy),
        nameof(StatusIsOk), nameof(StatusIsDanger), nameof(StatusIsWarn))]
    private EnginePackageStatus _status;

    /// <summary>
    /// Filee's download is installed but older than the version this Filee pins (engines.json changed with an app
    /// update): <see cref="CanUpdate"/> offers the new one.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUpdate), nameof(CanInstallFromFiles), nameof(SourceText), nameof(UpdateText),
        nameof(StatusIsOk), nameof(StatusIsWarn))]
    private bool _isOutdated;

    /// <summary>The version Filee downloads now, e.g. "8.0" for FFmpeg (the package's main component).</summary>
    public string? Version => EngineDownloads.Components.TryGetValue(Package.Components[0], out var component) ? component.Version : null;

    /// <summary>Filee's download is installed in an older version than the one Filee downloads now.</summary>
    public bool CanUpdate => Status == EnginePackageStatus.Installed && IsOutdated && EngineDownloads.CanDownload(Package);

    /// <summary>Folder of the copy in use while the status is <see cref="EnginePackageStatus.OwnCopy"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SourceText))]
    private string? _ownCopyFolder;

    /// <summary>The copy in use was found on the PC (PATH, Program Files), not chosen by the user.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstall), nameof(UsesOwnCopy), nameof(CanUseOwnCopy), nameof(CanInstallFromFiles), nameof(SourceText),
        nameof(OffersInstall), nameof(InstallsOverCopy))]
    private bool _fromSystem;

    /// <summary>
    /// The version of the copy in use when Filee didn't download it ("9.0"), once its program has told it.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SourceText), nameof(OffersInstall), nameof(InstallsOverCopy))]
    private string? _copyVersion;

    /// <summary>
    /// The version check of the copy in use has come back (with <see cref="CopyVersion"/>, or without when it can't be
    /// told): until then nothing is offered over it, so the card doesn't show Install for a moment.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersInstall), nameof(InstallsOverCopy))]
    private bool _copyVersionChecked;

    /// <summary>
    /// The copy found on the PC is older than the version Filee is tested with: Filee's download is offered.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersInstall), nameof(InstallsOverCopy), nameof(StatusIsOk), nameof(StatusIsWarn))]
    private bool _isOlderCopy;

    /// <summary>"Update recommended: 7.1 here, Filee is tested with 9.0" for an older copy, else null.</summary>
    [ObservableProperty]
    private string? _updateNote;

    /// <summary>
    /// A copy on the PC that isn't used because Filee's download is installed (it comes first): the card offers to use
    /// it instead, which removes Filee's download (<see cref="EngineCopy.OtherFolder"/>).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOtherCopy), nameof(OtherCopyText))]
    private string? _otherCopyFolder;

    /// <summary>The version of <see cref="OtherCopyFolder"/>'s copy, once its program has told it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OtherCopyText))]
    private string? _otherCopyVersion;

    /// <summary>
    /// <see cref="OtherCopyFolder"/>'s program started and answered (<see cref="CopyVersions.Runs"/>).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOtherCopy), nameof(OtherCopyText))]
    private bool _otherCopyRuns;

    /// <summary>
    /// Counts the reads of the card: a version check started before the latest read doesn't land on it.
    /// </summary>
    internal int VersionCheck { get; set; }

    /// <summary>0..100 while downloading or unpacking.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private double _progress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private string? _error;

    /// <summary>"120 MB / 420 MB · 8.4 MB/s · 36 s left" while downloading, empty otherwise.</summary>
    [ObservableProperty]
    private string _progressDetail = "";

    /// <summary>Ticked in the first-run setup.</summary>
    [ObservableProperty]
    private bool _selected;

    /// <summary>The engine is there: Filee's download or the user's own copy.</summary>
    public bool IsInstalled => Status is EnginePackageStatus.Installed or EnginePackageStatus.OwnCopy;
    public bool CanRemove => Status == EnginePackageStatus.Installed;
    /// <summary>The user chose this copy ("Stop using it" applies).</summary>
    public bool UsesOwnCopy => Status == EnginePackageStatus.OwnCopy && !FromSystem;
    public bool CanUseOwnCopy => Status is EnginePackageStatus.NotInstalled or EnginePackageStatus.Failed or EnginePackageStatus.Installed
                                 || (Status == EnginePackageStatus.OwnCopy && FromSystem);
    public bool IsBusy => Status is EnginePackageStatus.Queued or EnginePackageStatus.Downloading or EnginePackageStatus.Copying
        or EnginePackageStatus.Unpacking;
    /// <summary>Also when a copy on the PC is used: Filee's download is the tested version and wins once installed.</summary>
    public bool CanInstall => EngineDownloads.CanDownload(Package) && (Status is EnginePackageStatus.NotInstalled or EnginePackageStatus.Failed
                              || (Status == EnginePackageStatus.OwnCopy && FromSystem));

    /// <summary>
    /// The Engines page offers Filee's download: when the engine is missing, or over a copy on the PC older than the
    /// tested version or whose version can't be told (it may not start at all: a library missing, the wrong
    /// architecture; an FFmpeg nightly named by date is offered it too). A copy on the PC that is up to date is simply
    /// used; the first-run setup and the installer's choices still go by <see cref="CanInstall"/>.
    /// </summary>
    public bool OffersInstall => CanInstall && (Status != EnginePackageStatus.OwnCopy || IsOlderCopy ||
                                                (CopyVersionChecked && CopyVersion is null));

    /// <summary>The offered download would take the place of the copy on the PC ("Install Filee's copy").</summary>
    public bool InstallsOverCopy => OffersInstall && Status == EnginePackageStatus.OwnCopy;

    /// <summary>
    /// Filee's download is used and a copy on the PC could be used instead (<see cref="OtherCopyFolder"/>): its program
    /// starts (<see cref="OtherCopyRuns"/>), and Filee's download is that program alone. A download with more parts
    /// (Windows: LibreOffice's H2Orestart and Java, Whisper's model, a C++ runtime) would take parts with it that the
    /// copy on the PC doesn't have.
    /// </summary>
    public bool HasOtherCopy => Status == EnginePackageStatus.Installed && OtherCopyFolder is not null &&
                                OtherCopyRuns && Package.Components.Count == 1;

    /// <summary>
    /// The card's "Offline" menu (#447): install from files downloaded elsewhere, save the files for a computer without
    /// internet, copy the download links. Only for packages Filee downloads here, and not while one is busy.
    /// </summary>
    public bool HasOfflineMenu => EngineDownloads.CanDownload(Package) && !IsBusy;

    /// <summary>The files can be installed where Install or Update would download them.</summary>
    public bool CanInstallFromFiles => CanInstall || CanUpdate;

    // Colour of the status tag on the Engines page (Border.status in Soft.axaml); none of them = neutral (queued,
    // downloading...). Every engine that works is the same Ready; amber when its card recommends an update (Filee's
    // download has a new version, or the copy in use is older than the one Filee is tested with).
    public bool StatusIsOk => IsInstalled && !StatusIsWarn;
    public bool StatusIsWarn => (Status == EnginePackageStatus.Installed && IsOutdated) || (Status == EnginePackageStatus.OwnCopy && IsOlderCopy);
    public bool StatusIsDanger => Status == EnginePackageStatus.Failed;

    /// <summary>
    /// "Ready" for any engine that works, wherever it comes from (<see cref="SourceText"/> says where).
    /// </summary>
    public string StatusText => Status switch
    {
        EnginePackageStatus.Queued => _loc["engines.state.queued"],
        EnginePackageStatus.Downloading => _loc.Format("engines.state.downloading", (int)Progress),
        EnginePackageStatus.Copying => _loc.Format("engines.state.copying", (int)Progress),
        EnginePackageStatus.Unpacking => _loc["engines.state.unpacking"],
        EnginePackageStatus.Installed or EnginePackageStatus.OwnCopy => _loc["engines.available"],
        EnginePackageStatus.Failed => _loc.Format("engines.state.failed", Error ?? ""),
        _ => _loc["engines.state.not_installed"],
    };

    /// <summary>
    /// Where the engine in use comes from: "Filee's download · version 3.12 · 236 MB on disk", "On this computer ·
    /// /opt/homebrew/bin · version 8.0", "Your copy · …"; null while it isn't there.
    /// </summary>
    public string? SourceText => Status switch
    {
        EnginePackageStatus.Installed => Joined(_loc["engines.source.download"],
            IsOutdated || Version is null ? null : _loc.Format("engines.source.version", Version),
            _loc.Format("engines.source.on_disk", FormatBytes(Package.InstalledSize))),
        EnginePackageStatus.OwnCopy when OwnCopyFolder is not null => Joined(
            _loc[FromSystem ? "engines.source.system" : "engines.state.own_copy"], DisplayFolder(OwnCopyFolder),
            CopyVersion is null ? null : _loc.Format("engines.source.version", CopyVersion)),
        _ => null,
    };

    /// <summary>"New version 9.0" for an outdated download, else null.</summary>
    public string? UpdateText => CanUpdate ? _loc.Format("engines.state.update_available", Version ?? "") : null;

    /// <summary>
    /// "/usr/local/bin · version 3.13 (Filee's download would be removed)" for the unused copy on the PC.
    /// </summary>
    public string? OtherCopyText => HasOtherCopy
        ? _loc.Format("engines.other_copy_detail", Joined(DisplayFolder(OtherCopyFolder!),
            OtherCopyVersion is null ? null : _loc.Format("engines.source.version", OtherCopyVersion)))
        : null;

    private static string Joined(params string?[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));

    /// <summary>A macOS app's program folder as the app itself: "/Applications/calibre.app".</summary>
    internal static string DisplayFolder(string folder)
    {
        var trimmed = folder.TrimEnd('/', '\\');
        const string inside = "/Contents/MacOS";
        return trimmed.EndsWith(".app" + inside, StringComparison.OrdinalIgnoreCase) ? trimmed[..^inside.Length] : folder;
    }

    internal CancellationTokenSource? Cancellation { get; set; }

    /// <summary>Re-reads localized texts after a language change.</summary>
    internal void Relocalize() => OnPropertyChanged(string.Empty);

    /// <summary>"420 MB", "1.2 GB".</summary>
    public static string FormatBytes(long bytes) => bytes >= 1_000_000_000
        ? $"{bytes / 1_000_000_000.0:0.0} GB"
        : $"{Math.Max(1, bytes / 1_000_000)} MB";

    /// <summary>Download amounts and speeds with one decimal where it matters: "850 KB", "12.3 MB", "1.23 GB".</summary>
    public static string FormatAmount(double bytes) => bytes switch
    {
        >= 1_000_000_000 => $"{bytes / 1_000_000_000:0.00} GB",
        >= 100_000_000 => $"{bytes / 1_000_000:0} MB",
        >= 1_000_000 => $"{bytes / 1_000_000:0.0} MB",
        _ => $"{Math.Max(0, bytes / 1_000):0} KB",
    };

    /// <summary>Updates <see cref="ProgressDetail"/> from a download progress report.</summary>
    internal void ShowTransfer(long done, long total, TransferRate rate)
    {
        var remaining = rate.Remaining(done, total);
        var eta = remaining switch
        {
            null => _loc["engines.eta.estimating"],
            { TotalSeconds: < 60 } time => _loc.Format("engines.eta.seconds", Math.Max(1, (int)Math.Ceiling(time.TotalSeconds))),
            var time => _loc.Format("engines.eta.minutes", (int)Math.Ceiling(time.Value.TotalMinutes)),
        };
        ProgressDetail = _loc.Format("engines.progress_detail",
            FormatAmount(done), FormatAmount(total), FormatAmount(rate.BytesPerSecond), eta);
    }
}

public sealed class EngineDownloadService
{
    private readonly ILocalizer _loc;
    private readonly EngineInstaller _installer;
    private readonly ConverterCatalog _catalog;
    private readonly ILogger<EngineDownloadService> _logger;
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private int _warmingUp;

    /// <summary>Downloads and unpacks one package; tests swap it to hold an install open.</summary>
    internal Func<EnginePackage, IProgress<EngineInstallProgress>, CancellationToken, Task> InstallPackage { get; set; }

    /// <summary>Installs one package from the user's files (<see cref="EngineInstaller.InstallFromFilesAsync"/>); tests swap it.</summary>
    internal Func<EnginePackage, IReadOnlyList<string>, IProgress<EngineInstallProgress>, CancellationToken, Task> InstallPackageFromFiles { get; set; }

    /// <summary>Saves one package's downloads in a folder (<see cref="EngineInstaller.SaveFilesAsync"/>); tests swap it.</summary>
    internal Func<EnginePackage, string, IProgress<EngineInstallProgress>, CancellationToken, Task> SavePackageFiles { get; set; }

    /// <summary>
    /// The version of a copy's program (<see cref="CopyVersions.Installed"/>: package id, folder); tests swap it for
    /// programs that can't run on every system.
    /// </summary>
    internal Func<string, string, Version?> ReadVersion { get; set; }

    /// <summary>A copy's program starts (<see cref="CopyVersions.Runs"/>: package id, folder); tests swap it.</summary>
    internal Func<string, string, bool> CopyRuns { get; set; }

    public EngineDownloadService(ConverterCatalog catalog, ILocalizer loc, ILogger<EngineDownloadService> logger)
        : this(catalog, loc, logger, new EngineInstaller(EngineInstaller.CreateHttpClient(Timeout.InfiniteTimeSpan), logger: logger))
    {
    }

    /// <summary>
    /// With its own installer, and optionally its own <see cref="ReadVersion"/> and <see cref="CopyRuns"/>: tests
    /// install into and remove from a folder of their own.
    /// </summary>
    internal EngineDownloadService(ConverterCatalog catalog, ILocalizer loc, ILogger<EngineDownloadService> logger, EngineInstaller installer,
        Func<string, string, Version?>? readVersion = null, Func<string, string, bool>? copyRuns = null)
    {
        _catalog = catalog;
        _logger = logger;
        _loc = loc;
        _installer = installer;
        InstallPackage = _installer.InstallAsync;
        InstallPackageFromFiles = _installer.InstallFromFilesAsync;
        SavePackageFiles = _installer.SaveFilesAsync;
        ReadVersion = readVersion ?? CopyVersions.Installed;
        CopyRuns = copyRuns ?? CopyVersions.Runs;
        Packages = EngineDownloads.Packages.Select(p => new EnginePackageState(p, loc)).ToList();
        if (loc is LocalizationService localization)
            localization.LanguageChanged += (_, _) => Packages.ToList().ForEach(p => p.Relocalize());
        RefreshStatus();
    }

    public IReadOnlyList<EnginePackageState> Packages { get; }

    /// <summary>True while any package is downloading or waiting.</summary>
    public bool IsBusy => Packages.Any(p => p.IsBusy);

    /// <summary>
    /// Removes in the background what an earlier Filee downloaded and this one no longer uses: the Java runtime and the
    /// H2Orestart extension that came with LibreOffice (see <see cref="EngineInstaller.RemoveRetired"/>).
    /// </summary>
    public Task RemoveRetiredAsync() => Task.Run(_installer.RemoveRetired);

    /// <summary>Re-reads what is installed (e.g. after the user deleted a folder).</summary>
    public void RefreshStatus()
    {
        foreach (var state in Packages.Where(p => !p.IsBusy))
            state.Status = StatusOf(state);
    }

    /// <summary>
    /// The copy the engines use (<see cref="EngineInstaller.StatusOf"/>), and a copy on the PC that Filee's download
    /// hides. A copy Filee didn't download gets its version read in the background
    /// (<see cref="EnginePackageState.CopyVersion"/>, and <see cref="EnginePackageState.UpdateNote"/> when it is older
    /// than the tested one).
    /// </summary>
    private EnginePackageStatus StatusOf(EnginePackageState state)
    {
        var copy = _installer.StatusOf(state.Package);
        // The versions read for the same folders stay until they are read again, so the card doesn't blink on every
        // refresh.
        if (state.OwnCopyFolder != copy.Folder)
        {
            state.CopyVersion = null;
            state.CopyVersionChecked = false;
            state.IsOlderCopy = false;
            state.UpdateNote = null;
        }
        if (state.OtherCopyFolder != copy.OtherFolder)
        {
            state.OtherCopyVersion = null;
            state.OtherCopyRuns = false;
        }
        state.OwnCopyFolder = copy.Folder;
        state.FromSystem = copy.FromSystem;
        state.OtherCopyFolder = copy.OtherFolder;
        state.IsOutdated = copy.Outdated;
        var check = ++state.VersionCheck;
        if (copy.Folder is { } folder)
            _ = CheckVersionAsync(state, check, folder, other: false);
        if (copy.OtherFolder is { } otherFolder)
            _ = CheckVersionAsync(state, check, otherFolder, other: true);
        return copy.Status switch
        {
            EngineCopyStatus.OwnCopy => EnginePackageStatus.OwnCopy,
            EngineCopyStatus.Installed => EnginePackageStatus.Installed,
            _ => EnginePackageStatus.NotInstalled,
        };
    }

    /// <summary>
    /// Runs a copy's version check off the UI thread (it starts the program once) and shows the version; for the copy
    /// in use, also notes when it is older than the version Filee is tested with.
    /// </summary>
    private async Task CheckVersionAsync(EnginePackageState state, int check, string folder, bool other)
    {
        var id = state.Package.Id;
        var (read, runs) = (ReadVersion, CopyRuns);
        // A hidden copy is started first (not cached: it may have stopped working); its version comes from that same
        // start, and isn't asked for when it doesn't start (one that hangs costs one time-out, not two).
        var (installed, started, expected) = await Task.Run(() =>
        {
            try
            {
                var starts = !other || runs(id, folder);
                return (starts ? read(id, folder) : null, other && starts, CopyVersions.Expected(id));
            }
            catch (Exception ex)
            {
                // Something unforeseen (the folder unreadable, its file time out of reach): the version is unknown, the
                // hidden copy isn't offered, and the card is still marked checked.
                _logger.LogWarning(ex, "Reading the version of {Package} in {Folder} failed", id, folder);
                return ((Version?)null, false, (Version?)null);
            }
        });
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            // The card was read again since (Check again, an install): that read's own check lands instead.
            if (state.VersionCheck != check)
                return;
            if (other)
            {
                if (state.OtherCopyFolder != folder)
                    return;
                state.OtherCopyVersion = installed?.ToString(2);
                state.OtherCopyRuns = started;
                return;
            }
            if (state.OwnCopyFolder != folder)
                return;
            state.CopyVersion = installed?.ToString(2);
            state.CopyVersionChecked = true;
            state.IsOlderCopy = installed is not null && expected is not null && installed < expected;
            state.UpdateNote = state.IsOlderCopy
                ? _loc.Format("engines.update_recommended", installed!.ToString(2), expected!.ToString(2))
                : null;
        });
    }

    /// <summary>Filee's downloads that have a newer version now (only engines the user installed).</summary>
    public IReadOnlyList<EnginePackageState> Outdated => Packages.Where(p => p.CanUpdate).ToList();

    /// <summary>
    /// Downloads and installs a package, or the new version of an outdated one; packages queue up and install one
    /// after another. With <paramref name="files"/> the downloads are taken from those files or folders instead (#447).
    /// </summary>
    public async Task InstallAsync(EnginePackageState state, IReadOnlyList<string>? files = null)
    {
        if (!state.CanInstall && !state.CanUpdate)
            return;
        try
        {
            await RunQueuedAsync(state, (progress, token) => files is null
                ? InstallPackage(state.Package, progress, token)
                : InstallPackageFromFiles(state.Package, files, progress, token));
            // Read from disk, not set: the copy that was in use and its notes give way, a copy on the PC now hidden is
            // offered instead, and an update is no longer offered (#867).
            state.Status = StatusOf(state);
            _catalog.Refresh();
            if (state.Package.ConverterIds.Contains("libreoffice"))
                WarmUpInBackground(TimeSpan.Zero);
        }
        catch (OperationCanceledException)
        {
            state.Status = StatusOf(state);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Installing engine package {Package} failed", state.Package.Id);
            state.Error = ErrorText(_loc, ex);
            state.Status = EnginePackageStatus.Failed;
        }
    }

    /// <summary>
    /// Saves a package's downloads in <paramref name="folder"/> for a computer without internet (#447), in the same
    /// queue as installs, with the card showing the download. What is installed stays as it was. Returns null when the
    /// files are saved (<c>Saved</c>), else the reason when it failed (null when it was cancelled).
    /// </summary>
    public async Task<(bool Saved, string? Error)> SaveFilesAsync(EnginePackageState state, string folder)
    {
        if (state.IsBusy || !EngineDownloads.CanDownload(state.Package))
            return (false, null);
        try
        {
            await RunQueuedAsync(state, (progress, token) => SavePackageFiles(state.Package, folder, progress, token));
            return (true, null);
        }
        catch (OperationCanceledException)
        {
            return (false, null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Saving the files of engine package {Package} failed", state.Package.Id);
            return (false, ErrorText(_loc, ex));
        }
        finally
        {
            state.Status = StatusOf(state);
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> for a package when the packages before it have finished, with its progress on the
    /// package's card. Its errors are the caller's.
    /// </summary>
    private async Task RunQueuedAsync(EnginePackageState state, Func<IProgress<EngineInstallProgress>, CancellationToken, Task> work)
    {
        using var cancellation = new CancellationTokenSource();
        state.Cancellation = cancellation;
        state.Error = null;
        state.Progress = 0;
        state.Status = EnginePackageStatus.Queued;
        try
        {
            await _oneAtATime.WaitAsync(cancellation.Token);
            try
            {
                // Progress<T> reports on the UI thread it was created on.
                var clock = Stopwatch.StartNew();
                var rate = new TransferRate();
                var progress = new Progress<EngineInstallProgress>(p =>
                {
                    if (!state.IsBusy)
                        return;
                    state.Status = p.Stage switch
                    {
                        EngineInstallStage.Downloading => EnginePackageStatus.Downloading,
                        EngineInstallStage.Copying => EnginePackageStatus.Copying,
                        _ => EnginePackageStatus.Unpacking,
                    };
                    state.Progress = p.Fraction * 100;
                    if (p.Stage == EngineInstallStage.Downloading && p.BytesTotal > 0)
                    {
                        rate.Add(clock.Elapsed, p.BytesDone);
                        state.ShowTransfer(p.BytesDone, p.BytesTotal, rate);
                    }
                    else
                    {
                        state.ProgressDetail = "";
                    }
                });
                await Task.Run(() => work(progress, cancellation.Token), cancellation.Token);
            }
            finally
            {
                _oneAtATime.Release();
            }
        }
        finally
        {
            state.Cancellation = null;
            state.ProgressDetail = "";
        }
    }

    /// <summary>
    /// The reason on the Engines card: an installer's error.* reason in the user's language (#527), also when another
    /// Filee holds the package (#963).
    /// </summary>
    internal static string ErrorText(ILocalizer loc, Exception ex) =>
        ex is HttpRequestException ? ex.Message
        : ex.GetBaseException() is EngineBusyException ? loc["error.engine_busy"]
        : ex.GetBaseException() is ConversionRefusedException refused ? FailureText.Reason(loc, refused.ErrorKey, refused.Detail)
        : ex.GetBaseException().Message;

    public void Cancel(EnginePackageState state) => state.Cancellation?.Cancel();

    /// <summary>
    /// Prepares LibreOffice's worker profiles in the background, so the first document conversion is as quick as the
    /// following ones (LibreOffice's first start with a new profile takes 2-3× longer). One run at a time; does
    /// nothing when LibreOffice is missing or already prepared.
    /// </summary>
    public void WarmUpInBackground(TimeSpan delay)
    {
        if (Interlocked.Exchange(ref _warmingUp, 1) == 1)
            return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay);
                foreach (var libreOffice in _catalog.All.OfType<LibreOfficeConverter>())
                {
                    var prepared = await libreOffice.WarmUpAsync();
                    if (prepared > 0)
                        _logger.LogInformation("Prepared {Count} LibreOffice profile(s)", prepared);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Preparing LibreOffice failed");
            }
            finally
            {
                Interlocked.Exchange(ref _warmingUp, 0);
            }
        });
    }

    /// <summary>
    /// Uses the copy on the PC in <paramref name="folder"/> (the one the user confirmed) instead of Filee's download,
    /// which is removed (#867). The copy is started again first (the search is cached until Check again, and the copy
    /// may have been uninstalled or stopped working since): when it is gone, no longer starts, or is no longer the one
    /// on the card, Filee's download is kept, the cards and converters are read again and the key of the reason is
    /// returned.
    /// </summary>
    public async Task<string?> UseOtherCopyAsync(EnginePackageState state, string folder)
    {
        // A second click while the copy is being started again waits for nothing: the first one does the switch.
        if (!_switching.Add(state))
            return null;
        try
        {
            return await SwitchAsync(state, folder);
        }
        finally
        {
            _switching.Remove(state);
        }
    }

    private readonly HashSet<EnginePackageState> _switching = [];

    private async Task<string?> SwitchAsync(EnginePackageState state, string folder)
    {
        var id = state.Package.Id;
        var runs = CopyRuns;
        bool works;
        try
        {
            works = state.HasOtherCopy && state.OtherCopyFolder == folder &&
                    await Task.Run(() => EngineEnvironment.FolderWithPrograms(id, folder) is not null && runs(id, folder));
        }
        catch (Exception ex)
        {
            // As in CheckVersionAsync: whatever went wrong, the copy isn't taken as working and the download is kept.
            _logger.LogWarning(ex, "Checking the copy of {Package} in {Folder} failed", id, folder);
            works = false;
        }
        // Filee's download was removed meanwhile (Remove on the same card): there is nothing left to switch from.
        if (state.Status != EnginePackageStatus.Installed)
            return null;
        if (!works || state.OtherCopyFolder != folder)
        {
            EngineEnvironment.ForgetSystemCopies();
            RefreshStatus();
            _catalog.Refresh();
            return "engines.other_copy_gone";
        }
        return Uninstall(state);
    }

    /// <summary>
    /// Removes a package. Returns null when it's gone, else the key of the reason: its files are in use (a conversion
    /// is running), or another Filee is installing or removing it (#963).
    /// </summary>
    public string? Uninstall(EnginePackageState state)
    {
        if (state.IsBusy)
            return "engines.remove_failed";
        try
        {
            _installer.Uninstall(state.Package);
            // A copy on the PC takes over when there is one. Searched again: the one found while the download was there
            // may have been the download itself, through a link that now leads nowhere.
            EngineEnvironment.ForgetSystemCopy(state.Package.Id);
            state.Status = StatusOf(state);
            _catalog.Refresh();
            return null;
        }
        catch (EngineBusyException ex)
        {
            _logger.LogWarning(ex, "Removing engine package {Package} failed", state.Package.Id);
            return "error.engine_busy";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Removing engine package {Package} failed", state.Package.Id);
            RefreshStatus();
            return "engines.remove_failed";
        }
    }
}
