// AI background removal with BRIA RMBG-1.4 running locally through ONNX Runtime (Fase 3, Juanvert).
// The model file is a separate, opt-in download owned by RmbgModel in Filee.Core; this converter only
// reads the file at the path RmbgModel provides and never touches the network. Without the model it
// reports itself unavailable and refuses with a clear "download it first" reason instead of crashing.
//
// Preprocessing and postprocessing follow the proven reference run
// (workspace/filee-personal/rmbg-test/test_rmbg.py) exactly: RGB, resize to 1024x1024 bilinear ignoring
// aspect ratio, float / 255, (x - 0.5) / 1.0, NCHW tensor [1,3,1024,1024], CPU execution provider,
// mask = output[0][0], min-max normalisation (mask - min) / (max - min + 1e-8), mask resized back to
// the original size bilinear, used as the alpha channel, saved as a transparent PNG at the original
// resolution. The input file is only read, never modified.
//
// Inference takes roughly 10-20 s on Juan's 2-core i3, so: one inference at a time in the whole app
// (a static gate, on top of MaxParallelism = 1, so a batch queues serially and 8 GB of RAM stays
// safe), the ONNX session is created once and reused, intra-op threads are capped for that CPU, and
// cancellation is honoured before and after the (itself uncancellable) inference call.

using Filee.Core.Ai;
using Filee.Core.Conversion;
using Filee.Engines.Magick;
using ImageMagick;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Filee.Engines.Ai;

/// <summary>
/// Removes the background of a photo with the RMBG-1.4 segmentation model and writes a transparent PNG
/// at the original resolution. Unlike the plain colour-to-alpha mode
/// (<see cref="BackgroundRemover"/>), this handles people, hair and busy scenes.
/// </summary>
public sealed class RmbgConverter : IConverter
{
    /// <summary>The square input side the model was trained and proven with; the picture is stretched to it.</summary>
    private const int ModelSide = 1024;

    /// <summary>Still-picture formats read through ImageMagick (HEIC included: it is in ImageEncoder.Readable).</summary>
    private static readonly string[] Sources = ["png", "jpg", "webp", "bmp", "heic", "tiff", "avif", "tga"];

    /// <summary>One inference at a time, across every instance of this converter in the app.</summary>
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Guards <see cref="_session"/> and the stamp of the model file it was built from.</summary>
    private static readonly Lock SessionLock = new();

    private static InferenceSession? _session;
    private static string? _sessionModelPath;
    private static long _sessionModelLength;
    private static DateTime _sessionModelWrittenUtc;

    private readonly ILogger? _logger;

    /// <param name="logger">Records model loading and inference failures.</param>
    public RmbgConverter(ILogger? logger = null) => _logger = logger;

    public string Id => RmbgModel.ConverterId;
    public string DisplayName => "RMBG-1.4 (AI)";

    /// <summary>Serial: the static gate admits one inference at a time, however many jobs queue up.</summary>
    public int MaxParallelism => 1;

    // RemoveBackgroundAi on every edge (agen 1's routing contract): ordinary planning skips these edges,
    // so a plain picture-to-PNG conversion never becomes an AI cut-out by itself; only a preset with
    // ImageOptions.RemoveBackgroundAi ("remove-background-ai") asks RoutePlanner for them. DirectOnly,
    // like the Fase 2 Word edges: this must never become a hop in another route either (a PDF page
    // rendered to PNG must not have its background removed on the way to somewhere else). The cost is
    // deliberately far above ImageMagick's 10 as a second guard.
    public IReadOnlyList<ConversionEdge> Edges { get; } =
        [.. Sources.Select(source => new ConversionEdge(source, "png", Cost: 100, DirectOnly: true,
            RemoveBackgroundAi: true))];

