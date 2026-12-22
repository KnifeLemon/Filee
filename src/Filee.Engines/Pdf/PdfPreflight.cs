// A structure check that every PDF Filee did not write itself passes before PDFsharp, PdfPig or PDFium reads it. The
// libraries trust a file's structure in ways a few kilobytes can turn against them:
// - PDFsharp's object parser reads arrays and dictionaries recursively and PdfReader.Open reads every object, the ones
//   in object streams included: about 2,000 "[" in one object overflow a 1 MB stack, and a stack overflow ends the
//   process with every conversion in it.
// - PDFsharp flattens the page tree recursively as well (a chain of about 3,000 /Kids overflows the stack, and so does
//   a /Kids array that names its own node), PdfPig does the same deeper down, and PDFsharp expands a page tree whose
//   /Kids name the same node many times into every page that makes, a hundred million from a few hundred bytes.
// - PDFium and PDFsharp take a page tree's /Count as the number of pages, so a file that claims a million pages makes
//   a million (blank) images.
// - PdfPig reads the name trees of the catalog's /Names recursively when it opens a file, and overflows the stack on one
//   that names a node inside itself.
// - Object, cross-reference and content streams are unpacked with no limit: a few kilobytes of deflated data unpack to
//   gigabytes, which the libraries then hold and parse.
//
// The check reads the file the way PDFsharp's parser does and refuses it with error.document_too_complex (nested too
// deeply) for its structure and error.document_too_large (unpacks to too much data, too many pages) for its size when:
// - arrays and dictionaries nest more than MaxDepth deep in any object, the trailer, or an object in an object stream;
// - the page tree (followed from the catalog's /Pages) is deeper than MaxPageTreeDepth, names a node inside itself,
//   makes more than MaxPages pages once every /Kids entry is followed, or a /Count says more than MaxPages;
// - for PdfPig (forPdfPig), a name tree of the catalog's /Names is deeper than MaxDepth, names a node inside itself, or
//   holds more than MaxNameTreeEntries entries once every /Kids entry is followed. Other trees (fields, number trees)
//   only Filee's own code reads, within its own limits, so they are left to it;
// - the object, cross-reference and content streams (pages and forms) unpack to more than a part (one stream) or more
//   than the file's unpack budget (all of them).
//
// PDFsharp jumps to each object from the cross-reference table, so reading the file from front to back is not enough:
// a string that never closes, or the data of a stream, would hide an object from such a reading while PDFsharp still
// parses it. The check therefore reads from every "obj" and "trailer" keyword in the file, wherever it is (in a string,
// in stream data), the way PDFsharp's parser reads from there: strings with balanced parentheses and escapes,
// comments, hex strings and names, up to the end of the object (a keyword such as endobj or stream at the top level).
// Readings overlap only in damaged or crafted files; the bytes read in all are capped at a few times the file. Every
// stream with /N is unpacked as an object stream (PDFsharp doesn't need /Type /ObjStm) and each object read from the
// offset its header gives. When an object number has more than one definition (an updated file), the page tree is
// judged by the worst of them, whichever the cross-reference table picks.
//
// Streams are unpacked by Filee's own bounded decoders (Flate, LZW, ASCII85, ASCIIHex, RunLength and PNG predictors),
// not the libraries', so a bomb is refused before anything holds it. Encrypted files are read as they are: their object
// streams are what PDFsharp parses before it decrypts, and their content streams can't be measured (PdfPig and PDFium
// have their own nesting limits for those).

using System.Globalization;
using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;
using Microsoft.Win32.SafeHandles;

namespace Filee.Engines.Pdf;

/// <summary>Refuses PDFs whose structure the PDF libraries would overflow the stack or exhaust memory on.</summary>
internal static class PdfPreflight
{
    /// <summary>
    /// Arrays and dictionaries inside each other at most. Real files nest a handful of levels (a page tree, an outline
    /// and a structure tree link their entries by reference); PDFsharp overflowed a 1 MB stack at about 1,900.
    /// </summary>
    public const int MaxDepth = 256;

    /// <summary>Page tree levels at most; real trees have a few. PDFsharp overflowed a 1 MB stack at about 3,000.</summary>
    public const int MaxPageTreeDepth = 256;

    /// <summary>Pages a file may make once every /Kids entry is followed, and the largest /Count it may give.</summary>
    public const int MaxPages = 100_000;

    /// <summary>How many times its size (and its unpacked object streams) a file may be read in all.</summary>
    private const int MaxReadsPerByte = 4;

    /// <summary>What may always be read, whatever the file's size.</summary>
    private const long ReadFloor = 16L * 1024 * 1024;

    /// <summary>What the object, cross-reference and content streams may unpack to in all, at least.</summary>
    private const long UnpackFloor = 32L * 1024 * 1024;

    /// <summary>How many times its size they may unpack to in all; real streams deflate a few times over.</summary>
    private const int UnpackPerByte = 64;

    /// <summary>
    /// Entries the name trees may hold once every /Kids entry is followed (checked for PdfPig, which reads them all when
    /// it opens a file).
    /// </summary>
    public const int MaxNameTreeEntries = 1_000_000;

    /// <summary>Tokens one value may have: a /Kids array of <see cref="MaxPages"/> references, and some.</summary>
    private const int MaxValueTokens = 3 * MaxPages + 1_000;

    private const string ErrorKey = "error.document_too_large";

    /// <summary>
    /// Checks the PDF at <paramref name="path"/>, reading it in windows (it is not loaded whole). With
    /// <paramref name="forPdfPig"/> its name trees are checked too.
    /// </summary>
    /// <exception cref="ConversionRefusedException">The file is beyond the limits.</exception>
    public static void Check(string path, CancellationToken cancellationToken = default, bool forPdfPig = false)
    {
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        new Checker(new Source(file), forPdfPig, cancellationToken).Run();
    }

