// Reads and writes Janome JEF+ designs through the shared JEF codec.

namespace Filee.Engines.Embroidery.Formats;

/// <summary>JEF+ shares the JEF binary layout under its own extension.</summary>
internal static class JefPlusFormat
{
    public static EmbroideryPattern Read(byte[] data) => JefFormat.Read(data);

    public static byte[] Write(EmbroideryPattern pattern, string? variant = null) => JefFormat.Write(pattern, variant);
}
