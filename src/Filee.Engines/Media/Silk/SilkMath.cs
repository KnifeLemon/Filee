// Fixed-point arithmetic helpers for the SILK v3 decoder: Q-format multiplies, rounding shifts, saturation and the
// public log/linear and square-root approximations the bitstream relies on. Arithmetic follows 32-bit two's complement.

using System.Numerics;

namespace Filee.Engines.Media.Silk;

internal static class SilkMath
{
    public const int Int16Max = 32767;
    public const int Int16Min = -32768;

    /// <summary>(a32 * (short)b32) >> 16 with the low 16 bits of a32 handled separately.</summary>
    public static int SmulWb(int a32, int b32)
    {
        var b = (short)b32;
        return ((a32 >> 16) * b) + (((a32 & 0xFFFF) * b) >> 16);
    }

    /// <summary>a32 + ((b32 * (short)c32) >> 16).</summary>
    public static int SmlaWb(int a32, int b32, int c32) => a32 + SmulWb(b32, c32);

    /// <summary>(a32 * (b32 >> 16)) >> 16, using the high half of b32.</summary>
    public static int SmulWt(int a32, int b32) =>
        ((a32 >> 16) * (b32 >> 16)) + (((a32 & 0xFFFF) * (b32 >> 16)) >> 16);

    /// <summary>a32 + ((b32 * (c32 >> 16)) >> 16).</summary>
    public static int SmlaWt(int a32, int b32, int c32) => a32 + SmulWt(b32, c32);

    /// <summary>(short)a32 * (short)b32.</summary>
    public static int SmulBb(int a32, int b32) => (short)a32 * (short)b32;

    /// <summary>a32 + (short)b32 * (short)c32, wrapping as a 32-bit integer.</summary>
    public static int SmlaBb(int a32, int b32, int c32) => unchecked(a32 + ((short)b32 * (short)c32));

    /// <summary>(a32 * b32) >> 16 with rounding of the low half.</summary>
    public static int SmulWw(int a32, int b32) => unchecked(SmulWb(a32, b32) + (a32 * RshiftRound(b32, 16)));

    /// <summary>a32 + ((b32 * c32) >> 16), rounding the low half.</summary>
    public static int SmlaWw(int a32, int b32, int c32) =>
        unchecked(SmlaWb(a32, b32, c32) + (b32 * RshiftRound(c32, 16)));

    /// <summary>(a32 * b32) >> 32 using a 64-bit intermediate.</summary>
    public static int Smmul(int a32, int b32) => (int)(((long)a32 * b32) >> 32);

    /// <summary>Signed arithmetic shift right with rounding of the dropped bits.</summary>
    public static int RshiftRound(int a, int shift) =>
        shift == 1 ? (a >> 1) + (a & 1) : ((a >> (shift - 1)) + 1) >> 1;

    /// <summary>64-bit variant of <see cref="RshiftRound"/>.</summary>
    public static long RshiftRound64(long a, int shift) =>
        shift == 1 ? (a >> 1) + (a & 1) : ((a >> (shift - 1)) + 1) >> 1;

    /// <summary>Clamp to signed 16-bit.</summary>
    public static int Sat16(int value) => Math.Clamp(value, Int16Min, Int16Max);

    /// <summary>Clamp to signed 32-bit.</summary>
    public static int Sat32(long value) => (int)Math.Clamp(value, int.MinValue, (long)int.MaxValue);

    /// <summary>Add two 32-bit integers with saturation.</summary>
    public static int AddSat32(int a, int b)
    {
        var sum = (long)a + b;
        return Sat32(sum);
    }

    /// <summary>Shift left but clamp first so the result cannot overflow.</summary>
    public static int LshiftSat32(int a, int shift)
    {
        var low = int.MinValue >> shift;
        var high = int.MaxValue >> shift;
        var limited = a > high ? high : a < low ? low : a;
        return limited << shift;
    }

