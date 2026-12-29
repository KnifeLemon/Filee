// Damaged embroidery files must be refused cleanly, never crash or allocate huge buffers.

using Filee.Engines.Embroidery;
using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Tests;

public class EmbroideryCorruptionTests
{
    private static EmbroideryPattern Sample()
    {
        var stitches = new float[40 * StitchStride];
        var x = 0;
        var y = 0;
        for (var i = 0; i < 40; i++)
        {
            x += i % 5 == 0 ? 30 : 4;
            y += (i % 3 == 0 ? 1 : -1) * 6;
            stitches[i * StitchStride] = x;
            stitches[i * StitchStride + 1] = y;
            stitches[i * StitchStride + 2] = (int)(i == 20 ? EmbroideryCommand.ColorChange : EmbroideryCommand.Stitch);
        }
        return new EmbroideryPattern(stitches, 40,
            [new EmbroideryThread("#FF0000"), new EmbroideryThread("#00FF00")],
            new Dictionary<string, string?> { ["name"] = "CORRUPTTEST" });
    }

    public static IEnumerable<object[]> AllIds() => EmbroideryCatalog.AllIds.Select(id => new object[] { id });

    [Theory]
    [MemberData(nameof(AllIds))]
    public void Damaged_Header_And_Truncated_Streams_Are_Refused_Without_Crashing(string id)
    {
        var bytes = EmbroideryCatalog.Write(id, Sample());
        Assert.True(bytes.Length > 20, id);
        var mutations = new List<byte[]>
        {
            (byte[])bytes.Clone(),
            (byte[])bytes.Clone(),
            (byte[])bytes.Clone(),
        };
        for (var i = 0; i < Math.Min(64, mutations[0].Length); i += 3)
            mutations[0][i] = 0xff;
        for (var i = 1; i < Math.Min(64, mutations[1].Length); i += 4)
            mutations[1][i] = 0xff;
        mutations[2] = bytes[..Math.Max(1, bytes.Length / 2)];

        // Random data with a ZIP-like prefix must also be refused.
        var zipLike = new byte[Math.Max(256, bytes.Length)];
        new byte[] { 0x50, 0x4b, 0x03, 0x04 }.CopyTo(zipLike, 0);
        new Random(17).NextBytes(zipLike.AsSpan(4));
        mutations.Add(zipLike);

        foreach (var data in mutations)
        {
            var zipLikeCheck = ReferenceEquals(data, mutations[^1]);
            try
            {
                var parsed = EmbroideryCatalog.Read(id, data);
                if (zipLikeCheck)
                    Assert.True(parsed.StitchCount < 50, $"{id}: random data rendered as {parsed.StitchCount} stitches");
            }
            catch (InvalidDataException) { }
            catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException or OverflowException)
            {
                Assert.Fail($"{id}: unexpected crash {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    [Theory]
    [MemberData(nameof(AllIds))]
    public void Random_Office_Zip_Headerless_And_Text_Data_Are_Refused(string id)
    {
        const int size = 4096;
        var office = new byte[size];
        new byte[] { 0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1 }.CopyTo(office, 0);
        new Random(11).NextBytes(office.AsSpan(8));

        var zip = new byte[size];
        new byte[] { 0x50, 0x4b, 0x03, 0x04 }.CopyTo(zip, 0);
        new Random(22).NextBytes(zip.AsSpan(4));

        var headerless = new byte[size];
        new Random(33).NextBytes(headerless);

        var text = System.Text.Encoding.ASCII.GetBytes(
            string.Concat(Enumerable.Repeat("This is a plain text document, not an embroidery design.\r\n", 80)));

        foreach (var (label, data) in new[] { ("office", office), ("zip", zip), ("headerless", headerless), ("text", text) })
        {
            try
            {
                EmbroideryCatalog.Read(id, data);
                Assert.Fail($"{id}: {label} data was accepted as an embroidery design.");
            }
            catch (InvalidDataException) { }
        }
    }

    [Fact]
    public void Specific_Damaged_Headers_Throw_InvalidDataException_Not_Runtime_Exceptions()
    {
        // JEF: int.MinValue in thread table previously threw OverflowException in Math.Abs.
        var jef = new byte[200];
        BitConverter.TryWriteBytes(jef.AsSpan(0, 4), 124);
        BitConverter.TryWriteBytes(jef.AsSpan(24, 4), 1);
        BitConverter.TryWriteBytes(jef.AsSpan(116, 4), int.MinValue);
        Assert.Throws<InvalidDataException>(() => EmbroideryCatalog.Read("jef", jef));
        Assert.Throws<InvalidDataException>(() => EmbroideryCatalog.Read("emb-jefplus", jef));

        // SHV: short/truncated header after name previously threw IndexOutOfRangeException.
        var shv = new byte[0x60];
        shv[0x56] = 9;
        Assert.Throws<InvalidDataException>(() => EmbroideryCatalog.Read("shv", shv));
        var shvExact = new byte[0x60];
        shvExact[0x56] = 8;
        Assert.Throws<InvalidDataException>(() => EmbroideryCatalog.Read("shv", shvExact));

        // IQP: typeId 7 block length 0x40000000 previously overflowed length * 2 and threw ArgumentOutOfRangeException.
        var iqp = new byte[36];
        System.Text.Encoding.ASCII.GetBytes("StitchV2").CopyTo(iqp, 0);
        BitConverter.TryWriteBytes(iqp.AsSpan(24, 4), 7);
        BitConverter.TryWriteBytes(iqp.AsSpan(28, 4), 0x40000000);
        Assert.Throws<InvalidDataException>(() => EmbroideryCatalog.Read("iqp", iqp));
        BitConverter.TryWriteBytes(iqp.AsSpan(28, 4), 0x40000001);
        Assert.Throws<InvalidDataException>(() => EmbroideryCatalog.Read("iqp", iqp));
    }

    [Theory]
    [MemberData(nameof(AllIds))]
    public void Extensive_Non_Embroidery_Corpus_Is_Refused(string id)
    {
        var rng = new Random(12345);
        byte[][] headers =
        [
            [],
            [0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1], // Office OLE
            [0x50, 0x4b, 0x03, 0x04], // ZIP
            [0x25, 0x50, 0x44, 0x46, 0x2d], // PDF
            [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a], // PNG
            [0xff, 0xd8, 0xff, 0xe0], // JPEG
            [0x47, 0x49, 0x46, 0x38, 0x39, 0x61], // GIF
            [0x52, 0x49, 0x46, 0x46], // RIFF/WAV
            [0x00, 0x00, 0x00, 0x00], // Zeros prefix
            [0x80, 0x01, 0x00, 0x00], // Escape-like prefix
            [0x7f, 0x7f, 0x02, 0x14], // XXX-like prefix
            [0x49, 0x44, 0x33], // MP3
        ];

        var accepted = 0;
        var cases = 0;
        foreach (var size in new[] { 0, 1, 8, 32, 64, 128, 256, 512, 1024, 4096 })
        {
            foreach (var header in headers)
            {
                var buf = new byte[size];
                rng.NextBytes(buf);
                if (header.Length > 0 && header.Length <= buf.Length)
                    header.CopyTo(buf, 0);
                cases++;
                try
                {
                    EmbroideryCatalog.Read(id, buf);
                    accepted++;
                }
                catch (InvalidDataException) { }
                catch (Exception ex)
                {
                    Assert.Fail($"{id}: unexpected {ex.GetType().Name} on non-embroidery input #{cases}: {ex.Message}");
                }
            }
        }
        // Also test plain text, JSON, XML, zero-filled, 0xFF-filled, and repeating byte buffers.
        for (var repeat = 0; repeat < 300; repeat++)
        {
            var size = 16 + rng.Next(4096);
            var buf = new byte[size];
            if (repeat < 100)
                rng.NextBytes(buf);
            else if (repeat < 150)
                Array.Fill(buf, (byte)(repeat - 100));
            else if (repeat < 200)
            {
                var len = 24 + rng.Next(256);
                Array.Clear(buf, 0, Math.Min(len, buf.Length));
                rng.NextBytes(buf.AsSpan(Math.Min(len, buf.Length)));
            }
            else if (repeat < 250)
            {
                var text = System.Text.Encoding.ASCII.GetBytes("{\"name\":\"doc\",\"value\":123,\"items\":[1,2,3]}\n");
                for (var p = 0; p < buf.Length; p += text.Length)
                    text.AsSpan(0, Math.Min(text.Length, buf.Length - p)).CopyTo(buf.AsSpan(p));
            }
            else
            {
                var xml = System.Text.Encoding.ASCII.GetBytes("<?xml version=\"1.0\"?><root><item id=\"1\">text</item></root>");
                for (var p = 0; p < buf.Length; p += xml.Length)
                    xml.AsSpan(0, Math.Min(xml.Length, buf.Length - p)).CopyTo(buf.AsSpan(p));
            }
            cases++;
            try
            {
                EmbroideryCatalog.Read(id, buf);
                accepted++;
            }
            catch (InvalidDataException) { }
            catch (Exception ex)
            {
                Assert.Fail($"{id}: unexpected {ex.GetType().Name} on non-embroidery input #{cases}: {ex.Message}");
            }
        }

        Assert.True(accepted == 0, $"{id}: accepted {accepted} of {cases} non-embroidery files.");
    }

    [Theory]
    [MemberData(nameof(AllIds))]
    public void Mutated_Valid_Files_Only_Throw_InvalidDataException(string id)
    {
        var valid = EmbroideryCatalog.Write(id, Sample());
        var rng = new Random(999);
        int[] nasty = [int.MinValue, int.MaxValue, -1, 0x40000000, 0x40000001, 0x7fffffff];
        for (var i = 0; i < 200; i++)
        {
            byte[] copy;
            if (i < 40)
            {
                var len = Math.Min(valid.Length, Math.Max(0, i * valid.Length / 40));
                copy = valid[..len];
            }
            else if (i < 100)
            {
                copy = (byte[])valid.Clone();
                var edits = 1 + rng.Next(6);
                for (var e = 0; e < edits; e++)
                    copy[rng.Next(copy.Length)] = (byte)rng.Next(256);
            }
            else if (i < 160)
            {
                copy = (byte[])valid.Clone();
                if (copy.Length >= 4)
                {
                    var at = rng.Next(copy.Length - 3);
                    BitConverter.TryWriteBytes(copy.AsSpan(at, 4), nasty[rng.Next(nasty.Length)]);
                }
            }
            else
            {
                copy = (byte[])valid.Clone();
                var at = rng.Next(Math.Min(128, copy.Length));
                copy[at] = i % 2 == 0 ? (byte)0xff : (byte)0x80;
            }

            try
            {
                EmbroideryCatalog.Read(id, copy);
            }
            catch (InvalidDataException) { }
            catch (Exception ex)
            {
                Assert.Fail($"{id}: mutation #{i} threw {ex.GetType().Name}: {ex.Message}");
            }
        }
    }
}
