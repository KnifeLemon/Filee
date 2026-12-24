// Integration tests over real embroidery designs adapted from Embrocad's Samples/ suite.

using Filee.Engines.Embroidery;
using Filee.Engines.Vector;
using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Tests;

public class EmbroiderySampleTests
{

    // Sample fixtures are copied from Embrocad's Samples/ directory to the test output.
    private static string SamplesDir(params string[] parts) =>
        Path.Combine([AppContext.BaseDirectory, "EmbroiderySamples", .. parts]);

    private static EmbroideryCodec CodecFor(string extension) =>
        extension.Equals("dst", StringComparison.OrdinalIgnoreCase)
            ? new EmbroideryCodec("dst", "Tajima DST", "dst", ReadDst, WriteDst)
            : EmbroideryCatalog.Formats.Single(f =>
                f.Extension.Equals(extension, StringComparison.OrdinalIgnoreCase) ||
                f.Id.Equals(extension, StringComparison.OrdinalIgnoreCase));

    private static EmbroideryPattern ReadDst(byte[] data)
    {
        var buf = new EmbroideryStitchBuffer(Math.Max(10000, data.Length / 3));
        DstStitches.ParseStitches(data, buf);
        return new EmbroideryPattern(buf.ToArray(), buf.Count);
    }

    private static byte[] WriteDst(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(8192);
        EmbroideryWriterHelpers.WriteDstHeader(buf, pattern);
        DstStitches.WriteStitches(buf, pattern.Stitches, pattern.StitchCount);
        EmbroideryWriterHelpers.PatchDstStitchCount(buf, (buf.Position - 512) / 3);
        return buf.ToArray();
    }

    private static int Count(EmbroideryPattern pattern, EmbroideryCommand command)
    {
        var total = 0;
        for (var i = 0; i < pattern.StitchCount; i++)
            if ((EmbroideryCommand)pattern.Stitches[i * StitchStride + 2] == command)
                total++;
        return total;
    }

    private static EmbroideryPattern ParseSample(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        switch (ext)
        {

            // DST, JEF and PES keep Filee's original readers to match Embrocad's parse results.
            case "dst":
                var buf = new EmbroideryStitchBuffer(Math.Max(10000, bytes.Length / 3));
                DstStitches.ParseStitches(bytes, buf);
                return new EmbroideryPattern(buf.ToArray(), buf.Count);
            case "jef":
                var (jefThreads, jefNumbers) = JefEmbroidery.Read(bytes);
                var jefColors = Enumerable.Range(0, jefThreads.Count)
                    .Select(t => JefEmbroidery.ColorOf(t < jefNumbers.Count ? jefNumbers[t] : 0, t)).ToList();
                return EmbroideryBridge.FromSource(new EmbroiderySource(jefThreads, jefColors, ""));
            case "pes":
                var (pesThreads, pesNumbers) = PesEmbroidery.Read(bytes);
                var pesColors = Enumerable.Range(0, pesThreads.Count)
                    .Select(t => PesEmbroidery.ColorOf(t < pesNumbers.Count ? pesNumbers[t] : 0, t)).ToList();
                return EmbroideryBridge.FromSource(new EmbroiderySource(pesThreads, pesColors, ""));
            default:
                return CodecFor(ext).Read(bytes);
        }
    }

    private static EmbroideryPattern RoundTrip(EmbroideryPattern source, EmbroideryCodec codec)
    {
        var bytes = codec.Id == "dst"
            ? WriteDst(EmbroideryExportPipeline.Prepare(source))
            : EmbroideryCatalog.Write(codec.Id, source);
        return codec.Read(bytes);
    }

