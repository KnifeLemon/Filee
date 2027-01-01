// Minimal protobuf wire reader for SVGA 2.x MovieEntity (the public SVGA protocol schema): varints, floats and
// length-delimited messages, with bounded lengths and recursion depth. Only the fields Filee draws or validates are
// decoded; unknown fields are skipped.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Magick;

internal static class SvgaProto
{
    private const int MaxDepth = 32;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Decodes a MovieEntity protobuf message.</summary>
    public static SvgaMovie ParseMovie(ReadOnlySpan<byte> data)
    {
        string version = "";
        SvgaMovieParams? parameters = null;
        var images = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var sprites = new List<SvgaSprite>();
        var audios = new List<SvgaAudio>();
        long assetBytes = 0;
        var reader = new ProtoReader(data);
        while (reader.TryReadTag(out var field, out var wire))
        {
            switch (field)
            {
                case 1:
                    version = reader.ReadString(wire, "version");
                    break;
                case 2:
                    Require(wire, 2, "params");
                    parameters = ParseParams(reader.ReadMessage(wire));
                    break;
                case 3:
                    Require(wire, 2, "images");
                    var (key, bytes) = ParseImageEntry(reader.ReadMessage(wire));
                    if (key.Length == 0)
                        break;
                    if (key.Length > Svga.MaxTextLength)
                        throw Svga.Refuse("An SVGA image key is too long.");
                    if (images.Count >= Svga.MaxImages && !images.ContainsKey(SvgaMovie.AssetKey(key)))
                        throw Svga.Refuse($"The SVGA animation has more than {Svga.MaxImages} assets.");
                    assetBytes += bytes.Length;
                    if (assetBytes > Svga.MaxDecompressedBytes)
                        throw Svga.Refuse("The SVGA animation's assets are too large to read.");
                    images[SvgaMovie.AssetKey(key)] = bytes;
                    break;
                case 4:
                    Require(wire, 2, "sprites");
                    if (sprites.Count >= Svga.MaxSprites)
                        throw Svga.Refuse($"The SVGA animation has more than {Svga.MaxSprites} sprites.");
                    sprites.Add(ParseSprite(reader.ReadMessage(wire)));
                    break;
                case 5:
                    Require(wire, 2, "audios");
                    if (audios.Count >= Svga.MaxAudios)
                        throw Svga.Refuse($"The SVGA animation has more than {Svga.MaxAudios} audio cues.");
                    audios.Add(ParseAudio(reader.ReadMessage(wire)));
                    break;
                default:
                    reader.SkipUnknown(field, wire);
                    break;
            }
        }
        if (parameters is not { } movieParams)
            throw Svga.Refuse("The SVGA animation has no movie parameters.");

        var movie = new SvgaMovie
        {
            Version = version,
            ViewWidth = movieParams.Width,
            ViewHeight = movieParams.Height,
            Fps = movieParams.Fps,
            FrameCount = movieParams.Frames,
        };
        foreach (var (key, value) in images)
            movie.Images[key] = value;
        movie.Sprites.AddRange(sprites);
        movie.Audios.AddRange(audios);
        return movie;
    }

    private readonly record struct SvgaMovieParams(float Width, float Height, int Fps, int Frames);

    private static SvgaMovieParams ParseParams(ReadOnlySpan<byte> data)
    {
        float width = 0, height = 0;
        int fps = 0, frames = 0;
        var reader = new ProtoReader(data);
        while (reader.TryReadTag(out var field, out var wire))
        {
            switch (field)
            {
                case 1:
                    Require(wire, 5, "viewBoxWidth");
                    width = reader.ReadFloat(wire);
                    break;
                case 2:
                    Require(wire, 5, "viewBoxHeight");
                    height = reader.ReadFloat(wire);
                    break;
                case 3:
                    Require(wire, 0, "fps");
                    fps = reader.ReadInt32(wire);
                    break;
                case 4:
                    Require(wire, 0, "frames");
                    frames = reader.ReadInt32(wire);
                    break;
                default:
                    reader.SkipUnknown(field, wire);
                    break;
            }
        }
        return new SvgaMovieParams(width, height, fps == 0 ? 20 : fps, frames);
    }

