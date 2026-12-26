// Deterministic embroidery designs built in code for the codec tests; no sample binaries are stored in the repo.

using Filee.Engines.Embroidery;
using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Tests;

internal static class EmbroideryTestDesigns
{
    /// <summary>A compact three-colour motif with a leading travel, satin-like runs, jumps and trims.</summary>
    public static EmbroideryPattern Motif(int rows = 80, string name = "TESTNAME")
    {
        var buf = new EmbroideryStitchBuffer(rows * 20);
        var threads = new List<EmbroideryThread>
        {
            new EmbroideryThread("#ED171F", "Red"),
            new EmbroideryThread("#FFA500", "Orange"),
            new EmbroideryThread("#006400", "Green"),
        };
        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["name"] = name,
            ["hoop"] = "UniLarge3",
            ["machine"] = "Universal",
        };
        // Needle travel from the origin to the design's first corner, as in a machine export.
        for (var step = 1; step <= 6; step++)
            buf.Push(-50 * step, -50 * step, EmbroideryCommand.Jump);
        var third = rows / 3;
        for (var row = 0; row < rows; row++)
        {
            var cy = -300 + row * 12;
            if (row % third == 0 && row > 0)
                buf.Push(-300, cy, EmbroideryCommand.ColorChange);
            else if (row > 0)
                buf.Push(-300, cy, EmbroideryCommand.Jump);
            for (var col = 0; col < 16; col++)
                buf.Push(-300 + col * 40, cy + (col % 2 == 0 ? 0 : 3), EmbroideryCommand.Stitch);
            // Trim commands are covered by the dedicated command-fidelity tests.
        }
        buf.Push(300, -300 + (rows - 1) * 12, EmbroideryCommand.End);
        return new EmbroideryPattern(buf.ToArray(), buf.Count, threads, metadata);
    }

    /// <summary>A design with sequin drops for sequin-aware codecs.</summary>
    public static EmbroideryPattern Sequins()
    {
        var source = Motif(20, "SEQUINS");
        var data = (float[])source.Stitches.Clone();
        for (var i = 0; i < 10; i++)
        {
            var b = (i * 7 + 3) * StitchStride;
            data[b + 2] = (int)EmbroideryCommand.SequinEject;
        }
        return new EmbroideryPattern(data, source.StitchCount, source.Threads, source.Metadata);
    }
}
