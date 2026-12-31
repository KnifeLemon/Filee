// Magic Lantern raw video (.mlv, #2057), recorded by Canon cameras with that add-on: every frame is what the sensor
// saw, without white balance, colours or brightness curve. FFmpeg reads the frames and joins the colour filter's dots
// but does no more, which looks dark and green. What is missing is worked out here from the file's own numbers (black
// and white level, the camera's colour matrix), the way dcraw does, as an FFmpeg filter.

using System.Buffers.Binary;
using System.Globalization;

namespace Filee.Engines.Media;

/// <param name="Black">The sensor's value for black, 0 … 1 of the values FFmpeg gives.</param>
/// <param name="White">The same for white.</param>
/// <param name="CameraMatrix">XYZ to camera colours in daylight (D65), row by row; null when the file has none to use.</param>
internal sealed record MlvDevelopment(double Black, double White, double[]? CameraMatrix)
{
    private const int BlockHeader = 16, RawInfoSize = 180;

    /// <summary>Linear sRGB to XYZ (D65).</summary>
    private static readonly double[] XyzOfRgb =
        [0.412453, 0.357580, 0.180423, 0.212671, 0.715160, 0.072169, 0.019334, 0.119193, 0.950227];

    /// <summary>Reads the RAWI block, which comes before the first frame.</summary>
    /// <exception cref="InvalidDataException">The file is no MLV, or holds no raw video.</exception>
    public static MlvDevelopment Read(string path)
    {
        using var file = File.OpenRead(path);
        Span<byte> block = stackalloc byte[RawInfoSize];
        var losslessJpeg = false;
        for (var first = true; file.ReadAtLeast(block[..BlockHeader], BlockHeader, throwOnEndOfStream: false) == BlockHeader; first = false)
        {
            var size = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);
            if (first != block.StartsWith("MLVI"u8) || size < BlockHeader || block.StartsWith("VIDF"u8))
                break;
            var end = file.Position - BlockHeader + size;
            var rest = block[BlockHeader..(int)Math.Min(size, RawInfoSize)];
            if (file.ReadAtLeast(rest, rest.Length, throwOnEndOfStream: false) < rest.Length)
                break;
            if (first && size >= 34)
                losslessJpeg = (BinaryPrimitives.ReadUInt16LittleEndian(block[32..]) & 0x20) != 0;
            if (block.StartsWith("RAWI"u8) && size >= RawInfoSize)
                return Of(block, losslessJpeg);
            file.Position = end;
        }
        throw new InvalidDataException("This MLV file holds no raw video.");
    }

    private static MlvDevelopment Of(ReadOnlySpan<byte> block, bool losslessJpeg)
    {
        var numbers = block.ToArray();
        int At(int offset) => BinaryPrimitives.ReadInt32LittleEndian(numbers.AsSpan(offset));

        var matrix = new double[9];
        for (var i = 0; i < 9; i++)
            matrix[i] = (double)At(104 + 8 * i) / At(108 + 8 * i);
        var usable = matrix.All(double.IsFinite) && Inverse(matrix) is not null ? matrix : null;

        // FFmpeg already stretches a compressed (lossless JPEG) frame from black to white.
        if (losslessJpeg)
            return new MlvDevelopment(0, 1, usable);
        var (bits, black, white) = (At(44), At(48), At(52));
        if (bits is < 8 or > 16 || black < 0 || white <= black || white >= 1 << bits)
            throw new InvalidDataException("This MLV file's raw video has no usable black and white level.");
        return new MlvDevelopment(black / (double)(1 << bits), white / (double)(1 << bits), usable);
    }

    /// <summary>
    /// Daylight gains for red, green and blue (the smallest is 1, so white stays white where the sensor was full), and
    /// the matrix from balanced camera colours to linear BT.709, whose rows add up to 1: grey stays grey.
    /// </summary>
    /// <remarks>
    /// shortcut: always daylight, since the gains a file states count only for a custom white balance; read the WBAL
    /// block's Kelvin when lamp light should turn out neutral.
    /// </remarks>
    internal (double[] Gains, double[] Matrix) Colours()
    {
        if (CameraMatrix is null)
            return ([1, 1, 1], [1, 0, 0, 0, 1, 0, 0, 0, 1]);
        var camera = new double[9];
        for (var row = 0; row < 3; row++)
            for (var column = 0; column < 3; column++)
                for (var k = 0; k < 3; k++)
                    camera[row * 3 + column] += CameraMatrix[row * 3 + k] * XyzOfRgb[k * 3 + column];
        double[] white = [.. Enumerable.Range(0, 3).Select(row => camera[row * 3] + camera[row * 3 + 1] + camera[row * 3 + 2])];
        if (white.Any(sum => sum <= 0) || Inverse([.. camera.Select((value, i) => value / white[i / 3])]) is not { } matrix)
            return ([1, 1, 1], [1, 0, 0, 0, 1, 0, 0, 0, 1]);
        return ([.. white.Select(sum => white.Max() / sum)], matrix);
    }

    /// <summary>The filter that makes ordinary 10-bit BT.709 video of the frames.</summary>
    public string Filter()
    {
        var (gains, matrix) = Colours();
        const string channels = "rgb";
        // By way of rgb48le: straight to planar RGB, FFmpeg goes through 8 bits. The matrix is halved and doubled again
        // after it, as the mixer takes no factor above 2.
        var levels = string.Join(':', channels.Select((c, i) => Invariant($"{c}='65535*clip((val/65535-{Black:0.######})*{gains[i] / (White - Black):0.######},0,1)'")));
        var mix = string.Join(':', matrix.Select((value, i) => Invariant($"{channels[i / 3]}{channels[i % 3]}={value / 2:0.######}")));
        const string curve = "'65535*clip(if(lt(val/32767.5,0.018),4.5*val/32767.5,1.099*pow(val/32767.5,0.45)-0.099),0,1)'";
        return $"format=rgb48le,format=gbrp16le,lutrgb={levels},colorchannelmixer={mix},lutrgb=r={curve}:g={curve}:b={curve},"
            + "scale=out_color_matrix=bt709:out_range=tv,format=yuv422p10le,setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709";
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    /// <summary>The inverse of a 3 × 3 matrix, or null when it has none.</summary>
    private static double[]? Inverse(double[] m)
    {
        double[] cofactors =
        [
            m[4] * m[8] - m[5] * m[7], m[2] * m[7] - m[1] * m[8], m[1] * m[5] - m[2] * m[4],
            m[5] * m[6] - m[3] * m[8], m[0] * m[8] - m[2] * m[6], m[2] * m[3] - m[0] * m[5],
            m[3] * m[7] - m[4] * m[6], m[1] * m[6] - m[0] * m[7], m[0] * m[4] - m[1] * m[3],
        ];
        var determinant = m[0] * cofactors[0] + m[1] * cofactors[3] + m[2] * cofactors[6];
        return Math.Abs(determinant) < 1e-6 ? null : [.. cofactors.Select(value => value / determinant)];
    }
}
