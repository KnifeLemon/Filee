// The methods of LHA archives from before -lh5-: -lh1- of LHarc (LZSS with adaptive Huffman coding, known as LZHUF)
// and -lzs- and -lz5- of LArc (plain LZSS). Written from the descriptions of the methods; Filee's code is its own.
//
//   -lh1-  a 4 KB window that starts as spaces. 314 symbols: 0-255 bytes, 256 on a match of code − 253 bytes (3 to 60).
//          Their Huffman tree starts with every symbol at a weight of 1 and changes after each symbol (AdaptiveTree).
//          After a match symbol comes its distance − 1 in 12 bits: the upper 6 by a fixed canonical code (lengths 3 to 8),
//          the lower 6 as they are.
//   -lzs-  a 2 KB window of spaces, written from 17 bytes before its end. A 1 bit and a byte, or a 0 bit, the match's
//          place in the window (11 bits, not a distance) and its length − 2 (4 bits).
//   -lz5-  a 4 KB window, written from 18 bytes before its end. A byte of flags (lowest bit first) for 8 items: 1 a byte;
//          0 two bytes, the low 8 bits of the match's place, then its upper 4 bits and the length − 3 in 4 bits. The
//          window starts with every byte value 13 times over, then all of them rising, falling, 128 zeros and spaces.
//
// -lh1- and -lz5- have no known maker that writes them today, and 7-Zip reads neither: the tests check the decoders
// against encoders written from the same descriptions.

namespace Filee.Engines.Archives;

/// <summary>-lh1-: LZSS with adaptive Huffman coding.</summary>
internal sealed class LhaAdaptiveDecoder : ReadOnlyDecoderStream
{
    private const int WindowSize = 1 << 12;
    private const int MatchBase = 253; // symbol − this: the length of a match

    /// <summary>How many of the 64 codes for the upper bits of a position have each length (3 to 8 bits).</summary>
    private static readonly int[] PositionLengths = [1, 3, 8, 12, 24, 16];

    private static readonly HuffmanCode Positions = CreatePositions();

    private readonly MsbBitReader _bits;
    private readonly AdaptiveTree _tree = new();
    private readonly byte[] _window = new byte[WindowSize];
    private long _remaining;
    private int _position;
    private int _matchLength;
    private int _matchDistance;

    /// <param name="size">Bytes to produce.</param>
    public LhaAdaptiveDecoder(Stream input, long size)
    {
        _bits = new MsbBitReader(input);
        _window.AsSpan().Fill((byte)' ');
        _remaining = size;
    }

    public override int Read(Span<byte> buffer)
    {
        var count = (int)Math.Min(buffer.Length, _remaining);
        for (var i = 0; i < count; i++)
        {
            if (_matchLength == 0)
            {
                var symbol = _tree.Decode(_bits);
                if (symbol < 256)
                {
                    buffer[i] = Put((byte)symbol);
                    continue;
                }
                _matchLength = symbol - MatchBase;
                var upper = Positions.Decode(_bits);
                _matchDistance = (upper << 6 | (int)_bits.Read(6)) + 1;
            }
            buffer[i] = Put(_window[(_position - _matchDistance) & (WindowSize - 1)]);
            _matchLength--;
        }
        _remaining -= count;
        return count;
    }

    private byte Put(byte value)
    {
        _window[_position] = value;
        _position = (_position + 1) & (WindowSize - 1);
        return value;
    }

    internal static byte[] PositionCodeLengths()
    {
        var lengths = new List<byte>(64);
        for (var i = 0; i < PositionLengths.Length; i++)
            lengths.AddRange(Enumerable.Repeat((byte)(i + 3), PositionLengths[i]));
        return [.. lengths];
    }

    private static HuffmanCode CreatePositions() => HuffmanCode.Build(PositionCodeLengths());
}

/// <summary>
/// The Huffman tree of -lh1-. Its 627 nodes stand in a row by weight, the root last; the two children of a node are
/// neighbours, the left one (a 0 bit) at an even place. When a symbol was used, the weights from its leaf up to the root
/// grow by one, and a node that got heavier than the ones after it changes places with the last of those that weigh what
/// it did, so the row stays sorted. When the root weighs 32768, every leaf's weight is halved (rounded up) and the
/// tree built anew.
/// </summary>
internal sealed class AdaptiveTree
{
    public const int Symbols = 314;
    private const int Nodes = Symbols * 2 - 1;
    private const int Root = Nodes - 1;
    private const int MaxWeight = 0x8000;

    private readonly int[] _weight = new int[Nodes + 1]; // one more, that nothing outweighs
    private readonly int[] _down = new int[Nodes];       // the left child, or ~symbol for a leaf
    private readonly int[] _up = new int[Nodes];
    private readonly int[] _leaf = new int[Symbols];

    public AdaptiveTree()
    {
        _weight[Nodes] = int.MaxValue;
        for (var symbol = 0; symbol < Symbols; symbol++)
        {
            _weight[symbol] = 1;
            _down[symbol] = ~symbol;
        }
        for (int node = Symbols, left = 0; node < Nodes; node++, left += 2)
        {
            _weight[node] = _weight[left] + _weight[left + 1];
            _down[node] = left;
        }
        Link();
    }

