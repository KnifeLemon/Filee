// Issue #141: some ZIP containers that other readers open (Tencent Docs exports) have a layout stricter readers
// refuse. PackageRepacker rewrites the same parts into a plain layout; the built-in readers take such files as
// they are. (The LibreOffice retry tests went with the LibreOffice engine.)

using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Filee.Engines.Archives;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Hwp.Hwpx.Docx;
using Filee.Engines.Hwp.Hwpx.Pptx;
using Filee.Engines.Office;
using Filee.Engines.Office.Sheets;
using static Filee.Engines.Tests.QuirkyZip.Quirks;

namespace Filee.Engines.Tests;

public class PackageRepackerTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    /// <summary>Every quirk at once, the parts in reverse order ([Content_Types].xml last).</summary>
    private const QuirkyZip.Quirks Everything = DirectoryEntries | DataDescriptors | Stored | Gaps | DuplicateName | Reversed;

    private string Docx(string folder, string text, string name = "report.docx")
    {
        var docx = new DocxBuilder();
        var picture = docx.Image(Png());
        docx.Paragraph(DocxBuilder.P(DocxBuilder.R(text))).Paragraph(DocxBuilder.P(DocxBuilder.InlinePicture(picture, 914400, 914400)));
        return docx.Save(Path.Combine(folder, name));
    }

    private static byte[] Png()
    {
        using var image = new ImageMagick.MagickImage(ImageMagick.MagickColors.Teal, 16, 16);
        return image.ToByteArray(ImageMagick.MagickFormat.Png);
    }

    private static string Odt(string path, string text)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Write(string name, string content, CompressionLevel level = CompressionLevel.Optimal)
        {
            using var stream = zip.CreateEntry(name, level).Open();
            stream.Write(Encoding.UTF8.GetBytes(content));
        }
        Write("mimetype", "application/vnd.oasis.opendocument.text", CompressionLevel.NoCompression);
        Write("META-INF/manifest.xml",
            "<manifest:manifest xmlns:manifest=\"urn:oasis:names:tc:opendocument:xmlns:manifest:1.0\" manifest:version=\"1.2\">" +
            "<manifest:file-entry manifest:full-path=\"/\" manifest:version=\"1.2\" manifest:media-type=\"application/vnd.oasis.opendocument.text\"/>" +
            "<manifest:file-entry manifest:full-path=\"content.xml\" manifest:media-type=\"text/xml\"/></manifest:manifest>");
        Write("content.xml",
            "<office:document-content xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\" office:version=\"1.2\">" +
            $"<office:body><office:text><text:p>{text}</text:p></office:text></office:body></office:document-content>");
        return path;
    }

    private static string Text(HDocument document) =>
        string.Concat(DocxAssert.Paragraphs(document.Sections.SelectMany(s => s.Blocks)).Select(DocxAssert.TextOf));

    [Fact]
    public void Repacking_keeps_every_part_in_a_plain_container()
    {
        var folder = fx.NewFolder();
        var plain = Docx(folder, "Tencent office");
        var quirky = QuirkyZip.Rewrite(plain, Path.Combine(folder, "quirky.docx"), Everything);
        var before = SHA256.HashData(File.ReadAllBytes(quirky));

        var repacked = Path.Combine(fx.NewFolder(), "quirky.docx");
        PackageRepacker.Repack(quirky, repacked);

        // The same parts with the same content (the second copy of a name dropped)...
        var expected = QuirkyZip.Parts(plain).ToDictionary(p => p.Name, p => p.Data);
        var parts = QuirkyZip.Parts(repacked);
        Assert.Equal(expected.Keys.Order(), parts.Select(p => p.Name).Order());
        Assert.All(parts, p => Assert.Equal(expected[p.Name], p.Data));
        // ... in a plain container: [Content_Types].xml first, no folders, deflated, sizes in the local headers, no
        // data descriptors, extra fields or gaps.
        var entries = QuirkyZip.LocalEntries(repacked);
        Assert.Equal("[Content_Types].xml", entries[0].Name);
        Assert.Equal(parts.Count, entries.Count);
        Assert.All(entries, e =>
        {
            Assert.False(e.Name.EndsWith('/'), e.Name);
            Assert.Equal(0, e.Flags & 0x0008);
            Assert.Equal(8, e.Method);
            Assert.Equal(0, e.ExtraLength);
            Assert.NotEqual(0u, e.Crc);
        });
        // The user's file is untouched.
        Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(quirky)));
    }

    [Fact]
    public void An_opendocument_file_gets_its_mimetype_first_and_uncompressed()
    {
        var folder = fx.NewFolder();
        var quirky = QuirkyZip.Rewrite(Odt(Path.Combine(folder, "plain.odt"), "Hello"), Path.Combine(folder, "letter.odt"), DataDescriptors | Reversed);
        Assert.NotEqual("mimetype", QuirkyZip.Parts(quirky)[0].Name);

        var repacked = Path.Combine(fx.NewFolder(), "letter.odt");
        PackageRepacker.Repack(quirky, repacked);

        var mimetype = QuirkyZip.LocalEntries(repacked)[0];
        Assert.Equal("mimetype", mimetype.Name);
        Assert.Equal(0, mimetype.Method);
        Assert.Equal(0, mimetype.ExtraLength);
        Assert.Equal("application/vnd.oasis.opendocument.text"u8.ToArray(), QuirkyZip.Parts(repacked)[0].Data);
    }

    [Fact]
    public void Only_office_packages_are_repacked()
    {
        var folder = fx.NewFolder();
        Assert.True(PackageRepacker.IsPackage(Docx(folder, "x")));
        Assert.True(PackageRepacker.IsPackage(Odt(Path.Combine(folder, "a.odt"), "x")));

        var zip = Path.Combine(folder, "notes.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            archive.CreateEntry("notes.txt");
        Assert.False(PackageRepacker.IsPackage(zip));
        var text = Path.Combine(folder, "fake.docx");
        File.WriteAllText(text, "not a zip");
        Assert.False(PackageRepacker.IsPackage(text));
    }

    [Fact]
    public void Built_in_readers_take_quirky_containers()
    {
        // DOCX / XLSX / PPTX / ODS → PDF, HWPX, CSV ... read the parts through System.IO.Compression, which goes by the
        // central directory: folders, data descriptors and gaps don't matter.
        const QuirkyZip.Quirks quirks = DirectoryEntries | DataDescriptors | Stored | Gaps | Reversed;
        var folder = fx.NewFolder();

        var docx = QuirkyZip.Rewrite(Docx(folder, "Hello Tencent"), Path.Combine(folder, "quirky.docx"), quirks);
        Assert.Contains("Hello Tencent", Text(DocxReader.Read(docx, Path.Combine(folder, "docx-media"))));
        var dotx = Path.Combine(folder, "quirky.dotx");
        OoxmlConverter.Rewrite(docx, dotx, "dotx");
        Assert.Contains("Hello Tencent", Text(DocxReader.Read(dotx, Path.Combine(folder, "dotx-media"))));

        var xlsx = new XlsxBuilder();
        xlsx.Sheet("Data", XlsxBuilder.Row(1, xlsx.Text("A1", "Tencent cell"), XlsxBuilder.Number("B1", 42)));
        var quirkyXlsx = QuirkyZip.Rewrite(xlsx.Save(Path.Combine(folder, "plain.xlsx")), Path.Combine(folder, "quirky.xlsx"), quirks);
        Assert.Equal("Tencent cell", XlsxReader.Read(quirkyXlsx).Sheets[0].Get(0, 0)?.Text);

        var pptx = new PptxBuilder();
        pptx.Slide(pptx.Title("Tencent slide"));
        var quirkyPptx = QuirkyZip.Rewrite(pptx.Save(Path.Combine(folder, "plain.pptx")), Path.Combine(folder, "quirky.pptx"), quirks);
        Assert.Contains("Tencent slide", Text(PptxReader.Read(quirkyPptx, Path.Combine(folder, "pptx-media"))));

        var book = new Workbook();
        book.Sheets.Add(new Worksheet("Data"));
        book.Sheets[0].Set(0, 0, new SheetCell("Tencent ods", CellStyle.Default));
        OdsWriter.Write(book, Path.Combine(folder, "plain.ods"));
        var ods = QuirkyZip.Rewrite(Path.Combine(folder, "plain.ods"), Path.Combine(folder, "quirky.ods"), quirks);
        Assert.Equal("Tencent ods", OdsReader.Read(ods).Sheets[0].Get(0, 0)?.Text);
    }

}

