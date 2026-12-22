// Execution engine for offline image upscaling using Real-ESRGAN / NCNN.

using System.Globalization;
using System.Text.RegularExpressions;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;
using Filee.Engines.Magick;
using ImageMagick;
using Microsoft.Extensions.Logging;

namespace Filee.Engines.Upscale;

public sealed partial class UpscalerEngine(ILogger? logger = null)
{
    private static readonly TimeSpan StallTimeout = TimeSpan.FromMinutes(5);
    internal const int MaxFrames = 300;

    /// <summary>Finds the ExifTool asked for a camera RAW's EXIF (#1545) when Filee finds none; tests swap it.</summary>
    internal Func<string?> LocateExifTool { get; init; } = Metadata.RawExif.Locate;

    [GeneratedRegex(@"^(\d+(?:\.\d+)?)\s*%", RegexOptions.Compiled)]
    private static partial Regex PercentageRegex();

    public async Task<IReadOnlyList<string>> UpscaleAsync(
        string inputPath,
        string outputPath,
        string fromFormat,
        string toFormat,
        string modelId,
        int scale,
        int tileSize,
        string workDirectory,
        Preset preset,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default) =>
        await UpscaleAsync(
            inputPath,
            new SingleFileOutput(outputPath),
            fromFormat,
            toFormat,
            modelId,
            scale,
            tileSize,
            workDirectory,
            preset,
            progress,
            cancellationToken);

