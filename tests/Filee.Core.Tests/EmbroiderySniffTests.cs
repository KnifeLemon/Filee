// Detection of embroidery files under extensions shared with other formats.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;

namespace Filee.Core.Tests;

public class EmbroiderySniffTests
{
    // Minimal valid headers of the embroidery encodings that share an extension with other formats.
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
            case "csd":
                return [0x7c, 0x4b, 0xc3, 0x74, 0xe1, 0xc8, 0x53, 0xa4];
            case "101":
                return [0x83, 0x00, 0x00, 0x00, 0x81, 0x00, 0x00, 0x00, 0x81, 0x00, 0x00, 0x00,
                    0x81, 0x00, 0x00, 0x00, 0x1f, 0x00, 0x00, 0x00, 0x00, 0x00];
            case "exp":
                return [0x80, 0x04, 0x0a, 0x0a, 0x80, 0x01, 0x00, 0x00, 0x0a, 0x0a, 0x80, 0x80, 0x00, 0x00];
            case "gt":
                return new byte[0x200 + 12];
            case "max":
                var max = new byte[0xd5 + 36];
                max[0xd5] = 0x01;
                return max;
            case "mit":
                return [0x07, 0x00, 0x07, 0x00, 0x07, 0x00, 0x07, 0x00];
            case "new":
                return new byte[2 + 12];
            case "u01":
                var u01 = new byte[0x100 + 12];
                u01[0] = 0x30;
                for (var i = 0; i < 4; i++)
                    u01[0x100 + i * 3] = 0x80;
                return u01;
            case "z01":
                var z01 = new byte[0x1cd + 76 + 12];
                z01[0] = 0xf0;
                z01[1] = 0x01;
                z01[2] = 0xca;
                z01[0x1cd] = 0xf0;
                z01[0x1cd + 1] = 0x00;
                z01[0x1cd + 2] = 0x49;
                z01[0x1cd + 3] = 0x02;
                return z01;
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
    [InlineData("csd", "csd")]
    [InlineData("101", "101")]
    [InlineData("exp", "exp")]
    [InlineData("gt", "gt")]
    [InlineData("max", "max")]
    [InlineData("mit", "mit")]
    [InlineData("new", "new")]
    [InlineData("u01", "u01")]
    [InlineData("z01", "z01")]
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

        var max = Path.Combine(dir.Path, "scene.max");
        File.WriteAllBytes(max, new byte[4096]);
        Assert.Null(FormatRegistry.Detect(max));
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
            File.WriteAllBytes(path, HeaderOf(ext));
            files.Add(path);
        }
        var formats = ProfileSelector.DetectFormats(files);
        Assert.Equal(52, formats.Count);
        Assert.All(formats, f => Assert.True(FormatRegistry.IsEmbroidery(f.Id), f.Id));
        Assert.Equal("embroidery", ProfileSelector.Select(BuiltInData.CreateProfiles(), files)?.Id);
    }

    [Fact]
    public void A_3ds_Max_Scene_Does_Not_Pick_The_Embroidery_Donut()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "scene.max");
        File.WriteAllBytes(path, new byte[4096]);
        Assert.Equal("mixed", ProfileSelector.Select(BuiltInData.CreateProfiles(), [path])?.Id);
    }

    [Fact]
    public void A_mixed_drop_with_a_shared_embroidery_file_does_not_open_the_embroidery_donut()
    {
        using var dir = new TempDir();
        var photo = Path.Combine(dir.Path, "photo.png");
        var design = Path.Combine(dir.Path, "design.exp");
        var dat = Path.Combine(dir.Path, "design.dat");
        File.WriteAllBytes(photo, [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);
        File.WriteAllBytes(design, HeaderOf("exp"));
        File.WriteAllBytes(dat, HeaderOf("dat"));

        Assert.Equal("mixed", ProfileSelector.Select(BuiltInData.CreateProfiles(), [photo, design])?.Id);
        Assert.Equal("mixed", ProfileSelector.Select(BuiltInData.CreateProfiles(), [photo, dat])?.Id);
    }

    [Fact]
    public void A_users_own_donut_for_a_shared_extension_wins_over_embroidery()
    {
        using var dir = new TempDir();
        var design = Path.Combine(dir.Path, "design.exp");
        File.WriteAllBytes(design, HeaderOf("exp"));

        var profiles = BuiltInData.CreateProfiles();
        profiles.Insert(0, new ToolbarProfile { Id = "mine", Name = "Mine", Extensions = ["exp"] });
        Assert.Equal("mine", ProfileSelector.Select(profiles, [design])?.Id);

        // Removing the extension from the embroidery donut also lets a later custom donut take it.
        var removed = BuiltInData.CreateProfiles();
        removed.Single(p => p.Id == "embroidery").Extensions.RemoveAll(e => string.Equals(e, "exp", StringComparison.OrdinalIgnoreCase));
        removed.Add(new ToolbarProfile { Id = "mine-after", Name = "Mine after", Extensions = ["exp"] });
        Assert.Equal("mine-after", ProfileSelector.Select(removed, [design])?.Id);
    }

    [Fact]
    public void A_shared_embroidery_file_paired_with_a_non_embroidery_shared_file_opens_mixed()
    {
        using var dir = new TempDir();
        var design = Path.Combine(dir.Path, "design.exp");
        var scene = Path.Combine(dir.Path, "scene.max");
        File.WriteAllBytes(design, HeaderOf("exp"));
        File.WriteAllBytes(scene, new byte[4096]);

        Assert.Equal("mixed", ProfileSelector.Select(BuiltInData.CreateProfiles(), [design, scene])?.Id);
    }
}
