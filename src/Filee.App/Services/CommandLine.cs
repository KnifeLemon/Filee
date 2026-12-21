// Command line options:
//   Verto.exe                           open the main window
//   Verto.exe  --background             start in the tray only (used by "start with Windows")
//   Verto.exe  --whats-new[=1.12.0]     with --background: show this version's "What's new" slides anyway, if they
//                                      are due (the installer after an update the user started); the value is the
//                                      version updated from, which decides what is new
//   Verto.exe  --settings               open the main window
//   Verto.exe  --convert a b ...        open the donut for these files (Explorer context menu / Send To)
//   Verto.exe  --convert-list <file>    same, with one path per line in a UTF-8 file (Windows 11 Explorer menu, for
//                                      selections too long for a command line); the app deletes the file afterwards
//   Verto.exe  --update-swap <pid> <targetDir> <logFile> <markerFile> <stagingDir>
//                                      run as detached helper to swap portable files after <pid> exits
// Used by the installer (src/Filee.Setup, Installer.LaunchArguments):
//   Verto.exe  --install-engines=a,b    download these engine packages (EngineDownloads ids) in the engine window;
//                                      an empty list means the user chose none, so the first-run choice is skipped
//   Verto.exe  --start-with-windows=on|off, --context-menu=on|off
//                                      set the matching options on the General page
//   Verto.exe  --language=ko            the language picked in Setup (one of LocalizationService.Languages)
//   Verto.exe --quit                   ask a running Verto to exit, and wait until it has (no window otherwise)
//   Verto.exe --uninstall-cleanup      quit Verto, then remove what it registered for this user (UninstallCleanup)

using System.Text;

namespace Filee.App.Services;

/// <summary>Arguments for in-place portable update file swapping helper.</summary>
public sealed record UpdateSwapOptions(int TargetPid, string TargetDir, string LogFile, string MarkerFile, string StagingDir);

