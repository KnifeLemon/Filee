// Registry mapping embroidery format ids to their embroidery readers and writers.

using Filee.Engines.Embroidery.Formats;
using static Filee.Engines.Embroidery.EmbroideryHelpers;
using static Filee.Engines.Embroidery.EmbroideryStitchTools;

namespace Filee.Engines.Embroidery;

/// <summary>One embroidery format: label, output extension, reader and writer.</summary>
internal sealed record EmbroideryCodec(
    string Id,
    string Label,
    string Extension,
    Func<byte[], EmbroideryPattern> Read,
    Func<EmbroideryPattern, string?, byte[]> Write);

/// <summary>Catalogue of all 52 embroidery formats on one shared stitch pipeline.</summary>
internal static class EmbroideryCatalog
{
    private static EmbroideryCodec Codec(
        string id, string label, string extension,
        Func<byte[], EmbroideryPattern> read,
        Func<EmbroideryPattern, string?, byte[]> write) =>
        new(id, label, extension, read, write);

    public static readonly IReadOnlyList<EmbroideryCodec> Formats =
    [
        Codec("dst", "Tajima DST", "dst", DstFormat.Read, DstFormat.Write),
        Codec("jef", "Janome JEF", "jef", JefFormat.Read, JefFormat.Write),
        Codec("pes", "Brother PES", "pes", PesFormat.Read, PesFormat.Write),
        Codec("10o", "Toyota 10o", "10o", A10oFormat.Read, A10oFormat.Write),
        Codec("101", "Mitsubishi HD", "101", Mitsubishi101Format.Read, Mitsubishi101Format.Write),
        Codec("a100", "Toyota A100", "a100", A100Format.Read, A100Format.Write),
        Codec("bro", "Brother BRO", "bro", BroFormat.Read, BroFormat.Write),
        Codec("csd", "Singer CSD", "csd", CsdFormat.Read, CsdFormat.Write),
        Codec("emb-dat", "Barudan DAT (Embroidery)", "dat", DatFormat.Read, DatFormat.Write),
        Codec("dsb", "Barudan DSB", "dsb", DsbFormat.Read, DsbFormat.Write),
        Codec("dsz", "ZSK DSZ", "dsz", DszFormat.Read, DszFormat.Write),
        Codec("emd", "Elna EMD", "emd", EmdFormat.Read, EmdFormat.Write),
        Codec("exp", "Melco EXP", "exp", ExpFormat.Read, ExpFormat.Write),
        Codec("exy", "EXY", "exy", ExyFormat.Read, ExyFormat.Write),
        Codec("fxy", "Fortron FXY", "fxy", FxyFormat.Read, FxyFormat.Write),
        Codec("gt", "Gold Thread GT", "gt", GtFormat.Read, GtFormat.Write),
        Codec("hus", "Husqvarna Viking HUS", "hus", HusFormat.Read, HusFormat.Write),
        Codec("inb", "INB", "inb", InbFormat.Read, InbFormat.Write),
        Codec("iqp", "Intelliquilter IQP", "iqp", IqpFormat.Read, IqpFormat.Write),
        Codec("emb-jefplus", "Janome JEF+", "jef+", JefPlusFormat.Read, JefPlusFormat.Write),
        Codec("emb-jpx", "Janome JPX (Embroidery)", "jpx", JpxFormat.Read, JpxFormat.Write),
        Codec("ksm", "Pfaff KSM", "ksm", KsmFormat.Read, KsmFormat.Write),
        Codec("m3", "Juki AMS M3", "m3", M3Format.Read, M3Format.Write),
        Codec("max", "Pfaff MAX", "max", MaxFormat.Read, MaxFormat.Write),
        Codec("mit", "Mitsubishi MIT", "mit", MitFormat.Read, MitFormat.Write),
        Codec("new", "NEW", "new", NewFormat.Read, NewFormat.Write),
        Codec("emb-pcd", "Pfaff PCD (Embroidery)", "pcd", PcdFormat.Read, PcdFormat.Write),
        Codec("pcq", "Pfaff PCQ", "pcq", PcdFormat.Read, PcdFormat.Write),
        Codec("pcm", "Pfaff PCM", "pcm", PcmFormat.Read, PcmFormat.Write),
        Codec("pcs", "Pfaff PCS", "pcs", PcdFormat.Read, PcdFormat.Write),
        Codec("pec", "Brother PEC", "pec", PecFormat.Read, PecFormat.Write),

        // Brother PHB, PHC and PEC all decode through the shared PEC stitch core.
        Codec("phb", "Brother PHB", "phb", PhbFormat.Read, PhbFormat.Write),
        Codec("phc", "Brother PHC", "phc", PhcFormat.Read, PhcFormat.Write),
        Codec("pmu", "Proel ProWin PMU", "pmu", PmuFormat.Read, PmuFormat.Write),
        Codec("pum", "Proel ProFlex PUM", "pum", PumFormat.Read, PumFormat.Write),
        Codec("sew", "Janome SEW", "sew", SewFormat.Read, SewFormat.Write),
        Codec("sef", "Wings SEF", "sef", SefFormat.Read, SefFormat.Write),
        Codec("shv", "Husqvarna Viking SHV", "shv", ShvFormat.Read, ShvFormat.Write),
        Codec("emb-spx", "Singer SPX (Embroidery)", "spx", SpxFormat.Read, SpxFormat.Write),
        Codec("sst", "Sunstar SST", "sst", SstFormat.Read, SstFormat.Write),
        Codec("stc", "Sunstar STC", "stc", StcFormat.Read, StcFormat.Write),
        Codec("stx", "Sunstar STX", "stx", StxFormat.Read, StxFormat.Write),
        Codec("emb-tap", "Happy TAP", "tap", TapFormat.Read, TapFormat.Write),
        Codec("tbf", "Tajima TBF", "tbf", TbfFormat.Read, TbfFormat.Write),
        Codec("u01", "Barudan U01", "u01", U01Format.Read, U01Format.Write),
        Codec("vip", "Pfaff VIP", "vip", VipFormat.Read, VipFormat.Write),
        Codec("vp3", "Pfaff VP3", "vp3", Vp3Format.Read, Vp3Format.Write),
        Codec("vp4", "Pfaff VP4", "vp4", Vp4Format.Read, Vp4Format.Write),
        Codec("xxx", "Singer XXX", "xxx", XxxFormat.Read, XxxFormat.Write),
        Codec("z01", "ZSK TC Z01", "z01", Z01Format.Read, Z01Format.Write),
        Codec("zhs", "Zangs ZHS", "zhs", ZhsFormat.Read, ZhsFormat.Write),
        Codec("zxy", "Zangs ZXY", "zxy", ZxyFormat.Read, ZxyFormat.Write),
    ];

