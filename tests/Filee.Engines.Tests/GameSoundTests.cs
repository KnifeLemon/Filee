// Sounds of console games (#2057): Nintendo's streams, Sega's ADX and PlayStation's VAG, built here with a 440 Hz tone
// on the left and 880 Hz on the right (VAG has one channel). Conversions run only where FFmpeg is installed.

using System.Buffers.Binary;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;
using Filee.Engines.Media;

namespace Filee.Engines.Tests;

[Collection(nameof(FfmpegCollection))]
public class GameSoundTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const int Rate = 32000, Samples = 28 * 560, Block = 0x2000;

    [Theory]
    [InlineData("brstm")]
    [InlineData("bfstm")]
    [InlineData("bcstm")]
    [InlineData("adx")]
    [InlineData("vag")]
    public async Task A_game_sound_keeps_its_tones_and_length(string kind)
    {
        Assert.SkipUnless(new FfmpegConverter().GetStatus().IsAvailable, "FFmpeg isn't installed.");

        var job = await fx.ConvertAsync([await SoundAsync(kind)], new Preset { TargetFormat = "wav" });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey}: {f.ErrorDetail}")));
        var wav = await File.ReadAllBytesAsync(job.Outputs.First(), TestContext.Current.CancellationToken);
        int channels = BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(22));
        Assert.Equal((kind == "vag" ? 1 : 2, Rate), (channels, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24))));
        var data = wav.AsSpan(wav.AsSpan().IndexOf("data"u8) + 8);
        var count = data.Length / 2 / channels;
        Assert.InRange(count, Samples - 64, Samples + 64);
        for (var channel = 0; channel < channels; channel++)
        {
            var crossings = 0;
            for (var i = 1; i < count; i++)
                if (At(data, (i - 1) * channels + channel) < 0 && At(data, i * channels + channel) >= 0)
                    crossings++;
            var pitch = 440 * (channel + 1);
            Assert.InRange(crossings * (double)Rate / count, pitch - 5, pitch + 5);
        }

        static short At(ReadOnlySpan<byte> samples, int index) => BinaryPrimitives.ReadInt16LittleEndian(samples[(index * 2)..]);
    }

    [Fact]
    public async Task A_game_sound_becomes_an_mp3()
    {
        Assert.SkipUnless(new FfmpegConverter().GetStatus().IsAvailable, "FFmpeg isn't installed.");
        var job = await fx.ConvertAsync([await SoundAsync("brstm")], new Preset { TargetFormat = "mp3" });
        Assert.Equal(JobState.Completed, job.State);
    }

    /// <summary>FFmpeg would play a locked sound as noise at full volume and call it done.</summary>
    [Theory]
    [InlineData(8)]
    [InlineData(9)]
    public void A_locked_adx_is_refused(byte flag)
    {
        var path = Path.Combine(fx.NewFolder(), "locked.adx");
        // An ADX header: mark, where the sound starts, coding 3, block size, bits, channels, rate, samples, cutoff, version, flag.
        byte[] header = [0x80, 0, 0x02, 0, 3, 18, 4, 2, 0, 0, 0x7D, 0, 0, 0, 0x3E, 0x80, 0x01, 0xF4, 4, flag];
        File.WriteAllBytes(path, header);
        Assert.Equal("error.sound_encrypted", Assert.Throws<ConversionRefusedException>(() => MediaInput.For(path)).Message);

        header[19] = 0;
        File.WriteAllBytes(path, header);
        Assert.Equal(path, MediaInput.For(path));
        File.WriteAllBytes(path, header[..4]);
        Assert.Equal(path, MediaInput.For(path)); // FFmpeg reports the damaged file.
    }

    private async Task<string> SoundAsync(string kind)
    {
        var path = Path.Combine(fx.NewFolder(), "theme." + kind);
        if (kind == "adx")
        {
            var made = await ProcessRunner.RunAsync(FfmpegConverter.Locate()!.Value.Ffmpeg,
                ["-v", "error", "-f", "lavfi", "-i", $"aevalsrc=0.3*sin(880*PI*t)|0.3*sin(1760*PI*t):s={Rate}:d={(double)Samples / Rate:0.00}", path],
                TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
            Assert.True(File.Exists(path), made.StandardError);
            return path;
        }
        await File.WriteAllBytesAsync(path, kind switch
        {
            "vag" => Vag(),
            "brstm" => Brstm(),
            _ => Stream(kind == "bfstm" ? "FSTM" : "CSTM", bigEndian: kind == "bfstm"),
        }, TestContext.Current.CancellationToken);
        return path;
    }

    private static int[] Tone(int pitch) =>
        [.. Enumerable.Range(0, Samples).Select(n => (int)(9000 * Math.Sin(2 * Math.PI * pitch * n / Rate)))];

    /// <summary>4-bit values without prediction, times 2 to the smallest power that holds the loudest.</summary>
    private static (int Power, int[] Values) Quantize(int[] samples)
    {
        var power = 0;
        while (samples.Max(Math.Abs) > 7 << power)
            power++;
        return (power, [.. samples.Select(value => (int)Math.Round(value / (double)(1 << power)) & 15)]);
    }

    /// <summary>PlayStation: 28 samples in 16 bytes, the first sample in the low half of a byte.</summary>
    private static byte[] Vag()
    {
        var file = new Bytes(bigEndian: true);
        file.Text("VAGp").U32(0x20, 0, Samples / 28 * 16, Rate).Zeros(12).Text("theme").Zeros(11);
        foreach (var part in Tone(440).Chunk(28))
        {
            var (power, values) = Quantize(part);
            file.U8(12 - power, 0);
            foreach (var pair in values.Chunk(2))
                file.U8(pair[0] | pair[1] << 4);
        }
        return file.ToArray();
    }

    /// <summary>Nintendo: 14 samples in 8 bytes, the first in the high half; the two channels take turns by block.</summary>
    private static (byte[] Data, int Blocks, int LastBytes, int LastPadded) NintendoSound()
    {
        byte[][] channels = [.. new[] { 440, 880 }.Select(pitch =>
        {
            var sound = new Bytes(bigEndian: true);
            foreach (var part in Tone(pitch).Chunk(14))
            {
                var (power, values) = Quantize(part);
                sound.U8(power);
                foreach (var pair in values.Chunk(2))
                    sound.U8(pair[0] << 4 | pair[1]);
            }
            return sound.ToArray();
        })];
        var blocks = (channels[0].Length + Block - 1) / Block;
        var last = channels[0].Length - (blocks - 1) * Block;
        var padded = (last + 31) / 32 * 32;
        var data = new Bytes(bigEndian: true);
        for (var block = 0; block < blocks; block++)
            foreach (var channel in channels)
            {
                var part = channel[(block * Block)..Math.Min((block + 1) * Block, channel.Length)];
                data.Add(part).Zeros((block == blocks - 1 ? padded : Block) - part.Length);
            }
        return (data.ToArray(), blocks, last, padded);
    }

    /// <summary>The Wii's stream.</summary>
    private static byte[] Brstm()
    {
        var (sound, blocks, last, padded) = NintendoSound();
        const int perBlock = Block / 8 * 14, mark = 0x01000000, tracks = 24 + 52, table = tracks + 12, first = table + 4 + 16;
        const int headSize = 256;
        var adpcSize = (8 + 8 * blocks + 31) / 32 * 32;
        var dataAt = 0x40 + headSize + adpcSize;

        var head = new Bytes(bigEndian: true);
        head.Text("HEAD").U32(headSize, mark, 24, mark, tracks, mark, table);
        head.U8(2, 0, 2, 0).U16(Rate, 0);
        head.U32(0, Samples, dataAt + 0x20, blocks, Block, perBlock, last, Samples - (blocks - 1) * perBlock, padded, perBlock, 4);
        head.U8(1, 0, 0, 0).U32(mark, table);
        head.U8(2, 0, 0, 0).U32(mark, first, mark, first + 56);
        for (var channel = 0; channel < 2; channel++)
            head.U32(mark, first + channel * 56 + 8).Zeros(48);

        var file = new Bytes(bigEndian: true);
        file.Text("RSTM").U16(0xFEFF, 0x0100).U32(dataAt + 0x20 + sound.Length).U16(0x40, 2);
        file.U32(0x40, headSize, 0x40 + headSize, adpcSize, dataAt, sound.Length + 0x20).Zeros(24);
        file.Add(head.ToArray()).Zeros(headSize - head.Length);
        file.Text("ADPC").U32(adpcSize).Zeros(adpcSize - 8);
        file.Text("DATA").U32(sound.Length + 0x20, 0x18).Zeros(20).Add(sound);
        return file.ToArray();
    }

    /// <summary>The Wii U's stream (big-endian) and the 3DS's (little-endian).</summary>
    private static byte[] Stream(string mark, bool bigEndian)
    {
        var (sound, blocks, last, padded) = NintendoSound();
        const int perBlock = Block / 8 * 14, infoSize = 256;
        var seekSize = (8 + 8 * blocks + 31) / 32 * 32;

        var info = new Bytes(bigEndian);
        info.Text("INFO").U32(infoSize);
        info.U16(0x4100, 0).U32(24).U16(0, 0).U32(-1).U16(0x0101, 0).U32(24 + 56);
        info.U8(2, 0, 2, 0).U32(Rate, 0, Samples, blocks, Block, perBlock, last, Samples - (blocks - 1) * perBlock, padded, 4, perBlock);
        info.U16(0x1F00, 0).U32(0x18);
        info.U32(2).U16(0x4102, 0).U32(20).U16(0x4102, 0).U32(28);
        info.U16(0x0300, 0).U32(16).U16(0x0300, 0).U32(8 + 46);

        var file = new Bytes(bigEndian);
        file.Text(mark).U16(0xFEFF, 0x40).U32(0x02000000, 0x40 + infoSize + seekSize + 0x20 + sound.Length).U16(3, 0);
        file.U16(0x4000, 0).U32(0x40, infoSize).U16(0x4001, 0).U32(0x40 + infoSize, seekSize);
        file.U16(0x4002, 0).U32(0x40 + infoSize + seekSize, 0x20 + sound.Length);
        file.Zeros(0x40 - file.Length).Add(info.ToArray()).Zeros(infoSize - info.Length);
        file.Text("SEEK").U32(seekSize).Zeros(seekSize - 8);
        file.Text("DATA").U32(0x20 + sound.Length).Zeros(24).Add(sound);
        return file.ToArray();
    }

    private sealed class Bytes(bool bigEndian)
    {
        private readonly List<byte> _bytes = [];

        public int Length => _bytes.Count;

        public byte[] ToArray() => [.. _bytes];

        public Bytes Add(byte[] bytes)
        {
            _bytes.AddRange(bytes);
            return this;
        }

        public Bytes Zeros(int count) => Add(new byte[count]);

        public Bytes Text(string text) => Add(Encoding.ASCII.GetBytes(text));

        public Bytes U8(params int[] values) => Add([.. values.Select(value => (byte)value)]);

        public Bytes U16(params int[] values) => Number(values, 2);

        public Bytes U32(params int[] values) => Number(values, 4);

        private Bytes Number(int[] values, int size)
        {
            foreach (var value in values)
                for (var i = 0; i < size; i++)
                    _bytes.Add((byte)(value >> 8 * (bigEndian ? size - 1 - i : i)));
            return this;
        }
    }
}
