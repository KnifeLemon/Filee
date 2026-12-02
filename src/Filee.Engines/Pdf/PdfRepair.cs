// Mends two kinds of damage that some PDF writers leave behind and that PDFsharp refuses to read, so merge, split and
// compress failed on those files: an object closed with one ">>" too many (a few Chinese OA / ERP "print to PDF"
// exporters, issue #1175 — the bookmark entries in that file), and a classic trailer whose "/Info N G R" points at an
// object the file never defines or defines with another generation (some Chinese railway e-invoices, issue #1945; files
// with an xref stream don't need this mend, as PDFsharp already reads a dangling /Info there as null).
//
// The repair only runs after PDFsharp has failed on a file. It overwrites each surplus ">>" or dangling "/Info N G R"
// with spaces of the same length, so every byte keeps its place and the file's own xref table stays valid; nothing is
// rebuilt. For surplus ">>" it only looks at objects the xref table lists (never at what a stream holds, such as an
// attached PDF), skips objects that have a stream (a "stream" keyword outside strings, names and comments), and does not
// count ">>" inside strings. For "/Info" it checks each classic trailer along /Prev, leaves "/Info" alone when a
// top-level "N G obj" exists, and never touches "/Root". Files it cannot judge (encrypted, or with an xref stream) are
// returned as null and fail as before. The file on disk is never touched.
//
// It works on the bytes (no text copy of the file), and each object is only searched up to the next listed object (and
// never more than MaxObjectBytes), so a file that fails for another reason is judged in one pass over it, not one per
// object; top-level "N G obj" headers are collected in one pass when any trailer has "/Info". It can be cancelled.

namespace Filee.Engines.Pdf;

internal static class PdfRepair
{
    private readonly record struct InfoRef(int Start, int End, int Number, int Generation);

    /// <summary>Above this size the repair is not tried (it holds the whole file in memory).</summary>
    private const int MaxBytes = 128 * 1024 * 1024;

    /// <summary>The most an object without a stream is searched for its "endobj".</summary>
    private const int MaxObjectBytes = 4 * 1024 * 1024;

    /// <summary>The most bytes "N G obj" may take at the start of an object.</summary>
    private const int MaxHeaderBytes = 32;

