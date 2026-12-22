// Builds synthetic OLE compound files, uncompressed CAB archives, and Windows Installer (.msi) packages in code for
// MsiTests without WiX, Windows Installer or checked-in binary fixtures.

using System.Buffers.Binary;
using System.Text;
using Filee.Engines.Archives;

namespace Filee.Engines.Tests;

internal static class MsiBuilder
{
    private const string StreamAlphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz._";

    private const int SectorSize = 512;
    private const int MiniSectorSize = 64;
    private const int MiniStreamCutoff = 4096;
    private const uint EndOfChain = 0xFFFFFFFE;
    private const uint FreeSector = 0xFFFFFFFF;
    private const uint FatSectorMark = 0xFFFFFFFD;
    private const uint NoStream = 0xFFFFFFFF;

    // Standard MSI persistent column type masks.
    private const int ColString = 0x0D00;
    private const int ColInt16 = 0x0502;
    private const int ColInt32 = 0x0104;

    /// <summary>Encodes an MSI stream name with 6-bit symbol packing (and leading 0x4840 for tables).</summary>
    public static string EncodeStreamName(string name, bool isTable)
    {
        var sb = new StringBuilder();
        if (isTable)
            sb.Append('\u4840');

        var i = 0;
        while (i < name.Length)
        {
            var a = StreamAlphabet.IndexOf(name[i]);
            if (a < 0)
            {
                sb.Append(name[i]);
                i++;
                continue;
            }
            if (i + 1 < name.Length && StreamAlphabet.IndexOf(name[i + 1]) is >= 0 and var b)
            {
                sb.Append((char)(0x3800 + a + (b << 6)));
                i += 2;
            }
            else
            {
                sb.Append((char)(0x4800 + a));
                i++;
            }
        }
        return sb.ToString();
    }

