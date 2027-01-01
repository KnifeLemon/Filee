// SILK v3 voice messages (.silk, #2147): built-in decoder to 24 kHz mono WAV, then FFmpeg for the other audio
// targets. Synthetic frames come from SilkTestEncoder; real public samples were verified outside the repository.

using System.Buffers.Binary;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Media;

namespace Filee.Engines.Tests;

public class SilkTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private sealed record Wav(int Channels, int Rate, int Bits, short[] Samples);

    private static Wav ReadWav(string path)
    {
        var bytes = File.ReadAllBytes(path);
        Assert.Equal("RIFF"u8.ToArray(), bytes[..4]);
        Assert.Equal((uint)bytes.Length - 8, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)));
        int channels = 0, rate = 0, bits = 0;
        for (var at = 12; at + 8 <= bytes.Length;)
        {
            var id = System.Text.Encoding.ASCII.GetString(bytes, at, 4);
            var size = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at + 4));
            if (id == "fmt ")
            {
                Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(at + 8)));
                channels = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(at + 10));
                rate = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at + 12));
                bits = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(at + 22));
                Assert.Equal(16, bits);
            }
            if (id == "data")
            {
                var samples = new short[size / 2];
                for (var i = 0; i < samples.Length; i++)
                    samples[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(at + 8 + (i * 2)));
                return new Wav(channels, rate, bits, samples);
            }
            at += 8 + size + (size & 1);
        }
        throw new InvalidDataException("no data chunk");
    }

    private string Write(byte[] bytes, string name = "voice.silk")
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private async Task<(Wav Wav, FileResult File)> DecodeAsync(byte[] bytes)
    {
        var job = await fx.ConvertAsync([Write(bytes)], new Preset { TargetFormat = "wav" });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return (ReadWav(job.Outputs.Single()), job.Files.Single());
    }

    private async Task<string?> RefusalAsync(byte[] bytes)
    {
        var path = Write(bytes);
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "wav" });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal([path], Directory.GetFiles(Path.GetDirectoryName(path)!));
        return job.Files.Single().ErrorKey;
    }

    [Theory]
    [InlineData("wechat")]
    [InlineData("standard")]
    [InlineData("amr")]
    public async Task A_synthetic_voice_file_becomes_24k_mono_pcm_wav(string header)
    {
        var (wav, file) = await DecodeAsync(SilkTestEncoder.File(SilkTestEncoder.Rate24K, header, endMarker: true));

        Assert.Equal((1, 24000, 16), (wav.Channels, wav.Rate, wav.Bits));
        Assert.Equal(480, wav.Samples.Length);
        Assert.Contains(wav.Samples, sample => sample != 0);
        Assert.Null(file.NoticeKey);
    }

    [Theory]
    [InlineData(SilkTestEncoder.Rate8K)]
    [InlineData(SilkTestEncoder.Rate12K)]
    [InlineData(SilkTestEncoder.Rate16K)]
    [InlineData(SilkTestEncoder.Rate24K)]
    public async Task Every_internal_sampling_rate_produces_a_20ms_frame_at_24k(int rateIndex)
    {
        var (wav, _) = await DecodeAsync(SilkTestEncoder.File(rateIndex));

        Assert.Equal((1, 24000, 16), (wav.Channels, wav.Rate, wav.Bits));
        Assert.Equal(480, wav.Samples.Length);
    }

    [Fact]
    public async Task A_truncated_tail_keeps_the_complete_frames_and_says_so()
    {
        var complete = SilkTestEncoder.File();
        var truncated = complete.Concat(new byte[] { 100, 0, 1, 2, 3, 4, 5 }).ToArray();

        var (wav, file) = await DecodeAsync(truncated);

        Assert.Equal(480, wav.Samples.Length);
        Assert.Equal("notice.silk_truncated", file.NoticeKey);
    }

    [Fact]
    public async Task A_file_cut_inside_its_only_frame_is_refused()
    {
        var bytes = new byte[] { 0x02 }.Concat("#!SILK_V3"u8.ToArray()).Concat(new byte[] { 100, 0, 1, 2, 3 }).ToArray();

        Assert.Equal("error.silk_damaged", await RefusalAsync(bytes));
    }

    [Theory]
    [InlineData("plain text")]
    [InlineData("#!AMR\n")]
    public async Task A_file_without_a_silk_header_is_refused(string content)
    {
        Assert.Equal("error.silk_not_silk", await RefusalAsync(System.Text.Encoding.ASCII.GetBytes(content)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_voice_file_without_frames_has_no_audio(bool endMarker)
    {
        var bytes = "#!SILK_V3"u8.ToArray().Concat(endMarker ? new byte[] { 0xFF, 0xFF } : []).ToArray();

        Assert.Equal("error.no_audio", await RefusalAsync(bytes));
    }

    [Fact]
    public async Task A_packet_longer_than_the_arithmetic_limit_is_refused()
    {
        var bytes = "#!SILK_V3"u8.ToArray().Concat(new byte[] { 0x01, 0x04 }).ToArray();

        Assert.Equal("error.silk_damaged", await RefusalAsync(bytes));
    }

    [Fact]
    public async Task A_corrupt_frame_payload_is_refused()
    {
        var bytes = "#!SILK_V3"u8.ToArray()
            .Concat(new byte[] { 8, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }).ToArray();

        Assert.Equal("error.silk_damaged", await RefusalAsync(bytes));
    }

    [Fact]
    public async Task A_zero_length_frame_is_concealed_as_one_20ms_frame()
    {
        var bytes = "#!SILK_V3"u8.ToArray().Concat(new byte[] { 0x00, 0x00 }).ToArray();

        var (wav, file) = await DecodeAsync(bytes);

        Assert.Equal(480, wav.Samples.Length);
        Assert.Null(file.NoticeKey);
    }

    [Fact]
    public void Every_audio_target_is_reached_through_wav()
    {
        var planner = new RoutePlanner(fx.Converters);
        foreach (var target in MediaEncoding.AudioTargets.Keys.Where(t => t != "wav"))
        {
            var route = planner.Plan("silk", target);
            Assert.NotNull(route);
            Assert.Equal(["silk", "ffmpeg"], route.Steps.Select(s => s.Converter.Id));
        }
        Assert.Equal(["silk"], planner.Plan("silk", "wav")!.Steps.Select(s => s.Converter.Id));
        Assert.Null(planner.Plan("silk", "mp4"));
    }

    [Fact]
    public async Task A_voice_file_becomes_an_mp3_with_ffmpeg()
    {
        Assert.SkipUnless(fx.Converters.Single(c => c.Id == "ffmpeg").GetStatus().IsAvailable, "FFmpeg is not installed");
        var input = Write(SilkTestEncoder.File(), "voice.silk");

        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "mp3" });

        Assert.Equal(JobState.Completed, job.State);
        Assert.True(new FileInfo(job.Outputs.Single()).Length > 100);
    }
}
