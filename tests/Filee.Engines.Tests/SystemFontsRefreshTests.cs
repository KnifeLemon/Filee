// Fonts installed while Filee runs, on the renderer's side (#2041), and fallback fonts without the character (#2412).

using Filee.Engines.Fonts;
using Filee.Engines.Hwp;
using Filee.Engines.Typesetting;
using SkiaSharp;

namespace Filee.Engines.Tests;

/// <summary>These replace the process-wide font list, so they run on their own like <see cref="InstalledFontsRefreshTests"/>.</summary>
[Collection(FontRefreshCollection.Name)]
public sealed class SystemFontsRefreshTests
{
    private static string Fonts => Path.Combine(AppContext.BaseDirectory, "Fonts");

    [Fact]
    public async Task A_conversion_keeps_its_fonts_while_another_reads_them_again()
    {
        var before = SystemFonts.Instance;
        using (SystemFonts.Hold())
        {
            var held = SystemFonts.Instance;
            // Another conversion finds a new font.
            Task renewed;
            using (ExecutionContext.SuppressFlow())
                renewed = Task.Run(static () => SystemFonts.Renew(SKFontManager.CreateDefault(), static (_, _) => false), TestContext.Current.CancellationToken);
            await renewed;

            Assert.Same(held, SystemFonts.Instance);
            using (SystemFonts.Hold())
                Assert.Same(held, SystemFonts.Instance);
            Assert.Same(held, SystemFonts.Instance);
            Assert.Same(held, await Task.Run(() => SystemFonts.Instance, TestContext.Current.CancellationToken));
            Task<SystemFonts> other;
            using (ExecutionContext.SuppressFlow())
                other = Task.Run(() => SystemFonts.Instance, TestContext.Current.CancellationToken);
            Assert.NotSame(held, await other);
        }
        Assert.NotSame(before, SystemFonts.Instance);
    }

    [Fact]
    public void Reading_the_same_fonts_again_keeps_what_was_looked_up()
    {
        var before = SystemFonts.Instance;
        SystemFonts.Renew(SKFontManager.CreateDefault());
        Assert.Same(before, SystemFonts.Instance);
    }

    [Fact]
    public void A_font_copied_into_the_users_font_folder_is_found_by_the_next_conversion()
    {
        // Real folders and fontconfig: only on the build server, not on somebody's computer.
        Assert.SkipUnless(OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true", "Adds a font to the user's folder.");
        const string family = "Filee Test TrueType";
        Assert.Empty(SystemFonts.Instance.Family(family));
        var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } own
            ? own
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        var folder = Path.Combine(data, "fonts", $"filee-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            File.Copy(Path.Combine(Fonts, "FileeTest-TrueType.ttf"), Path.Combine(folder, "FileeTest-TrueType.ttf"));
            // An earlier test's reading may be younger than the shortest time between two.
            InstalledFonts.Refresh(Environment.TickCount64 + 100 * InstalledFonts.RefreshIntervalMs);
            using (SystemFonts.Hold())
                Assert.NotEmpty(SystemFonts.Instance.Family(family));
        }
        finally
        {
            Directory.Delete(folder, true);
            InstalledFonts.Refresh(Environment.TickCount64 + 200 * InstalledFonts.RefreshIntervalMs);
        }
    }

    [Fact]
    public void A_font_folder_counts_as_changed_until_the_fonts_were_read_after_it_settled()
    {
        using var temp = new TemporaryFolder();
        var folders = new FontFolders([temp.Path, Path.Combine(temp.Path, "not there")]);
        var later = DateTime.UtcNow + FontFolders.Settled + FontFolders.Settled;

        var state = folders.Changed();
        Assert.NotNull(state);
        // The folder was made a moment ago: a font being installed may not be listed yet.
        folders.Remember(state);
        Assert.NotNull(folders.Changed());
        folders.Remember(state, later);
        Assert.Null(folders.Changed());

        File.WriteAllText(Path.Combine(temp.Path, "new.ttf"), "");
        Directory.SetLastWriteTimeUtc(temp.Path, DateTime.UtcNow.AddMinutes(-1)); // whatever the file system's clock steps are
        var changed = folders.Changed();
        Assert.NotNull(changed);
        // Read before the change: that reading doesn't have the new font.
        folders.Remember(state, later);
        Assert.NotNull(folders.Changed());
        folders.Remember(changed, later);
        Assert.Null(folders.Changed());
    }

    [Fact]
    public void A_fallback_font_without_the_character_gives_way_to_one_that_has_it()
    {
        // Not disposed: nothing else holds them, the finalizer frees them.
        var latin = SKTypeface.FromFile(Path.Combine(Fonts, "FileeTest-TrueType.ttf"));
        var korean = SKTypeface.FromFile(Path.Combine(Fonts, "FileeTest-CID.otf"));
        const int hangul = '한';
        Assert.False(latin.ContainsGlyph(hangul));
        Assert.True(korean.ContainsGlyph(hangul));
        Assert.True(SystemFonts.HasOutlines(latin));
        Assert.True(SystemFonts.HasOutlines(korean));

        Assert.Same(korean, GlyphFallback.Choose(korean, hangul, _ => true, () => throw new InvalidOperationException("Nothing to look for.")));
        Assert.Same(korean, GlyphFallback.Choose(latin, hangul, _ => true, () => [latin, korean]));
        Assert.Same(korean, GlyphFallback.Choose(null, hangul, _ => true, () => [latin, korean]));
        // A face that can't be embedded doesn't count, and Windows and macOS have looked already.
        Assert.Null(GlyphFallback.Choose(korean, hangul, face => face != korean, () => [latin, korean]));
        Assert.Null(GlyphFallback.Choose(latin, hangul, _ => true, null));
    }

    private sealed class TemporaryFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("filee-fonts-").FullName;

        public void Dispose() => Directory.Delete(Path, true);
    }
}
