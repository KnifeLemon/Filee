// FMOD sound banks (.fsb, #2706): generated FSB1 to FSB5 banks with PCM, ADPCM and MPEG codecs, loops, names,
// refusals and audio targets. FFmpeg tests skip where Filee's FFmpeg is not installed.

using System.Buffers.Binary;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;
using Filee.Engines.Media;
using Filee.Engines.Media.Fsb;
using static Filee.Engines.Tests.FsbBuilder;

namespace Filee.Engines.Tests;

public class FsbTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private sealed record Wav(int Channels, int Rate, int Bits, short[] Samples, int? LoopStart, int? LoopEnd, int? LoopType);

    private static byte[] Le16(params short[] values)
    {
        var bytes = new byte[values.Length * 2];
        for (var i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), values[i]);
        return bytes;
    }

    private static Wav ReadWav(string path)
    {
        var bytes = File.ReadAllBytes(path);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(bytes, 8, 4));
        var channels = 0;
        var rate = 0;
        var bits = 0;
        short[] samples = [];
        int? loopStart = null, loopEnd = null, loopType = null;
        for (var at = 12; at + 8 <= bytes.Length;)
        {
            var id = Encoding.ASCII.GetString(bytes, at, 4);
            var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + 4));
            var body = bytes.AsSpan(at + 8, size);
            if (id == "fmt ")
            {
                Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(body));
                channels = BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
                rate = BinaryPrimitives.ReadInt32LittleEndian(body[4..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(body[14..]);
            }
            else if (id == "data")
            {
                samples = new short[size / 2];
                for (var i = 0; i < samples.Length; i++)
                    samples[i] = BinaryPrimitives.ReadInt16LittleEndian(body[(i * 2)..]);
            }
            else if (id == "smpl")
            {
                Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(body[28..]));
                loopType = (int)BinaryPrimitives.ReadUInt32LittleEndian(body[40..]);
                loopStart = (int)BinaryPrimitives.ReadUInt32LittleEndian(body[44..]);
                loopEnd = (int)BinaryPrimitives.ReadUInt32LittleEndian(body[48..]);
            }
            at += 8 + size + (size & 1);
        }
        return new Wav(channels, rate, bits, samples, loopStart, loopEnd, loopType);
    }

    private async Task<(ConversionJob Job, string Path, string Folder)> ConvertAsync(byte[] bank, string name, string target = "wav")
    {
        var folder = fx.NewFolder();
        var path = Path.Combine(folder, name);
        await File.WriteAllBytesAsync(path, bank, TestContext.Current.CancellationToken);
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = target });
        return (job, path, folder);
    }

    private async Task<Wav> ConvertSingleAsync(byte[] bank, string name = "bank.fsb")
    {
        var (job, _, _) = await ConvertAsync(bank, name);
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return ReadWav(Assert.Single(job.Outputs));
    }

    private static void AssertRefused(ConversionJob job, string errorKey, string? detail = null)
    {
        Assert.Equal(JobState.Failed, job.State);
        var file = Assert.Single(job.Files);
        Assert.Equal(errorKey, file.ErrorKey);
        if (detail is not null)
            Assert.Equal(detail, file.ErrorDetail);
        Assert.Empty(job.Outputs);
    }

    [Fact]
    public async Task Fsb5_pcm16_subsounds_become_named_wavs_with_loops()
    {
        var bank = Fsb5(2u,
            new Fsb5Sample
            {
                Name = "Theme",
                Channels = 2,
                Rate = 44100,
                Frames = 4,
                Data = Le16(100, -100, 200, -200, 300, -300, 400, -400),
                LoopStart = 1,
                LoopEnd = 3,
            },
            new Fsb5Sample { Name = "Coin", Channels = 1, Rate = 44100, Frames = 3, Data = Le16(7, 8, 9) });

        var (job, _, folder) = await ConvertAsync(bank, "bank.fsb");

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var outputs = job.Outputs.ToList();
        Assert.Equal(
            [Path.Combine(folder, "bank_Theme.wav"), Path.Combine(folder, "bank_Coin.wav")],
            outputs);
        var theme = ReadWav(outputs[0]);
        Assert.Equal((2, 44100, 16), (theme.Channels, theme.Rate, theme.Bits));
        Assert.Equal([100, -100, 200, -200, 300, -300, 400, -400], theme.Samples);
        Assert.Equal((1, 3, 0), (theme.LoopStart, theme.LoopEnd, theme.LoopType));
        var coin = ReadWav(outputs[1]);
        Assert.Equal((1, 44100, 16), (coin.Channels, coin.Rate, coin.Bits));
        Assert.Equal([7, 8, 9], coin.Samples);
        Assert.Null(coin.LoopStart);
    }

    [Fact]
    public async Task Fsb5_single_subsound_uses_the_source_name_and_big_endian_pcm_is_read()
    {
        var data = new byte[4];
        BinaryPrimitives.WriteInt16BigEndian(data, 4660);
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(2), -2);
        var bank = Fsb5(2u, 1, 1,
            new Fsb5Sample { Rate = 12345, RateChunk = true, Frames = 2, Data = data });

        var (job, _, folder) = await ConvertAsync(bank, "one.fsb");

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var output = Assert.Single(job.Outputs);
        Assert.Equal(Path.Combine(folder, "one.wav"), output);
        var wav = ReadWav(output);
        Assert.Equal((1, 12345, 16), (wav.Channels, wav.Rate, wav.Bits));
        Assert.Equal([4660, -2], wav.Samples);
    }

    [Fact]
    public async Task Fsb5_version_zero_header_is_read()
    {
        var bank = Fsb5(2u, 0, 0, new Fsb5Sample { Rate = 8000, Frames = 2, Data = Le16(12, -34) });
        var wav = await ConvertSingleAsync(bank);
        Assert.Equal((1, 8000), (wav.Channels, wav.Rate));
        Assert.Equal([12, -34], wav.Samples);
    }

    [Fact]
    public async Task Fsb5_other_pcm_codecs_convert_to_16_bit_pcm()
    {
        var pcm24 = new byte[] { 0x00, 0x00, 0x40, 0x00, 0x00, 0xc0 };
        var pcm32 = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(pcm32, 0x12340000);
        BinaryPrimitives.WriteInt32LittleEndian(pcm32.AsSpan(4), unchecked((int)0xffff0000));
        var floats = new byte[20];
        float[] values = [0.5f, -0.5f, 2f, -2f, float.NaN];
        for (var i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteSingleLittleEndian(floats.AsSpan(i * 4), values[i]);

        var cases = new (uint Codec, byte[] Data, short[] Expected)[]
        {
            (1u, [0x80, 0x00, 0xff], [0, -32768, 32512]),
            (3u, pcm24, [16384, -16384]),
            (4u, pcm32, [4660, -1]),
            (5u, floats, [16384, -16384, 32767, -32768, 0]),
        };
        foreach (var (codec, data, expected) in cases)
        {
            var frames = expected.Length;
            var bank = Fsb5(codec, new Fsb5Sample { Rate = 8000, Frames = frames, Data = data });
            var wav = await ConvertSingleAsync(bank, $"pcm{codec}.fsb");
            Assert.Equal(expected, wav.Samples);
        }
    }

    [Fact]
    public async Task Fsb5_gcadpcm_decodes_mono_and_stereo_frames()
    {
        var coefs = new byte[46];
        var monoFrame = new byte[8];
        monoFrame[1] = 0x1f;
        var mono = Fsb5(6u, new Fsb5Sample
        {
            Rate = 8000,
            Frames = 4,
            Data = monoFrame,
            Coefs = coefs,
        });
        var wav = await ConvertSingleAsync(mono, "mono.fsb");
        Assert.Equal([1, -1, 0, 0], wav.Samples);

        var stereo = Fsb5(6u, new Fsb5Sample
        {
            Rate = 8000,
            Channels = 2,
            Frames = 4,
            Data = StereoDspFirstFrame(),
            Coefs = new byte[92],
        });
        var stereoWav = await ConvertSingleAsync(stereo, "stereo.fsb");
        Assert.Equal([2, -1, 1, -2, 0, 0, 0, 0], stereoWav.Samples);
    }

    private static byte[] StereoDspFirstFrame()
    {
        var frame = new byte[16];
        frame[1] = 0x21;
        frame[3] = 0xfe;
        return frame;
    }

    [Fact]
    public async Task Fsb5_imaadpcm_mono_stereo_and_multichannel_layouts_decode()
    {
        var monoData = new byte[36];
        BinaryPrimitives.WriteInt16LittleEndian(monoData, 1000);
        var mono = Fsb5(7u, new Fsb5Sample { Rate = 8000, Frames = 4, Data = monoData });
        Assert.Equal([1000, 1000, 1000, 1000], (await ConvertSingleAsync(mono, "ima1.fsb")).Samples);

        var nibbles = new byte[36];
        nibbles[4] = 0x04;
        var stepped = Fsb5(7u, new Fsb5Sample { Rate = 8000, Frames = 3, Data = nibbles });
        Assert.Equal([0, 7, 8], (await ConvertSingleAsync(stepped, "ima2.fsb")).Samples);

        var stereoData = new byte[72];
        BinaryPrimitives.WriteInt16LittleEndian(stereoData, 1000);
        BinaryPrimitives.WriteInt16LittleEndian(stereoData.AsSpan(4), -1000);
        var stereo = Fsb5(7u, new Fsb5Sample { Rate = 8000, Channels = 2, Frames = 2, Data = stereoData });
        Assert.Equal([1000, -1000, 1000, -1000], (await ConvertSingleAsync(stereo, "ima3.fsb")).Samples);

        var multiData = new byte[36 * 3];
        BinaryPrimitives.WriteInt16LittleEndian(multiData, 111);
        BinaryPrimitives.WriteInt16LittleEndian(multiData.AsSpan(2), 222);
        BinaryPrimitives.WriteInt16LittleEndian(multiData.AsSpan(4), 333);
        var multi = Fsb5(7u, new Fsb5Sample
        {
            Rate = 8000,
            Channels = 3,
            ChannelChunk = true,
            Frames = 2,
            Data = multiData,
        });
        Assert.Equal([111, 222, 333, 111, 222, 333], (await ConvertSingleAsync(multi, "ima4.fsb")).Samples);
    }

    [Fact]
    public async Task Fsb5_vag_and_fadpcm_frames_decode()
    {
        var vagData = new byte[16];
        vagData[0] = 0x08;
        for (var i = 2; i < 16; i++)
            vagData[i] = 0x1f;
        var vag = Fsb5(8u, new Fsb5Sample { Rate = 8000, Frames = 4, Data = vagData });
        Assert.Equal([-16, 16, -16, 16], (await ConvertSingleAsync(vag, "vag.fsb")).Samples);

        var fad = new byte[0x8c];
        fad[0x0c] = 0x21;
        var fadpcm = Fsb5(16u, new Fsb5Sample { Rate = 8000, Frames = 2, Data = fad });
        Assert.Equal([1, 2], (await ConvertSingleAsync(fadpcm, "fad.fsb")).Samples);
    }

    [Fact]
    public async Task Fsb5_long_names_and_duplicate_names_make_unique_files()
    {
        var sample = new Fsb5Sample { Name = "Same/Name", Rate = 8000, Frames = 2, Data = Le16(1, 2) };
        var bank = Fsb5(2u,
            new Fsb5Sample { Name = sample.Name, Rate = 8000, Frames = 2, Data = Le16(1, 2) },
            new Fsb5Sample { Name = sample.Name, Rate = 8000, Frames = 2, Data = Le16(3, 4) },
            new Fsb5Sample { Name = new string('x', 80), Rate = 8000, Frames = 2, Data = Le16(5, 6) },
            new Fsb5Sample { Name = "", Rate = 8000, Frames = 2, Data = Le16(7, 8) });
        var (job, _, folder) = await ConvertAsync(bank, "names.fsb");
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var names = job.Outputs.Select(path => Path.GetFileName(path)!).ToList();
        Assert.Equal(4, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal("names_Same_Name.wav", names[0]);
        Assert.Equal("names_Same_Name_2.wav", names[1]);
        Assert.EndsWith(".wav", names[2]);
        Assert.True(names[2].Length < 80);
        Assert.Equal("names_0004.wav", names[3]);
        Assert.All(job.Outputs, path => Assert.True(File.Exists(Path.Combine(folder, path))));
    }

    [Fact]
    public async Task Fsb4_gcadpcm_stereo_and_loop_are_read_from_legacy_headers()
    {
        var bank = Fsb234(4, new LegacySample
        {
            Name = "stereo",
            Rate = 32000,
            Channels = 2,
            Frames = 14,
            Mode = 0x02000040,
            Data = StereoDspFirstFrame(),
            LoopStart = 0,
            LoopEnd = 13,
            Extra = new byte[92],
        });
        var wav = await ConvertSingleAsync(bank, "legacy.fsb");
        Assert.Equal((2, 32000, 16), (wav.Channels, wav.Rate, wav.Bits));
        Assert.Equal([2, -1, 1, -2, 0, 0, 0, 0], wav.Samples[..8]);
        Assert.Equal((0, 13, 0), (wav.LoopStart, wav.LoopEnd, wav.LoopType));
    }

    [Fact]
    public async Task Fsb4_imaadpcm_and_fsb2_fsb3_pcm_are_read()
    {
        var ima = new byte[72];
        BinaryPrimitives.WriteInt16LittleEndian(ima, 300);
        BinaryPrimitives.WriteInt16LittleEndian(ima.AsSpan(4), -300);
        var fsb4 = Fsb234(4, new LegacySample
        {
            Rate = 8000,
            Channels = 2,
            Frames = 2,
            Mode = 0x00400040 | 1,
            LoopStart = 0,
            LoopEnd = 1,
            Data = ima,
        });
        Assert.Equal([300, -300, 300, -300], (await ConvertSingleAsync(fsb4, "fsb4.fsb")).Samples);

        var fsb2 = Fsb234(2, new LegacySample { Rate = 8000, Frames = 2, Mode = 0x20, Data = Le16(11, -22) });
        Assert.Equal([11, -22], (await ConvertSingleAsync(fsb2, "fsb2.fsb")).Samples);
        var fsb3 = Fsb234(3, 0, 0x00030000, new LegacySample { Rate = 8000, Frames = 2, Mode = 0x20, Data = Le16(33, -44) });
        var wav3 = await ConvertSingleAsync(fsb3, "fsb3.fsb");
        Assert.Equal([33, -44], wav3.Samples);
    }

    [Fact]
    public async Task Fsb1_reads_pcm_and_respects_the_loop_off_flag()
    {
        var looping = Fsb1("Victory.wav", 44100, 1, 4, Le16(1, 2, 3, 4), 0x20, 1, 2);
        var loopWav = await ConvertSingleAsync(looping, "fsb1a.fsb");
        Assert.Equal((1, 44100), (loopWav.Channels, loopWav.Rate));
        Assert.Equal([1, 2, 3, 4], loopWav.Samples);
        Assert.Equal((1, 2, 0), (loopWav.LoopStart, loopWav.LoopEnd, loopWav.LoopType));

        var off = Fsb1("Victory.wav", 44100, 1, 4, Le16(1, 2, 3, 4), 0x21, 1, 2);
        Assert.Null((await ConvertSingleAsync(off, "fsb1b.fsb")).LoopStart);

        var pcm8 = Fsb1("eight.wav", 8000, 1, 2, [0x7f, 0x80], 0x8);
        Assert.Equal([32512, -32768], (await ConvertSingleAsync(pcm8, "fsb1c.fsb")).Samples);

        var stereo = Fsb1("stereo.wav", 8000, 2, 2, Le16(5, 6, 7, 8), 0x40 | 1);
        Assert.Equal([5, 6, 7, 8], (await ConvertSingleAsync(stereo, "fsb1d.fsb")).Samples);

        var bidi = Fsb1("bidi.wav", 8000, 1, 4, Le16(1, 2, 3, 4), 0x24, 0, 3);
        var bidiWav = await ConvertSingleAsync(bidi, "fsb1e.fsb");
        Assert.Equal((0, 3, 1), (bidiWav.LoopStart, bidiWav.LoopEnd, bidiWav.LoopType));
    }

    [Fact]
    public async Task Unsupported_codecs_are_refused_before_any_output_is_written()
    {
        var vorbis = Fsb5(15u, new Fsb5Sample { Rate = 44100, Frames = 4, Data = new byte[8] });
        var (job, path, folder) = await ConvertAsync(vorbis, "bank.fsb");
        AssertRefused(job, "error.fsb_unsupported_codec", "Vorbis");
        Assert.Equal([path], Directory.GetFiles(folder));

        var unknown = Fsb5(99u, new Fsb5Sample { Rate = 44100, Frames = 4, Data = new byte[8] });
        var (job2, _, _) = await ConvertAsync(unknown, "unknown.fsb");
        AssertRefused(job2, "error.fsb_unsupported_codec", "unknown");
    }

    [Fact]
    public async Task Malformed_banks_are_refused_with_reasons_and_leave_no_files()
    {
        var valid = Fsb5(2u, new Fsb5Sample { Rate = 8000, Frames = 2, Data = Le16(1, 2) });
        var withLoop = Fsb5(2u, new Fsb5Sample
        {
            Name = "loop",
            Rate = 8000,
            Frames = 2,
            Data = Le16(1, 2),
            LoopStart = 0,
            LoopEnd = 1,
        });
        var nameTable = 0x3c + (int)BinaryPrimitives.ReadUInt32LittleEndian(withLoop.AsSpan(12));

        var cases = new List<(string Name, byte[] Bytes, string Error)>
        {
            ("short.fsb", valid[..10], "error.fsb_invalid"),
            ("magic.fsb", [.. "FSB9"u8, .. valid[4..]], "error.fsb_invalid"),
            ("empty.fsb", WithU32(valid, 8, 0), "error.fsb_no_sounds"),
            ("toomany.fsb", WithU32(valid, 8, 65537), "error.fsb_too_large"),
            ("bigtable.fsb", WithU32(valid, 12, 64 * 1024 * 1024 + 1), "error.fsb_too_large"),
            ("size.fsb", WithU32(valid, 20, 100_000), "error.fsb_invalid"),
            ("chunk.fsb", WithU32(withLoop, 0x44, 0x000000a0), "error.fsb_invalid"),
            ("name.fsb", WithU32(withLoop, nameTable, 9999), "error.fsb_invalid"),
            ("badversion.fsb", WithU32(valid, 4, 2), "error.fsb_invalid"),
            ("huge.fsb", Fsb5(2u, new Fsb5Sample { Rate = 8000, Channels = 2, Frames = 300_000_000, Data = [0] }), "error.fsb_too_large"),
            ("missingcoefs.fsb", Fsb5(6u, new Fsb5Sample { Rate = 8000, Frames = 14, Data = new byte[8] }), "error.fsb_invalid"),
            ("shortpcm.fsb", Fsb5(2u, new Fsb5Sample { Rate = 8000, Frames = 10, Data = [1, 2, 3, 4] }), "error.fsb_invalid"),
        };

        var badFsb4 = Fsb234(4, new LegacySample { Rate = 8000, Frames = 2, Mode = 0x20, Data = Le16(1, 2) });
        cases.Add(("fsb4version.fsb", WithU32(badFsb4, 0x10, 0x123), "error.fsb_invalid"));
        cases.Add(("fsb4header.fsb", WithU16(badFsb4, 0x30, 0x20), "error.fsb_invalid"));

        foreach (var (name, bytes, errorKey) in cases)
        {
            var (job, path, folder) = await ConvertAsync(bytes, name);
            AssertRefused(job, errorKey);
            Assert.Equal([path], Directory.GetFiles(folder));
            var leftover = Directory.GetDirectories(folder);
            Assert.Empty(leftover);
        }
    }

    private static byte[] WithU32(byte[] bytes, int offset, uint value)
    {
        var copy = (byte[])bytes.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(offset), value);
        return copy;
    }

    private static byte[] WithU16(byte[] bytes, int offset, ushort value)
    {
        var copy = (byte[])bytes.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan(offset), value);
        return copy;
    }

    [Fact]
    public void Route_goes_from_fsb_to_wav_and_on_through_ffmpeg()
    {
        var planner = fx.Catalog.CreatePlanner(["ffmpeg"]);
        var wav = planner.Plan("fsb", "wav");
        Assert.NotNull(wav);
        Assert.Equal("fsb", Assert.Single(wav.Steps).Converter.Id);
        var mp3 = planner.Plan("fsb", "mp3");
        Assert.NotNull(mp3);
        Assert.Equal(["fsb", "ffmpeg"], mp3.Steps.Select(s => s.Converter.Id));
    }

    [Fact]
    public async Task Fsb_to_mp3_keeps_track_names_for_every_subsound()
    {
        Assert.SkipUnless(FfmpegConverter.Locate() is not null, "FFmpeg is not installed (pwsh build/fetch-engines.ps1 -Only ffmpeg)");
        var bank = Fsb5(2u,
            new Fsb5Sample { Name = "Left", Rate = 44100, Frames = 4410, Data = new byte[8820] },
            new Fsb5Sample { Name = "Right", Rate = 44100, Frames = 4410, Data = new byte[8820] });
        var (job, _, folder) = await ConvertAsync(bank, "bank.fsb", "mp3");
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        Assert.Equal(
            [Path.Combine(folder, "bank_Left.mp3"), Path.Combine(folder, "bank_Right.mp3")],
            job.Outputs);
        Assert.All(job.Outputs, path => Assert.True(new FileInfo(path).Length > 100));
    }

    [Fact]
    public async Task Fsb5_mpeg_frames_are_unpadded_and_decoded_with_ffmpeg()
    {
        var tools = FfmpegConverter.Locate();
        Assert.SkipUnless(tools is not null, "FFmpeg is not installed (pwsh build/fetch-engines.ps1 -Only ffmpeg)");
        var folder = fx.NewFolder();
        var mp3 = Path.Combine(folder, "tone.mp3");
        var encode = await ProcessRunner.RunAsync(tools!.Value.Ffmpeg,
        [
            "-hide_banner", "-nostdin", "-v", "error", "-y", "-f", "lavfi", "-i",
            "sine=frequency=440:sample_rate=44100:duration=0.5", "-ac", "1", "-c:a", "libmp3lame", "-b:a", "128k",
            "-write_xing", "0", "-id3v2_version", "0", mp3,
        ], TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.SkipUnless(encode.ExitCode == 0 && File.Exists(mp3), $"This FFmpeg can't encode MP3: {encode.StandardError}");

        var raw = await File.ReadAllBytesAsync(mp3, TestContext.Current.CancellationToken);
        using var data = new MemoryStream();
        for (var at = 0; at + 4 <= raw.Length;)
        {
            if (!FsbMpeg.TryParseHeader(raw.AsSpan(at, 4), out var frameLength))
                break;
            data.Write(raw, at, frameLength);
            at += frameLength;
            while (data.Position % 4 != 0)
                data.WriteByte(0);
        }
        var bank = Fsb5(11u, new Fsb5Sample { Rate = 44100, Frames = 22050, Data = data.ToArray() });
        var (job, _, _) = await ConvertAsync(bank, "mpeg.fsb");
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var wav = ReadWav(Assert.Single(job.Outputs));
        Assert.Equal((1, 44100, 16), (wav.Channels, wav.Rate, wav.Bits));
        Assert.Equal(22050, wav.Samples.Length);
        Assert.True(wav.Samples.Max(s => Math.Abs((int)s)) > 1000);
    }
}