    private static (string Key, byte[] Value) ParseImageEntry(ReadOnlySpan<byte> data)
    {
        string key = "";
        byte[] value = [];
        var reader = new ProtoReader(data);
        while (reader.TryReadTag(out var field, out var wire))
        {
            switch (field)
            {
                case 1:
                    key = reader.ReadString(wire, "image key");
                    break;
                case 2:
                    Require(wire, 2, "image bytes");
                    value = reader.ReadBytes(wire).ToArray();
                    break;
                default:
                    reader.SkipUnknown(field, wire);
                    break;
            }
        }
        return (key, value);
    }

    private static SvgaSprite ParseSprite(ReadOnlySpan<byte> data)
    {
        var imageKey = "";
        var matteKey = "";
        var frames = new List<SvgaFrame>();
        var reader = new ProtoReader(data);
        while (reader.TryReadTag(out var field, out var wire))
        {
            switch (field)
            {
                case 1:
                    imageKey = reader.ReadString(wire, "imageKey");
                    break;
                case 2:
                    Require(wire, 2, "frames");
                    if (frames.Count >= Svga.MaxFrames)
                        throw Svga.Refuse($"An SVGA sprite has more than {Svga.MaxFrames} frames.");
                    frames.Add(ParseFrame(reader.ReadMessage(wire)));
                    break;
                case 3:
                    matteKey = reader.ReadString(wire, "matteKey");
                    break;
                default:
                    reader.SkipUnknown(field, wire);
                    break;
            }
        }
        var sprite = new SvgaSprite
        {
            ImageKey = imageKey,
            MatteKey = matteKey,
        };
        sprite.Frames.AddRange(frames);
        return sprite;
    }

    private static SvgaFrame ParseFrame(ReadOnlySpan<byte> data)
    {
        float alpha = 0;
        var layout = new SvgaLayout(0, 0, 0, 0);
        var transform = SvgaTransform.Identity;
        var clipPath = "";
        var shapes = new List<SvgaShape>();
        var reader = new ProtoReader(data);
        while (reader.TryReadTag(out var field, out var wire))
        {
            switch (field)
            {
                case 1:
                    Require(wire, 5, "alpha");
                    alpha = reader.ReadFloat(wire);
                    break;
                case 2:
                    Require(wire, 2, "layout");
                    layout = ParseLayout(reader.ReadMessage(wire));
                    break;
                case 3:
                    Require(wire, 2, "transform");
                    transform = ParseTransform(reader.ReadMessage(wire));
                    break;
                case 4:
                    clipPath = reader.ReadString(wire, "clipPath");
                    break;
                case 5:
                    Require(wire, 2, "shapes");
                    if (shapes.Count >= Svga.MaxShapesPerFrame)
                        throw Svga.Refuse($"An SVGA frame has more than {Svga.MaxShapesPerFrame} shapes.");
                    shapes.Add(ParseShape(reader.ReadMessage(wire)));
                    break;
                default:
                    reader.SkipUnknown(field, wire);
                    break;
            }
        }
        var frame = new SvgaFrame
        {
            Alpha = alpha,
            Layout = layout,
            Transform = transform,
            ClipPath = clipPath,
        };
        frame.Shapes.AddRange(shapes);
        return frame;
    }

    private static SvgaLayout ParseLayout(ReadOnlySpan<byte> data)
    {
        float x = 0, y = 0, width = 0, height = 0;
        var reader = new ProtoReader(data);
        while (reader.TryReadTag(out var field, out var wire))
        {
            switch (field)
            {
                case 1:
                    Require(wire, 5, "layout.x");
                    x = reader.ReadFloat(wire);
                    break;
                case 2:
                    Require(wire, 5, "layout.y");
                    y = reader.ReadFloat(wire);
                    break;
                case 3:
                    Require(wire, 5, "layout.width");
                    width = reader.ReadFloat(wire);
                    break;
                case 4:
                    Require(wire, 5, "layout.height");
                    height = reader.ReadFloat(wire);
                    break;
                default:
                    reader.SkipUnknown(field, wire);
                    break;
            }
        }
        return new SvgaLayout(x, y, width, height);
    }

