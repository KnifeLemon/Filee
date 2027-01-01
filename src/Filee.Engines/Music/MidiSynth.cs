// Built-in General MIDI style software synthesizer (#2314): renders a MidiSequence to stereo 16-bit PCM WAV.
//
// Original additive wavetables for the 16 General MIDI instrument families, synthesized percussion for channel 10,
// ADSR envelopes, velocity, channel volume / expression / pan / sustain / pitch bend / modulation, 96-voice
// polyphony with voice stealing, a short stereo reverb and a soft master limiter. No external engine, SoundFont
// or third-party sample content is used.

using System.Buffers.Binary;
using Filee.Core.Conversion;

namespace Filee.Engines.Music;

/// <summary>Renders MIDI playback events into a stereo PCM WAV stream.</summary>
internal static class MidiSynth
{
    public const int SampleRate = 44_100;
    public const int Channels = 2;
    private const int BlockFrames = 256;
    private const int MaxVoices = 96;
    private const double TailSeconds = 1.6;
    private const double MaxVoiceSeconds = 20;
    private const double TwoPi = Math.PI * 2;

    private const int TableSize = 2048;
    private const int TableMask = TableSize - 1;

    private static readonly InstrumentSpec[] Families =
    [
        // 0 Piano
        new([1.0, 0.52, 0.28, 0.16, 0.10, 0.06, 0.03, 0.02], 0.004, 0.9, 0.25, 0.40, 2.2, 0, 0, 1.0),
        // 1 Chromatic percussion (bells, mallets)
        new([1.0, 0.35, 0.22, 0.14, 0.10, 0.07, 0.05, 0.04], 0.002, 1.4, 0.05, 1.10, 4.0, 0, 0, 0.9),
        // 2 Organ
        new([1.0, 0.70, 0.48, 0.30, 0.22, 0.15, 0.10, 0.06], 0.012, 0.1, 0.95, 0.12, 8.0, 0, 0, 0.75),
        // 3 Guitar
        new([1.0, 0.62, 0.36, 0.20, 0.12, 0.07, 0.04, 0.02], 0.003, 0.7, 0.20, 0.28, 2.8, 0, 0, 0.95),
        // 4 Bass
        new([1.0, 0.55, 0.22, 0.10, 0.05, 0.02, 0.01, 0.01], 0.006, 0.5, 0.65, 0.20, 3.5, 0, 0, 1.05),
        // 5 Strings
        new([1.0, 0.60, 0.40, 0.28, 0.18, 0.12, 0.08, 0.05], 0.110, 0.4, 0.85, 0.42, 4.0, 5.2, 6, 0.72),
        // 6 Ensemble / choir (voice oohs, aahs)
        new([1.0, 0.55, 0.34, 0.20, 0.14, 0.09, 0.05, 0.03], 0.085, 0.5, 0.88, 0.38, 3.5, 5.0, 5, 0.78),
        // 7 Brass
        new([1.0, 0.72, 0.50, 0.34, 0.24, 0.16, 0.10, 0.06], 0.035, 0.3, 0.85, 0.22, 1.8, 0, 0, 0.85),
        // 8 Reed
        new([1.0, 0.30, 0.42, 0.18, 0.22, 0.10, 0.08, 0.04], 0.025, 0.3, 0.80, 0.20, 2.0, 4.5, 3, 0.85),
        // 9 Pipe (flute)
        new([1.0, 0.28, 0.12, 0.06, 0.03, 0.02, 0.01, 0.01], 0.045, 0.2, 0.92, 0.20, 2.5, 5.0, 4, 0.85),
        // 10 Synth lead
        new([1.0, 0.65, 0.50, 0.38, 0.28, 0.20, 0.14, 0.10], 0.008, 0.3, 0.85, 0.22, 2.0, 5.5, 4, 0.70),
        // 11 Synth pad
        new([1.0, 0.45, 0.32, 0.20, 0.14, 0.10, 0.06, 0.04], 0.180, 0.6, 0.90, 0.70, 4.5, 4.0, 8, 0.68),
        // 12 Synth effects
        new([1.0, 0.40, 0.30, 0.22, 0.16, 0.12, 0.08, 0.06], 0.020, 0.8, 0.50, 0.70, 3.0, 6.0, 7, 0.75),
        // 13 Ethnic
        new([1.0, 0.48, 0.30, 0.22, 0.14, 0.10, 0.06, 0.04], 0.006, 0.6, 0.35, 0.32, 2.2, 0, 0, 0.88),
        // 14 Percussive mallets
        new([1.0, 0.25, 0.16, 0.10, 0.07, 0.05, 0.03, 0.02], 0.002, 0.4, 0.10, 0.35, 2.6, 0, 0, 0.90),
        // 15 Sound effects
        new([1.0, 0.42, 0.26, 0.18, 0.12, 0.08, 0.05, 0.03], 0.005, 0.5, 0.30, 0.30, 2.0, 5.0, 6, 0.80),
    ];

