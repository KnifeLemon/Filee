// Parses the gzip-compressed Lottie JSON of a Telegram .tgs (#2224) into LottieComposition.
// Every count, size and depth is bounded before anything is allocated, and unsupported features are refused with a
// message rather than silently dropped.

using System.Globalization;
using System.IO.Compression;
using System.Text.Json;

namespace Filee.Engines.Magick.Lottie;

internal static class LottieParser
{
    internal const long MaxCompressedBytes = 16L << 20;
    internal const int MaxJsonBytes = 32 << 20;
    internal const int MaxSide = 2048;
    internal const long MaxPixels = 4_194_304;
    internal const int MaxFrames = 600;
    internal const long MaxPixelFrames = 60_000_000;
    internal const int MaxLayers = 512;
    internal const int MaxShapes = 8_192;
    internal const int MaxVertices = 4_096;
    internal const int MaxKeyframes = 4_096;
    internal const int MaxTotalNodes = 60_000;
    internal const int MaxPrecompDepth = 8;

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        MaxDepth = 64,
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>Unpacks and parses a .tgs file at <paramref name="path"/>.</summary>
    /// <exception cref="InvalidDataException">Malformed, oversized or unsupported .tgs.</exception>
    public static LottieComposition ReadFile(string path, CancellationToken cancellationToken = default)
    {
        if (new FileInfo(path).Length > MaxCompressedBytes)
            throw Refuse("The .tgs file is too large to read (over 16 MB).");
        using var file = File.OpenRead(path);
        byte[] json = Unpack(file, cancellationToken);
        return Parse(json);
    }

