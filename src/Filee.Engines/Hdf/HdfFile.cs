// Safe random access to an HDF5 file (superblock versions 0-3) for reading gridded scientific data.
// Offsets in HDF5 metadata are relative to the superblock's base address; every read is bounds checked.

using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;

namespace Filee.Engines.Hdf;

internal sealed class HdfFile : IDisposable
{
    public const int MaxOffsetSize = 8;
    public const int MaxLengthSize = 8;
    public const int MaxRank = 16;
    public const int MaxObjects = 20000;
    public const int MaxAttributes = 20000;
    public const int MaxChunks = 2000000;
    public const long MaxReadBytes = 256 * 1024 * 1024;
    public const long MaxElementBytes = 512L * 1024 * 1024;
    public static readonly byte[] Signature = [0x89, (byte)'H', (byte)'D', (byte)'F', 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly SafeFileHandle _handle;

    public HdfFile(string path)
    {
        _handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Length = RandomAccess.GetLength(_handle);
        if (Length < 48)
            throw new InvalidDataException("HDF5: file too short.");
        var head = ReadAt(0, 32);
        if (head[0] == 0x0E && head[1] == 0x03 && head[2] == 0x13 && head[3] == 0x01)
            throw new InvalidDataException("HDF5: classic HDF4 files are not supported.");
        var signatureOffset = FindSignature(head);
        if (signatureOffset < 0)
            throw new InvalidDataException("HDF5: signature not found.");
        SignatureOffset = signatureOffset;
        var super = ReadAt(signatureOffset, Math.Min((int)Math.Min(Length - signatureOffset, 96), 96));
        ParseSuperblock(super);
    }

    public long Length { get; }
    public long SignatureOffset { get; }
    public int Version { get; private set; }
    public int OffsetSize { get; private set; }
    public int LengthSize { get; private set; }
    public long BaseAddress { get; private set; }
    public long RootAddress { get; private set; }
    public int LeafK { get; private set; }
    public int InternalK { get; private set; }
    public int IndexedInternalK { get; private set; }
    public long UndefinedAddress => -1;

    public static bool HasSignature(ReadOnlySpan<byte> head) => head.Length >= 8 && head[..8].SequenceEqual(Signature);

    /// <summary>Reads <paramref name="count"/> bytes at an absolute physical file offset.</summary>
    public byte[] ReadAt(long absolute, int count)
    {
        if (count < 0 || count > MaxReadBytes || absolute < 0 || absolute > Length - count)
            throw new InvalidDataException("HDF5: read outside file bounds.");
        var bytes = new byte[count];
        var done = 0;
        while (done < count)
        {
            var read = RandomAccess.Read(_handle, bytes.AsSpan(done), absolute + done);
            if (read <= 0)
                throw new InvalidDataException("HDF5: unexpected end of file.");
            done += read;
        }
        return bytes;
    }

    /// <summary>Reads <paramref name="count"/> bytes at an HDF5 address relative to the base address.</summary>
    public byte[] Read(long address, int count)
    {
        if (IsUndefined(address))
            throw new InvalidDataException("HDF5: undefined address.");
        return ReadAt(checked(SignatureOffset + BaseAddress + address), count);
    }

    public bool IsUndefined(long address) => address < 0 || address == UndefinedAddress;

    public ulong ReadUInt(ReadOnlySpan<byte> bytes, int offset, int width, bool bigEndian = false)
    {
        if (width is < 1 or > 8 || bytes.Length < offset + width)
            throw new InvalidDataException("HDF5: truncated integer field.");
        var slice = bytes.Slice(offset, width);
        ulong value = 0;
        if (bigEndian)
            for (var i = 0; i < width; i++)
                value = (value << 8) | slice[i];
        else
            for (var i = width - 1; i >= 0; i--)
                value = (value << 8) | slice[i];
        return value;
    }

    public long ReadAddress(ReadOnlySpan<byte> bytes, int offset)
    {
        var value = ReadUInt(bytes, offset, OffsetSize);
        return value == AllOnes(OffsetSize) ? -1 : checked((long)value);
    }

    public long ReadLength(ReadOnlySpan<byte> bytes, int offset)
    {
        var value = ReadUInt(bytes, offset, LengthSize);
        return value == AllOnes(LengthSize) ? long.MaxValue : checked((long)value);
    }

    private static ulong AllOnes(int width) => width == 8 ? ulong.MaxValue : (1UL << (8 * width)) - 1;

    public void Dispose() => _handle.Dispose();

    private static int FindSignature(ReadOnlySpan<byte> head)
    {
        if (head[..8].SequenceEqual(Signature))
            return 0;
        // Superblocks may start at 512, 1024, 2048, ... bytes when a user block precedes them.
        for (var offset = 512; offset <= 65536 && offset + 8 <= head.Length; offset *= 2)
            if (head.Slice(offset, 8).SequenceEqual(Signature))
                return offset;
        return -1;
    }

    private void ParseSuperblock(ReadOnlySpan<byte> s)
    {
        Version = s[8];
        if (Version is 0 or 1)
        {
            OffsetSize = s[13];
            LengthSize = s[14];
            if (OffsetSize is not (2 or 4 or 8) || LengthSize is not (2 or 4 or 8))
                throw new InvalidDataException("HDF5: unsupported address or length size.");
            LeafK = BinaryPrimitives.ReadUInt16LittleEndian(s[16..18]);
            InternalK = BinaryPrimitives.ReadUInt16LittleEndian(s[18..20]);
            if (Version == 1)
                IndexedInternalK = BinaryPrimitives.ReadUInt16LittleEndian(s[24..26]);
            // After status flags (and the v1 indexed-storage K + reserved), come base, freespace, eof,
            // driver info, then the root group's symbol table entry.
            var pos = 24 + (Version == 1 ? 8 : 0) + 4 * OffsetSize;
            BaseAddress = checked((long)ReadUInt(s, 24 + (Version == 1 ? 8 : 0), OffsetSize));
            if (s.Length < pos + LengthSize + OffsetSize + 24)
                throw new InvalidDataException("HDF5: truncated root symbol table entry.");
            RootAddress = checked((long)ReadUInt(s, pos + LengthSize, OffsetSize));
        }
        else if (Version is 2 or 3)
        {
            OffsetSize = s[9];
            LengthSize = s[10];
            if (OffsetSize is not (2 or 4 or 8) || LengthSize is not (2 or 4 or 8))
                throw new InvalidDataException("HDF5: unsupported address or length size.");
            var pos = 12;
            BaseAddress = checked((long)ReadUInt(s, pos, OffsetSize));
            pos += 3 * OffsetSize; // base, superblock extension, EOF
            RootAddress = checked((long)ReadUInt(s, pos, OffsetSize));
        }
        else
            throw new InvalidDataException($"HDF5: unsupported superblock version {Version}.");
    }
}