    private readonly record struct InstrumentSpec(
        double[] Harmonics, double Attack, double Decay, double Sustain, double Release,
        double BrightnessDecay, double VibratoHz, double VibratoCents, double Gain);

    private static readonly float[][] MellowTables = BuildTables(bright: false);
    private static readonly float[][] BrightTables = BuildTables(bright: true);

    private sealed class ChannelState
    {
        public int Program = 0;
        public int Volume = 100;
        public int Expression = 127;
        public int Pan = 64;
        public bool Sustain;
        public int PitchBend = 8192;
        public int Modulation;
        public int Reverb = 40;
        public int Pressure;
    }

    private sealed class Voice
    {
        public required int Channel;
        public required int Pitch;
        public required double StartTime;
        public required double Velocity;
        public required bool IsDrum;
        public int Program;
        public double Age;
        public double Phase;
        public double PrevNoise;
        public uint NoiseSeed;
        public double PanL = 0.7071;
        public double PanR = 0.7071;
        public double Brightness = 1;
        public bool Released;
        public bool HeldBySustain;
        public double ReleaseStartTime;
        public double ReleaseAge;
        public double ReleaseLevel;
        public double KillLevel;
        public double ChannelVolume = 1;
        public int ReverbSend = 40;
    }

    /// <summary>Writes <paramref name="sequence"/> as a stereo 44.1 kHz 16-bit PCM WAV.</summary>
    public static void Render(MidiSequence sequence, Stream output, IProgress<double>? progress, CancellationToken ct)
    {
        if (sequence.NoteCount == 0)
            throw new ConversionRefusedException("error.midi_empty");

        var totalSeconds = Math.Min(MidiSequence.MaxRenderSeconds, sequence.TotalSeconds + TailSeconds);
        var frames = (long)Math.Ceiling(totalSeconds * SampleRate);
        var dataBytes = frames * Channels * 2;
        if (dataBytes > uint.MaxValue - 36)
            throw new ConversionRefusedException("error.midi_too_large", "WAV size");

        WriteHeader(output, dataBytes);

        var channels = new ChannelState[16];
        for (var i = 0; i < channels.Length; i++)
            channels[i] = new ChannelState();
        var voices = new List<Voice>(MaxVoices + 8);
        var reverb = new StereoReverb();
        var timeline = sequence.Timeline;
        var cursor = 0;
        var block = new double[BlockFrames * Channels];
        var pcm = new byte[BlockFrames * Channels * 2];

        for (long frame = 0; frame < frames; frame += BlockFrames)
        {
            ct.ThrowIfCancellationRequested();
            var count = (int)Math.Min(BlockFrames, frames - frame);
            Array.Clear(block, 0, count * Channels);

            for (var i = 0; i < count; i++)
            {
                var time = (frame + i) / (double)SampleRate;
                while (cursor < timeline.Count && timeline[cursor].Time <= time)
                    Apply(timeline[cursor++], channels, voices, time);

                var (left, right, send) = Mix(voices, channels, time);
                var wet = reverb.Process(left, right);
                var wetLevel = 0.16 * Math.Max(0.15, send);
                block[i * 2] = Math.Tanh((left + wet.Left * wetLevel) * 1.05) * 0.95;
                block[i * 2 + 1] = Math.Tanh((right + wet.Right * wetLevel) * 1.05) * 0.95;
            }

            for (var i = voices.Count - 1; i >= 0; i--)
            {
                var v = voices[i];
                if (v.Released && (v.ReleaseAge > MaxVoiceSeconds || v.KillLevel < 0.00015)
                    || v.Age > MaxVoiceSeconds)
                    voices.RemoveAt(i);
            }

            for (var i = 0; i < count * Channels; i++)
            {
                var s = Math.Clamp(block[i], -1.0, 1.0);
                var pcmValue = (short)(s < 0 ? s * 32768 : s * 32767);
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2), pcmValue);
            }
            output.Write(pcm, 0, count * Channels * 2);
            progress?.Report(Math.Min(1, (frame + count) / (double)frames));
        }
    }

    private static void Apply(ScheduledMidiEvent e, ChannelState[] channels, List<Voice> voices, double now)
    {
        var ch = channels[Math.Clamp(e.Channel, 0, 15)];
        switch (e.Kind)
        {
            case MidiEventKind.NoteOn:
                NoteOn(ch, e.Channel, e.Data1, e.Data2, now, voices);
                break;

            case MidiEventKind.NoteOff:
                foreach (var v in voices)
                    if (v.Channel == e.Channel && v.Pitch == e.Data1 && !v.Released)
                    {
                        if (ch.Sustain)
                            v.HeldBySustain = true;
                        else
                            Release(v, now);
                    }
                break;

            case MidiEventKind.ProgramChange:
                ch.Program = e.Data1;
                break;

            case MidiEventKind.ControlChange:
                Controller(ch, e.Channel, e.Data1, e.Data2, now, voices);
                break;

            case MidiEventKind.PitchBend:
                ch.PitchBend = (e.Data2 << 7) | e.Data1;
                break;

            case MidiEventKind.ChannelPressure:
            case MidiEventKind.PolyPressure:
                ch.Pressure = e.Data1;
                break;

            case MidiEventKind.AllNotesOff:
            case MidiEventKind.AllSoundOff:
                foreach (var v in voices)
                {
                    if (v.Channel != e.Channel && e.Channel >= 0)
                        continue;
                    if (e.Kind == MidiEventKind.AllSoundOff)
                        Kill(v, now);
                    else
                        Release(v, now);
                }
                break;
        }
    }

    private static void Controller(ChannelState ch, int channel, int controller, int value, double now, List<Voice> voices)
    {
        switch (controller)
        {
            case 1: ch.Modulation = value; break;
            case 7: ch.Volume = value; break;
            case 10: ch.Pan = value; break;
            case 11: ch.Expression = value; break;
            case 64:
                ch.Sustain = value >= 64;
                if (!ch.Sustain)
                    foreach (var v in voices)
                        if (v.Channel == channel && v.HeldBySustain)
                        {
                            v.HeldBySustain = false;
                            Release(v, now);
                        }
                break;
            case 91: ch.Reverb = value; break;
            case 120:
                foreach (var v in voices)
                    if (v.Channel == channel)
                        Kill(v, now);
                break;
            case 121:
                ch.Volume = 100;
                ch.Expression = 127;
                ch.Pan = 64;
                ch.Modulation = 0;
                ch.PitchBend = 8192;
                ch.Reverb = 40;
                ch.Pressure = 0;
                if (ch.Sustain)
                {
                    ch.Sustain = false;
                    foreach (var v in voices)
                        if (v.Channel == channel && v.HeldBySustain)
                        {
                            v.HeldBySustain = false;
                            Release(v, now);
                        }
                }
                break;
            case 123:
                foreach (var v in voices)
                    if (v.Channel == channel && !v.Released)
                        Release(v, now);
                break;
        }
    }

    private static void NoteOn(ChannelState ch, int channel, int pitch, int velocity, double now, List<Voice> voices)
    {
        var isDrum = channel == 9;
        // Retriggering the same pitch ends the earlier voice, like a real MIDI synth.
        foreach (var v in voices)
            if (v.Channel == channel && v.Pitch == pitch && !v.Released)
                Release(v, now);

        if (voices.Count >= MaxVoices)
        {
            var oldest = 0;
            for (var i = 1; i < voices.Count; i++)
                if (voices[i].StartTime < voices[oldest].StartTime)
                    oldest = i;
            voices.RemoveAt(oldest);
        }

        var pan = (ch.Pan - 64) / 63.0;
        var angle = (Math.Clamp(pan, -1, 1) + 1) * Math.PI / 4;
        voices.Add(new Voice
        {
            Channel = channel,
            Pitch = pitch,
            StartTime = now,
            Velocity = velocity / 127.0,
            IsDrum = isDrum,
            Program = isDrum ? 0 : ch.Program,
            PanL = (float)Math.Cos(angle),
            PanR = (float)Math.Sin(angle),
            Brightness = isDrum ? 1 : 0.35 + 0.65 * (velocity / 127.0),
            ChannelVolume = (ch.Volume / 100.0) * (ch.Expression / 127.0),
            ReverbSend = ch.Reverb,
            NoiseSeed = (uint)(0x9E3779B9u ^ (uint)(channel * 131 + pitch * 37 + (int)(now * 1000))),
            KillLevel = 1,
        });
    }

    private static void Kill(Voice v, double now)
    {
        v.KillLevel = 0;
        v.Released = true;
        v.ReleaseStartTime = now;
        v.ReleaseAge = 0;
        v.ReleaseLevel = 0;
    }

    private static void Release(Voice v, double now)
    {
        if (v.Released)
            return;
        v.Released = true;
        v.ReleaseStartTime = now;
        v.ReleaseAge = 0;
        var spec = Families[v.Program >> 3];
        v.ReleaseLevel = v.IsDrum ? 0 : Envelope(v.Age, v.KillLevel, spec);
        if (v.KillLevel == 0)
            v.ReleaseLevel = 0;
    }

    private static (double Left, double Right, double Send) Mix(List<Voice> voices, ChannelState[] channels, double now)
    {
        double left = 0;
        double right = 0;
        double sendSum = 0;
        double ampSum = 0;
        for (var i = 0; i < voices.Count; i++)
        {
            var v = voices[i];
            var ch = channels[v.Channel];
            v.Age = now - v.StartTime;
            if (v.IsDrum && v.Age > 1.5)
                Kill(v, now);
            if (v.Released)
                v.ReleaseAge = now - v.ReleaseStartTime;

            var spec = Families[v.Program >> 3];
            var env = v.IsDrum ? 1.0 : Envelope(v.Age, v.KillLevel, spec);
            if (v.Released)
            {
                var releaseSeconds = v.IsDrum ? 0.05 : spec.Release;
                var p = releaseSeconds > 0 ? v.ReleaseAge / releaseSeconds : 1;
                env *= p >= 1 ? 0 : v.ReleaseLevel * (1 - p) * (1 - p);
            }

            var sample = v.IsDrum
                ? DrumSample(v)
                : ToneSample(v, ch, spec);
            var level = sample * env * Math.Pow(v.Velocity, 1.25) * v.ChannelVolume * spec.Gain * 0.55;
            left += level * v.PanL;
            right += level * v.PanR;
            var amp = Math.Abs(level);
            sendSum += amp * (v.ReverbSend / 40.0);
            ampSum += amp;
            if (v.Released && env <= 0.00001)
                v.KillLevel = 0;
        }
        return (left, right, ampSum > 0 ? Math.Min(2.5, sendSum / ampSum) : 1);
    }

    private static double ToneSample(Voice v, ChannelState ch, InstrumentSpec spec)
    {
        var bend = (ch.PitchBend - 8192) / 8192.0 * 2.0;
        var vibrato = (ch.Modulation / 127.0 * 8 + ch.Pressure / 127.0 * 2) * spec.VibratoCents / 1200.0
            * Math.Sin(TwoPi * spec.VibratoHz * v.Age);
        var semitones = v.Pitch - 69 + bend + vibrato;
        var freq = 440 * Math.Pow(2, semitones / 12.0);
        v.Phase += freq / SampleRate * TableSize;

        var mellow = WaveSample(MellowTables[v.Program >> 3], v.Phase);
        var bright = WaveSample(BrightTables[v.Program >> 3], v.Phase);
        var brightness = spec.BrightnessDecay > 0
            ? 0.28 + 0.72 * Math.Exp(-v.Age / spec.BrightnessDecay) * v.Brightness
            : 0.5;
        return bright * brightness + mellow * (1 - brightness);
    }

    private static double Envelope(double age, double killLevel, InstrumentSpec spec)
    {
        if (killLevel == 0)
            return 0;
        if (age < spec.Attack)
            return Math.Max(0, age / Math.Max(0.001, spec.Attack));
        if (age < spec.Attack + spec.Decay)
        {
            var p = (age - spec.Attack) / Math.Max(0.001, spec.Decay);
            return spec.Sustain + (1 - spec.Sustain) * (1 - p) * (1 - p);
        }
        return spec.Sustain;
    }

    private static double DrumSample(Voice v)
    {
        var noise = NextNoise(ref v.NoiseSeed);
        var hp = noise - v.PrevNoise;
        v.PrevNoise = noise;
        var age = v.Age;
        var pitch = v.Pitch;

        if (pitch is 35 or 36) // Kick
        {
            var freq = 45 + 120 * Math.Exp(-age * 35);
            v.Phase += freq / SampleRate * TwoPi;
            return Math.Sin(v.Phase) * Math.Exp(-age * 8) + hp * 0.25 * Math.Exp(-age * 140);
        }
        if (pitch is 38 or 40) // Snare
        {
            v.Phase += 185 / SampleRate * TwoPi;
            return Math.Sin(v.Phase) * 0.45 * Math.Exp(-age * 22) + hp * 0.75 * Math.Exp(-age * 17);
        }
        if (pitch is 42 or 44 or 46) // Hi-hat
        {
            var decay = pitch == 42 ? 55 : pitch == 44 ? 25 : 12;
            return hp * 0.55 * Math.Exp(-age * decay);
        }
        if (pitch is 41 or 43 or 45 or 47 or 48 or 50) // Toms
        {
            var baseHz = 70 + (57 - pitch) * 14.0;
            var freq = baseHz * (1 + 0.45 * Math.Exp(-age * 25));
            v.Phase += freq / SampleRate * TwoPi;
            return Math.Sin(v.Phase) * Math.Exp(-age * 9);
        }
        if (pitch is >= 49 and <= 59) // Cymbals, ride, bells
        {
            v.Phase += 520 / SampleRate * TwoPi;
            var metal = Math.Sin(v.Phase) * 0.3 + Math.Sin(v.Phase * 1.41) * 0.25
                + Math.Sin(v.Phase * 1.93) * 0.2 + Math.Sin(v.Phase * 2.71) * 0.15;
            return (metal * 0.65 + hp * 0.55) * Math.Exp(-age * (pitch == 59 ? 7 : 2.6));
        }
        if (pitch == 39) // Clap
        {
            var burst = Math.Exp(-age * 32) + (age > 0.010 ? Math.Exp(-(age - 0.010) * 32) : 0)
                + (age > 0.020 ? Math.Exp(-(age - 0.020) * 24) : 0);
            return hp * 0.55 * burst;
        }
        // Rim, shaker, cowbell, wood block and other percussion names.
        var tone = 220 + (pitch - 35) * 18;
        v.Phase += tone / SampleRate * TwoPi;
        return (Math.Sin(v.Phase) * 0.35 + hp * 0.45) * Math.Exp(-age * 28);
    }

    private static double NextNoise(ref uint seed)
    {
        seed = seed * 1664525u + 1013904223u;
        return (seed >> 8) / 8388608.0 - 1.0;
    }

    private static double WaveSample(float[] table, double phase)
    {
        var index = (int)phase;
        var frac = phase - index;
        return table[index & TableMask] * (1 - frac) + table[(index + 1) & TableMask] * frac;
    }

    private static float[][] BuildTables(bool bright)
    {
        var result = new float[Families.Length][];
        for (var f = 0; f < Families.Length; f++)
        {
            var harmonics = Families[f].Harmonics;
            var table = new float[TableSize];
            var peak = 0.0;
            for (var i = 0; i < TableSize; i++)
            {
                var angle = TwoPi * i / TableSize;
                var sum = 0.0;
                for (var h = 1; h <= harmonics.Length; h++)
                {
                    var weight = harmonics[h - 1] * (bright ? 1.0 + 0.16 * h : 1.0 / Math.Sqrt(h));
                    sum += weight * Math.Sin(angle * h);
                }
                table[i] = (float)sum;
                peak = Math.Max(peak, Math.Abs(sum));
            }
            if (peak > 0)
                for (var i = 0; i < TableSize; i++)
                    table[i] = (float)(table[i] / peak * 0.9);
            result[f] = table;
        }
        return result;
    }

    private static void WriteHeader(Stream output, long dataBytes)
    {
        var header = new byte[44];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), (uint)(dataBytes + 36));
        "WAVEfmt "u8.CopyTo(header.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(20), 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(22), Channels);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), SampleRate * Channels * 2);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(32), Channels * 2);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(34), 16);
        "data"u8.CopyTo(header.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40), (uint)dataBytes);
        output.Write(header);
    }

    /// <summary>Short stereo feedback comb reverb, damped in the feedback path.</summary>
    private sealed class StereoReverb
    {
        private readonly int[] _lengths = [1309, 1637, 1511, 1759];
        private readonly float[][] _lines = [new float[1309], new float[1637], new float[1511], new float[1759]];
        private readonly int[] _positions = new int[4];
        private float _dampL;
        private float _dampR;

        public (double Left, double Right) Process(double left, double right)
        {
            var l = Step(0, (float)left, ref _dampL) + Step(1, (float)left, ref _dampL);
            var r = Step(2, (float)right, ref _dampR) + Step(3, (float)right, ref _dampR);
            return (l * 0.45, r * 0.45);
        }

        private float Step(int line, float input, ref float damp)
        {
            var buf = _lines[line];
            var pos = _positions[line];
            var delayed = buf[pos];
            damp = damp * 0.35f + delayed * 0.65f;
            buf[pos] = input + damp * 0.52f;
            _positions[line] = pos + 1 < _lengths[line] ? pos + 1 : 0;
            return delayed;
        }
    }
}
