// UDF is explicit; command-line parsing never silently changes an existing Joliet preset.

using Filee.Core.Presets;

namespace Filee.Cli.Tests;

public sealed class UdfOptionsTests
{
    [Fact]
    public void Iso_label_parser_preserves_the_exact_text_and_requires_a_value()
    {
        var options = CliOptions.Parse(["convert", "source", "--to", "iso", "--iso-label", "My disc"]);
        Assert.Null(options.Error);
        Assert.Equal("My disc", options.IsoLabel);
        Assert.Null(CliOptions.Parse(["convert", "source", "--to", "iso"]).IsoLabel);
        Assert.NotNull(CliOptions.Parse(["convert", "source", "--to", "iso", "--iso-label"]).Error);
    }
    [Theory]
    [InlineData("joliet", IsoFileSystem.Joliet)]
    [InlineData("udf201", IsoFileSystem.Udf201)]
    public void Filesystem_is_parsed_explicitly(string value, IsoFileSystem expected)
    {
        var options = CliOptions.Parse(["convert", "folder", "--to", "iso", "--iso-filesystem", value]);
        Assert.Null(options.Error);
        Assert.Equal(expected, options.IsoFileSystem);
    }

    [Fact]
    public void Missing_choice_keeps_the_preset_and_unknown_revisions_are_rejected()
    {
        Assert.Null(CliOptions.Parse(["convert", "folder", "--to", "iso"]).IsoFileSystem);
        Assert.NotNull(CliOptions.Parse(["convert", "folder", "--to", "iso", "--iso-filesystem", "udf250"]).Error);
    }

    [Fact]
    public void Burn_subtitles_flag_is_parsed()
    {
        var options = CliOptions.Parse(["convert", "movie.mp4", "movie.srt", "--preset", "add-subtitles", "--burn-subtitles"]);
        Assert.Null(options.Error);
        Assert.True(options.BurnSubtitles);
        Assert.False(CliOptions.Parse(["convert", "movie.mp4", "--to", "mp4"]).BurnSubtitles);
    }
}
