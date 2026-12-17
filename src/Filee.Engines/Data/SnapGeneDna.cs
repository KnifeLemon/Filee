// SnapGene DNA sequence files (.dna, issue #2259): binary packet stream read into a sequence with topology, optional
// description and annotated features, and written as FASTA (sequence only) or GenBank flat file (.gb, sequence and
// features).
// Each packet has a 1-byte type, a 4-byte big-endian payload length and payload bytes. Packet 0x09 (cookie) must come
// first with ASCII "SnapGene" and file type 1 (DNA). Packet 0x00 carries the topology flags byte (bit 0 = circular)
// followed by the ASCII DNA sequence. Packet 0x0A carries UTF-8 XML feature annotations (<Features>/<Feature>/<Segment>
// and <Q>/<V>), and optional packet 0x06 carries UTF-8 XML notes (<Notes>/<Description>). Primers (0x05) and all other
// packets are skipped. Every packet length and XML structure is bounded before allocation.

using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Data;

/// <summary>One 1-based inclusive coordinate span of a feature.</summary>
internal sealed record SnapGeneSegment(int Start, int End);

/// <summary>One qualifier name/value pair on a SnapGene feature.</summary>
internal sealed record SnapGeneQualifier(string Name, string Value);

/// <summary>One annotated feature on a SnapGene DNA sequence.</summary>
internal sealed record SnapGeneFeature(
    string Name,
    string Type,
    bool IsReverse,
    IReadOnlyList<SnapGeneSegment> Segments,
    IReadOnlyList<SnapGeneQualifier> Qualifiers);

/// <summary>A parsed SnapGene DNA record.</summary>
internal sealed record SnapGeneRecord(
    string Sequence,
    bool IsCircular,
    string? Description,
    IReadOnlyList<SnapGeneFeature> Features);

internal static class SnapGeneDna
{
    /// <summary>Total bytes across all packets a file may hold before it is refused.</summary>
    internal const long MaxFileBytes = 256L * 1024 * 1024;

    /// <summary>Most bases a DNA sequence packet may carry (100 M bases).</summary>
    internal const int MaxSequenceLength = 100_000_000;

    /// <summary>Largest features XML packet read.</summary>
    internal const int MaxFeaturesBytes = 64 * 1024 * 1024;

    /// <summary>Largest notes XML packet read.</summary>
    internal const int MaxNotesBytes = 16 * 1024 * 1024;

    /// <summary>Most features accepted in one file.</summary>
    internal const int MaxFeatures = 100_000;

    /// <summary>Most segments accepted on one feature.</summary>
    internal const int MaxSegmentsPerFeature = 1_000;

    /// <summary>Most qualifiers accepted on one feature.</summary>
    internal const int MaxQualifiersPerFeature = 1_000;

    /// <summary>Longest single qualifier value accepted.</summary>
    internal const int MaxQualifierTextLength = 65_536;

    /// <summary>Most qualifier value characters accepted across an entire file.</summary>
    internal const long MaxTotalQualifierChars = 64L * 1024 * 1024;

    private const int MaxCookieBytes = 1024;
    private const int MaxDescriptionLength = 4096;
    private const int GenBankLineWidth = 79;
    private const int GenBankFeaturePrefixWidth = 21;
    private const int GenBankFeatureTextWidth = GenBankLineWidth - GenBankFeaturePrefixWidth;
    private const int GenBankHeaderPrefixWidth = 12;
    private const int GenBankHeaderTextWidth = GenBankLineWidth - GenBankHeaderPrefixWidth;
    private const int GenBankLocusNameWidth = 16;
    private const int GenBankFeatureKeyWidth = 15;

    private const byte PacketDna = 0x00;
    private const byte PacketNotes = 0x06;
    private const byte PacketCookie = 0x09;
    private const byte PacketFeatures = 0x0A;

    private static ReadOnlySpan<byte> CookieMagic => "SnapGene"u8;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly string FeatureIndent = new(' ', GenBankFeaturePrefixWidth);
    private static readonly string HeaderIndent = new(' ', GenBankHeaderPrefixWidth);

