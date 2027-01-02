// Renders a .tgs (Telegram animated sticker, #2224) frame by frame with Filee's own Lottie software renderer.
// Shape layers, groups, paths, fills, strokes, gradients, trim paths, transforms, keyframe easing, masks, track
// mattes, precomps and embedded images are drawn into premultiplied RGBA canvases and handed to ImageMagick.

using ImageMagick;

namespace Filee.Engines.Magick.Lottie;

internal static class LottieRenderer
{
    private const int MaxAssetBytes = 8 << 20;
    private const int MaxImageSide = 2048;
    private const int MaxRenderPixels = 4_194_304;

    /// <summary>Reads a .tgs into one ImageMagick image per frame, with exact frame delays.</summary>
    /// <exception cref="InvalidDataException">Malformed, oversized or unsupported .tgs.</exception>
    public static MagickImageCollection Read(string path, CancellationToken cancellationToken = default)
    {
        var composition = LottieParser.ReadFile(path, cancellationToken);
        Validate(composition);
        var assets = new AssetCache(path);
        assets.Load(composition);
        var frames = new MagickImageCollection();
        try
        {
            int count = composition.FrameCount;
            for (int i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                double frame = composition.InPoint + i;
                var canvas = new LottieCanvas(composition.Width, composition.Height);
                RenderLayers(canvas, composition.Layers, frame, LottieMatrix.Identity, composition, assets, 0, cancellationToken);
                var image = new MagickImage();
                try
                {
                    image.ReadPixels(canvas.ToStraightRgba(),
                        new PixelReadSettings((uint)composition.Width, (uint)composition.Height, StorageType.Char, PixelMapping.RGBA));
                    image.Page = new MagickGeometry(0, 0, (uint)composition.Width, (uint)composition.Height);
                    image.AnimationTicksPerSecond = 1000;
                    // Cumulative rounding keeps the exact duration (60 fps -> 17, 17, 16, ... ms = 3000 ms for 180 frames).
                    double upTo = Math.Round((i + 1) * 1000.0 / composition.FrameRate);
                    double before = Math.Round(i * 1000.0 / composition.FrameRate);
                    image.AnimationDelay = (uint)Math.Max(1, upTo - before);
                    image.AnimationIterations = 0;
                    image.GifDisposeMethod = GifDisposeMethod.Background;
                }
                catch
                {
                    image.Dispose();
                    throw;
                }
                frames.Add(image);
            }
            return frames;
        }
        catch
        {
            frames.Dispose();
            throw;
        }
    }

    private static void Validate(LottieComposition composition)
    {
        foreach (var layer in composition.Layers)
            ValidateLayer(layer);
        foreach (var asset in composition.Assets.Values.Where(a => a.Layers is not null))
            foreach (var layer in asset.Layers!)
                ValidateLayer(layer);
    }

    private static void ValidateLayer(LottieLayer layer)
    {
        if (layer.EffectName is { Length: > 0 })
            throw new InvalidDataException(
                $"This .tgs uses the Lottie effect '{layer.EffectName}' on '{layer.Name}', which Filee cannot render.");
        LottieEasing.CheckExpressions(layer.Expressions, layer.Name);
        AttachElastic(layer.Transform, layer.ElasticEffects);
        foreach (var shape in layer.Shapes)
            ValidateShape(shape, layer.ElasticEffects);
        foreach (var mask in layer.Masks)
            if (mask.Path.Expression is not null)
                LottieEasing.CheckExpressions([mask.Path.Expression], layer.Name);
    }

    private static void ValidateShape(LottieShape shape, Dictionary<string, double[]> elastic)
    {
        if (shape.Path?.Expression is not null)
            LottieEasing.CheckExpressions([shape.Path.Expression], shape.Name);
        if (shape.Transform is not null)
            AttachElastic(shape.Transform, elastic);
        foreach (var item in shape.Items)
            ValidateShape(item, elastic);
    }

    private static void AttachElastic(LottieTransform transform, Dictionary<string, double[]> effects)
    {
        foreach (var property in new[] { transform.Anchor, transform.Position, transform.Scale, transform.Rotation, transform.Opacity })
        {
            if (property?.Expression is not { Length: > 0 } expression)
                continue;
            LottieEasing.CheckExpressions([expression], "");
            if (LottieEasing.ElasticEffectName(expression) is { } name && effects.TryGetValue(name, out var values))
                property.Elastic = values;
        }
    }