/// <summary>Parsed command line.</summary>
/// <param name="ListFile">The <c>--convert-list</c> file, if any (see <see cref="DeleteListFile"/>).</param>
/// <param name="InstallEngines">Engine packages chosen in the installer; null when the option is absent.</param>
/// <param name="StartWithWindows">Value of <c>--start-with-windows</c>; null when absent.</param>
/// <param name="ContextMenu">Value of <c>--context-menu</c>; null when absent.</param>
/// <param name="Language">Value of <c>--language</c>; null when absent.</param>
/// <param name="WhatsNew"><c>--whats-new</c>: due slides show even when starting in the background.</param>
/// <param name="UpdatedFrom">The value of <c>--whats-new</c>: the version the installer updated from; null when absent.</param>
/// <param name="Clean"><c>--clean</c>: the files open in "Clean" ("Clean with Verto" in the file manager), not the donut.</param>
public sealed record CommandLine(
    bool Background,
    bool ShowSettings,
    IReadOnlyList<string> ConvertFiles,
    string? ListFile = null,
    bool Quit = false,
    bool UninstallCleanup = false,
    IReadOnlyList<string>? InstallEngines = null,
    bool? StartWithWindows = null,
    bool? ContextMenu = null,
    string? Language = null,
    bool WhatsNew = false,
    string? UpdatedFrom = null,
    bool Clean = false)
{
    /// <summary>File name prefix of list files written by VertoExplorerMenu.dll (LIST_PREFIX there) into %TEMP%.</summary>
    public const string ListFilePrefix = "Verto-convert-";

    // Prefixes from before the Verto rename: the Juanvert menu package, and the
    // upstream Filee name this constant still carried. List files with these
    // prefixes are never read; they are swept from %TEMP% (see DeleteListFile)
    // so leftovers from the old identity do not pile up.
    private static readonly string[] LegacyListFilePrefixes = ["Juanvert-convert-", "Filee-convert-"];

    public static CommandLine Parse(IReadOnlyList<string> args)
    {
        var background = false;
        var settings = false;
        var files = new List<string>();
        string? listFile = null;
        var collecting = false;
        var expectList = false;
        var quit = false;
        var cleanup = false;
        List<string>? engines = null;
        bool? startWithWindows = null;
        bool? contextMenu = null;
        string? language = null;
        var whatsNew = false;
        var clean = false;
        string? updatedFrom = null;

        foreach (var arg in args)
        {
            if (expectList)
            {
                expectList = false;
                listFile = arg;
                files.AddRange(ReadListFile(arg).Where(Exists).Select(Path.GetFullPath));
                continue;
            }
            var (name, value) = SplitOption(arg);
            switch (name)
            {
                case "--install-engines" when value is not null:
                    engines = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(id => id.ToLowerInvariant()).Distinct().ToList();
                    break;
                case "--start-with-windows" or "--start-with-system" when OnOff(value) is { } on:
                    startWithWindows = on;
                    break;
                case "--context-menu" when OnOff(value) is { } on:
                    contextMenu = on;
                    break;
                case "--language" when !string.IsNullOrWhiteSpace(value):
                    language = value.Trim();
                    break;
                case "--quit":
                    quit = true;
                    break;
                case "--uninstall-cleanup":
                    cleanup = true;
                    break;
                case "--background":
                    background = true;
                    break;
                case "--whats-new":
                    whatsNew = true;
                    updatedFrom = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
                    break;
                case "--settings":
                    settings = true;
                    break;
                case "--convert":
                    collecting = true;
                    break;
                case "--clean":
                    collecting = true;
                    clean = true;
                    break;
                case "--convert-list":
                    expectList = true;
                    break;
                default:
                    // Ignore anything unknown that isn't a file (e.g. options of a newer version).
                    if (collecting && !arg.StartsWith("--", StringComparison.Ordinal) && Exists(arg))
                        files.Add(Path.GetFullPath(arg));
                    break;
            }
        }
        return new CommandLine(background, settings, files, listFile, quit, cleanup, engines, startWithWindows, contextMenu, language, whatsNew, updatedFrom, clean);
    }

    /// <summary>"--Name=Value" → ("--name", "Value"); "--name" → ("--name", null).</summary>
    private static (string Name, string? Value) SplitOption(string arg)
    {
        var equals = arg.StartsWith("--", StringComparison.Ordinal) ? arg.IndexOf('=') : -1;
        return equals < 0 ? (arg.ToLowerInvariant(), null) : (arg[..equals].ToLowerInvariant(), arg[(equals + 1)..]);
    }

    private static bool? OnOff(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "on" or "1" or "true" or "yes" => true,
        "off" or "0" or "false" or "no" => false,
        _ => null,
    };

    /// <summary>
    /// Deletes the list file once its paths were taken over. Only files the Explorer menu wrote (prefix, temp
    /// folder) are deleted, so a crafted command line cannot make Verto delete anything else. Deleting also
    /// sweeps pre-rename list files from %TEMP% (see <see cref="DeleteLegacyListFiles"/>).
    /// </summary>
    public void DeleteListFile()
    {
        if (ListFile is null || !IsOwnListFile(ListFile))
            return;
        try
        {
            File.Delete(ListFile);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        DeleteLegacyListFiles();
    }

    /// <summary>
    /// Best-effort sweep of pre-rename list files (<c>%TEMP%\Juanvert-convert-*.txt</c> and
    /// <c>%TEMP%\Filee-convert-*.txt</c>). Only files directly in the temp folder matching those exact
    /// prefixes and the .txt suffix are touched, and only once they are at least a day old, so a list
    /// file an old instance is still about to read is never pulled from under it.
    /// </summary>
    private static void DeleteLegacyListFiles()
    {
        try
        {
            var temp = Path.GetTempPath();
            var cutoff = DateTime.UtcNow.AddDays(-1);
            foreach (var prefix in LegacyListFilePrefixes)
            {
                foreach (var path in Directory.EnumerateFiles(temp, prefix + "*.txt"))
                {
                    try
                    {
                        if (File.GetLastWriteTimeUtc(path) < cutoff)
                            File.Delete(path);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>True for <c>%TEMP%\Verto-convert-*.txt</c>.</summary>
    internal static bool IsOwnListFile(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            return Path.GetFileName(full).StartsWith(ListFilePrefix, StringComparison.OrdinalIgnoreCase)
                   && full.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                   && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(full) ?? ""),
                       Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())), Filee.Core.Platform.FileSystemPaths.Comparison);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>One path per line (UTF-8, with or without BOM); blank lines are skipped. Unreadable → empty.</summary>
    internal static IEnumerable<string> ReadListFile(string path)
    {
        try
        {
            return File.ReadAllLines(path, Encoding.UTF8).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return [];
        }
    }

    private static bool Exists(string path)
    {
        try
        {
            return File.Exists(path) || Directory.Exists(path);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Checks whether this launch was invoked as the portable update helper to swap application files.</summary>
    public static bool TryParseUpdateSwap(IReadOnlyList<string> args, out UpdateSwapOptions? options)
    {
        options = null;
        if (args.Count < 6 || args[0] != "--update-swap")
            return false;

        if (!int.TryParse(args[1], out var pid) || pid <= 0)
            return false;

        options = new UpdateSwapOptions(pid, args[2], args[3], args[4], args[5]);
        return true;
    }
}