    /// <summary>Reads <paramref name="path"/> and repairs it; null when it is too big, unreadable, or out of reach of the repair.</summary>
    public static byte[]? RepairFile(string path, CancellationToken cancellationToken = default)
    {
        byte[] pdf;
        try
        {
            if (new FileInfo(path).Length is 0 or > MaxBytes)
                return null;
            pdf = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        return Repair(pdf, cancellationToken);
    }

    /// <returns>A repaired copy of the PDF, or null when there is nothing to mend or the file is out of reach of this repair.</returns>
    public static byte[]? Repair(byte[] pdf, CancellationToken cancellationToken = default)
    {
        if (pdf.Length is 0 or > MaxBytes)
            return null;
        if (pdf.AsSpan().IndexOf("/Encrypt"u8) >= 0)
            return null;

        var infoRefs = new List<InfoRef>();
        // In file order, so that an object ends at the latest where the next listed one starts.
        var offsets = ListedObjects(pdf, infoRefs).Order().ToArray();
        byte[]? repaired = null;
        for (var k = 0; k < offsets.Length; k++)
        {
            if ((k & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            var bound = k + 1 < offsets.Length ? offsets[k + 1] : pdf.Length;
            foreach (var at in SurplusClose(pdf, offsets[k], bound))
            {
                repaired ??= (byte[])pdf.Clone();
                repaired[at] = (byte)' ';
                repaired[at + 1] = (byte)' ';
            }
        }
        if (infoRefs.Count > 0)
        {
            var defined = DefinedObjects(pdf, cancellationToken);
            foreach (var info in infoRefs)
            {
                if (defined.Contains((info.Number, info.Generation)))
                    continue;
                repaired ??= (byte[])pdf.Clone();
                repaired.AsSpan(info.Start, info.End - info.Start).Fill((byte)' ');
            }
        }
        return repaired;
    }

    /// <summary>The offsets of the objects the file's classic xref table(s) list as in use; empty for an xref stream or no table.</summary>
    private static HashSet<int> ListedObjects(byte[] pdf, List<InfoRef> infoRefs)
    {
        var found = new HashSet<int>();
        var visited = new HashSet<int>();
        var at = LastStartXref(pdf);
        while (at is { } offset && visited.Add(offset))
            at = ReadTable(pdf, offset, found, infoRefs);
        return found;
    }

    private static int? LastStartXref(byte[] pdf)
    {
        var keyword = pdf.AsSpan().LastIndexOf("startxref"u8);
        if (keyword < 0)
            return null;
        var pos = keyword + "startxref".Length;
        return TryNumber(pdf, ref pos, out var offset) ? offset : null;
    }

    /// <summary>Adds the listed objects of the table at <paramref name="offset"/> to <paramref name="found"/> and its trailer's <c>/Info</c> to <paramref name="infoRefs"/>; returns the /Prev table, if any.</summary>
    private static int? ReadTable(byte[] pdf, int offset, HashSet<int> found, List<InfoRef> infoRefs)
    {
        if (offset < 0 || offset >= pdf.Length)
            return null;
        var pos = offset;
        SkipWhite(pdf, ref pos);
        if (!pdf.AsSpan(pos).StartsWith("xref"u8))
            return null; // an xref stream, or not a table at all

        pos += 4;
        while (true)
        {
            SkipWhite(pdf, ref pos);
            if (pdf.AsSpan(pos).StartsWith("trailer"u8))
            {
                pos += 7;
                break;
            }
            if (!TryNumber(pdf, ref pos, out _) || !TryNumber(pdf, ref pos, out var count))
                return null;
            for (var i = 0; i < count; i++)
            {
                if (!TryNumber(pdf, ref pos, out var entryOffset) || !TryNumber(pdf, ref pos, out _))
                    return null;
                SkipWhite(pdf, ref pos);
                if (pos >= pdf.Length)
                    return null;
                if (pdf[pos++] == (byte)'n' && entryOffset > 0)
                    found.Add(entryOffset);
            }
        }

        FindTrailerInfo(pdf, pos, infoRefs);

        var trailer = pdf.AsSpan(pos);
        var end = trailer.IndexOf("startxref"u8);
        if (end >= 0)
            trailer = trailer[..end];
        var prev = trailer.IndexOf("/Prev"u8);
        if (prev < 0)
            return null;
        var from = pos + prev + "/Prev".Length;
        return TryNumber(pdf, ref from, out var previous) ? previous : null;
    }

    /// <summary>
    /// The offsets of the ">>" an object has more than "&lt;&lt;": the last ones. The object is only searched up to
    /// <paramref name="bound"/> (where the next listed object starts). Objects with a stream are left alone, and so are
    /// strings, hex strings and comments.
    /// </summary>
    private static List<int> SurplusClose(byte[] pdf, int offset, int bound)
    {
        var none = new List<int>();
        if (offset < 0 || offset >= pdf.Length)
            return none;

        var header = pdf.AsSpan(offset, Math.Min(MaxHeaderBytes, pdf.Length - offset)).IndexOf("obj"u8);
        if (header < 0)
            return none;
        for (var i = offset; i < offset + header; i++) // what sits at the offset must be "N G obj"
            if (!char.IsAsciiDigit((char)pdf[i]) && pdf[i] != (byte)' ')
                return none;

        var start = offset + header + 3;
        var stop = Math.Min(Math.Min(bound, pdf.Length), start + MaxObjectBytes);
        if (stop <= start)
            return none;
        var length = pdf.AsSpan(start, stop - start).IndexOf("endobj"u8);
        if (length < 0)
            return none;
        var end = start + length;

        var open = 0;
        var closes = new List<int>();
        for (var i = start; i < end; i++)
        {
            switch ((char)pdf[i])
            {
                case '(':
                    i = SkipLiteralString(pdf, i, end);
                    break;
                case '%':
                    while (i + 1 < end && pdf[i + 1] is not ((byte)'\r' or (byte)'\n'))
                        i++;
                    break;
                case '<' when i + 1 < end && pdf[i + 1] == (byte)'<':
                    open++;
                    i++;
                    break;
                case '<': // a hex string
                    var greater = pdf.AsSpan(i, end - i).IndexOf((byte)'>');
                    if (greater < 0)
                        return none;
                    i += greater;
                    break;
                case '>' when i + 1 < end && pdf[i + 1] == (byte)'>':
                    closes.Add(i);
                    i++;
                    break;
                case 's' when IsStreamKeyword(pdf, i, start):
                    return none; // outside strings and comments, so a title like "Upstream plan" does not count
            }
        }
        return closes.Count <= open ? none : closes.GetRange(open, closes.Count - open);
    }

    /// <summary>
    /// True when "stream" at <paramref name="at"/> is the keyword: after a ">>" or white space. What follows it is not
    /// looked at, because some files don't end the line right after it and the data must still not be counted.
    /// </summary>
    private static bool IsStreamKeyword(byte[] pdf, int at, int start)
    {
        if (!pdf.AsSpan(at).StartsWith("stream"u8) || at <= start)
            return false;
        return pdf[at - 1] is (byte)'>' or (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or 0;
    }

    /// <summary>The index of the ")" that ends the literal string opened at <paramref name="open"/> (parentheses nest, "\" escapes).</summary>
    private static int SkipLiteralString(byte[] pdf, int open, int end)
    {
        var depth = 1;
        for (var i = open + 1; i < end; i++)
        {
            switch ((char)pdf[i])
            {
                case '\\':
                    i++;
                    break;
                case '(':
                    depth++;
                    break;
                case ')':
                    if (--depth == 0)
                        return i;
                    break;
            }
        }
        return end;
    }

    private static void SkipWhite(byte[] pdf, ref int pos)
    {
        while (pos < pdf.Length && pdf[pos] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or 0)
            pos++;
    }

    private static bool TryNumber(byte[] pdf, ref int pos, out int value)
    {
        SkipWhite(pdf, ref pos);
        var from = pos;
        while (pos < pdf.Length && char.IsAsciiDigit((char)pdf[pos]))
            pos++;
        value = 0;
        if (pos == from || pos - from > 10)
            return false;
        foreach (var digit in pdf.AsSpan(from, pos - from))
        {
            var next = (long)value * 10 + (digit - '0');
            if (next > int.MaxValue)
                return false;
            value = (int)next;
        }
        return true;
    }

    /// <summary>Records any top-level <c>/Info N G R</c> entry in the trailer dictionary starting at <paramref name="pos"/>.</summary>
    private static void FindTrailerInfo(byte[] pdf, int pos, List<InfoRef> infoRefs)
    {
        SkipWhiteAndComments(pdf, ref pos, pdf.Length);
        if (pos + 1 >= pdf.Length || pdf[pos] != (byte)'<' || pdf[pos + 1] != (byte)'<')
            return;

        var limit = Math.Min(pdf.Length, pos + MaxObjectBytes);
        var depth = 1;
        var arrayDepth = 0;
        List<InfoRef>? found = null;

        for (var i = pos + 2; i < limit && depth > 0; i++)
        {
            switch ((char)pdf[i])
            {
                case '(':
                    i = SkipLiteralString(pdf, i, limit);
                    break;
                case '%':
                    while (i + 1 < limit && pdf[i + 1] is not ((byte)'\r' or (byte)'\n'))
                        i++;
                    break;
                case '<' when i + 1 < limit && pdf[i + 1] == (byte)'<':
                    depth++;
                    i++;
                    break;
                case '<':
                    var greater = pdf.AsSpan(i, limit - i).IndexOf((byte)'>');
                    if (greater < 0)
                        return;
                    i += greater;
                    break;
                case '>' when i + 1 < limit && pdf[i + 1] == (byte)'>':
                    depth--;
                    i++;
                    break;
                case '[':
                    arrayDepth++;
                    break;
                case ']':
                    if (arrayDepth > 0)
                        arrayDepth--;
                    break;
                case '/' when depth == 1 && arrayDepth == 0:
                    var nameEnd = i + 1;
                    while (nameEnd < limit && !IsWhiteOrDelimiter(pdf[nameEnd]))
                        nameEnd++;
                    if (pdf.AsSpan(i, nameEnd - i).SequenceEqual("/Info"u8)
                        && TryReadInfoRef(pdf, i, nameEnd, limit, out var info))
                    {
                        (found ??= []).Add(info);
                        i = info.End - 1;
                    }
                    else
                    {
                        i = nameEnd - 1;
                    }
                    break;
            }
        }

        if (depth == 0 && found is not null)
            infoRefs.AddRange(found);
    }

    /// <summary>Collects every top-level <c>N G obj</c> header in <paramref name="pdf"/> in one pass.</summary>
    private static HashSet<(int Number, int Generation)> DefinedObjects(byte[] pdf, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var defined = new HashSet<(int, int)>();
        var span = pdf.AsSpan();
        var pos = 0;
        var hits = 0;
        while (pos < pdf.Length)
        {
            var found = span[pos..].IndexOf("obj"u8);
            if (found < 0)
                break;
            var at = pos + found;
            if ((++hits & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            if (TryParseObjHeader(pdf, at, out var id))
                defined.Add(id);
            pos = at + 3;
        }
        return defined;
    }

    /// <summary>True when <c>"obj"</c> at <paramref name="objPos"/> completes a top-level <c>N G obj</c> header.</summary>
    private static bool TryParseObjHeader(byte[] pdf, int objPos, out (int Number, int Generation) id)
    {
        id = default;
        var after = objPos + 3;
        if (after < pdf.Length && !IsWhiteOrDelimiter(pdf[after]))
            return false;

        var i = objPos - 1;
        if (i < 0 || !IsWhite(pdf[i]))
            return false;
        while (i >= 0 && IsWhite(pdf[i]))
            i--;

        var genEnd = i + 1;
        while (i >= 0 && char.IsAsciiDigit((char)pdf[i]))
            i--;
        var genStart = i + 1;
        if (!TryParseInt(pdf.AsSpan(genStart, genEnd - genStart), out var gen))
            return false;

        if (i < 0 || !IsWhite(pdf[i]))
            return false;
        while (i >= 0 && IsWhite(pdf[i]))
            i--;

        var numEnd = i + 1;
        while (i >= 0 && char.IsAsciiDigit((char)pdf[i]))
            i--;
        var numStart = i + 1;
        if (!TryParseInt(pdf.AsSpan(numStart, numEnd - numStart), out var num) || num <= 0)
            return false;

        var hadHorizontalWhite = false;
        while (i >= 0 && pdf[i] is (byte)' ' or (byte)'\t' or (byte)'\f' or 0)
        {
            hadHorizontalWhite = true;
            i--;
        }

        if (i >= 0 && pdf[i] is not ((byte)'\r' or (byte)'\n'))
        {
            if (!hadHorizontalWhite || i < 5 || !pdf.AsSpan(i - 5, 6).SequenceEqual("endobj"u8)
                || (i > 5 && !IsWhiteOrDelimiter(pdf[i - 6])))
                return false;
        }

        id = (num, gen);
        return true;
    }

    /// <summary>Reads the indirect reference <c>N G R</c> following <c>/Info</c> (which spans [<paramref name="start"/>, <paramref name="nameEnd"/>)).</summary>
    private static bool TryReadInfoRef(byte[] pdf, int start, int nameEnd, int limit, out InfoRef info)
    {
        info = default;
        var p = nameEnd;
        SkipWhiteAndComments(pdf, ref p, limit);
        if (p == nameEnd || !TryDigits(pdf, ref p, limit, out var num))
            return false;

        var afterNum = p;
        SkipWhiteAndComments(pdf, ref p, limit);
        if (p == afterNum || !TryDigits(pdf, ref p, limit, out var gen))
            return false;

        var afterGen = p;
        SkipWhiteAndComments(pdf, ref p, limit);
        if (p == afterGen || p >= limit || pdf[p] != (byte)'R')
            return false;

        var end = p + 1;
        if (end < limit && !IsWhiteOrDelimiter(pdf[end]))
            return false;

        info = new InfoRef(start, end, num, gen);
        return true;
    }

    private static bool IsWhite(byte b) =>
        b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or 0;

    private static bool IsWhiteOrDelimiter(byte b) =>
        IsWhite(b) || b is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';

    private static void SkipWhiteAndComments(byte[] pdf, ref int pos, int limit)
    {
        while (pos < limit)
        {
            if (IsWhite(pdf[pos]))
            {
                pos++;
            }
            else if (pdf[pos] == (byte)'%')
            {
                while (pos < limit && pdf[pos] is not ((byte)'\r' or (byte)'\n'))
                    pos++;
            }
            else
            {
                break;
            }
        }
    }

    private static bool TryDigits(byte[] pdf, ref int pos, int limit, out int value)
    {
        var from = pos;
        while (pos < limit && char.IsAsciiDigit((char)pdf[pos]))
            pos++;
        return TryParseInt(pdf.AsSpan(from, pos - from), out value);
    }

    private static bool TryParseInt(ReadOnlySpan<byte> digits, out int value)
    {
        value = 0;
        if (digits.Length is 0 or > 10)
            return false;
        foreach (var digit in digits)
        {
            var next = (long)value * 10 + (digit - '0');
            if (next > int.MaxValue)
                return false;
            value = (int)next;
        }
        return true;
    }
}