    /// <summary>Checks a PDF in memory.</summary>
    /// <exception cref="ConversionRefusedException">The file is beyond the limits.</exception>
    public static void Check(byte[] pdf, CancellationToken cancellationToken = default, bool forPdfPig = false) =>
        new Checker(new Source(pdf), forPdfPig, cancellationToken).Run();

    /// <summary><paramref name="pdf"/>, once checked.</summary>
    /// <exception cref="ConversionRefusedException">The file is beyond the limits.</exception>
    public static byte[] Checked(byte[] pdf, CancellationToken cancellationToken = default, bool forPdfPig = false)
    {
        Check(pdf, cancellationToken, forPdfPig);
        return pdf;
    }

    private static ConversionRefusedException Refused(string reason) => new(ErrorKey, reason);

    /// <summary>A file refused for its structure (nesting, a tree that contains itself) rather than its size.</summary>
    private static ConversionRefusedException TooComplex(string reason) => new(Documents.DocumentLimits.ErrorKey, reason);

    private static ConversionRefusedException TooDeep() =>
        TooComplex($"the PDF nests arrays or dictionaries more than {MaxDepth} deep");

    // ───────────────────────── The check ─────────────────────────

    /// <summary>Where one definition of an object starts (after "N G obj", or in an unpacked object stream).</summary>
    private readonly record struct Definition(Source Source, long At, long StreamAt, Facts Facts);

    /// <summary>What a reading of an object noticed among the top-level entries of its dictionary.</summary>
    [Flags]
    private enum Facts
    {
        None = 0,
        N = 1, // an object stream (PDFsharp doesn't need /Type /ObjStm)
        Kids = 2, // a page tree node
        Contents = 4, // a page (or an annotation, whose /Contents is a string)
        Structural = 8, // /Type /XRef, /Type /ObjStm or /Subtype /Form: a stream the libraries parse
        Catalog = 16, // /Type /Catalog
        Root = 32, // a trailer or cross-reference stream's /Root
    }

    private sealed class Checker(Source file, bool nameTrees, CancellationToken cancellationToken)
    {
        /// <summary>Values read once already, by where they start: shared /Kids arrays are read once.</summary>
        private readonly Dictionary<(Source, long), object?> _values = [];

        /// <summary>Every definition of each numbered object; more than one after an update.</summary>
        private readonly Dictionary<long, List<Definition>> _objects = [];

        /// <summary>Streams already unpacked, by where their dictionary starts.</summary>
        private readonly HashSet<(Source, long)> _unpacked = [];

        private long _read;
        private long _allowed = file.Length * MaxReadsPerByte + ReadFloor;
        private long _unpackLeft = Math.Min(BoundedXml.MaxPackageBytes, Math.Max(UnpackFloor, file.Length * UnpackPerByte));

        public void Run()
        {
            var starts = new List<(long Start, long? Number)>();
            Keywords("obj"u8, starts, numbered: true);
            Keywords("trailer"u8, starts, numbered: false);
            starts.Sort((a, b) => a.Start.CompareTo(b.Start));
            var definitions = new List<Definition>();
            foreach (var (start, number) in starts)
            {
                var (streamAt, facts) = Read(file, start);
                var definition = new Definition(file, start, streamAt, facts);
                definitions.Add(definition);
                if (number is { } n)
                    Add(n, definition);
            }

            // Object streams first: the objects in them (page tree nodes, pages) count as well. They hold no streams.
            for (int i = 0, read = definitions.Count; i < read; i++)
            {
                if (definitions[i].StreamAt >= 0 && definitions[i].Facts.HasFlag(Facts.N))
                    definitions.AddRange(ObjectStream(definitions[i]));
            }
            foreach (var definition in definitions)
            {
                if (definition.StreamAt >= 0 && definition.Facts.HasFlag(Facts.Structural))
                    Measure(definition);
            }
            foreach (var definition in definitions)
            {
                if (definition.Facts.HasFlag(Facts.Contents))
                    PageContents(definition);
            }
            var catalogs = Catalogs(definitions);
            PageTree(catalogs);
            if (nameTrees)
                NameTrees(catalogs);
        }

        private void Add(long number, Definition definition)
        {
            if (!_objects.TryGetValue(number, out var list))
                _objects[number] = list = [];
            list.Add(definition);
        }

