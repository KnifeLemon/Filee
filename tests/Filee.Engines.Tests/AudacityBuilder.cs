// Test-only writer of Audacity projects (.aup4, .aup3, #1767): an SQLite database (GeoPackageTests' minimal writer)
// with the project's layout in Audacity's binary XML and its samples in blocks, so no sample project is committed.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Tests;

/// <summary>One element of the project's document; an attribute's token type follows its value's type.</summary>
internal sealed class AupElement(string name, params (string Name, object Value)[] attributes)
{
    public string Name { get; } = name;
    public List<(string Name, object Value)> Attributes { get; } = [.. attributes];
    public List<AupElement> Children { get; } = [];

    public AupElement Add(params AupElement[] children)
    {
        Children.AddRange(children);
        return this;
    }

    public AupElement Set(string attribute, object value)
    {
        Attributes.RemoveAll(a => a.Name == attribute);
        Attributes.Add((attribute, value));
        return this;
    }
}

/// <summary>Builds a project: tracks and clips into the document, samples into <c>sampleblocks</c>.</summary>
internal sealed class AudacityBuilder
{
    public const int Int16 = 0x00020001;
    public const int Int24 = 0x00040001;
    public const int Float = 0x0004000F;

    private readonly List<(long Id, int Format, byte[] Samples)> _blocks = [];

    public AudacityBuilder(int rate = 8000)
    {
        Rate = rate;
        Root = new AupElement("project", ("version", "1.3.0"), ("audacityversion", "3.7.0"), ("rate", (double)rate));
    }

    public int Rate { get; }
    public AupElement Root { get; }
    public int PageSize { get; set; } = 4096;

    public AupElement Track(params (string Name, object Value)[] attributes)
    {
        var track = new AupElement("wavetrack", ("channel", 2), ("linked", 0), ("mute", false), ("solo", false), ("rate", Rate), ("gain", 1.0), ("pan", 0.0));
        foreach (var (name, value) in attributes)
            track.Set(name, value);
        Root.Add(track);
        return track;
    }

    /// <summary>A clip of the given blocks, each a <c>short[]</c>, <c>int[]</c> (24-bit), <c>float[]</c> or a silence length.</summary>
    public AupElement Clip(AupElement track, double offset, params object[] blocks)
    {
        var clip = new AupElement("waveclip", ("offset", offset), ("trimLeft", 0.0), ("trimRight", 0.0));
        track.Add(clip.Add(Sequence(blocks)));
        return clip;
    }

    public AupElement Sequence(params object[] blocks)
    {
        var sequence = new AupElement("sequence", ("maxsamples", 262144L), ("sampleformat", Float));
        var start = 0L;
        foreach (var data in blocks)
        {
            var (id, length) = data switch
            {
                int silence => (-(long)silence, (long)silence),
                short[] s => (Block(Int16, s.SelectMany(BitConverter.GetBytes).ToArray()), s.LongLength),
                int[] s => (Block(Int24, s.SelectMany(BitConverter.GetBytes).ToArray()), s.LongLength),
                float[] s => (Block(Float, s.SelectMany(BitConverter.GetBytes).ToArray()), s.LongLength),
                _ => throw new NotSupportedException(),
            };
            sequence.Add(new AupElement("waveblock", ("start", start), ("blockid", id)));
            start += length;
        }
        return sequence.Set("numsamples", start);
    }

    public long Block(int format, byte[] samples)
    {
        _blocks.Add((_blocks.Count + 1, format, samples));
        return _blocks.Count;
    }

    public static float[] Constant(float value, int count) => [.. Enumerable.Repeat(value, count)];

    /// <summary>The database. Without <paramref name="project"/> the document is this builder's own.</summary>
    public byte[] Build((byte[] Dict, byte[] Doc)? project = null, (byte[] Dict, byte[] Doc)? autosave = null)
    {
        var (dict, doc) = project ?? Encode(Root);
        var db = new GeoPackageTests.TestSqliteBuilder(PageSize);
        db.AddTable("project", "CREATE TABLE project (id INTEGER PRIMARY KEY, dict BLOB, doc BLOB)", [(1, [null, dict, doc])]);
        db.AddTable("autosave", "CREATE TABLE autosave (id INTEGER PRIMARY KEY, dict BLOB, doc BLOB)",
            autosave is { } saved ? [(1, [null, saved.Dict, saved.Doc])] : []);
        db.AddTable("sampleblocks",
            "CREATE TABLE sampleblocks (blockid INTEGER PRIMARY KEY AUTOINCREMENT, sampleformat INTEGER, summin REAL, summax REAL, sumrms REAL, summary256 BLOB, summary64k BLOB, samples BLOB)",
            [.. _blocks.Select(b => (b.Id, new object?[] { null, (long)b.Format, 0.0, 0.0, 0.0, new byte[12], new byte[12], b.Samples }))]);
        return db.Build();
    }

