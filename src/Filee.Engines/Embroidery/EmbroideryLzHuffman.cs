// LZ/Huffman compression shared by HUS and VIP embroidery files.

namespace Filee.Engines.Embroidery;

/// <summary>Expands HUS/VIP LZ/Huffman streams and encodes literal-only blocks.</summary>
internal static class EmbroideryLzHuffman
{
    private sealed class HuffmanTable
    {
        private readonly int[]? _lengths;
        private readonly int _defaultValue;
        private int[]? _table;
        private int _tableWidth;

        public HuffmanTable(int[]? lengths, int defaultValue = 0)
        {
            _lengths = lengths;
            _defaultValue = defaultValue;
        }

        public void Build()
        {
            var lengths = _lengths;
            if (lengths is null || lengths.Length == 0)
                return;
            _tableWidth = lengths.Max();
            if (_tableWidth == 0)
                return;
            if (_tableWidth > 16)
                throw new InvalidDataException("Invalid Huffman table width.");
            var maxSlots = 1 << _tableWidth;
            var table = new List<int>();
            for (var bitLen = 1; bitLen <= _tableWidth; bitLen++)
            {
                var slots = 1 << (_tableWidth - bitLen);
                for (var idx = 0; idx < lengths.Length; idx++)
                {
                    if (lengths[idx] != bitLen)
                        continue;
                    for (var s = 0; s < slots && table.Count < maxSlots; s++)
                        table.Add(idx);
                }
            }
            _table = table.ToArray();
        }

        // Canonical Huffman codes fill contiguous slots per bit length, MSB first.

        // Canonical Huffman codes fill contiguous slots per bit length, MSB first.
        public (int Symbol, int Bits) Lookup(int byteLookup)
        {
            if (_table is null || _lengths is null)
                return (_defaultValue, 0);
            var idx = byteLookup >>> (16 - _tableWidth);
            if (idx >= _table.Length)
                return (_defaultValue, 0);
            var v = _table[idx];
            return (v, _lengths[v]);
        }
    }

    private sealed class BitStream(byte[] data)
    {
        private int _pos;

        private int GetBits(int startBit, int length)
        {
            var endBit = startBit + length - 1;
            var startByte = startBit / 8;
            var endByte = endBit / 8;
            var value = 0;
            for (var i = startByte; i <= endByte; i++)
                value = (value << 8) | (i < data.Length ? data[i] & 0xff : 0);
            var unusedRight = (8 - ((endBit + 1) % 8)) % 8;
            return (value >>> unusedRight) & ((1 << length) - 1);
        }

        public int BitsTotal => data.Length * 8;
        public int BitPosition => _pos;
        public int Peek(int count) => GetBits(_pos, count);
        public void Slide(int count) => _pos += count;
        public int Pop(int count)
        {
            var value = Peek(count);
            Slide(count);
            return value;
        }

        // Variable-length integers read three bits, then unary ones past seven.
        public int ReadVariableLength()
        {
            var m = Pop(3);
            if (m != 7)
                return m;
            for (var q = 0; q < 13; q++)
            {
                if (Pop(1) == 1)
                    m++;
                else
                    break;
            }
            return m;
        }
    }

    private sealed class Decoder
    {
        private BitStream _stream = null!;
        private int _blockRemaining = -1;

        // Each block declares its token count then three Huffman tables.
        private HuffmanTable _charHuffman = null!;
        private HuffmanTable _distHuffman = null!;

        private HuffmanTable LoadCharLengthHuffman()
        {
            var count = _stream.Pop(5);
            if (count == 0)
                return new HuffmanTable(null, _stream.Pop(5));
            var codeLengths = new int[count];
            var idx = 0;
            while (idx < count)
            {
                if (idx == 3)
                    idx += _stream.Pop(2);
                if (idx < count)
                    codeLengths[idx] = _stream.ReadVariableLength();
                idx++;
            }
            var h = new HuffmanTable(codeLengths, 8);
            h.Build();
            return h;
        }

        // Literal code lengths decode through the length Huffman table.
        private HuffmanTable LoadCharHuffman(HuffmanTable lenHuffman)
        {
            var count = _stream.Pop(9);
            if (count == 0)
                return new HuffmanTable(null, _stream.Pop(9));
            var codeLengths = new int[count];
            var idx = 0;
            while (idx < count)
            {
                var (c, bits) = lenHuffman.Lookup(_stream.Peek(16));
                if (bits == 0)
                    throw new InvalidDataException("Invalid Huffman code length stream.");
                _stream.Slide(bits);
                if (c == 0)
                    idx += 1;
                else if (c == 1)
                    idx += 3 + _stream.Pop(4);
                else if (c == 2)
                    idx += 20 + _stream.Pop(9);
                else
                {
                    if (idx >= codeLengths.Length)
                        throw new InvalidDataException("Huffman code length index out of bounds.");
                    codeLengths[idx] = c - 2;
                    idx++;
                }
            }
            var h = new HuffmanTable(codeLengths);
            h.Build();
            return h;
        }

        private HuffmanTable LoadDistHuffman()
        {
            var count = _stream.Pop(5);
            if (count == 0)
                return new HuffmanTable(null, _stream.Pop(5));
            var lengths = new int[count];
            for (var i = 0; i < count; i++)
                lengths[i] = _stream.ReadVariableLength();

            // Literal code lengths decode through the length Huffman table.
            var h = new HuffmanTable(lengths);
            h.Build();
            return h;
        }

