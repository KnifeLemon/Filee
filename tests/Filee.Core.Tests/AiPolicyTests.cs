// The administrator policy that turns AI off (#1592): the machine's value wins over the user's, and the presets that
// need AI are hidden while it is on. The registry itself isn't touched: the static is set for the test.

using System.Security.Cryptography;
using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

[CollectionDefinition("AI policy", DisableParallelization = true)]
public class AiPolicyCollection;

[Collection("AI policy")]
public class AiPolicyTests
{
    [Theory]
    [InlineData(null, null, false)]
    [InlineData(1, null, true)]
    [InlineData(null, 1, true)]
    [InlineData(0, 1, false)] // the machine's "on" beats the user's "off"
    [InlineData(1, 0, true)]
    [InlineData(0, null, false)]
    [InlineData(null, 0, false)]
    public void The_machine_value_wins_over_the_user_one(int? machine, int? user, bool off) =>
        Assert.Equal(off, AiPolicy.Decide(machine, user));

    [Fact]
    public void Off_windows_nothing_changes()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows reads the registry.");
        Assert.False(AiPolicy.DisablesAi);
    }

    public static TheoryData<string> AiPresets => ["caption", "upscale", "upscale-tool", "translate"];

    private static Preset Make(string kind) => kind switch
    {
        "caption" => new() { TargetFormat = "srt", Media = { Caption = true } },
        "upscale" => new() { TargetFormat = "png", Upscale = { Enabled = true } },
        "upscale-tool" => new() { TargetFormat = BuiltInData.SameAsSource, Kind = PresetKind.Tool, Tool = Preset.UpscaleTool },
        "translate" => new() { TargetFormat = "docx", Translate = { Enabled = true } },
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    [Theory]
    [MemberData(nameof(AiPresets))]
    public void A_preset_that_needs_ai_is_hidden_only_while_the_policy_is_on(string kind)
    {
        var preset = Make(kind);
        var none = new HashSet<string>();
        Assert.True(preset.UsesAi);
        var before = AiPolicy.DisablesAi;
        try
        {
            AiPolicy.DisablesAi = false;
            Assert.True(FormatFields.IsShown(preset, none));
            AiPolicy.DisablesAi = true;
            Assert.False(FormatFields.IsShown(preset, none));
            Assert.True(FormatFields.IsShown(new Preset { TargetFormat = "png" }, none));
        }
        finally
        {
            AiPolicy.DisablesAi = before;
        }
    }

    [Fact]
    public void The_built_in_upscale_and_translate_presets_count_as_ai()
    {
        var ai = BuiltInData.CreatePresets().Where(p => p.UsesAi).Select(p => p.Id).ToList();

        Assert.Contains(BuiltInData.UpscaleId, ai);
        Assert.Contains("translate", ai);
        Assert.DoesNotContain("to-png", ai);
    }

    [Fact]
    public void A_shared_preset_that_needs_ai_is_not_installed_from_the_gallery()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        var upscale = GalleryFiles.Photo();
        upscale.Upscale.Enabled = true;
        var json = GalleryFiles.Bundle(upscale);
        var sha = Convert.ToHexStringLower(SHA256.HashData(json));
        GalleryInstallResult Install() => GalleryInstaller.Install(store, json, sha, p => p.Name, p => p.Name);
        var before = AiPolicy.DisablesAi;
        try
        {
            AiPolicy.DisablesAi = true;
            var count = store.Presets.Count;
            Assert.Equal("install.ai_policy", Assert.Single(Install().Errors).Code);
            Assert.Equal(count, store.Presets.Count);

            AiPolicy.DisablesAi = false;
            var allowed = Install();
            Assert.True(allowed.Ok, string.Join("; ", allowed.Errors));
        }
        finally
        {
            AiPolicy.DisablesAi = before;
        }
    }
}