    private static SvgaTransform ParseTransform(ReadOnlySpan<byte> data)
    {
        float a = 1, b = 0, c = 0, d = 1, tx = 0, ty = 0;
        var reader = new ProtoReader(data);
        while (reader.TryReadTag(out var field, out var wire))
        {
            switch (field)
            {
                case 1:
                    Require(wire, 5, "transform.a");
                    a = reader.ReadFloat(wire);
                    break;
                case 2:
                    Require(wire, 5, "transform.b");
                    b = reader.ReadFloat(wire);
                    break;
                case 3:
                    Require(wire, 5, "transform.c");
                    c = reader.ReadFloat(wire);
                    break;
                case 4:
                    Require(wire, 5, "transform.d");
                    d = reader.ReadFloat(wire);
                    break;
                case 5:
                    Require(wire, 5, "transform.tx");
                    tx = reader.ReadFloat(wire);
                    break;
                case 6:
                    Require(wire, 5, "transform.ty");
                    ty = reader.ReadFloat(wire);
                    break;
                default:
                    reader.SkipUnknown(field, wire);
                    break;
            }
        }
        return new SvgaTransform(a, b, c, d, tx, ty);
    }

    private static SvgaShape ParseShape(ReadOnlySpan<byte> data)
    {
        int type = 0;
        string path = "";
        float x = 0, y = 0, width = 0, height = 0, cornerRadius = 0, radiusX = 0, radiusY = 0;
        SvgaStyle? style = null;
        var transform = SvgaTransform.Identity;
        var reader = new ProtoReader(data);
        while (reader.TryReadTag(out var field, out var wire))
        {
            switch (field)
            {
                case 1:
                    Require(wire, 0, "shape type");
                    var rawType = reader.ReadUInt64(wire);
                    if (rawType > 3)
                        throw Svga.Refuse($"Unsupported SVGA shape type ({rawType}).");
                    type = (int)rawType;
                    break;
                case 2:
                    Require(wire, 2, "shape args");
                    path = ParseShapeArgs(reader.ReadMessage(wire));
                    break;
                case 3:
                    Require(wire, 2, "rect args");
                    (x, y, width, height, cornerRadius) = ParseRectArgs(reader.ReadMessage(wire));
                    break;
                case 4:
                    Require(wire, 2, "ellipse args");
                    (x, y, radiusX, radiusY) = ParseEllipseArgs(reader.ReadMessage(wire));
                    break;
                case 10:
                    Require(wire, 2, "styles");
                    style = ParseStyle(reader.ReadMessage(wire));
                    break;
                case 11:
                    Require(wire, 2, "shape transform");
                    transform = ParseTransform(reader.ReadMessage(wire));
                    break;
                default:
                    reader.SkipUnknown(field, wire);
                    break;
            }
        }
        return new SvgaShape
        {
            Type = (SvgaShapeType)type,
            PathData = path,
            X = x,
            Y = y,
            Width = width,
            Height = height,
            CornerRadius = cornerRadius,
            RadiusX = radiusX,
            RadiusY = radiusY,
            Style = style,
            Transform = transform,
        };
    }

    private static string ParseShapeArgs(ReadOnlySpan<byte> data)
    {
        var path = "";
        var reader = new ProtoReader(data);
        while (reader.TryReadTag(out var field, out var wire))
        {
            if (field == 1)
                path = reader.ReadString(wire, "shape path");
            else
                reader.SkipUnknown(field, wire);
        }
        return path;
    }

    private static (float X, float Y, float Width, float Height, float Radius) ParseRectArgs(ReadOnlySpan<byte> data)
    {
        float x = 0, y = 0, width = 0, height = 0, radius = 0;
        var reader = new ProtoReader(data);
        while (reader.TryReadTag(out var field, out var wire))
        {
            switch (field)
            {
                case 1:
                    Require(wire, 5, "rect.x");
                    x = reader.ReadFloat(wire);
                    break;
                case 2:
                    Require(wire, 5, "rect.y");
                    y = reader.ReadFloat(wire);
                    break;
                case 3:
                    Require(wire, 5, "rect.width");
                    width = reader.ReadFloat(wire);
                    break;
                case 4:
                    Require(wire, 5, "rect.height");
                    height = reader.ReadFloat(wire);
                    break;
                case 5:
                    Require(wire, 5, "rect.cornerRadius");
                    radius = reader.ReadFloat(wire);
                    break;
                default:
                    reader.SkipUnknown(field, wire);
                    break;
            }
        }
        return (x, y, width, height, radius);
    }

