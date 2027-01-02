// Core rules for "Read QR code" (#875): safe link schemes, payload decoding, and shared-preset version gating.

using System.Text;
using System.Text.Json;
using Filee.Core.Gallery;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public sealed class ReadCodeCoreTests
{
    [Theory]
    [InlineData("https://example.com/menu", CodeLinkKind.Web)]
    [InlineData("http://example.com", CodeLinkKind.Web)]
    [InlineData("mailto:a@example.com", CodeLinkKind.Mailto)]
    [InlineData("ftp://example.com", CodeLinkKind.None)]
    [InlineData("file:///C:/x", CodeLinkKind.None)]
    [InlineData("WIFI:S:net;;", CodeLinkKind.None)]
    public void Only_web_and_mailto_are_safe_links(string text, CodeLinkKind expected) =>
        Assert.Equal(expected, CodeLink.KindOf(text));

    [Fact]
    public void Payload_prefers_decoded_text_and_falls_back_to_utf8_latin1_then_hex()
    {
        Assert.Equal(("https://example.com/café", false),
            CodePayload.Decode("https://example.com/café", Encoding.UTF8.GetBytes("https://example.com/café")));
        Assert.Equal(("Café", false), CodePayload.Decode(null, Encoding.Latin1.GetBytes("Café")));
        Assert.Equal(("Café", false), CodePayload.Decode(null, Encoding.UTF8.GetBytes("Café")));

        var binary = new byte[] { 0x00, 0xFF, 0x01, 0x80 };
        var (hex, isBinary) = CodePayload.Decode("\uFFFD\uFFFD\uFFFD\uFFFD", binary);
        Assert.True(isBinary);
        Assert.Equal("00FF0180", hex);
    }

    [Fact]
    public void Action_presets_round_trip_through_json_and_require_the_next_shared_version()
    {
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.ReadCodeId);
        var json = JsonSerializer.Serialize(preset);
        var read = JsonSerializer.Deserialize<Preset>(json)!;
        Assert.Equal(PresetKind.Action, read.Kind);
        Assert.Equal(Preset.ReadCodeAction, read.Action);
        Assert.True(read.IsReadCodeAction);
        Assert.False(read.IsTool);
        Assert.False(read.IsGroup);

        var bundle = new PresetBundle { Presets = [read], Profiles = [] };
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Of(bundle, new Version(SharedPresetVersions.First)));
        Assert.Contains(nameof(PresetKind.Action), SharedPresetRules.Kinds);
        Assert.Contains(Preset.ReadCodeAction, SharedPresetRules.Tools);
    }
}