    private static void RenderLayers(LottieCanvas canvas, List<LottieLayer> layers, double frame,
        LottieMatrix parentMatrix, LottieComposition composition, AssetCache assets, int depth,
        CancellationToken cancellationToken)
    {
        if (depth > LottieParser.MaxPrecompDepth)
            throw new InvalidDataException("The .tgs nests too many precompositions to render.");

        // Track matte pairs: a layer with tt > 0 uses the layer above it (or the one with ind == tp).
        var matteSources = new Dictionary<int, (int MatteMode, LottieLayer Matte)>();
        var consumed = new HashSet<int>();
        for (int i = 0; i < layers.Count; i++)
        {
            var target = layers[i];
            if (target.MatteMode is < 1 or > 4)
                continue;
            LottieLayer? matte = target.MatteParent > 0
                ? layers.FirstOrDefault(l => l.Index == target.MatteParent)
                : (i > 0 ? layers[i - 1] : null);
            if (matte is not null && !consumed.Contains(matte.Index))
            {
                consumed.Add(matte.Index);
                matteSources[target.Index] = (target.MatteMode, matte);
            }
        }

        // Lottie lists layers top first; paint bottom first.
        for (int i = layers.Count - 1; i >= 0; i--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var layer = layers[i];
            if (consumed.Contains(layer.Index))
                continue;
            LottieCanvas? matte = null;
            int matteMode = 0;
            if (matteSources.TryGetValue(layer.Index, out var pair))
            {
                (matteMode, var matteLayer) = pair;
                matte = new LottieCanvas(canvas.Width, canvas.Height);
                RenderSingleLayer(matte, matteLayer, frame, layers, parentMatrix, composition, assets, depth, cancellationToken);
            }
            RenderSingleLayer(canvas, layer, frame, layers, parentMatrix, composition, assets, depth, cancellationToken,
                matte, matteMode);
        }
    }

    private static void RenderSingleLayer(LottieCanvas canvas, LottieLayer layer, double frame,
        List<LottieLayer> siblings, LottieMatrix parentMatrix, LottieComposition composition, AssetCache assets, int depth,
        CancellationToken cancellationToken, LottieCanvas? matte = null, int matteMode = 0)
    {
        if (layer.Hidden)
            return;
        double localFrame = LayerFrame(layer, frame);
        if (localFrame < layer.InPoint || localFrame >= layer.OutPoint)
            return;

        var matrix = parentMatrix * LayerMatrix(layer, localFrame, siblings, frame, composition.FrameRate);
        double opacity = Math.Clamp(LottieEasing.Number(layer.Transform.Opacity, localFrame, 100) / 100, 0, 1);
        if (opacity <= 0)
            return;

        LottieCanvas? clip = matte is null ? null : MatteClip(matte, matteMode);
        bool isolated = layer.Masks.Count > 0 || layer.BlendMode != 0;
        LottieCanvas target = isolated ? new LottieCanvas(canvas.Width, canvas.Height) : canvas;

        switch (layer.Type)
        {
            case 4:
                RenderShapes(target, layer.Shapes, localFrame, matrix, opacity, layer.BlendMode, clip, assets, cancellationToken);
                break;
            case 3:
                break; // Null layer: transform only, used for parenting.
            case 0:
                RenderPrecomp(target, layer, localFrame, matrix, opacity, layer.BlendMode, clip, composition, assets,
                    depth + 1, cancellationToken);
                break;
            case 2:
                RenderImageLayer(target, layer, matrix, opacity, layer.BlendMode, clip, assets);
                break;
        }

        if (layer.Masks.Count > 0)
            target.ApplyAlpha(BuildMask(layer, localFrame, matrix, canvas.Width, canvas.Height));
        if (isolated)
            canvas.Composite(target, 1, layer.BlendMode);
    }

    private static LottieCanvas MatteClip(LottieCanvas matte, int mode)
    {
        if (mode is 3 or 4)
        {
            var luma = matte.ToLumaMask();
            if (mode == 4)
                InvertAlpha(luma);
            return luma;
        }
        if (mode == 2)
        {
            var inverted = new LottieCanvas(matte.Width, matte.Height);
            for (int i = 3; i < inverted.RawLength; i += 4)
                inverted.SetAlpha(i, (byte)(255 - matte.GetAlpha(i)));
            return inverted;
        }
        return matte;
    }

