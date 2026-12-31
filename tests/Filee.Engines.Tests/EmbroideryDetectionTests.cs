// Detection of real embroidery designs under extensions shared with other programs.

using Filee.Core.Formats;
using Filee.Engines.Embroidery;

namespace Filee.Engines.Tests;

public class EmbroideryDetectionTests
{
    public static IEnumerable<object[]> SharedExtensions()
    {
        string[] rows =
        [
            "100|a100|a100",
            "101|101|101",
            "csd|csd|csd",
            "dat|emb-dat|emb-dat",
            "e00|exy|exy",
            "e01|exy|exy",
            "e02|exy|exy",
            "exp|exp|exp",
            "f00|fxy|fxy",
            "f01|fxy|fxy",
            "f02|fxy|fxy",
            "gt|gt|gt",
            "jpx|emb-jpx|emb-jpx",
            "max|max|max",
            "mit|mit|mit",
            "new|new|new",
            "pcd|emb-pcd|emb-pcd",
            "spx|emb-spx|emb-spx",
            "tap|emb-tap|emb-tap",
            "u00|u01|u01",
            "u01|u01|u01",
            "u02|u01|u01",
            "z00|zxy|zxy",
            "z01|z01|z01",
            "z02|zxy|zxy",
        ];
        foreach (var row in rows)
            yield return row.Split('|');
    }

    [Theory]
    [MemberData(nameof(SharedExtensions))]
    public void Written_Designs_Are_Detected_Under_Shared_Extensions(string extension, string codecId, string expectedId)
    {
        var dir = Path.Combine(Path.GetTempPath(), "filee-emb-detect-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, $"design.{extension}");
            File.WriteAllBytes(path, EmbroideryCatalog.Write(codecId, EmbroideryTestDesigns.Motif()));
            Assert.Equal(expectedId, FormatRegistry.Detect(path)?.Id);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    public static IEnumerable<object[]> NoiseExtensions() =>
        SharedExtensions().Select(row => new object[] { row[0] });

    [Theory]
    [MemberData(nameof(NoiseExtensions))]
    public void Non_Embroidery_Files_Keep_Their_Ordinary_Detection(string extension)
    {
        var dir = Path.Combine(Path.GetTempPath(), "filee-emb-detect-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var office = new byte[4096];
            new byte[] { 0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1 }.CopyTo(office, 0);
            new Random(11).NextBytes(office.AsSpan(8));

            var zip = new byte[4096];
            new byte[] { 0x50, 0x4b, 0x03, 0x04 }.CopyTo(zip, 0);
            new Random(22).NextBytes(zip.AsSpan(4));

            var headerless = new byte[4096];
            new Random(33).NextBytes(headerless);

            var text = System.Text.Encoding.ASCII.GetBytes(
                string.Concat(Enumerable.Repeat("Plain text, not an embroidery design.\r\n", 100)));

            foreach (var (label, data) in new[] { ("office", office), ("zip", zip), ("headerless", headerless), ("text", text) })
            {
                var path = Path.Combine(dir, $"noise-{label}.{extension}");
                File.WriteAllBytes(path, data);
                var detected = FormatRegistry.Detect(path);
                Assert.False(FormatRegistry.IsEmbroidery(detected?.Id ?? ""), $"{extension}: {label} detected as {detected?.Id}");
            }

            // Ordinary non-embroidery content of shared formats stays recognised where the registry knows it.
            var jpx = Path.Combine(dir, "photo.jpx");
            File.WriteAllBytes(jpx, [0x00, 0x00, 0x00, 0x0c, 0x6a, 0x50, 0x20, 0x20, 0x0d, 0x0a, 0x87, 0x0a]);
            Assert.Equal("jp2", FormatRegistry.Detect(jpx)?.Id);
            var pcd = Path.Combine(dir, "photo.pcd");
            File.WriteAllBytes(pcd, [0x00, 0x00, 0x02, 0x00, 0x30, 0x30, 0x30, 0x30]);
            Assert.Equal("pcd", FormatRegistry.Detect(pcd)?.Id);
            var spx = Path.Combine(dir, "voice.spx");
            File.WriteAllBytes(spx, [0x4f, 0x67, 0x67, 0x53, 0x00, 0x02, 0x00, 0x00, 0x00]);
            Assert.Equal("spx", FormatRegistry.Detect(spx)?.Id);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [MemberData(nameof(SharedExtensions))]
    public void Small_Designs_With_Early_Color_Changes_And_Ends_Are_Detected(string extension, string codecId, string expectedId)
    {
        var dir = Path.Combine(Path.GetTempPath(), "filee-emb-small-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var rng = new Random(42);
            for (var sample = 0; sample < 40; sample++)
            {
                var stitchCount = 4 + sample % 24;
                var data = new float[(stitchCount + 2) * EmbroideryHelpers.StitchStride];
                int x = 0, y = 0, pos = 0;
                var colorAt = Math.Max(1, stitchCount / 2);
                for (var i = 0; i < stitchCount; i++)
                {
                    x += rng.Next(-40, 41);
                    y += rng.Next(-40, 41);
                    data[pos++] = x;
                    data[pos++] = y;
                    data[pos++] = (int)EmbroideryCommand.Stitch;
                    if (i == colorAt)
                    {
                        data[pos++] = x;
                        data[pos++] = y;
                        data[pos++] = (int)EmbroideryCommand.ColorChange;
                    }
                }
                data[pos++] = x;
                data[pos++] = y;
                data[pos++] = (int)EmbroideryCommand.End;
                var pattern = new EmbroideryPattern(data, pos / EmbroideryHelpers.StitchStride,
                    [new EmbroideryThread("#FF0000"), new EmbroideryThread("#0000FF")]);

                var path = Path.Combine(dir, $"small-{sample}.{extension}");
                File.WriteAllBytes(path, EmbroideryCatalog.Write(codecId, pattern));
                Assert.Equal(expectedId, FormatRegistry.Detect(path)?.Id);
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
