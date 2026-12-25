// What of an Audacity project's document can be heard: every audible clip channel with its place, gain and envelope.

using System.Globalization;
using Filee.Core.Conversion;

namespace Filee.Engines.Media.Audacity;

/// <summary>Which output channel a clip channel goes to.</summary>
internal enum Side
{
    Both,
    Left,
    Right,
}

/// <summary>A run of samples: a row of <c>sampleblocks</c>, or silence when <paramref name="Id"/> is zero or less.</summary>
internal readonly record struct Block(long Start, long Length, long Id);

/// <summary>A volume envelope point, in seconds from the start of the clip's (untrimmed) samples.</summary>
internal readonly record struct EnvelopePoint(double Time, double Value);

/// <summary>
/// One channel of a clip. Samples <paramref name="First"/> up to <paramref name="End"/> of its sequence are heard;
/// sample 0 lies at <paramref name="Offset"/> seconds.
/// </summary>
internal sealed record Voice(
    Block[] Blocks, long Samples, int Rate, double Offset, long First, long End, Side Side, float Left, float Right,
    EnvelopePoint[] Envelope, bool Linear);

/// <summary>The audible part of a project.</summary>
/// <param name="Rate">The project's sample rate, which is the mix's.</param>
/// <param name="Stereo">False when every audible track is mono and centred.</param>
/// <param name="Stretched">Clips left out because they are time-stretched or pitch-shifted.</param>
/// <param name="Effects">Realtime effects that are switched on, which the mix doesn't apply.</param>
/// <param name="Warped">The project has a time track that changes the speed, which the mix doesn't apply.</param>
internal sealed record AudacityProject(int Rate, bool Stereo, IReadOnlyList<Voice> Voices, int Stretched, int Effects, bool Warped)
{
    private const int MaxTracks = 256;
    private const int MaxClips = 10_000;
    private const int MaxBlocks = 200_000;
    private const int MaxEnvelopePoints = 200_000;
    private const long MaxSamples = 1L << 40;
    private const double MaxGain = 1000;

    public static AudacityProject Read(XmlNode root, CancellationToken cancellationToken)
    {
        if (root.Name != "project")
            throw BinaryXml.Unsupported($"the document is a {root.Name}");
        var rate = RateOf(root, 44100);
        var tempo = root.Number("time_signature_tempo", 0);

        var tracks = root.Elements("wavetrack").ToList();
        if (tracks.Count > MaxTracks)
            throw BinaryXml.TooLarge($"more than {MaxTracks} tracks");

        // A stereo track is two tracks, the first one marked as linked; its settings count for both.
        var channels = new List<(XmlNode Track, XmlNode Settings, Side Side)>();
        for (var i = 0; i < tracks.Count; i++)
        {
            if (tracks[i].Integer("linked", 0) != 0 && i + 1 < tracks.Count)
            {
                channels.Add((tracks[i], tracks[i], Side.Left));
                channels.Add((tracks[i + 1], tracks[i], Side.Right));
                i++;
            }
            else
            {
                channels.Add((tracks[i], tracks[i], Side.Both));
            }
        }

        var anySolo = channels.Any(c => c.Settings.Flag("solo", false));
        var effects = ActiveEffects(root);
        var voices = new List<Voice>();
        var (stereo, stretched, clips, blocks, points) = (false, 0, 0, 0, 0);
        foreach (var (track, settings, side) in channels)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (anySolo ? !settings.Flag("solo", false) : settings.Flag("mute", false))
                continue;
            if (side != Side.Right)
                effects += ActiveEffects(settings);
            var gain = Gain(settings, settings.Attributes.ContainsKey("gain") ? "gain" : "volume");
            var pan = Math.Clamp(settings.Number("pan", 0), -1, 1);
            var trackRate = RateOf(track, rate);

            // Only the track's own clips: a clip inside a clip is a cut line, which isn't heard.
            foreach (var clip in track.Elements("waveclip"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++clips > MaxClips)
                    throw BinaryXml.TooLarge($"more than {MaxClips} clips");
                var sequences = clip.Elements("sequence").ToList();
                if (sequences.Count > (side == Side.Both ? 2 : 1))
                    throw BinaryXml.Unsupported("a clip with several sequences");

                var clipRate = RateOf(clip, trackRate);
                var offset = clip.Number("offset", 0);
                var trimLeft = Math.Max(0, clip.Number("trimLeft", 0));
                var trimRight = Math.Max(0, clip.Number("trimRight", 0));
                var isStretched = Math.Abs(StretchRatio(clip, tempo) - 1) > 1e-6 || clip.Number("centShift", 0) != 0;
                var (envelope, linear) = Envelope(clip, ref points);
                var clipGain = gain * Gain(clip, "gain");
                var counted = false;

                for (var channel = 0; channel < sequences.Count; channel++)
                {
                    var (sequence, samples) = Sequence(sequences[channel], ref blocks, cancellationToken);
                    var first = (long)Math.Min(samples, Math.Round(trimLeft * clipRate));
                    var end = samples - (long)Math.Min(samples, Math.Round(trimRight * clipRate));
                    if (first >= end)
                        continue;
                    if (isStretched)
                    {
                        if (!counted)
                            stretched++;
                        counted = true;
                        continue;
                    }
                    var to = sequences.Count == 2 ? (channel == 0 ? Side.Left : Side.Right) : side;
                    stereo |= to != Side.Both || pan != 0;
                    voices.Add(new Voice(sequence, samples, clipRate, offset, first, end, to,
                        (float)(clipGain * (pan > 0 ? 1 - pan : 1)), (float)(clipGain * (pan < 0 ? 1 + pan : 1)), envelope, linear));
                }
            }
        }

