// The ZIP container of an XPS or OpenXPS file (#613), read like OfdPackage: parts are looked up by name and never
// written out, references are resolved against the package root and can't leave it, XML is read without DTDs, and
// every part is read with a size limit that is also checked while decompressing. Part names are URIs, so they are
// compared case-insensitively after percent-decoding, and a part split into interleaved pieces ("[0].piece" …
// "[n].last.piece") is read as one.

using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace Filee.Engines.Xps;

/// <summary>An XPS package opened for reading.</summary>
internal sealed class XpsPackage : IDisposable
{
    /// <summary>More parts than this are refused (real files have a few per page).</summary>
    private const int MaxEntries = 100_000;

    /// <summary>Largest XML part read (a page, a resource dictionary).</summary>
    private const long MaxXmlBytes = 64L * 1024 * 1024;

    /// <summary>Largest picture or font taken; bigger ones are left out.</summary>
    public const long MaxResourceBytes = 64L * 1024 * 1024;

    /// <summary>Everything read from one package together.</summary>
    private const long MaxTotalBytes = 1024L * 1024 * 1024;

    private static readonly XmlReaderSettings XmlSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        MaxCharactersInDocument = MaxXmlBytes,
    };

    private readonly ZipArchive _zip;
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<ZipArchiveEntry>> _pieces = new(StringComparer.OrdinalIgnoreCase);
    private long _read;

    public XpsPackage(string path)
    {
        try
        {
            _zip = ZipFile.OpenRead(path);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException("The file is not an XPS document (it is not a ZIP package). It may be damaged.", ex);
        }
        if (_zip.Entries.Count > MaxEntries)
        {
            _zip.Dispose();
            throw new InvalidDataException($"The XPS package has more than {MaxEntries:N0} parts; Filee does not read it.");
        }
        var pieces = new Dictionary<string, SortedList<int, ZipArchiveEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _zip.Entries)
        {
            if (entry.FullName.EndsWith('/') || Resolve("", entry.FullName) is not { } name)
                continue;
            if (Piece(name) is { } piece)
            {
                if (!pieces.TryGetValue(piece.Part, out var list))
                    pieces[piece.Part] = list = [];
                list.TryAdd(piece.Index, entry);
            }
            else
            {
                _entries.TryAdd(name, entry);
            }
        }
        // A split part counts only with every piece from [0] on; it never hides a whole part of the same name.
        foreach (var (part, list) in pieces)
        {
            if (!_entries.ContainsKey(part) && list.Keys.Select((index, i) => index == i).All(b => b))
                _pieces[part] = [.. list.Values];
        }
    }

    public void Dispose() => _zip.Dispose();

    /// <summary>True when the package has a part of that (resolved) name.</summary>
    public bool Has(string? name) => name is not null && (_entries.ContainsKey(name) || _pieces.ContainsKey(name));

    /// <summary>Names of all parts, resolved.</summary>
    public IEnumerable<string> Names => _entries.Keys.Concat(_pieces.Keys);

    /// <summary>"Pages/1.fpage/[3].piece" → ("Pages/1.fpage", 3); null for a whole part.</summary>
    private static (string Part, int Index)? Piece(string name)
    {
        var slash = name.LastIndexOf('/');
        var last = name[(slash + 1)..];
        var close = last.IndexOf(']');
        if (slash < 0 || !last.StartsWith('[') || close < 2)
            return null;
        var rest = last[(close + 1)..];
        if (!rest.Equals(".piece", StringComparison.OrdinalIgnoreCase) && !rest.Equals(".last.piece", StringComparison.OrdinalIgnoreCase))
            return null;
        return int.TryParse(last.AsSpan(1, close - 1), out var index) && index >= 0 ? (name[..slash], index) : null;
    }

    /// <summary>
    /// A reference inside the package as a part name: relative to <paramref name="baseDir"/>, or to the package root
    /// when it starts with "/". Percent-escapes are decoded and "." and ".." applied; null when the reference is empty,
    /// leaves the package or is a URL or drive path. A fragment ("#page2") is dropped.
    /// </summary>
    public static string? Resolve(string baseDir, string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
            return null;
        reference = reference.Trim();
        if (reference.IndexOf('#') is var hash and >= 0)
            reference = reference[..hash];
        try
        {
            reference = Uri.UnescapeDataString(reference).Replace('\\', '/');
        }
        catch (UriFormatException)
        {
            return null;
        }
        if (reference.Contains(':'))
            return null;
        var parts = new List<string>();
        if (!reference.StartsWith('/'))
            parts.AddRange(baseDir.Split('/', StringSplitOptions.RemoveEmptyEntries));
        foreach (var segment in reference.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
                continue;
            if (segment == "..")
            {
                if (parts.Count == 0)
                    return null;
                parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(segment);
        }
        return parts.Count == 0 ? null : string.Join('/', parts);
    }

    /// <summary>The folder of a part name ("" at the root).</summary>
    public static string DirName(string name)
    {
        var slash = name.LastIndexOf('/');
        return slash < 0 ? "" : name[..slash];
    }

    /// <summary>An XML part, or null when the package has no such part. Throws for parts that are not XML.</summary>
    public XDocument? LoadXml(string? name)
    {
        if (!Has(name))
            return null;
        var bytes = Read(name!, MaxXmlBytes)
                    ?? throw new InvalidDataException($"The XPS part {name} is larger than {MaxXmlBytes / (1024 * 1024)} MB; Filee does not read it.");
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(bytes), XmlSettings);
            return XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException($"The XPS part {name} is not valid XML. The file may be protected or damaged. {ex.Message}", ex);
        }
    }

    /// <summary>The bytes of a part; null when it is missing or larger than <paramref name="max"/>.</summary>
    public byte[]? Read(string name, long max)
    {
        IReadOnlyList<ZipArchiveEntry> entries = _entries.TryGetValue(name, out var whole) ? [whole]
            : _pieces.TryGetValue(name, out var pieces) ? pieces
            : [];
        if (entries.Count == 0 || entries.Sum(e => e.Length) > max)
            return null;
        using var copy = new MemoryStream((int)Math.Min(entries.Sum(e => e.Length), 1024 * 1024));
        var buffer = new byte[81920];
        foreach (var entry in entries)
        {
            using var stream = entry.Open();
            int count;
            while ((count = stream.Read(buffer)) > 0)
            {
                if (copy.Length + count > max)
                    return null;
                _read += count;
                if (_read > MaxTotalBytes)
                    throw new InvalidDataException($"The XPS package unpacks to more than {MaxTotalBytes / (1024 * 1024)} MB; Filee does not read it.");
                copy.Write(buffer, 0, count);
            }
        }
        return copy.ToArray();
    }
}
