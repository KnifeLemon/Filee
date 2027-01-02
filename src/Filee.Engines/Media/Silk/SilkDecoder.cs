// SILK v3 fixed-point speech decoder: range-coded parameter extraction, excitation pulses, long- and short-term
// synthesis, post-filtering and frame handling for 8, 12, 16 and 24 kHz internal streams.

using Filee.Core.Conversion;

namespace Filee.Engines.Media.Silk;

internal sealed partial class SilkDecoder
{
    private const int MaxFrameLength = 480;
    private const int MaxLpcOrder = 16;
    private const int MinLpcOrder = 10;
    private const int SubframeCount = 4;
    private const int LtpOrder = 5;
    private const int ShellFrameLength = 16;
    private const int MaxPulses = 18;
    private const int RateLevels = 10;
    private const int MaxArithmeticBytes = 1024;
    private const int MaxFramesPerPacket = 5;
    private const int MaxInternalSampleRateKHz = 24;
    private const int FrameLengthMs = 20;
    private const int ShellCodecBlocks = MaxFrameLength / ShellFrameLength;
    private const int MinGainDb = 6;
    private const int MaxGainDb = 86;
    private const int GainLevels = 64;
    private const int MinDeltaGainQuant = -4;
    private const int MaxDeltaGainQuant = 40;
    private const int BweAfterLossQ16 = 63570;
    private const int GainOffset = ((MinGainDb * 128) / 6) + (16 * 128);
    private const int InverseGainScaleQ16 = (65536 * (((MaxGainDb - MinGainDb) * 128) / 6)) / (GainLevels - 1);

    private readonly SilkRangeDecoder _rc = new();
    private readonly int[] _sLtpQ16 = new int[2 * MaxFrameLength];
    private readonly int[] _sLpcQ14 = new int[(MaxFrameLength / SubframeCount) + MaxLpcOrder];
    private readonly int[] _excQ10 = new int[MaxFrameLength];
    private readonly int[] _resQ10 = new int[MaxFrameLength];
    private readonly short[] _outBuf = new short[2 * MaxFrameLength];
    private readonly int[] _prevNlsfQ15 = new int[MaxLpcOrder];
    private readonly int[] _hpState = new int[2];
    private readonly int[] _cngExcBufQ10 = new int[MaxFrameLength];
    private readonly int[] _cngSmthNlsfQ15 = new int[MaxLpcOrder];
    private readonly int[] _cngSynthState = new int[MaxLpcOrder];
    private readonly int[] _plcLtpCoefQ14 = new int[LtpOrder];
    private readonly int[] _plcPrevLpcQ12 = new int[MaxLpcOrder];
    private readonly int[] _plcPrevGainQ16 = new int[SubframeCount];

    private int _prevInvGainQ16;
    private int _lagPrev;
    private int _lastGainIndex;
    private int _typeOffsetPrev;
    private int _fsKHz;
    private int _frameLength;
    private int _subfrLength;
    private int _lpcOrder;
    private int _firstFrameAfterReset;
    private int _nBytesLeft;
    private int _nFramesDecoded;
    private int _nFramesInPacket;
    private int _frameTermination;
    private int _vadFlag;
    private int[] _hpA = [];
    private int[] _hpB = [];

    // Comfort noise generation state.
    private int _cngSmthGainQ16;
    private int _cngRandSeed;
    private int _cngFsKHz;

    // Packet loss concealment state.
    private int _lossCnt;
    private int _prevSigtype;
    private int _plcPitchLQ8;
    private int _plcLastFrameLost;
    private int _plcRandSeed;
    private int _plcRandScaleQ14;
    private int _plcConcEnergy;
    private int _plcConcEnergyShift;
    private int _plcPrevLtpScaleQ14;
    private int _plcFsKHz;
    private int _framesPerPacket = 1;

    public SilkDecoder()
    {
        ResetDecoder();
    }

