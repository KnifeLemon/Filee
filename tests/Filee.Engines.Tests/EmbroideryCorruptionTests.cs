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
}
