// The folders Setup reads and writes besides the install folder. A /SANDBOX run and the tests put all of them into a
// scratch folder.

using Filee.Core.Settings;

namespace Filee.Setup.Platform;

/// <param name="ProgramFiles">Default parent of a per-machine install (Inno Setup's {autopf}).</param>
/// <param name="UserPrograms">Default parent of a per-user install (%LocalAppData%\Programs).</param>
/// <param name="CommonStartMenu">All users' Start menu programs folder.</param>
/// <param name="UserStartMenu">This user's Start menu programs folder.</param>
/// <param name="CommonDesktop">All users' desktop.</param>
/// <param name="UserDesktop">This user's desktop.</param>
/// <param name="AppData">%APPDATA%: Juanvert's settings are in AppData\Juanvert.</param>
/// <param name="LocalAppData">%LocalAppData%: Juanvert's downloaded engines (LocalAppData\Juanvert\engines).</param>
/// <param name="Temp">Setup's temporary files.</param>
/// <param name="SystemFolder">System32 (the Microsoft C++ runtime, if installed).</param>
/// <param name="SystemTemp">
/// %SystemRoot%\Temp: where an elevated uninstaller puts its copy. Standard users may create folders in it but can't
/// rename or delete what an administrator made there, unlike in their own %TEMP%.
/// </param>
public sealed record SetupPaths(
    string ProgramFiles,
    string UserPrograms,
    string CommonStartMenu,
    string UserStartMenu,
    string CommonDesktop,
    string UserDesktop,
    string AppData,
    string LocalAppData,
    string Temp,
    string SystemFolder,
    string SystemTemp)
{
    /// <summary>Juanvert's settings folder (UserDataStore.DefaultDirectory without JUANVERT_DATA_DIR).</summary>
    public string SettingsFolder => Path.Combine(AppData, AppIdentity.DataFolderName);

    /// <summary>Juanvert's downloaded engines (EngineEnvironment.DownloadRoot).</summary>
    public string EnginesFolder => Path.Combine(LocalAppData, AppIdentity.DataFolderName, "engines");

    public string StartMenu(InstallScope scope) => scope == InstallScope.Machine ? CommonStartMenu : UserStartMenu;

    public string Desktop(InstallScope scope) => scope == InstallScope.Machine ? CommonDesktop : UserDesktop;

    public string DefaultInstallFolder(InstallScope scope) =>
        Path.Combine(scope == InstallScope.Machine ? ProgramFiles : UserPrograms, "Filee");

    /// <summary>This PC's folders.</summary>
    public static SetupPaths Real()
    {
        static string Folder(Environment.SpecialFolder folder) =>
            Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
        var localAppData = Folder(Environment.SpecialFolder.LocalApplicationData);
        // A 64-bit process: ProgramFiles is "C:\Program Files", not the x86 one.
        return new SetupPaths(
            Folder(Environment.SpecialFolder.ProgramFiles),
            Path.Combine(localAppData, "Programs"),
            Folder(Environment.SpecialFolder.CommonPrograms),
            Folder(Environment.SpecialFolder.Programs),
            Folder(Environment.SpecialFolder.CommonDesktopDirectory),
            Folder(Environment.SpecialFolder.DesktopDirectory),
            Folder(Environment.SpecialFolder.ApplicationData),
            localAppData,
            Path.GetTempPath(),
            Environment.SystemDirectory,
            Path.Combine(Folder(Environment.SpecialFolder.Windows), "Temp"));
    }

    /// <summary>Every folder inside <paramref name="root"/> (System32 stays the real one: it is only read).</summary>
    public static SetupPaths Sandbox(string root)
    {
        root = Path.GetFullPath(root);
        string Sub(string name) => Path.Combine(root, name);
        return new SetupPaths(
            Sub("Program Files"),
            Sub(Path.Combine("LocalAppData", "Programs")),
            Sub(Path.Combine("ProgramData", "Start Menu", "Programs")),
            Sub(Path.Combine("AppData", "Start Menu", "Programs")),
            Sub(Path.Combine("Public", "Desktop")),
            Sub("Desktop"),
            Sub("AppData"),
            Sub("LocalAppData"),
            Sub("Temp"),
            Environment.SystemDirectory,
            Sub(Path.Combine("Windows", "Temp")));
    }
}
