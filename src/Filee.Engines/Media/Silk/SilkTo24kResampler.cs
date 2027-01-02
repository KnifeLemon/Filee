// Converts the 8, 12 and 16 kHz internal SILK output to the 24 kHz WAV rate with a Lanczos-windowed sinc
// interpolator, keeping filter history and one frame of lookahead so frame boundaries stay seamless.

namespace Filee.Engines.Media.Silk;

internal sealed class SilkTo24kResampler
{
    private const int OutputRate = 24000;
    private const int HalfWidth = 16;
    private readonly short[] _history = new short[HalfWidth];
    private short[]? _pending;
    private int _pendingFs;

    /// <summary>Adds a frame, returning the previous frame's resampled output once it can be completed.</summary>
    public short[]? Add(short[] frame, int fs)
    {
        if (_pending is not null && _pendingFs == fs)
        {
            var output = Process(_pending, frame, fs);
            _pending = frame;
            return output;
        }

        short[]? flushed = null;
        if (_pending is not null)
        {
            flushed = Process(_pending, null, _pendingFs);
            ResetHistory();
            _pending = null;
        }

        _pending = frame;
        _pendingFs = fs;
        return flushed;
    }

    /// <summary>Finishes the last pending frame using zero padding as its lookahead.</summary>
    public short[]? Finish()
    {
        if (_pending is null)
            return null;
        var output = Process(_pending, null, _pendingFs);
        _pending = null;
        ResetHistory();
        return output;
    }

    private void ResetHistory() => Array.Clear(_history);

    private void Remember(short[] frame)
    {
        if (frame.Length >= HalfWidth)
        {
            Array.Copy(frame, frame.Length - HalfWidth, _history, 0, HalfWidth);
        }
        else
        {
            Array.Copy(_history, frame.Length, _history, 0, HalfWidth - frame.Length);
            Array.Copy(frame, 0, _history, HalfWidth - frame.Length, frame.Length);
        }
    }

    private short[] Process(short[] frame, short[]? next, int fs)
    {
        var frameLength = frame.Length;
        var outLength = frameLength * OutputRate / fs;
        var combined = new short[HalfWidth + frameLength + HalfWidth + 1];
        Array.Copy(_history, 0, combined, 0, HalfWidth);
        Array.Copy(frame, 0, combined, HalfWidth, frameLength);
        if (next is not null)
            Array.Copy(next, 0, combined, HalfWidth + frameLength, Math.Min(next.Length, HalfWidth));
        var output = new short[outLength];
        var step = (double)fs / OutputRate;
        for (var n = 0; n < outLength; n++)
        {
            var pos = n * step;
            var baseIndex = (int)Math.Floor(pos);
            var t = pos - baseIndex;
            var sum = 0.0;
            for (var m = -HalfWidth + 1; m <= HalfWidth; m++)
            {
                var x = t - m;
                if (x <= -HalfWidth || x >= HalfWidth)
                    continue;
                var weight = Kernel(x);
                if (weight == 0)
                    continue;
                sum += combined[HalfWidth + baseIndex + m] * weight;
            }
            output[n] = (short)Math.Clamp((int)Math.Round(sum), short.MinValue, short.MaxValue);
        }
        Remember(frame);
        return output;
    }

    private static double Kernel(double x)
    {
        if (x == 0)
            return 1;
        if (Math.Abs(x) >= HalfWidth || Math.Abs(x - Math.Round(x)) < 1e-12)
            return 0;
        var px = Math.PI * x;
        return Math.Sin(px) / px * (Math.Sin(px / HalfWidth) / (px / HalfWidth));
    }
}
