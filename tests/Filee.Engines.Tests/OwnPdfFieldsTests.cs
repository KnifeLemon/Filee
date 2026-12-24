// The document information and XMP of a PDF read and changed without ExifTool (PdfFields, PdfRevision): the names and
// printed values, the two kept the same, every byte of the file left where it was, and the files that are only shown
// (signed, encrypted, PDF/A-4, damaged). The PDFs are written byte by byte here, with a table, with object and
// cross-reference streams, and with both. PDFsharp and PdfPig read the copies as other programs would; with an ExifTool
// on this computer (CI's metadata job has one) what Filee shows and writes is compared with it.

using System.Globalization;
using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Metadata;
using Filee.Engines.Pdf;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Tests;

public class OwnPdfFieldsTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>How the file lists its objects.</summary>
    public enum Kind
    {
        Table,
        Streams,
        Both,
    }

    // ───────── PDFs ─────────

    private const string Info = "<< /Title (Yearly \\(2026\\) re\\\nport\\041) /Author <FEFF674E0020BC15> /Subject (Caf\\351 \\200) /Keywords (sales, north sea; 2026, plan) /Creator (Writer) /Producer (Maker 1.0)"
        + " /CreationDate (D:20260812184210+09'00') /ModDate (D:20260813) /Trapped /False /Company (Boats Ltd) /SourceModified (D:20260812184210) >>";

    private static string Packet(string more = "", string title = "Yearly (2026) report!", string about = "") => $$"""
        <?xpacket begin="{{'\uFEFF'}}" id="W5M0MpCehiHzreSzNTczkc9d"?><x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="{{about}}" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:pdf="http://ns.adobe.com/pdf/1.3/" xmlns:pdfaid="http://www.aiim.org/pdfa/ns/id/"
          xmlns:pdfuaid="http://www.aiim.org/pdfua/ns/id/" xmlns:photoshop="http://ns.adobe.com/photoshop/1.0/" xmp:CreatorTool="Writer" pdf:Producer="Maker 1.0">
        <dc:title><rdf:Alt><rdf:li xml:lang="x-default">{{title}}</rdf:li></rdf:Alt></dc:title>
        <dc:creator><rdf:Seq><rdf:li>李 박</rdf:li></rdf:Seq></dc:creator>
        <xmp:CreateDate>2026-08-12T18:42:10+09:00</xmp:CreateDate>
        {{more}}</rdf:Description></rdf:RDF></x:xmpmeta><?xpacket end="w"?>
        """;

    private static string Latin(string utf8) => Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(utf8));

    private static string Stream(string dictionary, byte[] data) => $"<<{dictionary}/Length {data.Length}>>\nstream\r\n{Encoding.Latin1.GetString(data)}\nendstream";

    private static byte[] Packed(byte[] data)
    {
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal))
            zlib.Write(data);
        return packed.ToArray();
    }

    /// <summary>
    /// Object 1 is the catalog, 4 the information, 5 the packet, compressed; from 6 on <paramref name="more"/>. The ones
    /// without a stream are in an object stream where the kind has one.
    /// </summary>
    private static byte[] Made(Kind kind, string? info = Info, string? packet = null, string catalog = "", string trailer = "/ID[<0A0B><0C0D>]", bool plainPacket = false, params string[] more)
    {
        var xmp = packet is null ? null : Encoding.UTF8.GetBytes(packet);
        List<string> objects =
        [
            $"<</Type/Catalog/Pages 2 0 R{(xmp is null ? "" : "/Metadata 5 0 R")}{catalog}>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 100]>>", info ?? "null",
            xmp is null ? "null" : plainPacket ? Stream("/Type/Metadata/Subtype/XML", xmp) : Stream("/Type/Metadata/Subtype/XML/Filter/FlateDecode", Packed(xmp)), .. more,
        ];
        var entries = $"/Root 1 0 R{(info is null ? "" : "/Info 4 0 R")}{trailer}";
        var pdf = new StringBuilder("%PDF-1.7\n%âãÏÓ\n");
        var at = new Dictionary<int, int>();
        void Put(int number, string body)
        {
            at[number] = pdf.Length;
            pdf.Append(CultureInfo.InvariantCulture, $"{number} 0 obj\n{body}\nendobj\n");
        }
        var hidden = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            // Old readers see the catalog and the pages of a file for both.
            if (kind == Kind.Table || objects[i].Contains("stream", StringComparison.Ordinal) || kind == Kind.Both && i < 3)
                Put(i + 1, objects[i]);
            else
                hidden.Add(i + 1);
        }
        var size = objects.Count + 1;
        if (hidden.Count > 0)
        {
            var (head, body) = (new StringBuilder(), new StringBuilder());
            foreach (var number in hidden)
            {
                head.Append(CultureInfo.InvariantCulture, $"{number} {body.Length} ");
                body.Append(objects[number - 1]).Append('\n');
            }
            Put(size, Stream($"/Type/ObjStm/N {hidden.Count}/First {head.Length}/Filter/FlateDecode", Packed(Encoding.Latin1.GetBytes($"{head}{body}"))));
        }
        var rows = 0;
        if (kind != Kind.Table)
        {
            var own = size + 1;
            at[own] = rows = pdf.Length;
            var table = new List<byte>();
            for (var number = 0; number <= own; number++)
            {
                var row = hidden.IndexOf(number) is >= 0 and var which ? (2, size, which) : at.TryGetValue(number, out var place) ? (1, place, 0) : (0, 0, 0);
                table.AddRange([(byte)row.Item1, (byte)(row.Item2 >> 16), (byte)(row.Item2 >> 8), (byte)row.Item2, (byte)row.Item3]);
            }
            pdf.Append(CultureInfo.InvariantCulture, $"{own} 0 obj\n{Stream($"/Type/XRef/Size {own + 1}/W[1 3 1]{entries}/Filter/FlateDecode", Packed([.. table]))}\nendobj\n");
            size = own + 1;
        }
        var start = rows;
        if (kind != Kind.Streams)
        {
            start = pdf.Length;
            pdf.Append(CultureInfo.InvariantCulture, $"xref\n0 {size}\n0000000000 65535 f \n");
            for (var number = 1; number < size; number++)
                pdf.Append(at.TryGetValue(number, out var place) ? $"{place:D10} 00000 n \n" : "0000000000 00000 f \n");
            pdf.Append(CultureInfo.InvariantCulture, $"trailer\n<</Size {size}{entries}{(kind == Kind.Both ? $"/XRefStm {rows}" : "")}>>\n");
        }
        return Encoding.Latin1.GetBytes(pdf.Append(CultureInfo.InvariantCulture, $"startxref\n{start}\n%%EOF").ToString());
    }

    private static MetadataEdits Setting(params (string Key, string[] Items)[] fields) => new() { Set = fields.ToDictionary(f => f.Key, f => f.Items.ToList()) };

    private static OwnFields Read(byte[] file) => MetadataReader.Read(new MemoryStream(file), Token);

    private static byte[] Write(byte[] file, MetadataEdits edits)
    {
        using var copy = new MemoryStream();
        PdfFields.Write(new MemoryStream(file), copy, edits, Token);
        PdfFields.Check(new MemoryStream(file), copy, edits, Token);
        return copy.ToArray();
    }

    private static void Has(byte[] file, params (string Key, string? Value)[] expected)
    {
        var fields = Read(file).Fields;
        Assert.Equal(expected.Select(e => $"{e.Key} = {e.Value}"), expected.Select(e => $"{e.Key} = {fields.FirstOrDefault(f => f.Key == e.Key)?.Value}"));
    }

    private static string? PigTitle(byte[] file)
    {
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(file);
        Assert.Equal(1, pdf.NumberOfPages);
        return pdf.Information.Title;
    }

    // ───────── Reading ─────────

    [Theory]
    [InlineData(Kind.Table)]
    [InlineData(Kind.Streams)]
    [InlineData(Kind.Both)]
    public void The_information_and_the_packet_are_shown_under_ExifTools_names(Kind kind)
    {
        var file = Made(kind, packet: Packet());
        var fields = Read(file);

        Has(file, ("File:FileType", "PDF"), ("PDF:PDFVersion", "1.7"), ("PDF:Linearized", "No"), ("PDF:PageCount", "1"), ("PDF:Title", "Yearly (2026) report!"), ("PDF:Author", "李 박"),
            ("PDF:Subject", "Café •"), ("PDF:Keywords", "sales\nnorth sea; 2026\nplan"), ("PDF:Creator", "Writer"), ("PDF:Producer", "Maker 1.0"),
            ("PDF:CreateDate", "2026:08:12 18:42:10+09:00"), ("PDF:ModifyDate", "2026:08:13 00:00:00"), ("PDF:Trapped", "False"), ("PDF:Company", "Boats Ltd"), ("PDF:SourceModified", null),
            ("XMP-dc:Title", "Yearly (2026) report!"), ("XMP-dc:Creator", "李 박"), ("XMP-xmp:CreatorTool", "Writer"), ("XMP-xmp:CreateDate", "2026:08:12 18:42:10+09:00"));
        Assert.True(fields.CanWrite);
        Assert.Equal(["PDF:Title", "PDF:Author", "PDF:Subject", "PDF:Keywords", "PDF:Creator", "PDF:Producer", "PDF:CreateDate", "PDF:ModifyDate", "PDF:Trapped"],
            fields.Fields.Where(f => f is { Family: "PDF", Editable: true }).Select(f => f.Key));
    }

    // ───────── Changing ─────────

    [Theory]
    [InlineData(Kind.Table)]
    [InlineData(Kind.Streams)]
    [InlineData(Kind.Both)]
    public void A_change_goes_into_both_and_every_byte_of_the_file_stays(Kind kind)
    {
        var file = Made(kind, packet: Packet());
        var edits = Setting(("PDF:Title", ["Новый (план) \\"]), ("PDF:Keywords", ["a b", "c"]), ("PDF:CreateDate", ["2027:01:02 03:04:05-03:30"]), ("XMP-dc:Description", ["What (it) is"]));
        edits.Remove.Add("PDF:Author");

        var copy = Write(file, edits);

        Assert.Equal(file, copy[..file.Length]);
        Has(copy, ("PDF:Title", "Новый (план) \\"), ("XMP-dc:Title", "Новый (план) \\"), ("PDF:Keywords", "a b\nc"), ("XMP-pdf:Keywords", "a b, c"), ("PDF:Subject", "What (it) is"),
            ("XMP-dc:Description", "What (it) is"), ("PDF:Author", null), ("XMP-dc:Creator", null), ("PDF:CreateDate", "2027:01:02 03:04:05-03:30"),
            ("XMP-xmp:CreateDate", "2027:01:02 03:04:05-03:30"), ("PDF:Producer", "Maker 1.0"), ("PDF:Company", "Boats Ltd"));
        var update = Encoding.Latin1.GetString(copy[file.Length..]);
        Assert.Equal(kind == Kind.Streams, !update.Contains("\nxref\n", StringComparison.Ordinal));
        Assert.Contains("[<0A0B><", update, StringComparison.Ordinal);
        // Its own entries aren't touched, as they are written.
        Assert.Contains("/Company (Boats Ltd)", update, StringComparison.Ordinal);

        // As others read it.
        Assert.Equal("Новый (план) \\", PigTitle(copy));
        using (var sharp = PdfReader.Open(new MemoryStream(copy), PdfDocumentOpenMode.Import))
            Assert.Equal(("Новый (план) \\", "a b, c", "", 1), (sharp.Info.Title, sharp.Info.Keywords, sharp.Info.Author, sharp.PageCount));

        // Once more, onto the update.
        var again = Write(copy, Setting(("PDF:Author", ["Zoë"])));
        Assert.Equal(copy, again[..copy.Length]);
        Has(again, ("PDF:Title", "Новый (план) \\"), ("PDF:Author", "Zoë"), ("XMP-dc:Creator", "Zoë"));
        Assert.Equal("Новый (план) \\", PigTitle(again));
    }

    [Theory]
    [InlineData(Kind.Table)]
    [InlineData(Kind.Streams)]
    public void A_file_without_information_or_a_packet_gets_what_is_asked_for(Kind kind)
    {
        var bare = Made(kind, info: null);
        var titled = Write(bare, Setting(("PDF:Title", ["First"]), ("PDF:Trapped", ["True"])));
        Has(titled, ("PDF:Title", "First"), ("PDF:Trapped", "True"), ("XMP-dc:Title", null));
        Assert.Equal("First", PigTitle(titled));

        // A packet is only made when it is asked for, and says all the information does.
        var described = Write(Made(kind), Setting(("XMP-dc:Title", ["Second"]), ("XMP-photoshop:City", ["Busan"])));
        Has(described, ("PDF:Title", "Second"), ("XMP-dc:Title", "Second"), ("XMP-photoshop:City", "Busan"), ("XMP-dc:Creator", "李 박"), ("XMP-pdf:Keywords", "sales, north sea; 2026, plan"),
            ("XMP-xmp:ModifyDate", "2026:08:13 00:00:00"), ("XMP-pdf:Trapped", "False"), ("PDF:Author", "李 박"));
        Assert.Equal("Second", PigTitle(described));

        // Nothing to change is the same file.
        Assert.Equal(bare, Write(bare, new MetadataEdits { Remove = ["PDF:Title"] }));
    }

    [Fact]
    public void Keywords_kept_a_third_time_follow_and_others_stay()
    {
        const string same = "<dc:subject><rdf:Bag><rdf:li>plan</rdf:li><rdf:li>sales</rdf:li></rdf:Bag></dc:subject>";
        const string info = "<</Keywords (sales, plan)>>";
        var edits = Setting(("PDF:Keywords", ["new"]));

        Has(Write(Made(Kind.Table, info, Packet(same)), edits), ("XMP-dc:Subject", "new"), ("XMP-pdf:Keywords", "new"), ("PDF:Keywords", "new"));
        Has(Write(Made(Kind.Table, "<</Keywords (other)>>", Packet(same)), edits), ("XMP-dc:Subject", "plan\nsales"), ("XMP-pdf:Keywords", "new"));
        // Several authors are one text in the information.
        Has(Write(Made(Kind.Table, info, Packet()), Setting(("XMP-dc:Creator", ["Kim", "Lee"]))), ("PDF:Author", "Kim; Lee"), ("XMP-dc:Creator", "Kim\nLee"));
        // Both asked for: each as asked.
        Has(Write(Made(Kind.Table, info, Packet()), Setting(("XMP-dc:Title", ["One"]), ("PDF:Title", ["Two"]))), ("XMP-dc:Title", "One"), ("PDF:Title", "Two"));
    }

    [Fact]
    public void Remove_everything_and_Remove_location_take_theirs()
    {
        var file = Made(Kind.Table, Info.Replace("/Company", "/GPSPosition (45, 9) /Company", StringComparison.Ordinal), Packet("<photoshop:City>Busan</photoshop:City>"));

        var moved = Write(file, new MetadataEdits { RemoveLocation = true });
        Has(moved, ("XMP-photoshop:City", null), ("PDF:GPSPosition", null), ("PDF:Company", "Boats Ltd"), ("XMP-dc:Title", "Yearly (2026) report!"));

        var bare = Write(file, new MetadataEdits { RemoveAll = true, Set = { ["PDF:Title"] = ["Only"] } });
        Assert.Equal(["File:FileType", "File:FileTypeExtension", "File:MIMEType", "PDF:PDFVersion", "PDF:Linearized", "PDF:PageCount", "PDF:Title"], Read(bare).Fields.Select(f => f.Key));
        using var sharp = PdfReader.Open(new MemoryStream(bare), PdfDocumentOpenMode.Import);
        Assert.False(sharp.Internals.Catalog.Elements.ContainsKey("/Metadata"));
    }

    // ───────── PDF/A ─────────

    [Fact]
    public void A_PDFA_stays_one()
    {
        using var made = new MemoryStream();
        using (var document = PdfSharpDocument())
            PdfAMetadata.Save(document, made, new PdfAInfo { Title = "Old", Author = "Kim", Keywords = "a, b", Producer = "Filee", Created = new DateTimeOffset(2026, 8, 12, 1, 2, 3, TimeSpan.Zero) });
        var file = made.ToArray();
        var before = PdfA2bChecks.Check(file);

        var copy = Write(file, Setting(("PDF:Title", ["Neu ü"]), ("PDF:Keywords", ["x; y"]), ("XMP-dc:Creator", ["Lee"]), ("PDF:ModifyDate", ["2027:01:02 03:04:05Z"])));

        Assert.Equal(before, PdfA2bChecks.Check(copy));
        Has(copy, ("XMP-pdfaid:Part", "2"), ("PDF:Title", "Neu ü"), ("XMP-dc:Title", "Neu ü"), ("PDF:Author", "Lee"), ("XMP-pdf:Keywords", "x; y"));
        Assert.Contains("x; y", Encoding.UTF8.GetString(copy[file.Length..]), StringComparison.Ordinal);
        Assert.False(Read(copy).Fields.Single(f => f.Key == "XMP-pdfaid:Part").Editable);

        // Only the word for what it is stays with everything gone.
        var bare = Write(file, new MetadataEdits { RemoveAll = true });
        Assert.Equal(before, PdfA2bChecks.Check(bare));
        Assert.Equal(["XMP-pdfaid:Part", "XMP-pdfaid:Conformance"], Read(bare).Fields.Where(f => f.Family == "XMP").Select(f => f.Key).OrderDescending());

        foreach (var edits in new[]
                 {
                     Setting(("XMP-pdfaid:Part", ["3"])), Setting(("XMP-dc:Creator", ["Kim", "Lee"])), Setting(("PDF:Title", ["One"]), ("XMP-dc:Title", ["Two"])),
                 })
            Assert.Throws<MetadataRefusedException>(() => Write(file, edits));
    }

    private static PdfSharp.Pdf.PdfDocument PdfSharpDocument()
    {
        var document = new PdfSharp.Pdf.PdfDocument();
        document.AddPage();
        return document;
    }

    [Fact]
    public void A_PDFUA_keeps_a_title()
    {
        var file = Made(Kind.Table, packet: Packet("<pdfuaid:part>1</pdfuaid:part>"));
        Has(Write(file, Setting(("PDF:Title", ["New"]))), ("XMP-dc:Title", "New"));
        Assert.Throws<MetadataRefusedException>(() => Write(file, new MetadataEdits { Remove = ["XMP-dc:Title"] }));
        Assert.Throws<MetadataRefusedException>(() => Write(file, new MetadataEdits { RemoveAll = true }));
    }

    // ───────── Only shown ─────────

    [Theory]
    [InlineData("signature")]
    [InlineData("form")]
    [InlineData("rights")]
    [InlineData("PDF/A-4")]
    [InlineData("twice")]
    public void Some_are_shown_and_not_changed(string why)
    {
        var file = why switch
        {
            "signature" => Made(Kind.Streams, more: "<</Type/Sig/ByteRange[0 10 20 10]/Contents<00>>>% stream"),
            "form" => Made(Kind.Table, catalog: "/AcroForm 6 0 R", more: "<</Fields[]/SigFlags 3>>"),
            "rights" => Made(Kind.Table, catalog: "/Perms<</DocMDP 6 0 R>>", more: "<<>>"),
            "PDF/A-4" => Made(Kind.Table, packet: Packet("<pdfaid:part>4</pdfaid:part>")),
            _ => Made(Kind.Table, "<</Title (Yearly \\(2026\\) report!)/Title (b)>>"),
        };

        Has(file, ("PDF:Title", "Yearly (2026) report!"));
        Assert.False(Read(file).CanWrite);
        Assert.DoesNotContain(Read(file).Fields, f => f.Editable);
        Assert.Throws<MetadataRefusedException>(() => Write(file, Setting(("PDF:Title", ["x"]))));
        Assert.Throws<MetadataRefusedException>(() => Write(file, new MetadataEdits { RemoveAll = true }));
    }

    [Fact]
    public async Task An_encrypted_or_damaged_PDF_is_shown_when_it_opens_and_not_changed()
    {
        var folder = fx.NewFolder();
        string Locked(string name, string user)
        {
            var path = Path.Combine(folder, name);
            using var document = PdfSharpDocument();
            document.Info.Title = "Locked";
            document.SecuritySettings.OwnerPassword = "owner";
            if (user.Length > 0)
                document.SecuritySettings.UserPassword = user;
            document.Save(path);
            return path;
        }
        var damaged = Path.Combine(folder, "damaged.pdf");
        var text = Encoding.Latin1.GetString(Made(Kind.Table, "<</Title (Locked)>>"));
        await File.WriteAllBytesAsync(damaged, Encoding.Latin1.GetBytes(text.Replace("startxref\n", "startxref\n1", StringComparison.Ordinal)), Token);

        foreach (var path in new[] { Locked("owner.pdf", ""), damaged })
        {
            var own = await MetadataReader.ReadAsync(path, Token);
            Assert.Equal(("Locked", false), (own.Fields.Single(f => f.Key == "PDF:Title").Value, own.CanWrite));
            Assert.DoesNotContain(own.Fields, f => f.Editable);
            await Assert.ThrowsAsync<MetadataRefusedException>(() => MetadataWriter.WriteAsync(path, Path.Combine(folder, "copy.pdf"), Setting(("PDF:Title", ["x"])), Token));
        }
        await Assert.ThrowsAnyAsync<IOException>(() => MetadataReader.ReadAsync(Locked("user.pdf", "secret"), Token));
        Assert.False(File.Exists(Path.Combine(folder, "copy.pdf")));
        Assert.Equal(3, Directory.GetFileSystemEntries(folder).Length);
    }

    [Theory]
    [InlineData("PDF:CreateDate", "yesterday")]
    [InlineData("PDF:CreateDate", "2026:08")]
    [InlineData("PDF:Trapped", "Maybe")]
    [InlineData("PDF:PageCount", "3")]
    [InlineData("PDF:Company", "Other")]
    [InlineData("PDF:Nothing", "x")]
    [InlineData("IFD0:Make", "x")]
    [InlineData("PDF:Title", "a\u0001b")]
    public void What_a_PDF_cant_hold_is_refused(string key, string value) =>
        Assert.Throws<MetadataRefusedException>(() => Write(Made(Kind.Table, packet: Packet()), Setting((key, [value]))));

    // ───────── Conversions ─────────

    private static Preset Conversion(MetadataEdits edits) =>
        MetadataTool.ConversionOf(BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.MetadataId), edits, replaceOriginal: false);

    private ConverterCatalog WithoutExifTool() =>
        new([.. fx.Converters.Where(c => c is not ExifToolConverter).Select(c => c is MetadataCleanerConverter ? new MetadataCleanerConverter { LocateExifTool = () => null } : c)]);

    [Fact]
    public async Task A_conversion_changes_a_PDF_leaves_one_that_changed_and_says_when_it_cant()
    {
        var folder = fx.NewFolder();
        string Put(string name, byte[] file)
        {
            var path = Path.Combine(folder, name);
            File.WriteAllBytes(path, file);
            return path;
        }
        var (good, signed) = (Put("report.pdf", Made(Kind.Streams, packet: Packet())), Put("signed.pdf", Made(Kind.Table, more: "<</ByteRange[0 1 2 3]>>")));

        var files = (await fx.ConvertAsync([good, signed], Conversion(Setting(("PDF:Title", ["New"]), ("PDF:Author", ["Lee"]))), WithoutExifTool())).Files;

        Assert.Equal((FileState.Done, FileState.Failed, "error.metadata_refused"), (files[0].State, files[1].State, files[1].ErrorKey));
        Has(await File.ReadAllBytesAsync(Assert.Single(files[0].Outputs), Token), ("PDF:Title", "New"), ("XMP-dc:Creator", "Lee"));
        Assert.Equal(3, Directory.GetFileSystemEntries(folder).Length);

        // Removing alone has an engine too.
        var bare = Assert.Single((await fx.ConvertAsync([good], Conversion(new MetadataEdits { RemoveAll = true }), WithoutExifTool())).Files);
        Has(await File.ReadAllBytesAsync(Assert.Single(bare.Outputs), Token), ("PDF:Title", null), ("XMP-dc:Creator", null), ("PDF:PageCount", "1"));

        // Read, then changed by something else before its turn.
        var edits = new MetadataEdits { PerFile = { [good] = new FileEdits { Set = { ["PDF:Title"] = ["Late"] }, ReadAs = FileVersion.Of(good) } } };
        await File.AppendAllTextAsync(good, "\n", Token);
        Assert.Equal("error.file_changed", Assert.Single((await fx.ConvertAsync([good], Conversion(edits), WithoutExifTool())).Files).ErrorKey);
    }

    [Fact]
    public void Damaged_files_are_refused_and_never_written_wrong() =>
        new FuzzHarness(fx, 60, 20261225).Data("metadata-pdf", "pdf",
            [Made(Kind.Table, packet: Packet(), plainPacket: true), Made(Kind.Streams, packet: Packet()), Made(Kind.Both, packet: Packet())], FuzzHarness.Bytes, bytes =>
            {
                var edits = Setting(("PDF:Title", ["New"]), ("XMP-photoshop:City", ["Busan"]));
                using var copy = new MemoryStream();
                try
                {
                    MetadataReader.Read(new MemoryStream(bytes), CancellationToken.None);
                    PdfFields.Write(new MemoryStream(bytes), copy, edits, CancellationToken.None);
                }
                catch (MetadataRefusedException ex)
                {
                    throw new InvalidDataException("Refused.", ex);
                }
                PdfFields.Check(new MemoryStream(bytes), copy, edits, CancellationToken.None);
            });

    // ───────── Beside ExifTool ─────────

    [Theory]
    [InlineData(Kind.Table)]
    [InlineData(Kind.Streams)]
    public async Task ExifTool_shows_the_same_fields_before_and_after(Kind kind)
    {
        var exifTool = MetadataTests.ExifToolOrSkip();
        var path = Path.Combine(fx.NewFolder(), "report.pdf");
        var file = Made(kind, packet: Packet());
        foreach (var state in new[] { file, Write(file, Setting(("PDF:Title", ["Новый"]), ("PDF:Keywords", ["a b", "c"]), ("XMP-dc:Creator", ["Lee"]))) })
        {
            await File.WriteAllBytesAsync(path, state, Token);
            var theirs = await ExifTool.ReadAsync(exifTool, path, Token);
            var own = Read(state).Fields;
            // ExifTool's JSON makes the name /False a boolean, "false".
            Assert.Equal(own.Select(f => $"{f.Key} = {(f.Key == "PDF:Trapped" ? f.Value.ToLowerInvariant() : f.Value)}"),
                own.Select(f => $"{f.Key} = {MetadataTests.ValueOf(theirs, f.Key)}"));
            Assert.All(own.Where(f => f.Editable), f => Assert.True(theirs.First(t => t.Key == f.Key).Editable, f.Key));
        }
    }
}
