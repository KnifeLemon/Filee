// CMYK print profiles for RGB -> CMYK picture presets (#1027): the two built-in choices (resolved by the image engine,
// they need no file on disk), the first CMYK profile installed on this computer, and a profile file of the user's own.
// Filee ships no ICC profile: system and Adobe profile folders are only read here, never copied.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Core.Presets;

/// <summary>A CMYK ICC profile found in a system or Adobe profile folder.</summary>
/// <param name="Path">Full path of the profile file.</param>
/// <param name="Name">Its description from the ICC header, or its file name when it has none.</param>
public sealed record InstalledProfile(string Path, string Name);

/// <summary>Why a profile file can't be used as a CMYK print profile.</summary>
public enum ProfileFileState
{
    /// <summary>A CMYK ICC profile that can be read.</summary>
    Ok,
    /// <summary>The file isn't there.</summary>
    Missing,
    /// <summary>The file can't be read (permissions, a folder, an I/O error).</summary>
    Unreadable,
    /// <summary>Larger than <see cref="PrinterProfiles.MaxBytes"/>.</summary>
    TooLarge,
    /// <summary>Not an ICC profile.</summary>
    Invalid,
    /// <summary>An ICC profile whose data colour space isn't CMYK.</summary>
    NotCmyk,
}

/// <summary>
/// The CMYK profiles picture presets can convert RGB pictures into (#1027). A preset stores only a selection string:
/// <c>fogra39</c> (the default, Coated FOGRA39 built into Magick.NET), <c>swop</c> (U.S. Web Coated (SWOP) v2 built into
/// Magick.NET), <c>auto</c> (the first CMYK profile installed on this computer) or the path of an ICC file chosen by the
/// user. Paths never leave the computer in a shared or exported preset; those fall back to <see cref="Default"/>.
/// </summary>
public static class PrinterProfiles
{
    /// <summary>The Coated FOGRA39 choice, also the default for a preset that names none.</summary>
    public const string Fogra39 = "fogra39";

    /// <summary>The U.S. Web Coated (SWOP) v2 choice.</summary>
    public const string Swop = "swop";

    /// <summary>Uses the first CMYK profile found on this computer.</summary>
    public const string Auto = "auto";

    /// <summary>The profile a new CMYK preset uses and a shared preset falls back to (Coated FOGRA39).</summary>
    public const string Default = Fogra39;

    /// <summary>Largest profile file read (a print profile is usually well under 4 MB).</summary>
    public const long MaxBytes = 16L * 1024 * 1024;

    /// <summary>The file types ICC profiles use.</summary>
    public static readonly IReadOnlyList<string> Extensions = [".icc", ".icm"];

    /// <summary>Most files read from one profile folder.</summary>
    internal const int MaxFilesPerFolder = 400;