    public async Task<IReadOnlyList<string>> UpscaleAsync(
        string inputPath,
        IOutputAllocator output,
        string fromFormat,
        string toFormat,
        string modelId,
        int scale,
        int tileSize,
        string workDirectory,
        Preset preset,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default,
        Action<string>? notice = null)
    {
        var executable = UpscalerConverter.LocateExecutable()
            ?? throw new ConversionRefusedException("error.upscale_needs_engine");

        string modelFolder;
        UpscaleModel model;
        if (UpscaleModels.Find(modelId) is null)
        {
            // A custom model (#1869): checked against its recorded SHA-256, never downloaded.
            model = UpscaleModels.FindCustom(modelId) ?? throw new ConversionRefusedException("error.upscale_model_missing", modelId);
            modelFolder = UpscaleModels.VerifyCustom(model);
        }
        else
        {
            modelFolder = await UpscaleModels.EnsureAsync(modelId, progress: null, cancellationToken);
            model = UpscaleModels.Find(modelId)!;
        }

        Directory.CreateDirectory(workDirectory);

        var from = ReadFormat(fromFormat, inputPath);
        using var images = await ReadAsync(inputPath, from, toFormat, preset, notice, cancellationToken);
        var animation = ImageEncoder.KeepsAnimation(from, toFormat);
        var frames = ImageEncoder.SelectFrames(images, from, toFormat);
        if (frames.Count == 0)
            throw new InvalidOperationException("No image frames found to upscale.");

        if (frames.Count > MaxFrames)
        {
            throw new ConversionRefusedException(
                "error.upscale_too_many_frames",
                string.Create(CultureInfo.InvariantCulture, $"{frames.Count:N0} > {MaxFrames:N0}"));
        }

        var upscaledFrames = new List<IMagickImage<byte>>();
        try
        {
            for (var frameIndex = 0; frameIndex < frames.Count; frameIndex++)
            {
                var frame = frames[frameIndex];
                var tempInput = Path.Combine(workDirectory, $"upscale-in-{frameIndex}-{Guid.NewGuid():N}.png");
                var tempOutput = Path.Combine(workDirectory, $"upscale-out-{frameIndex}-{Guid.NewGuid():N}.png");

                try
                {
                    var (exif, icc) = PrepareFrame(frame, tempInput);

                    var arguments = Arguments(tempInput, tempOutput, modelFolder, model.Id, scale, tileSize, model.Scale);

                    void ParseProgress(string line)
                    {
                        if (string.IsNullOrWhiteSpace(line)) return;
                        var match = PercentageRegex().Match(line.Trim());
                        if (match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
                        {
                            var totalPct = (frameIndex + Math.Clamp(pct / 100.0, 0.0, 1.0)) / frames.Count;
                            progress?.Report(Math.Clamp(totalPct, 0.0, 1.0));
                        }
                    }

                    var result = await ProcessRunner.RunAsync(
                        executable,
                        arguments,
                        Timeout.InfiniteTimeSpan,
                        cancellationToken,
                        workingDirectory: workDirectory,
                        onOutput: ParseProgress,
                        stallTimeout: StallTimeout);

                    AppLocalRuntime.ThrowIfMissing(executable, result.ExitCode);

                    if (IsVulkanRefusal(result.ExitCode, result.StandardError))
                        throw new ConversionRefusedException("error.upscale_needs_vulkan");

                    if (IsOutOfGraphicsMemory(result.ExitCode, result.StandardError))
                    {
                        logger?.LogWarning(
                            "Upscaling ran out of graphics memory (exit code {ExitCode}, tile {TileSize}):\n{StandardError}",
                            result.ExitCode,
                            UpscaleOptions.EffectiveTileSize(tileSize),
                            result.StandardError);
                        throw OutOfGraphicsMemoryRefusal(tileSize);
                    }

                    if (result.ExitCode != 0 || !File.Exists(tempOutput))
                    {
                        throw new InvalidOperationException(
                            $"Upscaling failed (exit code {result.ExitCode}):\n{result.StandardError}");
                    }

                    var upscaled = new MagickImage(tempOutput);
                    upscaledFrames.Add(upscaled);
                    if (animation)
                    {
                        upscaled.AnimationDelay = frame.AnimationDelay;
                        upscaled.GifDisposeMethod = frame.GifDisposeMethod;
                        upscaled.AnimationIterations = frame.AnimationIterations;
                    }
                    FinishImage(upscaled, preset, toFormat, exif, icc);
                }
                finally
                {
                    TryDelete(tempInput);
                    TryDelete(tempOutput);
                }
            }

            progress?.Report(1.0);

            return ImageEncoder.Write(upscaledFrames, toFormat, output, preset.Image, inputPath, animation);
        }
        finally
        {
            foreach (var f in upscaledFrames)
                f.Dispose();
        }
    }

    /// <summary>
    /// Builds the argument list for <c>upscayl-bin</c>. Passes <c>-t</c> only when <paramref name="tileSize"/> resolves
    /// to a supported positive tile size, leaving the command line unchanged for automatic sizing (<c>0</c>), and
    /// <c>-z</c> only for a model that doesn't upscale 4 times (upscayl-bin's default), such as a custom 2× one.
    /// </summary>
    internal static List<string> Arguments(
        string inputPath,
        string outputPath,
        string modelFolder,
        string modelId,
        int scale,
        int tileSize = 0,
        int modelScale = 4)
    {
        var scaleValue = Math.Clamp(scale, 2, 4);
        var arguments = new List<string>
        {
            "-i", inputPath,
            "-o", outputPath,
            "-m", modelFolder,
            "-n", modelId,
            "-s", scaleValue.ToString(CultureInfo.InvariantCulture),
            "-f", "png",
        };
        if (modelScale != 4)
        {
            arguments.Add("-z");
            arguments.Add(Math.Clamp(modelScale, 2, 4).ToString(CultureInfo.InvariantCulture));
        }
        var effectiveTile = UpscaleOptions.EffectiveTileSize(tileSize);
        if (effectiveTile > 0)
        {
            arguments.Add("-t");
            arguments.Add(effectiveTile.ToString(CultureInfo.InvariantCulture));
        }
        arguments.Add("-v");
        return arguments;
    }

    /// <summary>
    /// The format the frames are read as, as MagickImageConverter reads them: an animated PNG saved as .png is "apng",
    /// an AVIF image sequence "avis" (<see cref="AvifSequence"/>), so both keep their frames and timing.
    /// </summary>
    internal static string ReadFormat(string fromFormat, string inputPath) =>
        fromFormat == "png" && Apng.IsAnimated(inputPath) ? "apng" : AvifSequence.SourceFormat(fromFormat, inputPath);

    /// <summary>
    /// The picture to upscale, with a camera RAW's EXIF (#1545), kept through the upscale as a JPEG's is.
    /// </summary>
    internal Task<MagickImageCollection> ReadAsync(string inputPath, string from, string to, Preset preset, Action<string>? notice,
        CancellationToken cancellationToken) =>
        Metadata.RawExif.ReadImagesAsync(inputPath, from, to, preset, LocateExifTool, logger, notice, cancellationToken);

    internal static (IExifProfile? Exif, IColorProfile? Icc) PrepareFrame(IMagickImage<byte> frame, string tempInputPath)
    {
        frame.AutoOrient();
        var exif = frame.GetExifProfile();
        var icc = frame.GetColorProfile();
        if (exif is not null && exif.ThumbnailLength > 0)
            exif.RemoveThumbnail();

        frame.Write(tempInputPath, MagickFormat.Png);
        return (exif, icc);
    }

    internal static void FinishImage(
        IMagickImage<byte> upscaled,
        Preset preset,
        string toFormat,
        IExifProfile? exif,
        IColorProfile? icc)
    {
        if (preset.Image.KeepMetadata)
        {
            if (exif is not null)
                upscaled.SetProfile(exif);
            if (icc is not null && ColorSpaceMatches(icc, upscaled.ColorSpace))
                upscaled.SetProfile(icc);
        }
        else if (preset.Image.KeepColorProfile && icc is not null && ColorSpaceMatches(icc, upscaled.ColorSpace))
        {
            upscaled.SetProfile(icc);
        }

        ImageEncoder.ApplyOptions(upscaled, preset.Image, toFormat);
    }

    internal static bool ColorSpaceMatches(IColorProfile profile, ColorSpace colorSpace) =>
        (colorSpace is ColorSpace.sRGB or ColorSpace.RGB && profile.ColorSpace is ColorSpace.sRGB or ColorSpace.RGB)
        || profile.ColorSpace == colorSpace;

    internal static bool IsVulkanRefusal(int exitCode, string stderr)
    {
        if (exitCode == 0)
            return false;
        if (exitCode is -1 or 255)
            return true;
        return stderr.Contains("invalid gpu device", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("no gpu device", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("vulkan", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("vkCreateInstance", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("failed to create instance", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True when <c>upscayl-bin</c>'s stderr reports a Vulkan / ncnn memory allocation failure (such as
    /// <c>vkAllocateMemory failed -2</c>), regardless of exit code because ncnn may still exit 0 after writing a
    /// partial output.
    /// </summary>
    internal static bool IsOutOfGraphicsMemory(int exitCode, string stderr)
    {
        _ = exitCode;
        if (string.IsNullOrEmpty(stderr))
            return false;
        return stderr.Contains("vkAllocateMemory failed", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("VK_ERROR_OUT_OF_DEVICE_MEMORY", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("VK_ERROR_OUT_OF_HOST_MEMORY", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Builds the refusal for an out-of-graphics-memory failure: when tile sizing was automatic (<c>0</c> or
    /// unsupported), suggests setting a tile size; when a tile size was already chosen, names that tile size so the
    /// user picks a smaller one or a lighter model.
    /// </summary>
    internal static ConversionRefusedException OutOfGraphicsMemoryRefusal(int tileSize)
    {
        var effective = UpscaleOptions.EffectiveTileSize(tileSize);
        return effective > 0
            ? new ConversionRefusedException(
                "error.upscale_out_of_gpu_memory_tile",
                effective.ToString(CultureInfo.InvariantCulture))
            : new ConversionRefusedException("error.upscale_out_of_gpu_memory");
    }

    private static void TryDelete(string file)
    {
        try
        {
            if (File.Exists(file))
                File.Delete(file);
        }
        catch (IOException)
        {
        }
    }

    private sealed class SingleFileOutput(string path) : IOutputAllocator
    {
        private bool _allocated;

        public string? Allocate(string extension, string? suffix = null)
        {
            if (_allocated && suffix is not null)
            {
                var dir = Path.GetDirectoryName(path);
                var name = Path.GetFileNameWithoutExtension(path);
                return Path.Combine(dir ?? "", $"{name}{suffix}.{extension}");
            }
            _allocated = true;
            return path;
        }
    }
}
