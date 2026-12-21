// Blu-ray picture subtitles (.sup) left Juanvert with the subtitle formats (Kelompok 6b): the format is no longer
// registered, so a .sup file is not recognized and no subtitles donut claims it.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;

namespace Filee.Core.Tests;

public class SupFormatTests
{
    [Theory]
    [InlineData("movie.sup")]
    [InlineData("MOVIE.SUP")]
    public void Blu_ray_subtitles_are_no_longer_a_format(string file)
    {
        Assert.Null(FormatRegistry.FindById("sup"));
        Assert.Null(FormatRegistry.Detect(file));
        Assert.NotEqual("subtitles", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }
}
