// The pictures of a file Filee writes with OfficeArt drawings ([MS-ODRAW] 2.2.20, 2.2.32, 2.2.23–2.2.31): one entry
// (FBSE with its BLIP) for each different picture, which the shapes name by its number from 1. JPEG and PNG are stored
// as they are; EMF and WMF deflated behind a metafile header, a WMF without its placeable header, whose bounds and size
// go into that one. Everything else Skia decodes (GIF, BMP, WebP, a CMYK JPEG) becomes a PNG. A picture's identifier is
// the MD4 digest ([RFC1320]) of its data, which .NET doesn't have: written here from the RFC.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using Filee.Engines.Documents;
using SkiaSharp;

namespace Filee.Engines.Office.OfficeArt;

internal sealed class OfficeArtBlipStore
{
    // MSOBLIPTYPE.
    private const int Emf = 2, Wmf = 3, Jpeg = 5, Png = 6;

    private sealed class Entry(int type, byte[] blip, byte[] uid)
    {
        public int Type { get; } = type;
        public byte[] Blip { get; } = blip;
        public byte[] Uid { get; } = uid;
        public int References { get; set; }
    }

    private readonly List<Entry> _entries = [];

    /// <summary>The number of the picture with a digest, and of picture files asked for before; 0 for those no one can draw.</summary>
    private readonly Dictionary<string, int> _numbers = new(StringComparer.Ordinal);
    private readonly Dictionary<byte[], int> _files = new(ReferenceEqualityComparer.Instance);

    public int Count => _entries.Count;

    /// <summary>The number of a picture file, from 1, counted as used once more; 0 for one that can't be stored.</summary>
    public int Use(byte[] file)
    {
        if (!_files.TryGetValue(file, out var number))
            _files[file] = number = Add(file);
        if (number > 0)
            _entries[number - 1].References++;
        return number;
    }

    /// <summary>Whether a picture is a metafile.</summary>
    public bool IsMetafile(int number) => _entries[number - 1].Type is Emf or Wmf;

    private int Add(byte[] file)
    {
        var key = Convert.ToHexString(SHA256.HashData(file));
        if (_numbers.TryGetValue(key, out var known))
            return known;
        var entry = file switch
        {
            [0x89, (byte)'P', (byte)'N', (byte)'G', ..] => Bitmap(Png, OfficeArtRecords.BlipPng, 0x6E0, file),
            [0xFF, 0xD8, 0xFF, ..] when JpegColors(file) is 1 or 3 => Bitmap(Jpeg, OfficeArtRecords.BlipJpeg, 0x46A, file),
            _ when IsEmf(file) => EnhancedMetafile(file),
            _ when file.Length > 40 && BinaryPrimitives.ReadUInt32LittleEndian(file) == 0x9AC6CDD7 => WindowsMetafile(file),
            _ => Encoded(file) is { } png ? Bitmap(Png, OfficeArtRecords.BlipPng, 0x6E0, png) : null,
        };
        if (entry is null)
            return _numbers[key] = 0;
        _entries.Add(entry);
        return _numbers[key] = _entries.Count;
    }

    /// <summary>The BStore container: its instance is the number of its entries.</summary>
    public byte[] ToRecord()
    {
        using var stream = new MemoryStream();
        foreach (var entry in _entries)
        {
            stream.Write(OfficeArtWriter.Header(2, entry.Type, OfficeArtRecords.Fbse, 36 + entry.Blip.Length));
            stream.Write([(byte)entry.Type, (byte)entry.Type]); // on Windows and on the Mac
            stream.Write(entry.Uid);
            stream.Write([0xFF, 0]);
            stream.Write(OfficeArtWriter.U32(entry.Blip.Length));
            stream.Write(OfficeArtWriter.U32(entry.References));
            stream.Write(new byte[8]); // not in a stream of its own; no name
            stream.Write(entry.Blip);
        }
        return OfficeArtWriter.Container(OfficeArtRecords.BStoreContainer, stream.ToArray(), _entries.Count);
    }

    private static Entry Bitmap(int type, int record, int instance, byte[] file)
    {
        var uid = Md4(file);
        return new Entry(type, [.. OfficeArtWriter.Header(0, instance, record, 17 + file.Length), .. uid, 0xFF, .. file], uid);
    }

    // ───────────────────────── Metafiles ─────────────────────────

    private static bool IsEmf(byte[] file) =>
        file.Length >= 88 && BinaryPrimitives.ReadUInt32LittleEndian(file) == 1 && file.AsSpan(40, 4).SequenceEqual(" EMF"u8);

