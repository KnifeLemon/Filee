// PDF417 (ISO/IEC 15438) for pass barcodes: the payload is written in Byte Compaction mode (latch 901 or 924), with
// the Symbol Length Descriptor, pad codewords 900, Reed-Solomon check codewords over GF(929) and the row indicators of
// the three clusters. The bar-space patterns are in PkPassPdf417Patterns.

namespace Filee.Engines.PkPass;

/// <summary>Encodes PDF417 symbols.</summary>
internal static class PkPassPdf417
{
    private const int StartPattern = 0x1FEA8;
    private const int StopPattern = 0x3FA29;
    private const int RowHeight = 3;
    private const int MaxRows = 90;
    private const int MaxColumns = 30;
    private const int MaxCodewords = 928;

    /// <summary>Encodes <paramref name="data"/> as a PDF417 symbol with a two-module quiet zone.</summary>
    public static PkPassBarcodeResult Encode(byte[] data)
    {
        var high = ByteCompaction(data);
        if (high.Count == 0 && data.Length > 0)
            return PkPassBarcodeResult.Unsupported("the PDF417 payload is too large");
        var dataCodewords = high.Count + 1;
        var level = RecommendedLevel(dataCodewords);
        while (level > 0 && dataCodewords + EccCount(level) > MaxCodewords)
            level--;
        var eccCount = EccCount(level);
        var need = dataCodewords + eccCount;
        if (need > MaxCodewords || dataCodewords > 925)
            return PkPassBarcodeResult.Unsupported("the PDF417 payload is too large");
        var (columns, rows) = ChooseSize(need);
        if (columns == 0)
            return PkPassBarcodeResult.Unsupported("the PDF417 payload is too large");
        var dataRegion = (rows * columns) - eccCount;
        if (dataRegion < dataCodewords || dataRegion > 925)
            return PkPassBarcodeResult.Unsupported("the PDF417 payload is too large");
        var codewords = new int[dataRegion];
        codewords[0] = dataRegion;
        for (var i = 0; i < high.Count; i++)
            codewords[i + 1] = high[i];
        for (var i = dataCodewords; i < dataRegion; i++)
            codewords[i] = 900;
        var check = ErrorCorrection(codewords, level);
        var all = new int[rows * columns];
        Array.Copy(codewords, all, dataRegion);
        Array.Copy(check, 0, all, dataRegion, eccCount);

        var width = (17 * columns) + 69;
        var modules = new bool[width * rows * RowHeight];
        for (var row = 0; row < rows; row++)
        {
            var cluster = row % 3;
            var (left, right) = Indicators(row, rows, columns, level);
            var at = row * RowHeight * width;
            for (var copyY = 0; copyY < RowHeight; copyY++)
            {
                var x = at + (copyY * width);
                x = Put(modules, x, StartPattern, 17);
                x = Put(modules, x, PkPassPdf417Patterns.Pattern(cluster, left), 17);
                for (var column = 0; column < columns; column++)
                    x = Put(modules, x, PkPassPdf417Patterns.Pattern(cluster, all[(row * columns) + column]), 17);
                x = Put(modules, x, PkPassPdf417Patterns.Pattern(cluster, right), 17);
                Put(modules, x, StopPattern, 18);
            }
        }
        return PkPassBarcodeResult.Ok(PkPassBarcodeMatrix.FromModules(width, rows * RowHeight, modules).WithQuietZone(2));
    }

    private static int Put(bool[] modules, int at, int pattern, int bits)
    {
        for (var bit = bits - 1; bit >= 0; bit--)
            modules[at++] = ((pattern >> bit) & 1) != 0;
        return at;
    }

    private static (int Left, int Right) Indicators(int row, int rows, int columns, int level)
    {
        var origin = 30 * (row / 3);
        var rowsValue = origin + ((rows - 1) / 3);
        var levelValue = origin + (level * 3) + ((rows - 1) % 3);
        var columnsValue = origin + (columns - 1);
        return (row % 3) switch
        {
            0 => (rowsValue, columnsValue),
            1 => (levelValue, rowsValue),
            _ => (columnsValue, levelValue),
        };
    }