    /// <summary>Writes a valid uncompressed (store, typeCompress = 0) Microsoft CAB archive.</summary>
    public static byte[] BuildCab(params (string Name, byte[] Data)[] files)
    {
        const int maxChunk = 32768;
        using var payload = new MemoryStream();
        var fileOffsets = new uint[files.Length];
        for (var i = 0; i < files.Length; i++)
        {
            fileOffsets[i] = (uint)payload.Length;
            payload.Write(files[i].Data);
        }
        var allPayload = payload.ToArray();

        using var cfFiles = new MemoryStream();
        Span<byte> entry = stackalloc byte[16];
        for (var i = 0; i < files.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(entry, (uint)files[i].Data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], fileOffsets[i]);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[8..], 0);      // iFolder
            BinaryPrimitives.WriteUInt16LittleEndian(entry[10..], 0x5821); // 2024-01-01
            BinaryPrimitives.WriteUInt16LittleEndian(entry[12..], 0);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[14..], 0x20);  // archive attribute
            cfFiles.Write(entry);
            cfFiles.Write(Encoding.UTF8.GetBytes(files[i].Name));
            cfFiles.WriteByte(0);
        }
        var filesBytes = cfFiles.ToArray();

        using var cfData = new MemoryStream();
        ushort dataBlocks = 0;
        if (allPayload.Length == 0)
        {
            Span<byte> block = stackalloc byte[8];
            cfData.Write(block);
            dataBlocks = 1;
        }
        else
        {
            Span<byte> block = stackalloc byte[8];
            for (var pos = 0; pos < allPayload.Length; pos += maxChunk)
            {
                var len = Math.Min(maxChunk, allPayload.Length - pos);
                BinaryPrimitives.WriteUInt32LittleEndian(block, 0); // checksum 0 = unchecked
                BinaryPrimitives.WriteUInt16LittleEndian(block[4..], (ushort)len);
                BinaryPrimitives.WriteUInt16LittleEndian(block[6..], (ushort)len);
                cfData.Write(block);
                cfData.Write(allPayload, pos, len);
                dataBlocks++;
            }
        }
        var dataBytes = cfData.ToArray();

        const uint coffFiles = 36 + 8;
        var coffCabStart = coffFiles + (uint)filesBytes.Length;
        var totalSize = coffCabStart + (uint)dataBytes.Length;

        var cab = new byte[totalSize];
        "MSCF"u8.CopyTo(cab);
        BinaryPrimitives.WriteUInt32LittleEndian(cab.AsSpan(8), totalSize);
        BinaryPrimitives.WriteUInt32LittleEndian(cab.AsSpan(16), coffFiles);
        cab[24] = 3; // versionMinor
        cab[25] = 1; // versionMajor
        BinaryPrimitives.WriteUInt16LittleEndian(cab.AsSpan(26), 1); // cFolders
        BinaryPrimitives.WriteUInt16LittleEndian(cab.AsSpan(28), (ushort)files.Length);

        // CFFOLDER at offset 36
        BinaryPrimitives.WriteUInt32LittleEndian(cab.AsSpan(36), coffCabStart);
        BinaryPrimitives.WriteUInt16LittleEndian(cab.AsSpan(40), dataBlocks);
        BinaryPrimitives.WriteUInt16LittleEndian(cab.AsSpan(42), 0); // typeCompress = NONE

        filesBytes.CopyTo(cab, (int)coffFiles);
        dataBytes.CopyTo(cab, (int)coffCabStart);
        return cab;
    }

    /// <summary>Writes a multi-stream CFB v3 file with streams directly under Root Entry.</summary>
    public static void WriteCompoundFile(string path, IReadOnlyList<(string Name, byte[] Data)> streams)
    {
        var fileBytes = BuildCompoundFileBytes(streams);
        File.WriteAllBytes(path, fileBytes);
    }

    /// <summary>Builds a multi-stream CFB v3 byte array (supports both mini-streams and regular streams).</summary>
    public static byte[] BuildCompoundFileBytes(IReadOnlyList<(string Name, byte[] Data)> streams)
    {
        var fatEntries = new List<uint>();
        var sectorData = new List<byte[]>();

        uint AllocateChain(byte[] data)
        {
            if (data.Length == 0)
                return EndOfChain;
            var count = (data.Length + SectorSize - 1) / SectorSize;
            var first = (uint)sectorData.Count;
            for (var i = 0; i < count; i++)
            {
                var sector = new byte[SectorSize];
                var len = Math.Min(SectorSize, data.Length - i * SectorSize);
                Array.Copy(data, i * SectorSize, sector, 0, len);
                sectorData.Add(sector);
                fatEntries.Add(i + 1 < count ? (uint)(sectorData.Count) : EndOfChain);
            }
            return first;
        }

        // Pack all streams smaller than MiniStreamCutoff into the root mini-stream.
        var miniStream = new MemoryStream();
        var miniFatEntries = new List<uint>();
        var streamInfo = new (string Name, uint Start, int Size)[streams.Count];

        for (var i = 0; i < streams.Count; i++)
        {
            var (name, data) = streams[i];
            if (data.Length == 0)
            {
                streamInfo[i] = (name, EndOfChain, 0);
            }
            else if (data.Length < MiniStreamCutoff)
            {
                var miniStart = (uint)miniFatEntries.Count;
                var miniCount = (data.Length + MiniSectorSize - 1) / MiniSectorSize;
                miniStream.Write(data);
                var pad = miniCount * MiniSectorSize - data.Length;
                if (pad > 0)
                    miniStream.Write(new byte[pad]);
                for (var m = 0; m < miniCount; m++)
                    miniFatEntries.Add(m + 1 < miniCount ? miniStart + (uint)m + 1 : EndOfChain);
                streamInfo[i] = (name, miniStart, data.Length);
            }
            else
            {
                var start = AllocateChain(data);
                streamInfo[i] = (name, start, data.Length);
            }
        }

        var miniBytes = miniStream.ToArray();
        var miniStreamStart = miniBytes.Length > 0 ? AllocateChain(miniBytes) : EndOfChain;

        var firstMiniFatSector = EndOfChain;
        uint miniFatSectorCount = 0;
        if (miniFatEntries.Count > 0)
        {
            var entriesPerSector = SectorSize / 4;
            var paddedCount = ((miniFatEntries.Count + entriesPerSector - 1) / entriesPerSector) * entriesPerSector;
            var miniFatBytes = new byte[paddedCount * 4];
            for (var i = 0; i < paddedCount; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(miniFatBytes.AsSpan(i * 4), i < miniFatEntries.Count ? miniFatEntries[i] : FreeSector);
            firstMiniFatSector = AllocateChain(miniFatBytes);
            miniFatSectorCount = (uint)(paddedCount / entriesPerSector);
        }

        // Build directory sectors: Entry 0 = Root Entry, Entries 1..N = root streams linked as a balanced BST.
        var totalEntries = 1 + streamInfo.Length;
        var dirSectors = (totalEntries + 3) / 4;
        var dirBytes = new byte[dirSectors * SectorSize];

        var rootChild = streamInfo.Length > 0 ? BuildBalancedTree(dirBytes, streamInfo, 0, streamInfo.Length - 1) : NoStream;
        WriteDirectoryEntry(dirBytes.AsSpan(0, 128), "Root Entry", type: 5, left: NoStream, right: NoStream, child: rootChild, start: miniStreamStart, size: miniBytes.Length);
        var firstDirSector = AllocateChain(dirBytes);

        // Allocate FAT sectors (handles up to 109 FAT sectors = ~7 MB of FAT, plenty for tests).
        var fatSectorsNeeded = 1;
        while (fatSectorsNeeded * (SectorSize / 4) < fatEntries.Count + fatSectorsNeeded)
            fatSectorsNeeded++;
        var firstFatSector = (uint)sectorData.Count;
        for (var i = 0; i < fatSectorsNeeded; i++)
            fatEntries.Add(FatSectorMark);

        var fatTotalSlots = fatSectorsNeeded * (SectorSize / 4);
        for (var s = 0; s < fatSectorsNeeded; s++)
        {
            var sector = new byte[SectorSize];
            for (var j = 0; j < SectorSize / 4; j++)
            {
                var idx = s * (SectorSize / 4) + j;
                BinaryPrimitives.WriteUInt32LittleEndian(sector.AsSpan(j * 4), idx < fatEntries.Count ? fatEntries[idx] : FreeSector);
            }
            sectorData.Add(sector);
        }

        var header = new byte[SectorSize];
        new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(header, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(24), 0x003E);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(26), 0x0003); // v3
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(28), 0xFFFE); // little-endian
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(30), 9);      // 512-byte sectors
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(32), 6);      // 64-byte mini sectors
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(44), (uint)fatSectorsNeeded);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(48), firstDirSector);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(56), MiniStreamCutoff);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(60), firstMiniFatSector);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(64), miniFatSectorCount);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(68), EndOfChain);
        for (var i = 0; i < 109; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(76 + i * 4), i < fatSectorsNeeded ? firstFatSector + (uint)i : FreeSector);

        using var output = new MemoryStream(SectorSize * (1 + sectorData.Count));
        output.Write(header);
        foreach (var sector in sectorData)
            output.Write(sector);
        return output.ToArray();
    }

    private static uint BuildBalancedTree(byte[] dirBytes, (string Name, uint Start, int Size)[] items, int lo, int hi)
    {
        if (lo > hi)
            return NoStream;
        var mid = lo + (hi - lo) / 2;
        var left = BuildBalancedTree(dirBytes, items, lo, mid - 1);
        var right = BuildBalancedTree(dirBytes, items, mid + 1, hi);
        var entryIndex = (uint)(mid + 1);
        var (name, start, size) = items[mid];
        WriteDirectoryEntry(dirBytes.AsSpan((int)entryIndex * 128, 128), name, type: 2, left: left, right: right, child: NoStream, start: start, size: size);
        return entryIndex;
    }

    private static void WriteDirectoryEntry(Span<byte> entry, string name, byte type, uint left, uint right, uint child, uint start, int size)
    {
        if (name.Length > 0)
        {
            Encoding.Unicode.GetBytes(name).CopyTo(entry);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[64..], (ushort)((name.Length + 1) * 2));
        }
        entry[66] = type;
        entry[67] = 1; // black
        BinaryPrimitives.WriteUInt32LittleEndian(entry[68..], left);
        BinaryPrimitives.WriteUInt32LittleEndian(entry[72..], right);
        BinaryPrimitives.WriteUInt32LittleEndian(entry[76..], child);
        BinaryPrimitives.WriteUInt32LittleEndian(entry[116..], start);
        BinaryPrimitives.WriteUInt32LittleEndian(entry[120..], (uint)size);
    }

    /// <summary>Builds a complete synthetic .msi package file on disk.</summary>
    public static void WriteMsi(
        string path,
        IReadOnlyList<MsiDirectoryRow>? directories = null,
        IReadOnlyList<MsiComponentRow>? components = null,
        IReadOnlyList<MsiFileRow>? files = null,
        IReadOnlyList<MsiMediaRow>? media = null,
        IReadOnlyList<(string Name, byte[] CabBytes)>? embeddedCabs = null,
        bool longStringRefs = false,
        int codePage = 65001)
    {
        var refSize = longStringRefs ? 3 : 2;
        var pool = new StringPoolWriter(codePage, longStringRefs);
        var columns = new List<(string Table, int Number, string Name, int Type)>();
        var streams = new List<(string Name, byte[] Data)>();

        void AddCol(string table, int num, string name, int type) => columns.Add((table, num, name, type));

        if (directories is not null)
        {
            AddCol("Directory", 1, "Directory", ColString | 0x2000 | 72);
            AddCol("Directory", 2, "Directory_Parent", ColString | 0x1000 | 72);
            AddCol("Directory", 3, "DefaultDir", ColString | 255);
            streams.Add((EncodeStreamName("Directory", isTable: true), BuildTable(refSize,
            [
                (ColString, directories.Select(r => (object?)pool.Intern(r.Directory)).ToArray()),
                (ColString, directories.Select(r => (object?)pool.InternNullable(r.Parent)).ToArray()),
                (ColString, directories.Select(r => (object?)pool.Intern(r.DefaultDir)).ToArray()),
            ])));
        }

        if (components is not null)
        {
            AddCol("Component", 1, "Component", ColString | 0x2000 | 72);
            AddCol("Component", 2, "Directory_", ColString | 72);
            streams.Add((EncodeStreamName("Component", isTable: true), BuildTable(refSize,
            [
                (ColString, components.Select(r => (object?)pool.Intern(r.Component)).ToArray()),
                (ColString, components.Select(r => (object?)pool.Intern(r.Directory)).ToArray()),
            ])));
        }

        if (files is not null)
        {
            AddCol("File", 1, "File", ColString | 0x2000 | 72);
            AddCol("File", 2, "Component_", ColString | 72);
            AddCol("File", 3, "FileName", ColString | 255);
            AddCol("File", 4, "FileSize", ColInt32);
            AddCol("File", 5, "Sequence", ColInt16);
            streams.Add((EncodeStreamName("File", isTable: true), BuildTable(refSize,
            [
                (ColString, files.Select(r => (object?)pool.Intern(r.FileKey)).ToArray()),
                (ColString, files.Select(r => (object?)pool.Intern(r.Component)).ToArray()),
                (ColString, files.Select(r => (object?)pool.Intern(r.FileName)).ToArray()),
                (ColInt32, files.Select(r => (object?)r.FileSize).ToArray()),
                (ColInt16, files.Select(r => (object?)r.Sequence).ToArray()),
            ])));
        }

        if (media is not null)
        {
            AddCol("Media", 1, "DiskId", ColInt16 | 0x2000);
            AddCol("Media", 2, "LastSequence", ColInt16);
            AddCol("Media", 3, "Cabinet", ColString | 0x1000 | 255);
            streams.Add((EncodeStreamName("Media", isTable: true), BuildTable(refSize,
            [
                (ColInt16, media.Select(r => (object?)r.DiskId).ToArray()),
                (ColInt16, media.Select(r => (object?)r.LastSequence).ToArray()),
                (ColString, media.Select(r => (object?)pool.InternNullable(r.Cabinet)).ToArray()),
            ])));
        }

        // Write _Columns (Table, Number, Name, Type) column-major.
        var colStream = BuildTable(refSize,
        [
            (ColString, columns.Select(c => (object?)pool.Intern(c.Table)).ToArray()),
            (ColInt16, columns.Select(c => (object?)c.Number).ToArray()),
            (ColString, columns.Select(c => (object?)pool.Intern(c.Name)).ToArray()),
            (ColInt16, columns.Select(c => (object?)c.Type).ToArray()),
        ]);
        streams.Add((EncodeStreamName("_Columns", isTable: true), colStream));

        var (poolBytes, dataBytes) = pool.Build();
        streams.Add((EncodeStreamName("_StringPool", isTable: true), poolBytes));
        streams.Add((EncodeStreamName("_StringData", isTable: true), dataBytes));

        if (embeddedCabs is not null)
        {
            foreach (var (cabName, cabBytes) in embeddedCabs)
                streams.Add((EncodeStreamName(cabName, isTable: false), cabBytes));
        }

        WriteCompoundFile(path, streams);
    }

    private static byte[] BuildTable(int refSize, (int Type, object?[] Values)[] columns)
    {
        using var ms = new MemoryStream();
        Span<byte> buf = stackalloc byte[4];
        foreach (var (type, values) in columns)
        {
            foreach (var value in values)
            {
                if (type == ColString)
                {
                    var id = value is int v ? v : 0;
                    if (refSize == 3)
                    {
                        ms.WriteByte((byte)(id & 0xFF));
                        ms.WriteByte((byte)((id >> 8) & 0xFF));
                        ms.WriteByte((byte)((id >> 16) & 0xFF));
                    }
                    else
                    {
                        BinaryPrimitives.WriteUInt16LittleEndian(buf, (ushort)id);
                        ms.Write(buf[..2]);
                    }
                }
                else if (type == ColInt32)
                {
                    var raw = value is int v ? unchecked((uint)v ^ 0x8000_0000u) : 0u;
                    BinaryPrimitives.WriteUInt32LittleEndian(buf, raw);
                    ms.Write(buf[..4]);
                }
                else
                {
                    var raw = value is int v ? (ushort)(v + 0x8000) : (ushort)0;
                    BinaryPrimitives.WriteUInt16LittleEndian(buf, raw);
                    ms.Write(buf[..2]);
                }
            }
        }
        return ms.ToArray();
    }

    private sealed class StringPoolWriter(int codePage, bool longStringRefs)
    {
        private readonly Dictionary<string, int> _ids = new(StringComparer.Ordinal);
        private readonly List<byte[]> _entries = [];

        public int Intern(string value)
        {
            if (_ids.TryGetValue(value, out var id))
                return id;
            id = _entries.Count + 1;
            _ids[value] = id;
            _entries.Add(Encoding.UTF8.GetBytes(value));
            return id;
        }

        public int? InternNullable(string? value) => string.IsNullOrEmpty(value) ? null : Intern(value);

        public (byte[] Pool, byte[] Data) Build()
        {
            using var pool = new MemoryStream();
            using var data = new MemoryStream();
            Span<byte> buf = stackalloc byte[4];
            var header = (uint)(codePage & 0xFFFF) | (longStringRefs ? 0x8000_0000u : 0u);
            BinaryPrimitives.WriteUInt32LittleEndian(buf, header);
            pool.Write(buf);

            foreach (var bytes in _entries)
            {
                if (bytes.Length <= 0xFFFF)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(buf, (ushort)bytes.Length);
                    BinaryPrimitives.WriteUInt16LittleEndian(buf[2..], 1);
                    pool.Write(buf);
                }
                else
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(buf, 0);
                    BinaryPrimitives.WriteUInt16LittleEndian(buf[2..], 1);
                    pool.Write(buf);
                    BinaryPrimitives.WriteUInt32LittleEndian(buf, (uint)bytes.Length);
                    pool.Write(buf);
                }
                data.Write(bytes);
            }
            return (pool.ToArray(), data.ToArray());
        }
    }
}
