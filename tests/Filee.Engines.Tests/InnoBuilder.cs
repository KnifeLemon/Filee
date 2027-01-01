// Builds synthetic Inno Setup installers in code for the installer extraction tests: a minimal PE loader with the
// Inno offset table (old pointer layout), a stored setup-0 header and file-location block, and stored setup-1 chunks.
// No real installer or third-party binary is embedded.

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Filee.Engines.Tests;

internal sealed class InnoBuilder
{
    public string Version { get; set; } = "6.7.0";
    public bool Encrypted { get; set; }
    public bool EncryptedChunk { get; set; }
    public bool CorruptChecksum { get; set; }
    public bool InvalidHeaderBlockCrc { get; set; }
    public List<InnoEntry> Entries { get; } = [];

    public sealed record InnoEntry(string DestName, byte[] Data, bool CallOptimized = false, bool External = false,
        string SourceName = "");

    public InnoBuilder Add(string destName, byte[] data, bool callOptimized = false)
    {
        Entries.Add(new InnoEntry(destName, data, callOptimized));
        return this;
    }

    public InnoBuilder AddExternal(string destName, string sourceName)
    {
        Entries.Add(new InnoEntry(destName, [], External: true, SourceName: sourceName));
        return this;
    }

    public byte[] Build()
    {
        var version = ParseVersion(Version);
        var (packed, chunk, offsets) = PackChunk();
        var header = BuildHeader(version, packed);
        var locations = BuildLocations(version, packed, offsets, chunk.Length);
        var setup0 = BuildSetup0(version, header, locations);
        var setup1 = new byte[4 + chunk.Length];
        if (chunk.Length > 0)
            "zlb\x1a"u8.CopyTo(setup1);
        chunk.CopyTo(setup1, 4);
        var offset1 = (uint)0x400;
        var offset0 = (uint)(offset1 + setup1.Length);
        var file = BuildPe();
        var bytes = new byte[file.Length + setup1.Length + setup0.Length];
        file.CopyTo(bytes, 0);
        setup1.CopyTo(bytes, (int)offset1);
        setup0.CopyTo(bytes, (int)offset0);
        WriteOffsetTable(bytes, version, (uint)bytes.Length, offset0, offset1);
        return bytes;
    }

    private (List<int> Packed, byte[] Chunk, List<long> Offsets) PackChunk()
    {
        var packed = new List<int>();
        var offsets = new List<long>();
        using var chunk = new MemoryStream();
        for (var i = 0; i < Entries.Count; i++)
        {
            var entry = Entries[i];
            if (entry.External)
                continue;
            packed.Add(i);
            offsets.Add(chunk.Position);
            var data = entry.CallOptimized ? EncodeCallInstructions(entry.Data) : entry.Data;
            chunk.Write(data);
        }
        return (packed, chunk.ToArray(), offsets);
    }

    private static byte[] EncodeCallInstructions(byte[] data)
    {
        var bytes = (byte[])data.Clone();
        uint addressOffset = 0;
        for (var at = 0; at < bytes.Length; at += 64 * 1024)
        {
            var size = Math.Min(64 * 1024, bytes.Length - at);
            var buffer = bytes.AsSpan(at, size);
            if (size >= 5)
            {
                var limit = size - 4;
                var i = 0;
                while (i < limit)
                {
                    if (buffer[i] is 0xE8 or 0xE9)
                    {
                        i++;
                        if (buffer[i + 3] is 0 or 0xFF)
                        {
                            var address = unchecked(addressOffset + (uint)i + 4u) & 0xFFFFFFu;
                            var relative = (uint)buffer[i] | ((uint)buffer[i + 1] << 8) | ((uint)buffer[i + 2] << 16);
                            if ((relative & 0x800000u) != 0)
                                buffer[i + 3] ^= 0xFF;
                            relative = unchecked(relative + address);
                            buffer[i] = (byte)relative;
                            buffer[i + 1] = (byte)(relative >> 8);
                            buffer[i + 2] = (byte)(relative >> 16);
                        }
                        i += 4;
                    }
                    else
                    {
                        i++;
                    }
                }
            }
            addressOffset = unchecked(addressOffset + (uint)size);
        }
        return bytes;
    }

    private byte[] BuildHeader(Version version, List<int> packed)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        var hasIssig = version >= new Version(6, 5);
        var stringCount = version < new Version(5, 6, 1) ? 28
            : version < new Version(6, 3) ? 30
            : version < new Version(6, 4, 2) ? 32
            : version < new Version(6, 5) ? 33
            : version < new Version(6, 7) ? 34
            : version < new Version(7, 1, 1) ? 39
            : 38;
        for (var i = 0; i < stringCount; i++)
            WriteString(writer, "");
        for (var i = 0; i < 4; i++)
            WriteAnsi(writer, "");
        if (hasIssig)
        {
            foreach (var value in new[] { 0, 0, 0, 0, 0, 0, 0, 0, Entries.Count, packed.Count, 0, 0, 0, 0, 0, 0, 0 })
                writer.Write(value);
        }
        else
        {
            foreach (var value in new[] { 0, 0, 0, 0, 0, 0, 0, Entries.Count, packed.Count, 0, 0, 0, 0, 0, 0, 0 })
                writer.Write(value);
        }

