// Sogou Pinyin cell dictionaries (.scel, issue #2211): the word lists the Sogou input method installs, read into a list of
// words with their pinyin and weight, and written out as plain text (one word per line) or as a Rime dictionary.
// The file is little-endian and its text UTF-16LE. After the 12-byte magic (40 15 00 00, 'D' or 'E', "CS", ...) come the
// name, type, description and example words in fixed, zero-padded fields. At 0x1540 is the pinyin table: a count and
// entries of (index, byte length, syllable). The word table starts at a fixed offset behind it (0x2628, or 0x26C4 when
// the fifth magic byte is 'E') and runs to the end of the file: groups of words that share one reading, each group
// being (word count, byte length of the reading, the reading as pinyin table indices, then per word its byte length,
// its text, the length of an extra block and the block, whose first two bytes are the word's weight). Some files end
// with a "DELTBL" section listing words to hide; it isn't read.
// The file is never trusted: every length is checked against the bytes that are left before it is used, the word count
// in the header is ignored, and the number of words and the amount of text are capped.

using System.Buffers.Binary;
using System.Text;
using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Data;

/// <summary>One word of a dictionary with its pinyin syllables (shared by the words of a group) and weight.</summary>
internal sealed record ScelEntry(string Word, string[] Syllables, int Weight);

/// <summary>A Sogou cell dictionary.</summary>
internal sealed record ScelDictionary(string Name, string Description, IReadOnlyList<ScelEntry> Entries);

internal static class SogouScel
{
    /// <summary>A file bigger than this isn't read: real dictionaries are a few megabytes.</summary>
    internal const long MaxFileBytes = 256L * 1024 * 1024;

    /// <summary>Most words a dictionary may hold; the largest published cell dictionaries have a few million.</summary>
    internal const long MaxEntries = 10_000_000;

    /// <summary>Most characters of words and pinyin together, as many as a document part may hold elsewhere.</summary>
    internal const long MaxTextCharacters = BoundedXml.MaxPartBytes;

    private const int NameStart = 0x130;
    private const int TypeStart = 0x338;
    private const int DescriptionStart = 0x540;
    private const int ExamplesStart = 0xD40;
    private const int PinyinTableStart = 0x1540;
    private const int WordTableStart = 0x2628;
    private const int WordTableStartNewer = 0x26C4;

    private static readonly byte[] BlacklistUtf16 = "DELTBL"u8.ToArray().SelectMany(b => new byte[] { b, 0 }).ToArray();
    private static readonly byte[] BlacklistAscii = "DELTBL"u8.ToArray();

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <exception cref="ConversionRefusedException">The file isn't a cell dictionary, is damaged, or is too large.</exception>
    public static ScelDictionary Read(string path, CancellationToken cancellationToken = default,
        long maxEntries = MaxEntries, long maxTextCharacters = MaxTextCharacters)
    {
        if (new FileInfo(path).Length > MaxFileBytes)
            throw new ConversionRefusedException("error.document_too_large", $"over {BoundedXml.Size(MaxFileBytes)}");
        return Read(File.ReadAllBytes(path), cancellationToken, maxEntries, maxTextCharacters);
    }

