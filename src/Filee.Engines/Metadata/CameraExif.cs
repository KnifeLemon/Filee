// The EXIF of a camera RAW file, read by Filee itself (no ExifTool): the fields for the converted picture (ExifBlock)
// and what says the colour space of the camera's own JPEG. The container is told by its first bytes, not its name:
// - TIFF, as DNG, CR2, NEF, NRW, ARW, SR2, SRF, PEF, SRW, 3FR, FFF, IIQ, ERF, MEF, MOS, DCR and KDC are, and ORF, RW2
//   and RWL with a number of their own in place of TIFF's 42: the first directory and the EXIF and GPS ones it points
//   to. A Panasonic's (RW2) holds the camera's JPEG, whose EXIF fills in what the file's own lacks;
// - CR3: ISO boxes; moov holds Canon's uuid box, and that the directories as TIFF data of their own (CMT1 to CMT4);
// - RAF: the header says where the camera's JPEG is, and the JPEG has the EXIF;
// - MRW: blocks, one of which (TTW) is TIFF data;
// - X3F: a directory of sections at the end; a JPEG preview can have the EXIF (Foveon's format description). Older
//   Sigmas have none, as a Canon CRW hasn't: their fields are in a format of their own.
// The file is hostile until read: only headers, directories and the values taken are read (TiffReader, ExifBlock), every
// place is checked against the part of the file it is in, and what repeats has a limit.

using System.Buffers.Binary;

namespace Filee.Engines.Metadata;

/// <summary>What Filee's own reader finds in a camera RAW file.</summary>
internal sealed class CameraExif
{
    /// <summary>The most boxes of an ISO file, blocks of an MRW and sections of an X3F looked at, each.</summary>
    private const int MaxParts = 1024;

    /// <summary>The most segments of a JPEG looked at before its picture data.</summary>
    private const int MaxSegments = 256;

    /// <summary>The most directories looked at for the preview's colour space.</summary>
    private const int MaxDirectories = 32;

    /// <summary>The number of a TIFF header: TIFF's, Olympus' two and Panasonic's.</summary>
    private const ushort Tiff = 42, Olympus = 0x4F52, OlympusS = 0x5352, Panasonic = 0x55;

    private const ushort Make = 271, SubDirectories = 330, ExifPointer = 34665, GpsPointer = 34853, MakerNote = 37500,
        ColorSpace = 40961, InteropPointer = 40965, PreviewColorSpace = 50970, PanasonicJpeg = 0x2E;

    /// <summary>The box in a CR3's moov that holds its EXIF.</summary>
    private static readonly byte[] CanonBox =
        [0x85, 0xC0, 0xB6, 0x87, 0x82, 0x0F, 0x11, 0xE0, 0x81, 0x11, 0xF4, 0xCE, 0x46, 0x2B, 0x6A, 0x48];

    private const uint SRgb = 1, AdobeRgb = 2, Uncalibrated = 0xFFFF;

    private readonly CancellationToken _cancellationToken;
    private ExifBlock? _block;
    private uint? _colorSpace;
    private bool _adobeInterop;
    private uint? _previewColorSpace;
    private bool? _makerNoteSaysAdobe;

    private CameraExif(CancellationToken cancellationToken) => _cancellationToken = cancellationToken;

    /// <summary>
    /// Reads <paramref name="path"/>. A file whose container isn't known, or that has no EXIF where its container keeps
    /// it, gives one that says nothing. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> only
    /// when the file can't be opened or read.
    /// </summary>
    public static CameraExif Read(string path, CancellationToken cancellationToken = default)
    {
        using var file = File.OpenRead(path);
        return Read(file, cancellationToken);
    }

    internal static CameraExif Read(Stream file, CancellationToken cancellationToken = default)
    {
        var exif = new CameraExif(cancellationToken);
        exif.ReadContainer(ByteWindow.Whole(file));
        return exif;
    }

    /// <summary>The EXIF block for the converted picture, or null when the file gave no field for one.</summary>
    public byte[]? Block() => _block is { IsEmpty: false } block ? block.Write() : null;

    /// <summary>
    /// The camera's own fields were found, not only what the file says about itself (its maker, a copyright): another
    /// reader has nothing to add.
    /// </summary>
    public bool IsComplete => _block is { HasPhotoFields: true };

