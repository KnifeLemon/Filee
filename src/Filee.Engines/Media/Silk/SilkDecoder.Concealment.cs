// Packet loss concealment and comfort noise generation for the SILK v3 decoder: extrapolates a missing 20 ms frame
// from the previous pitch, gains and excitation, then smooths the transition back to decoded frames.

namespace Filee.Engines.Media.Silk;

internal sealed partial class SilkDecoder
{
    private const int BweCoefQ16 = 64880;
    private const int VPitchGainStartMinQ14 = 11469;
    private const int VPitchGainStartMaxQ14 = 15565;
    private const int MaxPitchLagMs = 18;
    private const int RandBufSize = 128;
    private const int RandBufMask = RandBufSize - 1;
    private const int PitchDriftFacQ16 = 655;
    private const int Log2InvLpcGainHighThres = 3;
    private const int Log2InvLpcGainLowThres = 8;
    private const int CngGainSmthQ16 = 4634;
    private const int CngNlsfSmthQ16 = 16348;
    private const int CngBufMaskMax = 255;

    private static readonly int[] HarmAttQ15 = [32440, 31130];
    private static readonly int[] PlcRandAttenuateVQ15 = [31130, 26214];
    private static readonly int[] PlcRandAttenuateUvQ15 = [32440, 29491];

    private void ResetPlc()
    {
        _plcPitchLQ8 = (_fsKHz * MaxPitchLagMs) << 8;
    }

    private void ResetCng()
    {
        var step = SilkMath.Int16Max / (_lpcOrder + 1);
        var acc = 0;
        for (var i = 0; i < _lpcOrder; i++)
        {
            acc += step;
            _cngSmthNlsfQ15[i] = acc;
        }
        _cngSmthGainQ16 = 0;
        _cngRandSeed = 3176576;
    }

    private void Plc(SilkDecoderControl ctrl, short[] signal, int length, bool lost)
    {
        if (_fsKHz != _plcFsKHz)
        {
            ResetPlc();
            _plcFsKHz = _fsKHz;
        }
        if (lost)
        {
            PlcConceal(ctrl, signal, length);
            _lossCnt++;
        }
        else
        {
            PlcUpdate(ctrl);
        }
    }

    private void PlcUpdate(SilkDecoderControl ctrl)
    {
        _prevSigtype = ctrl.Sigtype;
        var ltpGainQ14 = 0;
        if (ctrl.Sigtype == 0)
        {
            for (var j = 0; j * _subfrLength < ctrl.PitchL[SubframeCount - 1]; j++)
            {
                var tempGain = 0;
                for (var i = 0; i < LtpOrder; i++)
                    tempGain += ctrl.LtpCoefQ14[((SubframeCount - 1 - j) * LtpOrder) + i];
                if (tempGain > ltpGainQ14)
                {
                    ltpGainQ14 = tempGain;
                    Array.Copy(ctrl.LtpCoefQ14, (SubframeCount - 1 - j) * LtpOrder, _plcLtpCoefQ14, 0, LtpOrder);
                    _plcPitchLQ8 = ctrl.PitchL[SubframeCount - 1 - j] << 8;
                }
            }
            if (ltpGainQ14 < VPitchGainStartMinQ14)
            {
                var scaleQ10 = (VPitchGainStartMinQ14 << 10) / Math.Max(ltpGainQ14, 1);
                for (var i = 0; i < LtpOrder; i++)
                    _plcLtpCoefQ14[i] = (short)(SilkMath.SmulBb(_plcLtpCoefQ14[i], scaleQ10) >> 10);
            }
            else if (ltpGainQ14 > VPitchGainStartMaxQ14)
            {
                var scaleQ14 = (VPitchGainStartMaxQ14 << 14) / Math.Max(ltpGainQ14, 1);
                for (var i = 0; i < LtpOrder; i++)
                    _plcLtpCoefQ14[i] = (short)(SilkMath.SmulBb(_plcLtpCoefQ14[i], scaleQ14) >> 14);
            }
        }
        else
        {
            _plcPitchLQ8 = (_fsKHz * MaxPitchLagMs) << 8;
            Array.Clear(_plcLtpCoefQ14);
        }

        Array.Copy(ctrl.PredCoefQ12[1], _plcPrevLpcQ12, _lpcOrder);
        _plcPrevLtpScaleQ14 = ctrl.LtpScaleQ14;
        Array.Copy(ctrl.GainsQ16, _plcPrevGainQ16, SubframeCount);
    }

