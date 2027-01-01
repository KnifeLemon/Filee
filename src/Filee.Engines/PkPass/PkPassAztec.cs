// Aztec Code (ISO/IEC 24778) for pass barcodes: the payload is carried in one binary shift from Upper mode, the
// smallest compact or full-range symbol that holds it with a third of its bits for Reed-Solomon check words is chosen,
// the bits are stuffed into codewords of 6..12 bits, check words computed over GF(2^b), and the layers laid out in a
// spiral around the finder and mode message. Full-range symbols get the alternating reference grid.

using System.Collections;

namespace Filee.Engines.PkPass;

/// <summary>Encodes Aztec Code symbols.</summary>
internal static class PkPassAztec
{
    private const int ErrorPercent = 33;
    private const int MaxPayload = 2047 + 31;

    private static readonly int[] WordSizes =
    [
        4, 6, 6, 8, 8, 8, 8, 8, 8, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10,
        12, 12, 12, 12, 12, 12, 12, 12, 12, 12,
    ];

    /// <summary>Encodes <paramref name="data"/> as an Aztec symbol with a one-module quiet zone.</summary>
    public static PkPassBarcodeResult Encode(byte[] data)
    {
        if (data.Length > MaxPayload)
            return PkPassBarcodeResult.Unsupported("the Aztec payload is too large");
        var bits = HighLevel(data);
        var eccBits = ((bits.Count * ErrorPercent) / 100) + 11;
        var totalSizeBits = bits.Count + eccBits;
        var compact = false;
        var layers = 0;
        var totalBitsInLayer = 0;
        var wordSize = 0;
        BitList? stuffed = null;
        for (var i = 0; ; i++)
        {
            if (i > 32)
                return PkPassBarcodeResult.Unsupported("the Aztec payload is too large");
            compact = i <= 3;
            layers = compact ? i + 1 : i;
            totalBitsInLayer = TotalBitsInLayer(layers, compact);
            if (totalSizeBits > totalBitsInLayer)
                continue;
            if (stuffed is null || wordSize != WordSizes[layers])
            {
                wordSize = WordSizes[layers];
                stuffed = StuffBits(bits, wordSize);
            }
            var usable = totalBitsInLayer - (totalBitsInLayer % wordSize);
            if (compact && stuffed.Count > wordSize * 64)
                continue;
            if (stuffed.Count + eccBits <= usable)
                break;
        }
        var message = CheckWords(stuffed, totalBitsInLayer, wordSize);
        var words = stuffed.Count / wordSize;
        var mode = ModeMessage(compact, layers, words);
        var baseSize = (compact ? 11 : 14) + (layers * 4);
        var size = compact ? baseSize : baseSize + 1 + (2 * (((baseSize / 2) - 1) / 15));
        var map = new int[baseSize];
        if (compact)
        {
            for (var i = 0; i < baseSize; i++)
                map[i] = i;
        }
        else
        {
            var originalCenter = baseSize / 2;
            var center = size / 2;
            for (var i = 0; i < originalCenter; i++)
            {
                var offset = i + (i / 15);
                map[originalCenter - i - 1] = center - offset - 1;
                map[originalCenter + i] = center + offset + 1;
            }
        }
        var matrix = new bool[size * size];
        var rowOffset = 0;
        for (var layer = 0; layer < layers; layer++)
        {
            var rowSize = ((layers - layer) * 4) + (compact ? 9 : 12);
            for (var j = 0; j < rowSize; j++)
            {
                var offset = j * 2;
                for (var k = 0; k < 2; k++)
                {
                    if (message.Get(rowOffset + offset + k))
                        Set(matrix, size, map[(layer * 2) + k], map[(layer * 2) + j]);
                    if (message.Get(rowOffset + (rowSize * 2) + offset + k))
                        Set(matrix, size, map[(layer * 2) + j], map[baseSize - 1 - (layer * 2) - k]);
                    if (message.Get(rowOffset + (rowSize * 4) + offset + k))
                        Set(matrix, size, map[baseSize - 1 - (layer * 2) - k], map[baseSize - 1 - (layer * 2) - j]);
                    if (message.Get(rowOffset + (rowSize * 6) + offset + k))
                        Set(matrix, size, map[baseSize - 1 - (layer * 2) - j], map[(layer * 2) + k]);
                }
            }
            rowOffset += rowSize * 8;
        }
        DrawModeMessage(matrix, size, compact, mode);
        var c = size / 2;
        if (compact)
            DrawFinder(matrix, size, c, 5);
        else
        {
            DrawFinder(matrix, size, c, 7);
            for (int i = 0, j = 0; i < (baseSize / 2) - 1; i += 15, j += 16)
            {
                for (var k = c & 1; k < size; k += 2)
                {
                    Set(matrix, size, c - j, k);
                    Set(matrix, size, c + j, k);
                    Set(matrix, size, k, c - j);
                    Set(matrix, size, k, c + j);
                }
            }
        }
        var result = new bool[size * size];
        Array.Copy(matrix, result, matrix.Length);
        return PkPassBarcodeResult.Ok(PkPassBarcodeMatrix.FromModules(size, size, result).WithQuietZone(1));
    }