        /// <summary>Every <paramref name="keyword"/> standing as a token of its own, with where the reading starts after it.</summary>
        private void Keywords(ReadOnlySpan<byte> keyword, List<(long, long?)> starts, bool numbered)
        {
            for (var at = file.IndexOf(keyword, 0); at >= 0; at = file.IndexOf(keyword, at + 1))
            {
                if (!Ends(file[at - 1]) || !Ends(file[at + keyword.Length]))
                    continue;
                starts.Add((at + keyword.Length, numbered ? Number(at) : null));
                if ((starts.Count & 0xFFF) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
            }
        }

        /// <summary>The object number of "N G obj" whose keyword is at <paramref name="keyword"/>.</summary>
        private long? Number(long keyword)
        {
            var at = keyword - 1;
            return Digits(ref at, out _, out _) && Digits(ref at, out var from, out var to)
                && long.TryParse(Text(file, from, to - from), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                ? number
                : null;
        }

        /// <summary>Steps back over white space and then up to 12 digits, which are at [from, to); false without any digit.</summary>
        private bool Digits(ref long at, out long from, out long to)
        {
            while (at >= 0 && IsSpace(file[at]))
                at--;
            to = at + 1;
            while (at >= 0 && file[at] is >= '0' and <= '9' && to - at <= 12)
                at--;
            from = at + 1;
            return from < to;
        }

        /// <summary>
        /// Reads one object as PDFsharp would from <paramref name="at"/>, refusing it when it nests too deeply. Returns
        /// where its stream data begins (after "stream", else -1) and what its top-level entries say. An object after
        /// "obj" ends at a keyword such as endobj; with <paramref name="oneValue"/> (in an object stream) after its value.
        /// </summary>
        private (long StreamAt, Facts Facts) Read(Source source, long at, bool oneValue = false)
        {
            var checkpoint = at;
            var depth = 0;
            var topIsDictionary = false;
            var facts = Facts.None;
            var typeKey = false; // the last top-level name was /Type or /Subtype, so this one is its value
            while (true)
            {
                if (at - checkpoint > 1 << 20)
                {
                    Spend(at - checkpoint);
                    checkpoint = at;
                }
                var kind = Next(source, ref at, out var start, out var length);
                switch (kind)
                {
                    case Kind.End:
                        Spend(at - checkpoint);
                        return (-1, facts);
                    case Kind.DictionaryOpen or Kind.ArrayOpen:
                        if (++depth > MaxDepth)
                            throw TooDeep();
                        if (depth == 1)
                            topIsDictionary = kind == Kind.DictionaryOpen;
                        break;
                    case Kind.DictionaryClose or Kind.ArrayClose:
                        if (depth == 0)
                        {
                            Spend(at - checkpoint);
                            return (-1, facts); // a stray closer: the parser stops with an error
                        }
                        depth--;
                        break;
                    case Kind.Name when depth == 1 && topIsDictionary && length <= 16:
                        var name = NameText(source, start, length);
                        if (typeKey && name is "XRef" or "ObjStm" or "Form")
                            facts |= Facts.Structural;
                        if (typeKey && name == "Catalog")
                            facts |= Facts.Catalog;
                        facts |= name switch
                        {
                            "N" => Facts.N,
                            "Kids" => Facts.Kids,
                            "Contents" => Facts.Contents,
                            "Root" => Facts.Root,
                            _ => Facts.None,
                        };
                        typeKey = name is "Type" or "Subtype";
                        continue;
                    case Kind.Regular when depth == 0 && length <= 9:
                        var word = Text(source, start, length);
                        if (word is "stream" or "endobj" or "obj" or "endstream" or "trailer" or "xref" or "startxref")
                        {
                            Spend(at - checkpoint);
                            return (word == "stream" ? at : -1, facts);
                        }
                        break;
                }
                typeKey = false;
                if (oneValue && depth == 0)
                {
                    Spend(at - checkpoint);
                    return (-1, facts);
                }
            }
        }

        /// <summary>Counts bytes read; refuses a file that would be read too many times over.</summary>
        private void Spend(long bytes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _read += bytes;
            if (_read > _allowed)
                throw TooComplex("the PDF's objects overlap each other too often to be checked safely");
        }

        /// <summary>One value read from <paramref name="at"/> in <paramref name="source"/>, its bytes counted as read.</summary>
        private object? ValueAt(Source source, long at)
        {
            if (_values.TryGetValue((source, at), out var known))
                return known;
            var from = at;
            var tokens = MaxValueTokens;
            var value = Value(source, ref at, 0, ref tokens);
            Spend(at - from);
            _values[(source, from)] = value;
            return value;
        }

        // ───────────────────────── Object streams ─────────────────────────

        /// <summary>Unpacks the object stream <paramref name="definition"/> and reads the objects its header lists.</summary>
        private List<Definition> ObjectStream(Definition definition)
        {
            var found = new List<Definition>();
            if (ValueAt(definition.Source, definition.At) is not Dictionary<string, object?> dictionary)
                return found;
            var counts = Integers(dictionary.GetValueOrDefault("N"));
            if (counts.Count == 0)
                return found; // no object can be looked up in it
            // PDFsharp takes /N and /First only as integers in the dictionary itself (it fails on one by reference);
            // references are followed here all the same.
            var firsts = dictionary.TryGetValue("First", out var first) ? Integers(first) : [0];
            if (firsts.Count == 0 || Unpack(definition, dictionary) is not { } data)
                return found; // PDFsharp can't unpack it either, so it parses nothing of it
            _allowed += (long)data.Length * MaxReadsPerByte;
            var unpacked = new Source(data);

            // The header: pairs of object number and offset (from /First), as many as /N says (and the data can hold).
            var entries = new List<(long Number, long Offset)>();
            var pairs = Math.Min(counts.Max(), data.Length / 4 + 1);
            long position = 0;
            long number = 0;
            for (var i = 0L; i < pairs * 2; i++)
            {
                if (Next(unpacked, ref position, out var tokenStart, out var length) != Kind.Regular
                    || !long.TryParse(Text(unpacked, tokenStart, length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                    break;
                if (i % 2 == 0)
                    number = value;
                else
                    entries.Add((number, value));
            }
            Spend(position);
            foreach (var from in firsts)
            {
                foreach (var (objectNumber, offset) in entries)
                {
                    var objectAt = from + offset;
                    if (objectAt < 0 || objectAt >= data.Length)
                        continue;
                    var (_, facts) = Read(unpacked, objectAt, oneValue: true);
                    var inStream = new Definition(unpacked, objectAt, -1, facts & ~(Facts.N | Facts.Structural));
                    found.Add(inStream);
                    Add(objectNumber, inStream);
                }
            }
            return found;
        }

        // ───────────────────────── Streams ─────────────────────────

        /// <summary>Unpacks a cross-reference, object or form stream once, counting it against the budget.</summary>
        private void Measure(Definition definition)
        {
            if (ValueAt(definition.Source, definition.At) is Dictionary<string, object?> dictionary)
                Unpack(definition, dictionary);
        }

        /// <summary>Unpacks each content stream of a page once, counting them against the budget.</summary>
        private void PageContents(Definition definition)
        {
            if (ValueAt(definition.Source, definition.At) is not Dictionary<string, object?> dictionary)
                return;
            var contents = dictionary.GetValueOrDefault("Contents");
            if (contents is Reference array && Targets(array).OfType<List<object?>>().FirstOrDefault() is { } parts)
                contents = parts;
            var references = contents switch
            {
                Reference one => [one],
                List<object?> list => list.OfType<Reference>().ToList(),
                _ => [],
            };
            foreach (var reference in references)
            {
                if (!_objects.TryGetValue(reference.Number, out var streams))
                    continue;
                foreach (var stream in streams)
                {
                    if (stream.StreamAt >= 0 && ValueAt(stream.Source, stream.At) is Dictionary<string, object?> streamDictionary)
                        Unpack(stream, streamDictionary);
                }
            }
        }

        /// <summary>
        /// The stream's data unpacked as the libraries would, or null when its filters can't be unpacked (an image
        /// codec, damage, encryption). Each stream is unpacked once; a second call returns null.
        /// </summary>
        /// <exception cref="ConversionRefusedException">It unpacks to more than a part or the file's budget.</exception>
        private byte[]? Unpack(Definition definition, Dictionary<string, object?> dictionary)
        {
            if (!_unpacked.Add((definition.Source, definition.At)))
                return null;
            var source = definition.Source;
            // The data starts after the end of line that follows "stream".
            var dataAt = definition.StreamAt;
            if (source[dataAt] == '\r')
                dataAt++;
            if (source[dataAt] == '\n')
                dataAt++;
            // Its end: the longest of /Length and the next "endstream" (the decoders stop at the end of the packed
            // data, so more bytes than they take never unpack to less).
            var end = source.IndexOf("endstream"u8, dataAt);
            foreach (var length in Integers(dictionary.GetValueOrDefault("Length")))
            {
                if (length >= 0 && length <= source.Length - dataAt)
                    end = Math.Max(end, dataAt + length);
            }
            if (end < 0)
                end = source.Length;
            if (end - dataAt > BoundedXml.MaxPartBytes)
                throw Refused($"a stream of the PDF is larger than {BoundedXml.Size(BoundedXml.MaxPartBytes)}");
            var data = source.Read(dataAt, (int)(end - dataAt));
            Spend(data.Length);

            var filters = Resolve(dictionary.GetValueOrDefault("Filter")) switch
            {
                Name name => [name.Value],
                List<object?> list => list.Select(Resolve).OfType<Name>().Select(n => n.Value).ToList(),
                _ => new List<string>(),
            };
            var parameters = Resolve(dictionary.GetValueOrDefault("DecodeParms")) switch
            {
                Dictionary<string, object?> one => [one],
                List<object?> list => list.Select(p => Resolve(p) as Dictionary<string, object?>).ToList(),
                _ => new List<Dictionary<string, object?>?>(),
            };
            for (var i = 0; i < filters.Count && data is not null; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var cap = Math.Min(BoundedXml.MaxPartBytes, _unpackLeft);
                var parms = i < parameters.Count ? parameters[i] : null;
                data = filters[i] switch
                {
                    "FlateDecode" or "Fl" => Predicted(Decoders.Inflate(data, cap), parms),
                    "LZWDecode" or "LZW" => Predicted(Decoders.Lzw(data, cap, Integer(parms, "EarlyChange") != 0), parms),
                    "ASCII85Decode" or "A85" => Decoders.Ascii85(data, cap),
                    "ASCIIHexDecode" or "AHx" => Decoders.AsciiHex(data, cap),
                    "RunLengthDecode" or "RL" => Decoders.RunLength(data, cap),
                    _ => null, // an image codec, or Crypt: nothing the libraries parse as structure
                };
                if (data is null)
                    break;
                _unpackLeft -= data.Length;
            }
            return data;

            byte[]? Predicted(byte[]? unpacked, Dictionary<string, object?>? parms) =>
                unpacked is null ? null : Integer(parms, "Predictor") switch
                {
                    null or 1 => unpacked,
                    >= 10 => Decoders.Png(unpacked, Integer(parms, "Colors") ?? 1, Integer(parms, "BitsPerComponent") ?? 8, Integer(parms, "Columns") ?? 1),
                    _ => null, // TIFF predictor: not in object or content streams
                };
        }

        private long? Integer(Dictionary<string, object?>? dictionary, string key) =>
            dictionary is not null && Integers(dictionary.GetValueOrDefault(key)) is [var value, ..] ? value : null;

        /// <summary>The integers <paramref name="value"/> stands for: itself, or what the objects it refers to hold.</summary>
        private List<long> Integers(object? value) => value switch
        {
            long number => [number],
            Reference reference => Targets(reference).OfType<long>().ToList(),
            _ => [],
        };

        /// <summary><paramref name="value"/>, or the first thing the object it refers to holds.</summary>
        private object? Resolve(object? value) => value is Reference reference ? Targets(reference).FirstOrDefault() : value;

        /// <summary>The values of every definition of the object <paramref name="reference"/> names.</summary>
        private IEnumerable<object?> Targets(Reference reference)
        {
            if (!_objects.TryGetValue(reference.Number, out var definitions))
                yield break;
            foreach (var definition in definitions)
            {
                if (ValueAt(definition.Source, definition.At) is var value and not Reference)
                    yield return value;
            }
        }

        // ───────────────────────── Trees ─────────────────────────

        /// <summary>The catalogs: what /Root names in the trailers and cross-reference streams, and every /Type /Catalog.</summary>
        private List<Dictionary<string, object?>> Catalogs(List<Definition> definitions)
        {
            var catalogs = new List<Dictionary<string, object?>>();
            foreach (var definition in definitions)
            {
                if (!definition.Facts.HasFlag(Facts.Catalog) && !definition.Facts.HasFlag(Facts.Root))
                    continue;
                if (ValueAt(definition.Source, definition.At) is not Dictionary<string, object?> dictionary)
                    continue;
                if (definition.Facts.HasFlag(Facts.Catalog))
                    catalogs.Add(dictionary);
                if (dictionary.GetValueOrDefault("Root") is Reference root)
                    catalogs.AddRange(Targets(root).OfType<Dictionary<string, object?>>());
            }
            return catalogs;
        }

        /// <summary>
        /// Follows the page tree from each catalog's /Pages as the libraries do (without their recursion) and refuses one
        /// that is too deep, contains itself, makes more than <see cref="MaxPages"/> pages, or gives a larger /Count.
        /// </summary>
        private void PageTree(List<Dictionary<string, object?>> catalogs) =>
            Walk(catalogs.Select(catalog => catalog.GetValueOrDefault("Pages")), pages: true, MaxPageTreeDepth, MaxPages, "page tree");

        /// <summary>
        /// Follows the name trees of each catalog's /Names (destinations, files, scripts …) the same way: PdfPig reads
        /// them recursively when it opens a file, and overflows the stack on one that contains itself.
        /// </summary>
        private void NameTrees(List<Dictionary<string, object?>> catalogs) =>
            Walk(catalogs.Select(catalog => Resolve(catalog.GetValueOrDefault("Names"))).OfType<Dictionary<string, object?>>()
                .SelectMany(names => names.Values), pages: false, MaxDepth, MaxNameTreeEntries, "name tree");

        /// <summary>A tree node being followed: its definitions' /Kids, and what they made so far.</summary>
        private sealed class Node(long number, List<List<long>> kids)
        {
            public long Number { get; } = number;
            public List<List<long>> Kids { get; } = kids;
            public int Definition { get; set; }
            public int Kid { get; set; }
            public long Leaves { get; set; }
            public long MostLeaves { get; set; }
            public int Depth { get; set; }
        }

        private void Walk(IEnumerable<object?> roots, bool pages, int maxDepth, long maxLeaves, string what)
        {
            // Leaves and depth of each node: the worst of its definitions, whichever the cross-reference table picks.
            var done = new Dictionary<long, (long Leaves, int Depth)>();
            var path = new HashSet<long>();
            var stack = new Stack<Node>();
            foreach (var root in roots)
            {
                switch (root)
                {
                    case Reference reference when !done.ContainsKey(reference.Number) && KidsOf(reference.Number, pages, maxLeaves, what) is { } kids:
                        stack.Push(new Node(reference.Number, kids));
                        path.Add(reference.Number);
                        break;
                    case Dictionary<string, object?> inline when KidsOf(inline, pages, maxLeaves, what) is { } kids:
                        stack.Push(new Node(-1, [kids]));
                        break;
                    default:
                        continue;
                }
                while (stack.Count > 0)
                {
                    var node = stack.Peek();
                    if (node.Definition < node.Kids.Count && node.Kid < node.Kids[node.Definition].Count)
                    {
                        var kid = node.Kids[node.Definition][node.Kid++];
                        if ((node.Kid & 0xFFF) == 0)
                            cancellationToken.ThrowIfCancellationRequested();
                        if (path.Contains(kid))
                            throw TooComplex($"the PDF's {what} contains itself");
                        if (done.TryGetValue(kid, out var made))
                        {
                            Count(node, made.Leaves, made.Depth);
                        }
                        else if (KidsOf(kid, pages, maxLeaves, what) is { } grandchildren)
                        {
                            if (stack.Count >= maxDepth)
                                throw TooComplex($"the PDF's {what} is more than {maxDepth} levels deep");
                            stack.Push(new Node(kid, grandchildren));
                            path.Add(kid);
                        }
                        else
                        {
                            Count(node, 1, 0); // a leaf
                        }
                        continue;
                    }
                    if (node.Definition < node.Kids.Count)
                    {
                        // The next definition of this node starts over.
                        node.MostLeaves = Math.Max(node.MostLeaves, node.Leaves);
                        node.Leaves = 0;
                        node.Kid = 0;
                        node.Definition++;
                        continue;
                    }
                    stack.Pop();
                    path.Remove(node.Number);
                    var result = (Math.Max(node.MostLeaves, node.Leaves), node.Depth + 1);
                    if (node.Number >= 0)
                        done[node.Number] = result;
                    if (stack.Count > 0)
                        Count(stack.Peek(), result.Item1, result.Item2);
                }
            }

            void Count(Node node, long leaves, int depth)
            {
                node.Leaves += leaves;
                if (node.Leaves > maxLeaves)
                    throw pages ? Refused($"the PDF's page tree makes more than {MaxPages:N0} pages") : TooComplex($"the PDF's {what} has more than {maxLeaves:N0} entries");
                node.Depth = Math.Max(node.Depth, depth);
                if (node.Depth >= maxDepth)
                    throw TooComplex($"the PDF's {what} is more than {maxDepth} levels deep");
            }
        }

        /// <summary>The /Kids of each definition of the object <paramref name="number"/> that is a node, or null for a leaf.</summary>
        private List<List<long>>? KidsOf(long number, bool pages, long maxLeaves, string what)
        {
            if (!_objects.TryGetValue(number, out var definitions) || !definitions.Any(d => d.Facts.HasFlag(Facts.Kids)))
                return null;
            List<List<long>>? kids = null;
            foreach (var definition in definitions.Where(d => d.Facts.HasFlag(Facts.Kids)))
            {
                if (ValueAt(definition.Source, definition.At) is Dictionary<string, object?> node && KidsOf(node, pages, maxLeaves, what) is { } list)
                    (kids ??= []).Add(list);
            }
            return kids;
        }

        /// <summary>The /Kids of a node, or null for a leaf (a /Type /Page in a page tree is one whatever else it has).</summary>
        private List<long>? KidsOf(Dictionary<string, object?> node, bool pages, long maxLeaves, string what)
        {
            if (pages)
            {
                if (node.GetValueOrDefault("Type") is Name { Value: "Page" })
                    return null;
                if (Integers(node.GetValueOrDefault("Count")).Any(count => count > maxLeaves))
                    throw Refused($"the PDF says it has more than {MaxPages:N0} pages");
            }
            return Resolve(node.GetValueOrDefault("Kids")) is List<object?> array
                ? array.OfType<Reference>().Select(r => r.Number).ToList()
                : null;
        }
    }

    // ───────────────────────── Values ─────────────────────────

    private sealed record Name(string Value);

    private sealed record Reference(long Number);

    /// <summary>
    /// One value read from <paramref name="at"/>: an integer (long), a real (double), a name, an array (list), a dictionary
    /// (by key without the slash), a reference, or null for strings, keywords and damage. Past
    /// <paramref name="tokens"/> tokens the rest is left out.
    /// </summary>
    private static object? Value(Source source, ref long at, int depth, ref int tokens)
    {
        if (--tokens < 0)
            return null;
        var kind = Next(source, ref at, out var start, out var length);
        switch (kind)
        {
            case Kind.DictionaryOpen:
                {
                    if (depth >= MaxDepth)
                        throw TooDeep();
                    var dictionary = new Dictionary<string, object?>();
                    while (tokens-- > 0)
                    {
                        var before = at;
                        var next = Next(source, ref at, out var keyStart, out var keyLength);
                        if (next is Kind.DictionaryClose or Kind.End)
                            return dictionary;
                        if (next != Kind.Name)
                        {
                            at = before;
                            Value(source, ref at, depth + 1, ref tokens); // damage, which the parser fails on anyway
                            continue;
                        }
                        var key = NameText(source, keyStart, keyLength);
                        dictionary.TryAdd(key, Value(source, ref at, depth + 1, ref tokens));
                    }
                    return dictionary;
                }
            case Kind.ArrayOpen:
                {
                    if (depth >= MaxDepth)
                        throw TooDeep();
                    var list = new List<object?>();
                    while (tokens-- > 0)
                    {
                        var before = at;
                        if (Next(source, ref at, out _, out _) is Kind.ArrayClose or Kind.End)
                            return list;
                        at = before;
                        list.Add(Value(source, ref at, depth + 1, ref tokens));
                    }
                    return list;
                }
            case Kind.Name:
                return new Name(NameText(source, start, length));
            case Kind.Regular when length <= 32:
                var text = Text(source, start, length);
                if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
                {
                    // "N G R" is a reference.
                    var after = at;
                    if (Next(source, ref after, out var genStart, out var genLength) == Kind.Regular
                        && long.TryParse(Text(source, genStart, Math.Min(genLength, 12)), NumberStyles.None, CultureInfo.InvariantCulture, out _)
                        && Next(source, ref after, out var rStart, out var rLength) == Kind.Regular && rLength == 1 && source[rStart] == 'R')
                    {
                        at = after;
                        return new Reference(number);
                    }
                    return number;
                }
                return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var real) ? real : null;
            default:
                return null;
        }
    }

    // ───────────────────────── Tokens ─────────────────────────

    private enum Kind { End, DictionaryOpen, DictionaryClose, ArrayOpen, ArrayClose, Name, String, Regular, Other }

    /// <summary>The next token from <paramref name="at"/>, as PDFsharp's lexer splits the file; white space and comments are skipped.</summary>
    private static Kind Next(Source source, ref long at, out long start, out long length)
    {
        while (true)
        {
            var c = source[at];
            start = at;
            if (c < 0)
            {
                length = 0;
                return Kind.End;
            }
            if (IsSpace(c))
            {
                at++;
                continue;
            }
            if (c == '%')
            {
                while (source[at] is >= 0 and not '\n' and not '\r')
                    at++;
                continue;
            }
            Kind kind;
            switch (c)
            {
                case '(':
                    at = AfterString(source, at);
                    kind = Kind.String;
                    break;
                case '<' when source[at + 1] == '<':
                    at += 2;
                    kind = Kind.DictionaryOpen;
                    break;
                case '<':
                    while (source[at] is >= 0 and not '>')
                        at++;
                    if (source[at] == '>')
                        at++;
                    kind = Kind.String;
                    break;
                case '>' when source[at + 1] == '>':
                    at += 2;
                    kind = Kind.DictionaryClose;
                    break;
                case '[':
                    at++;
                    kind = Kind.ArrayOpen;
                    break;
                case ']':
                    at++;
                    kind = Kind.ArrayClose;
                    break;
                case '/':
                    at++;
                    while (IsRegular(source[at]))
                        at++;
                    kind = Kind.Name;
                    break;
                default:
                    if (IsRegular(c))
                    {
                        while (IsRegular(source[at]))
                            at++;
                        kind = Kind.Regular;
                    }
                    else
                    {
                        at++; // ")", a lone ">", "{" or "}": the parser fails on them
                        kind = Kind.Other;
                    }
                    break;
            }
            length = at - start;
            return kind;
        }
    }

    /// <summary>After the literal string at <paramref name="at"/>: parentheses in it balance, a backslash escapes the next byte.</summary>
    private static long AfterString(Source source, long at)
    {
        var open = 0;
        for (; ; at++)
        {
            switch (source[at])
            {
                case < 0:
                    return at;
                case '\\':
                    at++;
                    break;
                case '(':
                    open++;
                    break;
                case ')' when --open == 0:
                    return at + 1;
            }
        }
    }

    /// <summary>The token's bytes as text (Latin-1), at most 128 of them.</summary>
    private static string Text(Source source, long start, long length)
    {
        var count = (int)Math.Min(length, 128);
        var chars = new char[count];
        for (var i = 0; i < count; i++)
            chars[i] = (char)source[start + i];
        return new string(chars);
    }

    /// <summary>A name token without its slash, <c>#xx</c> escapes decoded.</summary>
    private static string NameText(Source source, long start, long length)
    {
        var raw = Text(source, start + 1, length - 1);
        if (!raw.Contains('#'))
            return raw;
        var text = new StringBuilder(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '#' && i + 2 < raw.Length && int.TryParse(raw.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
            {
                text.Append((char)code);
                i += 2;
            }
            else
            {
                text.Append(raw[i]);
            }
        }
        return text.ToString();
    }

    private static bool IsSpace(int c) => c is 0 or 9 or 10 or 12 or 13 or 32;

    private static bool IsDelimiter(int c) => c is '(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '/' or '%';

    private static bool IsRegular(int c) => c >= 0 && !IsSpace(c) && !IsDelimiter(c);

    /// <summary>True where a token ends: white space, a delimiter, or outside the data.</summary>
    private static bool Ends(int c) => c < 0 || IsSpace(c) || IsDelimiter(c);

    // ───────────────────────── Decoders ─────────────────────────

    /// <summary>The stream filters, each refusing data that unpacks to more than its cap.</summary>
    internal static class Decoders
    {
        private static ConversionRefusedException TooLarge(long cap) =>
            Refused($"the PDF's streams unpack to more than {BoundedXml.Size(cap)}");

        /// <summary>Deflated data, after a zlib header when there is one; damage ends it (as in the libraries).</summary>
        public static byte[] Inflate(byte[] data, long cap)
        {
            var offset = data.Length >= 2 && (data[0] & 0x0F) == 8 && (data[0] >> 4) <= 7 ? 2 : 0;
            using var input = new MemoryStream(data, offset, data.Length - offset);
            using var inflate = new DeflateStream(input, CompressionMode.Decompress);
            var output = new MemoryStream();
            var buffer = new byte[81920];
            try
            {
                int count;
                while ((count = inflate.Read(buffer)) > 0)
                {
                    if (output.Length + count > cap)
                        throw TooLarge(cap);
                    output.Write(buffer, 0, count);
                }
            }
            catch (InvalidDataException)
            {
                // What came before the damage is what the libraries get as well.
            }
            return output.ToArray();
        }

        /// <summary>LZW data as PDF packs it: 9 to 12 bit codes, most significant bit first.</summary>
        public static byte[] Lzw(byte[] data, long cap, bool earlyChange)
        {
            var prefix = new int[4096];
            var suffix = new byte[4096];
            var lengths = new int[4096];
            for (var i = 0; i < 256; i++)
            {
                prefix[i] = -1;
                suffix[i] = (byte)i;
                lengths[i] = 1;
            }
            var output = new MemoryStream();
            var scratch = new byte[4096];
            var next = 258;
            var width = 9;
            var previous = -1;
            long bits = 0;
            var held = 0;
            var at = 0;
            while (true)
            {
                while (held < width && at < data.Length)
                {
                    bits = (bits << 8) | data[at++];
                    held += 8;
                }
                if (held < width)
                    break;
                var code = (int)((bits >> (held - width)) & ((1 << width) - 1));
                held -= width;
                if (code == 256)
                {
                    next = 258;
                    width = 9;
                    previous = -1;
                    continue;
                }
                if (code == 257)
                    break;
                if (previous < 0)
                {
                    if (code > 255)
                        break;
                    Emit(code);
                    previous = code;
                    continue;
                }
                byte firstByte;
                if (code < next)
                {
                    Emit(code);
                    firstByte = First(code);
                }
                else if (code == next)
                {
                    firstByte = First(previous);
                    Emit(previous);
                    Write([firstByte]);
                }
                else
                {
                    break; // damage
                }
                if (next < 4096)
                {
                    prefix[next] = previous;
                    suffix[next] = firstByte;
                    lengths[next] = lengths[previous] + 1;
                    next++;
                }
                previous = code;
                if (next + (earlyChange ? 1 : 0) >= 1 << width && width < 12)
                    width++;
            }
            return output.ToArray();

            byte First(int code)
            {
                while (prefix[code] >= 0)
                    code = prefix[code];
                return suffix[code];
            }

            void Emit(int code)
            {
                var length = lengths[code];
                for (var i = length - 1; i >= 0; i--)
                {
                    scratch[i] = suffix[code];
                    code = prefix[code];
                }
                Write(scratch.AsSpan(0, length));
            }

            void Write(ReadOnlySpan<byte> bytes)
            {
                if (output.Length + bytes.Length > cap)
                    throw TooLarge(cap);
                output.Write(bytes);
            }
        }

        /// <summary>ASCII85 text up to "~&gt;".</summary>
        public static byte[] Ascii85(byte[] data, long cap)
        {
            var output = new MemoryStream();
            Span<int> group = stackalloc int[5];
            var count = 0;
            foreach (var c in data)
            {
                if (c == '~')
                    break;
                if (output.Length + 4 > cap)
                    throw TooLarge(cap);
                if (c == 'z' && count == 0)
                {
                    output.Write([0, 0, 0, 0]);
                    continue;
                }
                if (c is < (byte)'!' or > (byte)'u')
                    continue;
                group[count++] = c - '!';
                if (count == 5)
                {
                    WriteGroup(output, group, 4);
                    count = 0;
                }
            }
            if (count > 1)
            {
                for (var i = count; i < 5; i++)
                    group[i] = 84;
                WriteGroup(output, group, count - 1);
            }
            return output.ToArray();

            static void WriteGroup(MemoryStream output, Span<int> group, int bytes)
            {
                uint value = 0;
                foreach (var digit in group)
                    value = unchecked(value * 85 + (uint)digit);
                Span<byte> word = [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
                output.Write(word[..bytes]);
            }
        }

        /// <summary>Hex digits up to "&gt;", white space skipped; an odd last digit is followed by 0.</summary>
        public static byte[] AsciiHex(byte[] data, long cap)
        {
            CheckLength(data.Length / 2 + 1, cap);
            var output = new MemoryStream(data.Length / 2 + 1);
            var high = -1;
            foreach (var c in data)
            {
                if (c == '>')
                    break;
                var digit = c switch
                {
                    >= (byte)'0' and <= (byte)'9' => c - '0',
                    >= (byte)'a' and <= (byte)'f' => c - 'a' + 10,
                    >= (byte)'A' and <= (byte)'F' => c - 'A' + 10,
                    _ => -1,
                };
                if (digit < 0)
                    continue;
                if (high < 0)
                {
                    high = digit;
                }
                else
                {
                    output.WriteByte((byte)(high << 4 | digit));
                    high = -1;
                }
            }
            if (high >= 0)
                output.WriteByte((byte)(high << 4));
            return output.ToArray();
        }

        /// <summary>Runs: a length byte, then that many bytes plus one, or one byte repeated 257 minus it times.</summary>
        public static byte[] RunLength(byte[] data, long cap)
        {
            var output = new MemoryStream();
            var at = 0;
            while (at < data.Length)
            {
                var length = data[at++];
                if (length == 128)
                    break;
                if (length < 128)
                {
                    var count = Math.Min(length + 1, data.Length - at);
                    CheckLength(output.Length + count, cap);
                    output.Write(data, at, count);
                    at += count;
                }
                else if (at < data.Length)
                {
                    var count = 257 - length;
                    CheckLength(output.Length + count, cap);
                    var value = data[at++];
                    for (var i = 0; i < count; i++)
                        output.WriteByte(value);
                }
            }
            return output.ToArray();
        }

        /// <summary>Undoes the PNG predictors: each row starts with its filter type.</summary>
        public static byte[] Png(byte[] data, long colors, long bitsPerComponent, long columns)
        {
            var bitsPerPixel = Math.Clamp(colors, 1, 32) * Math.Clamp(bitsPerComponent, 1, 16);
            var pixelBytes = (int)Math.Max(1, bitsPerPixel / 8);
            var rowLength = (bitsPerPixel * Math.Clamp(columns, 1, 1 << 24) + 7) / 8;
            if (rowLength + 1 > data.Length)
                return [];
            var row = (int)rowLength;
            var output = new byte[data.Length / (row + 1) * row];
            var previous = new byte[row];
            for (int input = 0, written = 0; input + row + 1 <= data.Length; input += row + 1, written += row)
            {
                var type = data[input];
                var current = output.AsSpan(written, row);
                data.AsSpan(input + 1, row).CopyTo(current);
                for (var i = 0; i < row; i++)
                {
                    var left = i >= pixelBytes ? current[i - pixelBytes] : 0;
                    var up = previous[i];
                    var upLeft = i >= pixelBytes ? previous[i - pixelBytes] : 0;
                    current[i] = type switch
                    {
                        1 => (byte)(current[i] + left),
                        2 => (byte)(current[i] + up),
                        3 => (byte)(current[i] + (left + up) / 2),
                        4 => (byte)(current[i] + Paeth(left, up, upLeft)),
                        _ => current[i],
                    };
                }
                current.CopyTo(previous);
            }
            return output;

            static int Paeth(int a, int b, int c)
            {
                var p = a + b - c;
                var pa = Math.Abs(p - a);
                var pb = Math.Abs(p - b);
                var pc = Math.Abs(p - c);
                return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
            }
        }

        private static void CheckLength(long length, long cap)
        {
            if (length > cap)
                throw TooLarge(cap);
        }
    }

    // ───────────────────────── Bytes ─────────────────────────

    /// <summary>The bytes of a PDF in memory, or of a file read through a window that follows the reading.</summary>
    private sealed class Source
    {
        private const int WindowBytes = 1 << 20;

        /// <summary>Kept before a position when the window moves, for the number before "obj".</summary>
        private const int Behind = 64;

        private readonly SafeFileHandle? _file;
        private readonly byte[] _window;
        private long _start;
        private int _count;

        public Source(byte[] data)
        {
            _window = data;
            _count = data.Length;
            Length = data.Length;
        }

        public Source(SafeFileHandle file)
        {
            _file = file;
            Length = RandomAccess.GetLength(file);
            _window = new byte[WindowBytes];
        }

        public long Length { get; }

        /// <summary>The byte at <paramref name="at"/>, or -1 outside the data.</summary>
        public int this[long at]
        {
            get
            {
                var i = at - _start;
                return (ulong)i < (ulong)_count ? _window[i] : Load(at);
            }
        }

        private int Load(long at)
        {
            if (_file is null || at < 0 || at >= Length)
                return -1;
            Move(at);
            var i = at - _start;
            return i < _count ? _window[i] : -1;
        }

        /// <summary>Reads the window around <paramref name="at"/> (from a little before it).</summary>
        private void Move(long at)
        {
            _start = Math.Max(0, at - Behind);
            _count = Fill(_window, _start);
        }

        private int Fill(Span<byte> buffer, long at)
        {
            var done = 0;
            while (done < buffer.Length)
            {
                var read = RandomAccess.Read(_file!, buffer[done..], at + done);
                if (read <= 0)
                    break;
                done += read;
            }
            return done;
        }

        /// <summary>Where <paramref name="needle"/> next occurs from <paramref name="from"/>, or -1.</summary>
        public long IndexOf(ReadOnlySpan<byte> needle, long from)
        {
            if (_file is null)
            {
                if (from < 0 || from >= _count)
                    return -1;
                var found = _window.AsSpan((int)from).IndexOf(needle);
                return found < 0 ? -1 : from + found;
            }
            while (from >= 0 && from < Length)
            {
                if ((ulong)(from - _start) >= (ulong)_count)
                    Move(from);
                var offset = (int)(from - _start);
                if (offset >= _count)
                    return -1;
                var found = _window.AsSpan(offset, _count - offset).IndexOf(needle);
                if (found >= 0)
                    return from + found;
                if (_start + _count >= Length)
                    return -1;
                // The next window overlaps this one by the needle, so a match across the edge is found.
                from = Math.Max(from + 1, _start + _count - needle.Length + 1);
                Move(from);
            }
            return -1;
        }

        /// <summary><paramref name="count"/> bytes from <paramref name="at"/> (fewer at the end of the data).</summary>
        public byte[] Read(long at, int count)
        {
            count = (int)Math.Max(0, Math.Min(count, Length - at));
            var bytes = new byte[count];
            if (_file is null)
                Array.Copy(_window, at, bytes, 0, count);
            else
                Array.Resize(ref bytes, Fill(bytes, at));
            return bytes;
        }
    }
}
