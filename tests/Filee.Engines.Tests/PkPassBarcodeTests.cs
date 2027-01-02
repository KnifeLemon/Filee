// Barcode encoders of Wallet passes: the standard PDF417 pattern and error-correction example, the structure of every
// PDF417 pattern, Aztec finder/orientation/quiet zone, and the linear formats' sizes, check digit and refusals.

using System.Text;
using Filee.Engines.PkPass;

namespace Filee.Engines.Tests;

public class PkPassBarcodeTests
{
    [Fact]
    public void Pdf417_error_correction_matches_the_standard_example()
    {
        int[] data = [5, 453, 178, 121, 239];
        Assert.Equal([522, 568, 723, 809], PkPassPdf417.Generator(4));
        Assert.Equal([452, 327, 657, 619], PkPassPdf417.ErrorCorrection(data, 1));
        // The codeword polynomial vanishes at the generator roots 3^1..3^4 modulo 929.
        var codewords = data.Concat([452, 327, 657, 619]).ToArray();
        for (var i = 1; i <= 4; i++)
        {
            var root = 1;
            for (var power = 0; power < i; power++)
                root = root * 3 % 929;
            var value = 0;
            foreach (var codeword in codewords)
                value = ((value * root) + codeword) % 929;
            Assert.Equal(0, value);
        }
        Assert.Equal(0x1D5C0, PkPassPdf417Patterns.Pattern(0, 0));
        Assert.Equal(0x1EAF0, PkPassPdf417Patterns.Pattern(0, 1));
        Assert.Equal(0x1F57C, PkPassPdf417Patterns.Pattern(0, 2));
    }

    [Fact]
    public void Every_pdf417_pattern_has_four_bars_and_spaces_of_its_cluster()
    {
        for (var cluster = 0; cluster < 3; cluster++)
        {
            for (var codeword = 0; codeword < PkPassPdf417Patterns.CodewordCount; codeword++)
            {
                var pattern = PkPassPdf417Patterns.Pattern(cluster, codeword);
                var widths = new List<int>();
                var dark = true;
                var run = 0;
                for (var bit = 16; bit >= 0; bit--)
                {
                    var isDark = ((pattern >> bit) & 1) != 0;
                    if (isDark == dark)
                    {
                        run++;
                    }
                    else
                    {
                        widths.Add(run);
                        run = 1;
                        dark = !dark;
                    }
                }
                widths.Add(run);
                Assert.Equal(8, widths.Count);
                Assert.Equal(17, widths.Sum());
                Assert.All(widths, w => Assert.InRange(w, 1, 6));
                var expectedCluster = ((widths[0] - widths[2] + widths[4] - widths[6] + 9) % 9) / 3;
                Assert.Equal(cluster, expectedCluster);
            }
        }
    }

    [Fact]
    public void Pdf417_encodes_payloads_and_refuses_too_large_ones()
    {
        var result = PkPassPdf417.Encode(Encoding.ASCII.GetBytes("HELLO PDF417 12345"));
        Assert.Null(result.Error);
        Assert.NotNull(result.Matrix);
        Assert.True(result.Matrix!.Width >= 17 + 69);
        Assert.True(result.Matrix.Height >= 9);
        Assert.True(HasQuietBorder(result.Matrix, 2));
        // The start pattern 0x1FEA8 begins after the two quiet modules.
        for (var bit = 0; bit < 17; bit++)
            Assert.Equal(((0x1FEA8 >> (16 - bit)) & 1) != 0, result.Matrix[2 + bit, 2]);

        var tooLarge = PkPassPdf417.Encode(new byte[1200]);
        Assert.Null(tooLarge.Matrix);
        Assert.Contains("too large", tooLarge.Error);
        Assert.NotNull(PkPassPdf417.Encode(new byte[6]).Matrix);
        Assert.Equal(0x1BEF4, PkPassPdf417Patterns.Pattern(0, PkPassPdf417Patterns.CodewordCount - 1));
    }

