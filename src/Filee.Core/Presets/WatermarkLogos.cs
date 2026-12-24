// The logos of watermarks (#2093): when one is chosen, Filee keeps its own copy in a "watermarks" folder of its data
// folder, named by its content. A preset names that copy, never a path: it keeps working when the original is moved or
// deleted, says nothing about where one's files are, and moves with a portable Filee's data.

using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Filee.Core.Settings;

namespace Filee.Core.Presets;

public static partial class WatermarkLogos
{
    /// <summary>The kinds of file a logo can be: pictures with transparency, and SVG drawings.</summary>
    public static readonly IReadOnlyList<string> Extensions = [".png", ".webp", ".svg"];

    /// <summary>The largest logo file taken (a logo is rarely more than a few hundred KB).</summary>
    public const long MaxBytes = 32L * 1024 * 1024;

    /// <summary>
    /// The folder conversions read logos from: the data folder's, set by the app and the command line from the data
    /// folder they use (<see cref="UserDataStore.WatermarkFolder"/>).
    /// </summary>
    public static string Folder { get; set; } = Path.Combine(UserDataStore.DefaultDirectory, UserDataStore.WatermarkFolderName);

    /// <summary>
    /// The name a copy of <paramref name="content"/>, a file called <paramref name="fileName"/>, is kept under.
    /// </summary>
    public static string NameFor(string fileName, ReadOnlySpan<byte> content) =>
        Convert.ToHexStringLower(SHA256.HashData(content)[..16]) + Path.GetExtension(fileName).ToLowerInvariant();

    /// <summary>
    /// Copies the PNG or WebP logo at <paramref name="path"/> into <paramref name="folder"/> as it is (once: the same
    /// logo again is the same copy) and returns the name of the copy. An SVG is drawn into a PNG first, by the
    /// engines' <c>Watermarker.ImportLogo</c>: a copy is never an SVG.
    /// </summary>
    /// <exception cref="ArgumentException">Not a PNG or WebP by its extension.</exception>
    /// <exception cref="InvalidDataException">Larger than <see cref="MaxBytes"/>.</exception>
    /// <exception cref="IOException">It can't be read, or the copy can't be written.</exception>
    public static string Import(string path, string folder) =>
        string.Equals(Path.GetExtension(path), ".svg", StringComparison.OrdinalIgnoreCase)
            ? throw new ArgumentException("An SVG logo is drawn into a PNG first.", nameof(path))
            : Import(Path.GetFileName(path), Read(path), folder);

    /// <summary>
    /// The logo file at <paramref name="path"/>, read whole: a PNG, WebP or SVG by its extension, of at most
    /// <see cref="MaxBytes"/> as read (a link's own size says nothing of the file it leads to).
    /// </summary>
    /// <exception cref="ArgumentException">Not a PNG, WebP or SVG by its extension.</exception>
    /// <exception cref="InvalidDataException">Larger than <see cref="MaxBytes"/>.</exception>
    /// <exception cref="IOException">It can't be read.</exception>
    public static byte[] Read(string path)
    {
        if (!Extensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
            throw new ArgumentException("A logo is a PNG, WebP or SVG file.", nameof(path));
        using var file = File.OpenRead(path);
        using var content = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = file.Read(buffer)) > 0)
        {
            if (content.Length + read > MaxBytes)
                throw new InvalidDataException("The logo is larger than " + MaxBytes + " bytes.");
            content.Write(buffer, 0, read);
        }
        return content.ToArray();
    }

    /// <summary>
    /// Keeps <paramref name="content"/>, a logo file called <paramref name="fileName"/>, in <paramref name="folder"/>
    /// (once: the same logo again is the same copy; a copy damaged since is written again) and returns the copy's name.
    /// </summary>
    /// <exception cref="ArgumentException">Not a PNG or WebP by its name: an SVG is drawn into a PNG first.</exception>
    /// <exception cref="IOException">The copy can't be written.</exception>
    public static string Import(string fileName, byte[] content, string folder)
    {
        if (Path.GetExtension(fileName).ToLowerInvariant() is not (".png" or ".webp"))
            throw new ArgumentException("A copy is a PNG or WebP; an SVG logo is drawn into a PNG first.", nameof(fileName));
        var name = NameFor(fileName, content);
        Directory.CreateDirectory(folder);
        var copy = Path.Combine(folder, name);
        if (File.Exists(copy) && Same(copy, content))
            MarkUsed(copy);
        else
        {
            // Written beside it first, so a copy that is there is always whole.
            var part = copy + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
            try
            {
                File.WriteAllBytes(part, content);
                File.Move(part, copy, overwrite: true);
            }
            finally
            {
                File.Delete(part);
            }
        }
        return name;
    }

    /// <summary>True when the file at <paramref name="path"/> holds <paramref name="content"/>.</summary>
    private static bool Same(string path, byte[] content)
    {
        try
        {
            return new FileInfo(path).Length == content.Length && File.ReadAllBytes(path).AsSpan().SequenceEqual(content);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// True for the name of one of Filee's copies (as <see cref="NameFor"/> makes it); nothing else names a file.
    /// </summary>
    public static bool IsName(string? name) => name is not null && NamePattern().IsMatch(name);

    /// <summary>
    /// The copy <paramref name="name"/> names in <paramref name="folder"/> (by default <see cref="Folder"/>), or null
    /// when it isn't the name of a copy (a path, a name edited by hand); the file may not be there.
    /// </summary>
    public static string? PathOf(string? name, string? folder = null) =>
        IsName(name) ? Path.Combine(folder ?? Folder, name!) : null;

    /// <summary>How long a copy nothing names is kept after it was last used (<see cref="MarkUsed"/>).</summary>
    public static readonly TimeSpan KeptUnused = TimeSpan.FromDays(30);

    /// <summary>
    /// Marks the copy at <paramref name="path"/> as used now, so a run that holds on to a preset no longer saved (a
    /// command-line watch started before its logo was replaced) keeps its copy; one that can't be marked is left as is.
    /// </summary>
    public static void MarkUsed(string path)
    {
        try
        {
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Removes the copies in <paramref name="folder"/> none of <paramref name="used"/> names and nothing used in the
    /// last <see cref="KeptUnused"/>, and parts of copies a crash left; other files stay.
    /// </summary>
    public static void RemoveUnused(string folder, IEnumerable<string?> used)
    {
        if (!Directory.Exists(folder))
            return;
        var keep = used.Where(IsName).ToHashSet(StringComparer.Ordinal);
        var before = DateTime.UtcNow - KeptUnused;
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var name = Path.GetFileName(file);
            // "<copy's name>.<8 letters>.part": a copy a crash cut short.
            var part = name.EndsWith(".part", StringComparison.Ordinal) && name.Length > 14 && IsName(name[..^14]);
            if (!part && (!IsName(name) || keep.Contains(name)) || File.GetLastWriteTimeUtc(file) > before)
                continue;
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In use or read-only: tried again at the next start.
            }
        }
    }

    // An SVG is kept as the picture drawn from it (Watermarker.ImportLogo).
    [GeneratedRegex("^[0-9a-f]{32}\\.(png|webp)\\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}
