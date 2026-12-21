// Verto's identity for per-user storage. This is the one place that names the fork's data folders, so
// settings, presets, downloaded engines, caches and portable storage never share Filee's folders. The file is
// linked into Filee.Setup as well: Setup must agree with the app about which folders belong to Verto.
//
// The fork was called Juanvert before it was called Verto. The legacy names below exist only so a first
// Verto start can copy the Juanvert data over (see MigrateLegacyData); nothing new is written under them.

namespace Filee.Core.Settings;

/// <summary>Names and default per-user folders for Verto, the personal fork of Filee.</summary>
public static class AppIdentity
{
    /// <summary>The fork's display and storage name.</summary>
    public const string Name = "Verto";

    /// <summary>The fork's previous name, kept only to find data written before the rename.</summary>
    public const string LegacyName = "Juanvert";

    /// <summary>Folder name under the roaming and local per-user data roots.</summary>
    public const string DataFolderName = Name;

    /// <summary>Folder name the previous name used under the same roots.</summary>
    public const string LegacyDataFolderName = LegacyName;

    /// <summary><see cref="DataFolderName"/> in the lowercase form Unix cache/data conventions use.</summary>
    public static string LowercaseDataFolderName => DataFolderName.ToLowerInvariant();

    /// <summary>Portable data folder beside the application; deliberately not Filee's generic <c>data</c>.</summary>
    public const string PortableDataFolderName = Name + "Data";

    /// <summary>Portable data folder the previous name used beside the application.</summary>
    public const string LegacyPortableDataFolderName = LegacyName + "Data";

    /// <summary>Marker that selects portable storage for Verto.</summary>
    public const string PortableMarkerName = "verto.portable";

    /// <summary>The previous name's portable marker, still accepted so an existing portable package starts
    /// in portable mode. Its data is copied to <see cref="PortableDataFolderName"/> on the first start.</summary>
    public const string LegacyPortableMarkerName = "juanvert.portable";

    /// <summary>
    /// Filee's portable marker, still accepted so an existing portable package starts in portable mode. Its data
    /// nevertheless goes to <see cref="PortableDataFolderName"/>, never to Filee's portable data folder.
    /// </summary>
    public const string UpstreamPortableMarkerName = "filee.portable";

    /// <summary>Environment variable that explicitly moves Verto's data folder.</summary>
    public const string DataDirectoryVariable = "VERTO_DATA_DIR";

    /// <summary>The previous name's variable, still honoured when <see cref="DataDirectoryVariable"/> is unset.</summary>
    public const string LegacyDataDirectoryVariable = "JUANVERT_DATA_DIR";

    /// <summary>Installed settings/presets folder: %APPDATA%\Verto on Windows.</summary>
    public static string RoamingDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), DataFolderName);

    /// <summary>Installed local-data folder: %LOCALAPPDATA%\Verto on Windows.</summary>
    public static string LocalDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DataFolderName);

    /// <summary>Settings/presets folder of the previous name: %APPDATA%\Juanvert on Windows.</summary>
    public static string LegacyRoamingDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), LegacyDataFolderName);

    /// <summary>Local-data folder of the previous name: %LOCALAPPDATA%\Juanvert on Windows. This is where the
    /// downloaded RMBG model lives (<c>models\rmbg-1.4</c>), so it must be copied, not re-downloaded.</summary>
    public static string LegacyLocalDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LegacyDataFolderName);

    /// <summary>Downloaded engines for an installed copy: %LOCALAPPDATA%\Verto\engines on Windows.</summary>
    public static string DownloadedEnginesDirectory => Path.Combine(LocalDataDirectory, "engines");

    /// <summary>Written into the roaming folder once the legacy copy below has finished, so it runs once.</summary>
    internal const string MigrationMarkerName = ".migrated-from-juanvert";

    /// <summary>
    /// One-time, copy-only migration from the Juanvert folders to the Verto folders: settings and presets from
    /// roaming, the RMBG model and downloaded engines from local. Files that already exist in the Verto folder
    /// are never overwritten, and the Juanvert folders are left untouched, so the previous build still runs and
    /// nothing is lost if this copy is interrupted; an interrupted copy simply resumes on the next start,
    /// because the marker is written only after both folders are done. A fresh install (no Juanvert folder)
    /// creates nothing. Call before anything reads or writes the Verto folders, and only for an installed copy:
    /// a portable copy migrates its own folder (<see cref="MigrateLegacyPortableData"/>) and an explicit
    /// <see cref="DataDirectoryVariable"/> folder is the user's choice, not migrated into.
    /// </summary>
    public static void MigrateLegacyData() =>
        MigrateLegacyData(RoamingDataDirectory, LegacyRoamingDataDirectory, LocalDataDirectory, LegacyLocalDataDirectory);

    internal static void MigrateLegacyData(string roaming, string legacyRoaming, string local, string legacyLocal)
    {
        if (File.Exists(Path.Combine(roaming, MigrationMarkerName)))
            return;
        if (!Directory.Exists(legacyRoaming) && !Directory.Exists(legacyLocal))
            return;
        CopyMissing(legacyRoaming, roaming);
        CopyMissing(legacyLocal, local);
        Directory.CreateDirectory(roaming);
        File.WriteAllText(Path.Combine(roaming, MigrationMarkerName),
            "Verto copied the Juanvert data folders here on first start. The Juanvert folders were left in place.\n");
    }

    /// <summary>
    /// The portable form of <see cref="MigrateLegacyData"/>: copies a <c>JuanvertData</c> folder beside the
    /// application into <c>VertoData</c>, once, without overwriting or deleting anything.
    /// </summary>
    internal static void MigrateLegacyPortableData(string dataDirectory)
    {
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(dataDirectory));
        if (parent is null || Path.GetFileName(Path.TrimEndingDirectorySeparator(dataDirectory)) != PortableDataFolderName)
            return;
        var legacy = Path.Combine(parent, LegacyPortableDataFolderName);
        if (!Directory.Exists(legacy) || File.Exists(Path.Combine(dataDirectory, MigrationMarkerName)))
            return;
        CopyMissing(legacy, dataDirectory);
        File.WriteAllText(Path.Combine(dataDirectory, MigrationMarkerName),
            "Verto copied the JuanvertData folder here on first start. JuanvertData was left in place.\n");
    }

    /// <summary>Copies every file under <paramref name="source"/> that <paramref name="destination"/> does not
    /// already have. Each file lands through a temporary name, so a crash never leaves a truncated file that a
    /// later start would mistake for a finished copy. Links are skipped: following one could copy from, or
    /// write to, somewhere outside the data folders.</summary>
    private static void CopyMissing(string source, string destination)
    {
        if (!Directory.Exists(source) || SamePath(source, destination))
            return;
        Directory.CreateDirectory(destination);
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            var target = Path.Combine(destination, Path.GetFileName(entry));
            if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                continue;
            if (Directory.Exists(entry))
            {
                CopyMissing(entry, target);
            }
            else if (!File.Exists(target))
            {
                var temporary = target + ".verto-migrating-" + Guid.NewGuid().ToString("N");
                try
                {
                    File.Copy(entry, temporary);
                    File.SetLastWriteTimeUtc(temporary, File.GetLastWriteTimeUtc(entry));
                    File.Move(temporary, target);
                }
                finally
                {
                    if (File.Exists(temporary))
                        File.Delete(temporary);
                }
            }
        }
    }

    private static bool SamePath(string left, string right) => string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