    /// <summary>A bit buffer, most significant bit first.</summary>
    private sealed class BitList
    {
        private bool[] _bits = new bool[128];

        public int Count { get; private set; }

        public void Add(int value, int bits)
        {
            for (var i = bits - 1; i >= 0; i--)
            {
                if (Count == _bits.Length)
                    Array.Resize(ref _bits, _bits.Length * 2);
                _bits[Count++] = ((value >> i) & 1) != 0;
            }
        }

        public bool Get(int index) => index >= 0 && index < Count && _bits[index];
    }

    private static BitList HighLevel(byte[] data)
    {
        var bits = new BitList();
        bits.Add(31, 5);
        if (data.Length <= 31)
            bits.Add(data.Length, 5);
        else
        {
            bits.Add(0, 5);
            bits.Add(data.Length - 31, 11);
        }
        foreach (var value in data)
            bits.Add(value, 8);
        return bits;
    }

    private static int TotalBitsInLayer(int layers, bool compact) => (((compact ? 88 : 112) + (16 * layers)) * layers);

    private static BitList StuffBits(BitList input, int wordSize)
    {
        var output = new BitList();
        var mask = (1 << wordSize) - 2;
        for (var i = 0; i < input.Count; i += wordSize)
        {
            var word = 0;
            for (var j = 0; j < wordSize; j++)
            {
                if (i + j >= input.Count || input.Get(i + j))
                    word |= 1 << (wordSize - 1 - j);
            }
            if ((word & mask) == mask)
            {
                output.Add(word & mask, wordSize);
                i--;
            }
            else if ((word & mask) == 0)
            {
                output.Add(word | 1, wordSize);
                i--;
            }
            else
                output.Add(word, wordSize);
        }
        return output;
    }

    private static BitList ModeMessage(bool compact, int layers, int dataWords)
    {
        var mode = new BitList();
        if (compact)
        {
            mode.Add(layers - 1, 2);
            mode.Add(dataWords - 1, 6);
            return CheckWords(mode, 28, 4);
        }
        mode.Add(layers - 1, 5);
        mode.Add(dataWords - 1, 11);
        return CheckWords(mode, 40, 4);
    }

    /// <summary>Adds Reed-Solomon check words to <paramref name="input"/> and pads to <paramref name="totalBits"/>.</summary>
    private static BitList CheckWords(BitList input, int totalBits, int wordSize)
    {
        var dataWords = input.Count / wordSize;
        var totalWords = totalBits / wordSize;
        var words = new int[totalWords];
        for (var i = 0; i < dataWords; i++)
        {
            var value = 0;
            for (var j = 0; j < wordSize; j++)
                if (input.Get((i * wordSize) + j))
                    value |= 1 << (wordSize - 1 - j);
            words[i] = value;
        }
        var check = ReedSolomon(words, dataWords, totalWords - dataWords, wordSize);
        Array.Copy(check, 0, words, dataWords, check.Length);
        var output = new BitList();
        output.Add(0, totalBits % wordSize);
        foreach (var word in words)
            output.Add(word, wordSize);
        return output;
    }

