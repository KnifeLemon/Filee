// MusicXML (.musicxml) and compressed MusicXML (.mxl) to Standard MIDI File conversion.
//
// Reads uncompressed or META-INF/container.xml-selected compressed partwise MusicXML with bounded XML
// parsing, converts exact rational quarter-note positions to 960-tick MIDI events (chords, backup,
// forward, voices, parts, divisions changes and ties), and writes format 1 MIDI through MidiWriter.
// score-timewise scores, repeats/endings/da capo jumps and unpitched notes are refused instead of
// being silently converted with different playback semantics.

using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Xml;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Music;

/// <summary>Limits for one MusicXML / MXL conversion; smaller instances are used by tests.</summary>
internal sealed record MusicXmlLimits
{
    public static readonly MusicXmlLimits Default = new();

    public long MaxXmlBytes { get; init; } = BoundedXml.MaxPartBytes;
    public int MaxParts { get; init; } = MidiFile.MaxTracks;
    public int MaxMeasuresPerPart { get; init; } = Notation.MaxMeasures;
    public int MaxPartMeasures { get; init; } = Notation.MaxPartMeasures;
    public int MaxNotes { get; init; } = MidiFile.MaxNotes;
    public int MaxElements { get; init; } = MidiFile.MaxEvents;
    public int MaxZipEntries { get; init; } = 100_000;
    public int MaxVoices { get; init; } = 64;
    public int MaxTimingBits { get; init; } = 256;
    public long MaxAmount { get; init; } = 1_000_000_000;
    public int MaxRepeatTimes { get; init; } = 32;
    public int MaxPlayedMeasures { get; init; } = 400_000;
}

internal static class MusicXmlToMidi
{
    private const string InvalidKey = "error.musicxml_invalid";
    private const string UnsupportedKey = "error.musicxml_unsupported";
    private const string EmptyKey = "error.musicxml_empty";
    private const string TooLargeKey = "error.musicxml_too_large";
    private const int Velocity = 80;

    /// <summary>Reads a MusicXML file (or MXL package) and builds a MIDI score.</summary>
    public static MidiScore Read(string path, string from, MusicXmlLimits limits, CancellationToken ct, out bool simplified)
    {
        ct.ThrowIfCancellationRequested();
        var document = from == "mxl" ? LoadMxl(path, limits, ct) : LoadMusicXml(path, limits, ct);
        ct.ThrowIfCancellationRequested();
        var parser = new Parser(limits, ct);
        parser.Parse(document);
        return Build(parser, limits, ct, out simplified);
    }

    private static XDocument LoadMusicXml(string path, MusicXmlLimits limits, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var info = new FileInfo(path);
        if (info.Length > limits.MaxXmlBytes)
            throw new ConversionRefusedException("error.document_too_large", $"{info.Name}: over {BoundedXml.Size(limits.MaxXmlBytes)}");
        try
        {
            return BoundedXml.File(path, LoadOptions.None, DtdProcessing.Ignore, limits.MaxElements, TooLargeKey);
        }
        catch (ConversionRefusedException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException or NotSupportedException)
        {
            throw Invalid($"MusicXML couldn't be read: {ex.Message}");
        }
    }

