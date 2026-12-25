// How often the installed fonts are read again (#2041, #2075). The refresh time is process-wide: another test's
// conversion that refreshes for a missing font between two of these calls would move it, so these run on their own,
// after the rest.

using Filee.Engines.Typesetting;

namespace Filee.Engines.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class FontRefreshCollection
{
    public const string Name = "Font refresh";
}

[Collection(FontRefreshCollection.Name)]
public sealed class InstalledFontsRefreshTests
{
    [Fact]
    public void The_font_list_is_read_again_at_most_once_per_interval()
    {
        // A time well after now. Whatever time an earlier test's real refresh left, the first call here is more than
        // an interval after it; and a real refresh after this test sees a negative interval, so it isn't held back.
        var start = Environment.TickCount64 + 10 * InstalledFonts.RefreshIntervalMs;
        Assert.True(InstalledFonts.Refresh(start));
        Assert.False(InstalledFonts.Refresh(start + InstalledFonts.RefreshIntervalMs - 1));
        Assert.True(InstalledFonts.Refresh(start + InstalledFonts.RefreshIntervalMs));
    }
}