    private static readonly Dictionary<string, EmbroideryCodec> ById =
        Formats.ToDictionary(f => f.Id, StringComparer.OrdinalIgnoreCase);

    /// <summary>Every embroidery format id, including DST, JEF and PES.</summary>
    public static readonly IReadOnlyList<string> AllIds = Formats.Select(f => f.Id).ToArray();

    public static bool TryGet(string id, out EmbroideryCodec codec) => ById.TryGetValue(id, out codec!);

    /// <summary>Per-extension single-record delta cap for readers that split long stitches via jumps.</summary>
    private static int SplitMaxDelta(string extension) => extension.ToLowerInvariant() switch
    {
        "exp" or "stx" or "tbf" or "u01" or "dsb" or "emd" or "jpx" or "a100" or "bro" or
        "sew" or "dat" or "hus" or "vip" or "csd" or "stc" or "shv" or "zhs" or "101" => 127,
        "10o" or "dsz" or "fxy" or "gt" or "inb" or "ksm" or "new" or "sst" or "z01" or "zxy" => 255,
        "mit" => 62,
        _ => 0,
    };

    /// <summary>Reads a design, merging split long stitches from delta-limited encoders.</summary>
    public static EmbroideryPattern Read(string id, byte[] data)
    {
        if (!ById.TryGetValue(id, out var codec))
            throw new InvalidDataException($"Can't read {id} as an embroidery design.");
        var pattern = codec.Read(data);
        var maxSplitDelta = SplitMaxDelta(codec.Extension);
        if (maxSplitDelta > 0)
        {
            var (stitches, count) = CoalesceSplitLongStitches(pattern.Stitches, pattern.StitchCount, maxSplitDelta);
            if (!ReferenceEquals(stitches, pattern.Stitches) || count != pattern.StitchCount)
                pattern = new EmbroideryPattern(stitches, count, pattern.Threads, pattern.Metadata);
        }
        pattern = codec.Extension is "iqp" or "max" or "spx" ? StripLeadingTravel(pattern) : pattern;
        CheckPlausible(pattern);
        return pattern;
    }

