// Integration tests over deterministic embroidery designs built in code.

using Filee.Engines.Embroidery;
using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Tests;

public class EmbroiderySampleTests
{
    private static EmbroideryCodec CodecFor(string id) => EmbroideryCatalog.TryGet(id, out var codec)
        ? codec : throw new InvalidDataException($"No codec for {id}");

    private static int Count(EmbroideryPattern pattern, EmbroideryCommand command)
    {
        var total = 0;
        for (var i = 0; i < pattern.StitchCount; i++)
            if ((EmbroideryCommand)pattern.Stitches[i * StitchStride + 2] == command)
                total++;
        return total;
    }

    private static EmbroideryPattern RoundTrip(string id, EmbroideryPattern source) =>
        CodecFor(id).Read(EmbroideryCatalog.Write(id, source));

    private static double MaxStitchSegment(EmbroideryPattern pattern)
    {
        double max = 0, px = 0, py = 0;
        var hasPrev = false;
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var b = i * StitchStride;
            var x = pattern.Stitches[b];
            var y = pattern.Stitches[b + 1];
            var command = (EmbroideryCommand)pattern.Stitches[b + 2];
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
                hasPrev = false;
        }
        return max;
    }

    [Fact]
    public void Every_Format_Round_Trips_A_Three_Colour_Design()
    {
        var source = EmbroideryTestDesigns.Motif();
        foreach (var id in EmbroideryCatalog.AllIds)
        {
            var back = RoundTrip(id, source);
            Assert.True(Count(back, EmbroideryCommand.Stitch) > 500, id);
            Assert.Equal(1, Count(back, EmbroideryCommand.End));
        }
    }

    [Fact]
    public void Dst_Round_Trips_Losslessly()
    {
        var source = EmbroideryTestDesigns.Motif();
        var back = RoundTrip("dst", source);
        Assert.Equal(Count(source, EmbroideryCommand.Stitch), Count(back, EmbroideryCommand.Stitch));
        Assert.Equal(Count(source, EmbroideryCommand.ColorChange), Count(back, EmbroideryCommand.ColorChange));
    }

    [Fact]
    public void Sequin_Dst_Round_Trips_With_Exact_Counts()
    {
        var pattern = EmbroideryTestDesigns.Sequins();
        var back = RoundTrip("dst", pattern);
        Assert.Equal(Count(pattern, EmbroideryCommand.SequinEject), Count(back, EmbroideryCommand.SequinEject));
    }

    [Fact]
    public void Cross_Format_Regressions_Stay_Within_Bounds()
    {
        var source = EmbroideryTestDesigns.Motif();
        Assert.True(MaxStitchSegment(RoundTrip("vp3", source)) < 150);
        Assert.True(Count(RoundTrip("vp4", source), EmbroideryCommand.Stitch) > 500);
        Assert.True(Count(RoundTrip("mit", source), EmbroideryCommand.Stitch) > 500);
    }
}
