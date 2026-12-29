// Converts between the existing embroidery source model and the embroidery pattern model.

using Filee.Engines.Vector;
using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery;

/// <summary>Bridges existing DST, JEF and PES codecs and the full format catalogue.</summary>
internal static class EmbroideryBridge
{
    public static EmbroideryPattern FromSource(EmbroiderySource source)
    {
        var path = EmbroideryPath.Build(source);
        var buf = new EmbroideryStitchBuffer(Math.Max(1000, path.Count));
        foreach (var (x, y, move) in path)
            buf.Push(x, -y, move switch
            {
                EmbroideryMove.Stitch => EmbroideryCommand.Stitch,
                EmbroideryMove.Jump => EmbroideryCommand.Jump,
                EmbroideryMove.ColorChange => EmbroideryCommand.ColorChange,
                _ => EmbroideryCommand.End,
            });
        var threads = source.Colors.Select(c => new EmbroideryThread(c)).ToList();
        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["name"] = source.Name };
        return new EmbroideryPattern(buf.ToArray(), buf.Count, threads, metadata);
    }

    public static EmbroiderySource ToSource(EmbroideryPattern pattern)
    {
        var threads = new List<List<List<(int X, int Y)>>>();
        threads.Add([]);
        var colors = new List<string>();
        var threadIndex = 0;
        List<(int X, int Y)>? run = null;
        int x = 0, y = 0;

        // A run begins at the needle's previous position when a stitch follows a jump.
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var idx = i * StitchStride;
            var nx = RoundInt(pattern.Stitches[idx]);
            var ny = -RoundInt(pattern.Stitches[idx + 1]); // a pattern's Y points down, the drawing's up
            var command = (EmbroideryCommand)pattern.Stitches[idx + 2];
            switch (command)
            {
                case EmbroideryCommand.Stitch:
                    if (run is null)
                    {
                        run = [(x, y)];
                        threads[threadIndex].Add(run);
                    }
                    run.Add((nx, ny));
                    break;
                case EmbroideryCommand.Jump:
                case EmbroideryCommand.SequinEject:
                    run = null;
                    break;
                case EmbroideryCommand.Trim:
                case EmbroideryCommand.SequinMode:
                    run = null;
                    continue;
                case EmbroideryCommand.ColorChange:

                // Stop and colour change both advance the thread slot.
                case EmbroideryCommand.Stop:
                    run = null;
                    threadIndex++;
                    while (threads.Count <= threadIndex)
                        threads.Add([]);
                    break;
                case EmbroideryCommand.End:
                    run = null;
                    break;
            }
            x = nx;
            y = ny;
        }
        threads.RemoveAll(t => t.Count == 0);
        if (threads.Count == 0)
            threads.Add([]);
        for (var t = 0; t < threads.Count; t++)
        {
            var color = t < pattern.Threads.Count ? NormalizeHexColor(pattern.Threads[t].Color) : "";
            colors.Add(color.Length > 0 ? color : EmbroiderySvg.Fallback(t));
        }
        return new EmbroiderySource(threads, colors, pattern.Name);
    }

    /// <summary>Renders any of the 52 embroidery formats as SVG for the vector engine.</summary>
    public static string ToSvg(string format, byte[] data, bool plain = false)
    {
        var pattern = EmbroideryCatalog.Read(format, data);
        var source = ToSource(pattern);
        var sequins = new List<(int X, int Y)>();
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var idx = i * StitchStride;
            if ((EmbroideryCommand)pattern.Stitches[idx + 2] == EmbroideryCommand.SequinEject)
                sequins.Add((RoundInt(pattern.Stitches[idx]), -RoundInt(pattern.Stitches[idx + 1])));
        }
        return EmbroiderySvg.Write(source.Threads,
            t => t < source.Colors.Count ? source.Colors[t] : EmbroiderySvg.Fallback(t),
            format.ToUpperInvariant(), sequins, plain);
    }
}