    // Many machine extensions are shared with split archives, 3D models and maps. Real designs have closely spaced
    // stitches inside a bounded hoop; random bytes produce erratic long jumps, huge coordinates or almost no stitches.
    private static void CheckPlausible(EmbroideryPattern pattern)
    {
        double px = 0, py = 0, total = 0, maxCoord = 0;
        var stitches = 0;
        var shortStitches = 0;
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var b = i * StitchStride;
            var x = pattern.Stitches[b];
            var y = pattern.Stitches[b + 1];
            if (!double.IsFinite(x) || !double.IsFinite(y))
                throw new InvalidDataException("Non-finite coordinate in embroidery file.");
            maxCoord = Math.Max(maxCoord, Math.Max(Math.Abs(x), Math.Abs(y)));
            var command = (EmbroideryCommand)pattern.Stitches[b + 2];
            if (command == EmbroideryCommand.Stitch)
            {
                var step = Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py));
                px = x;
                py = y;
                stitches++;
                total += step;
                if (step <= 200)
                    shortStitches++;
            }
            else if (command is EmbroideryCommand.Jump or EmbroideryCommand.ColorChange)
            {
                px = x;
                py = y;
            }
        }
        if (maxCoord > 20_000)
            throw new InvalidDataException("Embroidery coordinates outside the plausible design area.");
        if (stitches == 0)
            throw new InvalidDataException("Embroidery file has no stitches.");
        if (total == 0 && stitches >= 10)
            throw new InvalidDataException("Embroidery file contains only zero-length stitches.");
        // Tiny motifs are allowed; anything with enough records to be a real design must mostly stitch.
        if (pattern.StitchCount >= 20 && stitches < 10)
            throw new InvalidDataException("Embroidery file has almost no stitches.");
        if (pattern.StitchCount < 200 || stitches < 10)
            return;
        if (shortStitches < stitches * 0.9 || total / stitches > 120)
            throw new InvalidDataException("Embroidery stitch lengths are implausible.");
    }

    // Path-only encodings have no jump record: the travel from the origin to the first stitched area is stored as
    // ordinary stitches. Collapse that leading monotone run of long steps into a Jump so it is never drawn as thread.
    private static EmbroideryPattern StripLeadingTravel(EmbroideryPattern pattern)
    {
        var source = pattern.Stitches;
        var count = pattern.StitchCount;
        double px = 0, py = 0, totalDx = 0, totalDy = 0;
        var lastTravel = -1;
        for (var i = 0; i < count; i++)
        {
            var b = i * StitchStride;
            if ((EmbroideryCommand)source[b + 2] != EmbroideryCommand.Stitch)
                break;
            var dx = source[b] - px;
            var dy = source[b + 1] - py;
            if (Math.Sqrt(dx * dx + dy * dy) < 40
                || (totalDx > 0 && dx < 0) || (totalDx < 0 && dx > 0)
                || (totalDy > 0 && dy < 0) || (totalDy < 0 && dy > 0))
                break;
            px = source[b];
            py = source[b + 1];
            totalDx += dx;
            totalDy += dy;
            lastTravel = i;
        }
        if (lastTravel < 1)
            return pattern;

        var kept = count - lastTravel;
        var result = new float[kept * StitchStride];
        var last = lastTravel * StitchStride;
        result[0] = source[last];
        result[1] = source[last + 1];
        result[2] = (int)EmbroideryCommand.Jump;
        Array.Copy(source, last + StitchStride, result, StitchStride, (count - lastTravel - 1) * StitchStride);
        return new EmbroideryPattern(result, kept, pattern.Threads, pattern.Metadata);
    }

    public static byte[] Write(string id, EmbroideryPattern pattern)
    {
        if (!ById.TryGetValue(id, out var codec))
            throw new InvalidDataException($"Can't write {id} as an embroidery design.");
        return codec.Write(EmbroideryExportPipeline.Prepare(pattern), id);
    }
}
