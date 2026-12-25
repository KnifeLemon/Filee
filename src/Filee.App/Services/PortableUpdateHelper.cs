// Transactional file replacement helper for portable in-app updates.
// Runs as a lightweight subprocess (--update-swap) without UI, Avalonia,
// or PowerShell script execution dependencies.

using System.Diagnostics;

namespace Filee.App.Services;

internal static class PortableUpdateHelper
{
    /// <summary>Programs in "engines" that older packages bundled and new ones don't; they go with the update.</summary>
    private static readonly string[] RetiredEngines = ["rhwp", "7zip"];

    internal static Func<ProcessStartInfo, Process?> StartProcess { get; set; } = psi => Process.Start(psi);

    public static int Run(
        UpdateSwapOptions options,
        Func<ProcessStartInfo, bool>? processStarter = null,
        string? processPath = null)
    {
        var targetPid = options.TargetPid;
        var targetDir = options.TargetDir;
        var stagingDir = options.StagingDir;
        var logFile = options.LogFile;
        var markerFile = options.MarkerFile;

        if (!Directory.Exists(targetDir) || !Directory.Exists(stagingDir))
        {
            AppendLog(logFile, "Update aborted: target or staging directory does not exist");
            return 1;
        }

        var effectiveProcessPath = processPath ?? Environment.ProcessPath;
        if (!IsPathInsideDirectory(effectiveProcessPath, stagingDir))
        {
            AppendLog(logFile, $"Update aborted: helper must run from staging directory '{stagingDir}'");
            return 1;
        }

        var linux = OperatingSystem.IsLinux() && Path.GetFileName(effectiveProcessPath) == "Filee";
        var targetExe = Path.Combine(targetDir, linux ? "Filee" : "Filee.exe");
        var portableMarker = Path.Combine(targetDir, "filee.portable");
        if (!File.Exists(targetExe) || !File.Exists(portableMarker))
        {
            AppendLog(logFile, $"Update aborted: target directory '{targetDir}' is missing {Path.GetFileName(targetExe)} or filee.portable");
            return 1;
        }

        if (linux)
        {
            try
            {
                targetDir = UnixPortableUpdatePaths.ResolveRoot(targetExe);
                targetExe = Path.Combine(targetDir, "Filee");
                stagingDir = UnixPortableUpdatePaths.ResolveDirectory(stagingDir);
                foreach (var entry in new DirectoryInfo(stagingDir).EnumerateFileSystemInfos())
                    if (!IsProtected(entry.Name))
                        UnixPortableUpdatePaths.RejectLink(new FileInfo(Path.Combine(targetDir, entry.Name)));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                AppendLog(logFile, $"Update aborted: {ex.Message}");
                return 1;
            }
        }

        // 1. Wait for Filee (targetPid) to exit within 60 seconds
        var sw = Stopwatch.StartNew();
        while (UpdateService.IsProcessAlive(targetPid) && sw.Elapsed < TimeSpan.FromSeconds(60))
        {
            Thread.Sleep(100);
        }

        if (UpdateService.IsProcessAlive(targetPid))
        {
            AppendLog(logFile, $"Update aborted: Filee (PID {targetPid}) did not exit within timeout");
            return 1;
        }

        var backupDir = Path.Combine(targetDir, $".backup-{targetPid}");
        var movedFiles = new List<(string OriginalPath, string BackupPath)>();
        var movedDirs = new List<(string OriginalPath, string BackupPath)>();
        var copiedFiles = new List<string>();
        var copiedDirs = new List<string>();
        var ownsBackup = false;

        try
        {
            // 2. Move aside only top-level files and folders that the new payload also has,
            //    leaving user files (e.g. when unpacked in Downloads/Desktop) and 'data' untouched.
            if (Path.Exists(backupDir) || new DirectoryInfo(backupDir).LinkTarget is not null)
                throw new IOException($"The update backup already exists: '{backupDir}'.");
            Directory.CreateDirectory(backupDir);
            ownsBackup = true;

            var stagingInfo = new DirectoryInfo(stagingDir);
            foreach (var payloadFile in stagingInfo.EnumerateFiles())
            {
                if (linux && IsProtected(payloadFile.Name))
                    continue;
                var targetFile = Path.Combine(targetDir, payloadFile.Name);
                if (File.Exists(targetFile) || linux && new FileInfo(targetFile).LinkTarget is not null)
                {
                    var backupPath = Path.Combine(backupDir, payloadFile.Name);
                    File.Move(targetFile, backupPath, overwrite: true);
                    movedFiles.Add((targetFile, backupPath));
                }
            }
            foreach (var payloadDir in stagingInfo.EnumerateDirectories())
            {
                if (linux && IsProtected(payloadDir.Name))
                    continue;
                if (payloadDir.Name.Equals("data", StringComparison.OrdinalIgnoreCase)
                    || payloadDir.Name.Equals(Path.GetFileName(backupDir), StringComparison.OrdinalIgnoreCase)
                    || payloadDir.Name.StartsWith(".update-", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var targetSubDir = Path.Combine(targetDir, payloadDir.Name);
                if (Directory.Exists(targetSubDir))
                {
                    var backupPath = Path.Combine(backupDir, payloadDir.Name);
                    Directory.Move(targetSubDir, backupPath);
                    movedDirs.Add((targetSubDir, backupPath));
                }
            }

            //    A new package without an "engines" folder leaves the old one, so what was bundled in it goes one by one.
            MoveRetiredEngines(targetDir, backupDir, movedDirs, logFile);

            // 3. Copy new files from stagingDir to targetDir
            CopyDirectory(stagingDir, targetDir, copiedFiles, copiedDirs, linux, linux);

            // 4. Restart updated Filee; keep backupDir until the new version starts and cleans it up.
            var launchPsi = new ProcessStartInfo(targetExe)
            {
                UseShellExecute = true,
                ArgumentList = { "--background", "--whats-new" }
            };
            if (processStarter is not null)
            {
                if (!processStarter(launchPsi))
                    throw new IOException("Could not start the updated Filee.");
            }
            else
            {
                if (StartProcess(launchPsi) is null)
                    throw new IOException("Could not start the updated Filee.");
            }
            return 0;
        }
        catch (Exception ex)
        {
            AppendLog(logFile, $"Update failed: {ex.Message}");

            // Rollback: remove only files/folders we copied in, then restore only what we moved to backupDir
            try
            {
                foreach (var copiedFile in copiedFiles)
                {
                    try
                    {
                        if (File.Exists(copiedFile) || linux && new FileInfo(copiedFile).LinkTarget is not null)
                            File.Delete(copiedFile);
                    }
                    catch { }
                }

                for (var i = copiedDirs.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        if (Directory.Exists(copiedDirs[i]))
                            Directory.Delete(copiedDirs[i], recursive: false);
                    }
                    catch { }
                }

                var allRestored = true;
                foreach (var (originalPath, backupPath) in movedFiles)
                {
                    try
                    {
                        if (File.Exists(backupPath) || linux && new FileInfo(backupPath).LinkTarget is not null)
                            File.Move(backupPath, originalPath, overwrite: true);
                    }
                    catch (Exception restoreEx)
                    {
                        allRestored = false;
                        AppendLog(logFile, $"Rollback failed to restore file '{originalPath}': {restoreEx.Message}");
                    }
                }

                foreach (var (originalPath, backupPath) in movedDirs)
                {
                    try
                    {
                        if (Directory.Exists(backupPath))
                            Directory.Move(backupPath, originalPath);
                    }
                    catch (Exception restoreEx)
                    {
                        allRestored = false;
                        AppendLog(logFile, $"Rollback failed to restore directory '{originalPath}': {restoreEx.Message}");
                    }
                }

                if (allRestored && ownsBackup && Directory.Exists(backupDir))
                {
                    try { Directory.Delete(backupDir, recursive: true); } catch { }
                }

                var markerTmp = markerFile + ".tmp";
                File.WriteAllText(markerTmp, logFile);
                File.Move(markerTmp, markerFile, overwrite: true);

                if (File.Exists(targetExe))
                {
                    var rollbackPsi = new ProcessStartInfo(targetExe)
                    {
                        UseShellExecute = true,
                        ArgumentList = { "--background" }
                    };
                    if (processStarter is not null)
                    {
                        processStarter(rollbackPsi);
                    }
                    else
                    {
                        StartProcess(rollbackPsi);
                    }
                }
            }
            catch (Exception rollbackEx)
            {
                AppendLog(logFile, $"Rollback failed: {rollbackEx.Message}");
            }

            return 1;
        }
    }

    /// <summary>
    /// Moves the engines older packages bundled into the backup; the "engines" folder goes too when nothing else is in it.
    /// Best effort: a folder that stays does no harm, so it doesn't fail the update.
    /// </summary>
    private static void MoveRetiredEngines(string targetDir, string backupDir, List<(string OriginalPath, string BackupPath)> movedDirs, string logFile)
    {
        var engines = new DirectoryInfo(Path.Combine(targetDir, "engines"));
        if (!engines.Exists || engines.LinkTarget is not null)
            return;
        try
        {
            if (engines.EnumerateFileSystemInfos().All(e => RetiredEngines.Contains(e.Name, StringComparer.OrdinalIgnoreCase)))
            {
                var backupPath = Path.Combine(backupDir, engines.Name);
                Directory.Move(engines.FullName, backupPath);
                movedDirs.Add((engines.FullName, backupPath));
                return;
            }
            foreach (var name in RetiredEngines)
            {
                var folder = Path.Combine(engines.FullName, name);
                if (!Directory.Exists(folder))
                    continue;
                var backupPath = Path.Combine(backupDir, "engines-" + name);
                Directory.Move(folder, backupPath);
                movedDirs.Add((folder, backupPath));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppendLog(logFile, $"Could not remove an engine Filee no longer uses: {ex.Message}");
        }
    }

    private static bool IsProtected(string name) =>
        name is "data" or "filee.portable" or ".filee-package"
        || name.StartsWith(".backup-", StringComparison.Ordinal)
        || name.StartsWith(".update-", StringComparison.Ordinal);

    internal static void CopyDirectory(
        string sourceDir,
        string targetDir,
        ICollection<string>? copiedFiles = null,
        ICollection<string>? copiedDirs = null,
        bool preserveLinks = false,
        bool portableRoot = false)
    {
        if (!Directory.Exists(targetDir))
        {
            Directory.CreateDirectory(targetDir);
            copiedDirs?.Add(targetDir);
        }

        var sourceInfo = new DirectoryInfo(sourceDir);

        foreach (var file in sourceInfo.EnumerateFiles())
        {
            if (portableRoot && IsProtected(file.Name))
                continue;
            var destFile = Path.Combine(targetDir, file.Name);
            if (preserveLinks && (Path.Exists(destFile) || new FileInfo(destFile).LinkTarget is not null))
                throw new IOException($"The update destination already exists: '{destFile}'.");
            copiedFiles?.Add(destFile);
            if (preserveLinks && file.LinkTarget is { } link)
                File.CreateSymbolicLink(destFile, link);
            else
                file.CopyTo(destFile, overwrite: !preserveLinks);
        }

        foreach (var subDir in sourceInfo.EnumerateDirectories())
        {
            if (!portableRoot || !IsProtected(subDir.Name))
            {
                var destination = Path.Combine(targetDir, subDir.Name);
                if (preserveLinks && (Path.Exists(destination) || new DirectoryInfo(destination).LinkTarget is not null))
                    throw new IOException($"The update destination already exists: '{destination}'.");
                CopyDirectory(subDir.FullName, destination, copiedFiles, copiedDirs, preserveLinks);
            }
        }
    }

    private static bool IsPathInsideDirectory(string? filePath, string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return false;

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var fullDir = Path.GetFullPath(directoryPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var fullFile = Path.GetFullPath(filePath);
        return fullFile.StartsWith(fullDir, comparison);
    }

    internal static void LogAborted(string? logFile, string message)
    {
        Console.Error.WriteLine(message);
        if (!string.IsNullOrWhiteSpace(logFile))
            AppendLog(logFile, message);
    }

    private static void AppendLog(string logFile, string message)
    {
        try
        {
            var dir = Path.GetDirectoryName(logFile);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.AppendAllText(logFile, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch
        {
            // Best effort logging
        }
    }
}