// Rewrites a ZIP written by System.IO.Compression the way other writers lay out Office files (issue #141): directory
// entries, data descriptors, uncompressed parts, bytes between entries, a name stored twice. System.IO.Compression
// reads them all; LibreOffice 26.2 refuses data descriptors after uncompressed entries (folders included), gaps and
// duplicate names. Also reads back the raw layout of a ZIP.
// (Was QuirkyZip.cs, removed with the archive tests; kept here because PackageRepackerTests is its only user.)
public static class QuirkyZip
{
    [Flags]
    public enum Quirks
    {
        None = 0,

        /// <summary>A "folder/" entry for every folder, before the parts.</summary>
        DirectoryEntries = 1,

        /// <summary>Every entry flagged with bit 3: zero CRC and sizes in the local header, a data descriptor after the data.</summary>
        DataDescriptors = 2,

        /// <summary>Parts stored uncompressed instead of deflated.</summary>
        Stored = 4,

        /// <summary>16 zero bytes after every entry.</summary>
        Gaps = 8,

        /// <summary>The last part a second time under the same name.</summary>
        DuplicateName = 16,

        /// <summary>The parts in reverse order: [Content_Types].xml or mimetype last.</summary>
        Reversed = 32,
    }

    /// <summary>One local file header as written in the file.</summary>
    public readonly record struct LocalEntry(string Name, ushort Flags, ushort Method, uint Crc, uint CompressedSize, uint Size, int ExtraLength);