    // ---- Binary XML ----

    public static (byte[] Dict, byte[] Doc) Encode(AupElement root, int charSize = 4)
    {
        var encoding = charSize switch { 1 => Encoding.UTF8, 2 => Encoding.Unicode, _ => Encoding.UTF32 };
        var dict = new MemoryStream();
        var doc = new MemoryStream();
        var d = new BinaryWriter(dict);
        var w = new BinaryWriter(doc);
        var names = new Dictionary<string, ushort>();
        d.Write((byte)0);
        d.Write((byte)charSize);

        ushort Id(string name)
        {
            if (names.TryGetValue(name, out var id))
                return id;
            id = (ushort)names.Count;
            names[name] = id;
            var bytes = encoding.GetBytes(name);
            d.Write((byte)15);
            d.Write(id);
            d.Write((ushort)bytes.Length);
            d.Write(bytes);
            return id;
        }

        void Text(byte token, string text)
        {
            var bytes = encoding.GetBytes(text);
            w.Write(token);
            w.Write(bytes.Length);
            w.Write(bytes);
        }

        void Head(byte token, string name)
        {
            w.Write(token);
            w.Write(Id(name));
        }

        void Element(AupElement element)
        {
            Head(1, element.Name);
            foreach (var (name, value) in element.Attributes)
            {
                switch (value)
                {
                    case string s:
                        var bytes = encoding.GetBytes(s);
                        Head(3, name);
                        w.Write(bytes.Length);
                        w.Write(bytes);
                        break;
                    case int i: Head(4, name); w.Write(i); break;
                    case bool b: Head(5, name); w.Write(b); break;
                    case uint u: Head(8, name); w.Write(u); break;
                    case long l: Head(7, name); w.Write(l); break;
                    case float f: Head(9, name); w.Write(f); w.Write(7); break;
                    case double x: Head(10, name); w.Write(x); w.Write(19); break;
                    default: throw new NotSupportedException();
                }
            }
            foreach (var child in element.Children)
                Element(child);
            Head(2, element.Name);
        }

        Text(12, "<?xml version=\"1.0\" standalone=\"no\" ?>\n");
        Element(root);
        return (dict.ToArray(), doc.ToArray());
    }

    // ---- Write-ahead log ----

    /// <summary>
    /// A <c>-wal</c> file that turns <paramref name="from"/> into <paramref name="to"/>: the pages that differ, the last
    /// one committing (unless <paramref name="commit"/> is false).
    /// </summary>
    public static byte[] Wal(byte[] from, byte[] to, int pageSize, bool commit = true, bool bigEndian = false, bool badChecksum = false)
    {
        var pages = Enumerable.Range(0, to.Length / pageSize)
            .Where(i => (i + 1) * pageSize > from.Length || !from.AsSpan(i * pageSize, pageSize).SequenceEqual(to.AsSpan(i * pageSize, pageSize)))
            .ToList();
        var wal = new byte[32 + pages.Count * (24 + pageSize)];
        var header = wal.AsSpan(0, 32);
        BinaryPrimitives.WriteUInt32BigEndian(header, bigEndian ? 0x377f0683u : 0x377f0682u);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], 3007000);
        BinaryPrimitives.WriteUInt32BigEndian(header[8..], (uint)pageSize);
        BinaryPrimitives.WriteUInt32BigEndian(header[16..], 0x01020304);
        BinaryPrimitives.WriteUInt32BigEndian(header[20..], 0x05060708);
        uint s0 = 0, s1 = 0;
        void Sum(ReadOnlySpan<byte> data)
        {
            for (var i = 0; i < data.Length; i += 8)
            {
                s0 += Word(data[i..]) + s1;
                s1 += Word(data[(i + 4)..]) + s0;
            }
        }
        uint Word(ReadOnlySpan<byte> data) => bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(data) : BinaryPrimitives.ReadUInt32LittleEndian(data);
        Sum(header[..24]);
        BinaryPrimitives.WriteUInt32BigEndian(header[24..], s0);
        BinaryPrimitives.WriteUInt32BigEndian(header[28..], s1);
        for (var n = 0; n < pages.Count; n++)
        {
            var frame = wal.AsSpan(32 + n * (24 + pageSize), 24 + pageSize);
            BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)pages[n] + 1);
            BinaryPrimitives.WriteUInt32BigEndian(frame[4..], commit && n == pages.Count - 1 ? (uint)(to.Length / pageSize) : 0);
            header.Slice(16, 8).CopyTo(frame[8..]);
            to.AsSpan(pages[n] * pageSize, pageSize).CopyTo(frame[24..]);
            Sum(frame[..8]);
            Sum(frame[24..]);
            BinaryPrimitives.WriteUInt32BigEndian(frame[16..], badChecksum ? ~s0 : s0);
            BinaryPrimitives.WriteUInt32BigEndian(frame[20..], s1);
        }
        return wal;
    }
}
