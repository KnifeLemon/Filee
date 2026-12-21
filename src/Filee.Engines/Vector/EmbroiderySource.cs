// The stitch path the embroidery writers share, read from DST, JEF or PES.

namespace Filee.Engines.Vector;

/// <summary>What one record of a design does.</summary>
internal enum EmbroideryMove
{
    Stitch,
    Jump,
    ColorChange,
    End,
}

/// <summary>A design read from an embroidery file: stitched runs per thread, thread colours and its name.</summary>
/// <param name="Threads">Runs of (x, y) points in 0.1 mm with Y up, one list of runs per thread.</param>
/// <param name="Colors">Thread colours as #RRGGBB, one per entry of <paramref name="Threads"/>.</param>
/// <param name="Name">The file's name, written into headers that hold one.</param>
internal sealed record EmbroiderySource(
    List<List<List<(int X, int Y)>>> Threads,
    List<string> Colors,
    string Name);

/// <summary>Turns stitched runs into the flat record sequence the writers encode.</summary>
internal static class EmbroideryPath
{
    /// <summary>
    /// The runs as stitches, with a jump to each run that starts elsewhere and a colour change before each later
    /// thread, ending with one end record.
    /// </summary>
    public static List<(int X, int Y, EmbroideryMove Move)> Build(EmbroiderySource source)
    {
        var path = new List<(int X, int Y, EmbroideryMove Move)>();
        int x = 0, y = 0;
        for (var t = 0; t < source.Threads.Count; t++)
        {
            if (source.Threads[t].Count == 0)
                continue;
            if (t > 0)
                path.Add((x, y, EmbroideryMove.ColorChange));
            foreach (var run in source.Threads[t])
            {
                if (run.Count == 0)
                    continue;
                if (run[0] != (x, y))
                {
                    (x, y) = run[0];
                    path.Add((x, y, EmbroideryMove.Jump));
                }
                for (var i = 1; i < run.Count; i++)
                {
                    (x, y) = run[i];
                    path.Add((x, y, EmbroideryMove.Stitch));
                }
            }
        }
        path.Add((x, y, EmbroideryMove.End));
        return path;
    }

    /// <summary>The box the design covers, in 0.1 mm with Y up: every point of its runs, where they start too.</summary>
    public static (int MinX, int MinY, int MaxX, int MaxY) Bounds(EmbroiderySource source)
    {
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        foreach (var (x, y) in source.Threads.SelectMany(t => t).SelectMany(r => r))
        {
            minX = Math.Min(minX, x);
            minY = Math.Min(minY, y);
            maxX = Math.Max(maxX, x);
            maxY = Math.Max(maxY, y);
        }
        return minX == int.MaxValue ? (0, 0, 0, 0) : (minX, minY, maxX, maxY);
    }

    /// <summary>The design moved by (<paramref name="dx"/>, <paramref name="dy"/>), in 0.1 mm.</summary>
    public static EmbroiderySource Moved(EmbroiderySource source, int dx, int dy) => source with
    {
        Threads = [.. source.Threads.Select(t => t.Select(r => r.Select(p => (p.X + dx, p.Y + dy)).ToList()).ToList())],
    };

    /// <summary>The colours of the threads the path uses, in the order of its colour changes.</summary>
    public static List<string> UsedColors(EmbroiderySource source, List<(int X, int Y, EmbroideryMove Move)> path)
    {
        var colors = new List<string>();
        var thread = 0;
        foreach (var (_, _, move) in path)
        {
            if (move == EmbroideryMove.ColorChange)
                thread++;
            if (colors.Count <= thread)
                colors.Add(thread < source.Colors.Count ? source.Colors[thread] : EmbroiderySvg.Fallback(thread));
        }
        return colors;
    }
}
