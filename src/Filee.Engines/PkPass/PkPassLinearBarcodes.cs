// Linear pass barcodes: Code 128 (code set B), Code 39, Codabar, EAN-13 and Interleaved 2 of 5, drawn as one row of
// modules that the pass card stretches to its bar height. Each returns a clear error when the payload does not fit the
// format, so the card can show the message instead of an invalid symbol.

using System.Text;

namespace Filee.Engines.PkPass;

/// <summary>Encodes the linear barcode formats of Wallet passes.</summary>
internal static class PkPassLinearBarcodes
{
    private const int QuietZone = 10;

    /// <summary>Code 128 code set B: printable ASCII 32..126.</summary>
    public static PkPassBarcodeResult EncodeCode128(byte[] data)
    {
        if (data.Length == 0)
            return PkPassBarcodeResult.Unsupported("the Code 128 message is empty");
        foreach (var value in data)
            if (value is < 32 or > 126)
                return PkPassBarcodeResult.Unsupported("the Code 128 message has a byte code set B cannot encode");
        var values = new List<int>(data.Length + 3) { 104 };
        values.AddRange(data.Select(value => value - 32));
        var checksum = 104;
        for (var i = 1; i < values.Count; i++)
            checksum += values[i] * i;
        values.Add(checksum % 103);
        values.Add(106);
        var bits = new StringBuilder();
        foreach (var value in values)
        {
            var widths = PkPassLinearTables.Code128[value];
            var dark = true;
            foreach (var c in widths)
            {
                bits.Append(dark ? '1' : '0', c - '0');
                dark = !dark;
            }
        }
        return Row(bits.ToString());
    }

    /// <summary>Code 39: A-Z, 0-9, space and - . $ / + %, wrapped in the * start and stop characters.</summary>
    public static PkPassBarcodeResult EncodeCode39(byte[] data)
    {
        if (data.Length == 0)
            return PkPassBarcodeResult.Unsupported("the Code 39 message is empty");
        var text = new string(data.Select(b => (char)b).ToArray());
        if (text.Any(c => c != '*' && !PkPassLinearTables.Code39.ContainsKey(c)))
            return PkPassBarcodeResult.Unsupported("the Code 39 message has a character outside A-Z, 0-9, space and -.$/+%");
        text = text.Replace("*", "", StringComparison.Ordinal);
        var bits = new StringBuilder();
        foreach (var c in "*" + text + "*")
        {
            var pattern = PkPassLinearTables.Code39[c];
            for (var i = 0; i < pattern.Length; i++)
            {
                var wide = pattern[i] == 'W';
                bits.Append(i % 2 == 0 ? '1' : '0', wide ? 2 : 1);
            }
            bits.Append('0'); // narrow inter-character gap
        }
        return Row(bits.ToString());
    }

    /// <summary>Codabar: digits and - $ : / . +, with A-D start/stop added when the message has none.</summary>
    public static PkPassBarcodeResult EncodeCodabar(byte[] data)
    {
        if (data.Length == 0)
            return PkPassBarcodeResult.Unsupported("the Codabar message is empty");
        var text = new string(data.Select(b => (char)b).ToArray()).ToUpperInvariant();
        if (text.Any(c => !PkPassLinearTables.Codabar.ContainsKey(c)))
            return PkPassBarcodeResult.Unsupported("the Codabar message has a character outside 0-9, -$:/.+ and A-D");
        static bool End(char c) => c is 'A' or 'B' or 'C' or 'D';
        if (!End(text[0]))
            text = "A" + text;
        if (!End(text[^1]))
            text += "A";
        var bits = new StringBuilder();
        foreach (var c in text)
        {
            var pattern = PkPassLinearTables.Codabar[c];
            for (var i = 0; i < pattern.Length; i++)
                bits.Append(i % 2 == 0 ? '1' : '0', pattern[i] == '1' ? 2 : 1);
            bits.Append('0'); // narrow gap between characters
        }
        return Row(bits.ToString());
    }

    /// <summary>EAN-13: 12 digits (the check digit is computed) or 13 digits with a valid check digit.</summary>
    public static PkPassBarcodeResult EncodeEan13(byte[] data)
    {
        if (data.Length is not (12 or 13) || data.Any(b => b is < (byte)'0' or > (byte)'9'))
            return PkPassBarcodeResult.Unsupported("the EAN-13 message is not 12 or 13 digits");
        var digits = new string(data.Select(b => (char)b).ToArray());
        var check = EanCheckDigit(digits[..12]);
        if (digits.Length == 12)
            digits += (char)('0' + check);
        else if (digits[12] - '0' != check)
            return PkPassBarcodeResult.Unsupported("the EAN-13 check digit is wrong");
        var parity = PkPassLinearTables.EanParity[digits[0] - '0'];
        var bits = new StringBuilder("101");
        for (var i = 0; i < 6; i++)
        {
            var digit = digits[1 + i] - '0';
            bits.Append(parity[i] == 'L' ? PkPassLinearTables.EanL[digit] : PkPassLinearTables.EanG[digit]);
        }
        bits.Append("01010");
        for (var i = 0; i < 6; i++)
            bits.Append(PkPassLinearTables.EanR[digits[7 + i] - '0']);
        bits.Append("101");
        return Row(bits.ToString(), 9);
    }

    /// <summary>Interleaved 2 of 5: digits only, an odd count gets a leading zero.</summary>
    public static PkPassBarcodeResult EncodeI2of5(byte[] data)
    {
        if (data.Length == 0 || data.Any(b => b is < (byte)'0' or > (byte)'9'))
            return PkPassBarcodeResult.Unsupported("the Interleaved 2 of 5 message is not digits");
        var text = new string(data.Select(b => (char)b).ToArray());
        if (text.Length % 2 == 1)
            text = "0" + text;
        if (text.Length > 80)
            return PkPassBarcodeResult.Unsupported("the Interleaved 2 of 5 message is too long");
        var bits = new StringBuilder("1010");
        for (var i = 0; i < text.Length; i += 2)
        {
            var bars = PkPassLinearTables.I2of5[text[i] - '0'];
            var spaces = PkPassLinearTables.I2of5[text[i + 1] - '0'];
            for (var j = 0; j < 5; j++)
            {
                bits.Append('1', bars[j] == '1' ? 2 : 1);
                bits.Append('0', spaces[j] == '1' ? 2 : 1);
            }
        }
        bits.Append("1101");
        return Row(bits.ToString());
    }

    internal static int EanCheckDigit(string twelve)
    {
        var sum = 0;
        for (var i = 0; i < twelve.Length; i++)
            sum += (twelve[i] - '0') * (i % 2 == 0 ? 1 : 3);
        return (10 - (sum % 10)) % 10;
    }

    private static PkPassBarcodeResult Row(string bits, int quietZone = QuietZone) =>
        PkPassBarcodeResult.Ok(PkPassBarcodeMatrix.FromRows([new string('0', quietZone) + bits + new string('0', quietZone)]));
}
