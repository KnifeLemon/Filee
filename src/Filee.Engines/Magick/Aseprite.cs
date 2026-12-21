// Aseprite and LibreSprite sprites (.aseprite, #2351), as Aseprite saves them: 32-bit RGBA, 16-bit grayscale or 8-bit
// indexed pixels; raw, zlib-compressed or linked cels; layers (in a hierarchy of groups) with their opacity and blend
// modes; frames with their own durations. Read by Filee itself: ImageMagick's Aseprite coder refuses valid files with
// cels larger than the canvas, draws every blend mode as Normal and drops the frame durations.
//
// Cels are clipped to the canvas at their own position and stacked by layer and z-index. A group's layers are drawn
// straight onto the sprite, unless its header says groups are composited on their own. Reference layers are left out.
// Tilemap layers and cels are refused
// with a message (Filee doesn't decode tilesets yet), never skipped. Every length, count and size is checked before
// anything is allocated, and the decoded pixels of the sprite are bounded as for the other Filee readers.
using System.Buffers.Binary;
using System.IO.Compression;
using ImageMagick;

namespace Filee.Engines.Magick;

internal static class Aseprite
{
    /// <summary>The longest side the format stores (16-bit dimensions in the header and in cels).</summary>
    internal const int MaxSide = 65_535;

    /// <summary>The most pixels Filee reads from one sprite (width x height), as for a Paint.NET or BLP picture: 1 GB of RGBA.</summary>
    internal const long MaxPixels = PaintNet.MaxPixels;

    /// <summary>The most pixels read across all frames of one sprite: the decoded frames are held in memory together.</summary>
    internal const long MaxTotalPixels = MaxPixels;

    /// <summary>The most pixels all cels of one sprite may decode to together (a sprite may hold many large cels).</summary>
    private const long MaxCelsPixels = MaxPixels;

    /// <summary>
    /// The most drawing Filee does for one sprite, in pixels gone over: four times the pixel budget. Without it a small
    /// file could draw one large cel thousands of times, through links to it.
    /// </summary>
    internal const long MaxDrawWork = 4 * MaxPixels;

    private const int MaxFrames = 4_096;
    private const int MaxLayers = 4_096;
    private const int MaxGroupDepth = 32;
    private const int MaxChunks = 65_536;
    private const int MaxCels = 32_768;
    private const int MaxPaletteEvents = 65_536;
    private const int HeaderSize = 128, FrameHeaderSize = 16, ChunkHeaderSize = 6;
    private const long MaxFileBytes = 1L << 30;

    private const byte FlagLayerVisible = 0x01, FlagLayerBackground = 0x08, FlagLayerReference = 0x40;
    private const uint FlagLayerOpacity = 1, FlagCompositeGroups = 2; // in the file's header
    private const byte LayerTypeNormal = 0, LayerTypeGroup = 1, LayerTypeTilemap = 2;
    private const byte CelTypeRaw = 0, CelTypeLinked = 1, CelTypeCompressed = 2, CelTypeTilemap = 3;
    private const int MaxBlend = 18;

    /// <summary>A decoded frame: its straight RGBA pixels and its duration in milliseconds, as the file stores it.</summary>
    internal readonly record struct Frame(byte[] Rgba, uint DelayMs);