    /// <exception cref="ConversionRefusedException">The file is not a SnapGene DNA file, is truncated/damaged, or exceeds limits.</exception>
    public static SnapGeneRecord Read(
        string path,
        CancellationToken cancellationToken = default,
        long maxFileBytes = MaxFileBytes,
        int maxSequenceLength = MaxSequenceLength,
        int maxFeaturesBytes = MaxFeaturesBytes,
        int maxFeatures = MaxFeatures,
        int maxSegmentsPerFeature = MaxSegmentsPerFeature,
        int maxQualifierTextLength = MaxQualifierTextLength)
    {
        if (new FileInfo(path).Length > maxFileBytes)
            throw TooLarge($"over {BoundedXml.Size(maxFileBytes)}");
        using var stream = File.OpenRead(path);
        return Read(stream, cancellationToken, maxFileBytes, maxSequenceLength, maxFeaturesBytes, maxFeatures,
            maxSegmentsPerFeature, maxQualifierTextLength);
    }

    /// <exception cref="ConversionRefusedException">The bytes are not a SnapGene DNA file, are truncated/damaged, or exceed limits.</exception>
    public static SnapGeneRecord Read(
        byte[] data,
        CancellationToken cancellationToken = default,
        long maxFileBytes = MaxFileBytes,
        int maxSequenceLength = MaxSequenceLength,
        int maxFeaturesBytes = MaxFeaturesBytes,
        int maxFeatures = MaxFeatures,
        int maxSegmentsPerFeature = MaxSegmentsPerFeature,
        int maxQualifierTextLength = MaxQualifierTextLength)
    {
        using var stream = new MemoryStream(data, writable: false);
        return Read(stream, cancellationToken, maxFileBytes, maxSequenceLength, maxFeaturesBytes, maxFeatures,
            maxSegmentsPerFeature, maxQualifierTextLength);
    }

