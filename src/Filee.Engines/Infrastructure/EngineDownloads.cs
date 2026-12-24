// Engines that are downloaded on demand instead of being bundled with the installer (they are large), and the
// pinned download list they come from (engines.json, shared with build/fetch-engines.ps1).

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

/// <summary>A set of components the user installs together, e.g. LibreOffice with its HWP import filter and Java.</summary>
/// <param name="Components">Installed in this order (the LibreOffice extension needs LibreOffice first).</param>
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
    /// The downloads for this computer. On a Mac older than a download's minimumMacOS (calibre 9 needs macOS 14) that
    /// download is left out, so the package is offered like one Filee has no download of.
    /// </summary>
    public static IReadOnlyDictionary<string, EngineComponent> Components { get; } =
        ComponentsForRuntime(DownloadRuntime(RuntimeIdentifier, OperatingSystem.IsWindows() ? Environment.OSVersion.Version.Build : 0),
            OperatingSystem.IsMacOS() ? Environment.OSVersion.Version : null);

    /// <summary>
    /// The downloads a Windows build runs: Filee has no ARM64 builds of the engines it downloads, and Windows 11 on ARM64
    /// (build 22000 and later) runs the x64 ones under emulation, so win-arm64 gets the win-x64 list there. Windows 10 on
    /// ARM64 can't run x64 programs and gets none. The bundled rhwp is an ARM64 build of the same version.
    /// </summary>
    internal static string DownloadRuntime(string runtimeIdentifier, int windowsBuild) =>
        runtimeIdentifier == "win-arm64" && windowsBuild >= 22000 ? "win-x64" : runtimeIdentifier;

    /// <summary>
    /// Packages offered in Settings → Engines and on first run. rhwp is not listed: it is small and bundled.
    /// The AI engines aren't offered while the administrator policy turns AI off (<see cref="AiPolicy"/>).
    /// </summary>
    public static IReadOnlyList<EnginePackage> Packages =>
        AiPolicy.DisablesAi ? [.. AllPackages.Where(p => !AiPolicy.PackageIds.Contains(p.Id))] : AllPackages;

    private static readonly IReadOnlyList<EnginePackage> AllPackages = PackagesFor(RuntimeInformation.ProcessArchitecture);

    /// <summary>
    /// <see cref="Packages"/> for a build of <paramref name="architecture"/> on this operating system: the ARM64 Setup
    /// is packed on an x64 PC too (build/sign-release.ps1), and must offer what the ARM64 app can download.
    /// </summary>
    public static IReadOnlyList<EnginePackage> PackagesFor(Architecture architecture) =>
    [
        // LibreOffice alone: HWP / HWPX are read by Filee itself, so no H2Orestart extension and no Java runtime.
        new("libreoffice", ["libreoffice"], 1_135_000_000, ["libreoffice"]),
        new("pandoc", ["pandoc"], 236_000_000, ["pandoc"]),
        // Ghostscript from conda-forge plus the Microsoft C++ runtime it was built against (copied next to it).
        new("ghostscript", OperatingSystem.IsWindows() ? ["ghostscript", "vcruntime"] : ["ghostscript"], 31_000_000, ["ghostscript"]),
        new("ffmpeg", ["ffmpeg"], 272_000_000, ["ffmpeg"]),
        new("calibre", ["calibre"], 663_000_000, ["calibre"]),
        // WeasyPrint's own Windows build (Python, Pango and HarfBuzz in one folder). Linux and macOS follow once
        // WeasyPrint publishes a self-contained build for them (#1403); until then they keep their routes.
        .. (OperatingSystem.IsWindows() ? [new EnginePackage("weasyprint", ["weasyprint"], 65_000_000, ["weasyprint"])] : Array.Empty<EnginePackage>()),
        new("mayo", OperatingSystem.IsWindows() ? ["mayo"] : [], 115_000_000, ["mayo"]),
        new("tesseract", ["tesseract"], 168_000_000, ["tesseract"]),
        new("upscayl-bin", OperatingSystem.IsWindows() && architecture != Architecture.Arm64 ? ["upscayl-bin", "vcruntime", "vcomp14"] : OperatingSystem.IsWindows() ? [] : ["upscayl-bin"], 8_600_000, ["upscaler"]),
        // Linux and macOS have no download yet (#1629): the user's own copy is used, a folder picked with
        // "Use my copy…" that holds whisper-cli and a ggml-*.bin model (see UnavailableReason).
        new("whisper", ["whisper", "whisper-model"], 156_880_105, ["whisper"]),
        // The Metadata tool reads with it and its conversions write with it (Filee.Engines.Metadata).
        new("exiftool", ["exiftool"], 30_000_000, ["exiftool"]),
        // The long tail of archives: Filee reads and writes every common format itself, and the archive engine asks
        // 7-Zip for the rare variants its readers leave out (PPMd 7z, Quantum CABs, classic HFS images …). It adds no
        // route, so it names no engine. On Windows it also unpacks Tesseract's installer (EngineInstaller).
        // On disk: 7z.exe and 7z.dll on Windows; 7-Zip's whole Linux / macOS archive (7zz, 7zzs, the manual) elsewhere.
        new("7zip", ["7zip"], OperatingSystem.IsWindows() ? 2_600_000 : 6_500_000, []),
    ];

    /// <summary>Total download size of a package in bytes.</summary>
    public static long DownloadSize(EnginePackage package) => package.Components.Sum(c => Components.GetValueOrDefault(c)?.Size ?? 0);

    public static bool CanDownload(EnginePackage package) => package.Components.Count > 0 && package.Components.All(Components.ContainsKey);

    /// <summary>
    /// The name a browser saves the download under ("LibreOffice_26.2.6_Win_x86-64.msi"), which Filee also saves it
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
    /// Filee's own copy of every pinned download (Cloudflare R2 behind dl.filee.sh), filed under its SHA-256. A download
    /// site drops old versions (LibreOffice's "stable" folder lost 26.2.6 when 26.2.7 came out, #1474), and a released
    /// Filee can't change its pinned URL, so when the URL fails the installer takes the file from here. The pinned
    /// SHA-256 is checked either way, so a copy here can't be anything but the pinned file.
    /// </summary>
    public const string MirrorRoot = "https://dl.filee.sh/engines/";

    /// <summary>Where Filee's copy of <paramref name="component"/> is: <see cref="MirrorRoot"/>/&lt;sha256&gt;/&lt;file name&gt;.</summary>
    public static Uri MirrorUrl(EngineComponent component) =>
        new(MirrorRoot + component.Sha256.ToLowerInvariant() + "/" + Uri.EscapeDataString(FileName(component)));

    /// <summary>
    /// The package's downloads as text to copy (#447): per file its name, URL and SHA-256, to fetch them on a computer
    /// with internet and install them here with "Install from downloaded files…".
    /// </summary>
    public static string DownloadList(EnginePackage package, IReadOnlyDictionary<string, EngineComponent> components) =>
        string.Join(Environment.NewLine + Environment.NewLine, package.Components
            .Where(components.ContainsKey)
            .Select(id => components[id])
            .Select(c => $"{FileName(c)}{Environment.NewLine}{c.Url}{Environment.NewLine}SHA-256: {c.Sha256}"));

    public static string? UnavailableReason(EnginePackage package)
    {
        if (CanDownload(package))
            return null;
        if (package.Id == "mayo")
        {
            var program = OperatingSystem.IsWindows() ? "mayo-conv.exe" : "mayo-conv";
            return $"Filee has no Mayo download for this system. In Settings → Engines, choose “Use my copy…” and select the program {program}.";
        }
        if (OperatingSystem.IsMacOS())
            return package.Id switch
            {
                "ffmpeg" => "Install FFmpeg with Homebrew (brew install ffmpeg), then check again or select its bin folder.",
                "ghostscript" => "Install Ghostscript with Homebrew (brew install ghostscript), then check again or select its bin folder.",
                "tesseract" => "Install Tesseract with Homebrew (brew install tesseract), then check again or select its bin folder.",
                "exiftool" => "Install ExifTool with Homebrew (brew install exiftool), then check again or select its folder.",
                "calibre" => "The calibre Filee downloads needs macOS 14 or later. Install calibre 7.26 from calibre-ebook.com and select its .app folder.",
                "whisper" => "Install whisper.cpp (brew install whisper-cpp), put whisper-cli and a ggml-*.bin model (e.g. ggml-base.bin) in one folder, and select that folder.",
                _ => $"No Filee download is available for {RuntimeIdentifier}. Install {package.Id} for this Mac and select its program or .app folder.",
            };
        if (OperatingSystem.IsLinux())
            return package.Id switch
            {
                "libreoffice" => "Install LibreOffice using your distribution's package manager (Ubuntu/Debian: sudo apt install libreoffice), then check again.",
                "ghostscript" => "Install Ghostscript using your distribution's package manager (Ubuntu/Debian: sudo apt install ghostscript), then check again.",
                "tesseract" => "Install Tesseract using your distribution's package manager (Ubuntu/Debian: sudo apt install tesseract-ocr), then check again.",
                "whisper" => "Install or build whisper.cpp, put whisper-cli and a ggml-*.bin model (e.g. ggml-base.bin) in one folder, and select that folder.",
                _ => $"No Filee download is available for {RuntimeIdentifier}. Install {package.Id} using your distribution's package manager and select its program folder.",
            };
        return $"No Filee download is available for {RuntimeIdentifier}. Select a compatible installed copy.";
    }

    /// <summary>Packages whose download is smaller than this (bytes) are suggested, see <see cref="IsSuggested"/>.</summary>
    public const long SuggestLimit = 60_000_000;

    /// <summary>
    /// Ticked by default in the installer and in the first-run choice. Large downloads are offered, not suggested:
    /// LibreOffice is only needed for older formats (DOC, XLS, PPT, OpenDocument), FFmpeg (~100 MB) only for video and
    /// audio, calibre (~230 MB) only for rare e-book formats and Kindle output. Ghostscript, Tesseract and 7-Zip are
    /// small but only needed for EPS / PostScript, for scans and for rare archive variants. WeasyPrint is small too, but
    /// changes how HTML, Markdown and e-mails become PDFs, so it is the user's choice (#1403).
    /// </summary>
    public static bool IsSuggested(EnginePackage package) =>
        CanDownload(package) && DownloadSize(package) < SuggestLimit
        && package.Id is not ("ghostscript" or "tesseract" or "upscayl-bin" or "7zip" or "weasyprint" or "mayo");

    /// <param name="macOSVersion">The running macOS; downloads whose minimumMacOS is newer are left out. Null keeps all.</param>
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