    /// <summary>
    /// Whether the camera's JPEG holds Adobe RGB, or null when nothing read here says. A DNG says what its preview holds,
    /// which decides. Otherwise the EXIF: sRGB; "Uncalibrated" with the Adobe RGB interoperability index R03 (Sony); 2,
    /// which isn't in the standard but some write. "Uncalibrated" alone isn't enough: a Canon EOS 6D set to Adobe RGB
    /// pairs it with the sRGB index R98 and says Adobe RGB only in its maker note, which is read last (Canon, Nikon,
    /// Pentax). An EXIF saying sRGB wins over a maker note: a Samsung NX300's says Adobe RGB beside it, and its JPEG
    /// measured sRGB, so Samsung's isn't read at all.
    /// </summary>
    public bool? IsAdobeRgb =>
        _previewColorSpace is { } preview ? preview == 3 // 1 grey, 2 sRGB, 3 Adobe RGB, 4 ProPhoto RGB (DNG)
        : _colorSpace == SRgb ? false
        : _colorSpace == AdobeRgb || _colorSpace == Uncalibrated && _adobeInterop ? true
        : _makerNoteSaysAdobe;

    private void ReadContainer(ByteWindow file)
    {
        Span<byte> start = stackalloc byte[16];
        if (!file.TryRead(0, start))
            return;
        if (start[..15].SequenceEqual("FUJIFILMCCD-RAW"u8))
            ReadRaf(file);
        else if (start[..4].SequenceEqual("FOVb"u8))
            ReadX3f(file);
        else if (start[..4].SequenceEqual("\0MRM"u8))
            ReadMrw(file);
        else if (start[4..8].SequenceEqual("ftyp"u8))
            ReadCr3(file);
        else
            ReadTiff(file);
    }

    // ───────────────────────── TIFF ─────────────────────────

    /// <summary>The directories of the TIFF data in <paramref name="window"/>: a RAW's, a JPEG's EXIF or an MRW's block.</summary>
    private void ReadTiff(ByteWindow window)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (TiffReader.Open(window, Tiff, Olympus, OlympusS, Panasonic) is not { } tiff)
            return;
        var image = tiff.Directory(tiff.First, out var next);
        var photo = Pointed(tiff, image, ExifPointer);
        var block = BlockFor(tiff);
        block.Take(tiff, image, ExifPlace.Image);
        block.Take(tiff, photo, ExifPlace.Photo);
        // A field in the other directory still counts: TIFF/EP has the exposure in the first one.
        block.Take(tiff, image, ExifPlace.Photo);
        block.Take(tiff, photo, ExifPlace.Image);
        block.Take(tiff, Pointed(tiff, image, GpsPointer), ExifPlace.Gps);

        ReadColorSpace(tiff, photo);
        ReadPreviewColorSpace(tiff, image, next);
        if (photo.TryGetValue(MakerNote, out var note) && image.TryGetValue(Make, out var make))
            ReadMakerNote(tiff, note, tiff.Value(make with { Count = Math.Min(make.Count, 8) }, 64) ?? []);