        // Each block declares its token count then three Huffman tables.
        private void LoadBlock()
        {
            _blockRemaining = _stream.Pop(16);
            var charLenH = LoadCharLengthHuffman();
            _charHuffman = LoadCharHuffman(charLenH);
            _distHuffman = LoadDistHuffman();
        }

        private int GetToken()
        {
            if (_blockRemaining <= 0)
                LoadBlock();
            _blockRemaining--;
            var (v, bits) = _charHuffman.Lookup(_stream.Peek(16));
            _stream.Slide(bits);
            return bits == 0 ? 510 : v;
        }

        private int GetPosition()
        {
            var (v, bits) = _distHuffman.Lookup(_stream.Peek(16));
            _stream.Slide(bits);
            if (bits == 0 || v == 0)
                return 0;
            var exp = v - 1;
            return (1 << exp) + _stream.Pop(exp);
        }

        // Copy-and-extend handles overlapping lookbacks when expanding blocks.
        public List<int> Decompress(byte[] data, int? maxSize = null)
        {
            _stream = new BitStream(data);
            _blockRemaining = -1;
            var output = new List<int>();
            var lastPos = -1;
            var stallCount = 0;
            while (_stream.BitsTotal > _stream.BitPosition && (maxSize is null || output.Count <= maxSize))
            {
                var token = GetToken();
                if (token <= 255)
                {
                    output.Add(token);
                }
                else if (token == 510)
                {
                    break;
                }
                else
                {
                    var length = token - 253;
                    var back = GetPosition() + 1;
                    var position = output.Count - back;
                    if (position < 0)
                        break;
                    for (var i = 0; i < length; i++)
                        output.Add(output[position + i]);
                }

                if (_stream.BitPosition == lastPos)
                {
                    if (++stallCount > 1)
                        break;
                }
                else
                {
                    lastPos = _stream.BitPosition;
                    stallCount = 0;
                }
            }
            return output;
        }
    }

    // Literal-only blocks assemble MSB-first bytes for the compressed streams.
    private sealed class BitWriter
    {
        private int _pending;
        private int _pendingCount;
        private readonly List<byte> _out = [];

        // Literal-only blocks use canonical nine-bit codes for bytes and END.

        // Bits accumulate MSB first and flush complete bytes as they fill.

        // Literal-only blocks assemble MSB-first bytes.
        public void WriteBits(int value, int count)
        {
            for (var i = count - 1; i >= 0; i--)
            {
                _pending = (_pending << 1) | ((value >>> i) & 1);
                _pendingCount++;
                if (_pendingCount == 8)
                {
                    _out.Add((byte)_pending);
                    _pending = 0;
                    _pendingCount = 0;
                }
            }
        }

        public byte[] Flush()
        {
            if (_pendingCount > 0)
                _out.Add((byte)((_pending << (8 - _pendingCount)) & 0xff));
            return [.. _out];
        }
    }

    public static List<int> Expand(byte[] data, int? uncompressedSize = null) =>
        new Decoder().Decompress(data, uncompressedSize);

    private static void WriteVariableLength(BitWriter bw, int v)
    {
        if (v < 7)
        {
            bw.WriteBits(v, 3);
            return;
        }
        bw.WriteBits(7, 3);
        for (var i = 0; i < v - 7; i++)
            bw.WriteBits(1, 1);
        bw.WriteBits(0, 1);
    }

    // All 256 byte values plus END map to nine-bit canonical codes.
    private static void WriteLiteralBlock(BitWriter bw, ReadOnlySpan<byte> data, bool includeEnd)
    {
        var n = data.Length;
        bw.WriteBits(n + (includeEnd ? 1 : 0), 16);

        // All 256 byte values plus END map to nine-bit canonical codes.
        bw.WriteBits(12, 5);
        WriteVariableLength(bw, 0);
        WriteVariableLength(bw, 0);
        WriteVariableLength(bw, 1);
        bw.WriteBits(3, 2);
        for (var i = 0; i < 5; i++)
            WriteVariableLength(bw, 0);
        WriteVariableLength(bw, 1);
        bw.WriteBits(511, 9);
        for (var i = 0; i < 256; i++)
            bw.WriteBits(1, 1);
        bw.WriteBits(0, 1);
        bw.WriteBits(234, 9);
        bw.WriteBits(1, 1);
        bw.WriteBits(0, 5);
        bw.WriteBits(0, 5);
        for (var i = 0; i < n; i++)
            bw.WriteBits(data[i], 9);
        if (includeEnd)
            bw.WriteBits(256, 9);
    }

    // Blocks chain so streams larger than 65,534 tokens still encode.
    public static byte[] EncodeLiteralStream(byte[] data)
    {
        var bw = new BitWriter();
        const int maxBlock = 0xfffe;
        if (data.Length == 0)
        {
            WriteLiteralBlock(bw, data, true);
            return bw.Flush();
        }
        for (var offset = 0; offset < data.Length; offset += maxBlock)
        {
            var end = Math.Min(offset + maxBlock, data.Length);
            WriteLiteralBlock(bw, data.AsSpan(offset, end - offset), end == data.Length);
        }
        return bw.Flush();

        // Empty streams still emit a valid terminal literal block.
    }
}