    /// <summary>Reads the Aseprite sprite at <paramref name="path"/> into one image per frame.</summary>
    /// <exception cref="InvalidDataException">The file isn't an Aseprite sprite Filee can read, or it is damaged.</exception>
    public static MagickImageCollection Read(string path, CancellationToken cancellationToken = default)
    {
        if (new FileInfo(path).Length > MaxFileBytes)
            throw Refuse("The Aseprite file is too large to read.");
        var data = File.ReadAllBytes(path);
        var (width, height, frames) = Decode(data, cancellationToken);
        var images = new MagickImageCollection();
        try
        {
            for (var i = 0; i < frames.Count; i++)
            {
                var frame = frames[i];
                var image = new MagickImage();
                try
                {
                    image.ReadPixels(frame.Rgba, new PixelReadSettings((uint)width, (uint)height, StorageType.Char, PixelMapping.RGBA));
                    frames[i] = default; // the pixels live in the ImageMagick image now
                    image.Page = new MagickGeometry(0, 0, (uint)width, (uint)height);
                    image.AnimationTicksPerSecond = 1000;
                    image.AnimationDelay = frame.DelayMs;
                    image.AnimationIterations = 0;
                    image.GifDisposeMethod = GifDisposeMethod.Background;
                }
                catch
                {
                    image.Dispose();
                    throw;
                }
                images.Add(image);
            }
            return images;
        }
        catch
        {
            images.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Decodes an Aseprite file into the straight RGBA pixels of each frame (top row first), with its duration in
    /// milliseconds.
    /// </summary>
    internal static (int Width, int Height, List<Frame> Frames) Decode(ReadOnlySpan<byte> data,
        CancellationToken cancellationToken = default)
    {
        if (data.Length < HeaderSize)
            throw Refuse("The Aseprite file is too short to hold its header.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(data) != (uint)data.Length)
            throw Refuse("The Aseprite file is cut off or has extra bytes: its header states another size.");
        if (BinaryPrimitives.ReadUInt16LittleEndian(data[4..]) != 0xA5E0)
            throw Refuse("This is not an Aseprite sprite (no A5E0 magic in its header).");

        int frameCount = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
        int width = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(data[10..]);
        int depth = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(data[14..]);
        int speed = BinaryPrimitives.ReadUInt16LittleEndian(data[18..]);
        byte transparentIndex = data[28];

        if (frameCount < 1 || frameCount > MaxFrames)
            throw Refuse($"The sprite has {frameCount} frames; Filee reads 1 to {MaxFrames}.");
        if (width < 1 || height < 1 || width > MaxSide || height > MaxSide || !FitsBudget(width, height))
            throw Refuse($"The sprite is too large to read ({width} x {height}).");
        if ((long)frameCount * width * height > MaxTotalPixels)
            throw Refuse($"The sprite has too many pixels across its {frameCount} frames ({width} x {height}).");
        if (depth is not (8 or 16 or 32))
            throw Refuse($"Unsupported Aseprite color depth ({depth} bits).");

        var layers = new List<Layer>();
        var frameCels = new List<Cel>[frameCount];
        var paletteEvents = new List<PaletteEvent>[frameCount];
        var durations = new int[frameCount];
        var hasNewPalette = false;
        long decodedPixels = 0;
        var chunkBudget = 0;
        var celBudget = 0;
        var paletteBudget = 0;
        var position = HeaderSize;
        for (var frameIndex = 0; frameIndex < frameCount; frameIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            frameCels[frameIndex] = [];
            paletteEvents[frameIndex] = [];
            if (position + FrameHeaderSize > data.Length)
                throw Refuse("The Aseprite file is cut off inside a frame header.");
            long frameSize = BinaryPrimitives.ReadUInt32LittleEndian(data[position..]);
            if (BinaryPrimitives.ReadUInt16LittleEndian(data[(position + 4)..]) != 0xF1FA)
                throw Refuse("The Aseprite file has a frame without its F1FA magic.");
            if (frameSize < FrameHeaderSize || frameSize > data.Length - position)
                throw Refuse("The Aseprite file is cut off or a frame states a wrong size.");
            int oldChunks = BinaryPrimitives.ReadUInt16LittleEndian(data[(position + 6)..]);
            int duration = BinaryPrimitives.ReadUInt16LittleEndian(data[(position + 8)..]);
            long newChunks = BinaryPrimitives.ReadUInt32LittleEndian(data[(position + 12)..]);
            long chunkCount = newChunks != 0 ? newChunks : oldChunks;
            if (chunkCount > MaxChunks)
                throw Refuse("The Aseprite file has more chunks than Filee reads.");
            chunkBudget += (int)chunkCount;
            if (chunkBudget > MaxChunks)
                throw Refuse("The Aseprite file has more chunks than Filee reads.");
            var frameEnd = position + (int)frameSize;
            durations[frameIndex] = duration != 0 ? duration : speed != 0 ? speed : 100;

            var cursor = position + FrameHeaderSize;
            for (long chunkIndex = 0; chunkIndex < chunkCount; chunkIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (cursor + ChunkHeaderSize > frameEnd)
                    throw Refuse("The Aseprite file is cut off inside a frame: chunks are missing.");
                long chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(data[cursor..]);
                int chunkType = BinaryPrimitives.ReadUInt16LittleEndian(data[(cursor + 4)..]);
                if (chunkSize < ChunkHeaderSize || chunkSize > frameEnd - cursor)
                    throw Refuse("The Aseprite file is cut off or a chunk states a wrong size.");
                var payload = data.Slice(cursor + ChunkHeaderSize, (int)chunkSize - ChunkHeaderSize);
                switch (chunkType)
                {
                    case 0x2004 when frameIndex == 0:
                        if (layers.Count >= MaxLayers)
                            throw Refuse($"The sprite has more than {MaxLayers} layers.");
                        layers.Add(ReadLayer(payload));
                        break;
                    case 0x2005:
                        if (++celBudget > MaxCels)
                            throw Refuse($"The sprite has more than {MaxCels} cels.");
                        frameCels[frameIndex].Add(ReadCel(payload, depth, ref decodedPixels, cancellationToken));
                        break;
                    case 0x2019 when depth == 8:
                        if (++paletteBudget > MaxPaletteEvents)
                            throw Refuse($"The sprite has more than {MaxPaletteEvents} palette chunks.");
                        paletteEvents[frameIndex].Add(ReadNewPalette(payload));
                        hasNewPalette = true;
                        break;
                    case 0x0004 or 0x0011 when depth == 8:
                        if (++paletteBudget > MaxPaletteEvents)
                            throw Refuse($"The sprite has more than {MaxPaletteEvents} palette chunks.");
                        paletteEvents[frameIndex].Add(ReadOldPalette(payload, shift: chunkType == 0x0011 ? 2 : 0));
                        break;
                    default:
                        break; // layers after frame 0, color profiles, tags, slices, tilesets, user data: nothing to draw
                }
                cursor += (int)chunkSize;
            }
            position = frameEnd;
        }
        if (position != data.Length)
            throw Refuse("The Aseprite file has bytes after its last frame.");
        if (layers.Count == 0)
            throw Refuse("The Aseprite sprite has no layers.");
        if (layers.Count > MaxLayers)
            throw Refuse($"The sprite has {layers.Count} layers; Filee reads up to {MaxLayers}.");
        foreach (var layer in layers)
        {
            if (layer.Type == LayerTypeTilemap)
                throw Refuse("This Aseprite sprite uses a tilemap layer, which Filee can't read yet.");
            if (layer.Type is not (LayerTypeNormal or LayerTypeGroup))
                throw Refuse("The Aseprite sprite has a layer of an unknown type.");
            if (layer.Blend > MaxBlend)
                throw Refuse($"Unsupported Aseprite blend mode ({layer.Blend}).");
        }
        var tree = BuildTree(layers);
        foreach (var cels in frameCels)
        {
            foreach (var cel in cels)
            {
                if (cel.Type == CelTypeTilemap)
                    throw Refuse("This Aseprite sprite uses a tilemap cel, which Filee can't read yet.");
                if (cel.Layer >= layers.Count)
                    throw Refuse($"A cel refers to layer {cel.Layer}, which the sprite doesn't have.");
                if (layers[cel.Layer].Type != LayerTypeNormal)
                    throw Refuse($"A cel refers to layer {cel.Layer}, which is not a picture layer.");
                if (cel.Type == CelTypeLinked && (cel.LinkFrame < 0 || cel.LinkFrame >= frameCount))
                    throw Refuse($"A linked cel refers to frame {cel.LinkFrame}, which the sprite doesn't have.");
            }
        }

        // Palettes: the old chunks are ignored when the file has a new one (Aseprite 1.1 saves both), and each frame
        // sees the palette as it stood at that frame, as a sprite may animate its palette.
        var palette = DefaultPalette();
        var frames = new List<Frame>(frameCount);
        // Groups composited on their own need a canvas per level; otherwise all is drawn on the frame's.
        var depthOfGroups = (flags & FlagCompositeGroups) != 0 ? Depth(tree, 0) : 0;
        if (depthOfGroups > MaxGroupDepth || (long)(depthOfGroups + 1) * width * height > 4 * MaxPixels)
            throw Refuse("The sprite's layer groups are too deep for its size.");
        var renderer = new Renderer(width, height, depth, palette, transparentIndex, flags, frameCels, cancellationToken);
        if (renderer.Work(tree) > MaxDrawWork)
            throw Refuse("The sprite has too many large layers to draw.");
        for (var frameIndex = 0; frameIndex < frameCount; frameIndex++)
        {
            if (depth == 8)
            {
                foreach (var change in paletteEvents[frameIndex])
                {
                    if (hasNewPalette != (change.Kind == PaletteKind.New))
                        continue;
                    change.Apply(palette);
                }
            }
            var rgba = renderer.Render(tree, frameIndex);
            frames.Add(new Frame(rgba, (uint)durations[frameIndex]));
        }
        return (width, height, frames);
    }

    private static bool FitsBudget(int width, int height) => (long)width * height <= MaxPixels;

    private static InvalidDataException Refuse(string message) => new(message);

    private sealed record Layer(ushort Flags, int Type, int ChildLevel, int Blend, int Opacity)
    {
        public bool Visible => (Flags & FlagLayerVisible) != 0;
        public bool Background => (Flags & FlagLayerBackground) != 0;
        public bool Reference => (Flags & FlagLayerReference) != 0;
    }

    private sealed class Cel
    {
        public int Layer, X, Y, Width, Height, Z, Opacity, Type, LinkFrame;
        public byte[]? Pixels;
    }

    private static Layer ReadLayer(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 18)
            throw Refuse("A layer chunk of the Aseprite file is cut off.");
        int flags = BinaryPrimitives.ReadUInt16LittleEndian(payload);
        int type = BinaryPrimitives.ReadUInt16LittleEndian(payload[2..]);
        int childLevel = BinaryPrimitives.ReadUInt16LittleEndian(payload[4..]);
        int blend = BinaryPrimitives.ReadUInt16LittleEndian(payload[10..]);
        int opacity = payload[12];
        int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(payload[16..]);
        if (18 + nameLength > payload.Length)
            throw Refuse("A layer chunk of the Aseprite file is cut off inside its name.");
        if (type == LayerTypeTilemap && 18 + nameLength + 4 > payload.Length)
            throw Refuse("A tilemap layer chunk of the Aseprite file is cut off before its tileset.");
        if (type is not (LayerTypeNormal or LayerTypeGroup or LayerTypeTilemap))
            throw Refuse("The Aseprite sprite has a layer of an unknown type.");
        if (childLevel > MaxGroupDepth)
            throw Refuse($"The Aseprite sprite nests its layers deeper than {MaxGroupDepth} groups.");
        return new Layer((ushort)flags, type, childLevel, blend, opacity);
    }

    private static Cel ReadCel(ReadOnlySpan<byte> payload, int depth, ref long decodedPixels, CancellationToken cancellationToken)
    {
        if (payload.Length < 16)
            throw Refuse("A cel chunk of the Aseprite file is cut off.");
        var cel = new Cel
        {
            Layer = BinaryPrimitives.ReadUInt16LittleEndian(payload),
            X = BinaryPrimitives.ReadInt16LittleEndian(payload[2..]),
            Y = BinaryPrimitives.ReadInt16LittleEndian(payload[4..]),
            Opacity = payload[6],
            Type = BinaryPrimitives.ReadUInt16LittleEndian(payload[7..]),
            Z = BinaryPrimitives.ReadInt16LittleEndian(payload[9..]),
        };
        if (cel.Type == CelTypeLinked)
        {
            if (payload.Length < 18)
                throw Refuse("A linked cel of the Aseprite file is cut off.");
            cel.LinkFrame = BinaryPrimitives.ReadInt16LittleEndian(payload[16..]);
            return cel;
        }
        if (cel.Type is not (CelTypeRaw or CelTypeCompressed or CelTypeTilemap))
            throw Refuse($"Unsupported Aseprite cel type ({cel.Type}).");
        if (cel.Type == CelTypeTilemap)
            return cel; // refused after the frames are read, with the sprite's message
        if (payload.Length < 20)
            throw Refuse("A cel of the Aseprite file is cut off before its size.");
        int width = BinaryPrimitives.ReadUInt16LittleEndian(payload[16..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(payload[18..]);
        cel.Width = width;
        cel.Height = height;
        if (width == 0 || height == 0)
            return cel;
        long pixels = (long)width * height;
        if (pixels > MaxPixels || (decodedPixels += pixels) > MaxCelsPixels)
            throw Refuse($"The sprite has too many cel pixels to read ({width} x {height} in one cel).");
        var expected = (int)(pixels * (depth / 8));
        var body = payload[20..];
        if (cel.Type == CelTypeRaw)
        {
            if (body.Length < expected)
                throw Refuse("A raw cel of the Aseprite file is cut off.");
            cel.Pixels = body[..expected].ToArray();
            return cel;
        }
        if (body.Length == 0)
            throw Refuse("A compressed cel of the Aseprite file is empty.");
        cel.Pixels = Inflate(body, expected, cancellationToken);
        return cel;
    }

    /// <summary>Decompresses one zlib cel into exactly <paramref name="expected"/> bytes; more or fewer is damage.</summary>
    private static byte[] Inflate(ReadOnlySpan<byte> body, int expected, CancellationToken cancellationToken)
    {
        var buffer = new byte[expected];
        try
        {
            using var input = new MemoryStream(body.ToArray(), writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            var read = 0;
            while (read < expected)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var got = zlib.Read(buffer, read, expected - read);
                if (got == 0)
                    throw Refuse("A compressed cel of the Aseprite file unpacks to fewer pixels than its size.");
                read += got;
            }
            if (zlib.ReadByte() != -1)
                throw Refuse("A compressed cel of the Aseprite file unpacks to more pixels than its size.");
            return buffer;
        }
        catch (InvalidDataException)
        {
            throw Refuse("A compressed cel of the Aseprite file is damaged.");
        }
    }

    // ---- palettes ---------------------------------------------------------------------------------------------

    private enum PaletteKind { New, Old }

    private sealed class PaletteEvent(PaletteKind kind)
    {
        public PaletteKind Kind { get; } = kind;
        public int[] Indexes { get; init; } = [];
        public byte[] Colors { get; init; } = [];
        public void Apply(byte[] palette)
        {
            for (var i = 0; i < Indexes.Length; i++)
                Colors.AsSpan(i * 4, 4).CopyTo(palette.AsSpan(Indexes[i] * 4, 4));
        }
    }

    private static byte[] DefaultPalette()
    {
        var palette = new byte[256 * 4];
        for (var i = 0; i < 256; i++)
        {
            palette[i * 4] = palette[i * 4 + 1] = palette[i * 4 + 2] = (byte)i;
            palette[i * 4 + 3] = 255;
        }
        return palette;
    }

    private static PaletteEvent ReadNewPalette(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 20)
            throw Refuse("A palette chunk of the Aseprite file is cut off.");
        long size = BinaryPrimitives.ReadUInt32LittleEndian(payload);
        long first = BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]);
        long last = BinaryPrimitives.ReadUInt32LittleEndian(payload[8..]);
        if (size is < 1 or > 256 || first > last || last >= 256)
            throw Refuse($"A palette chunk of the Aseprite file is out of range ({first}..{last} of {size}).");
        var colors = new byte[(last - first + 1) * 4];
        var offset = 20;
        for (var i = 0; i < last - first + 1; i++)
        {
            if (offset + 6 > payload.Length)
                throw Refuse("A palette chunk of the Aseprite file is cut off.");
            int entryFlags = BinaryPrimitives.ReadUInt16LittleEndian(payload[offset..]);
            var index = i * 4;
            colors[index] = payload[offset + 2];
            colors[index + 1] = payload[offset + 3];
            colors[index + 2] = payload[offset + 4];
            colors[index + 3] = payload[offset + 5];
            offset += 6;
            if ((entryFlags & 1) != 0)
            {
                if (offset + 2 > payload.Length)
                    throw Refuse("A palette entry name of the Aseprite file is cut off.");
                int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(payload[offset..]);
                offset += 2 + nameLength;
                if (offset > payload.Length)
                    throw Refuse("A palette entry name of the Aseprite file is cut off.");
            }
        }
        return new PaletteEvent(PaletteKind.New) { Indexes = Enumerable.Range((int)first, (int)(last - first + 1)).ToArray(), Colors = colors };
    }

    private static PaletteEvent ReadOldPalette(ReadOnlySpan<byte> payload, int shift)
    {
        if (payload.Length < 2)
            throw Refuse("An old palette chunk of the Aseprite file is cut off.");
        var indexes = new List<int>();
        var colors = new List<byte>();
        int packets = BinaryPrimitives.ReadUInt16LittleEndian(payload);
        var offset = 2;
        var index = 0;
        for (var packet = 0; packet < packets; packet++)
        {
            if (offset + 2 > payload.Length)
                throw Refuse("An old palette chunk of the Aseprite file is cut off.");
            index += payload[offset++];
            int count = payload[offset++];
            if (count == 0)
                count = 256;
            if (offset + count * 3 > payload.Length || index + count > 256)
                throw Refuse("An old palette chunk of the Aseprite file is out of range.");
            for (var i = 0; i < count; i++, index++)
            {
                indexes.Add(index);
                colors.Add(Scale(payload[offset], shift));
                colors.Add(Scale(payload[offset + 1], shift));
                colors.Add(Scale(payload[offset + 2], shift));
                colors.Add(255);
                offset += 3;
            }
        }
        return new PaletteEvent(PaletteKind.Old) { Indexes = indexes.ToArray(), Colors = colors.ToArray() };
    }

    private static byte Scale(byte value, int shift) => shift == 0 ? value : (byte)((value << shift) | (value >> (6 - shift)));

    // ---- layer hierarchy --------------------------------------------------------------------------------------

    private sealed class Node(int index, Layer layer)
    {
        public int Index { get; } = index;
        public Layer Layer { get; } = layer;
        public List<Node> Children { get; } = [];
    }

    private static List<Node> BuildTree(List<Layer> layers)
    {
        var roots = new List<Node>();
        var path = new List<Node>();
        for (var i = 0; i < layers.Count; i++)
        {
            var layer = layers[i];
            var level = (int)layer.ChildLevel;
            if (level > path.Count)
                throw Refuse($"Layer {i} of the Aseprite sprite sits at child level {level}, which skips a parent.");
            while (path.Count > level)
                path.RemoveAt(path.Count - 1);
            // A child that names a non-group parent is drawn with that parent, at the enclosing group's level.
            var parentLevel = path.Count - 1;
            while (parentLevel >= 0 && path[parentLevel].Layer.Type != LayerTypeGroup)
                parentLevel--;
            var node = new Node(i, layer);
            if (parentLevel < 0)
                roots.Add(node);
            else
                path[parentLevel].Children.Add(node);
            if (parentLevel + 1 == path.Count)
            {
                path.Add(node);
            }
            else
            {
                path.RemoveRange(parentLevel + 1, path.Count - parentLevel - 1);
                path.Add(node);
            }
        }
        return roots;
    }

    private static int Depth(List<Node> nodes, int depth)
    {
        var deepest = depth;
        foreach (var node in nodes)
        {
            if (node.Layer.Type != LayerTypeGroup)
                continue;
            deepest = Math.Max(deepest, Depth(node.Children, depth + 1));
        }
        return deepest;
    }

    // ---- rendering --------------------------------------------------------------------------------------------

    private sealed class Renderer(
        int width, int height, int depth, byte[] palette, byte transparentIndex, uint flags,
        List<Cel>[] frameCels, CancellationToken cancellationToken)
    {
        private readonly int _bytesPerPixel = depth / 8;

        /// <summary>
        /// One thing drawn onto a canvas, in its place: a cel, or (when the sprite says groups are composited on their
        /// own) a group with what is drawn into it first.
        /// </summary>
        private sealed record Step(int LayerIndex, int Z, Layer Layer, Cel? Cel, List<Step>? Group);

        /// <summary>Whether a group is drawn on a canvas of its own, then onto the sprite with its opacity and blend mode.</summary>
        private bool GroupsApart => (flags & FlagCompositeGroups) != 0;

        /// <summary>The pixels drawing every frame goes over: the visible part of each cel, and the canvas for each group drawn apart.</summary>
        public long Work(List<Node> roots)
        {
            long work = 0;
            for (var frame = 0; frame < frameCels.Length; frame++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Count(Plan(roots, frame));
            }
            return work;

            void Count(List<Step> steps)
            {
                foreach (var step in steps)
                {
                    if (step.Group is { } group)
                    {
                        work += (long)width * height;
                        Count(group);
                    }
                    else
                    {
                        var (left, top, right, bottom) = OnCanvas(step.Cel!);
                        work += (long)(right - left) * (bottom - top);
                    }
                }
            }
        }

        public byte[] Render(List<Node> roots, int frameIndex)
        {
            var canvas = new byte[width * height * 4];
            Draw(Plan(roots, frameIndex), canvas);
            return canvas;
        }

        /// <summary>What a frame draws, back to front.</summary>
        private List<Step> Plan(List<Node> roots, int frameIndex)
        {
            var byLayer = new Dictionary<int, List<Cel>>();
            foreach (var cel in frameCels[frameIndex])
            {
                if (!byLayer.TryGetValue(cel.Layer, out var list))
                    byLayer[cel.Layer] = list = [];
                list.Add(cel);
            }
            return Plan(roots, byLayer, frameIndex);
        }

        private List<Step> Plan(List<Node> nodes, Dictionary<int, List<Cel>> byLayer, int frameIndex)
        {
            var steps = new List<Step>();
            Add(nodes);
            // A cel is drawn at its layer's place in the whole sprite plus its z-index; where two meet, the one with the
            // higher z-index goes on top.
            return [.. steps.OrderBy(step => step.LayerIndex + step.Z).ThenBy(step => step.Z)];

            void Add(List<Node> children)
            {
                foreach (var node in children)
                {
                    // A hidden group hides what it holds. Reference layers are guides to draw over, not part of the picture.
                    if (!node.Layer.Visible || node.Layer.Reference)
                        continue;
                    if (node.Layer.Type == LayerTypeGroup)
                    {
                        if (!GroupsApart)
                            Add(node.Children);
                        else if (Plan(node.Children, byLayer, frameIndex) is { Count: > 0 } group)
                            steps.Add(new Step(node.Index, 0, node.Layer, null, group));
                        continue;
                    }
                    foreach (var cel in byLayer.GetValueOrDefault(node.Index, []))
                    {
                        var image = Resolve(cel, frameIndex);
                        var (left, top, right, bottom) = OnCanvas(image);
                        if (image.Pixels is not null && left < right && top < bottom)
                            steps.Add(new Step(node.Index, cel.Z, node.Layer, image, null));
                    }
                }
            }
        }

        private void Draw(List<Step> steps, byte[] target)
        {
            foreach (var step in steps)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (step.Group is { } group)
                {
                    var canvas = new byte[target.Length];
                    Draw(group, canvas);
                    Composite(target, canvas, step.Layer.Opacity, step.Layer.Blend);
                }
                else
                {
                    DrawCel(target, step.Cel!, step.Layer);
                }
            }
        }

        /// <summary>The part of the canvas a cel covers.</summary>
        private (int Left, int Top, int Right, int Bottom) OnCanvas(Cel cel) =>
            (Math.Clamp(cel.X, 0, width), Math.Clamp(cel.Y, 0, height),
                Math.Clamp(cel.X + cel.Width, 0, width), Math.Clamp(cel.Y + cel.Height, 0, height));

        private void DrawCel(byte[] target, Cel image, Layer layer)
        {
            var layerOpacity = (flags & FlagLayerOpacity) != 0 ? layer.Opacity : 255;
            var alphaScale = image.Opacity * layerOpacity / (255.0 * 255.0);
            var (left, top, right, bottom) = OnCanvas(image);
            var pixels = image.Pixels!;
            for (var y = top; y < bottom; y++)
            {
                if ((y & 0x3F) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                var cy = y - image.Y;
                for (var cx = left - image.X; cx < right - image.X; cx++)
                {
                    var source = ((long)cy * image.Width + cx) * _bytesPerPixel;
                    double r, g, b, alpha;
                    if (depth == 32)
                    {
                        r = pixels[source] / 255.0;
                        g = pixels[source + 1] / 255.0;
                        b = pixels[source + 2] / 255.0;
                        alpha = pixels[source + 3];
                    }
                    else if (depth == 16)
                    {
                        r = g = b = pixels[source] / 255.0;
                        alpha = pixels[source + 1];
                    }
                    else
                    {
                        var index = pixels[source];
                        var entry = index * 4;
                        r = palette[entry] / 255.0;
                        g = palette[entry + 1] / 255.0;
                        b = palette[entry + 2] / 255.0;
                        // The header's palette entry is transparent in every layer but a background layer, whose
                        // pixels are opaque however they are indexed.
                        alpha = layer.Background ? 255 : index == transparentIndex ? 0 : palette[entry + 3];
                    }
                    var sa = alpha * alphaScale / 255.0;
                    if (sa <= 0)
                        continue;
                    var destination = (y * width + (image.X + cx)) * 4;
                    if (layer.Blend == 0 && sa >= 1)
                    {
                        target[destination] = ToByte(r);
                        target[destination + 1] = ToByte(g);
                        target[destination + 2] = ToByte(b);
                        target[destination + 3] = 255;
                        continue;
                    }
                    BlendPixel(target, destination, r, g, b, sa, layer.Blend);
                }
            }
        }

        /// <summary>The image a cel shows: its own, or the one it links to, following links to the frame that holds it.</summary>
        private Cel Resolve(Cel cel, int frameIndex)
        {
            if (cel.Type != CelTypeLinked)
                return cel;
            var seen = new HashSet<(int Frame, int Layer)> { (frameIndex, cel.Layer) };
            var current = cel;
            while (current.Type == CelTypeLinked)
            {
                var frame = current.LinkFrame;
                if (!seen.Add((frame, current.Layer)))
                    throw Refuse("A linked cel of the Aseprite file links in a circle.");
                Cel? next = null;
                foreach (var candidate in frameCels[frame])
                {
                    if (candidate.Layer == current.Layer)
                    {
                        next = candidate;
                        break;
                    }
                }
                if (next is null)
                    throw Refuse($"A linked cel of the Aseprite file refers to frame {frame}, which has no cel for its layer.");
                current = next;
                if (seen.Count > frameCels.Length)
                    throw Refuse("A linked cel of the Aseprite file links through more frames than the sprite has.");
            }
            if (current.Pixels is null || current.Width <= 0 || current.Height <= 0)
                throw Refuse("A linked cel of the Aseprite file refers to a cel without pixels.");
            // The linked cel keeps its own position and opacity; the pixels and their size come from its target.
            return new Cel
            {
                Layer = cel.Layer,
                X = cel.X,
                Y = cel.Y,
                Z = cel.Z,
                Opacity = cel.Opacity,
                Type = cel.Type,
                Width = current.Width,
                Height = current.Height,
                Pixels = current.Pixels,
            };
        }

        private void Composite(byte[] target, byte[] source, int opacity, int blend)
        {
            if (opacity <= 0)
                return;
            var scale = opacity / 255.0;
            for (var offset = 0; offset < source.Length; offset += 4)
            {
                var alpha = source[offset + 3];
                if (alpha == 0)
                    continue;
                BlendPixel(target, offset, source[offset] / 255.0, source[offset + 1] / 255.0, source[offset + 2] / 255.0,
                    alpha * scale / 255.0, blend);
            }
        }

        /// <summary>
        /// Draws a source pixel (straight colour, alpha 0..1) onto <paramref name="target"/> at <paramref name="d"/> in
        /// <paramref name="mode"/>: the W3C compositing formula, with Aseprite's blend functions between backdrop and
        /// source where both are present. Doubles and a rounded byte, as Aseprite's integer maths lands within a step.
        /// </summary>
        private static void BlendPixel(byte[] target, int d, double sr, double sg, double sb, double sa, int mode)
        {
            var da = target[d + 3] / 255.0;
            var ao = sa + da * (1 - sa);
            if (ao <= 0)
                return;
            double br, bg, bb;
            if (mode is >= 12 and <= 15)
                (br, bg, bb) = NonSeparable(mode, target[d] / 255.0, target[d + 1] / 255.0, target[d + 2] / 255.0, sr, sg, sb);
            else
            {
                br = BlendChannel(mode, target[d] / 255.0, sr);
                bg = BlendChannel(mode, target[d + 1] / 255.0, sg);
                bb = BlendChannel(mode, target[d + 2] / 255.0, sb);
            }
            var blendWeight = sa * da;
            var sourceWeight = sa * (1 - da);
            var backdropWeight = (1 - sa) * da;
            target[d] = ToByte((sourceWeight * sr + blendWeight * br + backdropWeight * (target[d] / 255.0)) / ao);
            target[d + 1] = ToByte((sourceWeight * sg + blendWeight * bg + backdropWeight * (target[d + 1] / 255.0)) / ao);
            target[d + 2] = ToByte((sourceWeight * sb + blendWeight * bb + backdropWeight * (target[d + 2] / 255.0)) / ao);
            target[d + 3] = ToByte(ao);
        }

        private static double BlendChannel(int mode, double cb, double cs) => mode switch
        {
            0 => cs,                                                          // Normal
            1 => cb * cs,                                                     // Multiply
            2 => cb + cs - cb * cs,                                           // Screen
            3 => cb <= 0.5 ? 2 * cb * cs : 1 - 2 * (1 - cb) * (1 - cs),       // Overlay
            4 => Math.Min(cb, cs),                                            // Darken
            5 => Math.Max(cb, cs),                                            // Lighten
            6 => cb <= 0 ? 0 : cs >= 1 ? 1 : Math.Min(1, cb / (1 - cs)),      // Color Dodge
            7 => cb >= 1 ? 1 : cs <= 0 ? 0 : 1 - Math.Min(1, (1 - cb) / cs),  // Color Burn
            8 => cs <= 0.5 ? 2 * cb * cs : 1 - 2 * (1 - cb) * (1 - cs),       // Hard Light
            9 => SoftLight(cb, cs),                                           // Soft Light
            10 => Math.Abs(cb - cs),                                          // Difference
            11 => cb + cs - 2 * cb * cs,                                      // Exclusion
            16 => Math.Min(1, cb + cs),                                       // Addition
            17 => Math.Max(0, cb - cs),                                       // Subtract
            18 => cb <= 0 ? 0 : cb >= cs ? 1 : cb / cs,                       // Divide
            _ => cs,
        };

        private static double SoftLight(double cb, double cs)
        {
            if (cs <= 0.5)
                return cb - (1 - 2 * cs) * cb * (1 - cb);
            var d = cb <= 0.25 ? ((16 * cb - 12) * cb + 4) * cb : Math.Sqrt(cb);
            return cb + (2 * cs - 1) * (d - cb);
        }

        private static (double R, double G, double B) NonSeparable(int mode, double br, double bg, double bb,
            double sr, double sg, double sb)
        {
            switch (mode)
            {
                case 12: // Hue: the source's hue with the backdrop's saturation and luminosity
                    {
                        var (r, g, b) = SetSat(sr, sg, sb, Sat(br, bg, bb));
                        return SetLum(r, g, b, Lum(br, bg, bb));
                    }
                case 13: // Saturation: the source's saturation with the backdrop's hue and luminosity
                    {
                        var (r, g, b) = SetSat(br, bg, bb, Sat(sr, sg, sb));
                        return SetLum(r, g, b, Lum(br, bg, bb));
                    }
                case 14: // Color: the source's hue and saturation with the backdrop's luminosity
                    return SetLum(sr, sg, sb, Lum(br, bg, bb));
                default: // Luminosity: the backdrop's hue and saturation with the source's luminosity
                    return SetLum(br, bg, bb, Lum(sr, sg, sb));
            }
        }

        private static double Lum(double r, double g, double b) => 0.3 * r + 0.59 * g + 0.11 * b;

        private static double Sat(double r, double g, double b) => Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));

