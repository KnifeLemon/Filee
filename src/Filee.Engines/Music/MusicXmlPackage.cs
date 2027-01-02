// MusicXML file and compressed MXL package loading, validation and rootfile extraction.
//
// Compressed packages are read only through META-INF/container.xml; duplicate, unsafe or escaping paths,
// ambiguous rootfiles and damaged ZIPs are refused. XML is parsed with bounded decompression and element
// counts, ignoring DTDs without fetching external entities.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Music;

internal static class MusicXmlPackage
{
    private static readonly HashSet<string> MusicXmlRoots = new(StringComparer.Ordinal) { "score-partwise", "score-timewise", "opus" };

    public static XDocument LoadMusicXml(string path, MusicXmlLimits limits, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var info = new FileInfo(path);
        if (info.Length > limits.MaxXmlBytes)
            throw new Filee.Core.Conversion.ConversionRefusedException("error.document_too_large", $"{info.Name}: over {BoundedXml.Size(limits.MaxXmlBytes)}");
        try
        {
            return BoundedXml.File(path, LoadOptions.None, DtdProcessing.Ignore, limits.MaxElements, MusicXmlToMidi.TooLargeKey);
        }
        catch (Filee.Core.Conversion.ConversionRefusedException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException or NotSupportedException)
        {
            throw MusicXmlToMidi.Invalid($"MusicXML couldn't be read: {ex.Message}");
        }
    }