    public int SampleRateHz => _fsKHz * 1000;

    public int FrameLength => _frameLength;

    public int FramesInPacket => _nFramesInPacket;

    /// <summary>Decodes one length-prefixed packet, invoking the callback for every 20 ms frame it contains.</summary>
    public void DecodePacket(byte[] payload, Action<short[]> emit)
    {
        if (payload.Length > MaxArithmeticBytes)
            throw Damaged();

        if (payload.Length == 0)
        {
            _nFramesDecoded = 0;
            for (var i = 0; i < _framesPerPacket; i++)
                emit(DecodeFrame(payload, 0, lost: true));
            return;
        }

        _nFramesDecoded = 0;
        while (true)
        {
            emit(DecodeFrame(payload, payload.Length, lost: false));
            if (_nBytesLeft > 0 && _frameTermination == 1 && _nFramesDecoded < MaxFramesPerPacket)
                continue;
            _nFramesInPacket = _nFramesDecoded;
            break;
        }
        _framesPerPacket = _nFramesInPacket;
    }

    private static ConversionRefusedException Damaged() => new("error.silk_damaged");

    private void ResetDecoder()
    {
        Array.Clear(_sLtpQ16);
        Array.Clear(_sLpcQ14);
        Array.Clear(_excQ10);
        Array.Clear(_resQ10);
        Array.Clear(_outBuf);
        Array.Clear(_prevNlsfQ15);
        Array.Clear(_hpState);
        Array.Clear(_cngExcBufQ10);
        Array.Clear(_cngSmthNlsfQ15);
        Array.Clear(_cngSynthState);
        Array.Clear(_plcLtpCoefQ14);
        Array.Clear(_plcPrevLpcQ12);
        Array.Clear(_plcPrevGainQ16);
        _fsKHz = 0;
        _prevInvGainQ16 = 0;
        _lagPrev = 0;
        _lastGainIndex = 0;
        _typeOffsetPrev = 0;
        _frameLength = 0;
        _subfrLength = 0;
        _lpcOrder = 0;
        _firstFrameAfterReset = 1;
        _nBytesLeft = 0;
        _nFramesDecoded = 0;
        _nFramesInPacket = 0;
        _frameTermination = 0;
        _vadFlag = 0;
        _cngSmthGainQ16 = 0;
        _cngRandSeed = 3176576;
        _cngFsKHz = 0;
        _lossCnt = 0;
        _prevSigtype = 0;
        _plcPitchLQ8 = 0;
        _plcLastFrameLost = 0;
        _plcRandSeed = 0;
        _plcRandScaleQ14 = 0;
        _plcConcEnergy = 0;
        _plcConcEnergyShift = 0;
        _plcPrevLtpScaleQ14 = 0;
        _plcFsKHz = 0;
        _framesPerPacket = 1;
        SetSampleRate(24);
        _firstFrameAfterReset = 1;
        _prevInvGainQ16 = 65536;
        ResetCng();
        ResetPlc();
    }

    private void SetSampleRate(int fsKHz)
    {
        if (_fsKHz == fsKHz)
            return;
        _fsKHz = fsKHz;
        _frameLength = FrameLengthMs * fsKHz;
        _subfrLength = (FrameLengthMs / SubframeCount) * fsKHz;
        if (fsKHz == 8)
        {
            _lpcOrder = MinLpcOrder;
        }
        else
        {
            _lpcOrder = MaxLpcOrder;
        }
        Array.Clear(_sLpcQ14);
        Array.Clear(_outBuf);
        Array.Clear(_prevNlsfQ15);
        _lagPrev = 100;
        _lastGainIndex = 1;
        _prevSigtype = 0;
        _firstFrameAfterReset = 1;
        switch (fsKHz)
        {
            case 24:
                _hpA = SilkTables.DecHpA24;
                _hpB = SilkTables.DecHpB24;
                break;
            case 16:
                _hpA = SilkTables.DecHpA16;
                _hpB = SilkTables.DecHpB16;
                break;
            case 12:
                _hpA = SilkTables.DecHpA12;
                _hpB = SilkTables.DecHpB12;
                break;
            default:
                _hpA = SilkTables.DecHpA8;
                _hpB = SilkTables.DecHpB8;
                break;
        }
    }

