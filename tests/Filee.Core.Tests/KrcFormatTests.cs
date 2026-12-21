// KuGou lyrics (.krc) left Juanvert with the subtitle formats (Kelompok 6b): the format is no longer registered,
// so a .krc file is not recognized and no subtitles donut claims it.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;

namespace Filee.Core.Tests;

public class KrcFormatTests
{
    [Theory]
    [InlineData("song.krc")]
    [InlineData("SONG.KRC")]
    public void Kugou_lyrics_are_no_longer_a_format(string file)
    {
        Assert.Null(FormatRegistry.FindById("krc"));
        Assert.Null(FormatRegistry.Detect(file));
        Assert.NotEqual("subtitles", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);
    }
}
