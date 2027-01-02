// Telegram animated stickers (.tgs, #2224): gzip-compressed Lottie JSON, read only by Filee's own renderer.
// They open the images donut, which existing libraries learn without taking a donut of the user's own.

using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;
using Filee.Core.Web;

namespace Filee.Core.Tests;

public class TgsFormatTests
{
    [Theory]
    [InlineData("sticker.tgs")]
    [InlineData("STICKER.TGS")]
    public void File_extension_is_detected(string file)
    {
        Assert.Same(FormatRegistry.Get("tgs"), FormatRegistry.Detect(file));
    }

    [Theory]
    [InlineData("sticker.tgs2")]
    [InlineData("sticker.atgs")]
    public void Similar_extensions_are_not_tgs(string file)
    {
        Assert.NotEqual("tgs", FormatRegistry.Detect(file)?.Id);
    }

    [Fact]
    public void Tgs_is_a_read_only_image_format_for_design_and_video_work()
    {
        var format = FormatRegistry.Get("tgs")!;
        Assert.Equal(FormatCategory.Image, format.Category);
        Assert.False(format.Writable);
        Assert.True(format.Readable);
        Assert.Equal(["tgs"], format.Extensions);
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["design", "video-pro"], FormatFields.Of(format).Select(field => field.Id));
        Assert.False(FormatFields.IsShown("tgs", new HashSet<string> { "design", "video-pro" }));
        Assert.True(FormatFields.IsShown("tgs", new HashSet<string> { "design" }));
        Assert.Equal("images", ProfileSelector.Select(BuiltInData.CreateProfiles(), ["sticker.tgs"])?.Id);
    }

    [Fact]
    public void Telegram_mime_type_maps_to_tgs() =>
        Assert.Equal("tgs", WebFormats.ExtensionForMime("application/x-tgsticker"));

    [Fact]
    public void A_shared_donut_for_tgs_needs_the_next_release() =>
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["tgs"]);

    [Fact]
    public void Version_168_teaches_existing_users_tgs_without_changing_their_donut()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var images = profiles.Single(p => p.Id == "images");
        images.Extensions.Remove("tgs");

        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.Contains("tgs", images.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));

        images.Extensions.Remove("tgs");
        profiles.Insert(0, new ToolbarProfile { Id = "my-stickers", Extensions = ["TGS"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.DoesNotContain("tgs", images.Extensions);
        Assert.Equal("my-stickers", ProfileSelector.Select(profiles, ["hello.tgs"])?.Id);
    }
}