    private static LottieMatrix LayerMatrix(LottieLayer layer, double localFrame, List<LottieLayer> siblings, double frame,
        double frameRate)
    {
        var matrix = LottieMatrix.FromTransform(layer.Transform, localFrame, frameRate);
        if (layer.Parent <= 0)
            return matrix;
        var parent = siblings.FirstOrDefault(l => l.Index == layer.Parent);
        for (int depth = 0; parent is not null && depth < LottieParser.MaxPrecompDepth; depth++)
        {
            matrix = LottieMatrix.FromTransform(parent.Transform, frame, frameRate) * matrix;
            parent = parent.Parent > 0 ? siblings.FirstOrDefault(l => l.Index == parent.Parent) : null;
        }
        return matrix;
    }

    private static double LayerFrame(LottieLayer layer, double frame)
    {
        if (layer.TimeRemapFrame is not null)
            return LottieEasing.Number(layer.TimeRemapFrame, frame, 0) + layer.InPoint;
        return (frame - layer.StartTime) / (layer.TimeStretch > 0 ? layer.TimeStretch : 1) + layer.InPoint;
    }

    private static void RenderPrecomp(LottieCanvas canvas, LottieLayer layer, double frame, LottieMatrix matrix,
        double opacity, int blendMode, LottieCanvas? clip, LottieComposition composition, AssetCache assets, int depth,
        CancellationToken cancellationToken)
    {
        if (layer.RefId is null || !composition.Assets.TryGetValue(layer.RefId, out var asset) || asset.Layers is null)
            throw new InvalidDataException($"A precomp layer references missing asset '{layer.RefId}'.");
        int width = layer.Width > 0 ? layer.Width : (asset.Width > 0 ? asset.Width : composition.Width);
        int height = layer.Height > 0 ? layer.Height : (asset.Height > 0 ? asset.Height : composition.Height);
        // Precomp asset layers use their own coordinates; render them on the precomp's canvas and transform it below.
        if (width < 1 || height < 1 || width > LottieParser.MaxSide || height > LottieParser.MaxSide
            || (long)width * height > MaxRenderPixels)
            throw new InvalidDataException($"The precomp '{layer.Name}' is too large to render.");
        var inner = new LottieCanvas(width, height);
        RenderLayers(inner, asset.Layers, frame, LottieMatrix.Identity, composition, assets, depth, cancellationToken);
        canvas.DrawImage(inner.ToStraightRgba(), width, height, matrix, opacity, blendMode, clip);
    }

    private static void RenderImageLayer(LottieCanvas canvas, LottieLayer layer, LottieMatrix matrix,
        double opacity, int blendMode, LottieCanvas? clip, AssetCache assets)
    {
        if (layer.RefId is not { } id || !assets.TryGet(id, out var image))
            throw new InvalidDataException($"An image layer references missing asset '{layer.RefId}'.");
        canvas.DrawImage(image.Rgba, image.Width, image.Height, matrix, opacity, blendMode, clip);
    }

    private static void RenderShapes(LottieCanvas canvas, List<LottieShape> shapes, double frame, LottieMatrix matrix,
        double opacity, int blendMode, LottieCanvas? clip, AssetCache assets, CancellationToken cancellationToken) =>
        RenderGroup(canvas, shapes, frame, matrix, opacity, blendMode, clip, assets, cancellationToken);

