// Verto fork policy: the upstream updater is disabled. Verto's version numbering (1.0) is not Filee's, so
// comparing it with Filee releases would offer a "required" Filee update and could replace the fork with upstream.
// The production constructor therefore refuses checks, periodic checks, downloads, self-update and the download
// page before any network or installer path runs. The internal test constructor can still exercise the inherited
// machinery with a fake handler. RepositoryUrl remains for attribution and issue links; it is not an update feed
// for this fork.

using System.ComponentModel;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Filee.Core.Settings;
using Filee.Platform.Windows;
using Microsoft.Extensions.Logging;

namespace Filee.App.Services;

/// <summary>Where an in-app update stands.</summary>
public enum UpdateStep
{
    Idle,
    Downloading,
    /// <summary>The installer is running (it shows its own progress window and closes Filee).</summary>
    Installing,
    /// <summary>The update did not work; the download page was opened instead.</summary>
    Failed,
    /// <summary>The user said no to the administrator prompt, or closed Setup.</summary>
    Cancelled,
}

public sealed partial class UpdateService : ObservableObject
{
    /// <summary>How often a running Filee (it lives in the tray for days) looks for a new version.</summary>
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

    /// <summary>A download that receives nothing for this long is given up.</summary>
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Win32 ERROR_CANCELLED: the user declined the UAC prompt.</summary>
    private const int ErrorCancelled = 1223;

    /// <summary>
    /// Setup without the wizard: only its progress window shows. Updates keep the earlier choices anyway, and Setup
    /// starts Filee again when it is done.
    /// </summary>
    internal const string InstallerArguments = "/SILENT /NORESTART";

    private readonly ILogger<UpdateService> _log;
    private readonly HttpClient _http;
    private readonly bool _updatesEnabled;
    private DispatcherTimer? _timer;
    private ReleaseFile? _installer;
    private ReleaseFile? _checksums;

    /// <summary>GitHub failed for a file of this update: the next ones are tried on the mirror first.</summary>
    private bool _mirrorFirst;

    /// <summary>
    /// Filee's copy of every Windows release file since 2.4.1 (Cloudflare R2), at &lt;version&gt;/&lt;file name&gt; with
    /// GitHub's file names (build/sign-release.ps1 puts them there). GitHub's download links redirect to another
    /// server, which some networks can't reach in time (#1593). Whatever comes from here is checked exactly like
    /// GitHub's file: the signed SHA256SUMS, the installer's SHA-256 and its publisher. Linux and macOS files aren't
    /// copied there.
    /// </summary>
    internal const string MirrorRoot = "https://dl.filee.sh/";

    /// <summary>
    /// Whether this fork may check for or install updates. Always false in production: Verto must never offer
    /// or install a Filee upstream release. Re-enabling requires a Verto release feed and version policy first.
    /// </summary>
    public static bool UpdatesEnabled => false;

    public UpdateService(ILogger<UpdateService> log) : this(log, new HttpClientHandler(), UpdatesEnabled)
    {
    }

    /// <param name="handler">Network access; tests pass a handler that simulates being offline.</param>
    /// <param name="updatesEnabled">Tests only: exercise the inherited updater machinery without enabling it in the app.</param>
    internal UpdateService(ILogger<UpdateService> log, HttpMessageHandler handler, bool updatesEnabled = true)
    {
        _log = log;
        _updatesEnabled = updatesEnabled;
        // Downloads use their own stall timeout (StallTimeout); this one covers the API call, the response headers and
        // the small files (SHA256SUMS and its signature, a few hundred bytes). Waiting longer for those doesn't help: one
        // that hasn't come in 20 s is stuck, and the mirror is tried instead (FetchAsync).
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Verto", CurrentVersion));
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    /// <summary>GitHub repository from Directory.Build.props (FileeRepositoryUrl).</summary>
    public static string RepositoryUrl =>
        typeof(UpdateService).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "RepositoryUrl")?.Value ?? "https://github.com/juanKuganda/Filee2";

