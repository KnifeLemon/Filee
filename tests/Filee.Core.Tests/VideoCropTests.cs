// "Crop video" (#830): the ratios, the group on the video donut of a new install, and how existing libraries get it
// (settings schema 59: the library only, no slot).

using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class VideoCropTests
{
    private static readonly string[] CropIds =
        ["crop-video", "crop-video-auto", "crop-video-16-9", "crop-video-9-16", "crop-video-4-3", "crop-video-1-1", "crop-video-21-9"];

    [Theory]
    [InlineData("16:9", true, 16, 9)]
    [InlineData("9:16", true, 9, 16)]
    [InlineData("4:5", true, 4, 5)]
    [InlineData("1:1", true, 1, 1)]
    [InlineData("auto", false, 0, 0)]
    [InlineData("", false, 0, 0)]
    [InlineData(null, false, 0, 0)]
    [InlineData("16:0", false, 0, 0)]
    [InlineData("-4:3", false, 0, 0)]
    [InlineData("16:9:1", false, 0, 0)]
    [InlineData("1000:1", false, 0, 0)]
    public void Ratios_are_two_whole_numbers(string? frame, bool ok, int width, int height)
    {
        Assert.Equal(ok, VideoCrop.TryParseRatio(frame, out var w, out var h));
        if (ok)
            Assert.Equal((width, height), (w, h));
        Assert.Equal(ok || frame == VideoCrop.Auto, VideoCrop.Crops(frame));
    }

    [Fact]
    public void Every_offered_ratio_reads()
    {
        Assert.All(VideoCrop.Ratios, r => Assert.True(VideoCrop.TryParseRatio(r, out _, out _), r));
        // Instagram and Facebook portrait posts, and the landscape twin (#1602).
        Assert.Contains("4:5", VideoCrop.Ratios);
        Assert.Contains("5:4", VideoCrop.Ratios);
    }

    [Theory]
    [InlineData("", true, 0.5, 0.5)]
    [InlineData("top", true, 0.5, 0)]
    [InlineData("bottom", true, 0.5, 1)]
    [InlineData("left", true, 0, 0.5)]
    [InlineData("right", true, 1, 0.5)]
    [InlineData("top-left", true, 0, 0)]
    [InlineData("top-right", true, 1, 0)]
    [InlineData("bottom-left", true, 0, 1)]
    [InlineData("bottom-right", true, 1, 1)]
    [InlineData("Left", false, 0.5, 0.5)]
    [InlineData("middle", false, 0.5, 0.5)]
    [InlineData("left-top", false, 0.5, 0.5)]
    [InlineData(null, false, 0.5, 0.5)]
    public void Positions_read_as_shares_of_the_spare_room_and_junk_is_the_centre(string? position, bool ok, double fx, double fy)
    {
        Assert.Equal(ok, VideoCrop.TryParsePosition(position, out var x, out var y));
        Assert.Equal((fx, fy), (x, y));
    }

    [Fact]
    public void Every_offered_position_reads_and_the_centre_is_first()
    {
        Assert.Equal(9, VideoCrop.Positions.Count);
        Assert.Equal("", VideoCrop.Positions[0]);
        Assert.All(VideoCrop.Positions, p => Assert.True(VideoCrop.TryParsePosition(p, out _, out _), p));
        Assert.Equal(VideoCrop.Positions.Count, VideoCrop.Positions.Distinct().Count());
    }

    [Theory]
    [InlineData(840, 0, 0)]
    [InlineData(840, 0.5, 420)]
    [InlineData(840, 1, 840)]
    [InlineData(841, 0.5, 420)]
    [InlineData(841, 1, 840)]
    [InlineData(3, 1, 2)]
    [InlineData(0, 1, 0)]
    [InlineData(-4, 1, 0)]
    public void A_box_starts_a_share_of_the_spare_room_in_even_pixels(int room, double fraction, int offset)
    {
        Assert.Equal(offset, VideoCrop.Offset(room, fraction));
    }

    [Theory]
    [InlineData(1920, 1080, 864, 1080)] // 16:9 to 4:5: only across
    [InlineData(1080, 1920, 1080, 864)] // portrait to 5:4: only down
    [InlineData(1921, 1081, 1080, 1080)]
    public void A_box_in_every_position_stays_inside_the_frame(int frameW, int frameH, int boxW, int boxH)
    {
        foreach (var position in VideoCrop.Positions)
        {
            Assert.True(VideoCrop.TryParsePosition(position, out var fx, out var fy));
            var (x, y) = (VideoCrop.Offset(frameW - boxW, fx), VideoCrop.Offset(frameH - boxH, fy));
            Assert.True(x % 2 == 0 && y % 2 == 0, position);
            Assert.InRange(x, 0, frameW - boxW);
            Assert.InRange(y, 0, frameH - boxH);
        }
        // The corners are the extremes of the room.
        Assert.Equal(0, VideoCrop.Offset(frameW - boxW, 0));
        Assert.Equal((frameW - boxW) & ~1, VideoCrop.Offset(frameW - boxW, 1));
    }

    [Fact]
    public void The_position_is_off_by_default_and_a_clone_keeps_it()
    {
        Assert.Equal("", new Preset().Media.CropPosition);
        var preset = new Preset { Media = { CropFrame = "4:5", CropPosition = "left" } };
        Assert.Equal("left", preset.Clone().Media.CropPosition);
    }

    [Fact]
    public void Cropping_without_encoding_is_off_by_default_and_a_clone_keeps_it()
    {
        Assert.False(new Preset().Media.CropWithoutEncoding);
        Assert.All(BuiltInData.CreatePresets(), p => Assert.False(p.Media.CropWithoutEncoding, p.Id));
        Assert.True(new Preset { Media = { CropFrame = "4:5", CropWithoutEncoding = true } }.Clone().Media.CropWithoutEncoding);
    }

    [Fact]
    public void A_crop_of_a_vob_or_dv_video_is_saved_as_mp4()
    {
        // Their fixed frame sizes would stretch the crop back to the whole frame.
        Assert.Equal(["mp4", "mp4", "mkv", "mp4"], new[] { "vob", "dv", "mkv", "mp4" }.Select(VideoCrop.TargetFor));
        var crop = BuiltInData.CreatePresets().Single(p => p.Id == "crop-video-auto");
        Assert.Equal("mp4", AskedLocation.Extension(crop, @"C:\v\movie.vob"));
        Assert.Equal("mp4", AskedLocation.Extension(crop, @"C:\v\tape.dif"));
        Assert.Equal("mkv", AskedLocation.Extension(crop, @"C:\v\movie.mkv"));
        // Other tools keep the source's own format.
        Assert.Equal("vob", AskedLocation.Extension(BuiltInData.CreatePresets().Single(p => p.Id == "tool-clip"), @"C:\v\movie.vob"));
    }

    [Fact]
    public void A_new_library_has_the_group_after_cut_a_clip_on_the_video_back_face()
    {
        var presets = BuiltInData.CreatePresets();
        var group = presets.Single(p => p.Id == "crop-video");
        Assert.True(group.IsGroup);
        Assert.Equal(CropIds[1..], group.SubPresetIds);
        Assert.True(group.SubPresetIds.Count <= Preset.MaxSubPresets);
        foreach (var id in CropIds[1..])
        {
            var crop = presets.Single(p => p.Id == id);
            Assert.True(crop.CropsVideo, id);
            Assert.Equal(BuiltInData.SameAsSource, crop.TargetFormat);
            Assert.Equal("{name}_cropped", crop.Output.FileNamePattern);
        }
        Assert.Equal(VideoCrop.Auto, presets.Single(p => p.Id == "crop-video-auto").Media.CropFrame);
        Assert.Equal("21:9", presets.Single(p => p.Id == "crop-video-21-9").Media.CropFrame);

        var back = BuiltInData.CreateProfiles().Single(p => p.Id == "video").BackPresetIds!;
        Assert.Equal(8, back.Count);
        Assert.Equal(["tool-clip", "crop-video"], back[..2]);
        // "Extract audio" gave its slot: still in the library.
        Assert.DoesNotContain("extract-audio", back);
        Assert.Single(presets, p => p.Id == "extract-audio");
    }

    [Fact]
    public void Schema_59_adds_the_presets_to_the_library_and_no_slot()
    {
        var presets = BuiltInData.CreatePresets().Where(p => !CropIds.Contains(p.Id)).ToList();
        var profiles = BuiltInData.CreateProfiles();
        var video = profiles.Single(p => p.Id == "video");
        video.BackPresetIds = [.. video.BackPresetIds!.Where(id => id != "crop-video")];
        var front = video.PresetIds.ToList();
        var back = video.BackPresetIds.ToList();

        Assert.True(SettingsMigrations.ApplyToLibrary(58, presets, profiles));

        // After "Cut a clip", as in a new library.
        var clip = presets.FindIndex(p => p.Id == "tool-clip");
        Assert.Equal(CropIds[1..].Append("crop-video"), presets.Skip(clip + 1).Take(CropIds.Length).Select(p => p.Id));
        Assert.Equal(front, video.PresetIds);
        Assert.Equal(back, video.BackPresetIds);
        Assert.All(profiles, p => Assert.DoesNotContain("crop-video", p.PresetIds.Concat(p.BackPresetIds ?? [])));
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, presets, profiles));
    }

    [Fact]
    public void Schema_59_puts_the_option_back_when_an_older_filee_dropped_it()
    {
        var presets = BuiltInData.CreatePresets();
        var stripped = presets.Single(p => p.Id == "crop-video-4-3");
        stripped.Media.CropFrame = "";
        stripped.Name = "Old TV";

        Assert.True(SettingsMigrations.ApplyToLibrary(58, presets, BuiltInData.CreateProfiles()));

        Assert.Equal("4:3", stripped.Media.CropFrame);
        Assert.Equal("Old TV", stripped.Name);
        Assert.Single(presets, p => p.Id == "crop-video-4-3");
    }
}