    /// <summary>
    /// Walks a group's items back to front, applying trim modifiers to the group's paths and painting each style over
    /// them in that order. Nested groups inherit their parent's transform and opacity.
    /// </summary>
    private static void RenderGroup(LottieCanvas canvas, List<LottieShape> shapes, double frame, LottieMatrix matrix,
        double opacity, int blendMode, LottieCanvas? clip, AssetCache assets, CancellationToken cancellationToken)
    {
        var geometry = new List<LottieContour>();
        var styles = new List<LottieShape>();
        var trims = new List<LottieShape>();
        for (int i = shapes.Count - 1; i >= 0; i--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = shapes[i];
            if (item.Hidden || item.Type == "tr")
                continue;
            if (item.Type == "gr")
            {
                double groupOpacity = opacity * Math.Clamp(LottieEasing.Number(item.Transform?.Opacity, frame, 100) / 100, 0, 1);
                var groupMatrix = matrix * (item.Transform is null ? LottieMatrix.Identity : LottieMatrix.FromTransform(item.Transform, frame));
                RenderGroup(canvas, item.Items, frame, groupMatrix, groupOpacity, item.BlendMode != 0 ? item.BlendMode : blendMode,
                    clip, assets, cancellationToken);
                continue;
            }
            switch (item.Type)
            {
                case "sh":
                    if (item.Path is not null)
                        geometry.AddRange(LottieGeometry.Flatten(LottieEasing.Evaluate(item.Path, frame), matrix));
                    break;
                case "el":
                    var center = LottieEasing.Point(item.Center, frame);
                    var size = LottieEasing.Evaluate(item.Size ?? new LottieValue(), frame);
                    geometry.AddRange(LottieGeometry.Flatten(
                        LottieGeometry.Ellipse(center, new LottiePoint(Value(size, 0), Value(size, 1))), matrix));
                    break;
                case "rc":
                    var rcCenter = LottieEasing.Point(item.Center, frame);
                    var rcSize = LottieEasing.Evaluate(item.Size ?? new LottieValue(), frame);
                    geometry.AddRange(LottieGeometry.Flatten(
                        LottieGeometry.Rectangle(rcCenter, new LottiePoint(Value(rcSize, 0), Value(rcSize, 1)),
                            LottieEasing.Number(item.Roundness, frame)), matrix));
                    break;
                case "sr":
                    var starCenter = LottieEasing.Point(item.Center, frame);
                    geometry.AddRange(LottieGeometry.Flatten(LottieGeometry.Polystar(starCenter,
                        (int)Math.Round(LottieEasing.Number(item.Points, frame, 5)),
                        LottieEasing.Number(item.OuterRadius, frame, 50), LottieEasing.Number(item.InnerRadius, frame, 25),
                        LottieEasing.Number(item.OuterRoundness, frame), LottieEasing.Number(item.InnerRoundness, frame),
                        LottieEasing.Number(item.Roundness, frame), item.StarType == 1), matrix));
                    break;
                case "tm":
                    trims.Add(item);
                    break;
                case "im":
                    if (item.RefId is not null && assets.TryGet(item.RefId, out var embedded))
                        canvas.DrawImage(embedded.Rgba, embedded.Width, embedded.Height, matrix, opacity, blendMode, clip);
                    break;
                case "fl":
                case "gf":
                case "st":
                case "gs":
                    styles.Add(item);
                    break;
            }
        }
        // Bodymovin lists Trim Paths after its styles; it applies to every path in the group, however the items are ordered.
        foreach (var trim in trims)
        {
            var trimmed = LottieGeometry.Trim(geometry,
                LottieEasing.Number(trim.TrimStart, frame), LottieEasing.Number(trim.TrimEnd, frame, 100),
                LottieEasing.Number(trim.TrimOffset, frame), trim.TrimMultiple == 2);
            geometry.Clear();
            geometry.AddRange(trimmed);
        }
        foreach (var style in styles)
        {
            if (geometry.Count == 0)
                continue;
            var paths = geometry;
            bool stroke = style.Type is "st" or "gs";
            var paint = LottiePaint.Create(style, frame, matrix, opacity);
            if (stroke)
            {
                double[] dashValues = [];
                if (style.Dashes is { Count: > 0 } dashes)
                    dashValues = dashes.Select(d => LottieEasing.Number(d, frame)).ToArray();
                canvas.Stroke(paths, paint, LottieEasing.Number(style.Width, frame, 1), 1, blendMode,
                    (int)Math.Round(LottieEasing.Number(style.LineCap, frame, 1)), dashValues, clip);
            }
            else
            {
                canvas.Fill(paths, paint, style.FillRule, 1, blendMode, clip);
            }
        }
    }