    /// <exception cref="ConversionRefusedException">The bytes aren't a cell dictionary, are damaged, or hold too much.</exception>
    public static ScelDictionary Read(byte[] data, CancellationToken cancellationToken = default,
        long maxEntries = MaxEntries, long maxTextCharacters = MaxTextCharacters)
    {
        if (data.Length < 5 || data[0] != 0x40 || data[1] != 0x15 || data[2] != 0 || data[3] != 0 || data[4] is not (0x44 or 0x45))
            throw Invalid("magic");
        var wordStart = data[4] == 0x45 ? WordTableStartNewer : WordTableStart;
        if (data.Length < wordStart)
            throw Invalid("truncated header");

        var table = ReadPinyinTable(data, wordStart);
        var entries = new List<ScelEntry>();
        var textLeft = maxTextCharacters;
        var position = wordStart;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var span = data.AsSpan(position);
            // A cut-off group header or the blacklist section ends the words; neither is damage.
            if (span.Length < 4 || span.StartsWith(BlacklistUtf16) || span.StartsWith(BlacklistAscii))
                break;
            var wordCount = BinaryPrimitives.ReadUInt16LittleEndian(span);
            var readingBytes = BinaryPrimitives.ReadUInt16LittleEndian(span[2..]);
            position += 4;
            if ((readingBytes & 1) != 0 || readingBytes > data.Length - position || (readingBytes == 0 && wordCount > 0))
                throw Invalid("reading");
            var syllables = new string[readingBytes / 2];
            var readingCharacters = syllables.Length - 1L;
            for (var i = 0; i < syllables.Length; i++)
            {
                var index = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position + 2 * i));
                if (!table.TryGetValue(index, out var syllable))
                    throw Invalid($"pinyin index {index}");
                syllables[i] = syllable;
                readingCharacters += syllable.Length;
            }
            position += readingBytes;

            for (var i = 0; i < wordCount; i++)
            {
                var word = Tidy(ReadSizedText(data, ref position));
                if (data.Length - position < 2)
                    throw Invalid("word extra");
                var extraBytes = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position));
                position += 2;
                if (extraBytes > data.Length - position)
                    throw Invalid("word extra");
                var weight = extraBytes >= 2 ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position)) : 0;
                position += extraBytes;
                if (word.Length == 0)
                    continue;
                if (entries.Count >= maxEntries)
                    throw new ConversionRefusedException("error.document_too_large", $"over {maxEntries:N0} words");
                textLeft -= word.Length + readingCharacters;
                if (textLeft < 0)
                    throw new ConversionRefusedException("error.document_too_large", $"the words are over {maxTextCharacters:N0} characters");
                entries.Add(new ScelEntry(word, syllables, weight));
            }
        }
        return new ScelDictionary(Tidy(HeaderText(data, NameStart, TypeStart)), Tidy(HeaderText(data, DescriptionStart, ExamplesStart)), entries);
    }

    /// <summary>The syllables by the index the words name them with. A table that gives one index twice is refused.</summary>
    private static Dictionary<int, string> ReadPinyinTable(byte[] data, int end)
    {
        var table = new Dictionary<int, string>();
        var count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(PinyinTableStart));
        var position = PinyinTableStart + 4;
        for (var i = 0; i < count; i++)
        {
            if (end - position < 4)
                throw Invalid("pinyin table");
            var index = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position));
            position += 2;
            var syllable = string.Concat(ReadSizedText(data, ref position, end).Where(c => !char.IsWhiteSpace(c) && !char.IsControl(c)));
            if (syllable.Length == 0)
                throw Invalid($"pinyin syllable {index}");
            if (!table.TryAdd(index, syllable))
                throw Invalid($"pinyin index {index} twice");
        }
        return table;
    }

    /// <summary>Reads a text that starts with its length in bytes (two bytes) and moves <paramref name="position"/> behind it.</summary>
    private static string ReadSizedText(byte[] data, ref int position, int end = -1)
    {
        end = end < 0 ? data.Length : end;
        if (end - position < 2)
            throw Invalid("text length");
        var bytes = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position));
        position += 2;
        if ((bytes & 1) != 0 || bytes > end - position)
            throw Invalid("text length");
        var text = Encoding.Unicode.GetString(data, position, bytes);
        position += bytes;
        return text;
    }

    /// <summary>The text of a zero-padded header field: up to its first zero character.</summary>
    private static string HeaderText(byte[] data, int start, int end)
    {
        var length = 0;
        while (start + length + 1 < end && (data[start + length] != 0 || data[start + length + 1] != 0))
            length += 2;
        return Encoding.Unicode.GetString(data, start, length);
    }

    /// <summary>Control characters would break the line a word is written on, so they become spaces.</summary>
    private static string Tidy(string text)
    {
        if (!text.Any(char.IsControl))
            return text;
        return string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c)).Trim();
    }

    private static ConversionRefusedException Invalid(string detail) => new("error.scel_invalid", detail);

    /// <summary>The id a Rime dictionary is named by: letters, digits and underscores of the file name, <c>sogou</c> if none.</summary>
    public static string RimeName(string outputPath)
    {
        var stem = Path.GetFileNameWithoutExtension(outputPath);
        if (stem.EndsWith(".dict", StringComparison.OrdinalIgnoreCase))
            stem = stem[..^5];
        var name = new StringBuilder();
        foreach (var c in stem)
        {
            if (c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9'))
                name.Append(c);
            else if (name.Length > 0 && name[^1] != '_')
                name.Append('_');
        }
        var id = name.ToString().Trim('_');
        return id.Length == 0 ? "sogou" : id;
    }

    /// <summary>Writes the words, one per line in file order, UTF-8 without a BOM.</summary>
    public static void WriteWordList(IEnumerable<ScelEntry> entries, string outputPath, CancellationToken cancellationToken) =>
        WriteAtomically(outputPath, writer =>
        {
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                writer.Write(entry.Word);
                writer.Write('\n');
            }
        });

    /// <summary>Writes a Rime dictionary: its header, then <c>word, pinyin, weight</c> separated by tabs.</summary>
    public static void WriteRime(IEnumerable<ScelEntry> entries, string name, string sourceName, string outputPath, CancellationToken cancellationToken) =>
        WriteAtomically(outputPath, writer =>
        {
            writer.Write("# Rime dictionary\n# encoding: utf-8\n");
            writer.Write($"# converted from {string.Concat(sourceName.Select(c => char.IsControl(c) ? ' ' : c))} by Filee\n");
            writer.Write($"---\nname: {name}\nversion: \"1.0\"\nsort: by_weight\n...\n");
            // From this line on Rime no longer takes a line that starts with # for a comment, so such a word isn't lost.
            writer.Write("# no comment\n");
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                writer.Write(entry.Word);
                writer.Write('\t');
                writer.Write(string.Join(' ', entry.Syllables));
                writer.Write('\t');
                writer.Write(entry.Weight);
                writer.Write('\n');
            }
        });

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
}
