// "Shrink": sizes as typed and the presets. Landing under a target is ImageEncoder.FitToSize's (CleanShrinkTests).

using Filee.Core.Shrink;

namespace Filee.Core.Tests;

public class ShrinkTests
{
    // ───────────────────────── Sizes ─────────────────────────

    [Theory]
    [InlineData("200 KB", 200_000)]
    [InlineData("200kb", 200_000)]
    [InlineData("200", 200_000)]          // a bare number is kilobytes, as portals ask
    [InlineData("1.5 MB", 1_500_000)]
    [InlineData("1,5 MB", 1_500_000)]
    [InlineData("1,000 KB", 1_000_000)]   // a thousands comma, not 1 KB
    [InlineData("2,500 KB", 2_500_000)]
    [InlineData("1,000,000 bytes", 1_000_000)]
    [InlineData("10mb", 10_000_000)]
    [InlineData("500k", 500_000)]
    [InlineData("2 GB", 2_000_000_000)]
    [InlineData("100 KiB", 102_400)]
    [InlineData("1 MiB", 1_048_576)]
    [InlineData("5000 bytes", 5_000)]
    public void Sizes_as_people_type_them(string text, long bytes) => Assert.Equal(bytes, SizeTarget.Parse(text));

    [Theory]
    [InlineData("")]
    [InlineData("big")]
    [InlineData("10 TB")]
    [InlineData("-5 MB")]
    [InlineData("0.5 KB")]   // under the smallest target
    [InlineData("12 34 KB")]
    public void Not_a_size(string text) => Assert.Null(SizeTarget.Parse(text));

    [Theory]
    [InlineData(200_000, "200 KB")]
    [InlineData(1_500_000, "1.5 MB")]
    [InlineData(10_000_000, "10 MB")]
    public void Sizes_written_back(long bytes, string text) => Assert.Equal(text, SizeTarget.Format(bytes));

    // ───────────────────────── Presets ─────────────────────────

    [Fact]
    public void The_built_in_presets_are_there_and_parse()
    {
        var presets = SizePresets.Load(null);
        Assert.Equal(["discord", "gmail", "whatsapp"], presets.Select(p => p.Id));
        Assert.All(presets, p => Assert.NotNull(p.Bytes));
        Assert.All(presets, p => Assert.StartsWith("clean.size.", p.NameKey));
        Assert.Equal(10_000_000, SizePresets.Resolve("discord", presets));
        Assert.Equal(25_000_000, SizePresets.Resolve("Gmail attachment (25 MB)", presets));
        Assert.Equal(300_000, SizePresets.Resolve("300 KB", presets));
        Assert.Null(SizePresets.Resolve("nonsense", presets));
    }

    [Fact]
    public void The_users_own_presets_join_and_can_change_a_built_in_one()
    {
        var dir = Path.Combine(Path.GetTempPath(), "filee-shrink-tests", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, SizePresets.FileName), """
            // my portals
            [
              { "name": "Govt portal photo", "size": "100 KB", "format": "jpg" },
              { "id": "discord", "name": "Discord Nitro", "size": "500 MB" },
              { "name": "Broken", "size": "lots" },
            ]
            """);
        var presets = SizePresets.Load(dir);
        Assert.Equal(500_000_000, presets.Single(p => p.Id == "discord").Bytes);
        var own = presets.Single(p => p.Name == "Govt portal photo");
        Assert.Equal("own-govt portal photo", own.Id);
        Assert.Equal(100_000, own.Bytes);
        Assert.Null(own.NameKey);
        Assert.DoesNotContain(presets, p => p.Name == "Broken");

        SizePresets.SaveOwn(dir, presets);
        Assert.Equal(presets.Select(p => p.Id), SizePresets.Load(dir).Select(p => p.Id));
    }

    [Fact]
    public void A_broken_presets_file_leaves_the_built_in_ones()
    {
        var dir = Path.Combine(Path.GetTempPath(), "filee-shrink-tests", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, SizePresets.FileName), "{ not json");
        Assert.Equal(SizePresets.BuiltIn.Count, SizePresets.Load(dir).Count);
    }
}