    /// <summary>Number of leading zero bits in a 32-bit value.</summary>
    public static int Clz32(int value) => BitOperations.LeadingZeroCount((uint)value);

    /// <summary>Rotate a 32-bit value right by a possibly negative amount.</summary>
    public static int Ror32(int value, int rot)
    {
        var x = (uint)value;
        if (rot <= 0)
        {
            var m = (uint)(-rot);
            return (int)((x << (int)m) | (x >> (int)(32 - m)));
        }
        var r = (uint)rot;
        return (int)((x << (int)(32 - r)) | (x >> (int)r));
    }

    /// <summary>Integer square-root approximation used when fading out concealed frames.</summary>
    public static int SqrtApprox(int x)
    {
        if (x <= 0)
            return 0;
        var lz = Clz32(x);
        var fracQ7 = Ror32(x, 24 - lz) & 0x7F;
        var y = (lz & 1) != 0 ? 32768 : 46214;
        y >>= lz >> 1;
        y = SmlaWb(y, y, SmulBb(213, fracQ7));
        return y;
    }

    /// <summary>Approximation of 2^(inLog_Q7) on the log scale used for gain dequantization.</summary>
    public static int Log2Lin(int inLogQ7)
    {
        if (inLogQ7 < 0)
            return 0;
        if (inLogQ7 >= 31 << 7)
            return int.MaxValue;
        var output = 1 << (inLogQ7 >> 7);
        var fracQ7 = inLogQ7 & 0x7F;
        var poly = SmlaWb(fracQ7, fracQ7 * (128 - fracQ7), -174);
        return inLogQ7 < 2048
            ? output + ((output * poly) >> 7)
            : unchecked(output + ((output >> 7) * poly));
    }

    /// <summary>Approximation of 128 * log2(inLin).</summary>
    public static int Lin2Log(int inLin)
    {
        var lz = Clz32(inLin);
        var fracQ7 = Ror32(inLin, 24 - lz) & 0x7F;
        return ((31 - lz) << 7) + SmlaWb(fracQ7, fracQ7 * (128 - fracQ7), 179);
    }

    /// <summary>Approximation of (a32 &lt;&lt; Qres) / b32 with fixed precision.</summary>
    public static int Div32VarQ(int a32, int b32, int qres)
    {
        var aHeadrm = Clz32(Math.Abs(a32)) - 1;
        var a32Nrm = a32 << aHeadrm;
        var bHeadrm = Clz32(Math.Abs(b32)) - 1;
        var b32Nrm = b32 << bHeadrm;
        var b32Inv = (int.MaxValue >> 2) / (b32Nrm >> 16);
        var result = SmulWb(a32Nrm, b32Inv);
        a32Nrm = unchecked(a32Nrm - (Smmul(b32Nrm, result) << 3));
        result = SmlaWb(result, a32Nrm, b32Inv);
        var lshift = 29 + aHeadrm - bHeadrm - qres;
        if (lshift <= 0)
            return LshiftSat32(result, -lshift);
        return lshift < 32 ? result >> lshift : 0;
    }

    /// <summary>Approximation of (1 &lt;&lt; Qres) / b32 with fixed precision.</summary>
    public static int Inverse32VarQ(int b32, int qres)
    {
        var bHeadrm = Clz32(Math.Abs(b32)) - 1;
        var b32Nrm = b32 << bHeadrm;
        var b32Inv = (int.MaxValue >> 2) / (b32Nrm >> 16);
        var result = b32Inv << 16;
        var errQ32 = unchecked((-SmulWb(b32Nrm, b32Inv)) << 3);
        result = SmlaWw(result, errQ32, b32Inv);
        var lshift = 61 - bHeadrm - qres;
        if (lshift <= 0)
            return LshiftSat32(result, -lshift);
        return lshift < 32 ? result >> lshift : 0;
    }

    /// <summary>Next state of the linear congruential generator used for excitation dither.</summary>
    public static int Rand(int seed) => unchecked(907633515 + (seed * 196314165));
}
