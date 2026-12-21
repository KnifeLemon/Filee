// Juanvert (fork pribadi Juan): tidak ada engine opsional yang ditawarkan untuk diunduh di aplikasi.
// Satu-satunya engine eksternal adalah rhwp, dibundel saat build (build/fetch-engines.ps1 -Only rhwp)
// bersama DLL Microsoft C++ runtime (vcruntime) yang dibutuhkan rhwp.exe. Daftar pin-nya ada di
// engines.json, dipakai bersama build/fetch-engines.ps1.

using System.Runtime.InteropServices;
using System.Text.Json;
using Filee.Core.Platform;

namespace Filee.Engines.Infrastructure;

/// <summary>One download from engines.json.</summary>
/// <param name="Kind">
/// Archive format: zip, tar.gz, tar.xz, dmg, msi, oxt, conda or nsis.
/// </param>
/// <param name="Size">Download size in bytes.</param>
public sealed record EngineComponent(string Id, string Version, string Url, string Sha256, long Size, string Kind);

/// <summary>A set of components the user installs together. Juanvert offers none (see <see cref="EngineDownloads.Packages"/>).</summary>
/// <param name="Components">Installed in this order.</param>
/// <param name="InstalledSize">Approximate size on disk in bytes, shown before installing.</param>
/// <param name="ConverterIds">Engines (<see cref="Filee.Core.Conversion.IConverter.Id"/>) the package provides.</param>
public sealed record EnginePackage(string Id, IReadOnlyList<string> Components, long InstalledSize, IReadOnlyList<string> ConverterIds);

public static class EngineDownloads
{
    /// <summary>The operating system and architecture of the running process.</summary>
    public static string RuntimeIdentifier { get; } =
        (OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : OperatingSystem.IsLinux() ? "linux" : "unknown")
        + "-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();

    /// <summary>
    /// The pinned downloads for this computer: rhwp everywhere, plus vcruntime on Windows. Nothing here is
    /// offered in the app; rhwp is bundled at build time (build/fetch-engines.ps1).
    /// </summary>
    public static IReadOnlyDictionary<string, EngineComponent> Components { get; } =
        ComponentsForRuntime(DownloadRuntime(RuntimeIdentifier, OperatingSystem.IsWindows() ? Environment.OSVersion.Version.Build : 0),
            OperatingSystem.IsMacOS() ? Environment.OSVersion.Version : null);

    /// <summary>
    /// The downloads a Windows build runs: Windows 11 on ARM64 (build 22000 and later) runs the x64 rhwp under
    /// emulation, so win-arm64 gets the win-x64 list there. Windows 10 on ARM64 can't run x64 programs and gets none.
    /// </summary>
    internal static string DownloadRuntime(string runtimeIdentifier, int windowsBuild) =>
        runtimeIdentifier == "win-arm64" && windowsBuild >= 22000 ? "win-x64" : runtimeIdentifier;

    /// <summary>
    /// Packages offered in Settings → Engines and on first run: none. rhwp is bundled, and every optional
    /// upstream package served a converter that Fase 1 removed from the registry.
    /// </summary>
    public static IReadOnlyList<EnginePackage> Packages => AllPackages;

    private static readonly IReadOnlyList<EnginePackage> AllPackages = PackagesFor(RuntimeInformation.ProcessArchitecture);

    /// <summary>
    /// <see cref="Packages"/> for a build of <paramref name="architecture"/> on this operating system.
    /// Kept for the Setup packing tool (build/tools/make-setup.cs); always empty in Juanvert.
    /// </summary>
    public static IReadOnlyList<EnginePackage> PackagesFor(Architecture architecture) =>
        // Fase 1 (fork pribadi Juan): tidak ada optional engine yang ditawarkan untuk diunduh.
        [];

    /// <summary>Total download size of a package in bytes.</summary>
    public static long DownloadSize(EnginePackage package) => package.Components.Sum(c => Components.GetValueOrDefault(c)?.Size ?? 0);

    public static bool CanDownload(EnginePackage package) => package.Components.Count > 0 && package.Components.All(Components.ContainsKey);

    /// <summary>
    /// The name a browser saves the download under, which Juanvert also saves it
    /// under for another computer (#447); "&lt;id&gt;-&lt;version&gt;" when the URL doesn't end in a usable file name.
    /// </summary>
    public static string FileName(EngineComponent component)
    {
        var name = Path.GetFileName(Uri.UnescapeDataString(new Uri(component.Url).AbsolutePath).Replace('\\', '/'));
        return name.Length == 0 || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            ? $"{component.Id}-{component.Version}"
            : name;
    }

    /// <summary>
    /// The package's downloads as text to copy (#447): per file its name, URL and SHA-256, to fetch them on a computer
    /// with internet and install them here with "Install from downloaded files…".
    /// </summary>
    public static string DownloadList(EnginePackage package, IReadOnlyDictionary<string, EngineComponent> components) =>
        string.Join(Environment.NewLine + Environment.NewLine, package.Components
            .Where(components.ContainsKey)
            .Select(id => components[id])
            .Select(c => $"{FileName(c)}{Environment.NewLine}{c.Url}{Environment.NewLine}SHA-256: {c.Sha256}"));

    public static string? UnavailableReason(EnginePackage package) =>
        CanDownload(package)
            ? null
            : $"Juanvert does not download optional engines, and no download of {package.Id} is available for {RuntimeIdentifier}.";

    /// <summary>Nothing is suggested for download: Juanvert offers no optional engine packages.</summary>
    public static bool IsSuggested(EnginePackage package) => false;

    /// <param name="macOSVersion">The running macOS; downloads whose minimumMacOS is newer are left out. Null keeps all. No pinned component sets minimumMacOS now.</param>
    public static IReadOnlyDictionary<string, EngineComponent> ComponentsForRuntime(string runtimeIdentifier, Version? macOSVersion = null)
    {
        using var stream = typeof(EngineDownloads).Assembly.GetManifestResourceStream("Filee.Engines.engines.json")
                           ?? throw new InvalidOperationException("Embedded engines.json is missing.");
        using var json = JsonDocument.Parse(stream);
        JsonElement components;
        if (runtimeIdentifier == "win-x64")
            components = json.RootElement.GetProperty("components");
        else if (json.RootElement.TryGetProperty("platforms", out var platforms)
                 && platforms.TryGetProperty(runtimeIdentifier, out var platform))
            components = platform.GetProperty("components");
        else
            return new Dictionary<string, EngineComponent>();
        return components.EnumerateObject().Where(p => RunsOn(p.Value, macOSVersion)).ToDictionary(
            p => p.Name,
            p => new EngineComponent(
                p.Name,
                p.Value.GetProperty("version").GetString()!,
                p.Value.GetProperty("url").GetString()!,
                p.Value.GetProperty("sha256").GetString()!,
                p.Value.GetProperty("size").GetInt64(),
                p.Value.GetProperty("kind").GetString()!));
    }

    private static bool RunsOn(JsonElement component, Version? macOSVersion) =>
        macOSVersion is null || !component.TryGetProperty("minimumMacOS", out var minimum)
        || macOSVersion >= Version.Parse(minimum.GetString()!);
}