    /// <summary>Reads and validates an uncompressed MusicXML file, returning its original bytes.</summary>
    public static byte[] ReadMusicXmlBytes(string path, MusicXmlLimits limits, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var info = new FileInfo(path);
        if (info.Length > limits.MaxXmlBytes)
            throw new Filee.Core.Conversion.ConversionRefusedException("error.document_too_large", $"{info.Name}: over {BoundedXml.Size(limits.MaxXmlBytes)}");
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw MusicXmlToMidi.Invalid($"MusicXML couldn't be read: {ex.Message}");
        }
        ValidateMusicXmlBytes(bytes, Path.GetFileName(path), limits);
        return bytes;
    }

    /// <summary>Reads an MXL rootfile as original bytes, validating the package and the MusicXML root element.</summary>
    public static byte[] ExtractMxlRootfile(string path, MusicXmlLimits limits, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var info = new FileInfo(path);
        if (info.Length > limits.MaxXmlBytes)
            throw new Filee.Core.Conversion.ConversionRefusedException("error.document_too_large", $"{info.Name}: over {BoundedXml.Size(limits.MaxXmlBytes)}");

        try
        {
            CheckZipEntryCountBeforeAllocation(path, limits, ct);
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: false);
            var entries = ReadEntries(archive, limits, ct);
            if (!entries.TryGetValue("META-INF/container.xml", out var containerEntry))
                throw MusicXmlToMidi.Invalid("META-INF/container.xml is missing");
            var xml = new BoundedXml(limits.MaxXmlBytes, BoundedXml.MaxPackageBytes, limits.MaxElements, MusicXmlToMidi.TooLargeKey);
            var container = LoadXmlEntry(containerEntry, xml);
            var rootPath = FindRootfile(container);
            if (!entries.TryGetValue(rootPath, out var rootEntry))
                throw MusicXmlToMidi.Invalid($"rootfile '{rootPath}' is missing");
            var bytes = ReadXmlEntryBytes(rootEntry, xml, limits, ct);
            ValidateMusicXmlBytes(bytes, rootPath, limits);
            return bytes;
        }
        catch (Filee.Core.Conversion.ConversionRefusedException)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or IOException or NotSupportedException)
        {
            throw MusicXmlToMidi.Invalid($"compressed MusicXML package is damaged: {ex.Message}");
        }
    }

    public static XDocument LoadMxl(string path, MusicXmlLimits limits, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var info = new FileInfo(path);
        if (info.Length > limits.MaxXmlBytes)
            throw new Filee.Core.Conversion.ConversionRefusedException("error.document_too_large", $"{info.Name}: over {BoundedXml.Size(limits.MaxXmlBytes)}");

        try
        {
            CheckZipEntryCountBeforeAllocation(path, limits, ct);
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: false);
            var entries = ReadEntries(archive, limits, ct);
            if (!entries.TryGetValue("META-INF/container.xml", out var containerEntry))
                throw MusicXmlToMidi.Invalid("META-INF/container.xml is missing");
            var xml = new BoundedXml(limits.MaxXmlBytes, BoundedXml.MaxPackageBytes, limits.MaxElements, MusicXmlToMidi.TooLargeKey);
            var container = LoadXmlEntry(containerEntry, xml);
            var rootPath = FindRootfile(container);
            if (!entries.TryGetValue(rootPath, out var rootEntry))
                throw MusicXmlToMidi.Invalid($"rootfile '{rootPath}' is missing");
            return LoadXmlEntry(rootEntry, xml);
        }
        catch (Filee.Core.Conversion.ConversionRefusedException)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or IOException or NotSupportedException)
        {
            throw MusicXmlToMidi.Invalid($"compressed MusicXML package is damaged: {ex.Message}");
        }
    }

    private static void ValidateMusicXmlBytes(byte[] bytes, string name, MusicXmlLimits limits)
    {
        XDocument document;
        try
        {
            document = BoundedXml.Bytes(bytes, name, LoadOptions.None, DtdProcessing.Ignore, limits.MaxElements, MusicXmlToMidi.TooLargeKey);
        }
        catch (Filee.Core.Conversion.ConversionRefusedException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlException or NotSupportedException)
        {
            throw MusicXmlToMidi.Invalid($"MusicXML couldn't be read: {ex.Message}");
        }
        if (document.Root is not { } root || !MusicXmlRoots.Contains(root.Name.LocalName))
            throw MusicXmlToMidi.Invalid($"root element is <{document.Root?.Name.LocalName}>, not MusicXML");
    }

    private static Dictionary<string, ZipArchiveEntry> ReadEntries(ZipArchive archive, MusicXmlLimits limits, CancellationToken ct)
    {
        if (archive.Entries.Count > limits.MaxZipEntries)
            throw MusicXmlToMidi.TooLarge($"over {limits.MaxZipEntries} ZIP entries");
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var name = entry.FullName;
            ValidateZipPath(name);
            if (!entries.TryAdd(name, entry))
                throw MusicXmlToMidi.Invalid($"duplicate ZIP entry '{name}'");
        }
        return entries;
    }

    private static void CheckZipEntryCountBeforeAllocation(string path, MusicXmlLimits limits, CancellationToken ct)
    {
        var info = new FileInfo(path);
        if (info.Length < 22)
            return;
        const int EocdSize = 22;
        var tailLength = (int)Math.Min(info.Length, EocdSize + ushort.MaxValue);
        var tail = new byte[tailLength];
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        file.Seek(info.Length - tailLength, SeekOrigin.Begin);
        var read = 0;
        while (read < tail.Length)
        {
            ct.ThrowIfCancellationRequested();
            var n = file.Read(tail, read, tail.Length - read);
            if (n <= 0)
                return;
            read += n;
        }

        for (var i = tail.Length - EocdSize; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i, 4)) != 0x06054b50)
                continue;
            var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20, 2));
            if (i + EocdSize + commentLength != tail.Length)
                continue;
            var entries = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 10, 2));
            if (entries != ushort.MaxValue)
            {
                if (entries > limits.MaxZipEntries)
                    throw MusicXmlToMidi.TooLarge($"over {limits.MaxZipEntries} ZIP entries");
                return;
            }
            if (i < 20 || BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i - 20, 4)) != 0x07064b50)
                return;
            var recordOffset = BinaryPrimitives.ReadUInt64LittleEndian(tail.AsSpan(i - 12, 8));
            if (file.Length < 56 || recordOffset > (ulong)(file.Length - 56))
                return;
            file.Position = (long)recordOffset;
            Span<byte> record = stackalloc byte[56];
            var got = 0;
            while (got < record.Length)
            {
                ct.ThrowIfCancellationRequested();
                var n = file.Read(record[got..]);
                if (n <= 0)
                    return;
                got += n;
            }
            if (BinaryPrimitives.ReadUInt32LittleEndian(record) != 0x06064b50)
                return;
            var totalEntries = BinaryPrimitives.ReadUInt64LittleEndian(record[32..]);
            if (totalEntries > (ulong)limits.MaxZipEntries)
                throw MusicXmlToMidi.TooLarge($"over {limits.MaxZipEntries} ZIP entries");
            return;
        }
    }

    private static XDocument LoadXmlEntry(ZipArchiveEntry entry, BoundedXml xml)
    {
        try
        {
            return xml.Load(entry, LoadOptions.None, DtdProcessing.Ignore);
        }
        catch (Filee.Core.Conversion.ConversionRefusedException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException or IOException or NotSupportedException)
        {
            throw MusicXmlToMidi.Invalid($"'{entry.FullName}' couldn't be read: {ex.Message}");
        }
    }

    private static byte[] ReadXmlEntryBytes(ZipArchiveEntry entry, BoundedXml xml, MusicXmlLimits limits, CancellationToken ct)
    {
        try
        {
            return xml.ReadBytes(entry, limits.MaxXmlBytes, ct);
        }
        catch (Filee.Core.Conversion.ConversionRefusedException)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException)
        {
            throw MusicXmlToMidi.Invalid($"'{entry.FullName}' couldn't be read: {ex.Message}");
        }
    }

    private static void ValidateZipPath(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 1024 || name[0] == '/' || name.Contains('\\') || name.Contains('\0') || name.Contains(':'))
            throw MusicXmlToMidi.Invalid("ZIP entry has an unsafe path");
        var parts = name.Split('/');
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part is "." or "..")
                throw MusicXmlToMidi.Invalid($"ZIP entry path '{name}' goes outside the package");
            if (part.Length == 0 && i != parts.Length - 1)
                throw MusicXmlToMidi.Invalid($"ZIP entry path '{name}' has an empty segment");
            if (part.Length == 0 && i == parts.Length - 1 && name.Length == 1)
                throw MusicXmlToMidi.Invalid("ZIP entry has an empty path");
        }
    }

    private static string FindRootfile(XDocument container)
    {
        if (container.Root?.Name.LocalName != "container")
            throw MusicXmlToMidi.Invalid("container.xml doesn't have a <container> root");
        var rootfiles = container.Root.Elements().Where(e => e.Name.LocalName == "rootfiles").ToList();
        if (rootfiles.Count != 1)
            throw MusicXmlToMidi.Invalid("container.xml must have one <rootfiles> element");
        var files = rootfiles[0].Elements().Where(e => e.Name.LocalName == "rootfile").ToList();
        if (files.Count == 0)
            throw MusicXmlToMidi.Invalid("container.xml lists no rootfile");

        static bool IsMusicXml(XElement rootfile)
        {
            var mediaType = rootfile.Attribute("media-type")?.Value.Trim();
            return string.IsNullOrEmpty(mediaType)
                || mediaType.Equals("application/vnd.recordare.musicxml+xml", StringComparison.OrdinalIgnoreCase)
                || mediaType.Equals("application/vnd.recordare.musicxml", StringComparison.OrdinalIgnoreCase);
        }

        if (!IsMusicXml(files[0]))
            throw MusicXmlToMidi.Invalid("the first rootfile isn't MusicXML");
        if (files.Count(f => IsMusicXml(f)) != 1)
            throw MusicXmlToMidi.Invalid("container.xml has ambiguous MusicXML rootfiles");

        var path = files[0].Attribute("full-path")?.Value;
        if (string.IsNullOrWhiteSpace(path))
            throw MusicXmlToMidi.Invalid("rootfile has no full-path");
        ValidateZipPath(path);
        if (path.EndsWith('/'))
            throw MusicXmlToMidi.Invalid("rootfile path names a folder");
        return path;
    }
}