        // Only the file itself has the number, never the EXIF of the JPEG in it: this goes one level down, no further.
        if (tiff.Magic == Panasonic && image.TryGetValue(PanasonicJpeg, out var jpeg) && jpeg.Size > 4)
            ReadJpeg(window.Slice(jpeg.Offset, jpeg.Size));
    }

    /// <summary>The block, in the byte order of the first TIFF data read.</summary>
    private ExifBlock BlockFor(TiffReader tiff) => _block ??= new ExifBlock(tiff.BigEndian);

    /// <summary>The directory <paramref name="tag"/> points to; empty when there is none.</summary>
    private static Dictionary<ushort, TiffEntry> Pointed(TiffReader tiff, Dictionary<ushort, TiffEntry> directory, ushort tag) =>
        tiff.Number(directory, tag) is { } at ? tiff.Directory(at) : [];

    /// <summary>The EXIF's colour space and interoperability index. The JPEG's own EXIF comes last and decides.</summary>
    private void ReadColorSpace(TiffReader tiff, Dictionary<ushort, TiffEntry> photo)
    {
        if (tiff.Number(photo, ColorSpace) is not { } colorSpace)
            return;
        _colorSpace = colorSpace;
        _adobeInterop = Pointed(tiff, photo, InteropPointer).TryGetValue(1, out var index)
            && tiff.Value(index, 16) is [(byte)'R', (byte)'0', (byte)'3', ..];
    }

    /// <summary>
    /// What a DNG says its preview holds, in the directory of that preview: the first that says, of the chain and its
    /// sub-directories.
    /// </summary>
    private void ReadPreviewColorSpace(TiffReader tiff, Dictionary<ushort, TiffEntry> first, uint next)
    {
        var seen = new HashSet<uint> { tiff.First };
        var waiting = new Queue<uint>();
        for (var directory = first; ;)
        {
            if (tiff.Number(directory, PreviewColorSpace) is { } space and not 0) // 0: unknown
            {
                _previewColorSpace = space;
                return;
            }
            if (directory.TryGetValue(SubDirectories, out var sub))
                foreach (var at in tiff.Numbers(sub, MaxDirectories))
                    waiting.Enqueue(at);
            if (next != 0)
                waiting.Enqueue(next);
            uint place;
            do
            {
                if (!waiting.TryDequeue(out place) || seen.Count >= MaxDirectories)
                    return;
            }
            while (!seen.Add(place));
            _cancellationToken.ThrowIfCancellationRequested();
            directory = tiff.Directory(place, out next);
        }
    }

    // ───────────────────────── Maker notes: only the colour space the camera was set to ─────────────────────────

    /// <summary>
    /// Canon: a directory with no header, in the file's byte order. Nikon (type 3): "Nikon", a version, then TIFF data
    /// with places of its own. Pentax: "AOC" or "PENTAX ", the byte order, then a directory. The tag is a number that
    /// sits in the entry itself, so nothing depends on what the note's places are counted from.
    /// </summary>
    private void ReadMakerNote(TiffReader tiff, TiffEntry note, ReadOnlySpan<byte> make)
    {
        Span<byte> start = stackalloc byte[10];
        if (note.Size < 18 || !tiff.Window.TryRead(note.Offset, start))
            return;
        if (start[..6].SequenceEqual("Nikon\0"u8))
        {
            if (TiffReader.Open(tiff.Window.Slice(note.Offset + 10, note.Size - 10), Tiff) is { } own)
                _makerNoteSaysAdobe = Says(own, own.First, 0x1E, sRgb: 1, adobe: 2);
        }
        else if (start[..4].SequenceEqual("AOC\0"u8))
        {
            _makerNoteSaysAdobe = Says(tiff.InOrder(OrderOf(start[4..6], tiff.BigEndian)), note.Offset + 6, 0x37, sRgb: 0, adobe: 1);
        }
        else if (start[..8].SequenceEqual("PENTAX \0"u8))
        {
            _makerNoteSaysAdobe = Says(tiff.InOrder(OrderOf(start[8..10], tiff.BigEndian)), note.Offset + 10, 0x37, sRgb: 0, adobe: 1);
        }
        else if (make.StartsWith("Canon"u8))
        {
            _makerNoteSaysAdobe = Says(tiff, note.Offset, 0xB4, sRgb: 1, adobe: 2);
        }

        static bool OrderOf(ReadOnlySpan<byte> mark, bool files) => mark.SequenceEqual("MM"u8) || !mark.SequenceEqual("II"u8) && files;
    }

    /// <summary>
    /// What the SHORT <paramref name="tag"/> of the directory at <paramref name="at"/> says: Adobe RGB, sRGB, or null when
    /// it isn't there or says something else.
    /// </summary>
    private static bool? Says(TiffReader tiff, long at, ushort tag, uint sRgb, uint adobe) =>
        tiff.Directory(at).TryGetValue(tag, out var entry) && entry is { Type: 3, Count: 1 } && tiff.Numbers(entry, 1) is [var value]
            ? value == adobe ? true : value == sRgb ? false : null
            : null;

    // ───────────────────────── JPEG ─────────────────────────

    /// <summary>The EXIF of the JPEG in <paramref name="jpeg"/>: its first "Exif" APP1 segment, before the picture data.</summary>
    private void ReadJpeg(ByteWindow jpeg)
    {
        Span<byte> head = stackalloc byte[4];
        Span<byte> name = stackalloc byte[6];
        if (!jpeg.TryRead(0, head[..2]) || head[0] != 0xFF || head[1] != 0xD8)
            return;
        long at = 2;
        for (var segment = 0; segment < MaxSegments && jpeg.TryRead(at, head); segment++)
        {
            if (head[0] != 0xFF || head[1] is 0xD9 or 0xDA)
                return;
            if (head[1] == 0xFF) // a fill byte
            {
                at++;
                continue;
            }
            var length = BinaryPrimitives.ReadUInt16BigEndian(head[2..]);
            if (length < 2)
                return;
            if (head[1] == 0xE1 && length > 8 && jpeg.TryRead(at + 4, name) && name.SequenceEqual("Exif\0\0"u8))
            {
                // Plain TIFF only: the numbers of the RAW containers don't belong here.
                var tiff = jpeg.Slice(at + 10, length - 8);
                if (TiffReader.Open(tiff, Tiff) is not null)
                    ReadTiff(tiff);
                return;
            }
            at += 2 + length;
        }
    }

    // ───────────────────────── RAF, X3F, MRW ─────────────────────────

    /// <summary>Fujifilm: big-endian; the place and length of the JPEG are at 84 and 88.</summary>
    private void ReadRaf(ByteWindow file)
    {
        Span<byte> place = stackalloc byte[8];
        if (file.TryRead(84, place))
            ReadJpeg(file.Slice(BinaryPrimitives.ReadUInt32BigEndian(place), BinaryPrimitives.ReadUInt32BigEndian(place[4..])));
    }

    /// <summary>Sigma: little-endian; the file's last 4 bytes say where the directory is.</summary>
    private void ReadX3f(ByteWindow file)
    {
        Span<byte> number = stackalloc byte[4];
        Span<byte> head = stackalloc byte[12];
        if (!file.TryRead(file.Length - 4, number))
            return;
        long directory = BinaryPrimitives.ReadUInt32LittleEndian(number);
        if (!file.TryRead(directory, head) || !head[..4].SequenceEqual("SECd"u8))
            return;
        var count = Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(head[8..]), MaxParts);
        Span<byte> image = stackalloc byte[16];
        for (var i = 0; i < count && !IsComplete && file.TryRead(directory + 12 + i * 12, head); i++)
        {
            if (!head[8..].SequenceEqual("IMAG"u8) && !head[8..].SequenceEqual("IMA2"u8))
                continue;
            var section = file.Slice(BinaryPrimitives.ReadUInt32LittleEndian(head), BinaryPrimitives.ReadUInt32LittleEndian(head[4..]));
            // A 28-byte header; data format 18 is a whole JPEG.
            if (section.TryRead(0, image) && image[..4].SequenceEqual("SECi"u8) && BinaryPrimitives.ReadUInt32LittleEndian(image[12..]) == 18)
                ReadJpeg(section.Slice(28, section.Length - 28));
        }
    }

    /// <summary>
    /// Minolta: big-endian; an 8-byte header with the length of the blocks behind it, each a name and a length. The places
    /// in the TTW block count from its own start.
    /// </summary>
    private void ReadMrw(ByteWindow file)
    {
        Span<byte> head = stackalloc byte[8];
        if (!file.TryRead(0, head))
            return;
        var blocks = file.Slice(8, BinaryPrimitives.ReadUInt32BigEndian(head[4..]));
        long at = 0;
        for (var i = 0; i < MaxParts && blocks.TryRead(at, head); i++)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(head[4..]);
            if (head[..4].SequenceEqual("\0TTW"u8))
            {
                ReadTiff(blocks.Slice(at + 8, length));
                return;
            }
            at += 8L + length;
        }
    }

    // ───────────────────────── CR3 ─────────────────────────

    /// <summary>
    /// Canon: CMT1 is the first directory, CMT2 the EXIF one, CMT3 the maker note and CMT4 the GPS one, each TIFF data of
    /// its own whose first directory is that one.
    /// </summary>
    private void ReadCr3(ByteWindow file)
    {
        if (Box(file, "moov"u8) is not { } moov || Box(moov, "uuid"u8, CanonBox) is not { } canon)
            return;
        if (Part(canon, "CMT1"u8) is var (image, imageFields))
            BlockFor(image).Take(image, imageFields, ExifPlace.Image);
        if (Part(canon, "CMT2"u8) is var (photo, photoFields))
        {
            BlockFor(photo).Take(photo, photoFields, ExifPlace.Photo);
            ReadColorSpace(photo, photoFields);
        }
        if (Part(canon, "CMT4"u8) is var (gps, gpsFields))
            BlockFor(gps).Take(gps, gpsFields, ExifPlace.Gps);
        if (Part(canon, "CMT3"u8) is var (note, _))
            _makerNoteSaysAdobe = Says(note, note.First, 0xB4, sRgb: 1, adobe: 2);
    }

    private (TiffReader Tiff, Dictionary<ushort, TiffEntry> Directory)? Part(ByteWindow canon, ReadOnlySpan<byte> name)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        return Box(canon, name) is { } box && TiffReader.Open(box, Tiff) is { } tiff ? (tiff, tiff.Directory(tiff.First)) : null;
    }

    /// <summary>
    /// The content of the first box named <paramref name="name"/> in <paramref name="parent"/> (ISO/IEC 14496-12), behind
    /// the id <paramref name="uuid"/> for a uuid box; null when there is none.
    /// </summary>
    private static ByteWindow? Box(ByteWindow parent, ReadOnlySpan<byte> name, ReadOnlySpan<byte> uuid = default)
    {
        Span<byte> head = stackalloc byte[8];
        Span<byte> id = stackalloc byte[16];
        long at = 0;
        for (var i = 0; i < MaxParts && parent.TryRead(at, head); i++)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(head);
            var isNamed = head[4..].SequenceEqual(name);
            long header = 8;
            if (size == 1) // the size is a 64-bit one behind the name
            {
                if (!parent.TryRead(at + 8, head))
                    return null;
                size = BinaryPrimitives.ReadInt64BigEndian(head);
                header = 16;
            }
            else if (size == 0) // to the end
            {
                size = parent.Length - at;
            }
            if (size < header || size > parent.Length - at)
                return null;
            var content = parent.Slice(at + header, size - header);
            if (isNamed && uuid.IsEmpty)
                return content;
            if (isNamed && content.TryRead(0, id) && id.SequenceEqual(uuid))
                return content.Slice(16, content.Length - 16);
            at += size;
        }
        return null;
    }
}