    /// <summary>An EMF with its bounds (device units) and the size of its frame (hundredths of a millimetre: 360 EMU each).</summary>
    private static Entry EnhancedMetafile(byte[] file)
    {
        long At(int at) => BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(at));
        return Metafile(Emf, OfficeArtRecords.BlipEmf, 0x3D4, file, file.AsSpan(8, 16).ToArray(), (At(32) - At(24)) * 360, (At(36) - At(28)) * 360);
    }

    /// <summary>A WMF without its placeable header, which has the bounds and how many of their units make an inch.</summary>
    private static Entry WindowsMetafile(byte[] file)
    {
        int At(int at) => BinaryPrimitives.ReadInt16LittleEndian(file.AsSpan(at));
        var inch = Math.Max((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(14)));
        var (left, top, right, bottom) = (At(6), At(8), At(10), At(12));
        return Metafile(Wmf, OfficeArtRecords.BlipWmf, 0x216, file[22..], [.. OfficeArtWriter.U32(left), .. OfficeArtWriter.U32(top), .. OfficeArtWriter.U32(right), .. OfficeArtWriter.U32(bottom)],
            (right - left) * 914400L / inch, (bottom - top) * 914400L / inch);
    }

    private static Entry Metafile(int type, int record, int instance, byte[] file, byte[] bounds, long width, long height)
    {
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(file);
        static int Size(long emu) => (int)Math.Clamp(Math.Abs(emu), 0, int.MaxValue);
        var uid = Md4(file);
        byte[] data =
        [
            .. uid, .. OfficeArtWriter.U32(file.Length), .. bounds, .. OfficeArtWriter.U32(Size(width)), .. OfficeArtWriter.U32(Size(height)),
            .. OfficeArtWriter.U32((int)packed.Length), 0, 0xFE, .. packed.ToArray(), // deflated, no filter
        ];
        return new Entry(type, OfficeArtWriter.Record(0, instance, record, data), uid);
    }

    // ───────────────────────── Bitmaps ─────────────────────────

    /// <summary>The colour channels of a JPEG, from its frame header (SOF); 0 when there is none.</summary>
    private static int JpegColors(byte[] file)
    {
        for (var at = 2; at + 9 < file.Length && file[at] == 0xFF;)
        {
            var marker = file[at + 1];
            if (marker == 0xFF) // a fill byte
            {
                at++;
                continue;
            }
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                return file[at + 9];
            at += 2 + BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(at + 2));
        }
        return 0;
    }

    /// <summary>A picture file as PNG; null when it can't be decoded or has too many pixels.</summary>
    private static byte[]? Encoded(byte[] file)
    {
        using var data = SKData.CreateCopy(file);
        using var codec = SKCodec.Create(data);
        if (codec?.Info is not { Width: > 0, Height: > 0 } info || (long)info.Width * info.Height > DocumentLimits.Default.MaxPicturePixels)
            return null;
        using var image = SKImage.FromEncodedData(data);
        using var png = image?.Encode(SKEncodedImageFormat.Png, 100);
        return png?.ToArray();
    }

    // ───────────────────────── MD4 ─────────────────────────

    /// <summary>The MD4 digest of <paramref name="data"/> ([RFC1320]): an identifier here, not a protection.</summary>
    internal static byte[] Md4(ReadOnlySpan<byte> data)
    {
        Span<uint> state = [0x67452301, 0xEFCDAB89, 0x98BADCFE, 0x10325476];
        var whole = data.Length / 64 * 64;
        for (var at = 0; at < whole; at += 64)
            Block(state, data.Slice(at, 64));
        // The rest, a bit that is set, zeros, and the length in bits as the last eight bytes of a block.
        var rest = data[whole..];
        Span<byte> last = stackalloc byte[rest.Length < 56 ? 64 : 128];
        last.Clear();
        rest.CopyTo(last);
        last[rest.Length] = 0x80;
        BinaryPrimitives.WriteUInt64LittleEndian(last[^8..], (ulong)data.Length * 8);
        for (var at = 0; at < last.Length; at += 64)
            Block(state, last.Slice(at, 64));
        var digest = new byte[16];
        for (var i = 0; i < 4; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(digest.AsSpan(i * 4), state[i]);
        return digest;
    }

    private static readonly byte[] Second = [0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15], Third = [0, 8, 4, 12, 2, 10, 6, 14, 1, 9, 5, 13, 3, 11, 7, 15];
    private static readonly byte[] Shifts = [3, 7, 11, 19, 3, 5, 9, 13, 3, 9, 11, 15];

    private static void Block(Span<uint> state, ReadOnlySpan<byte> block)
    {
        Span<uint> x = stackalloc uint[16];
        for (var i = 0; i < 16; i++)
            x[i] = BinaryPrimitives.ReadUInt32LittleEndian(block[(i * 4)..]);
        var (a, b, c, d) = (state[0], state[1], state[2], state[3]);
        for (var i = 0; i < 48; i++)
        {
            var round = i / 16;
            var mixed = round switch
            {
                0 => (b & c | ~b & d) + x[i],
                1 => (b & c | b & d | c & d) + x[Second[i - 16]] + 0x5A827999,
                _ => (b ^ c ^ d) + x[Third[i - 32]] + 0x6ED9EBA1,
            };
            (a, d, c, b) = (d, c, b, BitOperations.RotateLeft(a + mixed, Shifts[round * 4 + i % 4]));
        }
        (state[0], state[1], state[2], state[3]) = (state[0] + a, state[1] + b, state[2] + c, state[3] + d);
    }
}
