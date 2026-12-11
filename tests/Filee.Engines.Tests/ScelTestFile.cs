// Minimal test-only writer of Sogou cell dictionaries (.scel) used by SogouScelTests: the header with its fixed text
// fields, the pinyin table, and the groups of words; every length is written by this class, and the pieces that tests
// damage on purpose can be given as they are.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Tests;

internal static class ScelTestFile
{
    public const int PinyinTable = 0x1540;
    public const int WordTable = 0x2628;
    public const int WordTableNewer = 0x26C4;

    /// <summary>A word with its weight, or with an extra block of its own (null: the usual 10 bytes holding the weight).</summary>
    public sealed record Word(string Text, int Weight = 0, byte[]? Extra = null);

    /// <summary>Words that share one reading, given as indices into the pinyin table.</summary>
    public sealed record Group(int[] Reading, params Word[] Words);

    public static byte[] Build(IReadOnlyList<string> pinyin, IReadOnlyList<Group> groups, byte variant = 0x44,
        string name = "", string description = "", byte[]? tail = null) =>
        Build(pinyin.Select((syllable, index) => (index, syllable)).ToList(), groups, variant, name, description, tail);

    /// <summary>Builds a file whose pinyin table names each syllable by an index of its own.</summary>
    public static byte[] Build(IReadOnlyList<(int Index, string Syllable)> pinyin, IReadOnlyList<Group> groups, byte variant = 0x44,
        string name = "", string description = "", byte[]? tail = null)
    {
        var start = variant == 0x45 ? WordTableNewer : WordTable;
        var data = new byte[start];
        byte[] magic = [0x40, 0x15, 0, 0, variant, 0x43, 0x53, 0x01, 0x01, 0, 0, 0];
        magic.CopyTo(data, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x124), (uint)groups.Sum(g => g.Words.Length));
        Text(data, 0x130, 0x338, name);
        Text(data, 0x338, 0x540, "Test");
        Text(data, 0x540, 0xD40, description);
        Text(data, 0xD40, 0x1540, "你好");

        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(PinyinTable), (ushort)pinyin.Count);
        var position = PinyinTable + 4;
        foreach (var (index, syllable) in pinyin)
        {
            var bytes = Encoding.Unicode.GetBytes(syllable);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(position), (ushort)index);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(position + 2), (ushort)bytes.Length);
            bytes.CopyTo(data, position + 4);
            position += 4 + bytes.Length;
        }

        using var file = new MemoryStream();
        file.Write(data);
        foreach (var group in groups)
            file.Write(GroupBytes(group));
        if (tail is not null)
            file.Write(tail);
        return file.ToArray();
    }

    public static byte[] GroupBytes(Group group)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)group.Words.Length);
        writer.Write((ushort)(group.Reading.Length * 2));
        foreach (var index in group.Reading)
            writer.Write((ushort)index);
        foreach (var word in group.Words)
        {
            var text = Encoding.Unicode.GetBytes(word.Text);
            writer.Write((ushort)text.Length);
            writer.Write(text);
            var extra = word.Extra ?? [(byte)word.Weight, (byte)(word.Weight >> 8), 0, 0, 0, 0, 0, 0, 0, 0];
            writer.Write((ushort)extra.Length);
            writer.Write(extra);
        }
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>The section some files end with, listing the words to hide.</summary>
    public static byte[] Blacklist(bool ascii) =>
        [.. ascii ? "DELTBL"u8.ToArray() : Encoding.Unicode.GetBytes("DELTBL"), .. new byte[] { 3, 0, 0, 0, 0xAA, 0xBB, 0xCC, 0xDD }];

    private static void Text(byte[] data, int start, int end, string text)
    {
        var bytes = Encoding.Unicode.GetBytes(text);
        Assert.True(bytes.Length < end - start);
        bytes.CopyTo(data, start);
    }
}
