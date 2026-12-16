// HAP video codec choices for MOV (#2331): offered only on MOV, never hardware-encoded, never asked for compression.

using Filee.Core.Presets;

namespace Filee.Core.Tests;

public sealed class HapCodecTests
{
    [Fact]
    public void Mov_offers_the_three_hap_flavours_and_other_targets_do_not()
    {
        Assert.Equal([VideoCodec.Default, VideoCodec.Hevc, VideoCodec.Hap, VideoCodec.HapAlpha, VideoCodec.HapQ],
            MediaCodecs.VideoCodecsFor("mov"));

        foreach (var target in new[] { "mp4", "m4v", "mkv", "webm", "avi" })
        {
            var codecs = MediaCodecs.VideoCodecsFor(target);
            Assert.DoesNotContain(VideoCodec.Hap, codecs);
            Assert.DoesNotContain(VideoCodec.HapAlpha, codecs);
            Assert.DoesNotContain(VideoCodec.HapQ, codecs);
        }
    }

    [Theory]
    [InlineData(VideoCodec.Hap)]
    [InlineData(VideoCodec.HapAlpha)]
    [InlineData(VideoCodec.HapQ)]
    public void Effective_keeps_hap_only_for_mov_and_hardware_encoding_stays_off(VideoCodec codec)
    {
        Assert.Equal(codec, MediaCodecs.Effective("mov", codec));
        Assert.Equal(VideoCodec.Default, MediaCodecs.Effective("mp4", codec));
        Assert.Equal(VideoCodec.Default, MediaCodecs.Effective("mkv", codec));
        Assert.Equal(VideoCodec.Default, MediaCodecs.Effective("webm", codec));

        Assert.True(MediaCodecs.IsHap(codec));
        Assert.True(MediaCodecs.IsHap("mov", codec));
        Assert.False(MediaCodecs.IsHap("mp4", codec));
        Assert.False(MediaCodecs.TakesHardwareEncoding("mov", codec));
    }

    [Fact]
    public void Non_hap_codecs_are_not_hap_and_hap_mov_does_not_ask_compression()
    {
        Assert.False(MediaCodecs.IsHap(VideoCodec.Default));
        Assert.False(MediaCodecs.IsHap(VideoCodec.Hevc));
        Assert.False(MediaCodecs.IsHap(VideoCodec.Av1));

        var hapMov = new Preset { TargetFormat = "mov", Media = { VideoCodec = VideoCodec.HapQ, MaxSizeMb = 1 } };
        var h264Mov = new Preset { TargetFormat = "mov", Media = { VideoCodec = VideoCodec.Default, MaxSizeMb = 1 } };
        Assert.Null(AskedCompression.KindOf(hapMov, "clip.mp4"));
        Assert.Equal(CompressionKind.Video, AskedCompression.KindOf(h264Mov, "clip.mp4"));
        Assert.Equal(0, SizeLimit.For(hapMov, "out.mov"));
        Assert.Equal(1_000_000, SizeLimit.For(h264Mov, "out.mov"));
    }
}