    private short[] DecodeFrame(byte[] payload, int nBytes, bool lost)
    {
        var ctrl = new SilkDecoderControl();
        var pulses = new int[MaxFrameLength];
        var length = _frameLength;
        if (!lost)
        {
            if (_nFramesDecoded == 0)
                _rc.Start(payload.AsSpan(0, nBytes));
            if (_rc.Error != 0)
                throw Damaged();

            DecodeParameters(ctrl, pulses);
            if (_rc.Error != 0)
                throw Damaged();

            _nFramesDecoded++;
            length = _frameLength;
            var decoded = new short[length];
            DecodeCore(ctrl, pulses, decoded);
            Plc(ctrl, decoded, length, lost: false);
            _lossCnt = 0;
            _prevSigtype = ctrl.Sigtype;
            _firstFrameAfterReset = 0;
            FinalizeFrame(ctrl, decoded, length);
            return decoded;
        }
        else
        {
            var concealed = new short[length];
            Plc(ctrl, concealed, length, lost: true);
            FinalizeFrame(ctrl, concealed, length);
            return concealed;
        }
    }

    private void FinalizeFrame(SilkDecoderControl ctrl, short[] frame, int length)
    {
        Array.Copy(frame, 0, _outBuf, 0, length);
        PlcGlueFrames(frame, length);
        Cng(ctrl, frame, length);
        Biquad(frame, length);
        _lagPrev = ctrl.PitchL[SubframeCount - 1];
    }

