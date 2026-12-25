// Detection of embroidery files under extensions shared with other formats.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;

namespace Filee.Core.Tests;

public class EmbroiderySniffTests
{
    // Minimal valid headers of the five embroidery encodings that share an extension with other formats.
    private static byte[] HeaderOf(string extension)
    {
        switch (extension)
        {
            case "dat":
                return [0xe1, 0x3e, 0x00, 0xc1, 0x3f, 0x01, 0xe1, 0x3e, 0x00, 0xc1, 0x3e, 0x01, 0xe1, 0x3e, 0x00];
            case "jpx":
                var jpx = new byte[0x48];
                jpx[0] = 0x48;
                jpx[0x20] = 0x03;
                return jpx;
            case "pcd":
                var pcd = new byte[0x100];
                pcd[0] = 0x32;
                pcd[2] = 0x10;
                return pcd;
            case "spx":
                return new byte[0x11e + 18];
            default:
                return [0x90, 0x20, 0x93, 0x90, 0x20, 0x93, 0x90, 0x20, 0x93, 0x90, 0x20, 0x93, 0x90, 0x20, 0x93];
        }
    }

    [Theory]
    [InlineData("dat", "emb-dat")]
    [InlineData("jpx", "emb-jpx")]
    [InlineData("pcd", "emb-pcd")]
    [InlineData("spx", "emb-spx")]
    [InlineData("tap", "emb-tap")]
    public void Embroidered_Files_Are_Detected_Under_Shared_Extensions(string extension, string id)
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, $"design.{extension}");
        File.WriteAllBytes(path, HeaderOf(extension));
        Assert.Equal(id, FormatRegistry.Detect(path)?.Id);
    }

    [Fact]
    public void Other_Files_With_Shared_Extensions_Keep_Their_Ordinary_Format()
    {
        using var dir = new TempDir();
        var jpx = Path.Combine(dir.Path, "photo.jpx");
        File.WriteAllBytes(jpx, [0x00, 0x00, 0x00, 0x0c, 0x6a, 0x50, 0x20, 0x20, 0x0d, 0x0a, 0x87, 0x0a]);
        Assert.Equal("jp2", FormatRegistry.Detect(jpx)?.Id);

        var pcd = Path.Combine(dir.Path, "photo.pcd");
        File.WriteAllBytes(pcd, [0x00, 0x00, 0x02, 0x00, 0x30, 0x30, 0x30, 0x30]);
        Assert.Equal("pcd", FormatRegistry.Detect(pcd)?.Id);

        var spx = Path.Combine(dir.Path, "voice.spx");
        File.WriteAllBytes(spx, [0x4f, 0x67, 0x67, 0x53, 0x00, 0x02, 0x00, 0x00, 0x00]);
        Assert.Equal("spx", FormatRegistry.Detect(spx)?.Id);

        var tap = Path.Combine(dir.Path, "cassette.tap");
        File.WriteAllBytes(tap, [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0a, 0x0b, 0x0c]);
        Assert.Null(FormatRegistry.Detect(tap));
    }

    [Fact]
    public void Selecting_One_File_Of_Every_Embroidery_Format_Picks_The_Embroidery_Donut()
    {
        using var dir = new TempDir();
        var files = new List<string>();
        string[] extensions =
        [
            "101", "10o", "a100", "bro", "csd", "dat", "dsb", "dst", "dsz", "emd", "exp", "exy", "fxy", "gt",
            "hus", "inb", "iqp", "jef", "jef+", "jpx", "ksm", "m3", "max", "mit", "new", "pcd", "pcm", "pcq",
            "pcs", "pec", "pes", "phb", "phc", "pmu", "pum", "sef", "sew", "shv", "spx", "sst", "stc", "stx",
            "tap", "tbf", "u01", "vip", "vp3", "vp4", "xxx", "z01", "zhs", "zxy",
        ];
        foreach (var ext in extensions)
        {
            var path = Path.Combine(dir.Path, $"design.{ext}");
            File.WriteAllBytes(path, ext is "dat" or "jpx" or "pcd" or "spx" or "tap"
                ? HeaderOf(ext) : [0x20, 0x20, 0x20]);
            files.Add(path);
        }
        var formats = ProfileSelector.DetectFormats(files);
        Assert.Equal(52, formats.Count);
        Assert.All(formats, f => Assert.True(FormatRegistry.IsEmbroidery(f.Id), f.Id));
        Assert.Equal("embroidery", ProfileSelector.Select(BuiltInData.CreateProfiles(), files)?.Id);
    }
}
