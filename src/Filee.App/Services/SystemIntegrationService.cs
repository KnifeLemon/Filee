using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Settings;
using Filee.Platform.Linux;
using Microsoft.Extensions.Logging;

namespace Filee.App.Services;

public sealed class SystemIntegrationService(IPlatformServices platform, ILocalizer loc, ILogger<SystemIntegrationService> log)
{
    private (bool Enabled, string Executable)? _startup;
    private (bool Enabled, string Executable, string Label)? _menu;
    private (bool Enabled, string Executable, string Label)? _cleanMenu;
    private bool _shortcutApplied;
    private string? _shortcut;
    private bool _skipLogged;

    public string? Error { get; private set; }
    internal bool RegistrationEnabled { get; init; } = UpdateService.IsReleaseBuild;
    internal string? ExecutablePath { get; init; } = Environment.ProcessPath;

    /// <summary>
    /// A copy started with FILEE_DATA_DIR (<see cref="UserDataStore.DirectoryVariable"/>): its startup entry, context
    /// menu and Explorer menu would replace those of the Filee the user installed, so it registers nothing.
    /// </summary>
    internal bool SeparateDataDirectory { get; init; } = UserDataStore.OverrideDirectory is not null;

    /// <summary>
    /// Brings <see cref="AppSettings.StartWithSystem"/> into line with the system when the platform can report it.
    /// Returns true when the setting changed so the caller can save it.
    /// </summary>
    public bool SyncFromSystem(AppSettings settings) =>
        ReadSystemStart() is { } actual && AdoptSystemStart(settings, actual);

    /// <summary>
    /// Whether the system starts Filee at sign-in, or null when this copy registers nothing or the platform can't
    /// tell. May wait on a system service (Background Task Management on macOS), so callers on the UI thread run it in
    /// the background.
    /// </summary>
    public bool? ReadSystemStart() =>
        SeparateDataDirectory || !RegistrationEnabled || ExecutablePath is null ? null : platform.StartsWithSystem();

    /// <summary>
    /// Takes on <paramref name="actual"/> from <see cref="ReadSystemStart"/>. Returns true when the setting changed so
    /// the caller can save it.
    /// </summary>
    public bool AdoptSystemStart(AppSettings settings, bool actual)
    {
        if (SeparateDataDirectory || !RegistrationEnabled || ExecutablePath is not { } executable)
            return false;
        if (actual == settings.StartWithSystem)
            return false;
        settings.StartWithSystem = actual;
        // Leave the OS entry alone on the next Apply: when macOS has Filee turned off under Allow in the Background,
        // deleting the plist would stop turning it back on in System Settings from working.
        _startup = (actual, executable);
        log.LogInformation("Start with the system synced from OS: {Enabled}", actual);
        return true;
    }

    public void Apply(AppSettings settings)
    {
        Error = null;
        if (SeparateDataDirectory)
        {
            if (!_skipLogged)
                log.LogInformation("{Variable} is set: startup entry, context menu and Explorer menu are left alone", UserDataStore.DirectoryVariable);
            _skipLogged = true;
            return;
        }
        if (!RegistrationEnabled || ExecutablePath is not { } executable)
            return;
        var errors = new List<string>();
        var startup = (settings.StartWithSystem, executable);
        if (_startup != startup && ApplyOne(() => platform.SetStartWithSystem(startup.StartWithSystem, executable)))
            _startup = startup;
        var menu = (settings.ContextMenuEnabled, executable, Label: loc["general.context_menu_label"]);
        if (_menu != menu && ApplyOne(() => platform.SetContextMenu(menu.ContextMenuEnabled, executable, menu.Label)))
        {
            _menu = menu;
            _shortcutApplied = false;
        }
        var cleanMenu = (settings.ContextMenuEnabled, executable, Label: loc["general.clean_menu_label"]);
        if (_cleanMenu != cleanMenu && ApplyOne(() => platform.SetCleanContextMenu(cleanMenu.ContextMenuEnabled, executable, cleanMenu.Label)))
            _cleanMenu = cleanMenu;
        if (OperatingSystem.IsLinux() && platform is LinuxPlatformServices linux)
        {
            ApplyOne(() =>
            {
                var shortcut = settings.ContextMenuEnabled && !settings.Paused
                    ? settings.Triggers.FirstOrDefault(g => g.Enabled && g.Kind == TriggerKind.KeyChord) : null;
                var accelerator = shortcut is null ? null : LinuxPlatformServices.ToThunarAccelerator(shortcut);
                if (!_shortcutApplied || _shortcut != accelerator)
                {
                    linux.SetThunarShortcut(accelerator);
                    _shortcut = accelerator;
                    _shortcutApplied = true;
                }
            });
        }
        if (errors.Count > 0)
            Error = loc.Format("general.integration_failed", string.Join(Environment.NewLine, errors));

        bool ApplyOne(Action action)
        {
            try { action(); return true; }
            catch (StartupEntryNotKeptException ex)
            {
                // Entry was removed right after writing (#450) or blocked by the OS (#1940): one line, and the switch says it in the user's language.
                log.LogWarning("Start with the system did not stay on: {Detail}", ex.Message);
                errors.Add(loc[ex.MessageKey]);
                return false;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                log.LogWarning(ex, "Could not update system integration");
                errors.Add(ex.Message);
                return false;
            }
        }
    }
}
