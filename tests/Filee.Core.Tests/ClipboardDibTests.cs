// The Windows clipboard picture bytes built by the "Copy image" action (#1597): headers, BGRA row order, alpha
// mask, embedded ICC profile, resolution and size limits. Pure byte layout, checked on every platform.

using System.Buffers.Binary;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public sealed class ClipboardDibTests
{
    [Fact]
    public void Plain_dib_has_a_40_byte_header_and_bottom_up_bgra_pixels()
    {
        // Top-left red (255, 0, 0, 255), top-right semi-transparent green, bottom row blue.
        var rgba = new byte[]
        {
            255, 0, 0, 255, 0, 255, 0, 128,
            0, 0, 255, 255, 0, 0, 0, 0,
        };
        var dib = ClipboardDib.FromRgba(rgba, 2, 2, xPixelsPerMeter: 2835, yPixelsPerMeter: 11811);

        Assert.Equal(40 + rgba.Length, dib.Length);
        Assert.Equal(40u, BinaryPrimitives.ReadUInt32LittleEndian(dib));
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(4)));
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(8)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(12)));
        Assert.Equal(32, BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(14)));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(16))); // BI_RGB
        Assert.Equal(2835, BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(24)));
        Assert.Equal(11811, BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(28)));
        // Bottom row first, pixels blue-green-red-unused.
        Assert.Equal(new byte[] { 255, 0, 0, 0, 0, 0, 255, 255 }, dib.AsSpan(40, 8).ToArray());
        Assert.Equal(new byte[] { 0, 255, 0, 128, 0, 0, 255, 255 }, dib.AsSpan(48, 8).ToArray());
    }

    [Fact]
    public void V5_dib_carries_the_alpha_mask_srgb_and_optional_icc_profile()
    {
        var rgba = new byte[] { 10, 20, 30, 64 };
        var icc = new byte[] { 1, 2, 3, 4, 5 }; // odd length: padded to four bytes
        var dib = ClipboardDib.FromRgbaV5(rgba, 1, 1, iccProfile: icc);

        Assert.Equal(124 + 4 + icc.Length + 3, dib.Length);
        Assert.Equal(124u, BinaryPrimitives.ReadUInt32LittleEndian(dib));
        Assert.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(16))); // BI_BITFIELDS
        Assert.Equal(0x00FF0000u, BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(40)));
        Assert.Equal(0x0000FF00u, BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(44)));
        Assert.Equal(0x000000FFu, BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(48)));
        Assert.Equal(0xFF000000u, BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(52)));
        Assert.Equal(0x4D424544u, BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(56))); // LCS_PROFILE_EMBEDDED
        Assert.Equal(124u + 4, BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(112)));
        Assert.Equal((uint)icc.Length, BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(116)));
        Assert.Equal(new byte[] { 30, 20, 10, 64 }, dib.AsSpan(124, 4).ToArray());
        Assert.Equal(icc, dib.AsSpan(128, icc.Length).ToArray());
        Assert.Equal(new byte[] { 0, 0, 0 }, dib.AsSpan(133).ToArray());

        var srgb = ClipboardDib.FromRgbaV5(rgba, 1, 1);
        Assert.Equal(124 + 4, srgb.Length);
        Assert.Equal(0x73524742u, BinaryPrimitives.ReadUInt32LittleEndian(srgb.AsSpan(56))); // LCS_sRGB
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(srgb.AsSpan(116)));
    }

    [Fact]
    public void Transparency_is_detected_from_the_alpha_channel()
    {
        Assert.True(ClipboardDib.HasTransparency([1, 2, 3, 254]));
        Assert.False(ClipboardDib.HasTransparency([1, 2, 3, 255, 4, 5, 6, 255]));
    }

    [Fact]
    public void Bad_dimensions_or_buffers_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ClipboardDib.FromRgba([], 0, 1));
        Assert.Throws<ArgumentException>(() => ClipboardDib.FromRgba([1, 2, 3], 1, 1));
        Assert.Throws<ArgumentException>(() => ClipboardDib.FromRgbaV5([1, 2, 3, 255, 4, 5, 6, 255], 10, 10));
    }

    [Fact]
    public void The_built_in_copy_image_action_is_a_no_output_action_for_the_palette()
    {
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.CopyImageId);
        Assert.Equal(PresetKind.Action, preset.Kind);
        Assert.True(preset.IsAction);
        Assert.True(preset.IsTool);
        Assert.False(preset.IsCopyToFolder);
        Assert.True(preset.IsCopyImageAction);
        Assert.Equal(Preset.ActionTarget, preset.TargetFormat);
        Assert.Equal(Preset.CopyImageAction, preset.Tool);
        Assert.Equal("preset.copy_image", preset.NameKey);
        Assert.DoesNotContain(BuiltInData.CreateProfiles().SelectMany(p => p.PresetIds.Concat(p.BackPresetIds ?? [])),
            id => id == BuiltInData.CopyImageId);
    }

    [Fact]
    public void Schema_168_adds_the_action_to_an_existing_library_without_changing_its_donuts()
    {
        var presets = BuiltInData.CreatePresets().Where(p => p.Id != BuiltInData.CopyImageId).ToList();
        var profiles = BuiltInData.CreateProfiles();

        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.Contains(presets, p => p.Id == BuiltInData.CopyImageId);
        Assert.Equal(BuiltInData.CreatePresets().FindIndex(p => p.Id == BuiltInData.CopyImageId),
            presets.FindIndex(p => p.Id == BuiltInData.CopyImageId));
        Assert.False(SettingsMigrations.ApplyToLibrary(168, presets, profiles));
    }
}