        private static (double R, double G, double B) SetLum(double r, double g, double b, double l)
        {
            var d = l - Lum(r, g, b);
            r += d;
            g += d;
            b += d;
            var lum = Lum(r, g, b);
            var min = Math.Min(r, Math.Min(g, b));
            var max = Math.Max(r, Math.Max(g, b));
            if (min < 0)
            {
                r = lum + (r - lum) * lum / (lum - min);
                g = lum + (g - lum) * lum / (lum - min);
                b = lum + (b - lum) * lum / (lum - min);
            }
            else if (max > 1)
            {
                r = lum + (r - lum) * (1 - lum) / (max - lum);
                g = lum + (g - lum) * (1 - lum) / (max - lum);
                b = lum + (b - lum) * (1 - lum) / (max - lum);
            }
            return (r, g, b);
        }

        private static (double R, double G, double B) SetSat(double r, double g, double b, double s)
        {
            var min = Math.Min(r, Math.Min(g, b));
            var max = Math.Max(r, Math.Max(g, b));
            if (max <= min)
                return (0, 0, 0);
            return ((r - min) * s / (max - min), (g - min) * s / (max - min), (b - min) * s / (max - min));
        }

        private static byte ToByte(double value) => (byte)Math.Clamp((int)Math.Round(value * 255.0, MidpointRounding.AwayFromZero), 0, 255);
    }
}
