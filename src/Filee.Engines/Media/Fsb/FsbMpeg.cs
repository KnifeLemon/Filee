// Reads an FSB subsound's MPEG frames (lifting FMOD's frame padding) and has FFmpeg decode them to PCM.

using System.Buffers.Binary;
using System.Globalization;

namespace Filee.Engines.Media.Fsb;

internal static class FsbMpeg
{
    private static readonly int[] BitrateMpeg1Layer1 = [0, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448];
    private static readonly int[] BitrateMpeg1Layer2 = [0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384];
    private static readonly int[] BitrateMpeg1Layer3 = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
    private static readonly int[] BitrateMpeg2Layer1 = [0, 32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256];
    private static readonly int[] BitrateMpeg2Layer23 = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];

    public static async Task DecodeAsync(FsbFile file, FsbSample sample, FsbWavWriter writer, string workDirectory,
        CancellationToken cancellationToken)
    {
        var tools = FfmpegConverter.Locate() ?? throw FsbErrors.NeedsFfmpeg();
        var id = Guid.NewGuid().ToString("N");
        var container = Path.Combine(workDirectory, $"fsb-mpeg-{id}.mp3");
        var pcm = Path.Combine(workDirectory, $"fsb-mpeg-{id}.pcm");
        StripFrames(file, sample, container, cancellationToken);
        var args = new List<string>
        {
            "-hide_banner", "-nostdin", "-v", "error", "-y", "-i", container, "-map", "0:a:0", "-f", "s16le",
            "-acodec", "pcm_s16le", "-ar", sample.Rate.ToString(CultureInfo.InvariantCulture),
            "-ac", sample.Channels.ToString(CultureInfo.InvariantCulture), "-progress", "pipe:1", pcm,
        };
        var result = await FfmpegRunner.RunAsync(tools.Ffmpeg, args, null, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0 || !File.Exists(pcm))
            throw FsbErrors.Invalid();
        CopyPcm(pcm, sample, writer, cancellationToken);
    }

    private static void StripFrames(FsbFile file, FsbSample sample, string outputPath, CancellationToken cancellationToken)
    {
        var reader = file.OpenSample(sample);
        var position = 0L;
        var end = reader.Length;
        Span<byte> tag = stackalloc byte[10];
        while (end - position >= 10)
        {
            reader.ReadAt(position, tag);
            if (tag[0] != (byte)'I' || tag[1] != (byte)'D' || tag[2] != (byte)'3')
                break;
            if ((tag[6] | tag[7] | tag[8] | tag[9]) >= 0x80)
                throw FsbErrors.Invalid();
            var size = (long)tag[6] << 21 | (long)tag[7] << 14 | (long)tag[8] << 7 | tag[9];
            var skip = 10 + size + ((tag[5] & 0x10) != 0 ? 10 : 0);
            if (skip <= 10 || skip > end - position)
                throw FsbErrors.Invalid();
            position += skip;
        }

        var buffer = new byte[4096];
        using var output = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        var frames = 0;
        Span<byte> header = stackalloc byte[4];
        while (position + 4 <= end)
        {
            cancellationToken.ThrowIfCancellationRequested();
            reader.ReadAt(position, header);
            if (!TryParseHeader(header, out var frameLength))
            {
                var limit = Math.Min(end, position + 65);
                var next = FindSync(reader, position + 1, limit);
                if (next < 0 || next + 4 > end)
                {
                    if (frames > 0)
                        break;
                    throw FsbErrors.Invalid();
                }
                reader.ReadAt(next, header);
                if (!TryParseHeader(header, out _))
                {
                    if (frames > 0)
                        break;
                    throw FsbErrors.Invalid();
                }
                position = next;
                continue;
            }
            if (frameLength > end - position)
                throw FsbErrors.Invalid();
            var left = frameLength;
            var readAt = position;
            while (left > 0)
            {
                var chunk = Math.Min(buffer.Length, left);
                reader.ReadAt(readAt, buffer.AsSpan(0, chunk));
                output.Write(buffer, 0, chunk);
                readAt += chunk;
                left -= chunk;
            }
            frames++;
            var stride = Align(frameLength, sample.MpegPadding);
            position += stride;
        }
        if (frames == 0)
            throw FsbErrors.Invalid();
    }

    private static int Align(int length, int padding) =>
        padding <= 1 ? length : (int)(((long)length + padding - 1) / padding * padding);

    /// <summary>Finds the next MPEG sync byte, reading in windows so a long garbage tail stays cheap.</summary>
    private static long FindSync(FsbRangeReader reader, long from, long end)
    {
        var buffer = new byte[4096];
        var position = from;
        while (position + 4 <= end)
        {
            var want = (int)Math.Min(buffer.Length, end - position);
            reader.ReadAt(position, buffer.AsSpan(0, want));
            var at = buffer.AsSpan(0, want).IndexOf((byte)0xff);
            if (at >= 0)
                return position + at;
            position += want;
        }
        return -1;
    }

    internal static bool TryParseHeader(ReadOnlySpan<byte> header, out int frameLength)
    {
        frameLength = 0;
        if (header.Length < 4 || header[0] != 0xff || (header[1] & 0xe0) != 0xe0)
            return false;
        var versionBits = (header[1] >> 3) & 0x03;
        var layerBits = (header[1] >> 1) & 0x03;
        if (versionBits == 1 || layerBits == 0)
            return false;
        var layer = 4 - layerBits;
        var bitrateIndex = (header[2] >> 4) & 0x0f;
        var rateIndex = (header[2] >> 2) & 0x03;
        if (bitrateIndex is 0 or 15 || rateIndex == 3)
            return false;
        var padding = (header[2] >> 1) & 0x01;
        int[] rates = versionBits == 3 ? [44100, 48000, 32000] : versionBits == 2 ? [22050, 24000, 16000] : [11025, 12000, 8000];
        var rate = rates[rateIndex];
        var mpeg1 = versionBits == 3;
        var bitrate = layer switch
        {
            1 => (mpeg1 ? BitrateMpeg1Layer1 : BitrateMpeg2Layer1)[bitrateIndex],
            2 => (mpeg1 ? BitrateMpeg1Layer2 : BitrateMpeg2Layer23)[bitrateIndex],
            _ => (mpeg1 ? BitrateMpeg1Layer3 : BitrateMpeg2Layer23)[bitrateIndex],
        };
        var bits = (long)bitrate * 1000;
        long length;
        if (layer == 1)
            length = (12 * bits / rate + padding) * 4;
        else if (layer == 2)
            length = 144 * bits / rate + padding;
        else
            length = (mpeg1 ? 144 : 72) * bits / rate + padding;
        if (length is < 4 or > 65536)
            return false;
        frameLength = (int)length;
        return true;
    }

    private static void CopyPcm(string pcmPath, FsbSample sample, FsbWavWriter writer, CancellationToken cancellationToken)
    {
        var channels = sample.Channels;
        var frameBytes = channels * 2;
        const int ChunkFrames = 4096;
        var bytes = new byte[ChunkFrames * frameBytes];
        var shorts = new short[ChunkFrames * channels];
        var zeros = new short[ChunkFrames * channels];
        using var pcm = new FileStream(pcmPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var left = sample.SampleCount;
        while (left > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var frames = (int)Math.Min(ChunkFrames, left);
            var want = frames * frameBytes;
            var got = ReadUpTo(pcm, bytes, want);
            var gotFrames = got / frameBytes;
            for (var i = 0; i < gotFrames * channels; i++)
                shorts[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i * 2));
            if (gotFrames > 0)
                writer.WriteFrames(shorts.AsSpan(0, gotFrames * channels));
            if (gotFrames < frames)
            {
                writer.WriteFrames(zeros.AsSpan(0, (frames - gotFrames) * channels));
                break;
            }
            left -= frames;
        }
    }

    private static int ReadUpTo(Stream stream, byte[] buffer, int count)
    {
        var total = 0;
        while (total < count)
        {
            var read = stream.Read(buffer, total, count - total);
            if (read <= 0)
                break;
            total += read;
        }
        return total;
    }
}