    public int Decode(MsbBitReader bits)
    {
        var node = _down[Root];
        while (_down[node + (int)bits.Peek(1)] is var next)
        {
            bits.Skip(1);
            if (next < 0)
            {
                Use(~next);
                return ~next;
            }
            node = next;
        }
        return 0; // not reached
    }

    /// <summary>The bits that lead to <paramref name="symbol"/>, first to last (for an encoder).</summary>
    internal List<int> Path(int symbol)
    {
        var path = new List<int>();
        for (var node = _leaf[symbol]; node != Root; node = _up[node])
            path.Add(node & 1);
        path.Reverse();
        return path;
    }

    /// <summary>Counts one use of a symbol.</summary>
    internal void Use(int symbol)
    {
        if (_weight[Root] == MaxWeight)
            Rebuild();
        for (var node = _leaf[symbol]; ; node = _up[node])
        {
            var weight = ++_weight[node];
            if (_weight[node + 1] < weight)
            {
                var last = node + 1;
                while (_weight[last + 1] < weight)
                    last++;
                _weight[node] = _weight[last];
                _weight[last] = weight;
                (_down[node], _down[last]) = (_down[last], _down[node]);
                Link(node);
                Link(last);
                node = last;
            }
            if (node == Root)
                return;
        }
    }

    private void Rebuild()
    {
        // The leaves, in their order, to the front.
        var leaves = 0;
        for (var node = 0; node < Nodes; node++)
        {
            if (_down[node] >= 0)
                continue;
            _weight[leaves] = (_weight[node] + 1) / 2;
            _down[leaves++] = _down[node];
        }
        // Each next pair gets a parent, put behind the last node that is not heavier.
        for (int left = 0, count = Symbols; count < Nodes; left += 2, count++)
        {
            var weight = _weight[left] + _weight[left + 1];
            var at = count;
            while (_weight[at - 1] > weight)
                at--;
            Array.Copy(_weight, at, _weight, at + 1, count - at);
            Array.Copy(_down, at, _down, at + 1, count - at);
            _weight[at] = weight;
            _down[at] = left;
        }
        Link();
    }

    private void Link()
    {
        for (var node = 0; node < Nodes; node++)
            Link(node);
    }

    /// <summary>Tells the children of a node, or its symbol, where it stands.</summary>
    private void Link(int node)
    {
        var down = _down[node];
        if (down < 0)
            _leaf[~down] = node;
        else
            _up[down] = _up[down + 1] = node;
    }
}

/// <summary>-lzs- and -lz5-: LZSS whose matches name a place in the window.</summary>
internal sealed class LarcDecoder : ReadOnlyDecoderStream
{
    private readonly MsbBitReader _bits;
    private readonly bool _bytewise; // -lz5-
    private readonly byte[] _window;
    private readonly int _mask;
    private long _remaining;
    private int _position;
    private int _matchLength;
    private int _matchPlace;
    private int _flags = 1; // the flags left of -lz5-, under a 1 bit that marks the end

    /// <param name="lz5">-lz5- rather than -lzs-.</param>
    /// <param name="size">Bytes to produce.</param>
    public LarcDecoder(Stream input, bool lz5, long size)
    {
        _bits = new MsbBitReader(input);
        _bytewise = lz5;
        _window = lz5 ? Lz5Window() : new byte[1 << 11];
        if (!lz5)
            _window.AsSpan().Fill((byte)' ');
        _mask = _window.Length - 1;
        _position = _window.Length - (lz5 ? 18 : 17);
        _remaining = size;
    }

    internal static byte[] Lz5Window()
    {
        var window = new byte[1 << 12];
        for (var i = 0; i < 256; i++)
        {
            window.AsSpan(i * 13, 13).Fill((byte)i);
            window[256 * 13 + i] = (byte)i;
            window[256 * 14 + i] = (byte)(255 - i);
        }
        window.AsSpan(256 * 15 + 128).Fill((byte)' ');
        return window;
    }

    public override int Read(Span<byte> buffer)
    {
        var count = (int)Math.Min(buffer.Length, _remaining);
        for (var i = 0; i < count; i++)
        {
            if (_matchLength == 0)
            {
                if (NextIsByte())
                {
                    buffer[i] = Put((byte)_bits.Read(8));
                    continue;
                }
                if (_bytewise)
                {
                    var low = (int)_bits.Read(8);
                    _matchPlace = (int)_bits.Read(4) << 8 | low;
                    _matchLength = (int)_bits.Read(4) + 3;
                }
                else
                {
                    _matchPlace = (int)_bits.Read(11);
                    _matchLength = (int)_bits.Read(4) + 2;
                }
            }
            buffer[i] = Put(_window[_matchPlace++ & _mask]);
            _matchLength--;
        }
        _remaining -= count;
        return count;
    }

    private bool NextIsByte()
    {
        if (!_bytewise)
            return _bits.Read(1) == 1;
        if (_flags == 1)
            _flags = (int)_bits.Read(8) | 0x100;
        var flag = _flags & 1;
        _flags >>= 1;
        return flag == 1;
    }

    private byte Put(byte value)
    {
        _window[_position] = value;
        _position = (_position + 1) & _mask;
        return value;
    }
}