    private void DecodeParameters(SilkDecoderControl ctrl, int[] q)
    {
        if (_nFramesDecoded == 0)
        {
            var rateIndex = _rc.Decode(SilkTables.SamplingRatesCdf, 0, SilkTables.SamplingRatesCdfOffset);
            if (_rc.Error != 0)
                throw Damaged();
            if (rateIndex < 0 || rateIndex > 3)
                throw Damaged();
            SetSampleRate(SilkTables.SamplingRates[rateIndex]);
        }

        var typeOffset = _nFramesDecoded == 0
            ? _rc.Decode(SilkTables.TypeOffsetCdf, 0, SilkTables.TypeOffsetCdfOffset)
            : _rc.Decode(SilkTables.TypeOffsetJointCdf, _typeOffsetPrev * 5, SilkTables.TypeOffsetCdfOffset);
        ctrl.Sigtype = typeOffset >> 1;
        ctrl.QuantOffsetType = typeOffset & 1;
        _typeOffsetPrev = typeOffset;

        var gainIndices = new int[SubframeCount];
        gainIndices[0] = _nFramesDecoded == 0
            ? _rc.Decode(SilkTables.GainCdf, ctrl.Sigtype * 65, SilkTables.GainCdfOffset)
            : _rc.Decode(SilkTables.DeltaGainCdf, 0, SilkTables.DeltaGainCdfOffset);
        for (var i = 1; i < SubframeCount; i++)
            gainIndices[i] = _rc.Decode(SilkTables.DeltaGainCdf, 0, SilkTables.DeltaGainCdfOffset);
        DequantGains(ctrl.GainsQ16, gainIndices, _nFramesDecoded);

        var codebook = CodebookFor(ctrl.Sigtype);
        var nlsfIndices = new int[codebook.StageVectors.Length];
        for (var stage = 0; stage < nlsfIndices.Length; stage++)
            nlsfIndices[stage] = _rc.Decode(codebook.Cdf, codebook.CdfOffsets[stage], codebook.Middle[stage]);
        var nlsf = new int[MaxLpcOrder];
        DecodeNlsf(nlsf, codebook, nlsfIndices);

        ctrl.NlsfInterpCoefQ2 = _rc.Decode(SilkTables.NlsfInterpolationCdf, 0, SilkTables.NlsfInterpolationCdfOffset);
        if (_firstFrameAfterReset == 1)
            ctrl.NlsfInterpCoefQ2 = 4;

        SilkLpc.NlsfToAStable(ctrl.PredCoefQ12[1], nlsf, _lpcOrder);
        if (ctrl.NlsfInterpCoefQ2 < 4)
        {
            var nlsf0 = new int[MaxLpcOrder];
            for (var i = 0; i < _lpcOrder; i++)
                nlsf0[i] = _prevNlsfQ15[i] + ((ctrl.NlsfInterpCoefQ2 * (nlsf[i] - _prevNlsfQ15[i])) >> 2);
            SilkLpc.NlsfToAStable(ctrl.PredCoefQ12[0], nlsf0, _lpcOrder);
        }
        else
        {
            Array.Copy(ctrl.PredCoefQ12[1], ctrl.PredCoefQ12[0], _lpcOrder);
        }
        Array.Copy(nlsf, _prevNlsfQ15, _lpcOrder);
        if (_lossCnt != 0)
        {
            SilkLpc.Bwexpander(ctrl.PredCoefQ12[0], _lpcOrder, BweAfterLossQ16);
            SilkLpc.Bwexpander(ctrl.PredCoefQ12[1], _lpcOrder, BweAfterLossQ16);
        }

        if (ctrl.Sigtype == 0)
            DecodeVoicedParameters(ctrl);
        else
            DecodeUnvoicedParameters(ctrl);

        ctrl.Seed = _rc.Decode(SilkTables.SeedCdf, 0, SilkTables.SeedCdfOffset);
        DecodePulses(ctrl, q, _frameLength);
        _vadFlag = _rc.Decode(SilkTables.VadFlagCdf, 0, SilkTables.VadFlagCdfOffset);
        _frameTermination = _rc.Decode(SilkTables.FrameTerminationCdf, 0, SilkTables.FrameTerminationCdfOffset);

        if (_rc.Error != 0)
            throw Damaged();
        _nBytesLeft = _rc.BufferLength - _rc.BytesUsed();
        if (_nBytesLeft < 0)
            throw Damaged();
        if (_nBytesLeft == 0)
        {
            _rc.CheckAfterDecoding();
            if (_rc.Error != 0)
                throw Damaged();
        }
    }

    private SilkNlsfCodebook CodebookFor(int sigtype)
    {
        if (_fsKHz == 8)
            return sigtype == 0 ? SilkNlsf10Cb0.Codebook : SilkNlsf10Cb1.Codebook;
        return sigtype == 0 ? SilkNlsf16Cb0.Codebook : SilkNlsf16Cb1.Codebook;
    }

    private void DecodeNlsf(int[] nlsf, SilkNlsfCodebook codebook, int[] indices)
    {
        var order = codebook.Order;
        var offset0 = (codebook.StageOffsets[0] + indices[0]) * order;
        for (var i = 0; i < order; i++)
            nlsf[i] = codebook.Q15[offset0 + i];
        for (var stage = 1; stage < indices.Length; stage++)
        {
            var offset = (codebook.StageOffsets[stage] + indices[stage]) * order;
            for (var i = 0; i < order; i++)
                nlsf[i] += codebook.Q15[offset + i];
        }
        SilkLpc.StabilizeNlsf(nlsf, codebook.NDeltaMin, order);
    }

    private void DequantGains(int[] gainsQ16, int[] indices, int conditional)
    {
        for (var k = 0; k < SubframeCount; k++)
        {
            if (k == 0 && conditional == 0)
                _lastGainIndex = indices[k];
            else
                _lastGainIndex += indices[k] + MinDeltaGainQuant;
            var logValue = Math.Min(SilkMath.SmulWb(InverseGainScaleQ16, _lastGainIndex) + GainOffset, 3967);
            gainsQ16[k] = SilkMath.Log2Lin(logValue);
        }
    }