    private void PlcConceal(SilkDecoderControl ctrl, short[] signal, int length)
    {
        var frameLength = _frameLength;
        var subfrLength = _subfrLength;
        var lpcOrder = _lpcOrder;

        Array.Copy(_sLtpQ16, frameLength, _sLtpQ16, 0, frameLength);
        SilkLpc.Bwexpander(_plcPrevLpcQ12, lpcOrder, BweCoefQ16);

        var excBuf = new short[2 * subfrLength];
        var ptr = 0;
        for (var k = SubframeCount / 2; k < SubframeCount; k++)
        {
            for (var i = 0; i < subfrLength; i++)
            {
                excBuf[ptr + i] = (short)SilkMath.RshiftRound(
                    SilkMath.SmulWw(_excQ10[i + (k * subfrLength)], _plcPrevGainQ16[k]), 10);
            }
            ptr += subfrLength;
        }

        SilkLpc.SumSqrShift(out var energy1, out var shift1, excBuf, subfrLength);
        SilkLpc.SumSqrShift(out var energy2, out var shift2, excBuf, subfrLength, subfrLength);
        var randOffset = (energy1 >> shift2) < (energy2 >> shift1)
            ? Math.Max(0, (3 * subfrLength) - RandBufSize)
            : Math.Max(0, frameLength - RandBufSize);

        var bQ14 = _plcLtpCoefQ14;
        var randScaleQ14 = _plcRandScaleQ14;
        var harmGainQ15 = HarmAttQ15[Math.Min(1, _lossCnt)];
        var randGainQ15 = _prevSigtype == 0
            ? PlcRandAttenuateVQ15[Math.Min(1, _lossCnt)]
            : PlcRandAttenuateUvQ15[Math.Min(1, _lossCnt)];

        if (_lossCnt == 0)
        {
            randScaleQ14 = 1 << 14;
            if (_prevSigtype == 0)
            {
                for (var i = 0; i < LtpOrder; i++)
                    randScaleQ14 -= bQ14[i];
                randScaleQ14 = Math.Max(3277, randScaleQ14);
                randScaleQ14 = (short)(SilkMath.SmulBb(randScaleQ14, _plcPrevLtpScaleQ14) >> 14);
            }
            else
            {
                _ = SilkLpc.InversePredictionGain(_plcPrevLpcQ12, lpcOrder, out var invGainQ30);
                var downScaleQ30 = Math.Min(1 << 30 >> Log2InvLpcGainHighThres, invGainQ30);
                downScaleQ30 = Math.Max(1 << 30 >> Log2InvLpcGainLowThres, downScaleQ30);
                downScaleQ30 <<= Log2InvLpcGainHighThres;
                randGainQ15 = SilkMath.SmulWb(downScaleQ30, randGainQ15) >> 14;
            }
        }

        var randSeed = _plcRandSeed;
        var lag = Math.Clamp(SilkMath.RshiftRound(_plcPitchLQ8, 8), 2 * _fsKHz, MaxPitchLagMs * _fsKHz);
        var sLtpBufIdx = frameLength;
        var sigQ10 = new int[frameLength];
        for (var k = 0; k < SubframeCount; k++)
        {
            var predLagIdx = sLtpBufIdx - lag + (LtpOrder / 2);
            var subfrOffset = k * subfrLength;
            for (var i = 0; i < subfrLength; i++)
            {
                randSeed = SilkMath.Rand(randSeed);
                var idx = (randSeed >> 25) & RandBufMask;
                var ltpPredQ14 = SilkMath.SmulWb(_sLtpQ16[predLagIdx], bQ14[0]);
                ltpPredQ14 = SilkMath.SmlaWb(ltpPredQ14, _sLtpQ16[predLagIdx - 1], bQ14[1]);
                ltpPredQ14 = SilkMath.SmlaWb(ltpPredQ14, _sLtpQ16[predLagIdx - 2], bQ14[2]);
                ltpPredQ14 = SilkMath.SmlaWb(ltpPredQ14, _sLtpQ16[predLagIdx - 3], bQ14[3]);
                ltpPredQ14 = SilkMath.SmlaWb(ltpPredQ14, _sLtpQ16[predLagIdx - 4], bQ14[4]);
                predLagIdx++;
                var lpcExcQ10 = SilkMath.SmulWb(_excQ10[randOffset + idx], randScaleQ14) << 2;
                lpcExcQ10 += SilkMath.RshiftRound(ltpPredQ14, 4);
                _sLtpQ16[sLtpBufIdx] = lpcExcQ10 << 6;
                sLtpBufIdx++;
                sigQ10[subfrOffset + i] = lpcExcQ10;
            }
            for (var j = 0; j < LtpOrder; j++)
                bQ14[j] = (short)(SilkMath.SmulBb(harmGainQ15, bQ14[j]) >> 15);
            randScaleQ14 = (short)(SilkMath.SmulBb(randScaleQ14, randGainQ15) >> 15);
            _plcPitchLQ8 += SilkMath.SmulWb(_plcPitchLQ8, PitchDriftFacQ16);
            _plcPitchLQ8 = Math.Min(_plcPitchLQ8, (_fsKHz * MaxPitchLagMs) << 8);
            lag = Math.Clamp(SilkMath.RshiftRound(_plcPitchLQ8, 8), 2 * _fsKHz, MaxPitchLagMs * _fsKHz);
        }

        for (var k = 0; k < SubframeCount; k++)
        {
            var subfrOffset = k * subfrLength;
            for (var i = 0; i < subfrLength; i++)
            {
                var lpcPredQ10 = 0;
                for (var j = 0; j < lpcOrder; j++)
                    lpcPredQ10 = SilkMath.SmlaWb(lpcPredQ10, _sLpcQ14[MaxLpcOrder + i - 1 - j], _plcPrevLpcQ12[j]);
                sigQ10[subfrOffset + i] += lpcPredQ10;
                _sLpcQ14[MaxLpcOrder + i] = sigQ10[subfrOffset + i] << 4;
            }
            Array.Copy(_sLpcQ14, subfrLength, _sLpcQ14, 0, MaxLpcOrder);
        }

        for (var i = 0; i < frameLength; i++)
        {
            signal[i] = (short)SilkMath.Sat16(
                SilkMath.RshiftRound(SilkMath.SmulWw(sigQ10[i], _plcPrevGainQ16[SubframeCount - 1]), 10));
        }

        _plcRandSeed = randSeed;
        _plcRandScaleQ14 = randScaleQ14;
        for (var i = 0; i < SubframeCount; i++)
            ctrl.PitchL[i] = lag;
    }

