// Detects Windows installer programs (.exe) by their contents: Inno Setup, NSIS, 7-Zip, ZIP and CAB self-extractors.
// Only headers and small tables are read; the program is never loaded or run.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Core.Formats;

/// <summary>The kind of a Windows installer program.</summary>
public enum InstallerKind
{
    /// <summary>Not an installer Filee recognizes.</summary>
    None,

    /// <summary>An Inno Setup installer (Inno Setup 5.5.7 through 7.2).</summary>
    Inno,

    /// <summary>A Nullsoft Scriptable Install System installer.</summary>
    Nsis,

    /// <summary>A 7-Zip self-extracting archive.</summary>
    SevenZip,

    /// <summary>A ZIP self-extracting archive.</summary>
    Zip,

    /// <summary>A cabinet self-extracting archive.</summary>
    Cab,
}

/// <summary>The offsets of an Inno Setup installer's data, read from its loader.</summary>
/// <param name="Revision">Offset table revision (1 or 2).</param>
/// <param name="Offset0">File offset of the setup-0 data (version string and header block).</param>
/// <param name="Offset1">File offset of the setup-1 data (file chunks), or 0 when the data is split over disks.</param>
/// <param name="TotalSize">Minimum expected installer size.</param>
public readonly record struct InnoOffsetTable(int Revision, long Offset0, long Offset1, long TotalSize);

/// <summary>Recognizes installer .exe files and locates the data an Inno Setup installer keeps in its loader.</summary>
public static class InstallerFormat
{
    private const long MaxHeaderBytes = 64 * 1024;
    private const long MaxResourceBytes = 64L * 1024 * 1024;
    private const long MaxOverlayProbe = 256 * 1024;
    private static readonly byte[] NsisMagic = [0xEF, 0xBE, 0xAD, 0xDE];
    private static readonly byte[] NsisName = Encoding.ASCII.GetBytes("NullsoftInst");
    private static readonly byte[] SevenZipMagic = [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];
    private static readonly byte[] ZipMagic = [0x50, 0x4B, 0x03, 0x04];
    private static readonly byte[] CabMagic = [0x4D, 0x53, 0x43, 0x46];
    private static readonly uint[] CrcTable = CreateCrcTable();

