// Quantum, the oldest compression of cabinets that is more than MSZIP: LZ77 whose items are coded with an adaptive
// arithmetic coder. Written from the public description of the format; Filee's code is its own.
//
// Every CFDATA block starts the coder anew (16 bits of it are read first) and unpacks to at most 32 KB; the window and
// the models go on through the folder. Bits come most significant first. An item starts with a selector:
//
//   0-3  a byte: its upper two bits are the selector, the lower six a symbol of one of four models
//   4    a match of 3 bytes; 5 of 4 bytes; its distance is a slot (a model each) and the slot's extra bits
//   6    a longer match: a length slot with extra bits, + 5, then a distance slot from a third model
//
// Extra bits don't go through the coder. A model keeps its symbols with cumulative weights. A symbol used gains 8; past
// a total of 3800 all weights are halved, and every 50th time (the first time after 4) the symbols are also sorted by
// their weight.

namespace Filee.Engines.Archives;

/// <summary>Decodes the blocks of one Quantum folder, in order.</summary>
internal sealed class QuantumDecoder
{
    private const int MaxBlock = 1 << 15;

    /// <summary>Bytes that may be read past the end of a block (as zeros): the coder looks 16 bits ahead.</summary>
    private const int MaxOverrun = 4;

    private readonly byte[] _window;
    private readonly byte[] _output = new byte[MaxBlock];
    private readonly Model _selector = new(7);
    private readonly Model[] _bytes = [new(64), new(64), new(64), new(64)];
    private readonly Model _distance3, _distance4, _distanceLong;
    private readonly Model _length = new(27);
    private int _position;
    private long _decoded;

    // The coder: its range and the bits read into it, 16 bits each.
    private uint _low, _high, _code;

    // The block being read.
    private byte[] _data = [];
    private int _at;
    private int _end;
    private uint _bits;
    private int _count;

    /// <param name="windowBits">The window as a power of two, 10 to 21.</param>
    public QuantumDecoder(int windowBits)
    {
        if (windowBits is < 10 or > 21)
            throw new InvalidDataException($"The Quantum window size 2^{windowBits} is not one the format has.");
        _window = new byte[1 << windowBits];
        _distance3 = new Model(Math.Min(windowBits * 2, 24));
        _distance4 = new Model(Math.Min(windowBits * 2, 36));
        _distanceLong = new Model(windowBits * 2);
    }

    /// <summary>The <paramref name="unpacked"/> bytes of the next block; valid until the next call.</summary>
    public ReadOnlySpan<byte> Decode(ReadOnlySpan<byte> packed, int unpacked)
    {
        if (unpacked is < 0 or > MaxBlock)
            throw new InvalidDataException("A Quantum block is larger than 32 KB.");
        if (_data.Length < packed.Length)
            _data = new byte[packed.Length];
        packed.CopyTo(_data);
        (_at, _end, _bits, _count) = (0, packed.Length, 0, 0);
        (_low, _high, _code) = (0, 0xFFFF, ReadBits(16));

        for (var done = 0; done < unpacked;)
        {
            var selector = Decode(_selector);
            if (selector < 4)
            {
                Put((byte)(selector << 6 | Decode(_bytes[selector])), done++);
                continue;
            }
            int length;
            Model slots;
            if (selector < 6)
            {
                (length, slots) = selector == 4 ? (3, _distance3) : (4, _distance4);
            }
            else
            {
                length = LengthOf(Decode(_length)) + 5;
                slots = _distanceLong;
            }
            var (least, extra) = DistanceSlot(Decode(slots));
            var distance = least + (int)ReadBits(extra) + 1;
            if (length > unpacked - done)
                throw new InvalidDataException("A Quantum match runs past the end of its block.");
            if (distance > _decoded || distance > _window.Length)
                throw new InvalidDataException("A Quantum match points before the start of the data.");
            for (; length > 0; length--)
                Put(_window[(_position - distance) & (_window.Length - 1)], done++);
        }
        return _output.AsSpan(0, unpacked);
    }

    /// <summary>
    /// A match length − 5 by its slot: 0 to 5 on their own, then four slots for each number of extra bits, and 254, the
    /// longest, on its own.
    /// </summary>
    private int LengthOf(int slot)
    {
        var (least, extra) = LengthSlot(slot);
        return least + (int)ReadBits(extra);
    }

