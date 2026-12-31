// Videos of astronomy cameras (.ser, #2057): the Moon and planets, recorded without compression through a telescope.
// FFmpeg reads the pictures, but takes 10, 12 or 14-bit ones for 16-bit, which leaves them nearly black, and plays
// everything at 25 pictures a second though the file has each picture's time. Both are put right here.

using System.Buffers.Binary;
using System.Globalization;

namespace Filee.Engines.Media;

/// <param name="Depth">Bits of each dot, 1 … 16.</param>
/// <param name="Frames">The number of pictures the file says it has.</param>
/// <param name="FramesPerSecond">The speed it was recorded at, or FFmpeg's 25 when the file doesn't tell.</param>
internal sealed record SerVideo(int Depth, int Frames, double FramesPerSecond)
{
    private const int HeaderSize = 178;

    public TimeSpan Duration => TimeSpan.FromSeconds(Frames / FramesPerSecond);

    /// <exception cref="InvalidDataException">The file is no SER video, or its header makes no sense.</exception>
    public static SerVideo Read(string path)
    {
        using var file = File.OpenRead(path);
        var header = new byte[HeaderSize];
        if (file.ReadAtLeast(header, HeaderSize, throwOnEndOfStream: false) < HeaderSize || !header.AsSpan().StartsWith("LUCAM-RECORDER"u8))
            throw new InvalidDataException("This is not a SER video.");
        int At(int offset) => BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(offset));
        var (colour, width, height, depth, frames) = (At(18), At(26), At(30), At(34), At(38));
        if (width <= 0 || height <= 0 || depth is < 1 or > 16 || frames <= 0)
            throw new InvalidDataException("This SER video is damaged.");

        // The pictures' times follow the last picture, 8 bytes each, in steps of 100 ns. Not every program writes them.
        var speed = 25.0;
        var times = HeaderSize + (Int128)width * height * (colour >= 100 ? 3 : 1) * (depth > 8 ? 2 : 1) * frames;
        if (frames > 1 && times + 8L * frames <= file.Length)
        {
            var recorded = (frames - 1) * (double)TimeSpan.TicksPerSecond / (TimeAt((long)times + 8L * (frames - 1)) - TimeAt((long)times));
            // shortcut: slower than a picture a second (long exposures) plays at 25, as a time lapse would.
            if (recorded is >= 1 and <= 1000)
                speed = recorded;
        }
        return new SerVideo(depth, frames, speed);

        long TimeAt(long offset)
        {
            var time = new byte[8];
            file.Position = offset;
            file.ReadExactly(time);
            return BinaryPrimitives.ReadInt64LittleEndian(time);
        }
    }

    /// <summary>What FFmpeg needs before "-i".</summary>
    public string[] InputArguments => ["-framerate", FramesPerSecond.ToString("0.###", CultureInfo.InvariantCulture)];

    /// <summary>The filter that makes ordinary 10-bit BT.709 video of the pictures, as bright as they were recorded.</summary>
    public string Filter()
    {
        // FFmpeg makes black pictures of 8-bit colour dots on the way to 16 bits, and by way of 8 bits of deeper ones
        // on the way to planar RGB.
        var level = $"clip(val*{1 << (16 - Math.Max(Depth, 8))},0,65535)";
        var rgb = Depth <= 8 ? "format=rgb24" : $"format=rgb48le,format=gbrp16le,lutrgb=r='{level}':g='{level}':b='{level}'";
        return $"{rgb},scale=out_color_matrix=bt709:out_range=tv,format=yuv422p10le,"
            + "setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709";
    }
}
