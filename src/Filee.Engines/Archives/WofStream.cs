// Reads files Windows keeps compressed in place ("compact /exe", CompactOS), written from Microsoft's documentation: the
// Windows Overlay Filter's structures (wofapi.h), [MS-XCA] for XPRESS with Huffman codes and the Windows Imaging File
// Format for the table of pieces and LZX.
//
// The file's own data is a hole of its size; the reparse point (tag 0x80000017) says how it is packed: version u32 (1),
// provider u32 (1 a Windows image elsewhere, 2 the file itself), then version u32 (1), method u32 (0 XPRESS in pieces
// of 4 KB, 1 LZX of 32 KB, 2 XPRESS of 8 KB, 3 XPRESS of 16 KB). The stream "WofCompressedData" holds the place of
// every piece but the first (u32, or u64 for files over 4 GB; counted from the end of this table) and then the pieces.
// One as long as what it unpacks to is stored.
//
// XPRESS: 256 bytes with the code length of each of 512 symbols (4 bits, the low half first), then 16-bit little-endian
// words read from the highest bit. Symbols to 255 are bytes; the others a match: low four bits the length - 3 (15: a
// byte more follows, 255 there: a u16 with the whole length), the next four the bits of the distance below its top
// one. The bytes of a length lie where the next word would.
//
// Every piece is unpacked on its own to a known size, so memory stays at two pieces; places must rise and lie inside the
// stream.

using System.Buffers.Binary;
using Filee.Engines.Ebooks;

namespace Filee.Engines.Archives;

/// <summary>The data of one file Windows compressed in place.</summary>
/// <param name="packed">The stream "WofCompressedData", which can seek.</param>
internal sealed class WofStream(Stream packed, int method, long size, string archiveName) : ReadOnlyDecoderStream
{
    /// <summary>Places read at a time.</summary>
    private const int TableEntries = 1024;

    private readonly int _pieceSize = PieceSize(method);
    private readonly int _entrySize = size > uint.MaxValue ? 8 : 4;
    private readonly byte[] _packed = new byte[PieceSize(method)];
    private readonly byte[] _piece = new byte[PieceSize(method)];
    private byte[] _table = [];
    private long _tableStart;
    private long _next;
    private int _at;
    private int _filled;

    /// <summary>What a reparse point says: the method, or null with the reason why Filee can't read it.</summary>
    public static (int? Method, string? Problem) Describe(ReadOnlySpan<byte> reparse)
    {
        if (reparse.Length < 24)
            return (null, null);
        var provider = BinaryPrimitives.ReadUInt32LittleEndian(reparse[12..]);
        var method = BinaryPrimitives.ReadUInt32LittleEndian(reparse[20..]);
        if (provider == 1)
            return (null, "NTFS files whose content lies in a Windows image (WIMBoot)");
        return provider == 2 && method <= 3 ? ((int)method, null) : (null, $"NTFS files packed by the system method {provider}.{method}");
    }

    private static int PieceSize(int method) => method switch { 0 => 4096, 1 => 32768, 2 => 8192, _ => 16384 };