    private static LottieCanvas BuildMask(LottieLayer layer, double frame, LottieMatrix matrix, int width, int height)
    {
        var result = new LottieCanvas(width, height);
        var current = new LottieCanvas(width, height);
        foreach (var mask in layer.Masks)
        {
            if (mask.Mode == 'n')
                continue;
            current.Clear();
            var contours = LottieGeometry.Flatten(LottieEasing.Evaluate(mask.Path, frame), matrix);
            current.Fill(contours, new LottiePaint { Alpha = 255 }, 1, Math.Clamp(mask.Opacity / 100, 0, 1), 0);
            if (mask.Inverted)
                InvertAlpha(current);
            ApplyMaskMode(result, current, mask.Mode);
        }
        return result;
    }

    private static void ApplyMaskMode(LottieCanvas result, LottieCanvas mask, char mode)
    {
        switch (mode)
        {
            case 'a':
                result.Composite(mask, 1, 0);
                break;
            case 's':
                for (int i = 3; i < result.RawLength; i += 4)
                    result.SetAlpha(i, (byte)Math.Round(result.GetAlpha(i) * (1 - mask.GetAlpha(i) / 255.0)));
                break;
            case 'i':
                for (int i = 3; i < result.RawLength; i += 4)
                    result.SetAlpha(i, (byte)Math.Round(result.GetAlpha(i) * mask.GetAlpha(i) / 255.0));
                break;
        }
    }

    private static void InvertAlpha(LottieCanvas canvas)
    {
        for (int i = 3; i < canvas.RawLength; i += 4)
            canvas.SetAlpha(i, (byte)(255 - canvas.GetAlpha(i)));
    }

    private static double Value(double[] values, int index) => values.Length > index ? values[index] : 0;

    /// <summary>Decodes and caches the small embedded or relative images a Lottie file may reference.</summary>
    private sealed class AssetCache
    {
        private readonly string _directory;
        private readonly Dictionary<string, (byte[] Rgba, int Width, int Height)> _images = new(StringComparer.Ordinal);

        public AssetCache(string tgsPath) => _directory = Path.GetDirectoryName(Path.GetFullPath(tgsPath)) ?? "";

        public bool TryGet(string id, out (byte[] Rgba, int Width, int Height) image) => _images.TryGetValue(id, out image);

        public void Load(LottieComposition composition)
        {
            foreach (var asset in composition.Assets.Values)
            {
                if (asset.ImageData is not { Length: > 0 } || _images.ContainsKey(asset.Id))
                    continue;
                byte[] bytes = DecodeData(asset);
                using var image = new MagickImage(bytes);
                if (image.Width > MaxImageSide || image.Height > MaxImageSide
                    || (long)image.Width * image.Height > MaxRenderPixels)
                    throw new InvalidDataException($"The image in Lottie asset '{asset.Id}' is too large to render.");
                var rgba = PixelBytes.Read(image, PixelMapping.RGBA)
                    ?? throw new InvalidDataException($"The image in Lottie asset '{asset.Id}' could not be decoded.");
                _images[asset.Id] = (rgba, (int)image.Width, (int)image.Height);
            }
        }

        private byte[] DecodeData(LottieAsset asset)
        {
            string data = asset.ImageData!;
            if (data.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                int comma = data.IndexOf(',');
                if (comma < 0 || !data[..comma].Contains(";base64", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Lottie asset '{asset.Id}' is not a base64 image data URI.");
                string payload = data[(comma + 1)..];
                if (payload.Length > MaxAssetBytes * 4 / 3 + 8)
                    throw new InvalidDataException($"The image in Lottie asset '{asset.Id}' is too large.");
                return Convert.FromBase64String(payload);
            }
            if (asset.ImagePath is { Length: > 0 } && Path.IsPathRooted(asset.ImagePath))
                throw new InvalidDataException($"Lottie asset '{asset.Id}' points outside the .tgs folder.");
            string relative = Path.Combine(asset.ImagePath ?? "", asset.ImageFileName ?? "");
            string full = Path.GetFullPath(Path.Combine(_directory, relative));
            if (!full.StartsWith(_directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Lottie asset '{asset.Id}' points outside the .tgs folder.");
            if (!File.Exists(full))
                throw new InvalidDataException($"The image '{relative}' referenced by Lottie asset '{asset.Id}' is missing.");
            if (new FileInfo(full).Length > MaxAssetBytes)
                throw new InvalidDataException($"The image in Lottie asset '{asset.Id}' is too large.");
            return File.ReadAllBytes(full);
        }
    }
}
