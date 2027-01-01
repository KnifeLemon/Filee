// Built-in MIDI playback and synthesis tests (#2314): deterministic synthetic MIDI fixtures, WAV structure,
// pitch / timing / pan / volume / sustain / drums / loops, bounded limits and route reachability.
// Real public MIDI files are verified separately outside the test suite; no sample binaries live in the repo.

using System.Buffers.Binary;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Media;
using Filee.Engines.Music;

namespace Filee.Engines.Tests;

public class MidiAudioTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const int Tpq = 480;

    private async Task<string> ConvertToWavAsync(byte[] midiBytes, string name = "tune.mid")
    {
        var dir = fx.NewFolder();
        var input = Path.Combine(dir, name);
        await File.WriteAllBytesAsync(input, midiBytes, TestContext.Current.CancellationToken);
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "wav" });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return Assert.Single(job.Outputs);
    }

    private static (short[] Left, short[] Right, int Rate) ReadWav(string path)
    {
        var bytes = File.ReadAllBytes(path);
        Assert.True(bytes.Length >= 44);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(bytes, 8, 4));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(20))); // PCM
        var channels = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(22));
        var rate = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(24));
        Assert.Equal(2, channels);
        Assert.Equal(44100, rate);
        var dataLength = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(40));
        Assert.Equal(bytes.Length - 44, dataLength);
        var frames = dataLength / 4;
        var left = new short[frames];
        var right = new short[frames];
        for (var i = 0; i < frames; i++)
        {
            left[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(44 + i * 4));
            right[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(44 + i * 4 + 2));
        }
        return (left, right, rate);
    }

    private static double Rms(short[] data, int from, int to)
    {
        var sum = 0.0;
        for (var i = Math.Max(0, from); i < Math.Min(data.Length, to); i++)
            sum += data[i] * (double)data[i];
        return Math.Sqrt(sum / Math.Max(1, Math.Min(data.Length, to) - Math.Max(0, from)));
    }

    private static double DominantFrequency(short[] data, int rate, int from, int to)
    {
        var bestHz = 0.0;
        var bestPower = 0.0;
        for (var hz = 60; hz <= 2000; hz += 2)
        {
            double re = 0;
            double im = 0;
            for (var i = from; i < to; i++)
            {
                var angle = 2 * Math.PI * hz * (i - from) / rate;
                var sample = data[i] / 32768.0;
                re += sample * Math.Cos(angle);
                im -= sample * Math.Sin(angle);
            }
            var power = re * re + im * im;
            if (power > bestPower)
            {
                bestPower = power;
                bestHz = hz;
            }
        }
        return bestHz;
    }

    [Fact]
    public void Midi_reaches_wav_built_in_and_every_ffmpeg_audio_target()
    {
        var planner = fx.Catalog.CreatePlanner();
        Assert.NotNull(planner.Plan("mid", "wav"));
        Assert.Single(planner.Plan("mid", "wav")!.Steps);

        var ffmpeg = fx.Converters.OfType<FfmpegConverter>().Single();
        if (fx.Catalog.StatusOf(ffmpeg).IsAvailable)
            foreach (var target in new[] { "mp3", "m4a", "flac", "ogg", "opus", "aac", "aiff", "w64" })
            {
                var route = planner.Plan("mid", target);
                Assert.NotNull(route);
                Assert.Equal("midi", route!.Steps[0].Converter.Id);
                Assert.Equal("ffmpeg", route.Steps[^1].Converter.Id);
            }

        var notation = planner.Plan("mid", "musicxml");
        Assert.NotNull(notation);
        Assert.Single(notation!.Steps);
        Assert.Equal("midi", notation.Steps[0].Converter.Id);
    }

    [Fact]
    public async Task Middle_c_one_beat_produces_261_Hz_tone_and_decays_before_tail()
    {
        var track = new MidiTests.MidiTrackBuilder().Tempo(0, 120).Note(0, Tpq, 0, 60, 100);
        var wav = await ConvertToWavAsync(MidiTests.MidiBuilder.Format0(Tpq, track), "middle-c.mid");
        var (left, right, rate) = ReadWav(wav);

        Assert.True(left.Length > rate / 2);
        var off = MidiSequence.Parse(File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(wav)!, "middle-c.mid")),
            TestContext.Current.CancellationToken).Timeline.Last(e => e.Kind == MidiEventKind.NoteOff).Time;
        Assert.Equal(0.5, off, precision: 3);
        var hz = DominantFrequency(left, rate, (int)(rate * 0.02), (int)(rate * 0.30));
        Assert.InRange(hz, 256, 268);
        Assert.True(Rms(left, (int)(rate * 0.10), (int)(rate * 0.30)) > 100);
        Assert.True(Rms(left, (int)(rate * 1.9), left.Length) < 20);
        Assert.True(Rms(right, (int)(rate * 0.10), (int)(rate * 0.30)) > 100);
    }

    [Fact]
    public void Tempo_changes_place_events_at_exact_seconds()
    {
        var conductor = new MidiTests.MidiTrackBuilder()
            .Tempo(0, 120).Tempo(Tpq * 4, 60).Tempo(Tpq * 8, 240);
        var melody = new MidiTests.MidiTrackBuilder();
        for (var i = 0; i < 12; i++)
            melody.Note(i * Tpq, Tpq / 2, 0, 60 + i);
        var seq = MidiSequence.Parse(MidiTests.MidiBuilder.Format1(Tpq, conductor, melody), TestContext.Current.CancellationToken);

        var noteOns = seq.Timeline.Where(e => e.Kind == MidiEventKind.NoteOn).Select(e => e.Time).ToArray();
        Assert.Equal(12, noteOns.Length);
        double[] expected = [0, 0.5, 1, 1.5, 2, 3, 4, 5, 6, 6.25, 6.5, 6.75];
        for (var i = 0; i < expected.Length; i++)
            Assert.Equal(expected[i], noteOns[i], precision: 3);
    }

    [Fact]
    public async Task Pan_volume_and_expression_shape_the_stereo_wave()
    {
        static MidiTests.MidiTrackBuilder Voice(int pan, int volume, int expression) =>
            new MidiTests.MidiTrackBuilder().Tempo(0, 120)
                .Control(0, 0, 10, pan).Control(0, 0, 7, volume).Control(0, 0, 11, expression)
                .Note(0, Tpq * 2, 0, 60);

        var leftWav = await ConvertToWavAsync(MidiTests.MidiBuilder.Format0(Tpq, Voice(0, 100, 127)), "left.mid");
        var rightWav = await ConvertToWavAsync(MidiTests.MidiBuilder.Format0(Tpq, Voice(127, 100, 127)), "right.mid");
        var mutedWav = await ConvertToWavAsync(MidiTests.MidiBuilder.Format0(Tpq, Voice(64, 0, 127)), "muted.mid");
        var (lL, lR, rate) = ReadWav(leftWav);
        var (rL, rR, _) = ReadWav(rightWav);
        var (mL, mR, _) = ReadWav(mutedWav);
        var a = (int)(rate * 0.1);
        var b = (int)(rate * 0.6);

        Assert.True(Rms(lL, a, b) > Rms(lR, a, b) * 5);
        Assert.True(Rms(rR, a, b) > Rms(rL, a, b) * 5);
        Assert.True(Rms(mL, a, b) < 20);
        Assert.True(Rms(mR, a, b) < 20);
    }

    [Fact]
    public async Task Sustain_pedal_keeps_notes_alive_after_note_off()
    {
        var sustained = new MidiTests.MidiTrackBuilder().Tempo(0, 120)
            .Control(0, 0, 64, 127).Note(0, Tpq / 2, 0, 60).Control(Tpq, 0, 64, 0);
        var plain = new MidiTests.MidiTrackBuilder().Tempo(0, 120).Note(0, Tpq / 2, 0, 60);

        var held = await ConvertToWavAsync(MidiTests.MidiBuilder.Format0(Tpq, sustained), "sustain.mid");
        var dry = await ConvertToWavAsync(MidiTests.MidiBuilder.Format0(Tpq, plain), "plain.mid");
        var (hL, _, rate) = ReadWav(held);
        var (pL, _, _) = ReadWav(dry);
        // Note-off is at 0.25 s and the pedal lifts at 0.5 s: the sustained note must still ring in between.
        Assert.True(Rms(hL, (int)(rate * 0.30), (int)(rate * 0.45)) > Rms(pL, (int)(rate * 0.30), (int)(rate * 0.45)) * 2);
    }

    [Fact]
    public async Task Program_changes_and_drums_produce_distinct_audio()
    {
        var piano = await ConvertToWavAsync(MidiTests.MidiBuilder.Format0(Tpq,
            new MidiTests.MidiTrackBuilder().Tempo(0, 120).Program(0, 0, 0).Note(0, Tpq, 0, 60)), "piano.mid");
        var strings = await ConvertToWavAsync(MidiTests.MidiBuilder.Format0(Tpq,
            new MidiTests.MidiTrackBuilder().Tempo(0, 120).Program(0, 0, 48).Note(0, Tpq, 0, 60)), "strings.mid");
        var drums = await ConvertToWavAsync(MidiTests.MidiBuilder.Format0(Tpq,
            new MidiTests.MidiTrackBuilder().Tempo(0, 120).Note(0, Tpq / 4, 9, 36, 120)), "kick.mid");

        var (pL, _, r) = ReadWav(piano);
        var (sL, _, _) = ReadWav(strings);
        var (dL, _, _) = ReadWav(drums);
        Assert.NotEqual(pL, sL);
        Assert.True(Rms(dL, (int)(r * 0.01), (int)(r * 0.20)) > 100);
        Assert.True(Rms(dL, (int)(r * 0.9), dL.Length) < 20);
    }

    [Fact]
    public void Loop_markers_and_cc111_repeat_but_stay_bounded()
    {
        var track = new MidiTests.MidiTrackBuilder()
            .Tempo(0, 120)
            .Marker(0, "loopStart")
            .Note(0, Tpq / 2, 0, 60)
            .Marker(Tpq, "loopEnd")
            .Note(Tpq, Tpq / 2, 0, 64);
        var seq = MidiSequence.Parse(MidiTests.MidiBuilder.Format0(Tpq, track), TestContext.Current.CancellationToken);
        var ons = seq.Timeline.Count(e => e.Kind == MidiEventKind.NoteOn);
        Assert.InRange(ons, 4, 6); // first pass + up to two loop passes, two notes per pass
        Assert.True(seq.TotalSeconds < 8);

        var cc111 = new MidiTests.MidiTrackBuilder()
            .Tempo(0, 120).Control(0, 0, 111, 0).Note(0, Tpq / 2, 0, 60);
        var seq2 = MidiSequence.Parse(MidiTests.MidiBuilder.Format0(Tpq, cc111), TestContext.Current.CancellationToken);
        Assert.InRange(seq2.Timeline.Count(e => e.Kind == MidiEventKind.NoteOn), 2, MidiSequence.MaxLoopPasses);
        Assert.True(seq2.TotalSeconds <= MidiSequence.MaxRenderSeconds);
    }

    [Fact]
    public async Task Malformed_empty_and_too_long_midi_are_refused()
    {
        var dir = fx.NewFolder();
        static async Task AssertRefused(EngineFixture f, string dir, string name, byte[] bytes, string expected)
        {
            var path = Path.Combine(dir, name);
            await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);
            var job = await f.ConvertAsync([path], new Preset { TargetFormat = "wav" });
            Assert.Equal(JobState.Failed, job.State);
            Assert.Equal(expected, Assert.Single(job.Files).ErrorKey);
        }

        var empty = new MidiTests.MidiTrackBuilder().Tempo(0, 120);
        await AssertRefused(fx, dir, "empty.mid", MidiTests.MidiBuilder.Format0(Tpq, empty), "error.midi_empty");
        await AssertRefused(fx, dir, "notmidi.mid", "hello world this is not a midi"u8.ToArray(), "error.midi_not_midi");
        await AssertRefused(fx, dir, "cut.mid", MidiTests.MidiBuilder.Format0(Tpq, empty)[..20], "error.midi_damaged");
        await AssertRefused(fx, dir, "format2.mid", MidiTests.MidiBuilder.RawSmf(2, Tpq, false, empty.Build()), "error.midi_format_unsupported");
        await AssertRefused(fx, dir, "smpte.mid", MidiTests.MidiBuilder.RawSmf(0, 0xE728, false, empty.Build()), "error.midi_smpte_unsupported");

        // One huge delta tick (0x0FFFFFFF) at 120 BPM is over 900 seconds of sound.
        using var ms = new MemoryStream();
        ms.Write([0xFF, 0xFF, 0xFF, 0x7F, 0x90, 60, 100, 0x00, 0xFF, 0x2F, 0x00]);
        await AssertRefused(fx, dir, "huge.mid",
            MidiTests.MidiBuilder.RawSmf(0, Tpq, false, ms.ToArray()), "error.midi_too_large");
    }
}