    private static (float X, float Y, float RadiusX, float RadiusY) ParseEllipseArgs(ReadOnlySpan<byte> data)
    {
        float x = 0, y = 0, rx = 0, ry = 0;
        var reader = new ProtoReader(data);
        while (reader.TryReadTag(out var field, out var wire))
        {
            switch (field)
            {
                case 1:
                    Require(wire, 5, "ellipse.x");
                    x = reader.ReadFloat(wire);
                    break;
                case 2:
                    Require(wire, 5, "ellipse.y");
                    y = reader.ReadFloat(wire);
                    break;
                case 3:
                    Require(wire, 5, "ellipse.radiusX");
                    rx = reader.ReadFloat(wire);
                    break;
                case 4:
                    Require(wire, 5, "ellipse.radiusY");
                    ry = reader.ReadFloat(wire);
                    break;
                default:
                    reader.SkipUnknown(field, wire);
                    break;
            }
        }
        return (x, y, rx, ry);
    }

    private static SvgaStyle ParseStyle(ReadOnlySpan<byte> data)
    {
        SvgaColor? fill = null, stroke = null;
        float strokeWidth = 0, miterLimit = 0, dashI = 0, dashII = 0, dashIII = 0;
        int lineCap = 0, lineJoin = 0;
        var reader = new ProtoReader(data);
        while (reader.TryReadTag(out var field, out var wire))
        {
            switch (field)
            {
                case 1:
                    Require(wire, 2, "fill");
                    fill = ParseColor(reader.ReadMessage(wire));
                    break;
                case 2:
                    Require(wire, 2, "stroke");
                    stroke = ParseColor(reader.ReadMessage(wire));
                    break;
                case 3:
                    Require(wire, 5, "strokeWidth");
                    strokeWidth = reader.ReadFloat(wire);
                    break;
                case 4:
                    Require(wire, 0, "lineCap");
                    lineCap = reader.ReadInt32(wire);
                    break;
                case 5:
                    Require(wire, 0, "lineJoin");
                    lineJoin = reader.ReadInt32(wire);
                    break;
                case 6:
                    Require(wire, 5, "miterLimit");
                    miterLimit = reader.ReadFloat(wire);
                    break;
                case 7:
                    Require(wire, 5, "lineDashI");
                    dashI = reader.ReadFloat(wire);
                    break;
                case 8:
                    Require(wire, 5, "lineDashII");
                    dashII = reader.ReadFloat(wire);
                    break;
                case 9:
                    Require(wire, 5, "lineDashIII");
                    dashIII = reader.ReadFloat(wire);
                    break;
                default:
                    reader.SkipUnknown(field, wire);
                    break;
            }
        }
        return new SvgaStyle
        {
            Fill = fill,
            Stroke = stroke,
            StrokeWidth = strokeWidth,
            LineCap = lineCap,
            LineJoin = lineJoin,
            MiterLimit = miterLimit,
            LineDashI = dashI,
            LineDashII = dashII,
            LineDashIII = dashIII,
        };
    }

    private static SvgaColor ParseColor(ReadOnlySpan<byte> data)
    {
        float r = 0, g = 0, b = 0, a = 0;
        var reader = new ProtoReader(data);
        while (reader.TryReadTag(out var field, out var wire))
        {
            switch (field)
            {
                case 1:
                    Require(wire, 5, "colour.r");
                    r = reader.ReadFloat(wire);
                    break;
                case 2:
                    Require(wire, 5, "colour.g");
                    g = reader.ReadFloat(wire);
                    break;
                case 3:
                    Require(wire, 5, "colour.b");
                    b = reader.ReadFloat(wire);
                    break;
                case 4:
                    Require(wire, 5, "colour.a");
                    a = reader.ReadFloat(wire);
                    break;
                default:
                    reader.SkipUnknown(field, wire);
                    break;
            }
        }
        return new SvgaColor(r, g, b, a);
    }

    private static SvgaAudio ParseAudio(ReadOnlySpan<byte> data)
    {
        var key = "";
        int startFrame = 0, endFrame = 0, startTime = 0, totalTime = 0;
        var reader = new ProtoReader(data);
        while (reader.TryReadTag(out var field, out var wire))
        {
            switch (field)
            {
                case 1:
                    key = reader.ReadString(wire, "audioKey");
                    break;
                case 2:
                    Require(wire, 0, "startFrame");
                    startFrame = reader.ReadInt32(wire);
                    break;
                case 3:
                    Require(wire, 0, "endFrame");
                    endFrame = reader.ReadInt32(wire);
                    break;
                case 4:
                    Require(wire, 0, "startTime");
                    startTime = reader.ReadInt32(wire);
                    break;
                case 5:
                    Require(wire, 0, "totalTime");
                    totalTime = reader.ReadInt32(wire);
                    break;
                default:
                    reader.SkipUnknown(field, wire);
                    break;
            }
        }
        return new SvgaAudio
        {
            AudioKey = key,
            StartFrame = startFrame,
            EndFrame = endFrame,
            StartTime = startTime,
            TotalTime = totalTime,
        };
    }