    private void DecodeVoicedParameters(SilkDecoderControl ctrl)
    {
        var lagIndex = _fsKHz switch
        {
            8 => _rc.Decode(SilkTables.PitchLagNbCdf, 0, SilkTables.PitchLagNbCdfOffset),
            12 => _rc.Decode(SilkTables.PitchLagMbCdf, 0, SilkTables.PitchLagMbCdfOffset),
            16 => _rc.Decode(SilkTables.PitchLagWbCdf, 0, SilkTables.PitchLagWbCdfOffset),
            _ => _rc.Decode(SilkTables.PitchLagSwbCdf, 0, SilkTables.PitchLagSwbCdfOffset),
        };
        var contourIndex = _fsKHz == 8
            ? _rc.Decode(SilkTables.PitchContourNbCdf, 0, SilkTables.PitchContourNbCdfOffset)
            : _rc.Decode(SilkTables.PitchContourCdf, 0, SilkTables.PitchContourCdfOffset);
        DecodePitch(lagIndex, contourIndex, ctrl.PitchL, _fsKHz);

        ctrl.PerIndex = _rc.Decode(SilkTables.LtpPerIndexCdf, 0, SilkTables.LtpPerIndexCdfOffset);
        var per = Math.Clamp(ctrl.PerIndex, 0, 2);
        var cdf = per switch { 0 => SilkTables.LtpGainCdf0, 1 => SilkTables.LtpGainCdf1, _ => SilkTables.LtpGainCdf2 };
        var table = per switch { 0 => SilkTables.LtpGainVq0, 1 => SilkTables.LtpGainVq1, _ => SilkTables.LtpGainVq2 };
        var offset = SilkTables.LtpGainCdfOffsets[per];
        for (var k = 0; k < SubframeCount; k++)
        {
            var gainIndex = _rc.Decode(cdf, 0, offset);
            for (var i = 0; i < LtpOrder; i++)
                ctrl.LtpCoefQ14[k * LtpOrder + i] = table[gainIndex * LtpOrder + i];
        }
        var scaleIndex = _rc.Decode(SilkTables.LtpScaleCdf, 0, SilkTables.LtpScaleCdfOffset);
        ctrl.LtpScaleQ14 = SilkTables.LtpScalesQ14[Math.Clamp(scaleIndex, 0, 2)];
    }

    private static void DecodeUnvoicedParameters(SilkDecoderControl ctrl)
    {
        Array.Clear(ctrl.PitchL);
        Array.Clear(ctrl.LtpCoefQ14);
        ctrl.PerIndex = 0;
        ctrl.LtpScaleQ14 = 0;
    }

    private static void DecodePitch(int lagIndex, int contourIndex, int[] pitchLags, int fsKHz)
    {
        var lag = (2 * fsKHz) + lagIndex;
        if (fsKHz == 8)
        {
            for (var i = 0; i < SubframeCount; i++)
                pitchLags[i] = lag + SilkTables.CbLagsStage2[i * 11 + contourIndex];
        }
        else
        {
            for (var i = 0; i < SubframeCount; i++)
                pitchLags[i] = lag + SilkTables.CbLagsStage3[i * 34 + contourIndex];
        }
    }