    /// <summary>Returns the installer kind of <paramref name="path"/>, or <see cref="InstallerKind.None"/>.</summary>
    public static InstallerKind Detect(string path)
    {
        if (!Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            return InstallerKind.None;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 12);
            var length = stream.Length;
            if (!TryReadPe(stream, length, out var pe))
                return InstallerKind.None;
            if (ReadInnoOffsetTable(stream, length, pe) is not null)
                return InstallerKind.Inno;
            if (pe.OverlayStart >= length)
                return InstallerKind.None;
            var overlayBytes = length - pe.OverlayStart;
            var probeLength = (int)Math.Min(overlayBytes, MaxOverlayProbe);
            var probe = new byte[probeLength];
            if (!ReadAt(stream, pe.OverlayStart, probe))
                return InstallerKind.None;
            if (ContainsNsisMagic(probe))
                return InstallerKind.Nsis;
            if (HasSevenZipHeader(probe, overlayBytes))
                return InstallerKind.SevenZip;
            if (HasCabHeader(probe, overlayBytes))
                return InstallerKind.Cab;
            if (HasZipLocalHeader(probe))
                return InstallerKind.Zip;
            return InstallerKind.None;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return InstallerKind.None;
        }
    }

    /// <summary>True when <paramref name="path"/> is a Windows installer program Filee recognizes.</summary>
    public static bool IsInstaller(string path) => Detect(path) != InstallerKind.None;

    /// <summary>
    /// Reads and validates the offset table of an Inno Setup installer, or returns null when the file is not one.
    /// </summary>
    public static InnoOffsetTable? ReadInnoOffsetTable(string path)
    {
        if (!Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            return null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 12);
            return TryReadPe(stream, stream.Length, out var pe) ? ReadInnoOffsetTable(stream, stream.Length, pe) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static InnoOffsetTable? ReadInnoOffsetTable(FileStream stream, long length, PeInfo pe)
    {
        var tableOffset = FindInnoTableOffset(stream, length, pe) ?? FindInnoTableByScan(stream, length, pe);
        return tableOffset is null ? null : ParseOffsetTable(stream, length, tableOffset.Value);
    }

    private static long? FindInnoTableOffset(FileStream stream, long length, PeInfo pe)
    {
        // Pre-5.1.5 and old loaders keep the pointer at file offset 0x30: "Inno", u32 offset, u32 ~offset.
        Span<byte> pointer = stackalloc byte[12];
        if (ReadAt(stream, 0x30, pointer) && pointer[..4].SequenceEqual("Inno"u8))
        {
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(pointer[4..]);
            var complement = BinaryPrimitives.ReadUInt32LittleEndian(pointer[8..]);
            if (offset == ~complement && offset <= length - 16)
                return offset;
        }
        // Since Inno Setup 5.1.5 the table is the RCDATA resource 11111 of the loader.
        if (TryFindResource(stream, length, pe, 10, 11111, out var fileOffset, out var size) && size >= 16)
            return fileOffset;
        return null;
    }

    private static long? FindInnoTableByScan(FileStream stream, long length, PeInfo pe)
    {
        var scanLength = (int)Math.Min(Math.Max(0, Math.Min(pe.OverlayStart, length)), 4L * 1024 * 1024);
        if (scanLength < 16)
            return null;
        var bytes = new byte[scanLength];
        if (!ReadAt(stream, 0, bytes))
            return null;
        var search = 0;
        while (search <= bytes.Length - 6)
        {
            var found = bytes.AsSpan(search).IndexOf("rDlPtS"u8);
            if (found < 0)
                break;
            var position = search + found;
            if (ParseOffsetTable(stream, length, position) is not null)
                return position;
            search = position + 6;
        }
        return null;
    }

    private static InnoOffsetTable? ParseOffsetTable(FileStream stream, long length, long offset)
    {
        if (offset < 0 || offset > length - 16)
            return null;
        Span<byte> id = stackalloc byte[16];
        if (!ReadAt(stream, offset, id) || !id[..6].SequenceEqual("rDlPtS"u8))
            return null;
        var revision = BinaryPrimitives.ReadUInt32LittleEndian(id[12..]);
        if (revision != 1 && revision != 2)
            return null;
        var size = revision == 1 ? 44 : 64;
        if (offset > length - size)
            return null;
        var table = new byte[size];
        if (!ReadAt(stream, offset, table))
            return null;
        var crcAt = size - 4;
        if (Crc32(table.AsSpan(0, crcAt)) != BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(crcAt)))
            return null;

        long offset0, offset1, totalSize;
        if (revision == 1)
        {
            totalSize = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(16));
            offset0 = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(32));
            offset1 = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(36));
        }
        else
        {
            totalSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(table.AsSpan(16));
            offset0 = (long)BinaryPrimitives.ReadUInt64LittleEndian(table.AsSpan(40));
            offset1 = (long)BinaryPrimitives.ReadUInt64LittleEndian(table.AsSpan(48));
        }
        if (totalSize < 64 || totalSize > length || offset0 < 0 || offset0 > length - 64
            || offset1 < 0 || offset1 >= length)
        {
            return null;
        }
        Span<byte> version = stackalloc byte[64];
        if (!ReadAt(stream, offset0, version) || !LooksLikeInnoVersion(version))
            return null;
        return new InnoOffsetTable((int)revision, offset0, offset1, totalSize);
    }

    private static bool LooksLikeInnoVersion(ReadOnlySpan<byte> version)
    {
        var end = version.IndexOf((byte)0);
        var text = Encoding.ASCII.GetString(end >= 0 ? version[..end] : version);
        return text.StartsWith("Inno Setup Setup Data", StringComparison.Ordinal)
               || text.StartsWith("My Inno Setup Extensions Setup Data", StringComparison.Ordinal);
    }

    private static bool ContainsNsisMagic(ReadOnlySpan<byte> bytes)
    {
        for (var i = 0; i + NsisMagic.Length + NsisName.Length <= bytes.Length; i++)
        {
            if (bytes.Slice(i, NsisMagic.Length).SequenceEqual(NsisMagic)
                && bytes.Slice(i + NsisMagic.Length, NsisName.Length).SequenceEqual(NsisName))
                return true;
        }
        return false;
    }

    private static bool HasSevenZipHeader(ReadOnlySpan<byte> probe, long overlayBytes)
    {
        var search = 0;
        while (search <= probe.Length - 32)
        {
            var found = probe[search..].IndexOf(SevenZipMagic);
            if (found < 0)
                return false;
            var pos = search + found;
            if (IsSevenZipHeader(probe, pos, overlayBytes))
                return true;
            search = pos + 1;
        }
        return false;
    }

    private static bool IsSevenZipHeader(ReadOnlySpan<byte> probe, int pos, long overlayBytes)
    {
        if (probe.Length - pos < 32 || probe[pos + 6] != 0 || probe[pos + 7] > 4)
            return false;
        var header = probe.Slice(pos, 32);
        if (Crc32(header[12..]) != BinaryPrimitives.ReadUInt32LittleEndian(header[8..]))
            return false;
        var nextOffset = BinaryPrimitives.ReadUInt64LittleEndian(header[12..]);
        var nextSize = BinaryPrimitives.ReadUInt64LittleEndian(header[20..]);
        var remaining = overlayBytes - pos - 32;
        return remaining >= 0 && nextOffset <= (ulong)remaining && nextSize > 0
               && nextSize <= (ulong)remaining && nextSize <= (ulong)remaining - nextOffset;
    }

    private static bool HasCabHeader(ReadOnlySpan<byte> probe, long overlayBytes)
    {
        var search = 0;
        while (search < probe.Length)
        {
            var found = probe[search..].IndexOf(CabMagic);
            if (found < 0)
                return false;
            var pos = search + found;
            search = pos + 4;
            if (probe.Length - pos < 36)
                return false;
            var header = probe.Slice(pos, 36);
            var cabinetSize = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
            var filesOffset = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) != 0
                || BinaryPrimitives.ReadUInt32LittleEndian(header[12..]) != 0
                || cabinetSize < 36 || cabinetSize > (ulong)(overlayBytes - pos)
                || filesOffset < 36 || filesOffset > cabinetSize
                || header[24] != 3 || header[25] != 1
                || BinaryPrimitives.ReadUInt16LittleEndian(header[26..]) == 0
                || BinaryPrimitives.ReadUInt16LittleEndian(header[28..]) == 0)
            {
                continue;
            }
            return true;
        }
        return false;
    }

    private static bool HasZipLocalHeader(ReadOnlySpan<byte> probe)
    {
        var search = 0;
        while (search < probe.Length)
        {
            var found = probe[search..].IndexOf(ZipMagic);
            if (found < 0)
                return false;
            var pos = search + found;
            search = pos + 4;
            if (probe.Length - pos < 30)
                return false;
            var header = probe.Slice(pos, 30);
            var method = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(header[26..]);
            var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(header[28..]);
            if (BinaryPrimitives.ReadUInt16LittleEndian(header[4..]) > 63
                || method is not (0 or 1 or 2 or 3 or 4 or 5 or 6 or 7 or 8 or 9 or 10 or 12 or 14 or 18 or 19 or 93 or 95 or 98)
                || nameLength == 0 || nameLength > 4096
                || probe.Length - pos - 30 < nameLength + extraLength)
            {
                continue;
            }
            return true;
        }
        return false;
    }

    private sealed record Section(uint VirtualAddress, uint VirtualSize, uint RawPointer, uint RawSize);

    private sealed class PeInfo
    {
        public long OverlayStart { get; init; }
        public uint ResourceRva { get; init; }
        public uint ResourceSize { get; init; }
        public List<Section> Sections { get; init; } = [];
    }

    private static bool TryReadPe(Stream stream, long length, out PeInfo info)
    {
        info = null!;
        Span<byte> dos = stackalloc byte[0x40];
        if (!ReadAt(stream, 0, dos) || dos[0] != 'M' || dos[1] != 'Z')
            return false;
        var peOffset = BinaryPrimitives.ReadUInt32LittleEndian(dos[0x3C..]);
        if (peOffset < 0x40 || peOffset > 1_048_576 || peOffset > length - 24)
            return false;
        Span<byte> coff = stackalloc byte[24];
        if (!ReadAt(stream, peOffset, coff) || !coff[..4].SequenceEqual("PE\0\0"u8))
            return false;
        var sectionCount = BinaryPrimitives.ReadUInt16LittleEndian(coff[6..]);
        var optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(coff[20..]);
        if (sectionCount is 0 or > 96 || optionalSize < 96 || optionalSize > 512)
            return false;
        var tableOffset = peOffset + 24 + optionalSize;
        if (tableOffset > length - sectionCount * 40L || length - tableOffset < sectionCount * 40L)
            return false;
        var optional = new byte[optionalSize];
        if (!ReadAt(stream, peOffset + 24, optional))
            return false;
        var magic = BinaryPrimitives.ReadUInt16LittleEndian(optional);
        var directoriesOffset = magic switch
        {
            0x10b => 96,
            0x20b => 112,
            _ => -1,
        };
        if (directoriesOffset < 0 || optionalSize < directoriesOffset || optionalSize < 64)
            return false;
        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(optional.AsSpan(60));
        if (headerSize > length)
            return false;
        var directoryCount = optionalSize >= directoriesOffset
            ? BinaryPrimitives.ReadUInt32LittleEndian(optional.AsSpan(directoriesOffset - 4))
            : 0;
        uint resourceRva = 0, resourceSize = 0;
        if (directoryCount >= 3 && optionalSize >= directoriesOffset + 24)
        {
            resourceRva = BinaryPrimitives.ReadUInt32LittleEndian(optional.AsSpan(directoriesOffset + 16));
            resourceSize = BinaryPrimitives.ReadUInt32LittleEndian(optional.AsSpan(directoriesOffset + 20));
        }

        var table = new byte[sectionCount * 40];
        if (!ReadAt(stream, tableOffset, table))
            return false;
        var sections = new List<Section>(sectionCount);
        long overlay = headerSize;
        for (var i = 0; i < sectionCount; i++)
        {
            var row = table.AsSpan(i * 40, 40);
            var section = new Section(
                BinaryPrimitives.ReadUInt32LittleEndian(row[12..]),
                BinaryPrimitives.ReadUInt32LittleEndian(row[8..]),
                BinaryPrimitives.ReadUInt32LittleEndian(row[20..]),
                BinaryPrimitives.ReadUInt32LittleEndian(row[16..]));
            sections.Add(section);
            if (section.RawPointer > 0 && section.RawSize > 0)
            {
                var end = (long)section.RawPointer + section.RawSize;
                if (end > length)
                    return false;
                overlay = Math.Max(overlay, end);
            }
        }
        if (overlay > length)
            return false;
        info = new PeInfo
        {
            OverlayStart = overlay,
            ResourceRva = resourceRva,
            ResourceSize = resourceSize,
            Sections = sections,
        };
        return true;
    }

    private static bool TryFindResource(Stream stream, long length, PeInfo pe, uint typeId, uint nameId,
        out long fileOffset, out int size)
    {
        fileOffset = 0;
        size = 0;
        if (pe.ResourceRva == 0 || pe.ResourceSize < 16 || !TryMapRva(pe, pe.ResourceRva, out var root))
            return false;
        var resourceSize = (long)Math.Min(pe.ResourceSize, MaxResourceBytes);
        if (root > length - 16 || resourceSize > length - root)
            resourceSize = length - root;
        if (resourceSize < 16)
            return false;
        var end = root + resourceSize;
        if (!FindIdEntry(stream, root, end, 0, typeId, out var typeData) || (typeData & 0x8000_0000) == 0)
            return false;
        var names = typeData & 0x7FFF_FFFF;
        if (!FindIdEntry(stream, root, end, names, nameId, out var nameData) || (nameData & 0x8000_0000) == 0)
            return false;
        var languages = nameData & 0x7FFF_FFFF;
        if (!FindFirstEntry(stream, root, end, languages, out var dataEntry) || (dataEntry & 0x8000_0000) != 0)
            return false;
        if (root + dataEntry > end - 16)
            return false;
        Span<byte> data = stackalloc byte[16];
        if (!ReadAt(stream, root + dataEntry, data))
            return false;
        var rva = BinaryPrimitives.ReadUInt32LittleEndian(data);
        var dataSize = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        if (dataSize is < 16 or > 4096 || !TryMapRva(pe, rva, out fileOffset) || fileOffset > length - dataSize)
            return false;
        size = (int)dataSize;
        return true;
    }

    private static bool FindIdEntry(Stream stream, long root, long end, uint directoryOffset, uint id, out uint value)
    {
        value = 0;
        var at = root + directoryOffset;
        if (at < root || at > end - 16)
            return false;
        Span<byte> header = stackalloc byte[16];
        if (!ReadAt(stream, at, header))
            return false;
        var named = BinaryPrimitives.ReadUInt16LittleEndian(header[12..]);
        var numbered = BinaryPrimitives.ReadUInt16LittleEndian(header[14..]);
        var count = (long)named + numbered;
        if (count > 65_536 || at + 16 + count * 8 > end)
            return false;
        Span<byte> entry = stackalloc byte[8];
        for (var i = 0; i < count; i++)
        {
            if (!ReadAt(stream, at + 16 + i * 8, entry))
                return false;
            var name = BinaryPrimitives.ReadUInt32LittleEndian(entry);
            if ((name & 0x8000_0000) == 0 && name == id)
            {
                value = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
                return true;
            }
        }
        return false;
    }

    private static bool FindFirstEntry(Stream stream, long root, long end, uint directoryOffset, out uint value)
    {
        value = 0;
        var at = root + directoryOffset;
        if (at < root || at > end - 16)
            return false;
        Span<byte> header = stackalloc byte[16];
        if (!ReadAt(stream, at, header))
            return false;
        var count = (long)BinaryPrimitives.ReadUInt16LittleEndian(header[12..])
                    + BinaryPrimitives.ReadUInt16LittleEndian(header[14..]);
        if (count is 0 or > 65_536 || at + 16 + count * 8 > end)
            return false;
        Span<byte> entry = stackalloc byte[8];
        if (!ReadAt(stream, at + 16, entry))
            return false;
        value = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
        return true;
    }

    private static bool TryMapRva(PeInfo pe, uint rva, out long fileOffset)
    {
        foreach (var section in pe.Sections)
        {
            var span = Math.Max(section.VirtualSize, section.RawSize);
            if (rva < section.VirtualAddress || rva - section.VirtualAddress >= span)
                continue;
            var delta = rva - section.VirtualAddress;
            if (delta >= section.RawSize)
                break;
            fileOffset = (long)section.RawPointer + delta;
            return fileOffset >= 0;
        }
        fileOffset = 0;
        return false;
    }

    private static bool ReadAt(Stream stream, long offset, Span<byte> buffer)
    {
        if (offset < 0 || offset > stream.Length - buffer.Length)
            return false;
        stream.Position = offset;
        return stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) == buffer.Length;
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
            table[i] = value;
        }
        return table;
    }
}