    /// <exception cref="ConversionRefusedException">The stream is not a SnapGene DNA file, is truncated/damaged, or exceeds limits.</exception>
    public static SnapGeneRecord Read(
        Stream stream,
        CancellationToken cancellationToken = default,
        long maxFileBytes = MaxFileBytes,
        int maxSequenceLength = MaxSequenceLength,
        int maxFeaturesBytes = MaxFeaturesBytes,
        int maxFeatures = MaxFeatures,
        int maxSegmentsPerFeature = MaxSegmentsPerFeature,
        int maxQualifierTextLength = MaxQualifierTextLength)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // First packet must be the SnapGene DNA cookie (0x09).
        var header = new byte[5];
        if (ReadAtMost(stream, header) != 5)
            throw Invalid("missing cookie packet");
        var firstType = header[0];
        var firstLength = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(1));
        if (firstType != PacketCookie || firstLength < 14 || firstLength > MaxCookieBytes)
            throw Invalid("cookie header");
        var cookie = ReadExact(stream, (int)firstLength, "truncated cookie", cancellationToken);
        if (!cookie.AsSpan(0, 8).SequenceEqual(CookieMagic))
            throw Invalid("cookie magic");
        var fileType = BinaryPrimitives.ReadUInt16BigEndian(cookie.AsSpan(8, 2));
        if (fileType != 1)
            throw Invalid($"unsupported SnapGene file type {fileType}");

        var totalBytes = 5L + firstLength;
        string? sequence = null;
        var isCircular = false;
        byte[]? featuresXml = null;
        byte[]? notesXml = null;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = ReadAtMost(stream, header);
            if (read == 0)
                break;
            if (read < 5)
                throw Invalid("truncated packet header");

            var packetType = header[0];
            long packetLength = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(1));

            // Check per-packet and total byte limits before allocating or reading payload bytes.
            if (packetType == PacketDna && packetLength > (long)maxSequenceLength + 1)
                throw TooLarge($"sequence is over {maxSequenceLength:N0} bases");
            if (packetType == PacketFeatures && packetLength > maxFeaturesBytes)
                throw TooLarge($"features packet is over {BoundedXml.Size(maxFeaturesBytes)}");
            if (packetType == PacketNotes && packetLength > MaxNotesBytes)
                throw TooLarge($"notes packet is over {BoundedXml.Size(MaxNotesBytes)}");
            if (packetLength > maxFileBytes - totalBytes - 5)
                throw TooLarge($"over {BoundedXml.Size(maxFileBytes)}");
            totalBytes += 5 + packetLength;

            switch (packetType)
            {
                case PacketDna when sequence is null:
                    if (packetLength < 1)
                        throw Invalid("empty DNA packet");
                    var payload = ReadExact(stream, (int)packetLength, "truncated DNA packet", cancellationToken);
                    isCircular = (payload[0] & 0x01) != 0;
                    var bases = payload.AsSpan(1);
                    for (var i = 0; i < bases.Length; i++)
                    {
                        if (!char.IsAsciiLetter((char)bases[i]))
                            throw Invalid("non-letter character in DNA sequence");
                    }
                    sequence = Encoding.ASCII.GetString(bases);
                    break;
                case PacketFeatures when featuresXml is null:
                    featuresXml = ReadExact(stream, (int)packetLength, "truncated features packet", cancellationToken);
                    break;
                case PacketNotes when notesXml is null:
                    notesXml = ReadExact(stream, (int)packetLength, "truncated notes packet", cancellationToken);
                    break;
                default:
                    SkipExact(stream, packetLength, cancellationToken);
                    break;
            }
        }

        if (string.IsNullOrEmpty(sequence))
            throw Invalid("missing DNA sequence");

        var description = notesXml is not null ? ParseNotesDescription(notesXml) : null;
        var features = featuresXml is not null
            ? ParseFeatures(featuresXml, sequence.Length, isCircular, maxFeatures, maxSegmentsPerFeature, maxQualifierTextLength, cancellationToken)
            : [];

        return new SnapGeneRecord(sequence, isCircular, description, features);
    }

    private static string? ParseNotesDescription(byte[] notesXml)
    {
        if (notesXml.Length == 0)
            return null;
        XDocument doc;
        try
        {
            doc = BoundedXml.Bytes(notesXml, "notes.xml", LoadOptions.None);
        }
        catch (XmlException)
        {
            return null;
        }
        if (doc.Root is not { Name.LocalName: "Notes" } root)
            return null;
        var element = root.Elements().FirstOrDefault(e => e.Name.LocalName == "Description");
        if (element is null)
            return null;
        var text = TidyWhitespace(StripHtml(element.Value));
        if (text.Length == 0)
            return null;
        return text.Length > MaxDescriptionLength ? text[..MaxDescriptionLength] : text;
    }

    private static List<SnapGeneFeature> ParseFeatures(
        byte[] featuresXml,
        int sequenceLength,
        bool isCircular,
        int maxFeatures,
        int maxSegmentsPerFeature,
        int maxQualifierTextLength,
        CancellationToken cancellationToken)
    {
        if (featuresXml.Length == 0)
            return [];

        XDocument doc;
        try
        {
            doc = BoundedXml.Bytes(featuresXml, "features.xml", LoadOptions.None);
        }
        catch (XmlException ex)
        {
            throw Invalid($"malformed features XML: {ex.Message}");
        }

        if (doc.Root is not { Name.LocalName: "Features" } root)
            throw Invalid("features XML missing <Features> root");

        var features = new List<SnapGeneFeature>();
        long totalQualifierChars = 0;

        foreach (var featureElement in root.Elements())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (featureElement.Name.LocalName != "Feature")
                continue;
            if (features.Count >= maxFeatures)
                throw TooLarge($"over {maxFeatures:N0} features");

            var name = TidyWhitespace(StripHtml((string?)featureElement.Attribute("name") ?? ""));
            if (name.Length > maxQualifierTextLength)
                throw TooLarge($"feature name over {maxQualifierTextLength:N0} characters");
            var type = TidyWhitespace((string?)featureElement.Attribute("type") ?? "");
            var directionality = (string?)featureElement.Attribute("directionality");
            var isReverse = directionality == "2";

            var segments = new List<SnapGeneSegment>();
            var segmentCount = 0;
            foreach (var child in featureElement.Elements())
            {
                if (child.Name.LocalName != "Segment")
                    continue;
                segmentCount++;
                if (segmentCount > maxSegmentsPerFeature)
                    throw TooLarge($"feature has over {maxSegmentsPerFeature:N0} segments");
                if (string.Equals((string?)child.Attribute("type"), "gap", StringComparison.OrdinalIgnoreCase))
                    continue;
                segments.AddRange(ParseSegment((string?)child.Attribute("range"), sequenceLength, isCircular));
            }

            // Drop features with no in-bounds segments rather than throwing.
            if (segments.Count == 0)
                continue;

            var qualifiers = new List<SnapGeneQualifier>();
            foreach (var child in featureElement.Elements())
            {
                if (child.Name.LocalName != "Q")
                    continue;
                var qName = TidyWhitespace((string?)child.Attribute("name") ?? "");
                if (qName.Length == 0)
                    continue;

                foreach (var valueElement in child.Elements())
                {
                    if (valueElement.Name.LocalName != "V")
                        continue;
                    if (qualifiers.Count >= MaxQualifiersPerFeature)
                        throw TooLarge($"feature has over {MaxQualifiersPerFeature:N0} qualifiers");

                    string? value;
                    if (valueElement.Attribute("text") is { } textAttr)
                        value = TidyWhitespace(StripHtml(textAttr.Value));
                    else if (valueElement.Attribute("int") is { } intAttr)
                        value = TidyWhitespace(intAttr.Value);
                    else if (valueElement.Attribute("predef") is { } predefAttr)
                        value = TidyWhitespace(predefAttr.Value);
                    else
                        continue;

                    if (value.Length > maxQualifierTextLength)
                        throw TooLarge($"qualifier value over {maxQualifierTextLength:N0} characters");
                    totalQualifierChars += value.Length;
                    if (totalQualifierChars > MaxTotalQualifierChars)
                        throw TooLarge($"qualifier text over {MaxTotalQualifierChars:N0} characters");

                    qualifiers.Add(new SnapGeneQualifier(qName, value));
                }
            }

            features.Add(new SnapGeneFeature(name, type, isReverse, segments, qualifiers));
        }

        return features;
    }

    /// <summary>
    /// The bases a <c>range</c> covers, none when it is outside the sequence. On a circular sequence one that ends before
    /// it starts crosses the origin, and becomes two segments: to the last base, and on from the first.
    /// </summary>
    private static List<SnapGeneSegment> ParseSegment(string? range, int sequenceLength, bool isCircular)
    {
        if (string.IsNullOrWhiteSpace(range))
            return [];

        var span = range.AsSpan().Trim();
        int start;
        int end;
        var dash = span.IndexOf('-');
        if (dash < 0)
        {
            if (!int.TryParse(span, NumberStyles.Integer, CultureInfo.InvariantCulture, out start))
                return [];
            end = start;
        }
        else
        {
            if (!int.TryParse(span[..dash].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out start)
                || !int.TryParse(span[(dash + 1)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out end))
                return [];
        }

        // Completely out-of-range or inverted coordinates are dropped; partially out-of-range spans are clamped.
        if (end < 1 || start > sequenceLength || (start > end && !isCircular))
            return [];
        if (start > end)
            return [new SnapGeneSegment(start, sequenceLength), new SnapGeneSegment(1, end)];
        return [new SnapGeneSegment(Math.Max(1, start), Math.Min(sequenceLength, end))];
    }

    /// <summary>Strips HTML tags (such as <c>&lt;html&gt;&lt;body&gt;…</c>) to plain text in a single linear pass.</summary>
    internal static string StripHtml(string text)
    {
        if (!text.Contains('<'))
            return text;

        var sb = new StringBuilder(text.Length);
        var sawTag = false;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '<' && i + 1 < text.Length && (text[i + 1] == '/' || char.IsAsciiLetter(text[i + 1])))
            {
                var close = text.IndexOf('>', i + 1);
                if (close > i)
                {
                    sawTag = true;
                    var tagBody = text.AsSpan(i + 1, close - i - 1).Trim();
                    var isClosing = tagBody.Length > 0 && tagBody[0] == '/';
                    var nameSpan = isClosing ? tagBody[1..] : tagBody;
                    var nameEnd = 0;
                    while (nameEnd < nameSpan.Length && char.IsAsciiLetterOrDigit(nameSpan[nameEnd]))
                        nameEnd++;
                    var tagName = nameSpan[..nameEnd];
                    if ((tagName.Equals("br", StringComparison.OrdinalIgnoreCase)
                         || (isClosing && (tagName.Equals("p", StringComparison.OrdinalIgnoreCase)
                             || tagName.Equals("div", StringComparison.OrdinalIgnoreCase)
                             || tagName.Equals("li", StringComparison.OrdinalIgnoreCase)
                             || tagName.Equals("tr", StringComparison.OrdinalIgnoreCase))))
                        && sb.Length > 0 && sb[^1] != ' ')
                    {
                        sb.Append(' ');
                    }
                    i = close;
                    continue;
                }
            }
            sb.Append(text[i]);
        }

        return sawTag ? WebUtility.HtmlDecode(sb.ToString()) : text;
    }

    private static string TidyWhitespace(string text)
    {
        if (text.Length == 0)
            return "";
        var sb = new StringBuilder(text.Length);
        var pendingSpace = false;
        foreach (var c in text)
        {
            if (char.IsControl(c) || c == ' ')
            {
                if (sb.Length > 0)
                    pendingSpace = true;
            }
            else
            {
                if (pendingSpace)
                {
                    sb.Append(' ');
                    pendingSpace = false;
                }
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    // ───────────────────────── Writers ─────────────────────────

    /// <summary>Writes the DNA sequence as FASTA (wrapped to <see cref="SequenceAlignment.FastaLineWidth"/> bases per line).</summary>
    public static void WriteFasta(
        SnapGeneRecord record,
        string recordName,
        string outputPath,
        CancellationToken cancellationToken = default) =>
        WriteAtomically(outputPath, writer => WriteFasta(record, recordName, writer, cancellationToken));

    /// <summary>Writes the DNA sequence as FASTA to <paramref name="writer"/>.</summary>
    internal static void WriteFasta(
        SnapGeneRecord record,
        string recordName,
        TextWriter writer,
        CancellationToken cancellationToken = default)
    {
        var name = TidyWhitespace(recordName);
        if (name.Length == 0)
            name = "sequence";
        writer.Write('>');
        writer.Write(name);
        writer.Write('\n');

        var seq = record.Sequence;
        for (var offset = 0; offset < seq.Length; offset += SequenceAlignment.FastaLineWidth)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var length = Math.Min(SequenceAlignment.FastaLineWidth, seq.Length - offset);
            writer.Write(seq.AsSpan(offset, length));
            writer.Write('\n');
        }
    }

    /// <summary>Writes the DNA sequence and its features as a standard GenBank flat file (.gb).</summary>
    public static void WriteGenBank(
        SnapGeneRecord record,
        string recordName,
        string outputPath,
        CancellationToken cancellationToken = default,
        DateOnly? date = null) =>
        WriteAtomically(outputPath, writer => WriteGenBank(record, recordName, writer, cancellationToken, date));

    /// <summary>Writes the DNA sequence and its features as GenBank to <paramref name="writer"/>.</summary>
    internal static void WriteGenBank(
        SnapGeneRecord record,
        string recordName,
        TextWriter writer,
        CancellationToken cancellationToken = default,
        DateOnly? date = null)
    {
        var locusName = SanitizeLocusName(recordName);
        var lengthText = record.Sequence.Length.ToString(CultureInfo.InvariantCulture);
        var topology = record.IsCircular ? "circular" : "linear  ";
        var formattedDate = (date ?? DateOnly.FromDateTime(DateTime.Today))
            .ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture)
            .ToUpperInvariant();

        // Standard GenBank LOCUS columns (1..79).
        writer.Write("LOCUS       ");
        writer.Write(locusName.PadRight(GenBankLocusNameWidth));
        writer.Write(' ');
        writer.Write(lengthText.PadLeft(11));
        writer.Write(" bp    DNA     ");
        writer.Write(topology);
        writer.Write(" UNA ");
        writer.Write(formattedDate);
        writer.Write('\n');

        WriteHeaderField(writer, "DEFINITION", string.IsNullOrEmpty(record.Description) ? "." : record.Description);
        writer.Write("ACCESSION   .\n");
        writer.Write("VERSION     .\n");
        writer.Write("KEYWORDS    .\n");
        writer.Write("SOURCE      .\n");
        writer.Write("  ORGANISM  .\n");
        writer.Write("FEATURES             Location/Qualifiers\n");

        foreach (var feature in record.Features)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WriteFeature(writer, feature);
        }

        writer.Write("ORIGIN\n");
        WriteOriginSequence(writer, record.Sequence, cancellationToken);
        writer.Write("//\n");
    }

    private static void WriteHeaderField(TextWriter writer, string keyword, string value)
    {
        var firstPrefix = keyword.PadRight(GenBankHeaderPrefixWidth);
        WriteWrapped(writer, firstPrefix, HeaderIndent, value, GenBankHeaderTextWidth, breakOnCommaOnly: false);
    }

    private static void WriteFeature(TextWriter writer, SnapGeneFeature feature)
    {
        var key = SanitizeFeatureKey(feature.Type);
        var location = FormatLocation(feature);
        var firstPrefix = "     " + key.PadRight(GenBankFeatureKeyWidth + 1);
        WriteWrapped(writer, firstPrefix, FeatureIndent, location, GenBankFeatureTextWidth, breakOnCommaOnly: true);

        var hasLabel = feature.Qualifiers.Any(q => q.Name.Equals("label", StringComparison.OrdinalIgnoreCase));
        if (!hasLabel && feature.Name.Length > 0)
            WriteQualifier(writer, "label", feature.Name);

        foreach (var qualifier in feature.Qualifiers)
            WriteQualifier(writer, qualifier.Name, qualifier.Value);
    }

    /// <summary>The qualifiers whose value the GenBank feature table writes without quotes: numbers, ranges and fixed words.</summary>
    private static readonly HashSet<string> UnquotedQualifiers = new(StringComparer.OrdinalIgnoreCase)
    {
        "anticodon", "citation", "codon_start", "compare", "direction", "estimated_length", "mod_base", "number",
        "rpt_type", "rpt_unit_range", "tag_peptide", "transl_except", "transl_table",
    };

    private static void WriteQualifier(TextWriter writer, string rawName, string value)
    {
        var name = SanitizeQualifierName(rawName);
        if (name.Length == 0)
            return;
        var bare = UnquotedQualifiers.Contains(name) && value.Length > 0 && !value.Any(c => c is '"' or ' ');
        var formatted = bare ? $"/{name}={value}" : $"/{name}=\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        WriteWrapped(writer, FeatureIndent, FeatureIndent, formatted, GenBankFeatureTextWidth, breakOnCommaOnly: false);
    }

    private static void WriteWrapped(
        TextWriter writer,
        string firstPrefix,
        string continuationPrefix,
        string text,
        int maxWidth,
        bool breakOnCommaOnly)
    {
        var prefix = firstPrefix;
        var pos = 0;
        while (pos < text.Length)
        {
            var remaining = text.Length - pos;
            if (remaining <= maxWidth)
            {
                writer.Write(prefix);
                writer.Write(text.AsSpan(pos, remaining));
                writer.Write('\n');
                return;
            }

            var split = -1;
            var consumeBreakChar = false;
            if (breakOnCommaOnly)
            {
                var comma = text.LastIndexOf(',', pos + maxWidth - 1, maxWidth);
                if (comma >= pos)
                    split = comma + 1;
            }
            else
            {
                var space = text.LastIndexOf(' ', pos + maxWidth, maxWidth);
                if (space > pos)
                {
                    split = space;
                    consumeBreakChar = true;
                }
            }

            if (split <= pos)
                split = pos + maxWidth;

            writer.Write(prefix);
            writer.Write(text.AsSpan(pos, split - pos));
            writer.Write('\n');

            pos = consumeBreakChar ? split + 1 : split;
            prefix = continuationPrefix;
        }
    }

    private static string FormatLocation(SnapGeneFeature feature)
    {
        var core = feature.Segments.Count == 1
            ? FormatSpan(feature.Segments[0])
            : "join(" + string.Join(',', feature.Segments.Select(FormatSpan)) + ")";
        return feature.IsReverse ? $"complement({core})" : core;
    }

    private static string FormatSpan(SnapGeneSegment segment) =>
        segment.Start == segment.End
            ? segment.Start.ToString(CultureInfo.InvariantCulture)
            : $"{segment.Start.ToString(CultureInfo.InvariantCulture)}..{segment.End.ToString(CultureInfo.InvariantCulture)}";

    private static void WriteOriginSequence(TextWriter writer, string sequence, CancellationToken cancellationToken)
    {
        // 9-char right-aligned position + 6 blocks of (" " + 10 bases) + '\n' = 76 chars.
        var line = new char[76];
        for (var offset = 0; offset < sequence.Length; offset += 60)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var posText = (offset + 1).ToString(CultureInfo.InvariantCulture);
            var idx = 0;
            var pad = Math.Max(0, 9 - posText.Length);
            for (var p = 0; p < pad; p++)
                line[idx++] = ' ';
            posText.CopyTo(0, line, idx, posText.Length);
            idx += posText.Length;

            var end = Math.Min(sequence.Length, offset + 60);
            for (var i = offset; i < end; i++)
            {
                if ((i - offset) % 10 == 0)
                    line[idx++] = ' ';
                line[idx++] = char.ToLowerInvariant(sequence[i]);
            }
            line[idx++] = '\n';
            writer.Write(line, 0, idx);
        }
    }

    private static string SanitizeLocusName(string name)
    {
        var sb = new StringBuilder(Math.Min(name.Length, GenBankLocusNameWidth));
        foreach (var c in name.Trim())
        {
            if (sb.Length >= GenBankLocusNameWidth)
                break;
            sb.Append(char.IsWhiteSpace(c) || char.IsControl(c) ? '_' : c);
        }
        return sb.Length == 0 ? "sequence" : sb.ToString();
    }

    private static string SanitizeFeatureKey(string type)
    {
        if (string.IsNullOrWhiteSpace(type))
            return "misc_feature";
        var sb = new StringBuilder(Math.Min(type.Length, GenBankFeatureKeyWidth));
        foreach (var c in type.Trim())
        {
            if (sb.Length >= GenBankFeatureKeyWidth)
                break;
            sb.Append(char.IsWhiteSpace(c) || char.IsControl(c) ? '_' : c);
        }
        return sb.Length == 0 ? "misc_feature" : sb.ToString();
    }

    private static string SanitizeQualifierName(string name)
    {
        var trimmed = name.Trim().TrimStart('/');
        if (trimmed.Length == 0)
            return "";
        var sb = new StringBuilder(trimmed.Length);
        foreach (var c in trimmed)
            sb.Append(char.IsWhiteSpace(c) || char.IsControl(c) || c == '=' ? '_' : c);
        return sb.ToString();
    }

    // ───────────────────────── Stream & file helpers ─────────────────────────

    private static int ReadAtMost(Stream stream, byte[] buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer, total, buffer.Length - total);
            if (read == 0)
                break;
            total += read;
        }
        return total;
    }

    private static byte[] ReadExact(Stream stream, int length, string detail, CancellationToken cancellationToken)
    {
        var buffer = new byte[length];
        var offset = 0;
        while (offset < length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = stream.Read(buffer, offset, length - offset);
            if (read == 0)
                throw Invalid(detail);
            offset += read;
        }
        return buffer;
    }

    private static void SkipExact(Stream stream, long length, CancellationToken cancellationToken)
    {
        if (length == 0)
            return;
        if (stream.CanSeek)
        {
            if (stream.Length - stream.Position < length)
                throw Invalid("truncated packet");
            stream.Seek(length, SeekOrigin.Current);
            return;
        }
        var scratch = new byte[(int)Math.Min(length, 8192)];
        var remaining = length;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var toRead = (int)Math.Min(remaining, scratch.Length);
            var read = stream.Read(scratch, 0, toRead);
            if (read == 0)
                throw Invalid("truncated packet");
            remaining -= read;
        }
    }

    /// <summary>Writes beside the output and moves into place when done, so a failure never destroys an existing file.</summary>
    private static void WriteAtomically(string outputPath, Action<StreamWriter> write)
    {
        var temp = outputPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, Utf8) { NewLine = "\n" })
                write(writer);
            File.Move(temp, outputPath, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch (IOException) { }
            throw;
        }
    }

    private static ConversionRefusedException Invalid(string detail) => new("error.dna_invalid", detail);

    private static ConversionRefusedException TooLarge(string detail) => new("error.document_too_large", detail);
}