    /// <summary>True when <paramref name="selection"/> is a choice any Filee can resolve, not a path of one's own.</summary>
    public static bool IsShared(string? selection)
    {
        var value = Normalize(selection);
        return value.Equals(Fogra39, StringComparison.OrdinalIgnoreCase)
            || value.Equals(Swop, StringComparison.OrdinalIgnoreCase)
            || value.Equals(Auto, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The stored selection, with blank and missing values meaning <see cref="Default"/>.</summary>
    public static string Normalize(string? selection) =>
        string.IsNullOrWhiteSpace(selection) ? Default : selection.Trim();

    /// <summary>The name of a built-in selection for messages, or the file name of a profile path.</summary>
    public static string FileNameFor(string? selection)
    {
        var value = Normalize(selection);
        if (value.Equals(Fogra39, StringComparison.OrdinalIgnoreCase))
            return "Coated FOGRA39";
        if (value.Equals(Swop, StringComparison.OrdinalIgnoreCase))
            return "U.S. Web Coated (SWOP) v2";
        if (value.Equals(Auto, StringComparison.OrdinalIgnoreCase))
            return "Automatic";
        var name = Path.GetFileName(value);
        return string.IsNullOrWhiteSpace(name) ? value : name;
    }

    /// <summary>
    /// The folders searched for installed CMYK profiles, in the order they are read: the Windows colour folder and
    /// common Adobe colour profiles, ColorSync and Adobe folders on macOS, and the ICC folders on Linux.
    /// </summary>
    public static IReadOnlyList<string> Folders()
    {
        var folders = new List<string>();
        void Add(string? folder)
        {
            if (!string.IsNullOrWhiteSpace(folder) && !folders.Contains(folder, StringComparer.OrdinalIgnoreCase))
                folders.Add(folder);
        }
        if (OperatingSystem.IsWindows())
        {
            var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
            Add(Path.Combine(system, "spool", "drivers", "color"));
            foreach (var variable in new[] { "CommonProgramFiles", "CommonProgramFiles(x86)" })
            {
                var common = Environment.GetEnvironmentVariable(variable);
                if (string.IsNullOrWhiteSpace(common))
                    continue;
                Add(Path.Combine(common, "Adobe", "Color", "Profiles"));
                Add(Path.Combine(common, "Adobe", "Color", "Profiles", "Recommended"));
            }
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            Add(Path.Combine(appData, "Adobe", "Color", "Profiles"));
            Add(Path.Combine(appData, "Adobe", "Color", "Profiles", "Recommended"));
        }
        else if (OperatingSystem.IsMacOS())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Add("/Library/ColorSync/Profiles");
            Add("/System/Library/ColorSync/Profiles");
            Add(Path.Combine(home, "Library", "ColorSync", "Profiles"));
            Add("/Library/Application Support/Adobe/Color/Profiles");
            Add("/Library/Application Support/Adobe/Color/Profiles/Recommended");
            Add(Path.Combine(home, "Library", "Application Support", "Adobe", "Color", "Profiles"));
            Add(Path.Combine(home, "Library", "Application Support", "Adobe", "Color", "Profiles", "Recommended"));
        }
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Add("/usr/share/color/icc");
            Add("/usr/share/color/icc/colord");
            Add("/usr/local/share/color/icc");
            Add(Path.Combine(home, ".local", "share", "icc"));
            Add(Path.Combine(home, ".color", "icc"));
        }
        return folders;
    }

    /// <summary>Every CMYK profile installed in <see cref="Folders"/>, sorted by name, then path.</summary>
    public static IReadOnlyList<InstalledProfile> Installed() => InstalledIn(Folders());