    private void DecodePulses(SilkDecoderControl ctrl, int[] q, int frameLength)
    {
        ctrl.RateLevelIndex = _rc.Decode(
            SilkTables.RateLevelsCdf, ctrl.Sigtype * RateLevels, SilkTables.RateLevelsCdfOffset);
        var rateLevel = Math.Clamp(ctrl.RateLevelIndex, 0, RateLevels - 1);
        var blocks = frameLength / ShellFrameLength;
        var sumPulses = new int[ShellCodecBlocks];
        var shifts = new int[ShellCodecBlocks];
        for (var i = 0; i < blocks; i++)
        {
            shifts[i] = 0;
            var row = rateLevel * 21;
            sumPulses[i] = _rc.Decode(SilkTables.PulsesPerBlockCdf, row, SilkTables.PulsesPerBlockCdfOffset);
            while (sumPulses[i] == MaxPulses + 1)
            {
                shifts[i]++;
                if (shifts[i] > 15)
                    throw Damaged();
                sumPulses[i] = _rc.Decode(
                    SilkTables.PulsesPerBlockCdf, (RateLevels - 1) * 21, SilkTables.PulsesPerBlockCdfOffset);
            }
        }

        for (var i = 0; i < blocks; i++)
        {
            var start = i * ShellFrameLength;
            if (sumPulses[i] > 0)
            {
                DecodeShell(q, start, sumPulses[i]);
            }
            else
            {
                Array.Clear(q, start, ShellFrameLength);
            }
        }

        for (var i = 0; i < blocks; i++)
        {
            if (shifts[i] <= 0)
                continue;
            var start = i * ShellFrameLength;
            for (var k = 0; k < ShellFrameLength; k++)
            {
                var absQ = q[start + k];
                for (var j = 0; j < shifts[i]; j++)
                {
                    absQ <<= 1;
                    absQ += _rc.Decode(SilkTables.LsbCdf, 0, 1);
                }
                q[start + k] = absQ;
            }
        }

        var signIndex = ((RateLevels - 1) * ((ctrl.Sigtype << 1) + ctrl.QuantOffsetType)) + rateLevel;
        var signCdf = new[] { 0, SilkTables.SignCdf[signIndex], 65535 };
        for (var i = 0; i < frameLength; i++)
        {
            if (q[i] <= 0)
                continue;
            var sign = _rc.Decode(signCdf, 0, 1);
            q[i] *= (sign << 1) - 1;
        }
    }

    private void DecodeShell(int[] q, int start, int pulses4)
    {
        Span<int> pulses3 = stackalloc int[2];
        Span<int> pulses2 = stackalloc int[4];
        Span<int> pulses1 = stackalloc int[8];
        Split(pulses3, 0, pulses4, SilkTables.ShellCodeTable3, MaxPulses);

        Split(pulses2, 0, pulses3[0], SilkTables.ShellCodeTable2, 12);

        Split(pulses1, 0, pulses2[0], SilkTables.ShellCodeTable1, 8);
        SplitLeaf(q, start + 0, pulses1[0]);
        SplitLeaf(q, start + 2, pulses1[1]);

        Split(pulses1, 2, pulses2[1], SilkTables.ShellCodeTable1, 8);
        SplitLeaf(q, start + 4, pulses1[2]);
        SplitLeaf(q, start + 6, pulses1[3]);

        Split(pulses2, 2, pulses3[1], SilkTables.ShellCodeTable2, 12);

        Split(pulses1, 4, pulses2[2], SilkTables.ShellCodeTable1, 8);
        SplitLeaf(q, start + 8, pulses1[4]);
        SplitLeaf(q, start + 10, pulses1[5]);

        Split(pulses1, 6, pulses2[3], SilkTables.ShellCodeTable1, 8);
        SplitLeaf(q, start + 12, pulses1[6]);
        SplitLeaf(q, start + 14, pulses1[7]);
    }

    private void Split(Span<int> children, int index, int pulses, int[] table, int maxPulses)
    {
        if (pulses < 0 || pulses > maxPulses)
            throw Damaged();
        if (pulses > 0)
        {
            var cdfOffset = SilkTables.ShellCodeOffsets[pulses];
            var first = _rc.Decode(table, cdfOffset, pulses >> 1);
            children[index] = first;
            children[index + 1] = pulses - first;
        }
        else
        {
            children[index] = 0;
            children[index + 1] = 0;
        }
    }

