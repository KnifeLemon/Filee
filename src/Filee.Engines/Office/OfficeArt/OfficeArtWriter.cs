// Writing OfficeArt records ([MS-ODRAW] 2.1.1, 2.2.9): containers, atoms and property tables, for the files whose
// drawings Filee writes (XLS). Lengths are those of what is inside; the properties of a table are sorted by their
// number, as Office writes them, with the data of the complex ones after all entries in the same order.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Office.OfficeArt;

internal static class OfficeArtWriter
{
    /// <summary>A container of records.</summary>
    public static byte[] Container(int type, byte[] data, int instance = 0) => [.. Header(0x0F, instance, type, data.Length), .. data];

    public static byte[] Record(int version, int instance, int type, byte[] data) => [.. Header(version, instance, type, data.Length), .. data];

    public static byte[] Header(int version, int instance, int type, int length) => [.. U16(version | instance << 4), .. U16(type), .. U32(length)];

    public static byte[] U16(int value) => [(byte)value, (byte)(value >> 8)];

    public static byte[] U32(int value) => [(byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)];
}

/// <summary>A shape's property table (OfficeArtFOPT) being put together.</summary>
internal sealed class OfficeArtPropertyTable
{
    private const int BlipId = 0x4000, Complex = 0x8000;

    private readonly SortedDictionary<int, (int Flags, uint Value, byte[]? Data)> _properties = [];

    public void Set(int pid, uint value) => _properties[pid] = (0, value, null);

    public void Set(int pid, int value) => Set(pid, (uint)value);

    /// <summary>A fraction or an angle: 16.16 fixed point.</summary>
    public void Fixed(int pid, double value) => Set(pid, (int)Math.Clamp(Math.Round(value * 65536), int.MinValue, int.MaxValue));

    /// <summary>The number of a picture in the BLIP store, from 1.</summary>
    public void Blip(int pid, int picture) => _properties[pid] = (BlipId, (uint)picture, null);

    public void Data(int pid, byte[] data) => _properties[pid] = (Complex, (uint)data.Length, data);

    /// <summary>A text, ended by a null character.</summary>
    public void Text(int pid, string text) => Data(pid, Encoding.Unicode.GetBytes(text + '\0'));

    /// <summary>An IMsoArray ([MS-ODRAW] 2.2.51) of elements of one size.</summary>
    public void Array(int pid, IReadOnlyCollection<byte[]> elements, int size) =>
        Data(pid, [.. OfficeArtWriter.U16(elements.Count), .. OfficeArtWriter.U16(elements.Count), .. OfficeArtWriter.U16(size), .. elements.SelectMany(e => e)]);

    /// <summary>Bits of a boolean property set, each with the bit that says it is set (16 higher).</summary>
    public void Flags(int pid, params ReadOnlySpan<(int Bit, bool On)> flags)
    {
        var value = _properties.TryGetValue(pid, out var known) ? known.Value : 0;
        foreach (var (bit, on) in flags)
            value = value & ~(1u << bit) | 1u << bit + 16 | (on ? 1u << bit : 0);
        Set(pid, value);
    }

    public byte[] ToRecord()
    {
        var data = new byte[_properties.Sum(p => 6 + (p.Value.Data?.Length ?? 0))];
        var (entry, more) = (0, _properties.Count * 6);
        foreach (var (pid, (flags, value, own)) in _properties)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(entry), (ushort)(pid | flags));
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(entry + 2), value);
            entry += 6;
            own?.CopyTo(data, more);
            more += own?.Length ?? 0;
        }
        return OfficeArtWriter.Record(3, _properties.Count, OfficeArtRecords.Fopt, data);
    }
}
