// Linear prediction helpers for the SILK v3 decoder: LSF stabilization and conversion to LPC coefficients, bandwidth
// expansion, stability checks, synthesis filters and energy measurement.

namespace Filee.Engines.Media.Silk;

internal static class SilkLpc
{
    private const int A_LIMIT = 65520;
    private const int LsfCosTableSize = 128;

    /// <summary>Keeps all line spectral frequencies apart and inside the unit circle.</summary>
    public static void StabilizeNlsf(int[] nlsf, int[] ndeltaMin, int order)
    {
        const int maxLoops = 20;
        var loops = 0;
        for (; loops < maxLoops; loops++)
        {
            var minDiff = nlsf[0] - ndeltaMin[0];
            var index = 0;
            for (var i = 1; i <= order - 1; i++)
            {
                var diff = nlsf[i] - (nlsf[i - 1] + ndeltaMin[i]);
                if (diff < minDiff)
                {
                    minDiff = diff;
                    index = i;
                }
            }
            var lastDiff = (1 << 15) - (nlsf[order - 1] + ndeltaMin[order]);
            if (lastDiff < minDiff)
            {
                minDiff = lastDiff;
                index = order;
            }
            if (minDiff >= 0)
                return;

            if (index == 0)
            {
                nlsf[0] = ndeltaMin[0];
            }
            else if (index == order)
            {
                nlsf[order - 1] = (1 << 15) - ndeltaMin[order];
            }
            else
            {
                var minCenter = 0;
                for (var k = 0; k < index; k++)
                    minCenter += ndeltaMin[k];
                minCenter += ndeltaMin[index] >> 1;

                var maxCenter = 1 << 15;
                for (var k = order; k > index; k--)
                    maxCenter -= ndeltaMin[k];
                maxCenter -= ndeltaMin[index] - (ndeltaMin[index] >> 1);

                var rounded = SilkMath.RshiftRound(nlsf[index - 1] + nlsf[index], 1);
                var center = Math.Clamp(rounded, minCenter, maxCenter);
                nlsf[index - 1] = center - (ndeltaMin[index] >> 1);
                nlsf[index] = nlsf[index - 1] + ndeltaMin[index];
            }
        }

        // Fell through the main loop: sort and enforce the minimum spacing from both ends.
        for (var i = 1; i < order; i++)
        {
            var value = nlsf[i];
            var j = i - 1;
            while (j >= 0 && value < nlsf[j])
            {
                nlsf[j + 1] = nlsf[j];
                j--;
            }
            nlsf[j + 1] = value;
        }
        nlsf[0] = Math.Max(nlsf[0], ndeltaMin[0]);
        for (var i = 1; i < order; i++)
            nlsf[i] = Math.Max(nlsf[i], nlsf[i - 1] + ndeltaMin[i]);
        nlsf[order - 1] = Math.Min(nlsf[order - 1], (1 << 15) - ndeltaMin[order]);
        for (var i = order - 2; i >= 0; i--)
            nlsf[i] = Math.Min(nlsf[i], nlsf[i + 1] - ndeltaMin[i + 1]);
    }

    /// <summary>Converts normalized line spectral frequencies to monic whitening filter coefficients in Q12.</summary>
    public static void NlsfToA(int[] a, int[] nlsf, int order)
    {
        Span<int> cosLsfQ20 = stackalloc int[16];
        Span<int> p = stackalloc int[9];
        Span<int> q = stackalloc int[9];
        for (var k = 0; k < order; k++)
        {
            var fInt = nlsf[k] >> 8;
            var fFrac = nlsf[k] - (fInt << 8);
            var cosVal = SilkTables.LsfCosTableQ12[fInt];
            var delta = SilkTables.LsfCosTableQ12[fInt + 1] - cosVal;
            cosLsfQ20[k] = (cosVal << 8) + (delta * fFrac);
        }

        var half = order >> 1;
        FindPoly(p, cosLsfQ20, half);
        FindPoly(q, cosLsfQ20[1..], half);

        Span<int> a32 = stackalloc int[16];
        for (var k = 0; k < half; k++)
        {
            var pTmp = p[k + 1] + p[k];
            var qTmp = q[k + 1] - q[k];
            a32[k] = -SilkMath.RshiftRound(pTmp + qTmp, 9);
            a32[order - k - 1] = SilkMath.RshiftRound(qTmp - pTmp, 9);
        }

        for (var i = 0; i < 10; i++)
        {
            var maxAbs = 0;
            var maxIndex = 0;
            for (var k = 0; k < order; k++)
            {
                var abs = Math.Abs(a32[k]);
                if (abs > maxAbs)
                {
                    maxAbs = abs;
                    maxIndex = k;
                }
            }
            if (maxAbs <= SilkMath.Int16Max)
                break;
            maxAbs = Math.Min(maxAbs, 98369);
            var scQ16 = 65470 - ((65470 >> 2) * (maxAbs - SilkMath.Int16Max)
                / ((maxAbs * (maxIndex + 1)) >> 2));
            Bwexpander32(a32, order, scQ16);
        }

        for (var k = 0; k < order; k++)
            a[k] = (short)a32[k];
    }

