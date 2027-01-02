// The ZIP container of an Apple Wallet pass (.pkpass, #2418), opened defensively: entries are looked up by name and
// never written out under the names the archive gives them, names that climb out of the package are unreachable, and
// every entry is read with a size limit that is also counted while decompressing (a lying header does not help a zip
// bomb). The package holds the pass description (pass.json), optional images, localization folders and the legacy
// manifest and signature, which are not used.

using System.IO.Compression;

namespace Filee.Engines.PkPass;

/// <summary>An Apple Wallet pass package opened for reading.</summary>
internal sealed class PkPassPackage : IDisposable
{
    /// <summary>More entries than this are refused (real passes have a few dozen at most).</summary>
    internal const int MaxEntries = 4096;

    /// <summary>Largest pass.json read.</summary>
    internal const long MaxPassJsonBytes = 4L * 1024 * 1024;

    /// <summary>Largest pass.strings read.</summary>
    internal const long MaxStringsBytes = 1024L * 1024;

    /// <summary>Largest image read (a pass strip/@3x is a few hundred kilobytes).</summary>
    internal const long MaxImageBytes = 32L * 1024 * 1024;

    /// <summary>Everything read from one package together.</summary>
    internal const long MaxTotalBytes = 128L * 1024 * 1024;

    private readonly ZipArchive _zip;
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private long _read;

    public PkPassPackage(string path)
    {
        try
        {
            _zip = ZipFile.OpenRead(path);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException("The file is not a valid Apple Wallet pass (it is not a ZIP archive).", ex);
        }
        if (_zip.Entries.Count > MaxEntries)
        {
            _zip.Dispose();
            throw new InvalidDataException($"The pass package has more than {MaxEntries:N0} entries; Filee does not read it.");
        }
        foreach (var entry in _zip.Entries)
        {
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                continue;
            // Of two entries with one name the first wins, as in ZIP readers.
            if (Normalize(entry.FullName) is { } name)
                _entries.TryAdd(name, entry);
        }
    }

    public void Dispose() => _zip.Dispose();

    /// <summary>True when the package has a file at that normalized name.</summary>
    public bool Has(string name) => _entries.ContainsKey(name);

    /// <summary>Normalized names of all files in the package.</summary>
    public IEnumerable<string> Names => _entries.Keys;

    /// <summary>
    /// A ZIP entry name as a package path, or null when it is empty, climbs out of the package, has a drive or is
    /// otherwise not a plain relative path. Backslashes are treated as separators.
    /// </summary>
    public static string? Normalize(string name)
    {
        name = name.Replace('\\', '/');
        if (name.Length == 0 || name.StartsWith('/') || name.Contains('\0') || name.Contains(':'))
            return null;
        var parts = new List<string>();
        foreach (var segment in name.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
                continue;
            if (segment == "..")
                return null;
            parts.Add(segment);
        }
        return parts.Count == 0 ? null : string.Join('/', parts);
    }

    /// <summary>The bytes of a package file, or null when it is missing.</summary>
    /// <exception cref="InvalidDataException">The file is larger than <paramref name="max"/> or the package as a whole exceeds its limit.</exception>
    public byte[]? Read(string name, long max)
    {
        if (!_entries.TryGetValue(name, out var entry))
            return null;
        if (entry.Length > max || entry.Length > MaxTotalBytes - _read)
            throw new InvalidDataException($"The pass file {name} is larger than {max / (1024 * 1024)} MB; Filee does not read it.");
        using var stream = entry.Open();
        using var copy = new MemoryStream((int)Math.Min(entry.Length, 1024 * 1024));
        var buffer = new byte[81920];
        int count;
        while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (copy.Length + count > max)
                throw new InvalidDataException($"The pass file {name} is larger than {max / (1024 * 1024)} MB; Filee does not read it.");
            if (_read + count > MaxTotalBytes)
                throw new InvalidDataException($"The pass package unpacks to more than {MaxTotalBytes / (1024 * 1024)} MB; Filee does not read it.");
            _read += count;
            copy.Write(buffer, 0, count);
        }
        return copy.ToArray();
    }
}