    private static (int Columns, int Rows) ChooseSize(int need)
    {
        var bestColumns = 0;
        var bestRows = 0;
        var bestDistance = int.MaxValue;
        for (var columns = 1; columns <= MaxColumns; columns++)
        {
            var rows = Math.Max(3, (need + columns - 1) / columns);
            if (rows > MaxRows || rows * columns > MaxCodewords)
                continue;
            // Prefer a symbol about three times as wide as it is high (row height three modules).
            var width = (17 * columns) + 69;
            var distance = Math.Abs(width - (9 * rows));
            if (distance < bestDistance)
            {
                bestColumns = columns;
                bestRows = rows;
                bestDistance = distance;
            }
        }
        return (bestColumns, bestRows);
    }

    private static int RecommendedLevel(int dataCodewords) => dataCodewords switch
    {
        <= 40 => 2,
        <= 160 => 3,
        <= 320 => 4,
        _ => 5,
    };

    private static int EccCount(int level) => 2 << level;

    /// <summary>Byte Compaction: latch 901/924, six bytes as five base-900 codewords, a tail byte per codeword.</summary>
    private static List<int> ByteCompaction(byte[] data)
    {
        var words = new List<int>(1 + (data.Length / 6 * 5) + (data.Length % 6));
        if (data.Length == 0)
            return words;
        words.Add(data.Length % 6 == 0 ? 924 : 901);
        var full = data.Length / 6;
        for (var group = 0; group < full; group++)
        {
            long value = 0;
            for (var i = 0; i < 6; i++)
                value = (value << 8) | data[(group * 6) + i];
            var five = new int[5];
            for (var i = 4; i >= 0; i--)
            {
                five[i] = (int)(value % 900);
                value /= 900;
            }
            words.AddRange(five);
        }
        for (var i = full * 6; i < data.Length; i++)
            words.Add(data[i]);
        return words;
    }

    /// <summary>
    /// The <c>2^(level+1)</c> Reed-Solomon check codewords over GF(929) for <paramref name="data"/>, in the order
    /// they follow the data codewords (E<sub>k-1</sub> ... E<sub>0</sub>).
    /// </summary>
    internal static int[] ErrorCorrection(IReadOnlyList<int> data, int level)
    {
        var k = EccCount(level);
        var generator = Generator(k);
        var ecc = new int[k];
        foreach (var codeword in data)
        {
            var t1 = (codeword + ecc[k - 1]) % 929;
            for (var j = k - 1; j >= 1; j--)
                ecc[j] = (ecc[j - 1] + 929 - ((t1 * generator[j]) % 929)) % 929;
            ecc[0] = (929 - ((t1 * generator[0]) % 929)) % 929;
        }
        var result = new int[k];
        for (var j = 0; j < k; j++)
        {
            var value = ecc[j] == 0 ? 0 : 929 - ecc[j];
            result[k - 1 - j] = value;
        }
        return result;
    }

    /// <summary>Coefficients α<sub>0</sub> ... α<sub>k-1</sub> of (x − 3)(x − 3²)...(x − 3^k) over GF(929), lowest power first.</summary>
    internal static int[] Generator(int k)
    {
        var coefficients = new int[k + 2];
        coefficients[0] = 1;
        var degree = 0;
        var root = 1;
        for (var i = 1; i <= k; i++)
        {
            root = (root * 3) % 929;
            var negative = (929 - root) % 929;
            coefficients[degree + 1] = coefficients[degree];
            for (var j = degree; j >= 1; j--)
                coefficients[j] = ((coefficients[j] * negative) + coefficients[j - 1]) % 929;
            coefficients[0] = (coefficients[0] * negative) % 929;
            degree++;
        }
        var result = new int[k];
        Array.Copy(coefficients, result, k);
        return result;
    }
}