    private static void FindPoly(Span<int> output, ReadOnlySpan<int> cosLsf, int halfOrder)
    {
        output[0] = 1 << 20;
        output[1] = -cosLsf[0];
        for (var k = 1; k < halfOrder; k++)
        {
            var ftmp = cosLsf[2 * k];
            output[k + 1] = (output[k - 1] << 1)
                - (int)SilkMath.RshiftRound64((long)ftmp * output[k], 20);
            for (var n = k; n > 1; n--)
                output[n] += output[n - 2] - (int)SilkMath.RshiftRound64((long)ftmp * output[n - 1], 20);
            output[1] -= ftmp;
        }
    }

    /// <summary>Converts LSF coefficients to LPC coefficients and keeps the filter stable.</summary>
    public static void NlsfToAStable(int[] aQ12, int[] nlsf, int order)
    {
        NlsfToA(aQ12, nlsf, order);
        var i = 0;
        for (; i < 20; i++)
        {
            if (InversePredictionGain(aQ12, order, out _) == 0)
                break;
            Bwexpander(aQ12, order, 65536 - (10 + i) * i);
        }
        if (i == 20)
        {
            for (var k = 0; k < order; k++)
                aQ12[k] = 0;
        }
    }

    /// <summary>Returns 1 when any pole is on or outside the unit circle, otherwise 0.</summary>
    public static int InversePredictionGain(int[] aQ12, int order, out int invGainQ30)
    {
        var a = new int[2][];
        a[0] = new int[16];
        a[1] = new int[16];
        var current = a[order & 1];
        for (var k = 0; k < order; k++)
            current[k] = aQ12[k] << 4;
        return InversePredictionGainQA(a, order, out invGainQ30);
    }

    private static int InversePredictionGainQA(int[][] a, int order, out int invGainQ30)
    {
        var current = a[order & 1];
        invGainQ30 = 1 << 30;
        for (var k = order - 1; k > 0; k--)
        {
            if (current[k] > A_LIMIT || current[k] < -A_LIMIT)
                return 1;
            var rcQ31 = -(current[k] << 15);
            var rcMult1Q30 = (int.MaxValue >> 1) - SilkMath.Smmul(rcQ31, rcQ31);
            var rcMult2Q16 = SilkMath.Inverse32VarQ(rcMult1Q30, 46);
            invGainQ30 = SilkMath.Smmul(invGainQ30, rcMult1Q30) << 2;

            var previous = current;
            current = a[k & 1];
            var headrm = SilkMath.Clz32(rcMult2Q16) - 1;
            rcMult2Q16 <<= headrm;
            for (var n = 0; n < k; n++)
            {
                var tmpQa = previous[n] - (SilkMath.Smmul(previous[k - n - 1], rcQ31) << 1);
                current[n] = SilkMath.Smmul(tmpQa, rcMult2Q16) << (16 - headrm);
            }
        }

        if (current[0] > A_LIMIT || current[0] < -A_LIMIT)
            return 1;
        var rcLast = -(current[0] << 15);
        var multLast = (int.MaxValue >> 1) - SilkMath.Smmul(rcLast, rcLast);
        invGainQ30 = SilkMath.Smmul(invGainQ30, multLast) << 2;
        return 0;
    }

