// "Shrink": sizes as typed, the presets, and the search landing just under a target.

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
        Assert.Equal(["discord", "gmail", "whatsapp", "govt-jpg-100kb", "govt-pdf-200kb"], presets.Select(p => p.Id));
        Assert.All(presets, p => Assert.NotNull(p.Bytes));
        Assert.Equal(10_000_000, SizePresets.Resolve("discord", presets));
        Assert.Equal(100_000, SizePresets.Resolve("Govt portal photo (100 KB JPG)", presets));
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
              { "name": "University upload", "size": "500 KB", "format": "pdf" },
              { "id": "discord", "name": "Discord Nitro", "size": "500 MB" },
              { "name": "Broken", "size": "lots" },
            ]
            """);
        var presets = SizePresets.Load(dir);
        Assert.Equal(500_000_000, presets.Single(p => p.Id == "discord").Bytes);
        var own = presets.Single(p => p.Name == "University upload");
        Assert.Equal("own-university upload", own.Id);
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

    // ───────────────────────── The search ─────────────────────────

    /// <summary>A JPEG-like file: bytes grow with the quality and with the pixels (scale²).</summary>
    private static Func<int, double, long> Jpeg(long fullAt100, Action? counted = null) => (quality, scale) =>
    {
        counted?.Invoke();
        return (long)(fullAt100 * scale * scale * (0.08 + 0.92 * Math.Pow(quality / 100.0, 2.2)));
    };

    [Theory]
    [InlineData(5_000_000, 2_000_000)]
    [InlineData(5_000_000, 600_000)]
    [InlineData(800_000, 100_000)]
    [InlineData(30_000_000, 10_000_000)]
    public void Quality_alone_lands_in_the_window_when_it_can(long full, long target)
    {
        var calls = 0;
        var options = new SizeSearchOptions { Target = target };
        var result = SizeSearch.Run(Jpeg(full, () => calls++), options);
        Assert.True(result.Fits);
        Assert.InRange(result.Ratio, 0.90, 1.0);
        Assert.Equal(1, result.Best.Scale);
        Assert.True(calls <= options.MaxEncodes, $"{calls} encodes");
    }

    [Fact]
    public void Too_large_at_the_lowest_quality_it_gets_smaller()
    {
        var options = new SizeSearchOptions { Target = 100_000, MinScale = 0.1 };
        var result = SizeSearch.Run(Jpeg(20_000_000), options);
        Assert.True(result.Fits);
        Assert.True(result.Best.Scale < 1);
        Assert.InRange(result.Best.Quality, options.MinQuality, options.ResizeQuality);
        Assert.InRange(result.Ratio, 0.90, 1.0);
        Assert.True(result.Attempts.Count <= options.MaxEncodes);
    }

    [Fact]
    public void Already_small_enough_it_is_kept_at_the_best_quality()
    {
        var result = SizeSearch.Run(Jpeg(50_000), new SizeSearchOptions { Target = 1_000_000 });
        Assert.True(result.Fits);
        Assert.Equal(92, result.Best.Quality);
        Assert.Single(result.Attempts);
    }

    [Fact]
    public void When_it_cant_fit_the_smallest_result_is_given_back_and_says_so()
    {
        var options = new SizeSearchOptions { Target = 1_000, MinScale = 0.5 };
        var result = SizeSearch.Run(Jpeg(50_000_000), options);
        Assert.False(result.Fits);
        Assert.Equal(result.Attempts.Min(a => a.Bytes), result.Best.Bytes);
        Assert.Equal(options.MinQuality, result.Best.Quality);
        Assert.Equal(0.5, result.Best.Scale);
        Assert.True(result.AtFloor(options));
    }

    [Fact]
    public void A_lossless_format_only_changes_size()
    {
        // A PNG: quality makes no difference.
        long Png(int quality, double scale) => (long)(3_000_000 * scale * scale);
        var options = new SizeSearchOptions { Target = 500_000, QualityMatters = false };
        var result = SizeSearch.Run(Png, options);
        Assert.True(result.Fits);
        Assert.All(result.Attempts, a => Assert.Equal(options.MaxQuality, a.Quality));
        Assert.InRange(result.Ratio, 0.90, 1.0);
    }

    [Fact]
    public void The_same_settings_are_never_encoded_twice()
    {
        var seen = new HashSet<(int, double)>();
        long Encode(int q, double s)
        {
            Assert.True(seen.Add((q, Math.Round(s, 4))), $"{q} {s} twice");
            return Jpeg(4_000_000)(q, s);
        }
        SizeSearch.Run(Encode, new SizeSearchOptions { Target = 123_456, MinScale = 0.05 });
    }

    [Fact]
    public void Cancelling_stops_the_search()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => SizeSearch.Run(Jpeg(1_000_000), new SizeSearchOptions { Target = 10_000 }, cts.Token));
    }
}