    private void SplitLeaf(int[] q, int start, int pulses)
    {
        if (pulses < 0 || pulses > 6)
            throw Damaged();
        if (pulses > 0)
        {
            var cdfOffset = SilkTables.ShellCodeOffsets[pulses];
            var first = _rc.Decode(SilkTables.ShellCodeTable0, cdfOffset, pulses >> 1);
            q[start] = first;
            q[start + 1] = pulses - first;
        }
        else
        {
            q[start] = 0;
            q[start + 1] = 0;
        }
    }

    private void DecodeCore(SilkDecoderControl ctrl, int[] q, short[] xq)
    {
        var frameLength = _frameLength;
        var subfrLength = _subfrLength;
        var lpcOrder = _lpcOrder;
        var offsetQ10 = SilkTables.QuantizationOffsetsQ10[(ctrl.Sigtype * 2) + ctrl.QuantOffsetType];
        var nlsfInterpolationFlag = ctrl.NlsfInterpCoefQ2 < 4 ? 1 : 0;

        var randSeed = ctrl.Seed;
        for (var i = 0; i < frameLength; i++)
        {
            randSeed = SilkMath.Rand(randSeed);
            var dither = randSeed >> 31;
            _excQ10[i] = (q[i] << 10) + offsetQ10;
            _excQ10[i] = (_excQ10[i] ^ dither) - dither;
            randSeed += q[i];
        }

        var sLtpBufIdx = frameLength;
        var sLtp = new short[MaxFrameLength];
        var vecQ10 = new int[subfrLength];
        var filtState = new int[MaxLpcOrder];
        for (var k = 0; k < SubframeCount; k++)
        {
            var aQ12 = ctrl.PredCoefQ12[k >> 1];
            var bQ14 = new int[LtpOrder];
            for (var i = 0; i < LtpOrder; i++)
                bQ14[i] = ctrl.LtpCoefQ14[k * LtpOrder + i];
            var gainQ16 = ctrl.GainsQ16[k];
            var sigtype = ctrl.Sigtype;
            var invGainQ16 = SilkMath.Inverse32VarQ(Math.Max(gainQ16, 1), 32);
            invGainQ16 = Math.Min(invGainQ16, SilkMath.Int16Max);
            var gainAdjQ16 = 1 << 16;
            if (invGainQ16 != _prevInvGainQ16)
                gainAdjQ16 = SilkMath.Div32VarQ(invGainQ16, _prevInvGainQ16, 16);

            if (_lossCnt != 0 && _prevSigtype == 0 && ctrl.Sigtype == 1 && k < 2)
            {
                Array.Clear(bQ14);
                bQ14[LtpOrder / 2] = 1 << 12;
                sigtype = 0;
                ctrl.PitchL[k] = _lagPrev;
            }

            var lag = 0;
            if (sigtype == 0)
            {
                lag = ctrl.PitchL[k];
                if ((k & (3 - (nlsfInterpolationFlag << 1))) == 0)
                {
                    var startIdx = frameLength - lag - lpcOrder - (LtpOrder / 2);
                    Array.Clear(filtState);
                    var inputOffset = startIdx + (k * subfrLength);
                    SilkLpc.MaPrediction(
                        _outBuf.AsSpan(inputOffset, frameLength - startIdx),
                        aQ12, filtState, sLtp.AsSpan(startIdx, frameLength - startIdx), frameLength - startIdx, lpcOrder);
                    var invGainQ32 = invGainQ16 << 16;
                    if (k == 0)
                        invGainQ32 = SilkMath.SmulWb(invGainQ32, ctrl.LtpScaleQ14) << 2;
                    for (var i = 0; i < lag + (LtpOrder / 2); i++)
                        _sLtpQ16[sLtpBufIdx - i - 1] = SilkMath.SmulWb(invGainQ32, sLtp[frameLength - i - 1]);
                }
                else if (gainAdjQ16 != 1 << 16)
                {
                    for (var i = 0; i < lag + (LtpOrder / 2); i++)
                        _sLtpQ16[sLtpBufIdx - i - 1] = SilkMath.SmulWw(gainAdjQ16, _sLtpQ16[sLtpBufIdx - i - 1]);
                }
            }

            for (var i = 0; i < MaxLpcOrder; i++)
                _sLpcQ14[i] = SilkMath.SmulWw(gainAdjQ16, _sLpcQ14[i]);
            _prevInvGainQ16 = invGainQ16;

            var subfrStart = k * subfrLength;
            if (sigtype == 0)
            {
                var predLagIdx = sLtpBufIdx - lag + (LtpOrder / 2);
                for (var i = 0; i < subfrLength; i++)
                {
                    var ltpPredQ14 = SilkMath.SmulWb(_sLtpQ16[predLagIdx], bQ14[0]);
                    ltpPredQ14 = SilkMath.SmlaWb(ltpPredQ14, _sLtpQ16[predLagIdx - 1], bQ14[1]);
                    ltpPredQ14 = SilkMath.SmlaWb(ltpPredQ14, _sLtpQ16[predLagIdx - 2], bQ14[2]);
                    ltpPredQ14 = SilkMath.SmlaWb(ltpPredQ14, _sLtpQ16[predLagIdx - 3], bQ14[3]);
                    ltpPredQ14 = SilkMath.SmlaWb(ltpPredQ14, _sLtpQ16[predLagIdx - 4], bQ14[4]);
                    predLagIdx++;
                    _resQ10[subfrStart + i] = _excQ10[subfrStart + i] + SilkMath.RshiftRound(ltpPredQ14, 4);
                    _sLtpQ16[sLtpBufIdx] = _resQ10[subfrStart + i] << 6;
                    sLtpBufIdx++;
                }
            }
            else
            {
                Array.Copy(_excQ10, subfrStart, _resQ10, subfrStart, subfrLength);
            }

            for (var i = 0; i < subfrLength; i++)
            {
                var lpcPredQ10 = 0;
                for (var j = 0; j < lpcOrder; j++)
                    lpcPredQ10 = SilkMath.SmlaWb(lpcPredQ10, _sLpcQ14[MaxLpcOrder + i - 1 - j], aQ12[j]);
                var value = _resQ10[subfrStart + i] + lpcPredQ10;
                vecQ10[i] = value;
                _sLpcQ14[MaxLpcOrder + i] = value << 4;
            }

            for (var i = 0; i < subfrLength; i++)
                _outBuf[frameLength + subfrStart + i] =
                    (short)SilkMath.Sat16(SilkMath.RshiftRound(SilkMath.SmulWw(vecQ10[i], gainQ16), 10));

            Array.Copy(_sLpcQ14, subfrLength, _sLpcQ14, 0, MaxLpcOrder);
        }
        Array.Copy(_outBuf, frameLength, xq, 0, frameLength);
    }

    private void Biquad(short[] frame, int length)
    {
        var s0 = _hpState[0];
        var s1 = _hpState[1];
        var a0Neg = -_hpA[0];
        var a1Neg = -_hpA[1];
        for (var k = 0; k < length; k++)
        {
            var in16 = frame[k];
            var out32 = s0 + (in16 * _hpB[0]);
            s0 = s1 + (in16 * _hpB[1]);
            s0 += SilkMath.SmulWb(out32, a0Neg) << 3;
            s1 = SilkMath.SmulWb(out32, a1Neg) << 3;
            s1 += in16 * _hpB[2];
            var tmp = SilkMath.RshiftRound(out32, 13) + 1;
            frame[k] = (short)SilkMath.Sat16(tmp);
        }
        _hpState[0] = s0;
        _hpState[1] = s1;
    }
}
