// Juanvert's identity for per-user storage. This is the one place that names the fork's data folders, so
// settings, presets, downloaded engines, caches and portable storage never share Filee's folders. The file is
// linked into Filee.Setup as well: Setup must agree with the app about which folders belong to Juanvert.

namespace Filee.Core.Settings;

/// <summary>Names and default per-user folders for Juanvert, the personal fork of Filee.</summary>
public static class AppIdentity
{
    /// <summary>The fork's display and storage name.</summary>
    public const string Name = "Juanvert";

    /// <summary>Folder name under the roaming and local per-user data roots.</summary>
    public const string DataFolderName = Name;

    /// <summary><see cref="DataFolderName"/> in the lowercase form Unix cache/data conventions use.</summary>
    public static string LowercaseDataFolderName => DataFolderName.ToLowerInvariant();

    /// <summary>Portable data folder beside the application; deliberately not Filee's generic <c>data</c>.</summary>
    public const string PortableDataFolderName = Name + "Data";

    /// <summary>Marker that selects portable storage for Juanvert.</summary>
    public const string PortableMarkerName = "juanvert.portable";

    /// <summary>
    /// Filee's portable marker, still accepted so an existing portable package starts in portable mode. Its data
    /// nevertheless goes to <see cref="PortableDataFolderName"/>, never to Filee's portable data folder.
    /// </summary>
    public const string LegacyPortableMarkerName = "filee.portable";

    /// <summary>Environment variable that explicitly moves Juanvert's data folder.</summary>
    public const string DataDirectoryVariable = "JUANVERT_DATA_DIR";

    /// <summary>Installed settings/presets folder: %APPDATA%\Juanvert on Windows.</summary>
    public static string RoamingDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), DataFolderName);

    /// <summary>Installed local-data folder: %LOCALAPPDATA%\Juanvert on Windows.</summary>
    public static string LocalDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DataFolderName);

    /// <summary>Downloaded engines for an installed copy: %LOCALAPPDATA%\Juanvert\engines on Windows.</summary>
    public static string DownloadedEnginesDirectory => Path.Combine(LocalDataDirectory, "engines");
}