        if (version >= new Version(7, 0, 0, 3))
            WriteZeros(writer, 4);
        WriteZeros(writer, 20);
        if (version < new Version(6, 4, 0, 1))
            WriteZeros(writer, 8);
        if (version >= new Version(6, 0) && version < new Version(6, 6))
            WriteZeros(writer, 1);
        if (version >= new Version(6, 0))
            WriteZeros(writer, 8);
        if (version >= new Version(6, 6))
            WriteZeros(writer, 1);
        WriteZeros(writer, 1);
        if (version < new Version(6, 4, 0, 1))
            WriteZeros(writer, 28);
        else if (version < new Version(6, 5))
            WriteZeros(writer, 48);
        if (version >= new Version(6, 6))
            WriteZeros(writer, version >= new Version(6, 7) ? 24 : 16);
        if (version >= new Version(6, 6, 1) && version < new Version(6, 7))
            WriteZeros(writer, 1);
        if (version >= new Version(6, 7))
            WriteZeros(writer, 3);
        WriteZeros(writer, 15);
        if (version >= new Version(5, 7))
            WriteZeros(writer, 1);
        WriteZeros(writer, 2);
        writer.Write((byte)0);
        if (version < new Version(6, 3))
            WriteZeros(writer, 2);
        WriteZeros(writer, 10);
        WriteZeros(writer, version >= new Version(6, 3) && version < new Version(6, 4, 0, 1) ? 7
            : version >= new Version(6, 7) ? 8 : 6);