    private static void Require(int actual, int expected, string name)
    {
        if (actual != expected)
            throw Svga.Refuse($"The SVGA protobuf field '{name}' has the wrong wire type.");
    }

    /// <summary>Bounds-checked walk over one protobuf message.</summary>
    private ref struct ProtoReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _position;

        public bool TryReadTag(out int field, out int wire)
        {
            if (_position >= _data.Length)
            {
                field = 0;
                wire = 0;
                return false;
            }
            var tag = ReadVarint();
            wire = (int)(tag & 7);
            var number = tag >> 3;
            if (number == 0 || number > 536_870_911)
                throw Svga.Refuse("The SVGA protobuf has an invalid field number.");
            if (wire is 3 or 4 or > 5)
                throw Svga.Refuse("The SVGA protobuf uses an unsupported wire type.");
            field = (int)number;
            return true;
        }

        public ulong ReadUInt64(int wire)
        {
            Require(wire, 0, "integer");
            return ReadVarint();
        }

        public int ReadInt32(int wire)
        {
            Require(wire, 0, "integer");
            return unchecked((int)(uint)ReadVarint());
        }

        public float ReadFloat(int wire)
        {
            Require(wire, 5, "float");
            if (_position + 4 > _data.Length)
                throw Svga.Refuse("The SVGA protobuf is cut off inside a number.");
            var value = BinaryPrimitives.ReadSingleLittleEndian(_data[_position..]);
            _position += 4;
            return value;
        }

        public ReadOnlySpan<byte> ReadMessage(int wire)
        {
            Require(wire, 2, "message");
            return ReadLengthDelimited();
        }

        public ReadOnlySpan<byte> ReadBytes(int wire)
        {
            Require(wire, 2, "bytes");
            return ReadLengthDelimited();
        }

        public string ReadString(int wire, string name)
        {
            Require(wire, 2, name);
            var bytes = ReadLengthDelimited();
            if (bytes.Length > Svga.MaxTextLength)
                throw Svga.Refuse($"The SVGA protobuf field '{name}' is too long.");
            try
            {
                return StrictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException ex)
            {
                throw Svga.Refuse($"The SVGA protobuf field '{name}' is not valid UTF-8.", ex);
            }
        }

        public void SkipUnknown(int field, int wire)
        {
            switch (wire)
            {
                case 0:
                    ReadVarint();
                    break;
                case 1:
                    SkipBytes(8);
                    break;
                case 2:
                    var length = ReadLength();
                    SkipBytes(length);
                    break;
                case 5:
                    SkipBytes(4);
                    break;
                default:
                    throw Svga.Refuse($"The SVGA protobuf field {field} has an unsupported wire type ({wire}).");
            }
        }

        private ReadOnlySpan<byte> ReadLengthDelimited()
        {
            var length = ReadLength();
            if (length > _data.Length - _position)
                throw Svga.Refuse("The SVGA protobuf is cut off inside a length-delimited field.");
            var slice = _data.Slice(_position, length);
            _position += length;
            return slice;
        }

        private int ReadLength()
        {
            var value = ReadVarint();
            if (value > (ulong)(_data.Length - _position) || value > int.MaxValue)
                throw Svga.Refuse("The SVGA protobuf is cut off inside a length-delimited field.");
            return (int)value;
        }

        private void SkipBytes(int count)
        {
            if (count < 0 || count > _data.Length - _position)
                throw Svga.Refuse("The SVGA protobuf is cut off inside a field.");
            _position += count;
        }

        private ulong ReadVarint()
        {
            ulong result = 0;
            for (var shift = 0; shift < 70; shift += 7)
            {
                if (_position >= _data.Length)
                    throw Svga.Refuse("The SVGA protobuf is cut off inside a number.");
                var value = _data[_position++];
                if (shift == 63 && (value & 0xFE) != 0)
                    throw Svga.Refuse("The SVGA protobuf has an oversized varint.");
                result |= (ulong)(value & 0x7F) << shift;
                if ((value & 0x80) == 0)
                    return result;
            }
            throw Svga.Refuse("The SVGA protobuf has an oversized varint.");
        }
    }
}