    [Fact]
    public void Aztec_small_symbol_has_finder_orientation_marks_and_quiet_zone()
    {
        var result = PkPassAztec.Encode(Encoding.ASCII.GetBytes("HELLO"));
        Assert.Null(result.Error);
        var matrix = result.Matrix!;
        Assert.Equal((17, 17), (matrix.Width, matrix.Height));
        Assert.True(HasQuietBorder(matrix, 1));
        // Finder and orientation marks (quiet zone shifts every coordinate by one).
        Assert.True(matrix[8, 8]);   // centre
        Assert.False(matrix[7, 8]);  // first white ring
        Assert.True(matrix[6, 8]);   // second dark ring
        Assert.False(matrix[5, 8]);  // second white ring
        Assert.True(matrix[4, 8]);   // outer dark ring
        Assert.True(matrix[3, 3]);
        Assert.True(matrix[4, 3]);
        Assert.True(matrix[3, 4]);
        Assert.True(matrix[13, 3]);
        Assert.True(matrix[13, 4]);
        Assert.True(matrix[13, 12]);
        Assert.False(matrix[3, 13]);

        var larger = PkPassAztec.Encode(Enumerable.Range(0, 120).Select(i => (byte)('A' + i % 26)).ToArray());
        Assert.Null(larger.Error);
        Assert.True(larger.Matrix!.Width > matrix.Width);
        var tooLarge = PkPassAztec.Encode(new byte[2079]);
        Assert.Null(tooLarge.Matrix);
        Assert.Contains("too large", tooLarge.Error);
    }

    [Fact]
    public void Linear_barcodes_encode_known_formats_and_refuse_bad_payloads()
    {
        var code128 = PkPassLinearBarcodes.EncodeCode128(Encoding.ASCII.GetBytes("ABC123"));
        Assert.NotNull(code128.Matrix);
        Assert.Equal(1, code128.Matrix!.Height);
        Assert.True(code128.Matrix.Width > 40);
        Assert.True(HasQuietBorderRows(code128.Matrix, 10));
        Assert.Null(PkPassLinearBarcodes.EncodeCode128([0x01]).Matrix);

        var code39 = PkPassLinearBarcodes.EncodeCode39(Encoding.ASCII.GetBytes("ABC-123"));
        Assert.NotNull(code39.Matrix);
        Assert.True(code39.Matrix!.Width > 100);
        Assert.Null(PkPassLinearBarcodes.EncodeCode39(Encoding.ASCII.GetBytes("abc")).Matrix);

        var codabar = PkPassLinearBarcodes.EncodeCodabar(Encoding.ASCII.GetBytes("1234"));
        Assert.NotNull(codabar.Matrix);
        Assert.Null(PkPassLinearBarcodes.EncodeCodabar(Encoding.ASCII.GetBytes("12X4")).Matrix);

        Assert.Equal(1, PkPassLinearBarcodes.EanCheckDigit("400638133393"));
        var ean = PkPassLinearBarcodes.EncodeEan13(Encoding.ASCII.GetBytes("400638133393"));
        Assert.NotNull(ean.Matrix);
        Assert.Equal(113, ean.Matrix!.Width); // 95 modules and 9 quiet modules each side
        Assert.NotNull(PkPassLinearBarcodes.EncodeEan13(Encoding.ASCII.GetBytes("4006381333931")).Matrix);
        Assert.Null(PkPassLinearBarcodes.EncodeEan13(Encoding.ASCII.GetBytes("4006381333932")).Matrix);
        Assert.Null(PkPassLinearBarcodes.EncodeEan13(Encoding.ASCII.GetBytes("12345")).Matrix);

        var itfEven = PkPassLinearBarcodes.EncodeI2of5(Encoding.ASCII.GetBytes("1234"));
        var itfOdd = PkPassLinearBarcodes.EncodeI2of5(Encoding.ASCII.GetBytes("123"));
        Assert.NotNull(itfEven.Matrix);
        Assert.Equal(56, itfEven.Matrix!.Width);
        Assert.Equal(itfEven.Matrix.Width, itfOdd.Matrix!.Width); // odd count gets a leading zero
        Assert.Null(PkPassLinearBarcodes.EncodeI2of5(Encoding.ASCII.GetBytes("12A4")).Matrix);
    }

    [Fact]
    public void Unknown_barcode_format_is_reported()
    {
        var barcode = new PkPassBarcode("PKBarcodeFormatMaxiCode", PkPassBarcodeKind.Unknown, "X", [0x58], null);
        var result = PkPassBarcodes.Encode(barcode);
        Assert.Null(result.Matrix);
        Assert.Contains("not supported", result.Error);
    }

    private static bool HasQuietBorder(PkPassBarcodeMatrix matrix, int quiet)
    {
        for (var i = 0; i < quiet; i++)
        {
            for (var j = 0; j < matrix.Width; j++)
                if (matrix[j, i] || matrix[j, matrix.Height - 1 - i])
                    return false;
            for (var j = 0; j < matrix.Height; j++)
                if (matrix[i, j] || matrix[matrix.Width - 1 - i, j])
                    return false;
        }
        return true;
    }

    private static bool HasQuietBorderRows(PkPassBarcodeMatrix matrix, int quiet)
    {
        for (var x = 0; x < quiet; x++)
            if (matrix[x, 0] || matrix[matrix.Width - 1 - x, 0])
                return false;
        return true;
    }
}