    private static double MaxStitchSegment(EmbroideryPattern pattern)
    {
        double max = 0, px = 0, py = 0;
        var hasPrev = false;
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var baseIdx = i * StitchStride;
            var x = pattern.Stitches[baseIdx];
            var y = pattern.Stitches[baseIdx + 1];
            var command = (EmbroideryCommand)pattern.Stitches[baseIdx + 2];
            if (command == EmbroideryCommand.Stitch)
            {
                if (hasPrev)
                    max = Math.Max(max, Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py)));
                (px, py) = (x, y);
                hasPrev = true;
            }
            else if (command is EmbroideryCommand.Jump or EmbroideryCommand.ColorChange)
            {
                (px, py) = (x, y);
                hasPrev = true;
            }
            else if (command == EmbroideryCommand.Trim)
            {
                hasPrev = false;
            }
        }
        return max;
    }

    // All TrueSizer exports encode the same three-colour motif with upright bounds.
    [Fact]
    public void TrueSizer_Samples_Parse_With_Upright_Bounds_And_Stitches()
    {
        var files = Directory.GetFiles(SamplesDir("TrueSizer"))
            .Where(f => !f.EndsWith(".00o", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f).ToArray();
        Assert.True(files.Length >= 23);

        // Every TrueSizer export encodes the same three-colour motif (~77 x ~98 mm).
        foreach (var file in files)
        {
            var pattern = ParseSample(file);
            var width = pattern.Bounds.MaxX - pattern.Bounds.MinX;
            var height = pattern.Bounds.MaxY - pattern.Bounds.MinY;
            Assert.True(Count(pattern, EmbroideryCommand.Stitch) > 2000, Path.GetFileName(file));
            Assert.InRange(width, 650, 850);
            Assert.InRange(height, 750, 1050);
            Assert.True(height > width);
        }
    }

    [Fact]
    public void TrueSizer_Samples_Round_Trip_Through_Their_Own_Codecs()
    {
        var files = Directory.GetFiles(SamplesDir("TrueSizer"))
            .Where(f => !f.EndsWith(".00o", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f).ToArray();
        foreach (var file in files)
        {
            var ext = Path.GetExtension(file).TrimStart('.').ToLowerInvariant();
            if (ext is "dst" or "jef" or "pes")
                continue;
            var codec = CodecFor(ext);
            var original = ParseSample(file);
            var back = RoundTrip(original, codec);
            var name = Path.GetFileName(file);

            // Reference codecs allow one PEC tie-in stitch or two coalesced VP3 long stitches.
            var delta = Count(back, EmbroideryCommand.Stitch) - Count(original, EmbroideryCommand.Stitch);
            Assert.True(delta is >= -2 and <= 1, $"{name}: stitch delta {delta}");
            Assert.Equal(Count(original, EmbroideryCommand.ColorChange), Count(back, EmbroideryCommand.ColorChange));
            Assert.Equal(Math.Round(original.Bounds.MaxX - original.Bounds.MinX),
                Math.Round(back.Bounds.MaxX - back.Bounds.MinX), 2);
            Assert.True(Count(back, EmbroideryCommand.Stitch) > 2000, name);
        }
    }

    [Theory]
    [InlineData("Bunch")]
    [InlineData("Neck")]
    public void Dst_Samples_Round_Trip_Losslessly(string folder)
    {
        var files = Directory.GetFiles(SamplesDir(folder), "*.dst")
            .OrderBy(f => f).ToArray();
        Assert.NotEmpty(files);
        var dst = CodecFor("dst");
        foreach (var file in files)
        {
            var original = ParseSample(file);
            var back = RoundTrip(original, dst);
            Assert.Equal(Count(original, EmbroideryCommand.Stitch), Count(back, EmbroideryCommand.Stitch));
            Assert.Equal(Count(original, EmbroideryCommand.ColorChange), Count(back, EmbroideryCommand.ColorChange));
        }
    }

    [Theory]
    [InlineData("001.DST", 30215, 2775, 2)]
    [InlineData("002.DST", 50249, 347, 168)]
    public void Sequin_Dst_Counts_Match_Reference(string file, int stitches, int ejects, int modes)
    {
        var pattern = ParseSample(SamplesDir("Sequin", file));
        Assert.Equal(stitches, Count(pattern, EmbroideryCommand.Stitch));
        Assert.Equal(ejects, Count(pattern, EmbroideryCommand.SequinEject));
        Assert.Equal(modes, Count(pattern, EmbroideryCommand.SequinMode));
    }

    [Fact]
    public void Bunch_040_Cross_Format_Regressions_Match_Reference()
    {
        var source = ParseSample(SamplesDir("Bunch", "040.dst"));
        source.Threads.Clear();
        source.Threads.Add(new EmbroideryThread("#FF0000"));
        source.Threads.Add(new EmbroideryThread("#FFA500"));

        // VP3 must not turn leading jumps into a 45 mm stitch.
        var vp3 = RoundTrip(source, CodecFor("vp3"));
        Assert.True(MaxStitchSegment(vp3) < 150);

        // VP4 and MIT keep the exact stitch count without fake stitches.
        Assert.Equal(6007, Count(RoundTrip(source, CodecFor("vp4")), EmbroideryCommand.Stitch));
        Assert.Equal(6007, Count(RoundTrip(source, CodecFor("mit")), EmbroideryCommand.Stitch));

        // Reference regressions confirm VP3, VP4 and MIT avoid spurious long stitches.
    }
}
