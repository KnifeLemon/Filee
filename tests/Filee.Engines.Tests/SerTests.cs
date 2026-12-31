// Videos of astronomy cameras (.ser, #2057), built here in one colour. Conversions run only where FFmpeg is installed.

using System.Globalization;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;
using Filee.Engines.Media;
using ImageMagick;

namespace Filee.Engines.Tests;

[Collection(nameof(FfmpegCollection))]
public class SerTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const int Width = 64, Height = 48, Frames = 10;

    /// <summary>The colour of the scene, red, green and blue.</summary>
    private static readonly int[] Scene = [200, 100, 40];

    /// <summary>Colour kinds: 0 grey, 8 to 11 a dot of one colour each (RGGB, GRBG, GBRG, BGGR), 100 RGB, 101 BGR.</summary>
    [Theory]
    [InlineData(0, 8)]
    [InlineData(0, 12)]
    [InlineData(0, 16)]
    [InlineData(8, 8)]
    [InlineData(8, 12)]
    [InlineData(9, 14)]
    [InlineData(10, 10)]
    [InlineData(11, 16)]
    [InlineData(100, 8)]
    [InlineData(101, 12)]
    public async Task Every_kind_keeps_its_colour_and_brightness(int kind, int depth)
    {
        SkipUnlessInstalled();
        var video = await ConvertAsync(Film(kind, depth), "mp4");
        using var picture = new MagickImage(await ConvertAsync(video, "png"));

        Assert.Equal((Width, Height), ((int)picture.Width, (int)picture.Height));
        var pixel = picture.GetPixels().GetPixel(Width / 2, Height / 2).ToColor()!;
        var expected = kind == 0 ? [100, 100, 100] : Scene;
        double[] actual = [pixel.R, pixel.G, pixel.B];
        for (var i = 0; i < 3; i++)
            Assert.InRange(actual[i], expected[i] - 8, expected[i] + 8);
    }

    [Theory]
    [InlineData("gif")]
    [InlineData("png")]
    public async Task Pictures_and_gifs_are_as_bright(string target)
    {
        SkipUnlessInstalled();
        using var picture = new MagickImage(await ConvertAsync(Film(0, 12), target));
        Assert.InRange((double)picture.GetPixels().GetPixel(Width / 2, Height / 2).ToColor()!.R, 92, 108);
    }

    [Fact]
    public async Task The_video_runs_as_fast_as_it_was_recorded()
    {
        SkipUnlessInstalled();
        var video = await ConvertAsync(Film(0, 8, framesPerSecond: 50), "mp4");
        var rate = await ProcessRunner.RunAsync(FfmpegConverter.Locate()!.Value.Ffprobe,
            ["-v", "error", "-select_streams", "v:0", "-count_frames", "-show_entries", "stream=avg_frame_rate,nb_read_frames", "-of", "csv=p=0", video],
            TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        Assert.Equal($"50/1,{Frames}", rate.StandardOutput.Trim());
    }

    [Theory]
    [InlineData(120.0, 120.0)]
    [InlineData(12.5, 12.5)]
    [InlineData(0.05, 25.0)] // a picture every 20 seconds
    [InlineData(0.0, 25.0)] // all times the same
    [InlineData(null, 25.0)] // no times
    public void The_speed_comes_from_the_pictures_times(double? recorded, double expected) =>
        Assert.Equal(expected, SerVideo.Read(Film(0, 8, framesPerSecond: recorded)).FramesPerSecond, 2);

    [Fact]
    public async Task There_is_no_sound_to_save()
    {
        SkipUnlessInstalled();
        var job = await fx.ConvertAsync([Film(0, 8)], new Preset { TargetFormat = "mp3" });
        Assert.Equal("error.no_audio", Assert.Single(job.Files).ErrorKey);
    }

    [Fact]
    public void A_damaged_file_is_refused()
    {
        var path = Path.Combine(fx.NewFolder(), "broken.ser");
        foreach (var content in new[] { [], new byte[400], File.ReadAllBytes(Film(0, 8))[..100] })
        {
            File.WriteAllBytes(path, content);
            Assert.Throws<InvalidDataException>(() => SerVideo.Read(path));
        }
    }

    [Fact]
    public void Nothing_else_gets_the_dark_picture()
    {
        Assert.Throws<ConversionRefusedException>(() => MediaInput.For(Film(0, 12)));
        Assert.False(ClipTool.CanCut("ser", new RoutePlanner(fx.Catalog.All)));
    }

    private static void SkipUnlessInstalled() =>
        Assert.SkipUnless(new FfmpegConverter().GetStatus().IsAvailable, "FFmpeg isn't installed.");

    private async Task<string> ConvertAsync(string source, string target)
    {
        var job = await fx.ConvertAsync([source], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey}: {f.ErrorDetail}")));
        return job.Outputs.First();
    }

    private string Film(int kind, int depth, double? framesPerSecond = 25)
    {
        var path = Path.Combine(fx.NewFolder(), $"Jupiter-{kind}-{depth.ToString(CultureInfo.InvariantCulture)}.ser");
        using var film = new BinaryWriter(File.Create(path));
        film.Write("LUCAM-RECORDER"u8);
        foreach (var number in new[] { 0, kind, 0, Width, Height, depth, Frames })
            film.Write(number);
        film.Write(new byte[120]); // observer, camera, telescope
        const long start = 638_000_000_000_000_000; // 100 ns steps since the year 1, as .NET counts
        film.Write(start);
        film.Write(start);
        for (var frame = 0; frame < Frames; frame++)
            for (var y = 0; y < Height; y++)
                for (var x = 0; x < Width; x++)
                    foreach (var value in kind switch
                    {
                        0 => [100],
                        100 => Scene,
                        101 => [Scene[2], Scene[1], Scene[0]],
                        _ => new[] { Scene["RGB".IndexOf(new[] { "RGGB", "GRBG", "GBRG", "BGGR" }[kind - 8][y % 2 * 2 + x % 2])] },
                    })
                    {
                        // As many bits as the camera has, in the low bits of one or two bytes.
                        var dot = (int)Math.Round(value * ((1 << depth) - 1) / 255.0);
                        if (depth > 8)
                            film.Write((ushort)dot);
                        else
                            film.Write((byte)dot);
                    }
        for (var frame = 0; framesPerSecond is { } speed && frame < Frames; frame++)
            film.Write(start + (speed == 0 ? 0 : (long)(frame * TimeSpan.TicksPerSecond / speed)));
        return path;
    }
}