    /// <summary>The parts of a ZIP (directories left out), in order: name → content.</summary>
    public static List<(string Name, byte[] Data)> Parts(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return [.. zip.Entries.Where(e => !e.FullName.EndsWith('/')).Select(e => (e.FullName, Read(e)))];
    }

    /// <summary>Writes the parts of <paramref name="source"/> to <paramref name="target"/> with <paramref name="quirks"/>.</summary>
    public static string Rewrite(string source, string target, Quirks quirks)
    {
        var parts = Parts(source).Select(p => (p.Name, (byte[]?)p.Data)).ToList();
        if (quirks.HasFlag(Quirks.Reversed))
            parts.Reverse();
        if (quirks.HasFlag(Quirks.DirectoryEntries))
        {
            var folders = parts.SelectMany(p => Folders(p.Name)).Distinct().Order(StringComparer.Ordinal).ToList();
            parts.InsertRange(0, folders.Select(f => (f, (byte[]?)null)));
        }
        if (quirks.HasFlag(Quirks.DuplicateName))
            parts.Add(parts[^1]);

        using var output = new MemoryStream();
        using var central = new MemoryStream();
        var writer = new BinaryWriter(output);
        var directory = new BinaryWriter(central);
        foreach (var (name, data) in parts)
        {
            var content = data ?? [];
            var stored = data is null || quirks.HasFlag(Quirks.Stored);
            var packed = stored ? content : Deflate(content);
            var crc = Crc32.Compute(content);
            var descriptor = quirks.HasFlag(Quirks.DataDescriptors);
            var flags = (ushort)((descriptor ? 0x0008 : 0) | 0x0800);
            var method = (ushort)(stored ? 0 : 8);
            var nameBytes = Encoding.UTF8.GetBytes(name);
            var offset = (uint)output.Position;

            writer.Write(0x04034b50u);
            writer.Write((ushort)20);
            writer.Write(flags);
            writer.Write(method);
            writer.Write(0u); // DOS time and date
            writer.Write(descriptor ? 0u : crc);
            writer.Write(descriptor ? 0u : (uint)packed.Length);
            writer.Write(descriptor ? 0u : (uint)content.Length);
            writer.Write((ushort)nameBytes.Length);
            writer.Write((ushort)0);
            writer.Write(nameBytes);
            writer.Write(packed);
            if (descriptor)
            {
                writer.Write(0x08074b50u);
                writer.Write(crc);
                writer.Write((uint)packed.Length);
                writer.Write((uint)content.Length);
            }
            if (quirks.HasFlag(Quirks.Gaps))
                writer.Write(new byte[16]);

            directory.Write(0x02014b50u);
            directory.Write((ushort)0x031E);
            directory.Write((ushort)20);
            directory.Write(flags);
            directory.Write(method);
            directory.Write(0u);
            directory.Write(crc);
            directory.Write((uint)packed.Length);
            directory.Write((uint)content.Length);
            directory.Write((ushort)nameBytes.Length);
            directory.Write((ushort)0); // extra
            directory.Write((ushort)0); // comment
            directory.Write((ushort)0); // disk
            directory.Write((ushort)0); // internal attributes
            directory.Write(data is null ? 0x10u : 0u);
            directory.Write(offset);
            directory.Write(nameBytes);
        }
        var centralOffset = (uint)output.Position;
        writer.Write(central.ToArray());
        writer.Write(0x06054b50u);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)parts.Count);
        writer.Write((ushort)parts.Count);
        writer.Write((uint)central.Length);
        writer.Write(centralOffset);
        writer.Write((ushort)0);
        writer.Flush();
        File.WriteAllBytes(target, output.ToArray());
        return target;
    }

    /// <summary>
    /// The local headers from the start of the file, each followed directly by its data (no data descriptors, no
    /// gaps), up to the central directory; fails when the layout is anything else.
    /// </summary>
    public static List<LocalEntry> LocalEntries(string path)
    {
        var bytes = File.ReadAllBytes(path).AsSpan();
        var entries = new List<LocalEntry>();
        var position = 0;
        while (BinaryPrimitives.ReadUInt32LittleEndian(bytes[position..]) == 0x04034b50)
        {
            var header = bytes[position..];
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(header[26..]);
            var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(header[28..]);
            var entry = new LocalEntry(
                Encoding.UTF8.GetString(header.Slice(30, nameLength)),
                BinaryPrimitives.ReadUInt16LittleEndian(header[6..]),
                BinaryPrimitives.ReadUInt16LittleEndian(header[8..]),
                BinaryPrimitives.ReadUInt32LittleEndian(header[14..]),
                BinaryPrimitives.ReadUInt32LittleEndian(header[18..]),
                BinaryPrimitives.ReadUInt32LittleEndian(header[22..]),
                extraLength);
            entries.Add(entry);
            position += 30 + nameLength + extraLength + (int)entry.CompressedSize;
        }
        Assert.Equal(0x02014b50u, BinaryPrimitives.ReadUInt32LittleEndian(bytes[position..]));
        return entries;
    }

    private static IEnumerable<string> Folders(string name)
    {
        for (var slash = name.IndexOf('/'); slash >= 0; slash = name.IndexOf('/', slash + 1))
            yield return name[..(slash + 1)];
    }

    private static byte[] Read(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static byte[] Deflate(byte[] data)
    {
        using var buffer = new MemoryStream();
        using (var deflate = new DeflateStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
            deflate.Write(data);
        return buffer.ToArray();
    }
}