    /// <summary>The least length − 5 of a slot and how many extra bits it has.</summary>
    internal static (int Least, int Extra) LengthSlot(int slot) => slot switch
    {
        < 6 => (slot, 0),
        26 => (254, 0),
        _ => (((4 + (slot - 2) % 4) << (slot - 2) / 4) - 2, (slot - 2) / 4),
    };

    /// <summary>The least distance − 1 of a slot and how many extra bits it has: 0, 1, 2, 3, 4, 6, 8, 12, 16, 24 …</summary>
    internal static (int Least, int Extra) DistanceSlot(int slot) =>
        slot < 2 ? (slot, 0) : ((2 + (slot & 1)) << (slot / 2 - 1), slot / 2 - 1);

    private void Put(byte value, int at)
    {
        _output[at] = value;
        _window[_position] = value;
        _position = (_position + 1) & (_window.Length - 1);
        _decoded++;
    }

    // ───────── The coder ─────────

    private int Decode(Model model)
    {
        var weights = model.Weights;
        var total = weights[0];
        var range = _high - _low + 1;
        var wanted = ((_code - _low + 1) * total - 1) / range;
        var i = 1;
        while (weights[i] > wanted) // the last weight is 0
            i++;
        var symbol = model.Symbols[i - 1];
        _high = _low + weights[i - 1] * range / total - 1;
        _low += weights[i] * range / total;
        while (true)
        {
            if (((_low ^ _high) & 0x8000) != 0)
            {
                // The range is around the middle: it is narrow only when both ends are next to it.
                if ((_low & 0x4000) == 0 || (_high & 0x4000) != 0)
                    break;
                _code ^= 0x4000;
                _low &= 0x3FFF;
                _high |= 0x4000;
            }
            _low = _low << 1 & 0xFFFF;
            _high = _high << 1 & 0xFFFF | 1;
            _code = _code << 1 & 0xFFFF | ReadBits(1);
        }
        model.Use(i - 1);
        return symbol;
    }

    private uint ReadBits(int count)
    {
        uint value = 0;
        for (; count > 0;)
        {
            if (_count == 0)
            {
                if (_at >= _end + MaxOverrun)
                    throw new InvalidDataException("The Quantum data ends early.");
                _bits = _at < _end ? _data[_at] : 0u;
                _at++;
                _count = 8;
            }
            var take = Math.Min(count, _count);
            value = value << take | _bits >> (_count - take) & (1u << take) - 1;
            _count -= take;
            count -= take;
        }
        return value;
    }

    /// <summary>Symbols with cumulative weights: each entry's weight is its number less the next one's.</summary>
    internal sealed class Model
    {
        private const uint Step = 8;
        private const uint MaxTotal = 3800;

        private int _untilSort = 4;

        public Model(int count)
        {
            Weights = new uint[count + 1];
            Symbols = new byte[count];
            for (var i = 0; i < count; i++)
            {
                Weights[i] = (uint)(count - i);
                Symbols[i] = (byte)i;
            }
        }

        public uint[] Weights { get; }
        public byte[] Symbols { get; }

        public void Use(int index)
        {
            for (var i = 0; i <= index; i++)
                Weights[i] += Step;
            if (Weights[0] > MaxTotal)
                Shrink();
        }

        private void Shrink()
        {
            var (weights, symbols) = (Weights, Symbols);
            if (--_untilSort > 0)
            {
                // Halved, but no symbol down to nothing.
                for (var i = symbols.Length - 1; i >= 0; i--)
                    weights[i] = Math.Max(weights[i] >> 1, weights[i + 1] + 1);
                return;
            }
            _untilSort = 50;
            for (var i = 0; i < symbols.Length; i++)
                weights[i] = (weights[i] - weights[i + 1] + 1) >> 1;
            // Symbols of one weight end up in the order this very sort leaves them in: the encoder does the same.
            for (var i = 0; i < symbols.Length - 1; i++)
            {
                for (var k = i + 1; k < symbols.Length; k++)
                {
                    if (weights[i] >= weights[k])
                        continue;
                    (weights[i], weights[k]) = (weights[k], weights[i]);
                    (symbols[i], symbols[k]) = (symbols[k], symbols[i]);
                }
            }
            for (var i = symbols.Length - 1; i >= 0; i--)
                weights[i] += weights[i + 1];
        }
    }
}