    public static string CurrentVersion =>
        typeof(UpdateService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(UpdateService).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>GitHub's "new issue" page (bug report or feature request template).</summary>
    public static string NewIssueUrl => RepositoryUrl.TrimEnd('/') + "/issues/new/choose";

    /// <summary>GitHub's "new issue" page with the bug report form already chosen.</summary>
    public static string BugReportUrl => RepositoryUrl.TrimEnd('/') + "/issues/new?template=bug_report.yml";

    /// <summary>GitHub's "new issue" page with the feature request form already chosen.</summary>
    public static string FeatureRequestUrl => RepositoryUrl.TrimEnd('/') + "/issues/new?template=feature_request.yml";

    /// <summary>Release page with every file, including the portable zip.</summary>
    public static string LatestReleaseUrl => RepositoryUrl.TrimEnd('/') + "/releases/latest";

    /// <summary>The website: one big download button, friendlier than the GitHub release page.</summary>
    public const string WebsiteUrl = "https://github.com/juanKuganda/Filee2";

    /// <summary>
    /// True when this copy was installed by Setup on Windows (uninstall.exe; the Inno Setup installer of 1.x put unins000.exe there),
    /// by install.sh on Linux (.filee-package marker containing com.filee.app), or as a Filee bundle in a standard macOS Applications folder.
    /// Only then can the new installer update it in place; the portable zip and a copy run from source have no uninstaller.
    /// </summary>
    private static readonly bool InstalledCopy =
        OperatingSystem.IsWindows() && IsInstalledIn(AppContext.BaseDirectory)
        || OperatingSystem.IsLinux() && IsLinuxInstalled(AppContext.BaseDirectory)
        || OperatingSystem.IsMacOS() && IsMacInstalled(AppContext.BaseDirectory);

    /// <summary>
    /// Installed by Windows Setup or Linux install.sh, and not marked portable. A marked copy uses the portable updater
    /// so an installer cannot register it or replace the user's installed copy.
    /// </summary>
    public static bool IsInstalled => !PortableMode.IsEnabled && InstalledCopy;

    /// <summary>
    /// Whether this installed or marked portable copy supports in-place updates.
    /// </summary>
    public static bool CanSelfUpdate => UpdatesEnabled &&
        ((OperatingSystem.IsWindows() && (IsInstalled || PortableMode.IsEnabled))
        || (OperatingSystem.IsLinux() && (IsInstalled || PortableMode.IsEnabled)));

    internal static bool IsInstalledIn(string folder) =>
        File.Exists(Path.Combine(folder, "uninstall.exe")) || File.Exists(Path.Combine(folder, "unins000.exe"));

    internal static bool IsLinuxInstalled(string baseDirectory)
    {
        var marker = Path.Combine(baseDirectory, ".filee-package");
        try
        {
            return File.Exists(marker) && File.ReadAllText(marker).Trim() == "com.filee.app";
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Checks whether the running app is the Filee bundle in /Applications or the current user's Applications folder.</summary>
    internal static bool IsMacInstalled(string baseDirectory, string? homeDirectory = null)
    {
        const string contentsDirectory = "/Contents/MacOS";
        var normalizedBase = baseDirectory.Replace('\\', '/').TrimEnd('/');
        if (!normalizedBase.EndsWith(contentsDirectory, StringComparison.Ordinal))
            return false;

        var bundle = normalizedBase[..^contentsDirectory.Length];
        var home = (homeDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)).Replace('\\', '/').TrimEnd('/');
        return bundle.Equals("/Applications/Filee.app", StringComparison.Ordinal)
               || bundle.Equals(home + "/Applications/Filee.app", StringComparison.Ordinal);
    }

    /// <summary>Returns the RID for the current Linux process architecture ("linux-x64" or "linux-arm64").</summary>
    internal static string GetLinuxRid() => GetLinuxRid(RuntimeInformation.ProcessArchitecture);

    /// <summary>Maps <paramref name="architecture"/> to supported Linux RIDs or throws <see cref="PlatformNotSupportedException"/>.</summary>
    internal static string GetLinuxRid(Architecture architecture) =>
        architecture switch
        {
            Architecture.X64 => "linux-x64",
            Architecture.Arm64 => "linux-arm64",
            var arch => throw new PlatformNotSupportedException($"Unsupported Linux architecture: {arch}"),
        };

    /// <summary>
    /// The Windows release files for a process of <paramref name="architecture"/>: "win-arm64" for the native ARM64
    /// build, "win" (the x64 files) otherwise. It is the process, not the PC: the x64 build on Windows on ARM keeps
    /// updating to the x64 build it is.
    /// </summary>
    internal static string GetWindowsTarget(Architecture architecture) => architecture == Architecture.Arm64 ? "win-arm64" : "win";

    private static bool IsWindowsTarget(string target) =>
        target is "win" or "win-arm64" or "win-portable" or "win-arm64-portable";

    private static bool IsWindowsPortable(string target) =>
        target is "win-portable" or "win-arm64-portable";

    /// <summary>Returns the RID for the current macOS process architecture ("osx-x64" or "osx-arm64").</summary>
    internal static string GetMacRid() => GetMacRid(RuntimeInformation.ProcessArchitecture);

    /// <summary>Maps <paramref name="architecture"/> to supported macOS RIDs or throws <see cref="PlatformNotSupportedException"/>.</summary>
    internal static string GetMacRid(Architecture architecture) =>
        architecture switch
        {
            Architecture.X64 => "osx-x64",
            Architecture.Arm64 => "osx-arm64",
            var arch => throw new PlatformNotSupportedException($"Unsupported macOS architecture: {arch}"),
        };

    /// <summary>Target platform for release assets ("win", "win-arm64", "win-portable", "win-arm64-portable", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64"). Tests can override this.</summary>
    internal string TargetPlatform { get; set; } = DefaultTargetPlatform();

    private static string DefaultTargetPlatform()
    {
        if (OperatingSystem.IsWindows())
        {
            var arch = GetWindowsTarget(RuntimeInformation.ProcessArchitecture);
            if (PortableMode.IsEnabled)
                return $"{arch}-portable";
            if (InstalledCopy)
                return arch;
            return "unsupported";
        }
        if (OperatingSystem.IsLinux())
        {
            try
            {
                return GetLinuxRid();
            }
            catch (PlatformNotSupportedException)
            {
                return "unsupported";
            }
        }
        if (OperatingSystem.IsMacOS())
        {
            try
            {
                return GetMacRid();
            }
            catch (PlatformNotSupportedException)
            {
                return "unsupported";
            }
        }
        return "unsupported";
    }

    /// <summary>Starts an external process. Tests can override this to intercept installer execution.</summary>
    internal Func<ProcessStartInfo, Process?> StartProcess { get; set; } = psi => Process.Start(psi);

    /// <summary>Invoked after a successful in-app update to gracefully exit the running application.</summary>
    internal Action? RequestApplicationShutdown { get; set; }

    /// <summary>Allows tests to redirect Linux installation target directory to an isolated temporary folder.</summary>
    internal string? LinuxInstallDirectoryOverride { get; set; }

    /// <summary>Allows tests to redirect Windows portable target directory to an isolated temporary folder.</summary>
    internal string? WindowsInstallDirectoryOverride { get; set; }

    /// <summary>Allows tests to redirect the macOS application bundle updated by the detached helper.</summary>
    internal string? MacInstallDirectoryOverride { get; set; }

    /// <summary>Allows tests to redirect update failure marker path to an isolated temporary location.</summary>
    internal string? FailureMarkerPathOverride { get; set; }

    /// <summary>The log file path recorded in the update failure marker from the previous run, if any.</summary>
    internal string? LastFailureLogPath { get; private set; }

    /// <summary>Whether <see cref="UpdateAsync"/> installs by itself (<see cref="CanSelfUpdate"/>; tests set it).</summary>
    internal bool InstallsItself { get; init; } = CanSelfUpdate;

    /// <summary>
    /// Who signed a program, if Windows trusts the signature (<see cref="Authenticode.TrustedSigner"/>; the flag also
    /// checks revocation). Tests replace it.
    /// </summary>
    internal Func<string, bool, AuthenticodeSigner?> SignerOf { get; init; } = Authenticode.TrustedSigner;

    /// <summary>This copy of Filee, whose publisher must have signed the installer too (tests set it).</summary>
    internal string? OwnProgram { get; init; } = Environment.ProcessPath;

    /// <summary>
    /// The public key that signs every release's SHA256SUMS files (FileeUpdatePublicKey, see
    /// <see cref="UpdateSignature"/>), or null in a build without one. With a key, an update whose checksum file has
    /// no valid signature is refused on every platform. Tests set it.
    /// </summary>
    internal string? UpdatePublicKey { get; init; } = BuildValue("FileeUpdatePublicKey");

    /// <summary>
    /// The publisher an official build takes installers from (FileeExpectedPublisher and its issuer), whether this
    /// copy is signed or not; null compares with whoever signed this copy. Tests set it.
    /// </summary>
    internal PublisherPin? ExpectedPublisher { get; init; } = PublisherPin.From(
        BuildValue("FileeExpectedPublisher"), BuildValue("FileeExpectedIssuer"), BuildValue("FileeExpectedSignerKeys"));

    /// <summary>The newer version found by the last check (e.g. "1.0.2"), or null when up to date / unknown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUpdateAvailable))]
    private string? _latestVersion;

    public bool IsUpdateAvailable => _updatesEnabled && LatestVersion is not null;

    /// <summary>What the versions between this one and <see cref="LatestVersion"/> change, newest first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Level), nameof(IsRequired), nameof(IsOptional))]
    private IReadOnlyList<ReleaseNote> _notes = [];

    /// <summary>How much the update matters: the highest level of the versions it brings.</summary>
    public UpdateLevel Level => ReleaseNotes.Highest(Notes);

    public bool IsRequired => Level == UpdateLevel.Required;
    public bool IsOptional => Level == UpdateLevel.Optional;

    /// <summary>Progress of an in-app update.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    private UpdateStep _step;

    /// <summary>Download progress, 0 to 100.</summary>
    [ObservableProperty] private int _downloadPercent;

    public bool IsBusy => Step is UpdateStep.Downloading or UpdateStep.Installing;

    /// <summary>
    /// Raised on the UI thread after every check that finds a newer version than this one (<see cref="CheckAsync"/>,
    /// so every few hours too), also when the last check already found it: whoever shows a card decides whether it is
    /// due (<see cref="UpdateNoticeRules"/>), so a card put off with Later comes back while Filee keeps running.
    /// </summary>
    public event EventHandler<string>? UpdateFound;

    /// <summary>
    /// True for published builds (the installer and the portable zip are published with <c>-p:FileeRelease=true</c>),
    /// false when running from source. Keeps development builds out of the registry.
    /// </summary>
    public static bool IsReleaseBuild =>
        typeof(UpdateService).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Any(a => a.Key == "FileeRelease" && a.Value == "true");

    /// <summary>A value the build put into the assembly (AssemblyMetadata, Filee.App.csproj), or null when empty.</summary>
    private static string? BuildValue(string key) =>
        typeof(UpdateService).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == key)?.Value is { Length: > 0 } value ? value.Trim() : null;

    /// <summary>Checks the latest release now. Returns the newer version, or null when up to date or offline.</summary>
    public async Task<string?> CheckAsync(CancellationToken cancellationToken = default)
    {
        if (!_updatesEnabled)
        {
            LatestVersion = null;
            Notes = [];
            return null;
        }
        await RefreshAsync(announce: true, cancellationToken);
        return LatestVersion;
    }

    /// <summary>
    /// Asks GitHub for the latest release and keeps its files for <see cref="UpdateAsync"/>. With
    /// <paramref name="announce"/>, a newer version than this one raises <see cref="UpdateFound"/>. False when the
    /// answer didn't come (offline, an error): what the last check found stays.
    /// </summary>
    internal async Task<bool> RefreshAsync(bool announce, CancellationToken cancellationToken = default)
    {
        if (!_updatesEnabled)
            return true;
        try
        {
            var api = RepositoryUrl.TrimEnd('/').Replace("https://github.com/", "https://api.github.com/repos/", StringComparison.OrdinalIgnoreCase)
                      + "/releases/latest";
            using var response = await _http.GetAsync(api, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _log.LogInformation("Update check: {Status}", response.StatusCode); // e.g. 404 before the first release
                return false;
            }
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var tag = json.RootElement.TryGetProperty("tag_name", out var value) ? value.GetString() : null;
            // GitHub leaves pre-releases out of /releases/latest, but a test version (the 3.0.0 Beta) published without
            // the flag, or tagged "v3.0.0-beta.1", would still come here, and TryParse reads that tag as 3.0.0. Such a
            // release is never offered: the answer counts as "no update".
            if (IsTrue(json.RootElement, "prerelease") || IsTrue(json.RootElement, "draft") || IsPreRelease(tag))
            {
                _log.LogInformation("Update check: {Tag} is a pre-release, not offered", tag);
                tag = null;
            }
            var newer = IsNewer(tag, CurrentVersion) ? Normalize(tag!) : null;
            (_installer, _checksums) = tag is not null && TargetPlatform != "unsupported"
                ? FindFiles(json.RootElement, TargetPlatform)
                : (null, null);
            // No other platform's installer instead: on an ARM64 build, a release with only the x64 Setup would install
            // fine over it, but turn a native install into an emulated one without asking. Update then fails like for
            // any release without this platform's installer, and the download page is still there.
            if (newer is not null && _installer is null)
                _log.LogInformation("Update check: {Tag} has no {Target} installer", tag, TargetPlatform);
            IReadOnlyList<ReleaseNote> notes = [];
            if (newer is not null)
            {
                var body = json.RootElement.TryGetProperty("body", out var text) ? text.GetString() : null;
                notes = await NotesAsync(api[..^"/latest".Length], newer, cancellationToken)
                        ?? ReleaseNotes.Between([(tag!, body)], CurrentVersion, newer);
            }
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Notes = notes; // before Publish: UpdateFound decides by the level
                Publish(newer, announce);
            });
            return true;
        }
        // Offline, DNS failure, timeout, a connection dropped while reading, or an unexpected answer: Filee works
        // offline, so a failed check is only logged and the next one is tried later.
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException
                                       or InvalidOperationException)
        {
            _log.LogInformation("Update check failed: {Message}", ex.Message);
            return false;
        }
    }

    /// <summary>
    /// The notes of every release from this version up to <paramref name="latest"/> (someone a few versions behind sees
    /// all of them), or null when the list doesn't come.
    /// </summary>
    private async Task<IReadOnlyList<ReleaseNote>?> NotesAsync(string releasesApi, string latest, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.GetAsync(releasesApi + "?per_page=30", cancellationToken);
            if (!response.IsSuccessStatusCode)
                return null;
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (json.RootElement.ValueKind != JsonValueKind.Array)
                return null;
            var releases = json.RootElement.EnumerateArray()
                .Where(r => !IsTrue(r, "draft") && !IsTrue(r, "prerelease"))
                .Select(r => (Tag: r.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "",
                              Body: r.TryGetProperty("body", out var b) ? b.GetString() : null))
                .ToList();
            return ReleaseNotes.Between(releases, CurrentVersion, latest);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException
                                       or InvalidOperationException)
        {
            _log.LogInformation("Release notes: {Message}", ex.Message);
            return null;
        }
    }

    /// <summary>Whether a release's <paramref name="flag"/> ("draft", "prerelease") is set.</summary>
    private static bool IsTrue(JsonElement release, string flag) =>
        release.TryGetProperty(flag, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>Checks shortly after start and then every few hours while <paramref name="enabled"/> says so.</summary>
    public void StartPeriodicChecks(Func<bool> enabled, TimeSpan firstDelay)
    {
        if (!_updatesEnabled || _timer is not null)
            return;
        _timer = new DispatcherTimer { Interval = firstDelay };
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = CheckInterval;
            if (enabled())
                await CheckAsync();
        };
        _timer.Start();
    }

    /// <summary>
    /// What every "Update" button does. An installed copy downloads, verifies and runs the new installer; anything
    /// else (portable, run from source, the release has no installer) opens a download page. Safe to call twice.
    /// </summary>
    public async Task UpdateAsync()
    {
        if (!_updatesEnabled || IsBusy)
            return;
        if (!InstallsItself)
        {
            OpenDownloadPage();
            return;
        }
        // The release found by the last check (up to hours ago) may have a newer one after it: ask again, so Update
        // installs the latest release rather than the one announced earlier. Offline, the earlier answer is used.
        Step = UpdateStep.Downloading;
        DownloadPercent = 0;
        if (await RefreshAsync(announce: false) && !IsUpdateAvailable)
        {
            _log.LogInformation("Update: already on the latest release");
            Step = UpdateStep.Idle;
            return;
        }
        if (_installer is null || _checksums is null)
        {
            Fail("release", new InvalidDataException("The latest release has no installer or no checksum file"));
            return;
        }

        var linuxPortable = OperatingSystem.IsLinux() && PortableMode.IsEnabled
            && TargetPlatform.StartsWith("linux-", StringComparison.OrdinalIgnoreCase);
        if (IsWindowsTarget(TargetPlatform) || linuxPortable)
        {
            if (IsWindowsPortable(TargetPlatform) || linuxPortable)
            {
                string? workspace = null;
                string archive;
                try
                {
                    workspace = CreateSecureWorkspace();
                    var progress = new Progress<int>(percent => DownloadPercent = percent);
                    archive = await DownloadInstallerAsync(workspace, progress);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException
                                               or InvalidDataException or UnauthorizedAccessException)
                {
                    DeleteSecureWorkspace(workspace);
                    Fail("download", ex);
                    return;
                }

                var stagingDir = Path.Combine(workspace, "payload");
                string payloadDir;
                try
                {
                    Directory.CreateDirectory(stagingDir);
                    payloadDir = linuxPortable ? ExtractLinuxArchive(archive, stagingDir) : ExtractZipArchive(archive, stagingDir);
                    var newFileeExe = Path.Combine(payloadDir, "Filee.exe");
                    if (!linuxPortable && ExpectedPublisher is not null)
                    {
                        await Task.Run(() => CheckPublisher(newFileeExe));
                    }
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                                               or UpdateVerificationException)
                {
                    DeleteSecureWorkspace(workspace);
                    Fail("extract", ex);
                    return;
                }

                var targetInstallDir = WindowsInstallDirectoryOverride ?? AppContext.BaseDirectory;
                var stagingExe = Path.Combine(payloadDir, linuxPortable ? "Filee" : "Filee.exe");
                var currentPid = Environment.ProcessId;
                var logDir = Path.Combine(UserDataStore.DefaultDirectory, "logs");
                Directory.CreateDirectory(logDir);
                var logFile = Path.Combine(logDir, "verto-{DateTime.Now:yyyyMMdd}.log");
                var markerFile = FailureMarkerPathOverride ?? Path.Combine(UserDataStore.DefaultDirectory, ".update-failed");

                Process? helper;
                try
                {
                    if (linuxPortable)
                        targetInstallDir = UnixPortableUpdatePaths.ResolveRoot(Environment.ProcessPath!);
                    var startInfo = new ProcessStartInfo(stagingExe)
                    {
                        WorkingDirectory = payloadDir,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    };
                    startInfo.ArgumentList.Add("--update-swap");
                    startInfo.ArgumentList.Add(currentPid.ToString());
                    startInfo.ArgumentList.Add(targetInstallDir);
                    startInfo.ArgumentList.Add(logFile);
                    startInfo.ArgumentList.Add(markerFile);
                    startInfo.ArgumentList.Add(payloadDir);

                    helper = StartProcess(startInfo);
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    DeleteSecureWorkspace(workspace);
                    Fail("start", ex);
                    return;
                }

                _log.LogInformation("Started portable update helper for {Version}, exiting current process", LatestVersion);
                Step = UpdateStep.Installing;
                RequestApplicationShutdown?.Invoke();
                return;
            }

            var folder = Path.Combine(Path.GetTempPath(), AppIdentity.Name + "-update");
            string installer;
            try
            {
                var progress = new Progress<int>(percent => DownloadPercent = percent);
                installer = await DownloadInstallerAsync(folder, progress);
                // WinVerifyTrust hashes the whole installer and may ask the certificate authority about revocation.
                await Task.Run(() => CheckPublisher(installer));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException
                                           or InvalidDataException or UnauthorizedAccessException)
            {
                Fail("download", ex);
                return;
            }

            Process? setup;
            try
            {
                setup = StartProcess(new ProcessStartInfo(installer, InstallerArguments) { UseShellExecute = true });
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
            {
                _log.LogInformation("Update cancelled at the administrator prompt");
                Step = UpdateStep.Cancelled;
                return;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                Fail("start", ex);
                return;
            }

            _log.LogInformation("Started the installer for {Version}", LatestVersion);
            Step = UpdateStep.Installing;
            if (setup is null)
                return;

            using (setup)
                await setup.WaitForExitAsync();
            _log.LogInformation("Installer ended with exit code {Code}", setup.ExitCode);
            Step = setup.ExitCode == 0 ? UpdateStep.Idle : UpdateStep.Cancelled;
            return;
        }

        var isLinux = TargetPlatform.StartsWith("linux-", StringComparison.OrdinalIgnoreCase);
        var isMac = TargetPlatform.StartsWith("osx-", StringComparison.OrdinalIgnoreCase);
        if (isLinux || isMac)
        {
            string? workspace = null;
            string installer;
            try
            {
                workspace = CreateSecureWorkspace();
                var progress = new Progress<int>(percent => DownloadPercent = percent);
                installer = await DownloadInstallerAsync(workspace, progress);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException
                                           or InvalidDataException or UnauthorizedAccessException)
            {
                DeleteSecureWorkspace(workspace);
                Fail("download", ex);
                return;
            }

            var stagingDir = Path.Combine(workspace, "payload");
            string payloadDir;
            try
            {
                Directory.CreateDirectory(stagingDir);
                payloadDir = isLinux ? ExtractLinuxArchive(installer, stagingDir) : ExtractMacArchive(installer, stagingDir);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                DeleteSecureWorkspace(workspace);
                Fail("extract", ex);
                return;
            }

            var scriptPath = Path.Combine(payloadDir, "install.sh");
            var targetInstallDir = isLinux
                ? LinuxInstallDirectoryOverride ?? GetLinuxInstallDirectory()
                : MacInstallDirectoryOverride ?? GetMacInstallDirectory();
            var newExe = isLinux ? Path.Combine(targetInstallDir, "Filee")
                : Path.Combine(targetInstallDir, "Contents", "MacOS", "Filee");
            var currentPid = Environment.ProcessId;
            var logDir = Path.Combine(UserDataStore.DefaultDirectory, "logs");
            Directory.CreateDirectory(logDir);
            var logFile = Path.Combine(logDir, "verto-{DateTime.Now:yyyyMMdd}.log");
            var markerFile = FailureMarkerPathOverride ?? Path.Combine(UserDataStore.DefaultDirectory, ".update-failed");

            Process? helper;
            try
            {
                var startInfo = new ProcessStartInfo("/bin/sh")
                {
                    WorkingDirectory = payloadDir,
                    UseShellExecute = false,
                };
                startInfo.ArgumentList.Add("-c");
                startInfo.ArgumentList.Add(
                    "for _ in $(seq 1 600); do if ! kill -0 \"$1\" 2>/dev/null; then break; fi; sleep 0.1; done; " +
                    "if kill -0 \"$1\" 2>/dev/null; then echo \"Update aborted: Filee (PID $1) did not exit within timeout\" >> \"$5\"; rm -rf \"$6\" 2>/dev/null; exit 1; fi; " +
                    (isLinux ? "\"$2\" --upgrade" : "\"$2\" --upgrade \"$3\"") + " >> \"$5\" 2>&1; " +
                    "status=$?; " +
                    "rm -rf \"$6\" 2>/dev/null; " +
                    "if [ $status -eq 0 ]; then " +
                    "if [ -x \"$4\" ]; then exec \"$4\" --background --whats-new; else echo \"Update succeeded but '$4' is not executable\" >> \"$5\"; exit 1; fi; " +
                    "else " +
                    "echo \"Update failed with status $status\" >> \"$5\"; " +
                    "echo \"$5\" > \"$7.tmp\" 2>/dev/null && mv -f \"$7.tmp\" \"$7\" 2>/dev/null || true; " +
                    "if [ -x \"$4\" ]; then exec \"$4\" --background; else echo \"Cannot restart Filee: '$4' is not executable after rollback\" >> \"$5\"; exit $status; fi; " +
                    "fi"
                );
                startInfo.ArgumentList.Add("_");
                startInfo.ArgumentList.Add(currentPid.ToString());
                startInfo.ArgumentList.Add(scriptPath);
                startInfo.ArgumentList.Add(targetInstallDir);
                startInfo.ArgumentList.Add(newExe);
                startInfo.ArgumentList.Add(logFile);
                startInfo.ArgumentList.Add(workspace);
                startInfo.ArgumentList.Add(markerFile);

                helper = StartProcess(startInfo);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                DeleteSecureWorkspace(workspace);
                Fail("start", ex);
                return;
            }

            _log.LogInformation("Started update helper for {Version}, exiting current process", LatestVersion);
            Step = UpdateStep.Installing;
            RequestApplicationShutdown?.Invoke();
            return;
        }

        throw new PlatformNotSupportedException("In-app update is only supported on Windows, Linux and macOS");
    }

    /// <summary>
    /// Downloads the installer of the latest release into <paramref name="folder"/> and checks its SHA-256 against
    /// the release's checksum file (and, with <see cref="UpdatePublicKey"/>, that file's signature). Returns the
    /// verified file; throws <see cref="InvalidDataException"/> when it does not match, and
    /// <see cref="UpdateVerificationException"/> when the checksum file is not signed with the key.
    /// </summary>
    internal async Task<string> DownloadInstallerAsync(string folder, IProgress<int>? progress,
        CancellationToken cancellationToken = default)
    {
        var installer = _installer ?? throw new InvalidOperationException("No installer in the latest release");
        var checksums = _checksums ?? throw new InvalidOperationException("No checksum file in the latest release");
        _mirrorFirst = false;

        var sums = await FetchAsync(checksums, file => GetBytesAsync(file.Url, cancellationToken), cancellationToken);
        if (UpdatePublicKey is { } key)
            await CheckSignatureAsync(checksums, sums, installer, key, cancellationToken);
        var expected = ParseChecksum(Encoding.UTF8.GetString(sums).TrimStart('\uFEFF'), installer.Name)
                       ?? throw new InvalidDataException($"{checksums.Name} has no line for {installer.Name}");

        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, installer.Name);
        // Downloaded already (Update pressed again after a declined prompt): reuse it if it is still intact.
        if (File.Exists(target) && await Sha256Async(target, cancellationToken) == expected)
        {
            progress?.Report(100);
            return target;
        }
        foreach (var old in Directory.EnumerateFiles(folder))
            TryDelete(old);

        var partial = target + ".part";
        TryDelete(partial);
        await FetchAsync(installer, async file =>
        {
            await DownloadAsync(file, partial, progress, cancellationToken);
            return true;
        }, cancellationToken);
        var actual = await Sha256Async(partial, cancellationToken);
        if (actual != expected)
        {
            TryDelete(partial);
            throw new InvalidDataException($"{installer.Name}: SHA-256 {actual} does not match {expected}");
        }
        File.Move(partial, target, overwrite: true);
        return target;
    }

    /// <summary>
    /// Throws <see cref="UpdateVerificationException"/> unless <paramref name="sums"/> is signed with
    /// <paramref name="publicKey"/> (the .sig file next to it on the release) and the installer it lists is a newer
    /// version than this one. Whoever could replace the installer on the release could replace the checksum file too,
    /// but not sign it; the version keeps an older signed release from being handed out under a new tag.
    /// </summary>
    private async Task CheckSignatureAsync(ReleaseFile checksums, byte[] sums, ReleaseFile installer, string publicKey,
        CancellationToken cancellationToken)
    {
        var name = checksums.Name + UpdateSignature.Extension;
        var file = new ReleaseFile(name, checksums.Url + UpdateSignature.Extension, 0);
        byte[] signature;
        try
        {
            signature = await FetchAsync(file, f => GetBytesAsync(f.Url, cancellationToken), cancellationToken);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            throw new UpdateVerificationException($"The release has no {name}");
        }
        if (!UpdateSignature.Verify(sums, Encoding.ASCII.GetString(signature), publicKey))
            throw new UpdateVerificationException($"{name} is not a valid signature of {checksums.Name} by Filee's update key");
        var version = VersionInName().Match(installer.Name);
        if (!version.Success || !IsNewer(version.Groups[1].Value, CurrentVersion))
            throw new UpdateVerificationException($"{installer.Name} is not a newer version than {CurrentVersion}");
        _log.LogInformation("{Name} is signed with Filee's update key", checksums.Name);
    }

    /// <summary>"Filee-2.4.0-win-Setup.exe" → 2.4.0.</summary>
    [GeneratedRegex(@"^Filee-(\d+\.\d+\.\d+)-")]
    private static partial Regex VersionInName();

    /// <summary>
    /// Throws <see cref="UpdateVerificationException"/> (and deletes the installer) unless <paramref name="installer"/>
    /// is signed by the publisher this build names (<see cref="ExpectedPublisher"/>) or, without one, by the publisher
    /// that signed this copy of Filee. The checksum file sits on the same release as the installer, so it can't tell a
    /// replaced installer from the real one; the signature can. A subject is only text, so the certificate authority
    /// that issued the certificate must match too. A copy that is not signed itself and names no publisher (built from
    /// source) has nothing to compare with and keeps to the checksum.
    /// </summary>
    internal void CheckPublisher(string installer)
    {
        Func<AuthenticodeSigner?, bool> accepts;
        string expected;
        if (ExpectedPublisher is { } pin)
        {
            accepts = signer => signer is not null && pin.Accepts(signer);
            expected = pin.Subject;
        }
        else if ((OwnProgram is null ? null : SignerOf(OwnProgram, false)) is { } own)
        {
            accepts = signer => signer is not null && signer.SamePublisher(own);
            expected = Describe(own);
        }
        else
        {
            _log.LogInformation("This copy of Filee is not signed: the installer is checked by its SHA-256 only");
            return;
        }
        var signer = SignerOf(installer, true);
        if (accepts(signer))
            return;
        // A signature that holds without the revocation check failed only that check: the certificate authority
        // could not be reached (offline, a proxy or a firewall) or the certificate was revoked.
        var reason = signer is null && accepts(SignerOf(installer, false))
            ? $"is signed by {expected}, but the revocation check failed (the certificate authority could not be " +
              "reached, or the certificate was revoked)"
            : $"is signed by {(signer is null ? "no publisher Windows trusts" : Describe(signer))}, not by {expected}";
        TryDelete(installer);
        throw new UpdateVerificationException($"{Path.GetFileName(installer)} {reason}");
    }

    private static string Describe(AuthenticodeSigner signer) => $"{signer.Subject} (issued by {signer.Issuer})";

    /// <summary>
    /// The publisher an official build accepts: the certificate's subject, the certificate authorities that may have
    /// issued it ("|" between several, so a build can know the next one before the certificate is renewed), and
    /// optionally the SHA-256 of the public keys it may have (any key when there are none).
    /// </summary>
    internal sealed record PublisherPin(string Subject, IReadOnlyList<string> Issuers, IReadOnlyList<string> Keys)
    {
        public bool Accepts(AuthenticodeSigner signer) =>
            signer.Subject == Subject && Issuers.Contains(signer.Issuer)
            && (Keys.Count == 0 || Keys.Contains(signer.KeySha256, StringComparer.OrdinalIgnoreCase));

        /// <summary>The pin from the build's values, or null without a subject (Filee.App.csproj requires an issuer with it).</summary>
        public static PublisherPin? From(string? subject, string? issuers, string? keys) =>
            subject is null ? null : new PublisherPin(subject, Split(issuers), Split(keys));

        private static string[] Split(string? list) =>
            list?.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
    }

    /// <summary>
    /// The mirror's address of a Windows release file (<see cref="MirrorRoot"/>&lt;version&gt;/&lt;name&gt;, the version
    /// from the name), or null for another platform's file or a name without a version.
    /// </summary>
    internal string? MirrorUrl(string name)
    {
        if (!IsWindowsTarget(TargetPlatform))
            return null;
        var version = VersionInName().Match(name);
        return version.Success ? MirrorRoot + version.Groups[1].Value + "/" + Uri.EscapeDataString(name) : null;
    }

    /// <summary>
    /// Runs <paramref name="fetch"/> for the release's file and, when that fails on the way (an HTTP error, a timeout, a
    /// cut connection), for the mirror's copy of it; after a failure on GitHub, the update's later files try the mirror
    /// first. Only the transport changes: the caller checks what comes back the same way whichever answered. When both
    /// fail, GitHub's error is thrown.
    /// </summary>
    private async Task<T> FetchAsync<T>(ReleaseFile file, Func<ReleaseFile, Task<T>> fetch, CancellationToken cancellationToken)
    {
        if (MirrorUrl(file.Name) is not { } url)
            return await fetch(file);
        var mirror = file with { Url = url };
        var (first, second) = _mirrorFirst ? (mirror, file) : (file, mirror);
        T result;
        try
        {
            result = await fetch(first);
        }
        catch (Exception ex) when (FailedOnTheWay(ex, cancellationToken))
        {
            _log.LogWarning("Update: {Name} from {Source} failed ({Message}); trying {Other}", file.Name, Host(first),
                ex.Message, Host(second));
            if (first == file)
                _mirrorFirst = true;
            try
            {
                result = await fetch(second);
            }
            catch (Exception again) when (FailedOnTheWay(again, cancellationToken))
            {
                _log.LogWarning("Update: {Name} from {Source} failed too ({Message})", file.Name, Host(second), again.Message);
                ExceptionDispatchInfo.Throw(first == file ? ex : again);
                throw; // not reached: Throw always throws
            }
            first = second;
        }
        _log.LogInformation("Update: {Name} from {Source}", file.Name, Host(first));
        return result;

        static string Host(ReleaseFile f) => new Uri(f.Url).Host;
    }

    /// <summary>The download itself failed: not a file that arrived and was refused, and not the user cancelling.</summary>
    private static bool FailedOnTheWay(Exception ex, CancellationToken cancellationToken) =>
        ex is HttpRequestException or TaskCanceledException or IOException
        && ex is not UpdateVerificationException
        && !cancellationToken.IsCancellationRequested;

    private async Task DownloadAsync(ReleaseFile file, string path, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stall.CancelAfter(StallTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, file.Url);
        request.Headers.Accept.ParseAdd("application/octet-stream");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token);
        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength ?? file.Size;
        await using var source = await response.Content.ReadAsStreamAsync(stall.Token);
        await using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        var buffer = new byte[81920];
        long received = 0;
        var lastPercent = -1;
        int read;
        while ((read = await source.ReadAsync(buffer, stall.Token)) > 0)
        {
            stall.CancelAfter(StallTimeout); // the timeout is for silence, not for the whole 100 MB
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            received += read;
            var percent = total > 0 ? (int)Math.Min(100, received * 100 / total) : 0;
            if (percent != lastPercent)
                progress?.Report(lastPercent = percent);
        }
        if (file.Size > 0 && received != file.Size)
            throw new IOException($"{file.Name}: got {received} of {file.Size} bytes");
    }

    private async Task<byte[]> GetBytesAsync(string url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd("application/octet-stream");
        using var response = await _http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    /// <summary>Opens a download page: the website for installed copies, the release page (portable zip) otherwise.</summary>
    public void OpenDownloadPage()
    {
        if (!_updatesEnabled)
            return;
        var url = IsInstalled ? WebsiteUrl : LatestReleaseUrl;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            _log.LogWarning(ex, "Could not open {Url}", url);
        }
    }

    /// <summary>Last error encountered by <see cref="UpdateAsync"/>.</summary>
    internal Exception? LastError { get; private set; }

    /// <summary>
    /// Raised on the UI thread when an installed copy could not download or start the new installer. The app says so
    /// and, once the user presses OK, opens <see cref="WebsiteUrl"/> (<see cref="OpenDownloadPage"/>).
    /// </summary>
    public event EventHandler? UpdateFailed;

    private void Fail(string stage, Exception ex)
    {
        LastError = ex;
        _log.LogWarning(ex, "In-app update failed ({Stage})", stage);
        Step = UpdateStep.Failed;
        UpdateFailed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Checks whether a previous in-app update attempt failed before restarting.
    /// If an update failure marker exists, safely reads the log path, consumes (deletes) the marker,
    /// logs the failure, sets <see cref="Step"/> to <see cref="UpdateStep.Failed"/>, and returns <c>true</c>.
    /// </summary>
    public bool CheckPendingFailure(string? dataDir = null)
    {
        var markerPath = FailureMarkerPathOverride ?? Path.Combine(dataDir ?? UserDataStore.DefaultDirectory, ".update-failed");
        if (!File.Exists(markerPath))
            return false;

        string? logPath = null;
        try
        {
            var content = File.ReadAllText(markerPath).Trim();
            if (!string.IsNullOrWhiteSpace(content)
                && Path.IsPathRooted(content)
                && !content.Any(char.IsControl)
                && (File.Exists(content) || content.EndsWith(".log", StringComparison.OrdinalIgnoreCase)))
            {
                logPath = content;
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Failed to read update failure marker at {MarkerPath}", markerPath);
        }
        finally
        {
            try
            {
                File.Delete(markerPath);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Failed to delete update failure marker at {MarkerPath}", markerPath);
            }
        }

        LastFailureLogPath = logPath;
        _log.LogWarning("In-app update failed during previous run. Log: {LogPath}", logPath ?? "(unknown)");
        Step = UpdateStep.Failed;
        return true;
    }

    private void Publish(string? newer, bool announce)
    {
        LatestVersion = _updatesEnabled ? newer : null;
        if (_updatesEnabled && announce && newer is not null)
            UpdateFound?.Invoke(this, newer);
    }

    /// <summary>The installer the next update downloads (tests).</summary>
    internal ReleaseFile? Installer => _installer;

    /// <summary>A file attached to a release.</summary>
    internal sealed record ReleaseFile(string Name, string Url, long Size);

    /// <summary>Picks the installer/archive and checksum file matching the target platform from a GitHub release (null when missing).</summary>
    internal static (ReleaseFile? Installer, ReleaseFile? Checksums) FindFiles(JsonElement release, string? target = "win")
    {
        target ??= "win";
        ReleaseFile? installer = null, checksums = null;
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return (null, null);

        // Windows has one checksum file for x64 and ARM64, Filee-<v>-SHA256SUMS.txt: Filee 2.4.0 and older take the
        // last file ending in -SHA256SUMS.txt that isn't Linux or macOS, so an ARM64 one next to it would break their
        // updates. The x64 Setup is Filee-<v>-win-Setup.exe, the ARM64 one Filee-<v>-win-arm64-Setup.exe; the portable
        // zips are Filee-<v>-win-Portable.zip and Filee-<v>-win-arm64-Portable.zip and share that checksum file.
        var isUnix = target.StartsWith("linux-", StringComparison.OrdinalIgnoreCase)
                     || target.StartsWith("osx-", StringComparison.OrdinalIgnoreCase);
        var isWinPortable = IsWindowsPortable(target);

        string expectedInstallerSuffix;
        string expectedChecksumsSuffix;

        if (isUnix)
        {
            expectedInstallerSuffix = $"-{target}.tar.gz";
            expectedChecksumsSuffix = $"-{target}-SHA256SUMS.txt";
        }
        else if (isWinPortable)
        {
            expectedInstallerSuffix = target == "win-arm64-portable" ? "-win-arm64-Portable.zip" : "-win-Portable.zip";
            expectedChecksumsSuffix = "-SHA256SUMS.txt";
        }
        else
        {
            expectedInstallerSuffix = $"-{target}-Setup.exe";
            expectedChecksumsSuffix = "-SHA256SUMS.txt";
        }

        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
            var size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var bytes) ? bytes : 0;
            if (name.Length == 0 || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                continue;

            if (name.EndsWith(expectedInstallerSuffix, StringComparison.OrdinalIgnoreCase))
            {
                installer = new ReleaseFile(name, url, size);
            }
            else if (name.EndsWith(expectedChecksumsSuffix, StringComparison.OrdinalIgnoreCase))
            {
                // The other platforms' checksum files end in -SHA256SUMS.txt too (-linux-x64-), and so does
                // the ARM64 build's own one (CI's package), should one ever be attached.
                if (!isUnix && (name.Contains("-linux-", StringComparison.OrdinalIgnoreCase)
                                 || name.Contains("-osx-", StringComparison.OrdinalIgnoreCase)
                                 || name.Contains("-win-arm64-", StringComparison.OrdinalIgnoreCase)))
                    continue;

                checksums = new ReleaseFile(name, url, size);
            }
        }
        return (installer, checksums);
    }

    private const UnixFileMode RwxMask =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    /// <summary>
    /// Extracts a Linux release archive (.tar.gz) into <paramref name="destinationDirectory"/> with security validation
    /// (rejecting path traversal, absolute paths, unsafe entry types, directory symlinks, and escaping/component symlinks).
    /// Returns the path to the extracted payload folder containing <c>install.sh</c>.
    /// </summary>
    internal static string ExtractLinuxArchive(string archivePath, string destinationDirectory) =>
        ExtractUnixArchive(archivePath, destinationDirectory, "Filee", "filee-cli");

    /// <summary>
    /// Extracts a macOS release archive with the system tar extractor. The managed reader cannot parse the pax headers
    /// that macOS tar writes for extended attributes, which hold part of the app's code signature.
    /// </summary>
    internal static string ExtractMacArchive(string archivePath, string destinationDirectory)
    {
        if (!OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("macOS archives can only be extracted on macOS.");
        if (!File.Exists(archivePath))
            throw new FileNotFoundException("Archive file not found", archivePath);
        if (Directory.Exists(destinationDirectory) && Directory.EnumerateFileSystemEntries(destinationDirectory).Any())
            throw new InvalidDataException("macOS archive destination must be empty.");

        Directory.CreateDirectory(destinationDirectory);
        var tar = new ProcessStartInfo("/usr/bin/tar")
        {
            UseShellExecute = false,
            RedirectStandardError = true,
        };
        tar.ArgumentList.Add("-xzf");
        tar.ArgumentList.Add(archivePath);
        tar.ArgumentList.Add("-C");
        tar.ArgumentList.Add(destinationDirectory);

        using var process = Process.Start(tar) ?? throw new InvalidDataException("Could not start the macOS tar extractor.");
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidDataException($"macOS archive extraction failed: {error.Trim()}");

        ValidateMacArchiveTree(destinationDirectory);
        var payloadDir = ValidateExtractedUnixPayload(destinationDirectory, Path.Combine("Filee.app", "Contents", "MacOS", "Filee"), null);
        var bundleId = ReadBundleIdentifier(Path.Combine(payloadDir, "Filee.app", "Contents", "Info.plist"));
        if (bundleId != "com.filee.app")
            throw new InvalidDataException("Archive Filee.app does not have the com.filee.app bundle identifier.");
        return payloadDir;
    }

    private static void ValidateMacArchiveTree(string destinationDirectory)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationDirectory));
        var rootWithSeparator = root + Path.DirectorySeparatorChar;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                var info = new FileInfo(path);
                if (info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    var target = Path.GetFullPath(Path.Combine(directory, info.LinkTarget ?? string.Empty));
                    if (!target.StartsWith(rootWithSeparator, StringComparison.Ordinal))
                        throw new InvalidDataException($"Archive symlink '{path}' points outside the extraction directory.");
                    continue;
                }

                if (Directory.Exists(path))
                    pending.Push(path);
            }
        }
    }

    private static string? ReadBundleIdentifier(string infoPlist)
    {
        try
        {
            var dictionary = XDocument.Load(infoPlist).Root?.Element("dict")?.Elements().ToList();
            if (dictionary is null)
                return null;
            for (var index = 0; index + 1 < dictionary.Count; index += 2)
            {
                if (dictionary[index].Name.LocalName == "key" && dictionary[index].Value == "CFBundleIdentifier")
                    return dictionary[index + 1].Value;
            }
        }
        catch (Exception ex) when (ex is IOException or System.Xml.XmlException)
        {
            return null;
        }
        return null;
    }

    private static string ExtractUnixArchive(string archivePath, string destinationDirectory, string executablePath, string? cliPath)
    {
        if (!File.Exists(archivePath))
            throw new FileNotFoundException("Archive file not found", archivePath);

        var fullDestRoot = Path.GetFullPath(destinationDirectory);
        if (!fullDestRoot.EndsWith(Path.DirectorySeparatorChar))
            fullDestRoot += Path.DirectorySeparatorChar;

        Directory.CreateDirectory(fullDestRoot);

        using (var fileStream = File.OpenRead(archivePath))
        using (var gzipStream = new GZipStream(fileStream, CompressionMode.Decompress))
        using (var tarReader = new TarReader(gzipStream))
        {
            while (tarReader.GetNextEntry() is { } entry)
            {
                if (entry.EntryType is TarEntryType.GlobalExtendedAttributes or TarEntryType.ExtendedAttributes)
                    continue;

                if (string.IsNullOrWhiteSpace(entry.Name))
                    throw new InvalidDataException("Archive contains an entry with an empty name.");

                if (Path.IsPathRooted(entry.Name) || entry.Name.StartsWith('/') || entry.Name.StartsWith('\\') || entry.Name.Contains('\\'))
                    throw new InvalidDataException($"Archive entry '{entry.Name}' has an invalid or rooted path.");

                var destinationPath = Path.GetFullPath(Path.Combine(fullDestRoot, entry.Name));
                if (!destinationPath.StartsWith(fullDestRoot, StringComparison.Ordinal))
                    throw new InvalidDataException($"Archive entry '{entry.Name}' attempts path traversal outside destination.");

                // Validate that no ancestor directory component between fullDestRoot and destinationPath is a symlink on disk
                ValidateNoSymlinkComponents(fullDestRoot, destinationPath);

                switch (entry.EntryType)
                {
                    case TarEntryType.Directory:
                        if (Path.Exists(destinationPath))
                        {
                            var info = new DirectoryInfo(destinationPath);
                            if (info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                                throw new InvalidDataException($"Archive entry '{entry.Name}' conflicts with an existing symbolic link.");
                        }
                        Directory.CreateDirectory(destinationPath);
                        break;

                    case TarEntryType.RegularFile:
                    case TarEntryType.V7RegularFile:
                        if (Directory.Exists(destinationPath))
                            throw new InvalidDataException($"Archive entry '{entry.Name}' conflicts with an existing directory.");

                        var parentDir = Path.GetDirectoryName(destinationPath);
                        if (!string.IsNullOrEmpty(parentDir))
                            Directory.CreateDirectory(parentDir);

                        // If destinationPath already exists and is a symlink, delete it rather than writing through it
                        if (Path.Exists(destinationPath))
                        {
                            var existingInfo = new FileInfo(destinationPath);
                            if (existingInfo.LinkTarget is not null || existingInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
                                File.Delete(destinationPath);
                        }

                        entry.ExtractToFile(destinationPath, overwrite: true);

                        if (!OperatingSystem.IsWindows())
                        {
                            var mode = (entry.Mode & RwxMask) | UnixFileMode.UserRead | UnixFileMode.UserWrite;
                            File.SetUnixFileMode(destinationPath, mode);
                        }
                        break;

                    case TarEntryType.SymbolicLink:
                        if (string.IsNullOrWhiteSpace(entry.LinkName)
                            || Path.IsPathRooted(entry.LinkName)
                            || entry.LinkName.StartsWith('/')
                            || entry.LinkName.StartsWith('\\')
                            || entry.LinkName.Contains('\\'))
                        {
                            throw new InvalidDataException($"Tar symlink '{entry.Name}' has an invalid target '{entry.LinkName}'.");
                        }

                        var linkParent = Path.GetDirectoryName(destinationPath)!;
                        var linkTarget = Path.GetFullPath(Path.Combine(linkParent, entry.LinkName));
                        if (!linkTarget.StartsWith(fullDestRoot, StringComparison.Ordinal))
                        {
                            throw new InvalidDataException($"Tar symlink '{entry.Name}' points outside destination directory: '{entry.LinkName}'.");
                        }

                        // Directory symlinks are disallowed to prevent symlink-component traversal and link-order attacks
                        if (Directory.Exists(linkTarget))
                        {
                            throw new InvalidDataException($"Tar symlink '{entry.Name}' points to a directory, which is prohibited.");
                        }

                        if (Directory.Exists(destinationPath))
                            throw new InvalidDataException($"Archive symlink '{entry.Name}' conflicts with an existing directory.");

                        if (!string.IsNullOrEmpty(linkParent))
                            Directory.CreateDirectory(linkParent);

                        if (Path.Exists(destinationPath))
                            File.Delete(destinationPath);

                        File.CreateSymbolicLink(destinationPath, entry.LinkName);
                        break;

                    case TarEntryType.HardLink:
                        if (string.IsNullOrWhiteSpace(entry.LinkName)
                            || Path.IsPathRooted(entry.LinkName)
                            || entry.LinkName.StartsWith('/')
                            || entry.LinkName.StartsWith('\\')
                            || entry.LinkName.Contains('\\'))
                        {
                            throw new InvalidDataException($"Tar hard link '{entry.Name}' has an invalid target '{entry.LinkName}'.");
                        }

                        var hardTarget = Path.GetFullPath(Path.Combine(fullDestRoot, entry.LinkName));
                        if (!hardTarget.StartsWith(fullDestRoot, StringComparison.Ordinal))
                        {
                            throw new InvalidDataException($"Tar hard link '{entry.Name}' points outside destination directory: '{entry.LinkName}'.");
                        }

                        if (Directory.Exists(hardTarget))
                        {
                            throw new InvalidDataException($"Tar hard link '{entry.Name}' points to a directory, which is prohibited.");
                        }

                        if (!File.Exists(hardTarget))
                        {
                            throw new InvalidDataException($"Tar hard link '{entry.Name}' target '{entry.LinkName}' does not exist.");
                        }

                        if (Directory.Exists(destinationPath))
                            throw new InvalidDataException($"Archive hard link '{entry.Name}' conflicts with an existing directory.");

                        var hardParent = Path.GetDirectoryName(destinationPath);
                        if (!string.IsNullOrEmpty(hardParent))
                            Directory.CreateDirectory(hardParent);

                        if (Path.Exists(destinationPath))
                            File.Delete(destinationPath);

                        File.Copy(hardTarget, destinationPath, overwrite: true);
                        break;

                    default:
                        throw new InvalidDataException($"Unsupported or unsafe tar entry type '{entry.EntryType}' for entry '{entry.Name}'.");
                }
            }
        }

        return ValidateExtractedUnixPayload(fullDestRoot, executablePath, cliPath);
    }

    private static string ValidateExtractedUnixPayload(string destinationDirectory, string executablePath, string? cliPath)
    {
        var rootTrimmed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationDirectory));
        string payloadDir;
        if (File.Exists(Path.Combine(rootTrimmed, "install.sh")))
        {
            payloadDir = rootTrimmed;
        }
        else
        {
            var candidates = Directory.GetDirectories(rootTrimmed)
                .Where(d => File.Exists(Path.Combine(d, "install.sh")))
                .ToList();
            if (candidates.Count == 1)
            {
                payloadDir = candidates[0];
            }
            else
            {
                throw new InvalidDataException("Archive does not contain a single valid Filee payload with install.sh");
            }
        }

        var installSh = Path.Combine(payloadDir, "install.sh");
        var fileeExe = Path.Combine(payloadDir, executablePath);
        if (!File.Exists(installSh) || !File.Exists(fileeExe))
        {
            throw new InvalidDataException("Archive is missing install.sh or Filee executable in the payload directory.");
        }

        if (!OperatingSystem.IsWindows())
        {
            EnsureExecutable(installSh);
            EnsureExecutable(fileeExe);
            if (cliPath is { } cliRelativePath && File.Exists(Path.Combine(payloadDir, cliRelativePath)))
                EnsureExecutable(Path.Combine(payloadDir, cliRelativePath));
            var uninstall = Path.Combine(payloadDir, "uninstall.sh");
            if (File.Exists(uninstall))
                EnsureExecutable(uninstall);
        }

        return payloadDir;
    }

    /// <summary>
    /// Extracts a Windows portable zip archive into <paramref name="destinationDirectory"/> with security validation
    /// (rejecting path traversal, absolute paths, empty entry names, and escaping symlinks/reparse points).
    /// Returns the directory path containing <c>Filee.exe</c>.
    /// </summary>
    internal static string ExtractZipArchive(string archivePath, string destinationDirectory)
    {
        if (!File.Exists(archivePath))
            throw new FileNotFoundException("Archive file not found", archivePath);

        var fullDestRoot = Path.GetFullPath(destinationDirectory);
        if (!fullDestRoot.EndsWith(Path.DirectorySeparatorChar))
            fullDestRoot += Path.DirectorySeparatorChar;

        Directory.CreateDirectory(fullDestRoot);

        using (var zipStream = File.OpenRead(archivePath))
        using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Read))
        {
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrWhiteSpace(entry.FullName))
                    throw new InvalidDataException("Archive contains an entry with an empty name.");

                var entryName = entry.FullName.Replace('\\', '/');
                if (Path.IsPathRooted(entryName) || entryName.StartsWith('/') || entry.FullName.Contains(':'))
                    throw new InvalidDataException($"Archive entry '{entry.FullName}' has an invalid or rooted path.");

                var destinationPath = Path.GetFullPath(Path.Combine(fullDestRoot, entry.FullName));
                if (!destinationPath.StartsWith(fullDestRoot, StringComparison.Ordinal))
                    throw new InvalidDataException($"Archive entry '{entry.FullName}' attempts path traversal outside destination.");

                ValidateNoSymlinkComponents(fullDestRoot, destinationPath);

                if (entryName.EndsWith('/'))
                {
                    if (Path.Exists(destinationPath))
                    {
                        var info = new DirectoryInfo(destinationPath);
                        if (info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                            throw new InvalidDataException($"Archive entry '{entry.FullName}' conflicts with an existing symbolic link.");
                    }
                    Directory.CreateDirectory(destinationPath);
                }
                else
                {
                    if (Directory.Exists(destinationPath))
                        throw new InvalidDataException($"Archive entry '{entry.FullName}' conflicts with an existing directory.");

                    var parentDir = Path.GetDirectoryName(destinationPath);
                    if (!string.IsNullOrEmpty(parentDir))
                        Directory.CreateDirectory(parentDir);

                    if (Path.Exists(destinationPath))
                    {
                        var existingInfo = new FileInfo(destinationPath);
                        if (existingInfo.LinkTarget is not null || existingInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
                            File.Delete(destinationPath);
                    }

                    entry.ExtractToFile(destinationPath, overwrite: true);
                }
            }
        }

        var rootTrimmed = Path.TrimEndingDirectorySeparator(fullDestRoot);
        string payloadDir;
        if (File.Exists(Path.Combine(rootTrimmed, "Filee.exe")))
        {
            payloadDir = rootTrimmed;
        }
        else
        {
            var candidates = Directory.GetDirectories(rootTrimmed)
                .Where(d => File.Exists(Path.Combine(d, "Filee.exe")))
                .ToList();
            if (candidates.Count == 1)
            {
                payloadDir = candidates[0];
            }
            else
            {
                throw new InvalidDataException("Archive does not contain a single valid Filee payload with Filee.exe.");
            }
        }

        return payloadDir;
    }

    /// <summary>
    /// Verifies that no intermediate directory component between <paramref name="rootPath"/> and <paramref name="targetPath"/> is a symbolic link.
    /// </summary>
    private static void ValidateNoSymlinkComponents(string rootPath, string targetPath)
    {
        var current = rootPath.TrimEnd(Path.DirectorySeparatorChar);
        var relative = Path.GetRelativePath(current, targetPath);
        var segments = relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);

        for (var i = 0; i < segments.Length - 1; i++)
        {
            current = Path.Combine(current, segments[i]);
            if (Path.Exists(current))
            {
                var dirInfo = new DirectoryInfo(current);
                if (dirInfo.LinkTarget is not null || dirInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    throw new InvalidDataException($"Archive path component '{segments[i]}' in '{relative}' is a symbolic link.");
                }
            }
        }
    }

    private static void EnsureExecutable(string path)
    {
        if (!OperatingSystem.IsWindows() && File.Exists(path))
        {
            var mode = (File.GetUnixFileMode(path) & RwxMask) | UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            File.SetUnixFileMode(path, mode);
        }
    }

    /// <summary>Finds the hash for <paramref name="fileName"/> in a <c>sha256sum</c>-style file ("hash  name" lines).</summary>
    internal static string? ParseChecksum(string sums, string fileName)
    {
        foreach (var line in sums.Split('\n'))
        {
            var parts = line.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[1].Trim().TrimStart('*') == fileName && parts[0].Length == 64)
                return parts[0].ToLowerInvariant();
        }
        return null;
    }

    /// <summary>Lets tests hand in a release without calling GitHub.</summary>
    internal void UseRelease(ReleaseFile? installer, ReleaseFile? checksums) => (_installer, _checksums) = (installer, checksums);

    private static async Task<string> Sha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
    }

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogInformation("Could not delete {Path}: {Message}", path, ex.Message);
        }
    }

    /// <summary>Gets the default root directory where secure workspaces are allocated.</summary>
    internal static string GetDefaultWorkspaceBaseDirectory()
    {
        // XDG_DATA_HOME, or ~/.local/share when it isn't an absolute path, as the XDG spec asks (#2125). Not verified:
        // a folder that doesn't exist yet would come back as "".
        if (OperatingSystem.IsLinux())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.DoNotVerify), AppIdentity.LowercaseDataFolderName);
        if (OperatingSystem.IsMacOS())
            return Path.Combine(UserDataStore.DefaultDirectory, "updates");
        return Path.GetTempPath();
    }

    /// <summary>
    /// Creates a private, dedicated temporary workspace for this update instance.
    /// Mode 0700 on Unix, inaccessible to other local users, non-predictable, and never reusing pre-existing paths.
    /// </summary>
    internal static string CreateSecureWorkspace(string? baseDir = null)
    {
        baseDir = string.IsNullOrWhiteSpace(baseDir) ? GetDefaultWorkspaceBaseDirectory() : baseDir;

        Directory.CreateDirectory(baseDir);

        for (var attempt = 0; attempt < 100; attempt++)
        {
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            var candidate = Path.Combine(baseDir, $".update-{Environment.ProcessId}-{token}");
            if (Path.Exists(candidate))
                continue;

            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                Directory.CreateDirectory(candidate, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.SetUnixFileMode(candidate, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            else
            {
                Directory.CreateDirectory(candidate);
            }

            var dirInfo = new DirectoryInfo(candidate);
            if (dirInfo.LinkTarget is not null || dirInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new InvalidOperationException($"Secure workspace candidate '{candidate}' is a symbolic link.");
            }

            return candidate;
        }

        throw new IOException("Failed to create a unique secure workspace directory after multiple attempts.");
    }

    /// <summary>Safely deletes a secure workspace directory created by this update, refusing to follow symlinks.</summary>
    internal static void DeleteSecureWorkspace(string? workspacePath)
    {
        if (string.IsNullOrWhiteSpace(workspacePath) || !Path.Exists(workspacePath))
            return;

        var dirInfo = new DirectoryInfo(workspacePath);
        if (dirInfo.LinkTarget is not null || dirInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
            return;

        try
        {
            Directory.Delete(workspacePath, recursive: true);
        }
        catch
        {
            // Best effort cleanup
        }
    }

    /// <summary>
    /// Checks whether a process with the given <paramref name="pid"/> is currently running.
    /// Used to protect active update workspaces from being swept.
    /// </summary>
    internal static bool IsProcessAlive(int pid)
    {
        if (pid <= 0)
            return false;

        try
        {
            if (OperatingSystem.IsLinux())
                return Directory.Exists($"/proc/{pid}");

            using var proc = Process.GetProcessById(pid);
            return !proc.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (Exception)
        {
            // If in doubt (e.g. access denied), assume alive to safeguard against deleting active workspaces
            return true;
        }
    }

    /// <summary>
    /// Checks whether <paramref name="name"/> matches the Filee-owned workspace pattern
    /// <c>.update-&lt;pid&gt;-&lt;32-hex-characters&gt;</c> and extracts the valid positive process ID.
    /// </summary>
    internal static bool TryParseWorkspaceName(string name, out int pid)
    {
        pid = 0;
        var parts = name.Split('-');
        if (parts.Length != 3 || parts[0] != ".update")
            return false;

        // The final component must contain exactly 32 hexadecimal characters (0-9, a-f, or A-F)
        if (parts[2].Length != 32 || !parts[2].All(char.IsAsciiHexDigit))
            return false;

        // <pid> must be a valid positive process ID in decimal (digits only, no signs)
        if (parts[1].Length == 0 || !parts[1].All(char.IsAsciiDigit) || !int.TryParse(parts[1], out var parsedPid) || parsedPid <= 0)
            return false;

        pid = parsedPid;
        return true;
    }

    /// <summary>
    /// Deletes stale update workspaces left behind by crashes, forced kills, or aborted updates.
    /// Protects active workspaces by checking both an age threshold (default 1 day) and process liveness
    /// (never deleting a workspace belonging to a running PID). Restricts cleanup strictly to Filee-owned
    /// workspace directories matching <c>.update-&lt;pid&gt;-&lt;32-hex-characters&gt;</c>.
    /// </summary>
    public static void DeleteStaleWorkspaces(string? root = null, TimeSpan? age = null, ILogger? log = null)
    {
        // Linux and macOS workspaces live under Filee's own data folder. Elsewhere the default root is the shared
        // temp folder, where other programs' folders live.
        if (root is null && !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            return;
        var threshold = age ?? TimeSpan.FromDays(1);
        try
        {
            var baseDir = root ?? GetDefaultWorkspaceBaseDirectory();
            var dirInfo = new DirectoryInfo(baseDir);
            if (!dirInfo.Exists || dirInfo.LinkTarget is not null || dirInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return;

            foreach (var folder in dirInfo.EnumerateDirectories(".update-*"))
            {
                if (folder.LinkTarget is not null || folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    continue;

                // Restrict cleanup strictly to Filee-owned workspace names: .update-<pid>-<32-hex-chars>
                // Foreign directories (e.g. .update-something or .update-cache) are rejected immediately.
                if (!TryParseWorkspaceName(folder.Name, out var pid))
                    continue;

                try
                {
                    if (IsProcessAlive(pid))
                        continue;

                    if (DateTime.UtcNow - folder.LastWriteTimeUtc > threshold)
                    {
                        DeleteSecureWorkspace(folder.FullName);
                        log?.LogInformation("Deleted stale update workspace {Workspace}", folder.FullName);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    log?.LogWarning(ex, "Could not delete stale update workspace {Workspace}", folder.FullName);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.LogWarning(ex, "Failed to enumerate update workspaces in {Root}", root);
        }
    }

    /// <summary>
    /// Checks whether <paramref name="name"/> matches <c>.backup-&lt;pid&gt;</c> and extracts the positive PID.
    /// </summary>
    internal static bool TryParseBackupDirectoryName(string name, out int pid)
    {
        pid = 0;
        const string prefix = ".backup-";
        if (!name.StartsWith(prefix, StringComparison.Ordinal))
            return false;

        var pidPart = name[prefix.Length..];
        if (pidPart.Length == 0 || !pidPart.All(char.IsAsciiDigit) || !int.TryParse(pidPart, out var parsedPid) || parsedPid <= 0)
            return false;

        pid = parsedPid;
        return true;
    }

    /// <summary>
    /// Removes leftover portable update backups (<c>.backup-&lt;pid&gt;</c> in the install folder) and
    /// staged workspaces (<c>.update-&lt;pid&gt;-&lt;token&gt;</c> in the workspace root) once the new version starts.
    /// Active PIDs, symlinks, and foreign directories are never touched.
    /// </summary>
    public static void CleanupPortableUpdateArtifacts(string? installDir = null, string? workspaceRoot = null, ILogger? log = null)
    {
        if (installDir is null && workspaceRoot is null && !OperatingSystem.IsWindows())
            return;

        var targetInstallDir = installDir ?? AppContext.BaseDirectory;
        var targetWorkspaceRoot = workspaceRoot ?? Path.GetTempPath();

        DeleteOwnedDirectories(
            targetInstallDir,
            ".backup-*",
            name => TryParseBackupDirectoryName(name, out var pid) ? pid : 0,
            "portable update backup",
            log);

        DeleteOwnedDirectories(
            targetWorkspaceRoot,
            ".update-*",
            name => TryParseWorkspaceName(name, out var pid) ? pid : 0,
            "portable update workspace",
            log);
    }

    private static void DeleteOwnedDirectories(
        string root,
        string searchPattern,
        Func<string, int> parsePid,
        string label,
        ILogger? log)
    {
        try
        {
            var dirInfo = new DirectoryInfo(root);
            if (!dirInfo.Exists || dirInfo.LinkTarget is not null || dirInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return;

            foreach (var folder in dirInfo.EnumerateDirectories(searchPattern))
            {
                if (folder.LinkTarget is not null || folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    continue;

                var pid = parsePid(folder.Name);
                if (pid <= 0 || IsProcessAlive(pid))
                    continue;

                // The update helper may still be finishing its exit right as the new Filee process starts.
                for (var attempt = 0; attempt < 5; attempt++)
                {
                    DeleteSecureWorkspace(folder.FullName);
                    if (!Directory.Exists(folder.FullName))
                    {
                        log?.LogInformation("Deleted {Label} {Path}", label, folder.FullName);
                        break;
                    }
                    Thread.Sleep(200);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.LogWarning(ex, "Failed to enumerate {Label} directories in {Root}", label, root);
        }
    }

    /// <summary>Locates the installation directory on Linux.</summary>
    internal static string GetLinuxInstallDirectory()
    {
        if (IsLinuxInstalled(AppContext.BaseDirectory))
            return AppContext.BaseDirectory;
        // Where install.sh puts it: XDG_DATA_HOME, or ~/.local/share when it isn't an absolute path (#2125).
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify), AppIdentity.LowercaseDataFolderName, "application");
    }

    /// <summary>Locates the Filee application bundle being updated on macOS.</summary>
    internal static string GetMacInstallDirectory()
    {
        if (!IsMacInstalled(AppContext.BaseDirectory))
            throw new InvalidOperationException("Filee is not installed in a supported macOS Applications folder.");
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", ".."));
    }

    /// <summary>True when release tag <paramref name="tag"/> ("v1.2.0") is a higher version than <paramref name="current"/>.</summary>
    internal static bool IsNewer(string? tag, string current) =>
        TryParse(tag, out var latest) && TryParse(current, out var installed) && latest > installed;

    /// <summary>
    /// True when release tag <paramref name="tag"/> has a pre-release part ("v3.0.0-beta.1", "3.0.0-rc.1"): a test
    /// version, never offered as an update. Build metadata alone ("2.6.0+abc") doesn't count.
    /// </summary>
    internal static bool IsPreRelease(string? tag) =>
        !string.IsNullOrWhiteSpace(tag) && tag.Split('+')[0].Contains('-', StringComparison.Ordinal);

    /// <summary>"v1.2" / "1.2.0-beta+abc" → 1.2.0 (missing parts are 0, suffixes ignored).</summary>
    internal static bool TryParse(string? text, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var core = text.Trim().TrimStart('v', 'V').Split('-', '+')[0];
        if (!Version.TryParse(core.Contains('.') ? core : core + ".0", out var parsed))
            return false;
        version = new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build));
        return true;
    }

    private static string Normalize(string tag) => TryParse(tag, out var version) ? version.ToString(3) : tag;
}