    public EngineStatus GetStatus()
    {
        // Cheap on purpose: the model file is checked, never loaded (176 MB) just to answer this.
        var modelPath = RmbgModel.ModelPath;
        if (!IsModelReady(modelPath))
            return EngineStatus.Unavailable("engine.reason.rmbg_model_missing",
                "RMBG-1.4 model is not downloaded yet. Download it first, then try again.");
        return EngineStatus.Available(modelPath, "RMBG-1.4");
    }

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var from = step.From.ToLowerInvariant();
        if (!Sources.Contains(from) || !string.Equals(step.To, "png", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException(
                $"AI background removal converts {string.Join(", ", Sources).ToUpperInvariant()} to PNG, not {step.From} to {step.To}.");

        var modelPath = RmbgModel.ModelPath;
        if (!IsModelReady(modelPath))
            throw ModelMissing();

        progress?.Report(0.05);

        // Queue for the one inference slot before decoding anything, so a waiting batch holds no decoded
        // pictures in memory; waiting honours cancellation, so a cancelled job never starts inference.
        await Gate.WaitAsync(cancellationToken);
        try
        {
            progress?.Report(0.1);
            // No cancellation token on Task.Run: once inference starts it runs to completion (the ONNX
            // call cannot be interrupted), and the gate must stay held until it truly finishes, or a
            // second inference would start alongside it. The work itself checks the token before and
            // after inference and throws there.
            return await Task.Run(() => Convert(step, from, modelPath, progress, cancellationToken));
        }
        finally
        {
            Gate.Release();
        }
    }

    private IReadOnlyList<string> Convert(ConversionStep step, string from, string modelPath,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // The model may have been deleted while this job queued behind another inference.
        if (!IsModelReady(modelPath))
            throw ModelMissing();

        // Allocate before the expensive inference: a skipped output (existing file + "skip" policy)
        // must not cost 10-20 s of CPU first.
        var outputPath = step.Output.Allocate("png");
        if (outputPath is null)
            return [];

        using var images = ImageReader.Read(step.InputPath, from, step.Preset, cancellationToken);
        if (images.Count == 0)
            throw new InvalidDataException($"No picture could be read from {Path.GetFileName(step.InputPath)}.");
        if (images.Count > 1)
        {
            // An animation or a multi-page file: the model segments one still picture, the first frame.
            _logger?.LogInformation(
                "AI background removal uses the first of {FrameCount} frames in {From} input.", images.Count, from);
            step.Notice?.Invoke("notice.rmbg_first_frame");
        }

        using var image = images[0].Clone();
        // A phone photo turns the way it looks, not the way its pixels are stored (as in
        // ImageEncoder.ApplyOptions); the output keeps that oriented size.
        image.AutoOrient();
        if (image.ColorSpace is not (ColorSpace.sRGB or ColorSpace.RGB))
            image.ColorSpace = ColorSpace.sRGB;
        image.Depth = 8;
        var width = (int)image.Width;
        var height = (int)image.Height;
        if (width < 1 || height < 1)
            throw new InvalidDataException($"The picture in {Path.GetFileName(step.InputPath)} has no pixels.");
        // The cut-out is held as one RGBA array; past this the arrays alone would endanger 8 GB of RAM.
        if ((long)width * height > 80_000_000)
            throw new ConversionRefusedException("error.rmbg_image_too_large",
                $"AI background removal takes pictures up to 80 megapixels; this one is {width}x{height}.");

        progress?.Report(0.2);
        var tensor = Preprocess(image);
        progress?.Report(0.35);

        cancellationToken.ThrowIfCancellationRequested();
        var mask = Infer(modelPath, tensor);
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(0.85);

        var alpha = MaskToAlpha(mask, width, height);
        var rgba = PixelBytes.Read(image, PixelMapping.RGBA)
            ?? throw new InvalidDataException($"The pixels of {Path.GetFileName(step.InputPath)} could not be read.");
        // The mask replaces the alpha channel outright, exactly as the reference run's putalpha does;
        // the RGB under it stays the original picture's.
        for (var i = 0; i < alpha.Length; i++)
            rgba[i * 4 + 3] = alpha[i];

        image.Alpha(AlphaAction.Set);
        image.ImportPixels(rgba, new PixelImportSettings((uint)width, (uint)height, StorageType.Char, PixelMapping.RGBA));
        // No EXIF or thumbnail survives into the cut-out: the orientation is baked in above, and a stale
        // thumbnail would still show the picture with its background.
        image.Strip();
        image.Write(outputPath, MagickFormat.Png);
        progress?.Report(1);
        return [outputPath];
    }

    /// <summary>
    /// The reference preprocessing: RGB, stretched to 1024x1024 with a bilinear (triangle) filter, then
    /// float / 255 and (x - 0.5) / 1.0 into an NCHW tensor.
    /// </summary>
    private static DenseTensor<float> Preprocess(IMagickImage<byte> image)
    {
        using var resized = image.Clone();
        // Triangle is ImageMagick's bilinear filter (the same mapping ImageEncoder.Filter uses).
        resized.FilterType = FilterType.Triangle;
        resized.Resize(new MagickGeometry((uint)ModelSide, (uint)ModelSide) { IgnoreAspectRatio = true });

        var rgb = PixelBytes.Read(resized, PixelMapping.RGB)
            ?? throw new InvalidDataException("The resized picture's pixels could not be read.");
        if (rgb.Length < ModelSide * ModelSide * 3)
            throw new InvalidDataException("The resized picture is smaller than the model input.");

        var tensor = new DenseTensor<float>(new[] { 1, 3, ModelSide, ModelSide });
        var values = tensor.Buffer.Span;
        var plane = ModelSide * ModelSide;
        for (var i = 0; i < plane; i++)
        {
            var o = i * 3;
            values[i] = rgb[o] / 255f - 0.5f;
            values[plane + i] = rgb[o + 1] / 255f - 0.5f;
            values[2 * plane + i] = rgb[o + 2] / 255f - 0.5f;
        }
        return tensor;
    }

    /// <summary>Runs the model once and returns the raw 1024x1024 mask plane (output[0][0]).</summary>
    private float[] Infer(string modelPath, DenseTensor<float> tensor)
    {
        var session = Session(modelPath);
        var inputName = session.InputMetadata.Keys.FirstOrDefault()
            ?? throw new InvalidDataException("The RMBG-1.4 model declares no input; download it again.");
        try
        {
            using var results = session.Run([NamedOnnxValue.CreateFromTensor(inputName, tensor)]);
            var output = results[0].AsTensor<float>();
            var dimensions = output.Dimensions.ToArray();
            if (dimensions.Length < 2
                || dimensions[^2] != ModelSide
                || dimensions[^1] != ModelSide)
                throw new InvalidDataException(
                    $"The RMBG-1.4 model returned a {string.Join("x", dimensions)} mask instead of {ModelSide}x{ModelSide}; download it again.");

            var mask = new float[ModelSide * ModelSide];
            // output[0][0] for the usual [1,1,1024,1024]; the last two dimensions are the plane either way,
            // and any leading dimensions are 1 in this model, so the plane starts at the buffer's start.
            if (output is DenseTensor<float> dense)
            {
                dense.Buffer.Span[..mask.Length].CopyTo(mask);
            }
            else
            {
                var leading = new int[dimensions.Length];
                for (var y = 0; y < ModelSide; y++)
                {
                    leading[^2] = y;
                    for (var x = 0; x < ModelSide; x++)
                    {
                        leading[^1] = x;
                        mask[y * ModelSide + x] = output[leading];
                    }
                }
            }
            return mask;
        }
        catch (OnnxRuntimeException ex)
        {
            _logger?.LogError(ex, "RMBG-1.4 inference failed.");
            throw new ConversionRefusedException("error.rmbg_inference_failed",
                "AI background removal failed in the model. Try again, or download the model again if it keeps failing.");
        }
    }

    /// <summary>
    /// Min-max normalisation ((mask - min) / (max - min + 1e-8), as in the reference run), then a
    /// bilinear resize of the mask back to the picture's own size, as alpha bytes.
    /// </summary>
    private static byte[] MaskToAlpha(float[] mask, int width, int height)
    {
        var min = float.MaxValue;
        var max = float.MinValue;
        foreach (var value in mask)
        {
            if (value < min)
                min = value;
            if (value > max)
                max = value;
        }
        var range = max - min + 1e-8f;

        var alpha = new byte[width * height];
        var scaleX = (double)ModelSide / width;
        var scaleY = (double)ModelSide / height;
        for (var y = 0; y < height; y++)
        {
            // Centre-aligned sampling, as PIL's resize does: the middle of an output pixel maps into
            // the mask, then the four neighbours around that point are blended.
            var sourceY = Math.Clamp((y + 0.5) * scaleY - 0.5, 0, ModelSide - 1);
            var y0 = (int)sourceY;
            var y1 = Math.Min(y0 + 1, ModelSide - 1);
            var ty = (float)(sourceY - y0);
            for (var x = 0; x < width; x++)
            {
                var sourceX = Math.Clamp((x + 0.5) * scaleX - 0.5, 0, ModelSide - 1);
                var x0 = (int)sourceX;
                var x1 = Math.Min(x0 + 1, ModelSide - 1);
                var tx = (float)(sourceX - x0);

                var top = mask[y0 * ModelSide + x0] * (1 - tx) + mask[y0 * ModelSide + x1] * tx;
                var bottom = mask[y1 * ModelSide + x0] * (1 - tx) + mask[y1 * ModelSide + x1] * tx;
                var value = (top * (1 - ty) + bottom * ty - min) / range;
                alpha[y * width + x] = (byte)Math.Clamp(Math.Round(value * 255f), 0, 255);
            }
        }
        return alpha;
    }

    /// <summary>
    /// The one shared session, built lazily on first use and rebuilt only when the model file itself
    /// changed (a re-download). Loading 176 MB per picture would dwarf the inference; keeping it also
    /// keeps its memory resident, which is why inference is serial.
    /// </summary>
    private InferenceSession Session(string modelPath)
    {
        if (!IsModelReady(modelPath))
            throw ModelMissing();
        var info = new FileInfo(modelPath);
        lock (SessionLock)
        {
            if (_session is not null
                && string.Equals(_sessionModelPath, modelPath, StringComparison.OrdinalIgnoreCase)
                && _sessionModelLength == info.Length
                && _sessionModelWrittenUtc == info.LastWriteTimeUtc)
                return _session;

            _session?.Dispose();
            _session = null;
            try
            {
                using var options = new SessionOptions
                {
                    // Juan's laptop is a 2-core i3: two intra-op threads use both cores without the
                    // contention (and heat) of one thread per logical processor; inter-op stays serial.
                    IntraOpNumThreads = 2,
                    InterOpNumThreads = 1,
                    ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                    GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                };
                options.AppendExecutionProvider_CPU();
                _session = new InferenceSession(modelPath, options);
            }
            catch (Exception ex) when (ex is OnnxRuntimeException or IOException or UnauthorizedAccessException)
            {
                _logger?.LogError(ex, "The RMBG-1.4 model at {ModelPath} could not be loaded.", modelPath);
                throw new ConversionRefusedException("error.rmbg_model_invalid",
                    "The downloaded RMBG-1.4 model could not be loaded. Download it again, then try again.");
            }
            _sessionModelPath = modelPath;
            _sessionModelLength = info.Length;
            _sessionModelWrittenUtc = info.LastWriteTimeUtc;
            return _session;
        }
    }

    /// <summary>True when the pinned model file is present in full at <paramref name="modelPath"/>.</summary>
    private static bool IsModelReady(string? modelPath)
    {
        if (string.IsNullOrWhiteSpace(modelPath))
            return false;
        var info = new FileInfo(modelPath);
        return info.Exists && info.Length == RmbgModel.ExpectedSizeBytes;
    }

    private static ConversionRefusedException ModelMissing() =>
        new("error.rmbg_model_missing",
            "The RMBG-1.4 AI model is not downloaded yet. Download it first, then try again.");
}