    /// <summary>Unpacks gzip into UTF-8 JSON, refusing a decompression bomb.</summary>
    internal static byte[] Unpack(Stream compressed, CancellationToken cancellationToken = default)
    {
        try
        {
            Span<byte> magic = stackalloc byte[2];
            if (compressed.Read(magic) != 2 || magic[0] != 0x1F || magic[1] != 0x8B)
                throw new Refusal("This is not a gzip-compressed .tgs file (missing gzip header).");
            compressed.Position = 0;
            using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
            using var output = new MemoryStream();
            byte[] buffer = new byte[16_384];
            long total = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read = gzip.Read(buffer, 0, buffer.Length);
                if (read == 0)
                    break;
                total += read;
                if (total > MaxJsonBytes)
                    throw new Refusal("The Lottie JSON inside the .tgs is too large (over 32 MB unpacked).");
                output.Write(buffer, 0, read);
            }
            if (total == 0)
                throw new Refusal("The gzip-compressed .tgs file holds no Lottie animation.");
            return output.ToArray();
        }
        catch (Refusal refusal)
        {
            throw Refuse(refusal.Message);
        }
        catch (InvalidDataException)
        {
            throw Refuse("This is not a gzip-compressed .tgs file (damaged or not gzip).");
        }
    }

    /// <summary>Parses uncompressed Lottie JSON, as in a .tgs file.</summary>
    public static LottieComposition Parse(byte[] json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, JsonOptions);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw Refuse("The Lottie JSON in the .tgs is not an object.");

            int width = (int)Math.Round(Number(root, "w", 512));
            int height = (int)Math.Round(Number(root, "h", 512));
            double frameRate = Number(root, "fr", 60);
            double inPoint = Number(root, "ip", 0);
            double outPoint = Number(root, "op", 180);
            int dimension = (int)Math.Round(Number(root, "ddd", 0));

            if (width < 1 || height < 1 || width > MaxSide || height > MaxSide)
                throw Refuse($"The Lottie canvas is {width} x {height}; Filee reads 1 to {MaxSide} pixels per side.");
            if ((long)width * height > MaxPixels)
                throw Refuse("The Lottie canvas is too large to render.");
            if (frameRate < 1 || frameRate > 120)
                throw Refuse($"The Lottie frame rate is {frameRate:0.##} fps; Filee reads 1 to 120 fps.");
            if (outPoint <= inPoint)
                throw Refuse("The Lottie animation has no frames (out point is not after in point).");
            int frames = (int)Math.Ceiling(outPoint - inPoint);
            if (frames > MaxFrames)
                throw Refuse($"The Lottie animation has {frames} frames; Filee reads up to {MaxFrames}.");
            if ((long)frames * width * height > MaxPixelFrames)
                throw Refuse("The Lottie animation has too many pixel frames to render.");
            if (dimension != 0)
                throw Refuse("3D Lottie animations are not supported.");

            var budget = new Budget();
            var assets = ParseAssets(root, budget);
            var layers = ParseLayers(RequiredArray(root, "layers"), budget, root);
            return new LottieComposition
            {
                Width = width,
                Height = height,
                FrameRate = frameRate,
                InPoint = inPoint,
                OutPoint = outPoint,
                Layers = layers,
                Assets = assets,
            };
        }
        catch (JsonException)
        {
            throw Refuse("The Lottie JSON inside the .tgs is damaged.");
        }
        catch (FormatException)
        {
            throw Refuse("The Lottie JSON inside the .tgs has an invalid number.");
        }
        catch (KeyNotFoundException ex)
        {
            throw Refuse(ex.Message);
        }
    }

    private static Dictionary<string, LottieAsset> ParseAssets(JsonElement root, Budget budget)
    {
        var result = new Dictionary<string, LottieAsset>(StringComparer.Ordinal);
        if (!root.TryGetProperty("assets", out var array) || array.ValueKind != JsonValueKind.Array)
            return result;
        foreach (var item in array.EnumerateArray())
        {
            budget.Take(1);
            if (item.ValueKind != JsonValueKind.Object)
                continue;
            string id = Text(item, "id");
            if (id.Length == 0)
                continue;
            List<LottieLayer>? layers = item.TryGetProperty("layers", out var inner) && inner.ValueKind == JsonValueKind.Array
                ? ParseLayers(inner, budget, root) : null;
            result[id] = new LottieAsset
            {
                Id = id,
                Layers = layers,
                ImageData = Text(item, "p"),
                ImagePath = Text(item, "u"),
                ImageFileName = Text(item, "e") == "1" ? "" : Text(item, "p"),
                Width = (int)Math.Round(Number(item, "w")),
                Height = (int)Math.Round(Number(item, "h")),
            };
        }
        return result;
    }

    private static List<LottieLayer> ParseLayers(JsonElement array, Budget budget, JsonElement root)
    {
        if (array.GetArrayLength() > MaxLayers)
            throw Refuse($"A Lottie composition has {array.GetArrayLength()} layers; Filee reads up to {MaxLayers}.");
        var layers = new List<LottieLayer>();
        foreach (var item in array.EnumerateArray())
        {
            budget.Take(1);
            if (item.ValueKind != JsonValueKind.Object)
                continue;
            layers.Add(ParseLayer(item, budget, root));
        }
        return layers;
    }

    private static LottieLayer ParseLayer(JsonElement item, Budget budget, JsonElement root)
    {
        int type = (int)Math.Round(Number(item, "ty", 4));
        if (type is not (0 or 2 or 3 or 4))
            throw Refuse($"Lottie layer type {type} ({Text(item, "nm")}) is not supported; Filee reads shape, null, precomp and image layers.");
        if (Number(item, "ddd") != 0)
            throw Refuse("3D Lottie layers are not supported.");

        var expressions = new List<string>();
        var (effects, elastic) = ParseEffects(item, budget);
        var shapes = new List<LottieShape>();
        if (item.TryGetProperty("shapes", out var shapeArray) && shapeArray.ValueKind == JsonValueKind.Array)
        {
            if (shapeArray.GetArrayLength() > MaxShapes)
                throw Refuse("The Lottie layer has too many shapes.");
            foreach (var shape in shapeArray.EnumerateArray())
            {
                budget.Take(1);
                shapes.Add(ParseShape(shape, budget, expressions));
            }
        }

        var masks = new List<LottieMask>();
        if (item.TryGetProperty("masksProperties", out var maskArray) && maskArray.ValueKind == JsonValueKind.Array)
        {
            if (maskArray.GetArrayLength() > 64)
                throw Refuse("A Lottie layer has too many masks.");
            foreach (var mask in maskArray.EnumerateArray())
            {
                budget.Take(1);
                var mode = Text(mask, "mode", "a");
                if (mode.Length != 1 || mode[0] is not ('a' or 's' or 'i' or 'n'))
                    throw Refuse($"Lottie mask mode '{mode}' is not supported.");
                masks.Add(new LottieMask
                {
                    Inverted = Bool(mask, "inv"),
                    Mode = mode[0],
                    Opacity = Number(mask, "o", 100),
                    Path = ParsePathValue(Required(mask, "pt"), budget, expressions),
                });
            }
        }

        var ks = Required(item, "ks");
        var transform = ParseTransform(ks, budget, expressions);
        LottieValue? timeRemapFrame = null;
        if (item.TryGetProperty("tm", out var timeRemap) && timeRemap.ValueKind == JsonValueKind.Object)
        {
            var remap = ParseValue(timeRemap, budget, expressions);
            if (remap.IsAnimated)
                timeRemapFrame = remap;
        }

        return new LottieLayer
        {
            Type = type,
            Index = (int)Math.Round(Number(item, "ind")),
            Parent = (int)Math.Round(Number(item, "parent")),
            Name = Text(item, "nm"),
            Hidden = Bool(item, "hd"),
            InPoint = Number(item, "ip", 0),
            OutPoint = Number(item, "op", Number(root, "op", 180)),
            StartTime = Number(item, "st", 0),
            TimeStretch = Number(item, "sr", 1),
            Transform = transform,
            Shapes = shapes,
            Masks = masks,
            MatteMode = (int)Math.Round(Number(item, "tt")),
            MatteParent = (int)Math.Round(Number(item, "tp")),
            BlendMode = (int)Math.Round(Number(item, "bm")),
            RefId = item.TryGetProperty("refId", out var refId) ? refId.GetString() : null,
            Width = (int)Math.Round(Number(item, "w")),
            Height = (int)Math.Round(Number(item, "h")),
            EffectName = effects,
            ElasticEffects = elastic,
            Expressions = expressions,
            TimeRemapFrame = timeRemapFrame,
        };
    }

    /// <summary>
    /// Bodymovin writes harmless self-referential expressions (for example <c>$bm_rt = transform.scale;</c>). Any other
    /// expression needs a JavaScript engine, so it is refused with a clear message.
    /// </summary>
    private static (string? Unsupported, Dictionary<string, double[]> Elastic) ParseEffects(JsonElement item, Budget budget)
    {
        var elastic = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
        if (!item.TryGetProperty("ef", out var array) || array.ValueKind != JsonValueKind.Array || array.GetArrayLength() == 0)
            return (null, elastic);
        foreach (var effect in array.EnumerateArray())
        {
            budget.Take(1);
            if (effect.ValueKind != JsonValueKind.Object)
                continue;
            string matchName = Text(effect, "mn");
            string name = Text(effect, "nm");
            // The "Pseudo/MDS Elastic Controller" effects Bodymovin-TG exports carry amplitude/frequency/decay numbers
            // for the matching Elastic expressions, not a visual layer effect of their own.
            if (matchName.Contains("Pseudo/MDS Elastic Controller", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Elastic:", StringComparison.OrdinalIgnoreCase))
            {
                if (effect.TryGetProperty("ef", out var parameters) && parameters.ValueKind == JsonValueKind.Array)
                {
                    var values = new List<double>();
                    foreach (var parameter in parameters.EnumerateArray())
                        if (parameter.ValueKind == JsonValueKind.Object && parameter.TryGetProperty("v", out var value))
                            values.Add(Number(Optional(value, "k")));
                    if (values.Count >= 3)
                        elastic[name] = [.. values.Take(3)];
                }
                continue;
            }
            return (name.Length > 0 ? name : (matchName.Length > 0 ? matchName : "unknown"), elastic);
        }
        return (null, elastic);
    }

    private static LottieTransform ParseTransform(JsonElement item, Budget budget, List<string> expressions)
    {
        return new LottieTransform
        {
            Anchor = Property(item, "a", [0, 0], budget, expressions),
            Position = Property(item, "p", [0, 0], budget, expressions),
            Scale = Property(item, "s", [100, 100, 100], budget, expressions),
            Rotation = Property(item, "r", [0], budget, expressions),
            Opacity = Property(item, "o", [100], budget, expressions),
        };
    }

    private static LottieValue Property(JsonElement item, string name, double[] fallback, Budget budget,
        List<string> expressions) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value)
            ? ParseValue(value, budget, expressions)
            : new LottieValue { Constant = fallback };

    private static LottieShape ParseShape(JsonElement item, Budget budget, List<string> expressions)
    {
        budget.Take(1);
        string type = Text(item, "ty");
        var shape = new LottieShape
        {
            Type = type,
            Name = Text(item, "nm"),
            Hidden = Bool(item, "hd"),
            BlendMode = (int)Math.Round(Number(item, "bm")),
        };
        switch (type)
        {
            case "gr":
                if (item.TryGetProperty("it", out var children) && children.ValueKind == JsonValueKind.Array)
                {
                    if (children.GetArrayLength() > MaxShapes)
                        throw Refuse("A Lottie shape group has too many items.");
                    var items = new List<LottieShape>();
                    foreach (var child in children.EnumerateArray())
                    {
                        var parsed = ParseShape(child, budget, expressions);
                        if (parsed.Type == "tr")
                            shape.Transform = parsed.Transform;
                        else
                            items.Add(parsed);
                    }
                    shape.Items = items;
                }
                break;
            case "tr":
                shape.Transform = ParseTransform(item, budget, expressions);
                break;
            case "sh":
                shape.Path = ParsePathValue(Required(item, "ks"), budget, expressions);
                break;
            case "el":
            case "rc":
            case "sr":
                shape.Size = Property(item, "s", [0, 0], budget, expressions);
                shape.Center = Property(item, "p", [0, 0], budget, expressions);
                shape.Roundness = Property(item, "r", [0], budget, expressions);
                shape.Points = Property(item, "pt", [5], budget, expressions);
                shape.InnerRadius = Property(item, "ir", [25], budget, expressions);
                shape.OuterRadius = Property(item, "or", [50], budget, expressions);
                shape.InnerRoundness = Property(item, "is", [0], budget, expressions);
                shape.OuterRoundness = Property(item, "os", [0], budget, expressions);
                shape.StarType = (int)Math.Round(Number(item, "sy", 1));
                break;
            case "fl":
                shape.Color = Property(item, "c", [0, 0, 0, 1], budget, expressions);
                shape.Opacity = Property(item, "o", [100], budget, expressions);
                shape.FillRule = (int)Math.Round(Number(item, "r", 1));
                break;
            case "st":
                shape.Color = Property(item, "c", [0, 0, 0, 1], budget, expressions);
                shape.Opacity = Property(item, "o", [100], budget, expressions);
                shape.Width = Property(item, "w", [1], budget, expressions);
                shape.LineCap = Property(item, "lc", [1], budget, expressions);
                shape.LineJoin = Property(item, "lj", [1], budget, expressions);
                shape.MiterLimit = Property(item, "ml", [4], budget, expressions);
                shape.Dashes = ParseDashArray(item, budget, expressions);
                break;
            case "gf":
            case "gs":
                shape.Color = Property(item, "c", [0, 0, 0, 1], budget, expressions);
                shape.Opacity = Property(item, "o", [100], budget, expressions);
                shape.Width = Property(item, "w", [1], budget, expressions);
                shape.LineCap = Property(item, "lc", [1], budget, expressions);
                shape.LineJoin = Property(item, "lj", [1], budget, expressions);
                shape.GradientType = (int)Math.Round(Number(item, "t", 1));
                shape.GradientStart = Property(item, "s", [0, 0], budget, expressions);
                shape.GradientEnd = Property(item, "e", [100, 0], budget, expressions);
                if (item.TryGetProperty("g", out var gradient) && gradient.ValueKind == JsonValueKind.Object)
                {
                    shape.GradientStopCount = (int)Math.Round(Number(gradient, "p"));
                    shape.GradientStops = ParseValue(gradient, budget, expressions, "k");
                }
                shape.GradientHighlightLength = item.TryGetProperty("h", out var h) ? Number(h) : null;
                shape.GradientHighlightAngle = item.TryGetProperty("a", out var a) ? Number(a) : null;
                shape.FillRule = (int)Math.Round(Number(item, "r", 1));
                break;
            case "tm":
                shape.TrimStart = Property(item, "s", [0], budget, expressions);
                shape.TrimEnd = Property(item, "e", [100], budget, expressions);
                shape.TrimOffset = Property(item, "o", [0], budget, expressions);
                shape.TrimMultiple = (int)Math.Round(Number(item, "m", 1));
                break;
            case "mm":
                // Merge Paths is a construct for other Lottie players; Filee paints the paths together as one group.
                break;
            case "im":
                shape.RefId = Text(item, "refId");
                break;
            default:
                throw Refuse($"Lottie shape '{type}' ({shape.Name}) is not supported.");
        }
        return shape;
    }

    private static List<LottieValue>? ParseDashArray(JsonElement item, Budget budget, List<string> expressions)
    {
        if (!item.TryGetProperty("d", out var array) || array.ValueKind != JsonValueKind.Array)
            return null;
        var result = new List<LottieValue>();
        foreach (var entry in array.EnumerateArray())
        {
            budget.Take(1);
            if (entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("v", out var value))
                result.Add(ParseValue(value, budget, expressions));
        }
        return result;
    }

    private static LottieValue ParseValue(JsonElement element, Budget budget, List<string> expressions, string? key = null)
    {
        if (element.ValueKind == JsonValueKind.Object && key is not null && element.TryGetProperty(key, out var inner))
            element = inner;
        budget.Take(1);
        if (element.ValueKind != JsonValueKind.Object)
            return new LottieValue { Constant = [Number(element)] };

        string? expression = null;
        if (element.TryGetProperty("x", out var expr) && expr.ValueKind == JsonValueKind.String)
        {
            expression = expr.GetString() ?? "";
            expressions.Add(expression);
        }

        bool animated = Number(element, "a") != 0;
        if (!animated)
            return new LottieValue { Constant = element.TryGetProperty("k", out var k) ? Numbers(k) : [], Expression = expression };

        if (!element.TryGetProperty("k", out var keys) || keys.ValueKind != JsonValueKind.Array)
            throw Refuse("An animated Lottie property has no keyframes.");
        if (keys.GetArrayLength() > MaxKeyframes)
            throw Refuse("A Lottie property has too many keyframes.");

        var keyframes = new List<LottieKeyframe>();
        foreach (var kf in keys.EnumerateArray())
        {
            budget.Take(1);
            if (kf.ValueKind != JsonValueKind.Object)
                continue;
            keyframes.Add(new LottieKeyframe
            {
                Time = Number(kf, "t"),
                Value = Numbers(Optional(kf, "s")),
                EndValue = kf.TryGetProperty("e", out var end) ? Numbers(end) : null,
                Hold = Bool(kf, "h"),
                OutX = Easing(Optional(kf, "o"), "x"),
                OutY = Easing(Optional(kf, "o"), "y"),
                InX = Easing(Optional(kf, "i"), "x"),
                InY = Easing(Optional(kf, "i"), "y"),
                SpatialOut = Spatial(Optional(kf, "to")),
                SpatialIn = Spatial(Optional(kf, "ti")),
            });
        }
        return new LottieValue { Keyframes = keyframes, Expression = expression };
    }

    private static LottiePathValue ParsePathValue(JsonElement element, Budget budget, List<string> expressions)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("x", out var expr) && expr.ValueKind == JsonValueKind.String)
            expressions.Add(expr.GetString() ?? "");
        bool animated = Number(element, "a") != 0;
        if (!animated)
            return new LottiePathValue { Constant = ParsePath(Optional(element, "k"), budget) };

        if (!element.TryGetProperty("k", out var keys) || keys.ValueKind != JsonValueKind.Array)
            throw Refuse("An animated Lottie path has no keyframes.");
        if (keys.GetArrayLength() > MaxKeyframes)
            throw Refuse("A Lottie path has too many keyframes.");
        var keyframes = new List<LottiePathKeyframe>();
        foreach (var kf in keys.EnumerateArray())
        {
            budget.Take(1);
            var start = kf.TryGetProperty("s", out var s) && s.ValueKind == JsonValueKind.Array && s.GetArrayLength() > 0
                ? ParsePath(s[0], budget) : new LottiePath();
            var end = kf.TryGetProperty("e", out var e) && e.ValueKind == JsonValueKind.Array && e.GetArrayLength() > 0
                ? ParsePath(e[0], budget) : null;
            keyframes.Add(new LottiePathKeyframe
            {
                Time = Number(kf, "t"),
                Shape = start,
                EndShape = end,
                Hold = Bool(kf, "h"),
                OutX = Easing(Optional(kf, "o"), "x"),
                OutY = Easing(Optional(kf, "o"), "y"),
                InX = Easing(Optional(kf, "i"), "x"),
                InY = Easing(Optional(kf, "i"), "y"),
            });
        }
        return new LottiePathValue { Keyframes = keyframes };
    }

    private static LottiePath ParsePath(JsonElement element, Budget budget)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return new LottiePath();
        var vertices = Points(Optional(element, "v"), budget);
        var inTangents = Points(Optional(element, "i"), budget);
        var outTangents = Points(Optional(element, "o"), budget);
        if (inTangents.Length != vertices.Length || outTangents.Length != vertices.Length)
            throw Refuse("A Lottie path has mismatched vertex and tangent arrays.");
        return new LottiePath
        {
            Vertices = vertices,
            InTangents = inTangents,
            OutTangents = outTangents,
            Closed = Bool(element, "c"),
        };
    }

    private static LottiePoint[] Points(JsonElement element, Budget budget)
    {
        if (element.ValueKind != JsonValueKind.Array)
            return [];
        int count = element.GetArrayLength();
        if (count > MaxVertices)
            throw Refuse($"A Lottie path has {count} vertices; Filee reads up to {MaxVertices}.");
        budget.Take(count);
        var result = new LottiePoint[count];
        int i = 0;
        foreach (var point in element.EnumerateArray())
        {
            if (point.ValueKind == JsonValueKind.Array)
            {
                double x = point.GetArrayLength() > 0 ? Number(point[0]) : 0;
                double y = point.GetArrayLength() > 1 ? Number(point[1]) : 0;
                result[i++] = new LottiePoint(x, y);
            }
        }
        return result;
    }

    private static double[] Easing(JsonElement element, string key)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(key, out var value))
            return [];
        if (value.ValueKind == JsonValueKind.Array)
            return Numbers(value);
        return [Number(value)];
    }

    private static LottiePoint? Spatial(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() < 2)
            return null;
        return new LottiePoint(Number(element[0]), Number(element[1]));
    }

    private static double[] Numbers(JsonElement element, JsonElement? fallback = null)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            var result = new double[element.GetArrayLength()];
            int i = 0;
            foreach (var value in element.EnumerateArray())
                result[i++] = Number(value);
            return result;
        }
        if (element.ValueKind == JsonValueKind.Number)
            return [Number(element)];
        if (fallback is { ValueKind: JsonValueKind.Number })
            return [Number(fallback.Value)];
        return [];
    }

    private static double Number(JsonElement element, string name, double fallback = 0)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
            return fallback;
        return Number(value, fallback);
    }

    private static double Number(JsonElement element, double fallback = 0) =>
        element.ValueKind == JsonValueKind.Number ? element.GetDouble() : fallback;

    private static bool Bool(JsonElement element, string name, bool fallback = false)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
            return fallback;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => value.GetDouble() != 0,
            _ => fallback,
        };
    }

    private static string Text(JsonElement element, string name, string fallback = "") =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : fallback;

    private static JsonElement Optional(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    private static JsonElement Required(JsonElement element, string name)
    {
        var value = Optional(element, name);
        return value.ValueKind == JsonValueKind.Undefined
            ? throw new KeyNotFoundException($"A Lottie object is missing '{name}'.") : value;
    }

    private static JsonElement RequiredArray(JsonElement element, string name)
    {
        var value = Required(element, name);
        return value.ValueKind == JsonValueKind.Array ? value
            : throw new KeyNotFoundException($"The Lottie '{name}' is not an array.");
    }

    private static InvalidDataException Refuse(string message) => new(message);

    /// <summary>Distinguishes Filee's clear .tgs refusals from a damaged gzip stream.</summary>
    private sealed class Refusal(string message) : Exception(message);

    /// <summary>Counts parsed nodes so a small JSON cannot build an unbounded object graph.</summary>
    private sealed class Budget
    {
        private int _nodes;

        public void Take(int count)
        {
            _nodes += count;
            if (_nodes > MaxTotalNodes)
                throw new InvalidDataException("The Lottie animation has too many shapes, keyframes or vertices to render.");
        }
    }
}
