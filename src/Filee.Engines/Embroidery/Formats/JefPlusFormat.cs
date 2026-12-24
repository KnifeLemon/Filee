// Reads and writes Janome JEF+ designs through Filee's existing JEF codec.

using Filee.Engines.Vector;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>JEF+ shares the JEF binary layout under its own extension.</summary>
internal static class JefPlusFormat
{
    public static EmbroideryPattern Read(byte[] data)
    {
        var (threads, numbers) = JefEmbroidery.Read(data);
        var colors = Enumerable.Range(0, threads.Count)
            .Select(t => JefEmbroidery.ColorOf(t < numbers.Count ? numbers[t] : 0, t))
            .Select(c => new EmbroideryThread(c))
            .ToList();
        return EmbroideryBridge.FromSource(new EmbroiderySource(threads, colors.Select(c => c.Color).ToList(), ""));
    }

    public static byte[] Write(EmbroideryPattern pattern, string? variant = null) =>
        JefWriter.Write(EmbroideryBridge.ToSource(pattern));
}