    private void PlcGlueFrames(short[] signal, int length)
    {
        if (_lossCnt != 0)
        {
            SilkLpc.SumSqrShift(out var energy, out var shift, signal, length);
            _plcConcEnergy = energy;
            _plcConcEnergyShift = shift;
            _plcLastFrameLost = 1;
        }
        else
        {
            if (_plcLastFrameLost != 0)
            {
                SilkLpc.SumSqrShift(out var energy, out var energyShift, signal, length);
                if (energyShift > _plcConcEnergyShift)
                    _plcConcEnergy >>= energyShift - _plcConcEnergyShift;
                else if (energyShift < _plcConcEnergyShift)
                    energy >>= _plcConcEnergyShift - energyShift;

                if (energy > _plcConcEnergy)
                {
                    var lz = SilkMath.Clz32(_plcConcEnergy) - 1;
                    _plcConcEnergy <<= lz;
                    energy >>= Math.Max(24 - lz, 0);
                    var fracQ24 = _plcConcEnergy / Math.Max(energy, 1);
                    var gainQ12 = SilkMath.SqrtApprox(fracQ24);
                    var slopeQ12 = ((1 << 12) - gainQ12) / length;
                    for (var i = 0; i < length; i++)
                    {
                        signal[i] = (short)((gainQ12 * signal[i]) >> 12);
                        gainQ12 += slopeQ12;
                        gainQ12 = Math.Min(gainQ12, 1 << 12);
                    }
                }
            }
            _plcLastFrameLost = 0;
        }
    }

    private void Cng(SilkDecoderControl ctrl, short[] signal, int length)
    {
        if (_fsKHz != _cngFsKHz)
        {
            ResetCng();
            _cngFsKHz = _fsKHz;
        }

        if (_lossCnt == 0 && _vadFlag == 0)
        {
            for (var i = 0; i < _lpcOrder; i++)
            {
                _cngSmthNlsfQ15[i] += SilkMath.SmulWb(_prevNlsfQ15[i] - _cngSmthNlsfQ15[i], CngNlsfSmthQ16);
            }
            var maxGain = 0;
            var subfr = 0;
            for (var i = 0; i < SubframeCount; i++)
            {
                if (ctrl.GainsQ16[i] > maxGain)
                {
                    maxGain = ctrl.GainsQ16[i];
                    subfr = i;
                }
            }
            Array.Copy(_cngExcBufQ10, 0, _cngExcBufQ10, _subfrLength, (SubframeCount - 1) * _subfrLength);
            Array.Copy(_excQ10, subfr * _subfrLength, _cngExcBufQ10, 0, _subfrLength);
            for (var i = 0; i < SubframeCount; i++)
                _cngSmthGainQ16 += SilkMath.SmulWb(ctrl.GainsQ16[i] - _cngSmthGainQ16, CngGainSmthQ16);
        }

        if (_lossCnt != 0)
        {
            var cngSig = new short[length];
            CngExcitation(cngSig, length);
            var lpcBuf = new int[MaxLpcOrder];
            SilkLpc.NlsfToAStable(lpcBuf, _cngSmthNlsfQ15, _lpcOrder);
            const int gainQ26 = 1 << 26;
            if (_lpcOrder == 16)
                SilkLpc.SynthesisOrder16(cngSig, lpcBuf, gainQ26, _cngSynthState, cngSig, length);
            else
                SilkLpc.SynthesisFilter(cngSig, lpcBuf, gainQ26, _cngSynthState, cngSig, length, _lpcOrder);
            for (var i = 0; i < length; i++)
                signal[i] = (short)SilkMath.Sat16(signal[i] + cngSig[i]);
        }
        else
        {
            Array.Clear(_cngSynthState, 0, _lpcOrder);
        }
    }

    private void CngExcitation(short[] residual, int length)
    {
        var mask = CngBufMaskMax;
        while (mask > length)
            mask >>= 1;
        var seed = _cngRandSeed;
        for (var i = 0; i < length; i++)
        {
            seed = SilkMath.Rand(seed);
            var idx = (seed >> 24) & mask;
            residual[i] = (short)SilkMath.Sat16(
                SilkMath.RshiftRound(SilkMath.SmulWw(_cngExcBufQ10[idx], _cngSmthGainQ16), 10));
        }
        _cngRandSeed = seed;
    }
}
