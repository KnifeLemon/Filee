// Magic Lantern raw video (.mlv, #2057). The films are built here as a Canon 5D Mark III records them: 14 bits a dot,
// red, green and blue dots in turn, black at 2048 and white at 15000. Conversions run only where FFmpeg is installed.

using System.Buffers.Binary;
using System.Globalization;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;
using Filee.Engines.Media;
using ImageMagick;

namespace Filee.Engines.Tests;

[Collection(nameof(FfmpegCollection))]
public class MlvTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const int Width = 96, Height = 64, Black = 2048, White = 15000;

    /// <summary>The 5D Mark III's colour matrix, in ten thousandths, as its files hold it.</summary>
    private static readonly int[] Canon = [6722, -635, -963, -4287, 12460, 2028, -908, 2162, 5668];

    [Fact]
    public void The_colours_come_from_the_cameras_matrix()
    {
        var development = MlvDevelopment.Read(Film(0.5));
        Assert.Equal(Black / 16384.0, development.Black, 6);
        Assert.Equal(White / 16384.0, development.White, 6);

        var (gains, matrix) = development.Colours();
        Assert.Equal([2.251, 1, 1.418], gains.Select(gain => Math.Round(gain, 3)));
        for (var row = 0; row < 3; row++)
            Assert.Equal(1, matrix[row * 3] + matrix[row * 3 + 1] + matrix[row * 3 + 2], 6);
    }

    [Fact]
    public void A_compressed_film_is_already_stretched_from_black_to_white()
    {
        var development = MlvDevelopment.Read(Film(0.5, videoClass: 0x21));
        Assert.Equal((0, 1), (development.Black, development.White));
    }

    [Fact]
    public void A_film_without_a_matrix_keeps_the_sensors_colours()
    {
        var development = MlvDevelopment.Read(Film(0.5, matrix: new int[9]));
        Assert.Null(development.CameraMatrix);
        Assert.Equal([1, 1, 1], development.Colours().Gains);
    }

    [Fact]
    public void A_damaged_file_is_refused()
    {
        var path = Path.Combine(fx.NewFolder(), "broken.mlv");
        foreach (var content in new[] { [], "MLVI"u8.ToArray(), new byte[400], File.ReadAllBytes(Film(0.5))[..120] })
        {
            File.WriteAllBytes(path, content);
            Assert.Throws<InvalidDataException>(() => MlvDevelopment.Read(path));
        }
        // White at or under black.
        Assert.Throws<InvalidDataException>(() => MlvDevelopment.Read(Film(0.5, white: Black)));
    }

    /// <summary>A grey scene stays grey, as bright as BT.709 has it, in a video and in pictures of its frames.</summary>
    [Theory]
    [InlineData("mp4", 0.18)]
    [InlineData("mp4", 0.6)]
    [InlineData("nut", 0.18)]
    [InlineData("gif", 0.18)]
    [InlineData("png", 0.18)]
    public async Task A_grey_scene_turns_out_grey(string target, double light)
    {
        var film = Film(light);
        Assert.SkipUnless(new FfmpegConverter().GetStatus().IsAvailable, "FFmpeg isn't installed.");

        var colour = await PixelAsync(film, target);
        var expected = 255 * (1.099 * Math.Pow(light, 0.45) - 0.099);
        Assert.All(colour, value => Assert.InRange(value, expected - 6, expected + 6));
    }

    /// <summary>
    /// A strong orange: a wrong or missing note of which colours the video has would shift it, and grey wouldn't show it.
    /// </summary>
    [Theory]
    [InlineData("mp4")]
    [InlineData("mkv")]
    [InlineData("gif")]
    [InlineData("png")]
    public async Task A_colour_keeps_its_hue(string target)
    {
        Assert.SkipUnless(new FfmpegConverter().GetStatus().IsAvailable, "FFmpeg isn't installed.");
        double[] sensor = [0.25, 0.2, 0.05];
        var film = Film(1, sensor: sensor);
        var (gains, matrix) = MlvDevelopment.Read(film).Colours();
        double[] linear = [.. Enumerable.Range(0, 3).Select(row => Enumerable.Range(0, 3).Sum(k => matrix[row * 3 + k] * gains[k] * sensor[k]))];

        var picture = await PixelAsync(film, target);

        for (var i = 0; i < 3; i++)
        {
            var expected = linear[i] < 0.018 ? 255 * 4.5 * linear[i] : 255 * (1.099 * Math.Pow(linear[i], 0.45) - 0.099);
            Assert.InRange(picture[i], expected - 9, expected + 9);
        }
    }

    [Fact]
    public async Task A_film_without_sound_makes_no_sound_file()
    {
        Assert.SkipUnless(new FfmpegConverter().GetStatus().IsAvailable, "FFmpeg isn't installed.");
        var job = await fx.ConvertAsync([Film(0.5)], new Preset { TargetFormat = "mp3" });
        Assert.Equal("error.no_audio", Assert.Single(job.Files).ErrorKey);
    }

    [Theory]
    [InlineData("mp4")]
    [InlineData("wav")]
    public async Task The_sound_lasts_as_long_as_the_film(string target)
    {
        var tools = FfmpegConverter.Locate();
        Assert.SkipWhen(tools is null, "FFmpeg isn't installed.");

        var job = await fx.ConvertAsync([Film(0.5, sound: true)], new Preset { TargetFormat = target });

        Assert.Equal(JobState.Completed, job.State);
        // The track's own length, which its pieces' times make: all samples can be there and still be out of step.
        var length = await ProcessRunner.RunAsync(tools!.Value.Ffprobe,
            ["-v", "error", "-select_streams", "a:0", "-show_entries", "stream=duration", "-of", "csv=p=0", job.Outputs.First()],
            TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        Assert.InRange(double.Parse(length.StandardOutput.Trim(), CultureInfo.InvariantCulture), 0.11, 0.17);
    }

    [Fact]
    public void The_clip_window_is_not_offered() => Assert.False(ClipTool.CanCut("mlv", new RoutePlanner(fx.Catalog.All)));

    [Fact]
    public void Ffmpeg_gets_no_undeveloped_film() =>
        Assert.Throws<ConversionRefusedException>(() => MediaInput.For(Film(0.5)));

    /// <summary>Converts the film and reads the middle of its first picture.</summary>
    private async Task<double[]> PixelAsync(string film, string target)
    {
        var job = await fx.ConvertAsync([film], new Preset { TargetFormat = target });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey}: {f.ErrorDetail}")));
        var output = job.Outputs.First();
        if (target is "mp4" or "mkv" or "nut")
        {
            job = await fx.ConvertAsync([output], new Preset { TargetFormat = "png" });
            Assert.Equal(JobState.Completed, job.State);
            output = job.Outputs.First();
        }
        using var picture = new MagickImage(output);
        Assert.Equal((Width, Height), ((int)picture.Width, (int)picture.Height));
        var pixel = picture.GetPixels().GetPixel(Width / 2, Height / 2).ToColor()!;
        return [pixel.R, pixel.G, pixel.B];
    }

    /// <summary>Three frames of a scene that sends back <paramref name="light"/> of the light, grey in daylight, or the sensor's own <paramref name="sensor"/>.</summary>
    private string Film(double light, int videoClass = 1, int[]? matrix = null, int white = White, double[]? sensor = null, bool sound = false)
    {
        // What this sensor sees of grey daylight: less red and blue than green.
        double[] seen = sensor ?? [1 / 2.2513, 1, 1 / 1.4181];
        var bits = new System.Collections.BitArray(Width * Height * 14);
        for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
            {
                var value = Black + (int)Math.Round(light * seen[y % 2 + x % 2] * (White - Black));
                for (var bit = 0; bit < 14; bit++)
                    bits[(y * Width + x) * 14 + bit] = (value >> (13 - bit) & 1) != 0;
            }
        // The first bit is the highest of a 16-bit little-endian word.
        var frame = new byte[bits.Length / 8];
        for (var i = 0; i < bits.Length; i++)
            if (bits[i])
                frame[i / 8 ^ 1] |= (byte)(0x80 >> (i % 8));

        using var film = new MemoryStream();
        Block("MLVI", 36, data =>
        {
            "v2.0"u8.CopyTo(data);
            Int(data, 8, 1);
            BinaryPrimitives.WriteUInt16LittleEndian(data[24..], (ushort)videoClass);
            BinaryPrimitives.WriteUInt16LittleEndian(data[26..], (ushort)(sound ? 1 : 0));
        }, hasTime: false);
        Block("RAWI", 164, data =>
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data, Width);
            BinaryPrimitives.WriteUInt16LittleEndian(data[2..], Height);
            foreach (var (at, value) in new[] { (4, 1), (12, Height), (16, Width), (20, Width * 14 / 8), (24, frame.Length), (28, 14), (32, Black), (36, white), (80, 0x02010100) })
                Int(data, at, value);
            for (var i = 0; i < 9; i++)
            {
                Int(data, 88 + 8 * i, (matrix ?? Canon)[i]);
                Int(data, 92 + 8 * i, 10000);
            }
        });
        // 16-bit mono sound at 48 kHz, 1920 samples a frame.
        if (sound)
            Block("WAVI", 16, data =>
            {
                Int(data, 0, 1 | 1 << 16);
                Int(data, 4, 48000);
                Int(data, 8, 96000);
                Int(data, 12, 2 | 16 << 16);
            });
        for (var i = 0; i < 3; i++)
        {
            if (sound)
                Block("AUDF", 8 + 3840, data => Int(data, 0, i), i * 40000);
            Block("VIDF", 16 + frame.Length, data =>
            {
                Int(data, 0, i);
                frame.CopyTo(data[16..]);
            }, i * 40000);
        }
        var path = Path.Combine(fx.NewFolder(), "M19-0333.MLV");
        File.WriteAllBytes(path, film.ToArray());
        return path;

        void Block(string type, int size, Fill fill, long time = 0, bool hasTime = true)
        {
            // MLVI alone has no time: its text starts there.
            var block = new byte[hasTime ? 16 + size : 52];
            System.Text.Encoding.ASCII.GetBytes(type).CopyTo(block, 0);
            Int(block, 4, block.Length);
            if (hasTime)
                BinaryPrimitives.WriteInt64LittleEndian(block.AsSpan(8), time);
            fill(block.AsSpan(hasTime ? 16 : 8));
            if (!hasTime)
            {
                Int(block, 36, 3); // frames
                Int(block, 40, sound ? 3 : 0); // pieces of sound
                Int(block, 44, 25); // a second
                Int(block, 48, 1);
            }
            film.Write(block);
        }

        static void Int(Span<byte> data, int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(data[at..], value);
    }

    private delegate void Fill(Span<byte> data);
}
