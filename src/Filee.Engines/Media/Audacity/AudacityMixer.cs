// Places a project's clips and sums them into a 32-bit float WAV, a chunk at a time. Sums over full scale stay as they
// are. Clips at another rate than the project's are resampled with a windowed sinc.

using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Filee.Engines.Media.Audacity;

/// <summary>Mixes a project down to a WAV file.</summary>
internal static class AudacityMixer
{
    private const int ChunkFrames = 1 << 16;
    private const int HeaderBytes = 44;
    private const double MaxSeconds = 12 * 3600;
    // Samples summed (times the filter's length when resampling) over all clips: overlapping clips can't ask for days.
    private const double MaxWork = 2e11;
    private const int ZeroCrossings = 16;
    private const int TableSteps = 512;

    private static readonly float[] Kernel = BuildKernel();

    /// <summary>A voice on the output's time line: frames <c>Start</c> up to <c>End</c>.</summary>
    private readonly record struct Placed(Voice Voice, long Start, long End);

    public static void Write(AudacityFile file, string path, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var project = file.Project;
        var channels = project.Stereo ? 2 : 1;
        var (placed, frames) = Place(project, channels, cancellationToken);

        using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        output.Write(Header(channels, project.Rate, frames));
        var mix = new float[ChunkFrames * channels];
        for (long from = 0; from < frames; from += ChunkFrames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = (int)Math.Min(ChunkFrames, frames - from);
            Array.Clear(mix);
            foreach (var voice in placed)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Add(file, voice, project.Rate, from, mix.AsSpan(0, count * channels), channels, cancellationToken);
            }
            output.Write(MemoryMarshal.AsBytes(mix.AsSpan(0, count * channels))); // every supported target is little-endian
            progress?.Report((double)(from + count) / frames);
        }
    }

    /// <summary>Where every voice lies, and the mix's length; refused before anything is written when it is too long.</summary>
    private static (List<Placed>, long Frames) Place(AudacityProject project, int channels, CancellationToken cancellationToken)
    {
        // The most a WAV's 32-bit sizes hold, and no more than half a day whatever the rate.
        var longest = Math.Min(MaxSeconds * project.Rate, (uint.MaxValue - HeaderBytes) / (4L * channels));
        var placed = new List<Placed>();
        double length = 0, work = 0;
        foreach (var voice in project.Voices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double start, end;
            if (voice.Rate == project.Rate)
            {
                var shift = Math.Round(voice.Offset * voice.Rate);
                (start, end) = (shift + voice.First, shift + voice.End);
            }
            else
            {
                start = Math.Round((voice.Offset + (double)voice.First / voice.Rate) * project.Rate);
                end = Math.Round((voice.Offset + (double)voice.End / voice.Rate) * project.Rate);
            }
            start = Math.Max(0, start); // what lies before zero is cut off
            // Before the empty test: a huge offset swallows the clip's length in the rounding of a double.
            if (end > longest)
                throw BinaryXml.TooLarge("the mix would be too long");
            if (end <= start)
                continue;
            var taps = voice.Rate == project.Rate ? 1 : 2 * ZeroCrossings * Math.Max(1, (double)voice.Rate / project.Rate);
            work += (end - start) * taps;
            if (work > MaxWork)
                throw BinaryXml.TooLarge("too much to mix");
            length = Math.Max(length, end);
            placed.Add(new Placed(voice, (long)start, (long)end));
        }
        return placed.Count > 0
            ? (placed, (long)length)
            : throw new Core.Conversion.ConversionRefusedException("error.audacity_no_audio");
    }

    private static void Add(AudacityFile file, Placed placed, int rate, long from, Span<float> mix, int channels,
        CancellationToken cancellationToken)
    {
        var voice = placed.Voice;
        var first = Math.Max(from, placed.Start);
        var end = Math.Min(from + mix.Length / channels, placed.End);
        if (first >= end)
            return;
        var samples = new float[end - first];
        if (voice.Rate == rate)
            Fill(file, voice, first - (long)Math.Round(voice.Offset * voice.Rate), samples, cancellationToken);
        else
            Resample(file, voice, rate, first, samples, cancellationToken);

        var envelope = voice.Envelope;
        var next = 0; // the first point after the current time
        for (var i = 0; i < samples.Length; i++)
        {
            if ((i & 4095) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            var sample = samples[i];
            if (envelope.Length > 0)
            {
                var time = (double)(first + i) / rate - voice.Offset;
                while (next < envelope.Length && envelope[next].Time <= time + 1e-9)
                    next++;
                sample *= (float)Level(envelope, next, time, voice.Linear);
            }

            var at = (int)(first - from + i) * channels;
            if (channels == 1)
            {
                mix[at] += sample * voice.Left;
                continue;
            }
            if (voice.Side != Side.Right)
                mix[at] += sample * voice.Left;
            if (voice.Side != Side.Left)
                mix[at + 1] += sample * voice.Right;
        }
    }

    private static double Level(EnvelopePoint[] points, int next, double time, bool linear)
    {
        if (next == 0)
            return points[0].Value;
        if (next == points.Length)
            return points[^1].Value;
        var (a, b) = (points[next - 1], points[next]);
        var part = Math.Clamp((time - a.Time) / (b.Time - a.Time), 0, 1);
        if (linear)
            return a.Value + (b.Value - a.Value) * part;
        var (low, high) = (Math.Max(a.Value, 1e-7), Math.Max(b.Value, 1e-7));
        return low * Math.Pow(high / low, part);
    }

    /// <summary>The voice's samples from <paramref name="start"/> on; the caller stays inside the sequence.</summary>
    private static void Fill(AudacityFile file, Voice voice, long start, Span<float> target, CancellationToken cancellationToken)
    {
        var blocks = voice.Blocks;
        var (low, high) = (0, blocks.Length - 1);
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (blocks[middle].Start <= start)
                low = middle;
            else
                high = middle - 1;
        }

        for (var i = low; !target.IsEmpty && i < blocks.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var block = blocks[i];
            var within = start - block.Start;
            var count = (int)Math.Min(target.Length, block.Length - within);
            if (count <= 0)
                continue;
            if (block.Id <= 0)
                target[..count].Clear();
            else
                file.Read(block.Id, block.Length, cancellationToken).AsSpan((int)within, count).CopyTo(target);
            target = target[count..];
            start += count;
        }
    }

    private static void Resample(AudacityFile file, Voice voice, int rate, long first, Span<float> target, CancellationToken cancellationToken)
    {
        var step = (double)voice.Rate / rate;
        var cutoff = Math.Min(1, 1 / step); // below the lower of the two Nyquist frequencies
        var half = ZeroCrossings / cutoff;
        var origin = voice.Offset * voice.Rate;
        var start = first * step - origin;

        // The stretch of the sequence this piece needs; past its ends the first and last samples are held.
        var from = Math.Clamp((long)Math.Floor(start - half), 0, voice.Samples - 1);
        var to = Math.Clamp((long)Math.Ceiling(start + (target.Length - 1) * step + half), 0, voice.Samples - 1);
        var source = new float[to - from + 1];
        Fill(file, voice, from, source, cancellationToken);

        for (var i = 0; i < target.Length; i++)
        {
            if ((i & 1023) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            var position = (first + i) * step - origin;
            double sum = 0, weights = 0;
            for (var n = (long)Math.Ceiling(position - half); n <= position + half; n++)
            {
                var x = Math.Abs(n - position) * cutoff * TableSteps;
                var index = (int)x;
                if (index >= Kernel.Length - 1)
                    continue;
                var weight = Kernel[index] + (Kernel[index + 1] - Kernel[index]) * (x - index);
                sum += weight * source[Math.Clamp(n - from, 0, source.Length - 1)];
                weights += weight;
            }
            target[i] = (float)(sum / weights);
        }
    }

    /// <summary>A sinc under a Blackman window, one side, <see cref="TableSteps"/> values per zero crossing.</summary>
    private static float[] BuildKernel()
    {
        var kernel = new float[ZeroCrossings * TableSteps + 1];
        kernel[0] = 1;
        for (var i = 1; i < kernel.Length; i++)
        {
            var x = (double)i / TableSteps;
            var window = 0.42 + 0.5 * Math.Cos(Math.PI * x / ZeroCrossings) + 0.08 * Math.Cos(2 * Math.PI * x / ZeroCrossings);
            kernel[i] = (float)(Math.Sin(Math.PI * x) / (Math.PI * x) * window);
        }
        return kernel;
    }

    private static byte[] Header(int channels, int rate, long frames)
    {
        var data = (uint)(frames * channels * 4);
        var header = new byte[HeaderBytes];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), data + HeaderBytes - 8);
        "WAVEfmt "u8.CopyTo(header.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(20), 3); // IEEE float
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(22), (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), rate);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), rate * channels * 4);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(32), (short)(channels * 4));
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(34), 32);
        "data"u8.CopyTo(header.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40), data);
        return header;
    }
}
