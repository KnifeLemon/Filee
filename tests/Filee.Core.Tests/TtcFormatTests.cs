// Schema 145: font collections (.ttc, .otc, #2385) join the fonts donut.

using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class TtcFormatTests
{
    [Fact]
    public void Older_libraries_learn_font_collections_once()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var fonts = profiles.Single(p => p.Id == "fonts");
        Assert.Equal(2, fonts.Extensions.RemoveAll(e => e is "ttc" or "otc"));

        Assert.True(SettingsMigrations.ApplyToLibrary(144, presets, profiles));

        Assert.Equal("fonts", ProfileSelector.Select(profiles, ["msyh.ttc"])?.Id);
        Assert.Equal("fonts", ProfileSelector.Select(profiles, ["NotoSansCJK.otc"])?.Id);
        Assert.False(SettingsMigrations.ApplyToLibrary(144, presets, profiles));
    }

    [Fact]
    public void A_custom_donut_keeps_the_collections_it_claimed()
    {
        var profiles = BuiltInData.CreateProfiles();
        var fonts = profiles.Single(p => p.Id == "fonts");
        fonts.Extensions.RemoveAll(e => e is "ttc" or "otc");
        profiles.Insert(0, new ToolbarProfile { Id = "mine", Extensions = ["ttc"] });

        SettingsMigrations.ApplyToLibrary(144, BuiltInData.CreatePresets(), profiles);

        Assert.DoesNotContain("ttc", fonts.Extensions);
        Assert.Contains("otc", fonts.Extensions);
    }
}