    private static int Primitive(int wordSize) => wordSize switch
    {
        4 => 0x13,
        6 => 0x43,
        8 => 0x12D,
        10 => 0x409,
        _ => 0x1069,
    };

    /// <summary>Reed-Solomon check words over GF(2^wordSize), generator roots α^1..α^ecWords.</summary>
    private static int[] ReedSolomon(int[] data, int dataWords, int ecWords, int wordSize)
    {
        var fieldSize = 1 << wordSize;
        var order = fieldSize - 1;
        var primitive = Primitive(wordSize);
        var exp = new int[order * 2];
        var log = new int[fieldSize];
        var x = 1;
        for (var i = 0; i < order; i++)
        {
            exp[i] = x;
            log[x] = i;
            x <<= 1;
            if (x >= fieldSize)
                x ^= primitive;
        }
        for (var i = order; i < exp.Length; i++)
            exp[i] = exp[i - order];

        int Multiply(int a, int b) => a == 0 || b == 0 ? 0 : exp[(log[a] + log[b]) % order];

        // Generator polynomial ∏(x - α^i), coefficients ascending: g[0] constant, g[ecWords] = 1.
        var g = new int[ecWords + 1];
        g[0] = 1;
        for (var i = 1; i <= ecWords; i++)
        {
            var root = exp[i];
            for (var j = i; j >= 1; j--)
                g[j] = g[j - 1] ^ Multiply(g[j], root);
            g[0] = Multiply(g[0], root);
        }
        var remainder = new int[ecWords];
        for (var i = 0; i < dataWords; i++)
        {
            var feedback = data[i] ^ remainder[0];
            for (var j = 0; j < ecWords - 1; j++)
                remainder[j] = remainder[j + 1] ^ Multiply(feedback, g[ecWords - 1 - j]);
            remainder[ecWords - 1] = Multiply(feedback, g[0]);
        }
        return remainder;
    }

    private static void Set(bool[] matrix, int size, int x, int y)
    {
        if ((uint)x < (uint)size && (uint)y < (uint)size)
            matrix[(y * size) + x] = true;
    }

    private static void DrawFinder(bool[] matrix, int size, int center, int ring)
    {
        for (var i = 0; i < ring; i += 2)
        {
            for (var j = center - i; j <= center + i; j++)
            {
                Set(matrix, size, j, center - i);
                Set(matrix, size, j, center + i);
                Set(matrix, size, center - i, j);
                Set(matrix, size, center + i, j);
            }
        }
        Set(matrix, size, center - ring, center - ring);
        Set(matrix, size, center - ring + 1, center - ring);
        Set(matrix, size, center - ring, center - ring + 1);
        Set(matrix, size, center + ring, center - ring);
        Set(matrix, size, center + ring, center - ring + 1);
        Set(matrix, size, center + ring, center + ring - 1);
    }

    private static void DrawModeMessage(bool[] matrix, int size, bool compact, BitList mode)
    {
        var center = size / 2;
        if (compact)
        {
            for (var i = 0; i < 7; i++)
            {
                var offset = center - 3 + i;
                if (mode.Get(i))
                    Set(matrix, size, offset, center - 5);
                if (mode.Get(i + 7))
                    Set(matrix, size, center + 5, offset);
                if (mode.Get(20 - i))
                    Set(matrix, size, offset, center + 5);
                if (mode.Get(27 - i))
                    Set(matrix, size, center - 5, offset);
            }
            return;
        }
        for (var i = 0; i < 10; i++)
        {
            var offset = center - 5 + i + (i / 5);
            if (mode.Get(i))
                Set(matrix, size, offset, center - 7);
            if (mode.Get(i + 10))
                Set(matrix, size, center + 7, offset);
            if (mode.Get(29 - i))
                Set(matrix, size, offset, center + 7);
            if (mode.Get(39 - i))
                Set(matrix, size, center - 7, offset);
        }
    }
}