        var warped = root.Elements("timetrack").SelectMany(t => t.Elements("envelope")).Any(e => e.Elements("controlpoint").Any());
        return new AudacityProject(rate, stereo, voices, stretched, effects, warped);
    }

    /// <summary>
    /// How much longer the clip plays than its samples, as Audacity works it out. Audacity 3 fits every clip to the
    /// project's tempo; Audacity 4 only those marked for it, and a clip can carry a tempo of its own.
    /// </summary>
    private static double StretchRatio(XmlNode clip, double projectTempo)
    {
        var raw = clip.Number("rawAudioTempo", 0);
        var tempo = clip.Number("clipTempo", 0);
        if (tempo <= 0 && clip.Flag("clipStretchToMatchTempo", true))
            tempo = projectTempo;
        return clip.Number("clipStretchRatio", 1) * (raw > 0 && tempo > 0 ? raw / tempo : 1);
    }

    private static int RateOf(XmlNode node, int fallback)
    {
        var rate = node.Number("rate", fallback);
        return rate is >= 1000 and <= 768_000
            ? (int)Math.Round(rate)
            : throw BinaryXml.Damaged(string.Create(CultureInfo.InvariantCulture, $"sample rate {rate}"));
    }

    private static double Gain(XmlNode node, string attribute)
    {
        var gain = node.Number(attribute, 1);
        return gain is >= 0 and <= MaxGain ? gain : throw BinaryXml.Damaged($"{node.Name} {attribute}");
    }

    private static int ActiveEffects(XmlNode node) =>
        node.Elements("effects").Where(list => list.Flag("active", true))
            .Sum(list => list.Elements("effect").Count(effect => effect.Flag("active", true)));

    private static (EnvelopePoint[] Points, bool Linear) Envelope(XmlNode clip, ref int total)
    {
        if (clip.Elements("envelope").FirstOrDefault() is not { } envelope)
            return ([], false);
        var points = new List<EnvelopePoint>();
        foreach (var point in envelope.Elements("controlpoint"))
        {
            if (++total > MaxEnvelopePoints)
                throw BinaryXml.TooLarge($"more than {MaxEnvelopePoints} envelope points");
            points.Add(new EnvelopePoint(point.Number("t", 0), Gain(point, "val")));
        }
        // Audacity's clip envelopes are interpolated in decibels; "db" off means a straight line.
        return ([.. points.OrderBy(p => p.Time)], !envelope.Flag("db", true));
    }

    private static (Block[] Blocks, long Samples) Sequence(XmlNode sequence, ref int total, CancellationToken cancellationToken)
    {
        var samples = sequence.Integer("numsamples", 0);
        if (samples is < 0 or > MaxSamples)
            throw BinaryXml.TooLarge($"{samples} samples");
        var starts = new List<(long Start, long Id)>();
        foreach (var block in sequence.Elements("waveblock"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++total > MaxBlocks)
                throw BinaryXml.TooLarge($"more than {MaxBlocks} blocks");
            starts.Add((block.Integer("start", -1), block.Integer("blockid", long.MinValue)));
        }

        // A block ends where the next one starts.
        var blocks = new Block[starts.Count];
        for (var i = 0; i < blocks.Length; i++)
        {
            var (start, id) = starts[i];
            var next = i + 1 < blocks.Length ? starts[i + 1].Start : samples;
            if (start < 0 || next < start || next > samples || i == 0 && start != 0 || id < 0 && -id != next - start)
                throw BinaryXml.Damaged("block positions");
            blocks[i] = new Block(start, next - start, id);
        }
        return blocks.Length > 0 || samples == 0 ? (blocks, samples) : throw BinaryXml.Damaged("a sequence without blocks");
    }
}