        var fileStrings = hasIssig ? 15 : 10;
        for (var i = 0; i < Entries.Count; i++)
        {
            var entry = Entries[i];
            WriteString(writer, entry.External ? entry.SourceName : "");
            WriteString(writer, entry.DestName);
            for (var s = 2; s < fileStrings; s++)
                WriteString(writer, "");
            if (hasIssig)
            {
                WriteAnsi(writer, "");
                WriteZeros(writer, 33);
            }
            WriteZeros(writer, 20);
            writer.Write(entry.External ? -1 : packed.IndexOf(i));
            WriteZeros(writer, 4 + 8 + 2);
            if (version >= new Version(7, 0, 0, 3))
                WriteZeros(writer, 1);
            WriteZeros(writer, version < new Version(6, 5) ? 4 : version < new Version(6, 7) ? 5 : 8);
            writer.Write((byte)0);
        }
        return stream.ToArray();
    }

    private byte[] BuildLocations(Version version, List<int> packed, List<long> offsets, long chunkLength)
    {
        var sha256 = version >= new Version(6, 4, 0, 1);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        for (var i = 0; i < packed.Count; i++)
        {
            var entry = Entries[packed[i]];
            writer.Write(0);
            writer.Write(0);
            if (version >= new Version(6, 6))
                writer.Write(0L);
            else
                writer.Write(0);
            writer.Write(offsets[i]);
            writer.Write((long)entry.Data.Length);
            writer.Write(chunkLength);
            var checksum = sha256 ? SHA256.HashData(entry.Data) : SHA1.HashData(entry.Data);
            if (CorruptChecksum)
                checksum[0] ^= 0xFF;
            writer.Write(checksum);
            WriteZeros(writer, 16);
            var flags = (entry.CallOptimized ? (version >= new Version(6, 4, 2) ? 0x04 : 0x10) : 0)
                        | (EncryptedChunk ? (version >= new Version(6, 4, 2) ? 0x08 : 0x40) : 0);
            if (version >= new Version(6, 4, 2))
            {
                writer.Write((byte)flags);
            }
            else
            {
                writer.Write((ushort)flags);
                if (version >= new Version(6, 3))
                    writer.Write((byte)0);
            }
        }
        return stream.ToArray();
    }

    private byte[] BuildSetup0(Version version, byte[] header, byte[] locations)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        var versionText = $"Inno Setup Setup Data ({Version}){(version < new Version(6, 0) ? " (u)" : "")}";
        var versionBytes = new byte[64];
        Encoding.ASCII.GetBytes(versionText).CopyTo(versionBytes, 0);
        writer.Write(versionBytes);
        if (version >= new Version(6, 5))
        {
            var encryption = new byte[49];
            encryption[0] = Encrypted ? (byte)1 : (byte)0;
            writer.Write(Crypto.Crc32(encryption));
            writer.Write(encryption);
        }
        WriteBlock(writer, header, version >= new Version(6, 7), InvalidHeaderBlockCrc);
        WriteBlock(writer, locations, version >= new Version(6, 7), false);
        return stream.ToArray();
    }

    private static void WriteBlock(BinaryWriter writer, byte[] data, bool big, bool corruptCrc)
    {
        using var raw = new MemoryStream();
        for (var at = 0; at < data.Length; at += 4096)
        {
            var size = Math.Min(4096, data.Length - at);
            var chunk = data.AsSpan(at, size);
            using var chunkWriter = new BinaryWriter(raw, Encoding.UTF8, leaveOpen: true);
            chunkWriter.Write(Crypto.Crc32(chunk));
            chunkWriter.Write(chunk);
        }
        var stored = raw.ToArray();
        if (big)
        {
            var header = new byte[9];
            BinaryPrimitives.WriteUInt64LittleEndian(header, (ulong)stored.Length);
            header[8] = 0;
            writer.Write(Crypto.Crc32(header) ^ (corruptCrc ? 0xFFFFFFFFu : 0u));
            writer.Write(header);
        }
        else
        {
            var header = new byte[5];
            BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)stored.Length);
            header[4] = 0;
            writer.Write(Crypto.Crc32(header) ^ (corruptCrc ? 0xFFFFFFFFu : 0u));
            writer.Write(header);
        }
        writer.Write(stored);
    }

    public static byte[] PeWithOverlay(byte[] overlay)
    {
        var pe = BuildPe();
        var bytes = new byte[pe.Length + overlay.Length];
        pe.CopyTo(bytes, 0);
        overlay.CopyTo(bytes, pe.Length);
        return bytes;
    }

    private static byte[] BuildPe()
    {
        var bytes = new byte[0x400];
        Encoding.ASCII.GetBytes("MZ").CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0x3C), 0x40);
        Encoding.ASCII.GetBytes("Inno").CopyTo(bytes, 0x30);
        const uint tableOffset = 0x180;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0x34), tableOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0x38), ~tableOffset);
        Encoding.ASCII.GetBytes("PE\0\0").CopyTo(bytes, 0x40);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x44), 0x14c);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x46), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x54), 224);
        var optional = bytes.AsSpan(0x58, 224);
        BinaryPrimitives.WriteUInt16LittleEndian(optional, 0x10b);
        BinaryPrimitives.WriteUInt32LittleEndian(optional[92..], 16);
        var section = bytes.AsSpan(0x58 + 224, 40);
        Encoding.ASCII.GetBytes(".text").CopyTo(section);
        BinaryPrimitives.WriteUInt32LittleEndian(section[8..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(section[12..], 0x1000);
        BinaryPrimitives.WriteUInt32LittleEndian(section[16..], 0x200);
        BinaryPrimitives.WriteUInt32LittleEndian(section[20..], 0x200);
        return bytes;
    }

    private static void WriteOffsetTable(byte[] file, Version version, uint totalSize, uint offset0, uint offset1)
    {
        const int tableOffset = 0x180;
        var revision = version >= new Version(6, 5) ? 2 : 1;
        var table = file.AsSpan(tableOffset);
        Encoding.ASCII.GetBytes("rDlPtS").CopyTo(table);
        table[6] = 0xCD;
        table[7] = 0xE6;
        table[8] = 0xD7;
        table[9] = 0x7B;
        table[10] = 0x0B;
        table[11] = 0x2A;
        BinaryPrimitives.WriteUInt32LittleEndian(table[12..], (uint)revision);
        if (revision == 1)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(table[16..], totalSize);
            BinaryPrimitives.WriteUInt32LittleEndian(table[32..], offset0);
            BinaryPrimitives.WriteUInt32LittleEndian(table[36..], offset1);
            BinaryPrimitives.WriteUInt32LittleEndian(table[40..], Crypto.Crc32(table[..40]));
        }
        else
        {
            BinaryPrimitives.WriteUInt64LittleEndian(table[16..], totalSize);
            BinaryPrimitives.WriteUInt64LittleEndian(table[40..], offset0);
            BinaryPrimitives.WriteUInt64LittleEndian(table[48..], offset1);
            BinaryPrimitives.WriteUInt32LittleEndian(table[60..], Crypto.Crc32(table[..60]));
        }
    }

    private static void WriteString(BinaryWriter writer, string value)
    {
        var bytes = Encoding.Unicode.GetBytes(value);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static void WriteAnsi(BinaryWriter writer, string value)
    {
        var bytes = Encoding.Latin1.GetBytes(value);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static void WriteZeros(BinaryWriter writer, int count) => writer.Write(new byte[count]);

    private static Version ParseVersion(string text)
    {
        var parts = text.Split('.').Select(int.Parse).ToArray();
        return new Version(parts[0], parts[1], parts.Length > 2 ? parts[2] : 0, parts.Length > 3 ? parts[3] : 0);
    }

    private static class Crypto
    {
        public static uint Crc32(ReadOnlySpan<byte> data)
        {
            var crc = 0xFFFFFFFFu;
            foreach (var b in data)
            {
                crc ^= b;
                for (var bit = 0; bit < 8; bit++)
                    crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
            }
            return ~crc;
        }
    }
}