    /// <summary>Chirps an AR filter (bandwidth expansion) with a Q16 factor.</summary>
    public static void Bwexpander(int[] ar, int order, int chirpQ16)
    {
        var chirpMinusOne = chirpQ16 - 65536;
        for (var i = 0; i < order - 1; i++)
        {
            ar[i] = (short)SilkMath.RshiftRound(chirpQ16 * ar[i], 16);
            chirpQ16 += SilkMath.RshiftRound(chirpQ16 * chirpMinusOne, 16);
        }
        ar[order - 1] = (short)SilkMath.RshiftRound(chirpQ16 * ar[order - 1], 16);
    }

    /// <summary>Chirps a Q-domain AR filter with a Q16 factor.</summary>
    public static void Bwexpander32(Span<int> ar, int order, int chirpQ16)
    {
        var tmpChirp = chirpQ16;
        for (var i = 0; i < order - 1; i++)
        {
            ar[i] = SilkMath.SmulWw(ar[i], tmpChirp);
            tmpChirp = SilkMath.SmulWw(chirpQ16, tmpChirp);
        }
        ar[order - 1] = SilkMath.SmulWw(ar[order - 1], tmpChirp);
    }

    /// <summary>Short-term synthesis filter of arbitrary even order (CNG path).</summary>
    public static void SynthesisFilter(short[] input, int[] aQ12, int gainQ26, int[] state, short[] output, int length, int order)
    {
        for (var k = 0; k < length; k++)
        {
            var acc = 0;
            for (var j = 0; j < order; j++)
                acc = SilkMath.SmlaWb(acc, state[order - 1 - j], aQ12[j]);
            acc = SilkMath.AddSat32(acc, SilkMath.SmulWb(gainQ26, input[k]));
            output[k] = (short)SilkMath.Sat16(SilkMath.RshiftRound(acc, 10));
            for (var j = 0; j < order - 1; j++)
                state[j] = state[j + 1];
            state[order - 1] = SilkMath.LshiftSat32(acc, 4);
        }
    }

    /// <summary>Short-term synthesis filter for order 16 (CNG path).</summary>
    public static void SynthesisOrder16(short[] input, int[] aQ12, int gainQ26, int[] state, short[] output, int length) =>
        SynthesisFilter(input, aQ12, gainQ26, state, output, length, 16);

    /// <summary>Whitening filter used before re-whitening long-term prediction state.</summary>
    public static void MaPrediction(ReadOnlySpan<short> input, int[] bQ12, int[] state, Span<short> output, int length, int order)
    {
        for (var k = 0; k < length; k++)
        {
            var in16 = input[k];
            var out32 = (in16 << 12) - state[0];
            out32 = SilkMath.RshiftRound(out32, 12);
            for (var d = 0; d < order - 1; d++)
                state[d] = SilkMath.SmlaBb(state[d + 1], in16, bQ12[d]);
            state[order - 1] = SilkMath.SmulBb(in16, bQ12[order - 1]);
            output[k] = (short)SilkMath.Sat16(out32);
        }
    }

    /// <summary>Sum of squares of a sample vector, shifted right as needed to fit a signed 32-bit integer.</summary>
    public static void SumSqrShift(out int energy, out int shift, short[] x, int len, int start = 0)
    {
        var nrg = 0;
        var i = 0;
        var shft = 0;
        var last = len - 1;
        while (i < last)
        {
            nrg = unchecked(nrg + (x[start + i] * x[start + i]));
            nrg = unchecked(nrg + (x[start + i + 1] * x[start + i + 1]));
            i += 2;
            if (nrg < 0)
            {
                nrg = (int)((uint)nrg >> 2);
                shft = 2;
                break;
            }
        }
        for (; i < last; i += 2)
        {
            var pair = unchecked((x[start + i] * x[start + i]) + (x[start + i + 1] * x[start + i + 1]));
            nrg = unchecked(nrg + (int)((uint)pair >> shft));
            if (nrg < 0)
            {
                nrg = (int)((uint)nrg >> 2);
                shft += 2;
            }
        }
        if (i == last)
            nrg = unchecked(nrg + (int)((uint)(x[start + i] * x[start + i]) >> shft));
        if ((nrg & unchecked((int)0xC0000000)) != 0)
        {
            nrg = (int)((uint)nrg >> 2);
            shft += 2;
        }
        energy = nrg;
        shift = shft;
    }
}