    public override int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty)
            return 0;
        if (_at == _filled)
        {
            if (_next * _pieceSize >= size)
                return 0;
            Unpack(_next++);
            _at = 0;
        }
        var take = Math.Min(buffer.Length, _filled - _at);
        _piece.AsSpan(_at, take).CopyTo(buffer);
        _at += take;
        return take;
    }

    private void Unpack(long number)
    {
        var pieces = (size + _pieceSize - 1) / _pieceSize;
        var data = (pieces - 1) * _entrySize;
        var start = data + (number == 0 ? 0 : Place(number, pieces));
        var end = number == pieces - 1 ? packed.Length : data + Place(number + 1, pieces);
        _filled = (int)Math.Min(_pieceSize, size - number * _pieceSize);
        if (start < data || end <= start || end > packed.Length || end - start > _filled)
            throw ArchiveSafety.Damaged(archiveName, "a compressed file's pieces are out of bounds");
        var source = _packed.AsSpan(0, (int)(end - start));
        packed.Position = start;
        packed.ReadExactly(source);
        var target = _piece.AsSpan(0, _filled);
        if (source.Length == target.Length)
        {
            source.CopyTo(target);
            return;
        }
        try
        {
            if (method == 1)
            {
                using var output = new MemoryStream(_piece, 0, _filled);
                new LzxDecoder(new LzxInput(new MemoryStream(_packed, 0, source.Length, writable: false), 0, source.Length), 15, 0, image: true)
                    .Decompress(output, _filled, CancellationToken.None);
            }
            else
            {
                Xpress.Decode(source, target);
            }
        }
        catch (InvalidDataException ex)
        {
            throw ArchiveSafety.Damaged(archiveName, ex.Message.TrimEnd('.'), ex);
        }
    }

    /// <summary>Where piece <paramref name="number"/> (not the first) starts.</summary>
    private long Place(long number, long pieces)
    {
        var index = number - 1;
        if (index < _tableStart || index >= _tableStart + _table.Length / _entrySize)
        {
            _tableStart = index;
            _table = new byte[Math.Min(TableEntries, pieces - 1 - index) * _entrySize];
            if (index * _entrySize + _table.Length > packed.Length)
                throw ArchiveSafety.Damaged(archiveName, "a compressed file's pieces are out of bounds");
            packed.Position = index * _entrySize;
            packed.ReadExactly(_table);
        }
        var at = _table.AsSpan((int)(index - _tableStart) * _entrySize);
        var place = _entrySize == 4 ? BinaryPrimitives.ReadUInt32LittleEndian(at) : BinaryPrimitives.ReadInt64LittleEndian(at);
        return place >= 0 && place <= packed.Length ? place : throw ArchiveSafety.Damaged(archiveName, "a compressed file's pieces are out of bounds");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            packed.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>XPRESS with Huffman codes, a block of up to 64 KB; see the comment at the top of WofStream.</summary>
internal static class Xpress
{
    private const int Symbols = 512, LengthBytes = 256, MaxCode = 15;

    /// <summary>Fills <paramref name="target"/> from <paramref name="source"/>.</summary>
    public static void Decode(ReadOnlySpan<byte> source, Span<byte> target)
    {
        if (source.Length < LengthBytes + 4)
            throw new InvalidDataException("The XPRESS data ends early.");
        // The symbol and length for every 15 bits that can come next.
        Span<int> counts = stackalloc int[MaxCode + 2];
        for (var i = 0; i < Symbols; i++)
            counts[Length(source, i)]++;
        var room = 0;
        Span<int> firsts = stackalloc int[MaxCode + 2];
        for (var length = 1; length <= MaxCode; length++)
        {
            firsts[length] = room;
            room += counts[length] << (MaxCode - length);
        }
        if (room != 1 << MaxCode)
            throw new InvalidDataException("The XPRESS code lengths are invalid.");
        var table = System.Buffers.ArrayPool<ushort>.Shared.Rent(1 << MaxCode);
        try
        {
            for (var i = 0; i < Symbols; i++)
            {
                var length = Length(source, i);
                if (length == 0)
                    continue;
                table.AsSpan(firsts[length], 1 << (MaxCode - length)).Fill((ushort)(i << 4 | length));
                firsts[length] += 1 << (MaxCode - length);
            }
            Decode(source, target, table);
        }
        finally
        {
            System.Buffers.ArrayPool<ushort>.Shared.Return(table);
        }
    }

    private static int Length(ReadOnlySpan<byte> source, int symbol) => source[symbol / 2] >> symbol % 2 * 4 & 15;

    private static void Decode(ReadOnlySpan<byte> source, Span<byte> target, ushort[] table)
    {
        var position = LengthBytes;
        var bits = (uint)BinaryPrimitives.ReadUInt16LittleEndian(source[position..]) << 16 | BinaryPrimitives.ReadUInt16LittleEndian(source[(position + 2)..]);
        position += 4;
        var extra = 16; // bits there beyond the 16 every step may take
        for (var at = 0; at < target.Length;)
        {
            var entry = table[bits >> 32 - MaxCode];
            Skip(source, entry & 15, ref bits, ref extra, ref position);
            var symbol = entry >> 4;
            if (symbol < 256)
            {
                target[at++] = (byte)symbol;
                continue;
            }
            var length = symbol & 15;
            var distanceBits = symbol - 256 >> 4;
            if (length == 15)
            {
                length = Byte(source, position++);
                if (length == 255)
                {
                    length = Byte(source, position) | Byte(source, position + 1) << 8;
                    position += 2;
                    if (length < 15)
                        throw new InvalidDataException("An XPRESS match length is invalid.");
                    length -= 15;
                }
                length += 15;
            }
            length += 3;
            var distance = distanceBits == 0 ? 1 : (1 << distanceBits) + (int)(bits >> 32 - distanceBits);
            Skip(source, distanceBits, ref bits, ref extra, ref position);
            if (distance > at || length > target.Length - at)
                throw new InvalidDataException("An XPRESS match lies outside its block.");
            for (var end = at + length; at < end; at++)
                target[at] = target[at - distance];
        }
    }

    private static void Skip(ReadOnlySpan<byte> source, int count, ref uint bits, ref int extra, ref int position)
    {
        bits <<= count;
        extra -= count;
        if (extra >= 0)
            return;
        // Past the end come zeros: the last symbols need no more words.
        if (position + 2 <= source.Length)
            bits |= (uint)BinaryPrimitives.ReadUInt16LittleEndian(source[position..]) << -extra;
        else if (position > source.Length + 8)
            throw new InvalidDataException("The XPRESS data ends early.");
        position += 2;
        extra += 16;
    }

    private static int Byte(ReadOnlySpan<byte> source, int position) =>
        position < source.Length ? source[position] : throw new InvalidDataException("The XPRESS data ends early.");
}