    private static XDocument LoadMxl(string path, MusicXmlLimits limits, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var info = new FileInfo(path);
        if (info.Length > limits.MaxXmlBytes)
            throw new ConversionRefusedException("error.document_too_large", $"{info.Name}: over {BoundedXml.Size(limits.MaxXmlBytes)}");

        try
        {
            CheckZipEntryCountBeforeAllocation(path, limits, ct);
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: false);
            if (archive.Entries.Count > limits.MaxZipEntries)
                throw TooLarge($"over {limits.MaxZipEntries} ZIP entries");

            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            foreach (var entry in archive.Entries)
            {
                ct.ThrowIfCancellationRequested();
                var name = entry.FullName;
                ValidateZipPath(name);
                if (!entries.TryAdd(name, entry))
                    throw Invalid($"duplicate ZIP entry '{name}'");
            }

            if (!entries.TryGetValue("META-INF/container.xml", out var containerEntry))
                throw Invalid("META-INF/container.xml is missing");
            var xml = new BoundedXml(limits.MaxXmlBytes, BoundedXml.MaxPackageBytes, limits.MaxElements, TooLargeKey);
            var container = LoadXmlEntry(containerEntry, xml);
            var rootPath = FindRootfile(container);
            if (!entries.TryGetValue(rootPath, out var rootEntry))
                throw Invalid($"rootfile '{rootPath}' is missing");
            return LoadXmlEntry(rootEntry, xml);
        }
        catch (ConversionRefusedException)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or IOException or NotSupportedException)
        {
            throw Invalid($"compressed MusicXML package is damaged: {ex.Message}");
        }
    }

    private static void CheckZipEntryCountBeforeAllocation(string path, MusicXmlLimits limits, CancellationToken ct)
    {
        var info = new FileInfo(path);
        if (info.Length < 22)
            return;
        const int EocdSize = 22;
        var tailLength = (int)Math.Min(info.Length, EocdSize + ushort.MaxValue);
        var tail = new byte[tailLength];
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        file.Seek(info.Length - tailLength, SeekOrigin.Begin);
        var read = 0;
        while (read < tail.Length)
        {
            ct.ThrowIfCancellationRequested();
            var n = file.Read(tail, read, tail.Length - read);
            if (n <= 0)
                return;
            read += n;
        }

        for (var i = tail.Length - EocdSize; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i, 4)) != 0x06054b50)
                continue;
            var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20, 2));
            if (i + EocdSize + commentLength != tail.Length)
                continue;
            var entries = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 10, 2));
            if (entries != ushort.MaxValue)
            {
                if (entries > limits.MaxZipEntries)
                    throw TooLarge($"over {limits.MaxZipEntries} ZIP entries");
                return;
            }
            // ZIP64: the locator sits immediately before the EOCD, and its record holds the 64-bit entry count.
            if (i < 20 || BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i - 20, 4)) != 0x07064b50)
                return;
            var recordOffset = BinaryPrimitives.ReadUInt64LittleEndian(tail.AsSpan(i - 12, 8));
            if (file.Length < 56 || recordOffset > (ulong)(file.Length - 56))
                return;
            file.Position = (long)recordOffset;
            Span<byte> record = stackalloc byte[56];
            var got = 0;
            while (got < record.Length)
            {
                ct.ThrowIfCancellationRequested();
                var n = file.Read(record[got..]);
                if (n <= 0)
                    return;
                got += n;
            }
            if (BinaryPrimitives.ReadUInt32LittleEndian(record) != 0x06064b50)
                return;
            var totalEntries = BinaryPrimitives.ReadUInt64LittleEndian(record[32..]);
            if (totalEntries > (ulong)limits.MaxZipEntries)
                throw TooLarge($"over {limits.MaxZipEntries} ZIP entries");
            return;
        }
    }

    private static XDocument LoadXmlEntry(ZipArchiveEntry entry, BoundedXml xml)
    {
        try
        {
            return xml.Load(entry, LoadOptions.None, DtdProcessing.Ignore);
        }
        catch (ConversionRefusedException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException or IOException or NotSupportedException)
        {
            throw Invalid($"'{entry.FullName}' couldn't be read: {ex.Message}");
        }
    }

    private static void ValidateZipPath(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 1024 || name[0] == '/' || name.Contains('\\') || name.Contains('\0') || name.Contains(':'))
            throw Invalid("ZIP entry has an unsafe path");
        var parts = name.Split('/');
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part is "." or "..")
                throw Invalid($"ZIP entry path '{name}' goes outside the package");
            if (part.Length == 0 && i != parts.Length - 1)
                throw Invalid($"ZIP entry path '{name}' has an empty segment");
            if (part.Length == 0 && i == parts.Length - 1 && name.Length == 1)
                throw Invalid("ZIP entry has an empty path");
        }
    }

    private static string FindRootfile(XDocument container)
    {
        if (container.Root?.Name.LocalName != "container")
            throw Invalid("container.xml doesn't have a <container> root");
        var rootfiles = container.Root.Elements().Where(e => e.Name.LocalName == "rootfiles").ToList();
        if (rootfiles.Count != 1)
            throw Invalid("container.xml must have one <rootfiles> element");
        var files = rootfiles[0].Elements().Where(e => e.Name.LocalName == "rootfile").ToList();
        if (files.Count == 0)
            throw Invalid("container.xml lists no rootfile");

        static bool IsMusicXml(XElement rootfile)
        {
            var mediaType = rootfile.Attribute("media-type")?.Value.Trim();
            return string.IsNullOrEmpty(mediaType)
                || mediaType.Equals("application/vnd.recordare.musicxml+xml", StringComparison.OrdinalIgnoreCase)
                || mediaType.Equals("application/vnd.recordare.musicxml", StringComparison.OrdinalIgnoreCase);
        }

        if (!IsMusicXml(files[0]))
            throw Invalid("the first rootfile isn't MusicXML");
        if (files.Count(f => IsMusicXml(f)) != 1)
            throw Invalid("container.xml has ambiguous MusicXML rootfiles");

        var path = files[0].Attribute("full-path")?.Value;
        if (string.IsNullOrWhiteSpace(path))
            throw Invalid("rootfile has no full-path");
        ValidateZipPath(path);
        if (path.EndsWith('/'))
            throw Invalid("rootfile path names a folder");
        return path;
    }

    private static ConversionRefusedException Invalid(string detail) => new(InvalidKey, detail);

    private static ConversionRefusedException Unsupported(string detail) => new(UnsupportedKey, detail);

    private static ConversionRefusedException TooLarge(string detail) => new(TooLargeKey, detail);

    private readonly record struct Fraction
    {
        public static readonly Fraction Zero = new(BigInteger.Zero, BigInteger.One);

        public BigInteger Numerator { get; }
        public BigInteger Denominator { get; }

        public Fraction(BigInteger numerator, BigInteger denominator)
        {
            if (denominator.Sign == 0)
                throw new DivideByZeroException();
            if (denominator.Sign < 0)
            {
                numerator = -numerator;
                denominator = -denominator;
            }
            var gcd = BigInteger.GreatestCommonDivisor(BigInteger.Abs(numerator), denominator);
            Numerator = numerator / gcd;
            Denominator = denominator / gcd;
        }

        public static Fraction operator +(Fraction left, Fraction right) =>
            new(left.Numerator * right.Denominator + right.Numerator * left.Denominator, left.Denominator * right.Denominator);

        public static Fraction operator -(Fraction left, Fraction right) =>
            new(left.Numerator * right.Denominator - right.Numerator * left.Denominator, left.Denominator * right.Denominator);

        public static bool operator <(Fraction left, Fraction right) => left.Numerator * right.Denominator < right.Numerator * left.Denominator;
        public static bool operator >(Fraction left, Fraction right) => left.Numerator * right.Denominator > right.Numerator * left.Denominator;

        public bool IsZero => Numerator.IsZero;

        public int CompareTo(Fraction other) => (Numerator * other.Denominator).CompareTo(other.Numerator * Denominator);

        public bool SameAs(Fraction other) => CompareTo(other) == 0;
    }

    private sealed class PartState(string id, string name)
    {
        public string Id { get; } = id;
        public string Name { get; } = name;
        public List<MeasureData> Measures { get; } = [];
        public BigInteger? Divisions { get; set; }
        public int TransposeSemitones { get; set; }
        public TimeSignature? CurrentTime { get; set; }
    }

    private readonly record struct TimeSignature(long Beats, long BeatType);

    private sealed class MeasureData
    {
        public string Number { get; init; } = "";
        public int Index { get; set; }
        public Fraction Start { get; set; }
        public Fraction Length { get; set; }
        public bool RepeatForward { get; set; }
        public bool RepeatBackward { get; set; }
        public int RepeatTimes { get; set; } = 2;
        public List<int> EndingStart { get; } = [];
        public List<int> EndingNumbers { get; set; } = [];
        public bool EndingStop { get; set; }
        public List<RawNote> Notes { get; } = [];
    }

    private sealed class RawNote
    {
        public Fraction StartOffset { get; init; }
        public Fraction EndOffset { get; init; }
        public string Voice { get; init; } = "";
        public int Pitch { get; init; }
        public bool TieStart { get; init; }
        public bool TieStop { get; init; }
        public int Order { get; init; }
    }

    private enum MetaKind { Tempo, TimeSignature, KeySignature }

    private sealed record RawMeta(MetaKind Kind, MeasureData Measure, Fraction Offset, int Value, int Extra, int Order);

    private sealed class MeasureState
    {
        public Fraction Cursor { get; set; } = Fraction.Zero;
        public Fraction Length { get; set; } = Fraction.Zero;
        public ChordBase? Chord { get; set; }
    }

    private readonly record struct ChordBase(Fraction Start, Fraction End, string Voice);

    private sealed class Parser(MusicXmlLimits limits, CancellationToken ct)
    {
        private int _elementCount;
        private int _metaOrder;
        private int _noteOrder;
        private int _totalNotes;
        private int _totalMeasures;

        public List<PartState> Parts { get; } = [];
        public List<RawMeta> Meta { get; } = [];
        public bool Simplified { get; private set; }

        public void Parse(XDocument document)
        {
            ct.ThrowIfCancellationRequested();
            var root = document.Root ?? throw Invalid("the document is empty");
            if (root.Name.LocalName == "score-timewise")
                throw Unsupported("score-timewise MusicXML isn't supported; save the score as partwise MusicXML");
            if (root.Name.LocalName != "score-partwise")
                throw Invalid($"root element is <{root.Name.LocalName}>, not <score-partwise>");

            // Count elements and reject score-level features whose playback semantics we can't faithfully express.
            foreach (var element in root.DescendantsAndSelf())
            {
                ct.ThrowIfCancellationRequested();
                if (++_elementCount > limits.MaxElements)
                    throw TooLarge($"over {limits.MaxElements} XML elements");
                var name = element.Name.LocalName;
                if (name is "grace" or "cue" or "dynamics" or "fermata" or "ornaments" or "articulations" or "midi-instrument" or "instrument-change")
                    Simplified = true;
                if (name == "sound" && HasSoundJump(element))
                    Simplified = true;
            }

            var partList = root.Elements().FirstOrDefault(e => e.Name.LocalName == "part-list");
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            if (partList is not null)
            {
                foreach (var scorePart in partList.Elements().Where(e => e.Name.LocalName == "score-part"))
                {
                    var id = scorePart.Attribute("id")?.Value;
                    if (string.IsNullOrWhiteSpace(id))
                        throw Invalid("score-part has no id");
                    if (!names.TryAdd(id, ""))
                        throw Invalid($"duplicate score-part id '{id}'");
                    var partName = scorePart.Elements().FirstOrDefault(e => e.Name.LocalName == "part-name")?.Value.Trim();
                    names[id] = LimitName(partName);
                }
            }

            var seenParts = new HashSet<string>(StringComparer.Ordinal);
            foreach (var partElement in root.Elements().Where(e => e.Name.LocalName == "part"))
            {
                ct.ThrowIfCancellationRequested();
                var id = partElement.Attribute("id")?.Value;
                if (string.IsNullOrWhiteSpace(id))
                    throw Invalid("part has no id");
                if (!seenParts.Add(id))
                    throw Invalid($"duplicate part id '{id}'");
                if (Parts.Count >= limits.MaxParts)
                    throw TooLarge($"over {limits.MaxParts} parts");
                var part = new PartState(id, names.TryGetValue(id, out var known) && known.Length > 0 ? known : id);
                var measures = partElement.Elements().Where(e => e.Name.LocalName == "measure").ToList();
                if (measures.Count == 0)
                    throw Invalid($"part '{id}' has no measures");
                if (measures.Count > limits.MaxMeasuresPerPart)
                    throw TooLarge($"part '{id}' has over {limits.MaxMeasuresPerPart} measures");
                _totalMeasures += measures.Count;
                if (_totalMeasures > limits.MaxPartMeasures)
                    throw TooLarge($"over {limits.MaxPartMeasures} measures in all parts");

                for (var m = 0; m < measures.Count; m++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (string.Equals(measures[m].Attribute("non-controlling")?.Value, "yes", StringComparison.OrdinalIgnoreCase))
                        throw Unsupported("non-controlling measures aren't supported");
                    var number = measures[m].Attribute("number")?.Value.Trim();
                    if (string.IsNullOrEmpty(number))
                        throw Invalid($"measure in part '{id}' has no number");
                    part.Measures.Add(ParseMeasure(part, number, measures[m]));
                }
                var activeEnding = new List<int>();
                foreach (var measure in part.Measures)
                {
                    if (measure.EndingStart.Count > 0)
                        activeEnding = measure.EndingStart;
                    measure.EndingNumbers = activeEnding.Count > 0 ? [.. activeEnding] : [];
                    if (measure.EndingStop)
                        activeEnding = [];
                }
                Parts.Add(part);
            }
            if (Parts.Count == 0)
                throw new ConversionRefusedException(EmptyKey);
        }

        private static bool HasSoundJump(XElement sound)
        {
            foreach (var attribute in sound.Attributes())
            {
                if (attribute.Name.LocalName is "dacapo" or "dalsegno" or "tocoda" or "coda" or "segno" or "fine" or "forward-repeat"
                    && !string.IsNullOrWhiteSpace(attribute.Value))
                    return true;
            }
            return false;
        }

        private static string LimitName(string? name)
        {
            name = name?.Trim();
            if (string.IsNullOrEmpty(name))
                return "";
            return name.Length <= 256 ? name : name[..256];
        }

        private MeasureData ParseMeasure(PartState part, string number, XElement measureElement)
        {
            var data = new MeasureData { Number = number, Index = part.Measures.Count };
            var state = new MeasureState();
            foreach (var child in measureElement.Elements())
            {
                ct.ThrowIfCancellationRequested();
                switch (child.Name.LocalName)
                {
                    case "attributes":
                        ParseAttributes(child, part, data, state);
                        break;
                    case "barline":
                        ParseBarline(child, data);
                        break;
                    case "backup":
                        MoveCursor(child, part, data, state, backwards: true);
                        break;
                    case "forward":
                        MoveCursor(child, part, data, state, backwards: false);
                        break;
                    case "note":
                        ParseNote(child, part, data, state);
                        break;
                    case "direction":
                        ParseDirection(child, part, data, state);
                        break;
                    case "sound":
                        ParseSound(child, part, data, state);
                        break;
                }
            }
            data.Length = state.Length;
            return data;
        }

        private void ParseBarline(XElement barline, MeasureData data)
        {
            foreach (var child in barline.Elements())
            {
                ct.ThrowIfCancellationRequested();
                if (child.Name.LocalName == "repeat")
                {
                    var direction = child.Attribute("direction")?.Value.Trim();
                    if (direction == "forward")
                        data.RepeatForward = true;
                    else if (direction == "backward")
                    {
                        data.RepeatBackward = true;
                        var times = child.Attribute("times")?.Value;
                        if (!string.IsNullOrWhiteSpace(times))
                            data.RepeatTimes = (int)ParsePositive(times, "repeat times", limits.MaxRepeatTimes);
                    }
                    else
                        throw Invalid("repeat direction must be forward or backward");
                }
                else if (child.Name.LocalName == "ending")
                {
                    var type = child.Attribute("type")?.Value.Trim();
                    if (type is not ("start" or "stop" or "discontinue"))
                        throw Invalid("ending type must be start, stop or discontinue");
                    if (type == "start")
                    {
                        var numbers = child.Attribute("number")?.Value;
                        if (string.IsNullOrWhiteSpace(numbers))
                            throw Invalid("ending has no number");
                        foreach (var piece in numbers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            var number = ParsePositive(piece, "ending number", limits.MaxRepeatTimes);
                            if (!data.EndingStart.Contains((int)number))
                                data.EndingStart.Add((int)number);
                        }
                        if (data.EndingStart.Count == 0)
                            throw Invalid("ending has no number");
                    }
                    else
                        data.EndingStop = true;
                }
            }
        }

        private void ParseAttributes(XElement attributes, PartState part, MeasureData data, MeasureState state)
        {
            // Transposition applies to the whole attributes element, including a key signature that precedes it.
            foreach (var child in attributes.Elements().Where(e => e.Name.LocalName == "transpose"))
                ParseTranspose(child, part);
            foreach (var child in attributes.Elements())
            {
                switch (child.Name.LocalName)
                {
                    case "transpose":
                        break;
                    case "divisions":
                        var divisions = ParsePositive(child.Value, "divisions", limits.MaxAmount);
                        part.Divisions = divisions;
                        break;
                    case "time":
                        ParseTime(child, part, data, state);
                        break;
                    case "key":
                        ParseKey(child, part, data, state);
                        break;
                }
            }
        }

        private void ParseTranspose(XElement child, PartState part)
        {
            if (child.Attribute("number") is not null)
                throw Unsupported("per-staff transposition isn't supported");
            long chromatic = 0;
            long octave = 0;
            foreach (var t in child.Elements())
            {
                if (t.Name.LocalName == "chromatic")
                    chromatic = ParseSigned(t.Value, "transpose chromatic", 127);
                else if (t.Name.LocalName == "octave-change")
                    octave = ParseSigned(t.Value, "transpose octave-change", 8);
                else if (t.Name.LocalName == "double")
                    throw Unsupported("octave doubling in transposition isn't supported");
            }
            var semitones = chromatic + octave * 12;
            if (semitones is < -127 or > 127)
                throw Unsupported("transpose is outside the MIDI pitch range");
            part.TransposeSemitones = (int)semitones;
        }

        private void ParseTime(XElement time, PartState part, MeasureData data, MeasureState state)
        {
            var beatsElements = time.Elements().Where(e => e.Name.LocalName == "beats").ToList();
            var beatTypeElements = time.Elements().Where(e => e.Name.LocalName == "beat-type").ToList();
            if (beatsElements.Count == 0 && beatTypeElements.Count == 0)
                return;
            if (beatsElements.Count == 0 || beatTypeElements.Count == 0)
                throw Invalid("time signature has only one of beats and beat-type");
            if (beatsElements.Count != 1 || beatTypeElements.Count != 1)
                throw Unsupported("composite time signatures with multiple beat groups aren't supported");
            var beatsElement = beatsElements[0];
            var beatTypeElement = beatTypeElements[0];
            long beats = 0;
            foreach (var piece in beatsElement.Value.Split('+', StringSplitOptions.TrimEntries))
            {
                if (piece.Length == 0)
                    throw Invalid("time signature has an empty beat group");
                var value = ParsePositive(piece, "time beats", limits.MaxAmount);
                beats = beats > limits.MaxAmount - value ? limits.MaxAmount + 1 : beats + value;
                if (beats > limits.MaxAmount)
                    throw TooLarge("time signature has too many beats");
            }
            var beatType = ParsePositive(beatTypeElement.Value, "time beat-type", limits.MaxAmount);
            part.CurrentTime = new TimeSignature(beats, beatType);
            if (beats is >= 1 and <= 255 && beatType is >= 1 and <= 64 && (beatType & (beatType - 1)) == 0)
                AddMeta(MetaKind.TimeSignature, data, state.Cursor, (int)beats, (int)beatType);
        }

        private void ParseKey(XElement key, PartState part, MeasureData data, MeasureState state)
        {
            var fifthsElement = DirectChild(key, "fifths");
            if (fifthsElement is null)
                return;
            var fifths = ParseSigned(fifthsElement.Value, "key fifths", 7);
            var mode = DirectChild(key, "mode")?.Value.Trim();
            var isMinor = string.Equals(mode, "minor", StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(mode) && !isMinor && !string.Equals(mode, "major", StringComparison.OrdinalIgnoreCase))
            {
                Simplified = true;
                return;
            }
            var concertFifths = ConcertFifths((int)fifths, part.TransposeSemitones);
            AddMeta(MetaKind.KeySignature, data, state.Cursor, concertFifths, isMinor ? 1 : 0);
        }

        /// <summary>Moves a written key signature to concert pitch, choosing the simplest spelling in MIDI's -7..7 range.</summary>
        private static int ConcertFifths(int fifths, int semitones)
        {
            var majorPitchClass = ((fifths * 7 + semitones) % 12 + 12) % 12;
            var best = fifths;
            var bestAbs = int.MaxValue;
            var bestDistance = int.MaxValue;
            for (var candidate = -7; candidate <= 7; candidate++)
            {
                if (((candidate * 7) % 12 + 12) % 12 != majorPitchClass)
                    continue;
                var abs = Math.Abs(candidate);
                var distance = Math.Abs(candidate - fifths);
                if (abs < bestAbs || (abs == bestAbs && distance < bestDistance))
                {
                    best = candidate;
                    bestAbs = abs;
                    bestDistance = distance;
                }
            }
            return best;
        }

        private void MoveCursor(XElement element, PartState part, MeasureData data, MeasureState state, bool backwards)
        {
            var durationElement = DirectChild(element, "duration");
            if (durationElement is null)
                throw Invalid($"<{element.Name.LocalName}> has no duration");
            if (part.Divisions is not { } divisions)
                throw Invalid($"<{element.Name.LocalName}> comes before the part's divisions");
            var amount = new Fraction(ParsePositive(durationElement.Value, "duration", limits.MaxAmount), divisions);
            var cursor = backwards ? state.Cursor - amount : state.Cursor + amount;
            if (cursor.CompareTo(Fraction.Zero) < 0)
                throw Invalid("backup moves before the start of the measure");
            CheckTime(cursor);
            state.Cursor = cursor;
            state.Chord = null;
            if (!backwards && cursor.CompareTo(state.Length) > 0)
                state.Length = cursor;
        }

        private void ParseNote(XElement note, PartState part, MeasureData data, MeasureState state)
        {
            var chord = false;
            var rest = false;
            var measureRest = false;
            var unpitched = false;
            var skip = false;
            var tieStart = false;
            var tieStop = false;
            XElement? durationElement = null;
            XElement? pitchElement = null;
            string? voiceText = null;
            foreach (var child in note.Elements())
            {
                switch (child.Name.LocalName)
                {
                    case "grace":
                    case "cue":
                        skip = true;
                        break;
                    case "chord":
                        chord = true;
                        break;
                    case "rest":
                        rest = true;
                        measureRest = string.Equals(child.Attribute("measure")?.Value, "yes", StringComparison.OrdinalIgnoreCase);
                        break;
                    case "unpitched":
                        unpitched = true;
                        break;
                    case "pitch":
                        pitchElement = child;
                        break;
                    case "voice":
                        voiceText = child.Value.Trim();
                        break;
                    case "duration":
                        durationElement = child;
                        break;
                    case "tie":
                        var type = child.Attribute("type")?.Value;
                        if (type == "start")
                            tieStart = true;
                        else if (type == "stop")
                            tieStop = true;
                        else
                            throw Invalid($"tie has invalid type '{type}'");
                        break;
                }
            }
            if (skip)
                return;
            if (part.Divisions is not { } divisions)
                throw Invalid("note comes before the part's divisions");
            if (chord && rest)
                throw Invalid("a chord note can't be a rest");
            if ((pitchElement is not null ? 1 : 0) + (rest ? 1 : 0) + (unpitched ? 1 : 0) != 1)
                throw Invalid("note must have exactly one of pitch, rest or unpitched");

            var voice = string.IsNullOrEmpty(voiceText)
                ? (chord && state.Chord is { } inherited ? inherited.Voice : "1")
                : voiceText;
            if (voice.Length > 64)
                throw Invalid("voice id is too long");

            Fraction duration;
            if (durationElement is not null)
                duration = new Fraction(ParsePositive(durationElement.Value, "duration", limits.MaxAmount), divisions);
            else if (rest && measureRest && part.CurrentTime is { } time && time.Beats > 0 && time.BeatType > 0)
                duration = new Fraction(new BigInteger(time.Beats) * 4, new BigInteger(time.BeatType));
            else
                throw Invalid("note has no duration");
            if (duration.CompareTo(Fraction.Zero) <= 0)
                throw Invalid("note duration isn't positive");

            if (unpitched)
            {
                // Unpitched percussion has no MIDI note number here; keep the time position and tell the user.
                Simplified = true;
                if (chord)
                {
                    if (state.Chord is not { } baseNote || state.Cursor.CompareTo(baseNote.End) != 0)
                        throw Invalid("chord note isn't at the preceding note's position");
                    return;
                }
                var unpitchedEnd = state.Cursor + duration;
                CheckTime(unpitchedEnd);
                state.Cursor = unpitchedEnd;
                if (unpitchedEnd.CompareTo(state.Length) > 0)
                    state.Length = unpitchedEnd;
                state.Chord = null;
                return;
            }

            if (chord)
            {
                if (state.Chord is not { } baseNote)
                    throw Invalid("chord note has no preceding note");
                if (state.Cursor.CompareTo(baseNote.End) != 0)
                    throw Invalid("chord note isn't at the preceding note's position");
                if (!string.Equals(voice, baseNote.Voice, StringComparison.Ordinal))
                    throw Invalid("chord note has a different voice from its preceding note");
                var chordEnd = baseNote.Start + duration;
                CheckTime(chordEnd);
                if (chordEnd.CompareTo(baseNote.End) > 0)
                    throw Invalid("chord note is longer than the preceding note");
                AddNote(part, data, pitchElement, baseNote.Start, chordEnd, voice, tieStart, tieStop);
                if (chordEnd.CompareTo(state.Length) > 0)
                    state.Length = chordEnd;
                return;
            }

            var start = state.Cursor;
            var end = start + duration;
            CheckTime(end);
            if (rest)
            {
                state.Cursor = end;
                if (end.CompareTo(state.Length) > 0)
                    state.Length = end;
                state.Chord = null;
                return;
            }
            AddNote(part, data, pitchElement, start, end, voice, tieStart, tieStop);
            state.Cursor = end;
            if (end.CompareTo(state.Length) > 0)
                state.Length = end;
            state.Chord = new ChordBase(start, end, voice);
        }

        private void AddNote(PartState part, MeasureData data, XElement? pitchElement, Fraction start, Fraction end, string voice,
            bool tieStart, bool tieStop)
        {
            if (pitchElement is null)
                throw Invalid("pitched note has no pitch");
            var stepText = DirectChild(pitchElement, "step")?.Value.Trim().ToUpperInvariant();
            var semitone = stepText switch
            {
                "C" => 0,
                "D" => 2,
                "E" => 4,
                "F" => 5,
                "G" => 7,
                "A" => 9,
                "B" => 11,
                _ => throw Invalid("pitch step must be A–G"),
            };
            var octave = ParseSigned(DirectChild(pitchElement, "octave")?.Value ?? "", "pitch octave", limits.MaxAmount);
            if (octave is < 0 or > 9)
                throw Invalid("pitch octave must be 0–9");
            var alterElement = DirectChild(pitchElement, "alter");
            var alter = alterElement is null ? 0 : ParseAlter(alterElement.Value);
            var pitch = (octave + 1) * 12 + semitone + alter + part.TransposeSemitones;
            if (pitch is < 0 or > 127)
                throw Invalid("pitch is outside the MIDI range 0–127");
            if (++_totalNotes > limits.MaxNotes)
                throw TooLarge($"over {limits.MaxNotes} notes");
            data.Notes.Add(new RawNote
            {
                StartOffset = start,
                EndOffset = end,
                Voice = voice,
                Pitch = (int)pitch,
                TieStart = tieStart,
                TieStop = tieStop,
                Order = _noteOrder++,
            });
        }

        private int ParseAlter(string text)
        {
            text = text.Trim();
            if (text.Length == 0 || text.Length > 18
                || !decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
                throw Invalid("pitch alter isn't a number");
            if (value != decimal.Truncate(value))
                throw Unsupported("microtonal pitch alterations aren't supported");
            if (value is < -24 or > 24)
                throw Invalid("pitch alter is outside the supported range");
            return (int)value;
        }

        private void ParseDirection(XElement direction, PartState part, MeasureData data, MeasureState state)
        {
            var directionOffset = RelativeOffset(direction, part, state);
            var time = state.Cursor + directionOffset;
            CheckTime(time);
            var hadTempo = false;
            foreach (var sound in direction.Elements().Where(e => e.Name.LocalName == "sound"))
            {
                var soundOffset = DirectChild(sound, "offset") is null ? directionOffset : RelativeOffset(sound, part, state);
                var soundTime = state.Cursor + soundOffset;
                CheckTime(soundTime);
                if (ParseSoundTempo(sound, data, soundTime))
                    hadTempo = true;
            }
            if (hadTempo)
                return;
            foreach (var directionType in direction.Elements().Where(e => e.Name.LocalName == "direction-type"))
            {
                foreach (var metronome in directionType.Elements().Where(e => e.Name.LocalName == "metronome"))
                {
                    if (TryMetronomeTempo(metronome, data, time))
                    {
                        hadTempo = true;
                        break;
                    }
                }
                if (hadTempo)
                    break;
            }
        }

        private void ParseSound(XElement sound, PartState part, MeasureData data, MeasureState state)
        {
            var offset = RelativeOffset(sound, part, state);
            var time = state.Cursor + offset;
            CheckTime(time);
            ParseSoundTempo(sound, data, time);
        }

        private Fraction RelativeOffset(XElement element, PartState part, MeasureState state)
        {
            var offsetElement = DirectChild(element, "offset");
            if (offsetElement is null)
                return Fraction.Zero;
            var offset = ParseSigned(offsetElement.Value, "offset", limits.MaxAmount);
            if (offset == 0)
                return Fraction.Zero;
            if (part.Divisions is not { } divisions)
                throw Invalid("offset comes before the part's divisions");
            var time = new Fraction(offset, divisions);
            if (time.CompareTo(Fraction.Zero) < 0 && (state.Cursor + time).CompareTo(Fraction.Zero) < 0)
                throw Invalid("offset moves before the start of the score");
            return time;
        }

        private bool ParseSoundTempo(XElement sound, MeasureData data, Fraction time)
        {
            var text = sound.Attribute("tempo")?.Value;
            if (string.IsNullOrWhiteSpace(text))
                return false;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var bpm) || !double.IsFinite(bpm) || bpm <= 0)
                throw Invalid($"tempo '{text}' isn't a positive number");
            AddMeta(MetaKind.Tempo, data, time, BpmToMicroseconds(bpm), 0);
            return true;
        }

        private bool TryMetronomeTempo(XElement metronome, MeasureData data, Fraction time)
        {
            var perMinuteText = DirectChild(metronome, "per-minute")?.Value;
            if (string.IsNullOrWhiteSpace(perMinuteText))
                return false;
            if (!double.TryParse(perMinuteText, NumberStyles.Float, CultureInfo.InvariantCulture, out var perMinute) || !double.IsFinite(perMinute) || perMinute <= 0)
                throw Invalid("metronome per-minute isn't a positive number");
            var unit = DirectChild(metronome, "beat-unit")?.Value.Trim() ?? "quarter";
            double quarters = unit switch
            {
                "whole" => 4,
                "half" => 2,
                "quarter" => 1,
                "eighth" => 0.5,
                "16th" => 0.25,
                "32nd" => 0.125,
                "64th" => 0.0625,
                "128th" => 0.03125,
                "256th" => 0.015625,
                "512th" => 0.0078125,
                "1024th" => 0.00390625,
                _ => 0,
            };
            if (quarters == 0)
                throw Invalid($"metronome beat-unit '{unit}' isn't supported");
            var dots = metronome.Elements().Count(e => e.Name.LocalName == "beat-unit-dot");
            if (dots > 8)
                throw Invalid("metronome has too many beat-unit-dot elements");
            if (dots > 0)
                quarters *= 2 - Math.Pow(2, -dots);
            AddMeta(MetaKind.Tempo, data, time, BpmToMicroseconds(perMinute * quarters), 0);
            return true;
        }

        private static int BpmToMicroseconds(double bpm)
        {
            var microseconds = (long)Math.Round(60_000_000.0 / bpm, MidpointRounding.AwayFromZero);
            if (microseconds is < 1 or > 0xFFFFFF)
                throw Invalid("tempo is outside the MIDI range");
            return (int)microseconds;
        }

        private void AddMeta(MetaKind kind, MeasureData measure, Fraction offset, int value, int extra)
        {
            CheckTime(offset);
            Meta.Add(new RawMeta(kind, measure, offset, value, extra, _metaOrder++));
        }

        private static XElement? DirectChild(XElement parent, string localName) =>
            parent.Elements().FirstOrDefault(e => e.Name.LocalName == localName);

        private long ParsePositive(string? text, string what, long max)
        {
            text = text?.Trim();
            if (string.IsNullOrEmpty(text) || text.Length > 18)
                throw Invalid($"{what} isn't a positive integer");
            foreach (var ch in text)
                if (ch is < '0' or > '9')
                    throw Invalid($"{what} isn't a positive integer");
            if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value <= 0)
                throw Invalid($"{what} isn't a positive integer");
            if (value > max)
                throw TooLarge($"{what} is too large");
            return value;
        }

        private long ParseSigned(string? text, string what, long maxAbs)
        {
            text = text?.Trim();
            if (string.IsNullOrEmpty(text) || text.Length > 18)
                throw Invalid($"{what} isn't an integer");
            if (!long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
                throw Invalid($"{what} isn't an integer");
            if (BigInteger.Abs(value) > maxAbs)
                throw TooLarge($"{what} is out of range");
            return value;
        }

        private void CheckTime(Fraction time)
        {
            if (time.Numerator.Sign < 0)
                throw Invalid("music position is before the start of the score");
            if (time.Numerator.GetBitLength() > limits.MaxTimingBits || time.Denominator.GetBitLength() > limits.MaxTimingBits)
                throw TooLarge("timing resolution is too complex");
        }
    }

    private readonly record struct TieKey(int Part, string Voice, int Pitch);

    private sealed class MergedNote
    {
        public int Part { get; init; }
        public string Voice { get; init; } = "";
        public int Pitch { get; init; }
        public Fraction Start { get; init; }
        public Fraction End { get; set; }
        public int Order { get; init; }
        public bool TieStart { get; init; }
        public bool TieStop { get; init; }
    }

    private static void AlignMeasures(List<PartState> parts, MusicXmlLimits limits, CancellationToken ct)
    {
        var first = parts[0];
        var sameSequences = true;
        foreach (var part in parts)
        {
            if (part.Measures.Count != first.Measures.Count)
            {
                sameSequences = false;
                break;
            }
            for (var m = 0; m < first.Measures.Count; m++)
            {
                if (!string.Equals(part.Measures[m].Number, first.Measures[m].Number, StringComparison.Ordinal))
                {
                    sameSequences = false;
                    break;
                }
            }
            if (!sameSequences)
                break;
        }

        if (sameSequences)
        {
            var start = Fraction.Zero;
            for (var m = 0; m < first.Measures.Count; m++)
            {
                ct.ThrowIfCancellationRequested();
                var length = Fraction.Zero;
                foreach (var part in parts)
                {
                    var measure = part.Measures[m];
                    measure.Start = start;
                    if (measure.Length.CompareTo(length) > 0)
                        length = measure.Length;
                }
                start += length;
                CheckTime(start, limits);
            }
            return;
        }

        var numberId = new Dictionary<string, int>(StringComparer.Ordinal);
        var nodeCount = 0;
        var edges = new List<List<int>>();
        var indegree = new List<int>();
        var seenEdges = new HashSet<(int From, int To)>();
        var parent = new int[parts.Count];
        for (var p = 0; p < parent.Length; p++)
            parent[p] = p;
        int Find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }
        void Union(int a, int b)
        {
            a = Find(a);
            b = Find(b);
            if (a != b)
                parent[b] = a;
        }
        var firstPartOfNumber = new Dictionary<int, int>();
        for (var p = 0; p < parts.Count; p++)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var previous = -1;
            foreach (var measure in parts[p].Measures)
            {
                ct.ThrowIfCancellationRequested();
                if (!seen.Add(measure.Number))
                    throw Unsupported($"measure number '{measure.Number}' is repeated in part {p + 1} while parts don't share the same measure sequence");
                if (!numberId.TryGetValue(measure.Number, out var id))
                {
                    id = nodeCount++;
                    numberId[measure.Number] = id;
                    edges.Add([]);
                    indegree.Add(0);
                }
                if (firstPartOfNumber.TryGetValue(id, out var owner))
                    Union(p, owner);
                else
                    firstPartOfNumber[id] = p;
                if (previous >= 0 && seenEdges.Add((previous, id)))
                {
                    edges[previous].Add(id);
                    indegree[id]++;
                }
                previous = id;
            }
        }
        var root = Find(0);
        for (var p = 1; p < parts.Count; p++)
        {
            if (Find(p) != root)
                throw Unsupported("parts don't share enough measure numbers to align different measure layouts");
        }
        var ready = new PriorityQueue<int, int>();
        for (var id = 0; id < nodeCount; id++)
        {
            if (indegree[id] == 0)
                ready.Enqueue(id, id);
        }
        var order = new List<int>(nodeCount);
        while (ready.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var id = ready.Dequeue();
            order.Add(id);
            foreach (var next in edges[id])
            {
                if (--indegree[next] == 0)
                    ready.Enqueue(next, next);
            }
        }
        if (order.Count != nodeCount)
            throw Unsupported("measure numbers conflict between parts");

        var lengths = new Fraction[nodeCount];
        Array.Fill(lengths, Fraction.Zero);
        foreach (var part in parts)
        {
            foreach (var measure in part.Measures)
            {
                var id = numberId[measure.Number];
                if (measure.Length.CompareTo(lengths[id]) > 0)
                    lengths[id] = measure.Length;
            }
        }
        var starts = new Fraction[nodeCount];
        var current = Fraction.Zero;
        foreach (var id in order)
        {
            ct.ThrowIfCancellationRequested();
            starts[id] = current;
            current += lengths[id];
            CheckTime(current, limits);
        }
        foreach (var part in parts)
        {
            foreach (var measure in part.Measures)
                measure.Start = starts[numberId[measure.Number]];
        }
    }

    private static bool HasPlaybackMarkers(IEnumerable<PartState> parts) =>
        parts.Any(p => p.Measures.Any(m => m.RepeatForward || m.RepeatBackward || m.EndingNumbers.Count > 0));

    private static string MarkerSignature(IReadOnlyList<MeasureData> measures) =>
        string.Join('|', measures.Select(m =>
            $"{m.RepeatForward},{m.RepeatBackward},{m.RepeatTimes},{string.Join(',', m.EndingNumbers)}"));

    /// <summary>
    /// Expands simple forward/backward repeats and numbered endings into one playback order shared by all parts.
    /// Returns false with fallback=false when the score has no repeat markers; returns false with fallback=true when
    /// the markers are complex or disagree between parts, so the caller plays the score once with a notice.
    /// </summary>
    private static bool TryBuildPlayback(List<PartState> parts, MusicXmlLimits limits, CancellationToken ct,
        out bool fallback, out List<int> order, out List<Fraction> starts)
    {
        fallback = false;
        order = [];
        starts = [];
        var first = parts[0];
        for (var p = 1; p < parts.Count; p++)
        {
            if (parts[p].Measures.Count != first.Measures.Count)
            {
                fallback = true;
                return false;
            }
            for (var m = 0; m < first.Measures.Count; m++)
                if (!string.Equals(parts[p].Measures[m].Number, first.Measures[m].Number, StringComparison.Ordinal))
                {
                    fallback = true;
                    return false;
                }
        }

        PartState? control = null;
        string? signature = null;
        foreach (var part in parts)
        {
            if (!HasPlaybackMarkers([part]))
                continue;
            var partSignature = MarkerSignature(part.Measures);
            if (control is null)
            {
                control = part;
                signature = partSignature;
            }
            else if (signature != partSignature)
            {
                fallback = true;
                return false;
            }
        }
        if (control is null)
            return false;

        // Endings without repeats and forward-only repeats are clearer as a linear performance with a notice.
        if (control.Measures.Any(m => m.EndingNumbers.Count > 0) &&
            !control.Measures.Any(m => m.RepeatBackward))
        {
            fallback = true;
            return false;
        }

        var lengths = new Fraction[first.Measures.Count];
        for (var m = 0; m < lengths.Length; m++)
        {
            lengths[m] = Fraction.Zero;
            foreach (var part in parts)
                if (part.Measures[m].Length.CompareTo(lengths[m]) > 0)
                    lengths[m] = part.Measures[m].Length;
        }

        var passes = new Dictionary<int, int>();
        int? activeStart = null;
        int? activeBackward = null;
        var activeTimes = 2;
        var afterRepeat = 0; // where a backward repeat without a forward one goes back to
        var i = 0;
        var visited = 0;
        var time = Fraction.Zero;
        while (i < control.Measures.Count)
        {
            ct.ThrowIfCancellationRequested();
            if (++visited > limits.MaxPlayedMeasures)
                throw TooLarge($"repeat expansion exceeds {limits.MaxPlayedMeasures} played measures");
            var measure = control.Measures[i];
            var currentPass = activeStart.HasValue ? passes.GetValueOrDefault(activeStart.Value, 1) : 1;
            if (measure.EndingNumbers.Count > 0 && !measure.EndingNumbers.Contains(currentPass))
            {
                i++;
                continue;
            }
            // On a later pass over the same section its state stays.
            if (measure.RepeatForward && activeStart != i)
            {
                if (activeStart.HasValue)
                {
                    if (activeBackward is { } previousEnd && i > previousEnd
                        && passes.GetValueOrDefault(activeStart.Value, 1) >= activeTimes)
                    {
                        activeStart = null;
                        activeBackward = null;
                        activeTimes = 2;
                    }
                    else
                    {
                        fallback = true;
                        return false;
                    }
                }
                activeStart = i;
                activeBackward = null;
                activeTimes = 2;
            }

            order.Add(i);
            starts.Add(time);
            time += lengths[i];
            CheckTime(time, limits);

            if (measure.RepeatBackward)
            {
                var start = activeStart ?? afterRepeat;
                // Three endings need three passes, whatever the first barline says.
                var times = Math.Max(measure.RepeatTimes, HighestEnding(control.Measures, start, i));
                var pass = passes.GetValueOrDefault(start, 1);
                var endIndex = i;
                activeStart = start;
                activeBackward = endIndex;
                activeTimes = times;
                if (pass < times)
                {
                    passes[start] = pass + 1;
                    i = start;
                    continue;
                }
                // Without another ending to come, the repeated section is over.
                if (i + 1 >= control.Measures.Count || control.Measures[i + 1].EndingNumbers.Count == 0)
                {
                    activeStart = null;
                    activeBackward = null;
                    activeTimes = 2;
                    afterRepeat = i + 1;
                }
            }
            if (measure.EndingStop && activeStart.HasValue && activeBackward is { } back
                && i >= back && passes.GetValueOrDefault(activeStart.Value, 1) >= activeTimes)
            {
                activeStart = null;
                activeBackward = null;
                activeTimes = 2;
                afterRepeat = i + 1;
            }
            i++;
        }
        // Music that no pass reaches must not be lost: the score is played once from start to end instead.
        fallback = order.Distinct().Count() != control.Measures.Count;
        return !fallback;
    }

    /// <summary>The highest ending number of the section that starts at <paramref name="start"/> and repeats at <paramref name="backward"/>.</summary>
    private static int HighestEnding(IReadOnlyList<MeasureData> measures, int start, int backward)
    {
        var highest = 1;
        for (var m = start; m < measures.Count && (m <= backward || (measures[m].EndingNumbers.Count > 0 && !measures[m].RepeatForward)); m++)
            foreach (var number in measures[m].EndingNumbers)
                highest = Math.Max(highest, number);
        return highest;
    }

    private static MidiScore Build(Parser parser, MusicXmlLimits limits, CancellationToken ct, out bool simplified)
    {
        ct.ThrowIfCancellationRequested();
        var simplifiedLocal = parser.Simplified;
        simplified = simplifiedLocal;
        var parts = parser.Parts;
        if (parts.Count == 0)
            throw new ConversionRefusedException(EmptyKey);
        AlignMeasures(parts, limits, ct);

        List<int>? playOrder = null;
        List<Fraction>? playStarts = null;
        if (HasPlaybackMarkers(parts))
        {
            if (TryBuildPlayback(parts, limits, ct, out var fallback, out var order, out var starts))
            {
                playOrder = order;
                playStarts = starts;
            }
            else if (fallback)
                simplifiedLocal = true;
        }

        var byTie = new Dictionary<TieKey, List<MergedNote>>();
        var noteOrder = 0;
        void AddRaw(int partIndex, MeasureData measure, Fraction measureStart, RawNote note)
        {
            var start = measureStart + note.StartOffset;
            var end = measureStart + note.EndOffset;
            CheckTime(start, limits);
            CheckTime(end, limits);
            var key = new TieKey(partIndex, note.Voice, note.Pitch);
            if (!byTie.TryGetValue(key, out var group))
                byTie[key] = group = [];
            group.Add(new MergedNote
            {
                Part = partIndex,
                Voice = note.Voice,
                Pitch = note.Pitch,
                Start = start,
                End = end,
                Order = noteOrder++,
                TieStart = note.TieStart,
                TieStop = note.TieStop,
            });
        }
        if (playOrder is not null && playStarts is not null)
        {
            for (var k = 0; k < playOrder.Count; k++)
            {
                ct.ThrowIfCancellationRequested();
                var index = playOrder[k];
                for (var p = 0; p < parts.Count; p++)
                {
                    var measure = parts[p].Measures[index];
                    foreach (var note in measure.Notes)
                        AddRaw(p, measure, playStarts[k], note);
                }
            }
        }
        else
        {
            for (var p = 0; p < parts.Count; p++)
            {
                var part = parts[p];
                for (var m = 0; m < part.Measures.Count; m++)
                {
                    ct.ThrowIfCancellationRequested();
                    var measure = part.Measures[m];
                    foreach (var note in measure.Notes)
                        AddRaw(p, measure, measure.Start, note);
                }
            }
        }

        var partNotes = new List<MergedNote>[parts.Count];
        for (var i = 0; i < partNotes.Length; i++)
            partNotes[i] = [];
        foreach (var (key, rawGroup) in byTie)
        {
            rawGroup.Sort((a, b) =>
            {
                var byStart = a.Start.CompareTo(b.Start);
                return byStart != 0 ? byStart : a.Order.CompareTo(b.Order);
            });
            var mergedNotes = new List<MergedNote>();
            MergedNote? open = null;
            foreach (var note in rawGroup)
            {
                // TieStop only matches when the source note is exactly at the previous segment's end.
                if (note.TieStop && open is not null && open.End.SameAs(note.Start))
                {
                    open.End = note.End;
                    if (!note.TieStart)
                        open = null;
                    continue;
                }
                mergedNotes.Add(note);
                open = note.TieStart ? note : null;
            }
            for (var i = 1; i < mergedNotes.Count; i++)
            {
                if (mergedNotes[i].Start.CompareTo(mergedNotes[i - 1].End) < 0)
                    throw new ConversionRefusedException("error.musicxml_unsupported",
                        $"overlapping notes of the same pitch in part {key.Part + 1}, voice {key.Voice}");
            }
            partNotes[key.Part].AddRange(mergedNotes);
        }

        foreach (var notes in partNotes)
            notes.Sort((a, b) =>
            {
                var byStart = a.Start.CompareTo(b.Start);
                if (byStart != 0)
                    return byStart;
                var byPitch = a.Pitch.CompareTo(b.Pitch);
                return byPitch != 0 ? byPitch : a.Order.CompareTo(b.Order);
            });

        var streams = partNotes.SelectMany(notes => notes.Select(n => (n.Part, n.Voice))).Distinct()
            .OrderBy(s => s.Part).ThenBy(s => s.Voice, StringComparer.Ordinal).ToList();
        if (streams.Count == 0)
            throw new ConversionRefusedException(EmptyKey);
        if (streams.Count > limits.MaxVoices)
            throw TooLarge($"over {limits.MaxVoices} pitched voices");
        var channelPool = new int[16];
        var poolIndex = 0;
        for (var c = 0; c < 16; c++)
        {
            if (c != 9)
                channelPool[poolIndex++] = c;
        }
        var channels = new Dictionary<(int Part, string Voice), int>();
        if (streams.Count <= 15)
        {
            for (var i = 0; i < streams.Count; i++)
                channels[streams[i]] = channelPool[i];
        }
        else
        {
            // Once every melodic channel is in use, voices of one part share that part's channel.
            var partsWithNotes = streams.Select(s => s.Part).Distinct().OrderBy(p => p).ToList();
            if (partsWithNotes.Count > 15)
                throw Unsupported($"over 15 separate parts with pitched notes need shared MIDI channels");
            var partChannel = new Dictionary<int, int>();
            for (var i = 0; i < partsWithNotes.Count; i++)
                partChannel[partsWithNotes[i]] = channelPool[i];
            foreach (var stream in streams)
                channels[stream] = partChannel[stream.Part];
        }

        var tracks = new List<MidiPartTrack>();
        for (var p = 0; p < parts.Count; p++)
        {
            ct.ThrowIfCancellationRequested();
            if (partNotes[p].Count == 0)
                continue;
            var events = new List<MidiNoteEvent>();
            var lastEndByPitch = new Dictionary<(int Channel, int Pitch), long>();
            foreach (var note in partNotes[p])
            {
                ct.ThrowIfCancellationRequested();
                var startTick = ToTick(note.Start, limits);
                var endTick = ToTick(note.End, limits);
                if (endTick <= startTick)
                {
                    if (startTick == long.MaxValue)
                        throw TooLarge("MIDI time is too long");
                    endTick = startTick + 1;
                }
                var channel = channels[(p, note.Voice)];
                if (lastEndByPitch.TryGetValue((channel, note.Pitch), out var previousEnd) && startTick < previousEnd)
                    throw Unsupported($"notes of pitch {note.Pitch} in part {p + 1}, voice {note.Voice} overlap after MIDI quantization on one MIDI channel");
                lastEndByPitch[(channel, note.Pitch)] = endTick;
                events.Add(new MidiNoteEvent(channel, note.Pitch, startTick, endTick, Velocity));
            }
            tracks.Add(new MidiPartTrack(LimitTrackName(parts[p].Name), events));
        }
        if (tracks.Count == 0)
            throw new ConversionRefusedException(EmptyKey);

        var tempos = new SortedDictionary<long, int>();
        var timeSignatures = new SortedDictionary<long, (int Numerator, int Denominator)>();
        var keySignatures = new SortedDictionary<long, (int Fifths, bool IsMinor)>();
        Dictionary<int, List<Fraction>>? startsByMeasure = null;
        if (playOrder is not null && playStarts is not null)
        {
            startsByMeasure = [];
            for (var k = 0; k < playOrder.Count; k++)
            {
                var index = playOrder[k];
                if (!startsByMeasure.TryGetValue(index, out var list))
                    startsByMeasure[index] = list = [];
                list.Add(playStarts[k]);
            }
        }
        void AddMetaAt(RawMeta meta, Fraction baseTime)
        {
            var time = baseTime + meta.Offset;
            CheckTime(time, limits);
            var tick = ToTick(time, limits);
            switch (meta.Kind)
            {
                case MetaKind.Tempo:
                    if (tempos.TryGetValue(tick, out var existingTempo) && existingTempo != meta.Value)
                        simplifiedLocal = true;
                    tempos[tick] = meta.Value; // the last event on a tick wins
                    break;
                case MetaKind.TimeSignature:
                    var timeSignature = (meta.Value, meta.Extra);
                    if (timeSignatures.TryGetValue(tick, out var existingTime) && existingTime != timeSignature)
                        simplifiedLocal = true;
                    timeSignatures[tick] = timeSignature;
                    break;
                case MetaKind.KeySignature:
                    var keySignature = (meta.Value, meta.Extra != 0);
                    if (keySignatures.TryGetValue(tick, out var existingKey) && existingKey != keySignature)
                        simplifiedLocal = true;
                    keySignatures[tick] = keySignature;
                    break;
            }
        }
        foreach (var meta in parser.Meta)
        {
            ct.ThrowIfCancellationRequested();
            if (startsByMeasure is not null)
            {
                if (startsByMeasure.TryGetValue(meta.Measure.Index, out var occurrences))
                    foreach (var occurrenceStart in occurrences)
                        AddMetaAt(meta, occurrenceStart);
            }
            else
                AddMetaAt(meta, meta.Measure.Start);
        }

        simplified = simplifiedLocal;
        return new MidiScore(
            [.. tempos.Select(pair => new MidiTempo(pair.Key, pair.Value))],
            [.. timeSignatures.Select(pair => new MidiTimeSignature(pair.Key, pair.Value.Numerator, pair.Value.Denominator))],
            [.. keySignatures.Select(pair => new MidiKeySignature(pair.Key, pair.Value.Fifths, pair.Value.IsMinor))],
            tracks);
    }

    private static string LimitTrackName(string name) => name.Length <= 256 ? name : name[..256];

    private static void CheckTime(Fraction time, MusicXmlLimits limits)
    {
        if (time.Numerator.Sign < 0)
            throw Invalid("music position is before the start of the score");
        if (time.Numerator.GetBitLength() > limits.MaxTimingBits || time.Denominator.GetBitLength() > limits.MaxTimingBits)
            throw TooLarge("timing resolution is too complex");
    }

    private static long ToTick(Fraction time, MusicXmlLimits limits)
    {
        CheckTime(time, limits);
        var ticks = (time.Numerator * MidiWriter.TicksPerQuarter * 2 + time.Denominator) / (time.Denominator * 2);
        if (ticks > long.MaxValue)
            throw TooLarge("MIDI time is too long");
        return (long)ticks;
    }
}