    /// <summary>Every CMYK profile installed in <paramref name="folders"/>, sorted by name, then path.</summary>
    internal static IReadOnlyList<InstalledProfile> InstalledIn(IEnumerable<string> folders)
    {
        var profiles = new List<InstalledProfile>();
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var folder in folders)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                continue;
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(folder)
                    .Where(file => Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                    .OrderBy(file => Path.GetFileName(file), StringComparer.OrdinalIgnoreCase)
                    .Take(MaxFilesPerFolder)
                    .ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var file in files)
            {
                var full = Path.GetFullPath(file);
                if (!seen.Add(full))
                    continue;
                if (TryRead(full, requireCmyk: true, out _, out var name, out var state) && state == ProfileFileState.Ok)
                    profiles.Add(new InstalledProfile(full, name ?? Path.GetFileNameWithoutExtension(full)));
            }
        }
        return [.. profiles.OrderBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase).ThenBy(profile => profile.Path, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The path of the first installed CMYK profile, or null when this computer has none.</summary>
    public static string? AutomaticPath() => Installed().FirstOrDefault()?.Path;

    /// <summary>
    /// Checks the profile file at <paramref name="path"/> and reads it when it is a CMYK ICC profile. Returns false
    /// otherwise, with <paramref name="state"/> saying why and <paramref name="name"/> the description or file name.
    /// </summary>
    public static bool TryRead(string path, out byte[]? data, out string? name, out ProfileFileState state) =>
        TryRead(path, requireCmyk: true, out data, out name, out state);

    private static bool TryRead(string path, bool requireCmyk, out byte[]? data, out string? name, out ProfileFileState state)
    {
        data = null;
        name = null;
        state = ProfileFileState.Ok;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                state = ProfileFileState.Missing;
                return false;
            }
            if (info.Length > MaxBytes)
            {
                state = ProfileFileState.TooLarge;
                return false;
            }
            using var file = File.OpenRead(path);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = file.Read(chunk, 0, chunk.Length)) > 0)
            {
                if (buffer.Length + read > MaxBytes)
                {
                    state = ProfileFileState.TooLarge;
                    return false;
                }
                buffer.Write(chunk, 0, read);
            }
            var bytes = buffer.ToArray();
            var check = Inspect(bytes, out name);
            if (check == ProfileFileState.Ok && requireCmyk && !IsCmyk(bytes))
                check = ProfileFileState.NotCmyk;
            if (check != ProfileFileState.Ok)
            {
                state = check;
                return false;
            }
            data = bytes;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            state = ProfileFileState.Unreadable;
            return false;
        }
    }

    /// <summary>Checks the header and description of an ICC profile file without keeping its bytes.</summary>
    public static ProfileFileState Inspect(string path, out string? name)
    {
        if (TryRead(path, requireCmyk: true, out _, out name, out var state))
            return ProfileFileState.Ok;
        if (state == ProfileFileState.Ok)
            return ProfileFileState.Invalid;
        return state;
    }

    /// <summary>Checks an ICC profile held in memory; <paramref name="name"/> is its description or null.</summary>
    public static ProfileFileState Inspect(ReadOnlySpan<byte> data, out string? name)
    {
        name = null;
        if (data.Length < 132 || !data.Slice(36, 4).SequenceEqual("acsp"u8))
            return ProfileFileState.Invalid;
        // The header's size counts the whole profile: a file cut short (an interrupted copy) isn't one to hand to the
        // colour engine.
        var declared = BinaryPrimitives.ReadUInt32BigEndian(data[..4]);
        if (declared < 132 || declared > (ulong)data.Length)
            return ProfileFileState.Invalid;
        name = Description(data);
        return data.Slice(16, 4).SequenceEqual("CMYK"u8) ? ProfileFileState.Ok : ProfileFileState.NotCmyk;
    }

    /// <summary>True for a well-formed ICC profile whose data colour space is CMYK (even one with no description).</summary>
    public static bool IsCmyk(ReadOnlySpan<byte> data) =>
        data.Length >= 132 && data.Slice(36, 4).SequenceEqual("acsp"u8) && data.Slice(16, 4).SequenceEqual("CMYK"u8)
        && BinaryPrimitives.ReadUInt32BigEndian(data[..4]) is >= 132 and var size && size <= (ulong)data.Length;

    /// <summary>The profile's description tag (ICC v2 <c>desc</c> or v4 <c>mluc</c>), or null when it has none.</summary>
    internal static string? Description(ReadOnlySpan<byte> data)
    {
        if (data.Length < 132)
            return null;
        var count = BigEndian(data.Slice(128, 4));
        if (count > 200 || 132L + count * 12 > data.Length)
            return null;
        for (var i = 0; i < count; i++)
        {
            var entry = data.Slice(132 + i * 12, 12);
            if (!entry.Slice(0, 4).SequenceEqual("desc"u8))
                continue;
            var offset = BigEndian(entry.Slice(4, 4));
            var length = BigEndian(entry.Slice(8, 4));
            if (offset > (ulong)data.Length || length > (ulong)data.Length || (ulong)offset + length > (ulong)data.Length || length < 12)
                return null;
            var tag = data.Slice((int)offset, (int)length);
            if (tag.Slice(0, 4).SequenceEqual("desc"u8))
            {
                var asciiLength = BigEndian(tag.Slice(8, 4));
                if (asciiLength == 0 || asciiLength > length - 12)
                    return null;
                return Clean(Encoding.Latin1.GetString(tag.Slice(12, (int)asciiLength)));
            }
            if (tag.Slice(0, 4).SequenceEqual("mluc"u8))
            {
                var records = BigEndian(tag.Slice(8, 4));
                var recordSize = BigEndian(tag.Slice(12, 4));
                if (records == 0 || recordSize < 12 || 16L + recordSize > tag.Length)
                    return null;
                var textLength = BigEndian(tag.Slice(20, 4));
                var textOffset = BigEndian(tag.Slice(24, 4));
                if ((ulong)textOffset + textLength > (ulong)tag.Length)
                    return null;
                return Clean(Encoding.BigEndianUnicode.GetString(tag.Slice((int)textOffset, (int)textLength)));
            }
            return null;
        }
        return null;

        static string? Clean(string? text)
        {
            if (text is null)
                return null;
            text = text.Replace("\0", "", StringComparison.Ordinal).Trim();
            if (text.Length == 0)
                return null;
            return text.Length <= 120 ? text : text[..120];
        }

        static uint BigEndian(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }
}
