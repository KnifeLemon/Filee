using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Filee.Core.Conversion;
using Filee.Engines.Pdf;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Tests;

[Collection(nameof(PdfMergeStructureCollection))]
public class PdfMergeAttachmentTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static PdfItem? V(PdfItem? item) => item is PdfReference reference ? reference.Value : item;
    private static PdfDictionary D(PdfItem? item) => Assert.IsAssignableFrom<PdfDictionary>(V(item));
    private static PdfArray A(PdfItem? item) => Assert.IsType<PdfArray>(V(item));
    private static string S(PdfItem? item) => V(item) switch
    {
        PdfString text => text.Value,
        PdfStringObject text => text.Value,
        _ => throw new InvalidOperationException("Not a PDF string"),
    };
    private static PdfDictionary Object(PdfDocument document)
    {
        var dictionary = new PdfDictionary(document);
        document.Internals.AddObject(dictionary);
        return dictionary;
    }
    private static PdfArray Items(PdfDocument document, params PdfItem[] items)
    {
        var array = new PdfArray(document);
        foreach (var item in items)
            array.Elements.Add(item);
        return array;
    }
    private static PdfDictionary Specification(PdfDocument document, string payload = "payload", bool direct = false)
    {
        var stream = Object(document);
        stream.CreateStream(Encoding.UTF8.GetBytes(payload));
        var ef = new PdfDictionary(document);
        ef.Elements["/F"] = stream.Reference!;
        document.Internals.AddObject(ef);
        var specification = direct ? new PdfDictionary(document) : Object(document);
        specification.Elements["/Type"] = new PdfName("/Filespec");
        specification.Elements["/F"] = new PdfString("p.bin", PdfStringEncoding.RawEncoding);
        specification.Elements["/EF"] = ef.Reference!;
        return specification;
    }
    private static void Tree(PdfDocument document, params PdfItem[] pairs)
    {
        var tree = new PdfDictionary(document);
        tree.Elements["/Names"] = Items(document, pairs);
        var names = V(document.Internals.Catalog.Elements["/Names"]) as PdfDictionary ?? new PdfDictionary(document);
        names.Elements["/EmbeddedFiles"] = tree;
        document.Internals.Catalog.Elements["/Names"] = names;
    }
    private string Source(Action<PdfDocument>? configure = null)
    {
        var path = Path.Combine(fx.NewFolder(), "input.pdf");
        using var document = new PdfDocument();
        document.AddPage().Width = PdfSharp.Drawing.XUnit.FromPoint(100);
        document.AddPage().Width = PdfSharp.Drawing.XUnit.FromPoint(200);
        configure?.Invoke(document);
        document.Save(path);
        return path;
    }
    private string Merge(string[] inputs, PdfMergeStructure.Limits? limits = null)
    {
        var path = Path.Combine(fx.NewFolder(), "merged.pdf");
        PdfSharpConverter.Merge(inputs.Select(input => new PdfMergeInput(input, "source")).ToArray(),
            path, false, null, TestContext.Current.CancellationToken, limits);
        return path;
    }
    private string Save(PdfPageReference[] pages, PdfMergeStructure.Limits? limits = null)
    {
        var path = Path.Combine(fx.NewFolder(), "edited.pdf");
        PdfPageTools.Save(pages, path, TestContext.Current.CancellationToken, limits);
        return path;
    }
    private static PdfArray Pairs(PdfDocument document) =>
        A(D(D(document.Internals.Catalog.Elements["/Names"]).Elements["/EmbeddedFiles"]).Elements["/Names"]);
    private static string[] Keys(PdfDocument document) =>
        Pairs(document).Elements.Where((_, index) => index % 2 == 0).Select(S).ToArray();
    private static byte[] KeyBytes(PdfItem item)
    {
        var value = V(item);
        var encoding = value is PdfString text ? text.Encoding : ((PdfStringObject)value!).Encoding;
        return encoding == PdfStringEncoding.Unicode
            ? [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(S(item))]
            : Encoding.Latin1.GetBytes(S(item));
    }
    private static PdfDictionary At(PdfDocument document, int index) => D(Pairs(document).Elements[2 * index + 1]);
    private static byte[] Payload(PdfDictionary specification, string key = "/F") =>
        D(D(specification.Elements["/EF"]).Elements[key]).Stream!.UnfilteredValue;
    private static void AssertPayload(PdfDictionary specification, string expected) =>
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(expected)), SHA256.HashData(Payload(specification)));

    [Fact]
    public void Merge_preserves_document_attachments_from_both_sources()
    {
        var first = Source(d => Tree(d, new PdfString("a"), Specification(d, "first").Reference!));
        var second = Source(d => Tree(d, new PdfString("b"), Specification(d, "second").Reference!));
        using var result = PdfReader.Open(Merge([first, second]), PdfDocumentOpenMode.Import);
        Assert.Equal(["a", "b"], Keys(result));
        AssertPayload(At(result, 0), "first");
        AssertPayload(At(result, 1), "second");
        Assert.Equal(4, result.PageCount);
    }

    [Fact]
    public void Rebuild_preserves_document_attachments_in_reverse_page_order()
    {
        var input = Source(d => Tree(d, new PdfString("a"), Specification(d).Reference!));
        using var result = PdfReader.Open(Save([new(input, 1), new(input, 0)]), PdfDocumentOpenMode.Import);
        Assert.Equal(["a"], Keys(result));
        AssertPayload(At(result, 0), "payload");
        Assert.Equal([200d, 100d], result.Pages.Cast<PdfPage>().Select(page => page.Width.Point));
    }

    private static PdfDictionary Annotation(PdfDocument document, PdfDictionary specification)
    {
        var annotation = Object(document);
        annotation.Elements["/Type"] = new PdfName("/Annot");
        annotation.Elements["/Subtype"] = new PdfName("/FileAttachment");
        annotation.Elements["/Rect"] = Items(document, new PdfInteger(0), new PdfInteger(0), new PdfInteger(20), new PdfInteger(20));
        annotation.Elements["/FS"] = specification;
        document.Pages[0].Elements["/Annots"] = Items(document, annotation.Reference!);
        return annotation;
    }

    private static void Destinations(PdfDocument document, int page)
    {
        var tree = new PdfDictionary(document);
        tree.Elements["/Names"] = Items(document, new PdfString("a"),
            Items(document, document.Pages[page].Reference!, new PdfName("/Fit")));
        var names = V(document.Internals.Catalog.Elements["/Names"]) as PdfDictionary ?? new PdfDictionary(document);
        names.Elements["/Dests"] = tree;
        document.Internals.Catalog.Elements["/Names"] = names;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Names_catalog_contains_each_nonempty_tree(bool attachments, bool destinations)
    {
        var input = Source(d =>
        {
            if (attachments)
                Tree(d, new PdfString("a"), Specification(d).Reference!);
            if (destinations)
                Destinations(d, 1);
        });
        using var result = PdfReader.Open(Merge([input]), PdfDocumentOpenMode.Import);
        if (!attachments && !destinations)
        {
            Assert.Null(result.Internals.Catalog.Elements["/Names"]);
            return;
        }
        var names = D(result.Internals.Catalog.Elements["/Names"]);
        Assert.Equal(attachments, names.Elements.ContainsKey("/EmbeddedFiles"));
        Assert.Equal(destinations, names.Elements.ContainsKey("/Dests"));
        if (attachments)
            AssertPayload(At(result, 0), "payload");
        if (destinations)
            Assert.Equal(result.Pages[1].Reference, A(A(D(names.Elements["/Dests"]).Elements["/Names"]).Elements[1]).Elements[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_attachment_source_can_precede_or_follow_an_empty_source(bool reverse)
    {
        var full = Source(d => Tree(d, new PdfString("a"), Specification(d).Reference!));
        var empty = Source();
        using var result = PdfReader.Open(Merge(reverse ? [empty, full] : [full, empty]), PdfDocumentOpenMode.Import);
        Assert.Equal(["a"], Keys(result));
        AssertPayload(At(result, 0), "payload");
    }

    [Theory]
    [InlineData(24)]
    [InlineData(23)]
    public void Recollecting_a_source_does_not_spend_the_next_sources_work_budget(int budget)
    {
        var first = Source(d => Tree(d, new PdfString("a"), Specification(d, "A").Reference!));
        var second = Source(d => Tree(d, new PdfString("b"), Specification(d, "B").Reference!));
        var path = Path.Combine(fx.NewFolder(), "recollected.pdf");
        using (var output = new PdfDocument())
        {
            using var a = PdfReader.Open(first, PdfDocumentOpenMode.Import);
            using var b = PdfReader.Open(second, PdfDocumentOpenMode.Import);
            output.AddPage(a.Pages[0]);
            output.AddPage(b.Pages[0]);
            // Each source uses 12 slots. Reading the first source again must use zero.
            var structure = new PdfMergeStructure(output, new() { EmbeddedFileItems = budget });
            structure.Attachments(a, TestContext.Current.CancellationToken);
            structure.Attachments(a, TestContext.Current.CancellationToken);
            structure.Attachments(b, TestContext.Current.CancellationToken);
            structure.Write(TestContext.Current.CancellationToken);
            output.Save(path);
        }
        using var result = PdfReader.Open(path, PdfDocumentOpenMode.Import);
        Assert.Equal(budget == 24 ? ["a", "b"] : new[] { "a" }, Keys(result));
        AssertPayload(At(result, 0), "A");
        if (budget == 24)
            AssertPayload(At(result, 1), "B");
    }

    [Theory]
    [InlineData(false, 27)]
    [InlineData(true, 28)]
    public void Shared_tree_arrays_spend_slots_once_before_a_later_leaf(bool kids, int boundary)
    {
        var input = Source(d =>
        {
            var a = Specification(d, "A");
            var b = Specification(d, "B");
            Tree(d, new PdfString("a"), a.Reference!);
            var root = D(D(d.Internals.Catalog.Elements["/Names"]).Elements["/EmbeddedFiles"]);
            root.Elements.Remove("/Names");
            var leaf = Object(d);
            leaf.Elements["/Names"] = Items(d, new PdfString("a"), a.Reference!);
            var shared = kids ? Items(d, leaf.Reference!) : A(leaf.Elements["/Names"]);
            d.Internals.AddObject(shared);
            var first = Object(d);
            var second = Object(d);
            first.Elements[kids ? "/Kids" : "/Names"] = shared.Reference!;
            second.Elements[kids ? "/Kids" : "/Names"] = shared.Reference!;
            var last = Object(d);
            last.Elements["/Names"] = Items(d, new PdfString("b"), b.Reference!);
            root.Elements["/Kids"] = Items(d, first.Reference!, second.Reference!, last.Reference!);
        });
        // Two graphs use 24 slots, root Kids uses 3, and a shared Kids array uses 1.
        foreach (var exact in new[] { true, false })
        {
            var copies = 0;
            var limits = new PdfMergeStructure.Limits
            {
                EmbeddedFileItems = boundary - (exact ? 0 : 1),
                BeforeEmbeddedFileCopy = () => copies++,
            };
            using var result = PdfReader.Open(Merge([input], limits), PdfDocumentOpenMode.Import);
            Assert.Equal(exact ? ["a", "b"] : new[] { "a" }, Keys(result));
            // Each three-object graph invokes the hook once for allocation and once for filling.
            Assert.Equal(exact ? 12 : 6, copies);
            AssertPayload(At(result, 0), "A");
            if (exact)
                AssertPayload(At(result, 1), "B");
        }
    }

    [Fact]
    public void Wide_kids_does_not_reserve_every_child_before_the_node_limit()
    {
        const int count = 150_000;
        using var input = new PdfDocument();
        var specification = Specification(input);
        Tree(input, new PdfString("a"), specification.Reference!);
        var root = D(D(input.Internals.Catalog.Elements["/Names"]).Elements["/EmbeddedFiles"]);
        root.Elements.Remove("/Names");
        var leaf = Object(input);
        leaf.Elements["/Names"] = Items(input, new PdfString("a"), specification.Reference!);
        var kids = new PdfArray(input);
        for (var i = 0; i < count; i++)
            kids.Elements.Add(leaf.Reference!);
        root.Elements["/Kids"] = kids;
        using var output = new PdfDocument();
        var structure = new PdfMergeStructure(output, new() { NameTreeNodes = 2 });
        // Exclude fixture construction, PDF open/import/save, and output-tree writing.
        var start = GC.GetAllocatedBytesForCurrentThread();
        structure.Attachments(input, TestContext.Current.CancellationToken);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.True(allocated <= 256 * 1024,
            $"attachment-eager-kids: {allocated} bytes for {count} children at node limit 2");
        structure.Write(TestContext.Current.CancellationToken);
        Assert.Equal(["a"], Keys(output));
        AssertPayload(At(output, 0), "payload");
    }

    [Fact]
    public void Repeated_input_paths_are_distinct_attachment_sources()
    {
        var input = Source(d => Tree(d, new PdfString("report.txt"), Specification(d).Reference!));
        using var result = PdfReader.Open(Merge([input, input, input]), PdfDocumentOpenMode.Import);
        Assert.Equal(["report.txt", "report.txt-2", "report.txt-3"], Keys(result));
        Assert.Equal(3, Enumerable.Range(0, 3).Select(i => At(result, i).Reference!.ObjectID).Distinct().Count());
        for (var i = 0; i < 3; i++)
        {
            AssertPayload(At(result, i), "payload");
            Assert.Equal("p.bin", S(At(result, i).Elements["/F"]));
        }
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(11, false)]
    [InlineData(11, true)]
    public void Colliding_utf16_attachment_keys_keep_their_encoding_and_payloads(int count, bool raw)
    {
        const string name = "\uD55C\uAE00.txt";
        var inputs = Enumerable.Range(1, count).Select(n => Source(d =>
        {
            var key = raw
                ? new PdfString(Encoding.Latin1.GetString([0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(name)]),
                    PdfStringEncoding.RawEncoding)
                : new PdfString(name, PdfStringEncoding.Unicode);
            Tree(d, key, Specification(d, $"payload {n}").Reference!);
        })).ToArray();
        using var result = PdfReader.Open(Merge(inputs), PdfDocumentOpenMode.Import);
        var expected = Enumerable.Range(1, count).Select(n => (Name: n == 1 ? name : $"{name}-{n}", Number: n))
            .OrderBy(entry => entry.Name, StringComparer.Ordinal).ToArray();
        Assert.Equal(expected.Select(entry => entry.Name), Keys(result));
        for (var i = 0; i < expected.Length; i++)
        {
            var bytes = KeyBytes(Pairs(result).Elements[2 * i]);
            Assert.Equal(0, bytes.Length % 2);
            Assert.Equal<byte>([0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(expected[i].Name)], bytes);
            Assert.Equal(expected[i].Name, Encoding.BigEndianUnicode.GetString(bytes.AsSpan(2)));
            AssertPayload(At(result, i), $"payload {expected[i].Number}");
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(10)]
    public void Utf16_suffixes_charge_two_bytes_per_character_at_the_string_boundary(int count)
    {
        const string name = "\uD55C\uAE00.txt";
        var inputs = Enumerable.Range(1, count).Select(n => Source(d =>
            Tree(d, new PdfString(name, PdfStringEncoding.Unicode), Specification(d, $"payload {n}").Reference!))).ToArray();
        var names = Enumerable.Range(1, count).Select(n => n == 1 ? name : $"{name}-{n}").ToArray();
        // Each graph costs 33 bytes; keys include a two-byte BOM and two bytes per UTF-16 code unit.
        var boundary = 33 * count + names.Sum(key => 2 + Encoding.BigEndianUnicode.GetByteCount(key));
        foreach (var exact in new[] { true, false })
        {
            using var result = PdfReader.Open(Merge(inputs, new() { EmbeddedFileStringBytes = boundary - (exact ? 0 : 1) }),
                PdfDocumentOpenMode.Import);
            var accepted = Enumerable.Range(1, count - (exact ? 0 : 1))
                .Select(n => (Name: names[n - 1], Number: n)).OrderBy(entry => entry.Name, StringComparer.Ordinal).ToArray();
            Assert.Equal(accepted.Select(entry => entry.Name), Keys(result));
            for (var i = 0; i < accepted.Length; i++)
                AssertPayload(At(result, i), $"payload {accepted[i].Number}");
        }
    }

    [Theory]
    [InlineData("plain", false)]
    [InlineData("\u00FE\u00FF\0", false)]
    [InlineData("\u00FE\u00FF\0a", true)]
    public void Raw_key_suffixes_use_utf16_only_for_an_even_length_big_endian_bom(string key, bool unicode)
    {
        var input = Source(d => Tree(d, new PdfString("a"), Specification(d).Reference!));
        using var output = new PdfDocument();
        output.AddPage();
        var structure = new PdfMergeStructure(output, new());
        for (var i = 0; i < 2; i++)
        {
            using var source = PdfReader.Open(input, PdfDocumentOpenMode.Import);
            // Set raw bytes after opening so the reader cannot reinterpret the BOM in this fixture.
            Pairs(source).Elements[0] = new PdfString(key, PdfStringEncoding.RawEncoding);
            structure.Attachments(source, TestContext.Current.CancellationToken);
        }
        structure.Write(TestContext.Current.CancellationToken);
        var suffix = unicode ? "\0-\02" : "-2";
        Assert.Equal(Encoding.Latin1.GetBytes(key), KeyBytes(Pairs(output).Elements[0]));
        Assert.Equal(Encoding.Latin1.GetBytes(key + suffix), KeyBytes(Pairs(output).Elements[2]));
        AssertPayload(At(output, 0), "payload");
        AssertPayload(At(output, 1), "payload");
    }

    [Theory]
    [InlineData(2)]
    [InlineData(11)]
    public void Attachment_suffix_encoding_leaves_named_destination_bytes_unchanged(int count)
    {
        const string name = "\uD55C\uAE00.txt";
        var input = Source(d =>
        {
            Tree(d, new PdfString(name, PdfStringEncoding.Unicode), Specification(d).Reference!);
            Destinations(d, 0);
            var destinations = D(D(d.Internals.Catalog.Elements["/Names"]).Elements["/Dests"]);
            A(destinations.Elements["/Names"]).Elements[0] = new PdfString(name, PdfStringEncoding.Unicode);
        });
        using var output = new PdfDocument();
        var structure = new PdfMergeStructure(output, new());
        for (var i = 0; i < count; i++)
        {
            using var source = PdfReader.Open(input, PdfDocumentOpenMode.Import);
            var pages = source.Pages.Cast<PdfPage>().ToDictionary(page => page.Reference!.ObjectID, page => output.AddPage(page));
            structure.Carry(source, pages, TestContext.Current.CancellationToken);
            structure.Attachments(source, TestContext.Current.CancellationToken);
        }
        structure.Write(TestContext.Current.CancellationToken);
        var names = D(output.Internals.Catalog.Elements["/Names"]);
        var pairs = A(D(names.Elements["/Dests"]).Elements["/Names"]);
        var prefix = Encoding.Latin1.GetString([0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(name)]);
        var expected = Enumerable.Range(1, count).Select(n => n == 1 ? prefix : $"{prefix}-{n}")
            .Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(expected.Length * 2, pairs.Elements.Count);
        for (var i = 0; i < expected.Length; i++)
            Assert.Equal(Encoding.Latin1.GetBytes(expected[i]), KeyBytes(pairs.Elements[2 * i]));
        Assert.Equal(count, Keys(output).Length);
    }

    [Theory]
    [InlineData("/F")]
    [InlineData("/UF")]
    [InlineData("/DOS")]
    [InlineData("/Mac")]
    [InlineData("/Unix")]
    [InlineData(null)]
    public void Embedded_file_entries_require_a_filename_but_not_a_matching_filename_key(string? filenameKey)
    {
        var input = Source(d =>
        {
            var spec = Specification(d, "unicode stream");
            var ef = D(spec.Elements["/EF"]);
            ef.Elements["/UF"] = ef.Elements["/F"];
            ef.Elements.Remove("/F");
            spec.Elements.Remove("/F");
            if (filenameKey is not null)
                spec.Elements[filenameKey] = new PdfString("name.bin");
            Tree(d, new PdfString("a"), spec.Reference!, new PdfString("good"), Specification(d, "good").Reference!);
        });
        foreach (var rebuild in new[] { false, true })
        {
            using var result = PdfReader.Open(rebuild ? Save([new(input, 1), new(input, 0)]) : Merge([input]),
                PdfDocumentOpenMode.Import);
            Assert.Equal(filenameKey is null ? ["good"] : new[] { "a", "good" }, Keys(result));
            if (filenameKey is not null)
            {
                var spec = At(result, 0);
                Assert.Equal("name.bin", S(spec.Elements[filenameKey]));
                Assert.Equal(SHA256.HashData("unicode stream"u8), SHA256.HashData(Payload(spec, "/UF")));
                Assert.False(D(spec.Elements["/EF"]).Elements.ContainsKey("/F"));
            }
            else
                Assert.DoesNotContain(result.Internals.GetAllObjects().OfType<PdfDictionary>(),
                    dictionary => dictionary.Stream is { } stream && stream.UnfilteredValue.AsSpan().SequenceEqual("unicode stream"u8));
            AssertPayload(At(result, filenameKey is null ? 0 : 1), "good");
        }
    }

    [Fact]
    public void Attachment_identities_distinguish_object_numbers_and_generations()
    {
        var comparer = Assert.IsAssignableFrom<IEqualityComparer<(PdfObjectID Id, PdfObject? Direct)>>(
            typeof(PdfMergeStructure).GetField("AttachmentIdentities", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null));
        var identity = (new PdfObjectID(7, 0), (PdfObject?)null);
        Assert.True(comparer.Equals(identity, (new PdfObjectID(7, 0), null)));
        Assert.False(comparer.Equals(identity, (new PdfObjectID(7, 1), null)));
        Assert.False(comparer.Equals(identity, (new PdfObjectID(8, 0), null)));
    }

    [Fact]
    public void A_retried_shared_key_observes_acceptance_by_another_string_instance()
    {
        var first = Source(d => Tree(d, new PdfString("a"), Specification(d, "first").Reference!));
        var second = Source(d =>
        {
            var accepted = Specification(d, "second");
            var rejected = Specification(d, "rejected");
            rejected.Elements["/X"] = new PdfString("");
            var key = new PdfStringObject("a", PdfStringEncoding.RawEncoding);
            d.Internals.AddObject(key);
            Tree(d, new PdfString(""), accepted.Reference!, key.Reference!, rejected.Reference!,
                new PdfString("a"), accepted.Reference!, key.Reference!, accepted.Reference!);
        });
        using (var source = PdfReader.Open(second, PdfDocumentOpenMode.Import))
        {
            var pairs = Pairs(source);
            Assert.IsType<PdfStringObject>(V(pairs.Elements[2]));
            Assert.Same(V(pairs.Elements[2]), V(pairs.Elements[6]));
            Assert.NotSame(V(pairs.Elements[2]), V(pairs.Elements[4]));
        }
        // After 34 + 33 bytes, 37 remain: the 35-byte graph cannot pay for "a-2", but the accepted alias can.
        using var result = PdfReader.Open(Merge([first, second], new() { EmbeddedFileStringBytes = 104 }),
            PdfDocumentOpenMode.Import);
        Assert.Equal(["", "a", "a-2"], Keys(result));
        AssertPayload(At(result, 0), "second");
        AssertPayload(At(result, 1), "first");
        Assert.Same(At(result, 0), At(result, 2));
    }

    [Fact]
    public void Tree_order_and_accepted_keys_determine_collision_suffixes()
    {
        var first = Source(d => Tree(d, new PdfString("a"), Specification(d, "first").Reference!,
            new PdfString("a-2"), Specification(d, "reserved").Reference!));
        var second = Source(d =>
        {
            var invalid = Object(d);
            var spec = Specification(d, "second");
            spec.Elements["/UF"] = new PdfString("\uD55C\uAE00.bin", PdfStringEncoding.Unicode);
            spec.Elements["/Desc"] = new PdfString("description");
            Tree(d, new PdfString("a"), invalid.Reference!, new PdfString("a"), spec.Reference!,
                new PdfString("a"), Specification(d, "duplicate").Reference!,
                new PdfString("a-3"), spec.Reference!);
            var root = D(D(d.Internals.Catalog.Elements["/Names"]).Elements["/EmbeddedFiles"]);
            d.Internals.AddObject(root);
            D(d.Internals.Catalog.Elements["/Names"]).Elements["/EmbeddedFiles"] = root.Reference!;
            var child = Object(d);
            child.Elements["/Names"] = Items(d, new PdfString(""), spec.Reference!);
            root.Elements["/Kids"] = Items(d, child.Reference!, child.Reference!, root.Reference!);
            root.Elements["/Limits"] = Items(d, new PdfString("wrong"), new PdfString("wrong"));
        });
        using var result = PdfReader.Open(Merge([first, second]), PdfDocumentOpenMode.Import);
        Assert.Equal(["", "a", "a-2", "a-3", "a-3-2"], Keys(result));
        AssertPayload(At(result, 3), "second");
        Assert.Same(At(result, 0), At(result, 3));
        Assert.Same(At(result, 3), At(result, 4));
        Assert.Equal("\uD55C\uAE00.bin", S(At(result, 3).Elements["/UF"]));
        Assert.Equal("description", S(At(result, 3).Elements["/Desc"]));
    }

    [Fact]
    public void Raw_byte_keys_keep_distinct_encodings_and_ordinal_order()
    {
        var input = Source(d =>
        {
            var spec = Specification(d);
            Tree(d, new PdfString("\uD55C", PdfStringEncoding.Unicode), spec.Reference!,
                new PdfString("a", PdfStringEncoding.Unicode), spec.Reference!,
                new PdfString("a", PdfStringEncoding.RawEncoding), spec.Reference!,
                new PdfString(""), spec.Reference!, new PdfString("\u00FF", PdfStringEncoding.RawEncoding), spec.Reference!);
        });
        using var result = PdfReader.Open(Merge([input]), PdfDocumentOpenMode.Import);
        // Decode independently of the product's key conversion.
        var expected = new[] { "", "a", "\u00FF", "\u00FE\u00FF\0a", "\u00FE\u00FF\u00D5\\" }
            .Order(StringComparer.Ordinal).ToArray();
        var actual = Pairs(result).Elements.Where((_, i) => i % 2 == 0).Select(item =>
        {
            var value = V(item);
            var encoding = value is PdfString text ? text.Encoding : ((PdfStringObject)value!).Encoding;
            return encoding == PdfStringEncoding.Unicode
                ? Encoding.Latin1.GetString([0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(S(item))])
                : S(item);
        }).ToArray();
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("remove")]
    [InlineData("reverse")]
    [InlineData("repeat")]
    [InlineData("interleave")]
    public void Rebuild_collects_each_used_source_once_in_first_use_order(string kind)
    {
        var first = Source(d =>
        {
            var spec = Specification(d, "first");
            Tree(d, new PdfString("a"), spec.Reference!);
            Annotation(d, spec);
        });
        var second = Source(d => Tree(d, new PdfString("a"), Specification(d, "second").Reference!));
        // A missing, unselected input must never be opened.
        var available = new[] { first, second, Path.Combine(fx.NewFolder(), "unselected.pdf") };
        PdfPageReference[] pages = kind switch
        {
            "remove" => [new(available[0], 1)],
            "reverse" => [new(available[0], 1), new(available[0], 0)],
            "repeat" => [new(available[0], 1), new(available[0], 0), new(available[0], 0)],
            _ => [new(available[1], 1), new(available[0], 0), new(available[1], 0), new(available[0], 1)],
        };
        using var result = PdfReader.Open(Save(pages), PdfDocumentOpenMode.Import);
        Assert.Equal(kind == "interleave" ? ["a", "a-2"] : new[] { "a" }, Keys(result));
        AssertPayload(At(result, 0), kind == "interleave" ? "second" : "first");
        if (kind == "interleave")
            AssertPayload(At(result, 1), "first");
        Assert.Equal(pages.Select(page => page.PageIndex == 0 ? 100d : 200d),
            result.Pages.Cast<PdfPage>().Select(page => page.Width.Point));
        if (kind == "remove")
        {
            var annotations = V(result.Pages[0].Elements["/Annots"]) as PdfArray;
            Assert.True(annotations is null || annotations.Elements.Count == 0);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Graph_copy_preserves_metadata_related_streams_cycles_and_indirect_strings(bool direct)
    {
        var input = Source(d =>
        {
            var spec = Specification(d, direct: direct);
            spec.Elements.Remove("/Type");
            var ef = D(spec.Elements["/EF"]);
            var stream = Object(d);
            stream.CreateStream("unicode payload"u8.ToArray());
            ef.Elements["/UF"] = stream.Reference!;
            spec.Elements["/UF"] = new PdfString("\uD55C\uAE00.txt", PdfStringEncoding.Unicode);
            foreach (var key in new[] { "/DOS", "/Mac", "/Unix" })
            {
                spec.Elements[key] = new PdfString("legacy.bin");
                ef.Elements[key] = ef.Elements["/F"];
            }
            var related = Object(d);
            related.CreateStream("related"u8.ToArray());
            var rf = new PdfDictionary(d);
            rf.Elements["/F"] = Items(d, new PdfString("one"), related.Reference!, new PdfString("two"), stream.Reference!);
            spec.Elements["/RF"] = rf;
            var ci = new PdfDictionary(d);
            ci.Elements["/Tag"] = new PdfString("portfolio data");
            if (!direct)
                d.Internals.AddObject(ci);
            spec.Elements["/CI"] = direct ? ci : ci.Reference!;
            spec.Elements["/AFRelationship"] = new PdfName("/Data");
            var metadata = Object(d);
            metadata.Elements["/Self"] = metadata.Reference!;
            metadata.Elements["/Wide"] = new PdfLongInteger(long.MaxValue);
            var description = new PdfStringObject("description \uD55C", PdfStringEncoding.Unicode);
            d.Internals.AddObject(description);
            metadata.Elements["/Description"] = description.Reference!;
            var parameters = new PdfDictionary(d);
            parameters.Elements["/Size"] = new PdfLongInteger(long.MaxValue);
            parameters.Elements["/ModDate"] = new PdfString("D:20261205000000Z");
            parameters.Elements["/CheckSum"] = new PdfString("\0\u00FF()");
            var mac = new PdfDictionary(d);
            mac.Elements["/ResFork"] = related.Reference!;
            parameters.Elements["/Mac"] = mac;
            D(ef.Elements["/F"]).Elements["/Params"] = parameters;
            spec.Elements["/Metadata"] = metadata.Reference!;
            Tree(d, new PdfString("a"), direct ? spec : spec.Reference!, new PdfString("alias"), direct ? spec : spec.Reference!);
        });
        using (var source = PdfReader.Open(input, PdfDocumentOpenMode.Import))
        {
            foreach (var index in new[] { 1, 3 })
                if (direct)
                    Assert.Null(Assert.IsType<PdfDictionary>(Pairs(source).Elements[index]).Reference);
                else
                    Assert.IsType<PdfReference>(Pairs(source).Elements[index]);
        }
        using var result = PdfReader.Open(Merge([input]), PdfDocumentOpenMode.Import);
        var spec = At(result, 0);
        if (direct)
            Assert.NotSame(spec, At(result, 1));
        else
            Assert.Same(spec, At(result, 1));
        Assert.Same(D(D(spec.Elements["/EF"]).Elements["/F"]), D(D(At(result, 1).Elements["/EF"]).Elements["/F"]));
        Assert.IsType<PdfReference>(Pairs(result).Elements[1]);
        Assert.IsType<PdfReference>(Pairs(result).Elements[3]);
        Assert.Equal("/Filespec", Assert.IsType<PdfName>(spec.Elements["/Type"]).Value);
        Assert.IsType<PdfReference>(spec.Elements["/CI"]);
        Assert.Equal("portfolio data", S(D(spec.Elements["/CI"]).Elements["/Tag"]));
        Assert.Equal("/Data", Assert.IsType<PdfName>(spec.Elements["/AFRelationship"]).Value);
        AssertPayload(spec, "payload");
        Assert.Equal("unicode payload"u8.ToArray(), Payload(spec, "/UF"));
        var rf = A(D(spec.Elements["/RF"]).Elements["/F"]);
        Assert.Equal("related"u8.ToArray(), D(rf.Elements[1]).Stream!.UnfilteredValue);
        var metadata = D(spec.Elements["/Metadata"]);
        Assert.Same(metadata, D(metadata.Elements["/Self"]));
        Assert.Equal(long.MaxValue, Assert.IsType<PdfLongInteger>(metadata.Elements["/Wide"]).Value);
        Assert.Equal("description \uD55C", S(metadata.Elements["/Description"]));
        var ef = D(spec.Elements["/EF"]);
        var stored = D(ef.Elements["/F"]);
        Assert.Equal(stored.Stream!.Value.Length, stored.Elements.GetInteger("/Length"));
        var parameters = D(stored.Elements["/Params"]);
        Assert.Equal(long.MaxValue, Assert.IsType<PdfLongInteger>(parameters.Elements["/Size"]).Value);
        Assert.Equal("D:20261205000000Z", S(parameters.Elements["/ModDate"]));
        Assert.Equal("\0\u00FF()", S(parameters.Elements["/CheckSum"]));
        Assert.Same(D(rf.Elements[1]), D(D(parameters.Elements["/Mac"]).Elements["/ResFork"]));
        foreach (var key in new[] { "/DOS", "/Mac", "/Unix" })
            Assert.Same(stored, D(ef.Elements[key]));
        Assert.Null(result.Internals.Catalog.Elements["/AF"]);
        Assert.Null(result.Internals.Catalog.Elements["/Collection"]);
        Assert.NotEqual("/UseAttachments", result.Internals.Catalog.Elements.GetName("/PageMode"));
        Assert.All(result.Internals.GetAllObjects(), obj => Assert.Same(result, obj.Owner));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Scalar_boundaries_and_escaped_values_round_trip(bool indirect)
    {
        long[] integers = [int.MinValue, int.MaxValue, (long)int.MinValue - 1, (long)int.MaxValue + 1, long.MinValue, long.MaxValue];
        double[] reals = [-1.25, 0, 1.25];
        string[] strings = ["", "\0()\\\u00FF", "\uD55C\uAE00"];
        string[] names = ["/", "/space and()<>[]{}/%#\0"];
        var input = Source(d =>
        {
            var spec = Specification(d);
            PdfItem Item(PdfItem value)
            {
                if (!indirect)
                    return value;
                PdfObject wrapper = value switch
                {
                    PdfInteger number => new PdfIntegerObject(number.Value),
                    PdfLongInteger number => new PdfLongIntegerObject(number.Value),
                    PdfReal number => new PdfRealObject(number.Value),
                    PdfString text => new PdfStringObject(text.Value, text.Encoding),
                    PdfName name => new PdfNameObject(d, name.Value),
                    PdfBoolean boolean => new PdfBooleanObject(boolean.Value),
                    _ => new PdfNullObject(),
                };
                d.Internals.AddObject(wrapper);
                return wrapper.Reference!;
            }
            spec.Elements["/Integers"] = Items(d, integers.Select(value => Item(value is >= int.MinValue and <= int.MaxValue
                ? new PdfInteger((int)value) : new PdfLongInteger(value))).ToArray());
            spec.Elements["/Reals"] = Items(d, reals.Select(value => Item(new PdfReal(value))).ToArray());
            spec.Elements["/Strings"] = Items(d, strings.Select((value, i) =>
                Item(new PdfString(value, i == 2 ? PdfStringEncoding.Unicode : PdfStringEncoding.RawEncoding))).ToArray());
            spec.Elements["/Names"] = Items(d, names.Select(value => Item(new PdfName(value))).ToArray());
            spec.Elements["/Booleans"] = Items(d, Item(new PdfBoolean(false)), Item(new PdfBoolean(true)));
            spec.Elements["/Null"] = Item(PdfNull.Value);
            spec.Elements["/Nulls"] = Items(d, Item(PdfNull.Value), new PdfString("after"));
            Tree(d, new PdfString("a"), spec.Reference!);
        });
        using var result = PdfReader.Open(Merge([input]), PdfDocumentOpenMode.Import);
        var spec = At(result, 0);
        var numbers = A(spec.Elements["/Integers"]);
        for (var i = 0; i < integers.Length; i++)
        {
            var value = V(numbers.Elements[i]);
            Assert.Equal(integers[i], i < 2 ? Assert.IsType<PdfInteger>(value).Value : Assert.IsType<PdfLongInteger>(value).Value);
        }
        Assert.Equal(reals, A(spec.Elements["/Reals"]).Elements.Select(item => V(item) switch
        {
            PdfInteger number => (double)number.Value,
            PdfReal number => number.Value,
            _ => throw new InvalidOperationException("Not a PDF number"),
        }));
        Assert.Equal(strings, A(spec.Elements["/Strings"]).Elements.Select(S));
        Assert.Equal(names, A(spec.Elements["/Names"]).Elements.Select(item => Assert.IsType<PdfName>(V(item)).Value));
        Assert.Equal([false, true], A(spec.Elements["/Booleans"]).Elements.Select(item => Assert.IsType<PdfBoolean>(V(item)).Value));
        Assert.False(spec.Elements.ContainsKey("/Null"));
        var nulls = A(spec.Elements["/Nulls"]);
        Assert.IsType<PdfNull>(V(nulls.Elements[0]));
        Assert.Equal("after", S(nulls.Elements[1]));
        AssertPayload(spec, "payload");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Tree_and_annotations_share_one_indirect_specification(bool direct)
    {
        var input = Source(d =>
        {
            var spec = Specification(d, direct: direct);
            var ci = new PdfDictionary(d);
            ci.Elements["/Tag"] = new PdfString("ci");
            spec.Elements["/CI"] = ci;
            spec.Elements.Remove("/Type");
            Tree(d, new PdfString("a"), direct ? spec : spec.Reference!, new PdfString("b"), direct ? spec : spec.Reference!);
            Annotation(d, spec);
        });
        var path = Path.Combine(fx.NewFolder(), "shared.pdf");
        using (var source = PdfReader.Open(input, PdfDocumentOpenMode.Import))
        using (var output = new PdfDocument())
        {
            var original = D(A(source.Pages[0].Elements["/Annots"]).Elements[0]);
            if (direct)
            {
                var specification = Assert.IsType<PdfDictionary>(original.Elements["/FS"]);
                Assert.Null(specification.Reference);
                foreach (var index in new[] { 1, 3 })
                {
                    Assert.Null(Assert.IsType<PdfDictionary>(Pairs(source).Elements[index]).Reference);
                    // Inline values are parsed separately; reuse this opened direct FS by identity.
                    Pairs(source).Elements[index] = specification;
                    Assert.Same(specification, Pairs(source).Elements[index]);
                }
            }
            else
                Assert.IsType<PdfReference>(original.Elements["/FS"]);
            var pages = source.Pages.Cast<PdfPage>().ToDictionary(page => page.Reference!.ObjectID, page => output.AddPage(page));
            var imported = D(D(A(output.Pages[0].Elements["/Annots"]).Elements[0]).Elements["/FS"]);
            if (direct)
                Assert.Null(imported.Reference);
            var structure = new PdfMergeStructure(output, new());
            structure.Carry(source, pages, TestContext.Current.CancellationToken);
            structure.Attachments(source, TestContext.Current.CancellationToken);
            structure.Write(TestContext.Current.CancellationToken);
            Assert.Same(imported, At(output, 0));
            Assert.NotNull(imported.Reference);
            output.Save(path);
        }
        using var result = PdfReader.Open(path, PdfDocumentOpenMode.Import);
        var spec = At(result, 0);
        var annotation = D(A(result.Pages[0].Elements["/Annots"]).Elements[0]);
        Assert.Same(spec, D(annotation.Elements["/FS"]));
        Assert.Same(spec, At(result, 1));
        Assert.IsType<PdfReference>(annotation.Elements["/FS"]);
        Assert.IsType<PdfReference>(spec.Elements["/CI"]);
        Assert.Equal("ci", S(D(spec.Elements["/CI"]).Elements["/Tag"]));
        Assert.Equal("/Filespec", Assert.IsType<PdfName>(spec.Elements["/Type"]).Value);
        Assert.Single(result.Internals.GetAllObjects().OfType<PdfDictionary>(), dictionary =>
            dictionary.Stream is { } stream && stream.UnfilteredValue.AsSpan().SequenceEqual("payload"u8));
        AssertPayload(spec, "payload");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Exhausted_attachment_work_does_not_record_later_annotations(int budget)
    {
        const int later = 10_000;
        var input = Source(d =>
        {
            var specification = Specification(d);
            Annotation(d, specification);
            var annotations = new PdfArray(d);
            for (var i = 0; i < later; i++)
            {
                var annotation = Object(d);
                annotation.Elements["/Subtype"] = new PdfName("/FileAttachment");
                annotation.Elements["/Rect"] = Items(d, new PdfInteger(0), new PdfInteger(0), new PdfInteger(20), new PdfInteger(20));
                annotation.Elements["/FS"] = specification.Reference!;
                annotations.Elements.Add(annotation.Reference!);
            }
            d.Pages[1].Elements["/Annots"] = annotations;
        });
        using var source = PdfReader.Open(input, PdfDocumentOpenMode.Import);
        using var output = new PdfDocument();
        var pages = source.Pages.Cast<PdfPage>().ToDictionary(page => page.Reference!.ObjectID, page => output.AddPage(page));
        var structure = new PdfMergeStructure(output, new() { EmbeddedFileItems = budget });
        int Recorded()
        {
            var sources = Assert.IsAssignableFrom<System.Collections.IDictionary>(
                typeof(PdfMergeStructure).GetField("_attachmentSources", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(structure));
            return sources.Values.Cast<object>().Sum(state =>
            {
                var annotations = state.GetType().GetProperty("Annotations")!.GetValue(state)!;
                return (int)annotations.GetType().GetProperty("Count")!.GetValue(annotations)!;
            });
        }
        structure.Carry(source, pages, TestContext.Current.CancellationToken);
        Assert.Equal(budget / 2, Recorded());
        // Repeated carries must not grow the record after the first failed reservation.
        structure.Carry(source, pages, TestContext.Current.CancellationToken);
        Assert.Equal(budget / 2, Recorded());
        Assert.Equal(later, A(output.Pages[1].Elements["/Annots"]).Elements.Count);
    }

    [Fact]
    public void Stored_bytes_include_each_distinct_embedded_related_and_resource_stream_once()
    {
        var input = Source(d =>
        {
            var specification = Specification(d, "F");
            var ef = D(specification.Elements["/EF"]);
            D(ef.Elements["/F"]).Elements["/StreamRole"] = new PdfName("/F");
            var unicode = Object(d);
            unicode.CreateStream("UU"u8.ToArray());
            unicode.Elements["/StreamRole"] = new PdfName("/UF");
            ef.Elements["/UF"] = unicode.Reference!;
            specification.Elements["/UF"] = new PdfString("u.bin");
            var related = Object(d);
            related.CreateStream("RRR"u8.ToArray());
            related.Elements["/StreamRole"] = new PdfName("/RF");
            var resource = Object(d);
            resource.CreateStream("MMMM"u8.ToArray());
            resource.Elements["/StreamRole"] = new PdfName("/ResFork");
            var mac = new PdfDictionary(d);
            mac.Elements["/ResFork"] = resource.Reference!;
            var parameters = new PdfDictionary(d);
            parameters.Elements["/Mac"] = mac;
            parameters.Elements["/Size"] = new PdfLongInteger(long.MaxValue);
            D(ef.Elements["/F"]).Elements["/Params"] = parameters;
            var rf = new PdfDictionary(d);
            rf.Elements["/F"] = Items(d, new PdfString("related"), related.Reference!,
                new PdfString("again"), ef.Elements["/F"]!);
            specification.Elements["/RF"] = rf;
            Tree(d, new PdfString("a"), specification.Reference!, new PdfString("b"), Specification(d, "B").Reference!);
        });
        using (var source = PdfReader.Open(input, PdfDocumentOpenMode.Import))
        {
            var specification = At(source, 0);
            var ef = D(specification.Elements["/EF"]);
            var first = D(ef.Elements["/F"]);
            var rf = A(D(specification.Elements["/RF"]).Elements["/F"]);
            var resource = D(D(D(first.Elements["/Params"]).Elements["/Mac"]).Elements["/ResFork"]);
            var streams = new[] { first, D(ef.Elements["/UF"]), D(rf.Elements[1]), resource };
            Assert.Equal(4, streams.Distinct().Count());
            Assert.Equal([1, 2, 3, 4], streams.Select(stream => stream.Stream!.Value.Length));
            Assert.Same(first, D(rf.Elements[3]));
            Assert.Equal(10, streams.Sum(stream => stream.Stream!.Value.Length));
        }
        foreach (var exact in new[] { true, false })
        {
            var copies = 0;
            var limits = new PdfMergeStructure.Limits
            {
                EmbeddedFileBytes = exact ? 10 : 9,
                BeforeEmbeddedFileCopy = () => copies++,
            };
            using var result = PdfReader.Open(Merge([input], limits), PdfDocumentOpenMode.Import);
            Assert.Equal(exact ? ["a"] : new[] { "b" }, Keys(result));
            Assert.Equal(exact ? 20 : 6, copies);
            Assert.Single(result.Internals.GetAllObjects().OfType<PdfDictionary>(),
                dictionary => dictionary.Elements.GetName("/Type") == "/Filespec");
            AssertPayload(At(result, 0), exact ? "F" : "B");
            if (exact)
            {
                var specification = At(result, 0);
                Assert.Equal("UU"u8.ToArray(), Payload(specification, "/UF"));
                var rf = A(D(specification.Elements["/RF"]).Elements["/F"]);
                Assert.Equal("RRR"u8.ToArray(), D(rf.Elements[1]).Stream!.UnfilteredValue);
                var first = D(D(specification.Elements["/EF"]).Elements["/F"]);
                Assert.Same(first, D(rf.Elements[3]));
                var resource = D(D(D(first.Elements["/Params"]).Elements["/Mac"]).Elements["/ResFork"]);
                Assert.Equal("MMMM"u8.ToArray(), resource.Stream!.UnfilteredValue);
            }
            else
                Assert.DoesNotContain(result.Internals.GetAllObjects().OfType<PdfDictionary>(),
                    dictionary => dictionary.Elements.ContainsKey("/RF") || dictionary.Elements.ContainsKey("/ResFork"));
        }
    }

    [Fact]
    public void Compressed_stream_boundaries_use_stored_bytes_and_ignore_size_metadata()
    {
        var payload = new string('A', 4096);
        using var encoded = new MemoryStream();
        using (var compression = new System.IO.Compression.ZLibStream(encoded, System.IO.Compression.CompressionLevel.SmallestSize, true))
            compression.Write(Encoding.ASCII.GetBytes(payload));
        var stored = encoded.ToArray();
        Assert.True(stored.Length < payload.Length);
        var input = Source(d =>
        {
            var specification = Specification(d);
            var stream = D(D(specification.Elements["/EF"]).Elements["/F"]);
            stream.Stream!.Value = stored;
            stream.Elements["/Filter"] = new PdfName("/FlateDecode");
            var parameters = new PdfDictionary(d);
            parameters.Elements["/Size"] = new PdfLongInteger(long.MaxValue);
            stream.Elements["/Params"] = parameters;
            Tree(d, new PdfString("a"), specification.Reference!, new PdfString("b"), Specification(d, "B").Reference!);
        });
        using (var source = PdfReader.Open(input, PdfDocumentOpenMode.Import))
            Assert.Equal(stored.Length, D(D(At(source, 0).Elements["/EF"]).Elements["/F"]).Stream!.Value.Length);
        foreach (var exact in new[] { true, false })
        {
            var copies = 0;
            using var result = PdfReader.Open(Merge([input], new()
            {
                EmbeddedFileBytes = stored.Length - (exact ? 0 : 1),
                BeforeEmbeddedFileCopy = () => copies++,
            }), PdfDocumentOpenMode.Import);
            Assert.Equal(exact ? ["a"] : new[] { "b" }, Keys(result));
            AssertPayload(At(result, 0), exact ? payload : "B");
            Assert.Equal(exact ? 8 : 6, copies);
        }
    }

    [Theory]
    [InlineData("objects-dictionary", 4)]
    [InlineData("objects-array", 4)]
    [InlineData("objects-stream", 4)]
    [InlineData("objects-string", 4)]
    [InlineData("objects-zero-scalars", 4)]
    [InlineData("depth", 4)]
    [InlineData("depth-array", 4)]
    [InlineData("strings-raw", 48)]
    [InlineData("strings-unicode", 46)]
    [InlineData("strings-indirect", 43)]
    [InlineData("strings-indirect-unicode", 42)]
    [InlineData("strings-name", 40)]
    [InlineData("strings-name-escaped", 41)]
    [InlineData("strings-name-indirect", 46)]
    [InlineData("strings-type", 34)]
    [InlineData("strings-null", 36)]
    [InlineData("strings-null-indirect", 36)]
    [InlineData("strings-zero", 36)]
    [InlineData("strings-zero-indirect", 36)]
    [InlineData("strings-key", 37)]
    public void Graph_components_have_exact_boundaries_without_partial_copies(string kind, int boundary)
    {
        var input = Source(d =>
        {
            var specification = Specification(d, "A");
            switch (kind)
            {
                case "objects-dictionary":
                    var shared = Object(d);
                    shared.Elements["/Back"] = specification.Reference!;
                    specification.Elements["/X"] = shared.Reference!;
                    specification.Elements["/Y"] = shared.Reference!;
                    break;
                case "objects-array":
                    var array = Items(d, new PdfInteger(1), new PdfInteger(2));
                    d.Internals.AddObject(array);
                    array.Elements.Add(array.Reference!);
                    specification.Elements["/X"] = array.Reference!;
                    specification.Elements["/Y"] = array.Reference!;
                    break;
                case "objects-stream":
                    var stream = Object(d);
                    stream.CreateStream("ZZ"u8.ToArray());
                    specification.Elements["/X"] = stream.Reference!;
                    break;
                case "objects-string":
                    var text = new PdfStringObject("shared", PdfStringEncoding.RawEncoding);
                    d.Internals.AddObject(text);
                    specification.Elements["/X"] = Items(d, text.Reference!, text.Reference!);
                    break;
                case "depth":
                    var current = specification;
                    for (var i = 0; i < 3; i++)
                    {
                        var child = Object(d);
                        current.Elements["/X"] = child.Reference!;
                        current = child;
                    }
                    current.Elements["/Back"] = specification.Reference!;
                    break;
                case "depth-array":
                    specification.Elements["/X"] = Items(d, Items(d, Items(d, PdfNull.Value)));
                    break;
                case "strings-name": specification.Elements["/X"] = new PdfName("/abc"); break;
                case "strings-name-escaped": specification.Elements["/X"] = new PdfName("/a b#"); break;
                case "strings-name-indirect":
                    var name = new PdfNameObject(d, "/abc");
                    d.Internals.AddObject(name);
                    specification.Elements["/X"] = name.Reference!;
                    specification.Elements["/Y"] = name.Reference!;
                    break;
                case "strings-type": specification.Elements.Remove("/Type"); break;
                case "strings-null":
                    specification.Elements["/Ignored"] = PdfNull.Value;
                    specification.Elements["/X"] = Items(d, PdfNull.Value, PdfNull.Value);
                    break;
                case "strings-null-indirect":
                    var nothing = new PdfNullObject();
                    d.Internals.AddObject(nothing);
                    specification.Elements["/Ignored"] = nothing.Reference!;
                    specification.Elements["/X"] = Items(d, nothing.Reference!, nothing.Reference!);
                    break;
                case "strings-zero":
                    specification.Elements["/X"] = Items(d, PdfNull.Value, new PdfBoolean(true),
                        new PdfInteger(int.MaxValue), new PdfLongInteger(long.MaxValue), new PdfReal(1.25));
                    break;
                case "objects-zero-scalars":
                case "strings-zero-indirect":
                    PdfObject[] scalars = [new PdfNullObject(), new PdfBooleanObject(true), new PdfIntegerObject(int.MaxValue),
                        new PdfLongIntegerObject(long.MaxValue), new PdfRealObject(1.25)];
                    foreach (var scalar in scalars)
                        d.Internals.AddObject(scalar);
                    specification.Elements["/X"] = Items(d, scalars.Select(scalar => (PdfItem)scalar.Reference!).ToArray());
                    break;
                case "strings-key": break;
                default:
                    var unicode = kind.Contains("unicode", StringComparison.Ordinal);
                    var value = unicode ? "\uD55C" : "\0()\\\u00FF";
                    var encoding = unicode ? PdfStringEncoding.Unicode : PdfStringEncoding.RawEncoding;
                    if (kind.Contains("indirect", StringComparison.Ordinal))
                    {
                        var indirect = new PdfStringObject(value, encoding);
                        d.Internals.AddObject(indirect);
                        specification.Elements["/X"] = indirect.Reference!;
                        specification.Elements["/Y"] = indirect.Reference!;
                    }
                    else
                    {
                        specification.Elements["/X"] = new PdfString(value, encoding);
                        specification.Elements["/Y"] = new PdfString(value, encoding);
                    }
                    break;
            }
            var key = kind == "strings-key" ? new PdfString("\uD55C", PdfStringEncoding.Unicode) : new PdfString("a");
            Tree(d, key, specification.Reference!, new PdfString(""), Specification(d, "B").Reference!);
        });
        if (kind == "strings-null")
        {
            using var source = PdfReader.Open(input, PdfDocumentOpenMode.Import);
            Assert.IsType<PdfNull>(At(source, 0).Elements["/Ignored"]);
            Assert.All(A(At(source, 0).Elements["/X"]).Elements, item => Assert.IsType<PdfNull>(item));
        }
        if (kind == "strings-null-indirect")
        {
            using var source = PdfReader.Open(input, PdfDocumentOpenMode.Import);
            Assert.IsType<PdfNullObject>(Assert.IsType<PdfReference>(At(source, 0).Elements["/Ignored"]).Value);
            Assert.All(A(At(source, 0).Elements["/X"]).Elements,
                item => Assert.IsType<PdfNullObject>(Assert.IsType<PdfReference>(item).Value));
        }
        // The base graph is (3 objects, depth 3, 33 string bytes). X/Y keys cost 2 each;
        // raw scalar data costs 5, Unicode data 2 BOM + 2, and shared indirect data is counted once.
        foreach (var exact in new[] { true, false })
        {
            var value = boundary - (exact ? 0 : 1);
            var limits = kind.StartsWith("objects-", StringComparison.Ordinal)
                ? new PdfMergeStructure.Limits { EmbeddedFileObjects = value }
                : kind.StartsWith("depth", StringComparison.Ordinal) ? new() { EmbeddedFileDepth = value }
                : new() { EmbeddedFileStringBytes = value };
            var copies = 0;
            limits = limits with { BeforeEmbeddedFileCopy = () => copies++ };
            using var result = PdfReader.Open(Merge([input], limits), PdfDocumentOpenMode.Import);
            Assert.Equal(exact ? kind.StartsWith("depth", StringComparison.Ordinal) ? ["", "a"] :
                [kind == "strings-key" ? "\uD55C" : "a"] : new[] { "" }, Keys(result));
            AssertPayload(At(result, exact && kind.StartsWith("depth", StringComparison.Ordinal) ? 1 : 0), exact ? "A" : "B");
            if (!exact)
                Assert.Equal(6, copies);
            if (exact && kind == "strings-type")
                Assert.Equal("/Filespec", At(result, 0).Elements.GetName("/Type"));
        }
    }

    [Theory]
    [InlineData("names", 12)]
    [InlineData("kids", 13)]
    [InlineData("array", 16)]
    [InlineData("alias", 14)]
    [InlineData("odd", 25)]
    [InlineData("rejected", 15)]
    [InlineData("roles", 31)]
    public void Work_components_reserve_each_slot_and_do_not_refund_rejections(string kind, int boundary)
    {
        var first = Source(d =>
        {
            var specification = Specification(d, "A");
            if (kind == "array")
                specification.Elements["/X"] = Items(d, new PdfInteger(1), new PdfInteger(2), new PdfInteger(3));
            if (kind == "roles")
            {
                var ef = D(specification.Elements["/EF"]);
                ef.Elements["/UF"] = ef.Elements["/F"];
                specification.Elements["/UF"] = new PdfString("u.bin");
                var stream = D(ef.Elements["/F"]);
                stream.Elements["/Type"] = new PdfName("/EmbeddedFile");
                stream.Elements["/Filter"] = Items(d);
                var related = new PdfDictionary(d);
                related.Elements["/F"] = Items(d, new PdfString("related"), ef.Elements["/F"]!);
                specification.Elements["/RF"] = related;
                specification.Elements["/CI"] = new PdfDictionary(d);
            }
            if (kind == "rejected")
            {
                var bad = Specification(d, "bad");
                bad.Elements["/Type"] = new PdfName("/Other");
                Tree(d, new PdfString("bad"), bad.Reference!, new PdfString("a"), specification.Reference!);
            }
            else if (kind == "alias")
                Tree(d, new PdfString("a"), specification.Reference!, new PdfString("b"), specification.Reference!);
            else if (kind == "odd")
                Tree(d, new PdfString("a"), specification.Reference!, new PdfString("unpaired"));
            else
                Tree(d, new PdfString("a"), specification.Reference!);
            if (kind == "kids")
            {
                var names = D(d.Internals.Catalog.Elements["/Names"]);
                var leaf = D(names.Elements["/EmbeddedFiles"]);
                d.Internals.AddObject(leaf);
                var root = new PdfDictionary(d);
                root.Elements["/Kids"] = Items(d, leaf.Reference!);
                names.Elements["/EmbeddedFiles"] = root;
            }
        });
        var inputs = kind == "odd"
            ? new[] { first, Source(d => Tree(d, new PdfString("b"), Specification(d, "A").Reference!)) }
            : new[] { first };
        // Base: 2 name slots + 5 role/property reads + 5 dictionary entries = 12.
        // Kids adds 1; X plus 3 generic array slots adds 4; alias adds 2;
        // an odd trailing slot adds 1 before the next source's 12; invalid Type consumes 2+1.
        // With RF/CI/UF and embedded Type/Filter: 13 property reads + 16 DFS slots + 2 name slots.
        foreach (var exact in new[] { true, false })
        {
            var copies = 0;
            using var result = PdfReader.Open(Merge(inputs, new()
            {
                EmbeddedFileItems = boundary - (exact ? 0 : 1),
                BeforeEmbeddedFileCopy = () => copies++,
            }), PdfDocumentOpenMode.Import);
            if (!exact && kind is not ("alias" or "odd"))
            {
                Assert.Null(result.Internals.Catalog.Elements["/Names"]);
                Assert.Equal(0, copies);
            }
            else
            {
                Assert.Equal(exact && kind is "alias" or "odd" ? ["a", "b"] : new[] { "a" }, Keys(result));
                AssertPayload(At(result, 0), "A");
                if (!exact)
                    Assert.Equal(6, copies);
            }
        }
    }

    [Theory]
    [InlineData("objects", 3)]
    [InlineData("strings", 34)]
    [InlineData("bytes", 1)]
    [InlineData("items", 14)]
    public void Imported_annotations_still_pay_graph_costs_and_both_file_specification_slots(string kind, int boundary)
    {
        var input = Source(d =>
        {
            var specification = Specification(d, "A");
            Annotation(d, specification);
            Tree(d, new PdfString("a"), specification.Reference!);
        });
        foreach (var exact in new[] { true, false })
        {
            var value = boundary - (exact ? 0 : 1);
            var limits = kind switch
            {
                "objects" => new PdfMergeStructure.Limits { EmbeddedFileObjects = value },
                "strings" => new() { EmbeddedFileStringBytes = value },
                "bytes" => new() { EmbeddedFileBytes = value },
                _ => new() { EmbeddedFileItems = value },
            };
            using var result = PdfReader.Open(Merge([input], limits), PdfDocumentOpenMode.Import);
            if (exact)
            {
                Assert.Equal(["a"], Keys(result));
                AssertPayload(At(result, 0), "A");
            }
            else
                Assert.Null(result.Internals.Catalog.Elements["/Names"]);
            var annotation = D(A(result.Pages[0].Elements["/Annots"]).Elements[0]);
            AssertPayload(D(annotation.Elements["/FS"]), "A");
        }
    }

    [Fact]
    public void File_count_charges_aliases_but_not_invalid_or_duplicate_pairs()
    {
        var first = Source(d =>
        {
            var bad = Specification(d, "bad");
            bad.Elements["/Type"] = new PdfName("/Other");
            var good = Specification(d, "A");
            var repeated = new PdfStringObject("a", PdfStringEncoding.RawEncoding);
            d.Internals.AddObject(repeated);
            Tree(d, new PdfString("bad"), bad.Reference!, new PdfString("a"), good.Reference!,
                new PdfString("a"), Specification(d, "duplicate").Reference!,
                repeated.Reference!, good.Reference!, repeated.Reference!, good.Reference!, new PdfString("b"), good.Reference!);
        });
        var second = Source(d => Tree(d, new PdfString("c"), Specification(d, "C").Reference!));
        foreach (var exact in new[] { true, false })
        {
            using var result = PdfReader.Open(Merge([first, second], new() { EmbeddedFiles = exact ? 3 : 2 }), PdfDocumentOpenMode.Import);
            Assert.Equal(exact ? ["a", "b", "c"] : new[] { "a", "b" }, Keys(result));
            Assert.Same(At(result, 0), At(result, 1));
            AssertPayload(At(result, 0), "A");
            if (exact)
                AssertPayload(At(result, 2), "C");
        }
    }

    [Theory]
    [InlineData("objects", 6)]
    [InlineData("strings", 70)]
    [InlineData("bytes", 2)]
    public void Graph_totals_accumulate_across_sources(string kind, int boundary)
    {
        var inputs = new[]
        {
            Source(d => Tree(d, new PdfString("a"), Specification(d, "A").Reference!)),
            Source(d => Tree(d, new PdfString("a"), Specification(d, "B").Reference!)),
        };
        // Each source costs (3 objects, 33 graph strings, 1 stored byte).
        // The two final keys cost 1 and 3 bytes, making the string total 70.
        foreach (var exact in new[] { true, false })
        {
            var value = boundary - (exact ? 0 : 1);
            var limits = kind switch
            {
                "objects" => new PdfMergeStructure.Limits { EmbeddedFileObjects = value },
                "strings" => new() { EmbeddedFileStringBytes = value },
                _ => new() { EmbeddedFileBytes = value },
            };
            var copies = 0;
            limits = limits with { BeforeEmbeddedFileCopy = () => copies++ };
            using var result = PdfReader.Open(Merge(inputs, limits), PdfDocumentOpenMode.Import);
            Assert.Equal(exact ? ["a", "a-2"] : new[] { "a" }, Keys(result));
            Assert.Equal(exact ? 12 : 6, copies);
            Assert.Equal(4, result.PageCount);
            AssertPayload(At(result, 0), "A");
            if (exact)
                AssertPayload(At(result, 1), "B");
        }
    }

    [Fact]
    public void Every_registered_suffix_pays_its_full_final_key_length()
    {
        var inputs = Enumerable.Range(0, 3).Select(i =>
            Source(d => Tree(d, new PdfString("a"), Specification(d, i.ToString()).Reference!))).ToArray();
        // First graph/key: 33+1. Each later graph/suffix: 33+3. Total 106.
        foreach (var exact in new[] { true, false })
        {
            using var result = PdfReader.Open(Merge(inputs, new() { EmbeddedFileStringBytes = exact ? 106 : 105 }), PdfDocumentOpenMode.Import);
            Assert.Equal(exact ? ["a", "a-2", "a-3"] : new[] { "a", "a-2" }, Keys(result));
            for (var i = 0; i < (exact ? 3 : 2); i++)
                AssertPayload(At(result, i), i.ToString());
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Attachment_tree_limits_count_distinct_nodes_and_depth_per_source(bool nodes)
    {
        var first = Source(d =>
        {
            var specification = Specification(d, "A");
            Tree(d, new PdfString("a"), specification.Reference!);
            var names = D(d.Internals.Catalog.Elements["/Names"]);
            var firstLeaf = D(names.Elements["/EmbeddedFiles"]);
            d.Internals.AddObject(firstLeaf);
            var secondLeaf = Object(d);
            secondLeaf.Elements["/Names"] = Items(d, new PdfString("b"), specification.Reference!);
            var root = new PdfDictionary(d);
            root.Elements["/Kids"] = Items(d, firstLeaf.Reference!, firstLeaf.Reference!, secondLeaf.Reference!);
            names.Elements["/EmbeddedFiles"] = root;
            Destinations(d, 0);
        });
        var second = Source(d => Tree(d, new PdfString("c"), Specification(d, "C").Reference!));
        foreach (var exact in new[] { true, false })
        {
            var limits = nodes
                ? new PdfMergeStructure.Limits { NameTreeNodes = exact ? 3 : 2 }
                : new() { NameTreeDepth = exact ? 2 : 1 };
            using var result = PdfReader.Open(Merge([first, second], limits), PdfDocumentOpenMode.Import);
            Assert.Equal(exact ? ["a", "b", "c"] : nodes ? ["a", "c"] : new[] { "c" }, Keys(result));
            AssertPayload(At(result, 0), exact || nodes ? "A" : "C");
            Assert.IsType<PdfDictionary>(D(result.Internals.Catalog.Elements["/Names"]).Elements["/Dests"]);
        }
    }

    [Theory]
    [InlineData("attachment-files")]
    [InlineData("attachment-objects")]
    [InlineData("attachment-depth")]
    [InlineData("attachment-items")]
    [InlineData("attachment-strings")]
    [InlineData("attachment-bytes")]
    public void Each_attachment_limit_cuts_exactly_at_its_value(string kind)
    {
        var input = Source(d => Tree(d, new PdfString("a"), Specification(d, "x").Reference!));
        foreach (var exact in new[] { true, false })
        {
            var n = exact ? 0 : 1;
            var limits = kind switch
            {
                "attachment-files" => new PdfMergeStructure.Limits { EmbeddedFiles = 1 - n },
                "attachment-objects" => new() { EmbeddedFileObjects = 3 - n },
                "attachment-depth" => new() { EmbeddedFileDepth = 3 - n },
                "attachment-items" => new() { EmbeddedFileItems = 12 - n },
                "attachment-strings" => new() { EmbeddedFileStringBytes = 34 - n },
                "attachment-bytes" => new() { EmbeddedFileBytes = 1 - n },
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            };
            using var result = PdfReader.Open(Merge([input], limits), PdfDocumentOpenMode.Import);
            Assert.Equal(exact, V(result.Internals.Catalog.Elements["/Names"]) is PdfDictionary);
            if (exact)
            {
                Assert.Equal(["a"], Keys(result));
                AssertPayload(At(result, 0), "x");
            }
            Assert.Equal(2, result.PageCount);
        }
    }

    [Theory]
    [InlineData("objects")]
    [InlineData("bytes")]
    public void An_over_budget_pair_leaves_room_for_later_pairs_and_sources(string budget)
    {
        var input = Source(d =>
        {
            var normal = Specification(d, "A");
            var rejected = Specification(d, "BAD");
            rejected.Elements["/RejectedMarker"] = new PdfString("rejected");
            if (budget == "objects")
                rejected.Elements["/Graph"] = Items(d, Enumerable.Range(0, 4).Select(_ =>
                {
                    var entry = Object(d);
                    entry.Elements["/RejectedMarker"] = new PdfString("rejected child");
                    return (PdfItem)entry.Reference!;
                }).ToArray());
            Tree(d, new PdfString("a"), normal.Reference!, new PdfString("b"), rejected.Reference!,
                new PdfString("b"), Specification(d, "B").Reference!);
        });
        var later = Source(d => Tree(d, new PdfString("c"), Specification(d, "C").Reference!));
        foreach (var path in new[] { input, later })
        {
            using var source = PdfReader.Open(path, PdfDocumentOpenMode.Import);
            Assert.Equal(2, source.PageCount);
        }
        // Three good graphs cost 3 objects and 1 byte each. After the first, the
        // rejected graph costs 8 objects or 3 bytes: individually valid, but over the remaining budget.
        var limits = budget == "objects"
            ? new PdfMergeStructure.Limits { EmbeddedFileObjects = 9 }
            : new PdfMergeStructure.Limits { EmbeddedFileBytes = 3 };
        var copies = 0;
        limits = limits with { BeforeEmbeddedFileCopy = () => copies++ };
        using var result = PdfReader.Open(Merge([input, later], limits), PdfDocumentOpenMode.Import);
        Assert.Equal(["a", "b", "c"], Keys(result));
        for (var i = 0; i < 3; i++)
            AssertPayload(At(result, i), new[] { "A", "B", "C" }[i]);
        Assert.Equal(4, result.PageCount);
        // Each accepted graph creates and fills three objects; the rejected graph copies nothing.
        Assert.Equal(18, copies);
        Assert.DoesNotContain(result.Internals.GetAllObjects().OfType<PdfDictionary>(),
            dictionary => dictionary.Elements.ContainsKey("/RejectedMarker") ||
                dictionary.Stream is { } stream && stream.UnfilteredValue.AsSpan().SequenceEqual("BAD"u8));
        Assert.Equal(3, result.Internals.GetAllObjects().OfType<PdfDictionary>()
            .Count(dictionary => dictionary.Elements.GetName("/Type") == "/Filespec"));
    }

    [Theory]
    [InlineData("Filter", false)]
    [InlineData("Filter", true)]
    [InlineData("RF", false)]
    [InlineData("RF", true)]
    public void Shared_role_arrays_charge_generic_slots_and_only_the_first_role_visit(string role, bool metadataFirst)
    {
        const int length = 4;
        var input = Source(d =>
        {
            var specification = Specification(d, "x");
            var shared = new PdfArray(d);
            d.Internals.AddObject(shared);
            if (role == "Filter")
            {
                for (var i = 0; i < length; i++)
                    shared.Elements.Add(new PdfName("/FlateDecode"));
                var streams = Enumerable.Range(0, 2).Select(_ =>
                {
                    var stream = Object(d);
                    stream.CreateStream([0]);
                    stream.Elements["/Filter"] = shared.Reference!;
                    return stream.Reference!;
                }).ToArray();
                specification.Elements["/Graph"] = metadataFirst
                    ? Items(d, shared.Reference!, streams[0], streams[1])
                    : Items(d, streams[0], shared.Reference!, streams[1]);
                Tree(d, new PdfString("a"), specification.Reference!);
                return;
            }
            var ef = D(specification.Elements["/EF"]);
            ef.Elements["/UF"] = ef.Elements["/F"];
            specification.Elements["/UF"] = new PdfString("p.bin");
            for (var i = 0; i < length; i += 2)
            {
                shared.Elements.Add(new PdfString("r"));
                shared.Elements.Add(ef.Elements["/F"]!);
            }
            specification.Elements["/Graph"] = shared.Reference!;
            PdfDictionary Related()
            {
                var related = Specification(d, "unused");
                related.Elements["/UF"] = new PdfString("p.bin");
                related.Elements["/EF"] = ef;
                var rf = new PdfDictionary(d);
                rf.Elements["/F"] = shared.Reference!;
                rf.Elements["/UF"] = shared.Reference!;
                related.Elements["/RF"] = rf;
                return related;
            }
            var first = Related();
            var last = Related();
            // RF is a root role, so a separate metadata root controls which visit happens first.
            Tree(d, new PdfString(metadataFirst ? "metadata" : "related"),
                metadataFirst ? specification.Reference! : first.Reference!,
                new PdfString(metadataFirst ? "related" : "metadata"),
                metadataFirst ? first.Reference! : specification.Reference!,
                new PdfString("again"), last.Reference!);
        });
        // Filter: 22 fixed reads + n generic + n role. RF: 61 fixed reads +
        // three roots' n generic reads + one n role read; all later role visits cost zero.
        var boundary = role == "Filter" ? 22 + 2 * length : 61 + 4 * length;
        foreach (var exact in new[] { true, false })
        {
            var roles = 0;
            var limits = new PdfMergeStructure.Limits
            {
                EmbeddedFileItems = boundary - (exact ? 0 : 1),
                BeforeEmbeddedFileRoleItem = current =>
                {
                    Assert.Equal(role, current);
                    Assert.True(++roles <= length);
                },
            };
            using var result = PdfReader.Open(Merge([input], limits), PdfDocumentOpenMode.Import);
            Assert.Equal(length, roles);
            Assert.Equal(2, result.PageCount);
            if (role == "Filter" && !exact)
                Assert.Null(result.Internals.Catalog.Elements["/Names"]);
            else
            {
                Assert.Equal(role == "Filter" ? ["a"] : exact ? ["again", "metadata", "related"] : new[] { "metadata", "related" },
                    Keys(result));
                AssertPayload(At(result, 0), "x");
            }
        }
    }

    [Theory]
    [InlineData("objects", 20)]
    [InlineData("strings", 500)]
    [InlineData("bytes", 3)]
    [InlineData("files", 5)]
    public void Overlapping_specifications_use_fixed_costs_and_aliases_only_pay_for_keys(string budget, int boundary)
    {
        var input = Source(d =>
        {
            var g = Specification(d, "x");
            var data = Enumerable.Range(0, 8).Select(_ => Object(d)).ToArray();
            foreach (var entry in data)
                entry.Elements["/Data"] = new PdfString(new string('x', 32), PdfStringEncoding.RawEncoding);
            g.Elements["/Graph"] = Items(d, data.Select(entry => (PdfItem)entry.Reference!).ToArray());
            var small = data.Take(2).Select(entry =>
            {
                var spec = Specification(d, "unused");
                spec.Elements["/EF"] = g.Elements["/EF"];
                spec.Elements["/Share"] = entry.Reference!;
                return spec;
            }).ToArray();
            var key = new PdfStringObject(new string('k', 256), PdfStringEncoding.RawEncoding);
            d.Internals.AddObject(key);
            Tree(d, key.Reference!, g.Reference!, new PdfString("s0001"), small[0].Reference!,
                key.Reference!, g.Reference!, new PdfString("s0002"), small[1].Reference!,
                key.Reference!, g.Reference!, new PdfString("g"), g.Reference!, new PdfString("h"), g.Reference!,
                new PdfString("a"), small[0].Reference!);
        });
        foreach (var exact in new[] { true, false })
        {
            var limits = new PdfMergeStructure.Limits { EmbeddedFileStringBytes = 590 };
            var value = boundary - (exact ? 0 : 1);
            limits = budget switch
            {
                "objects" => limits with { EmbeddedFileObjects = value },
                "strings" => limits with { EmbeddedFileStringBytes = value },
                "bytes" => limits with { EmbeddedFileBytes = value },
                _ => limits with { EmbeddedFiles = value },
            };
            var costItems = 0;
            limits = limits with { BeforeEmbeddedFileCostItem = () => costItems++ };
            using var result = PdfReader.Open(Merge([input], limits), PdfDocumentOpenMode.Import);
            Assert.Equal(20, costItems);
            Assert.DoesNotContain(new string('k', 256), Keys(result));
            if (exact)
            {
                Assert.Equal(["a", "g", "h", "s0001", "s0002"], Keys(result));
                Assert.Same(At(result, 1), At(result, 2));
                var graph = A(At(result, 1).Elements["/Graph"]);
                Assert.Same(D(graph.Elements[0]), D(At(result, 3).Elements["/Share"]));
                Assert.Same(D(graph.Elements[1]), D(At(result, 4).Elements["/Share"]));
            }
            else
                Assert.Equal(budget is "objects" or "bytes"
                    ? ["a", "s0001", "s0002"]
                    : new[] { "g", "h", "s0001", "s0002" }, Keys(result));
            Assert.Single(result.Internals.GetAllObjects().OfType<PdfDictionary>(), dictionary =>
                dictionary.Stream is { } stream && stream.UnfilteredValue.AsSpan().SequenceEqual("x"u8));
        }
    }

    [Theory]
    [InlineData("objects", 7)]
    [InlineData("strings", 101)]
    [InlineData("bytes", 2)]
    public void A_root_copied_as_metadata_is_charged_on_its_first_acceptance(string budget, int boundary)
    {
        var input = Source(d =>
        {
            var g = Specification(d, "x");
            var parent = Specification(d, "unused");
            parent.Elements["/EF"] = g.Elements["/EF"];
            parent.Elements["/Metadata"] = g.Reference!;
            Tree(d, new PdfString(""), parent.Reference!, new PdfString("g"), g.Reference!, new PdfString("h"), g.Reference!);
        });
        foreach (var exact in new[] { true, false })
        {
            var value = boundary - (exact ? 0 : 1);
            var limits = budget switch
            {
                "objects" => new PdfMergeStructure.Limits { EmbeddedFileObjects = value },
                "strings" => new() { EmbeddedFileStringBytes = value },
                _ => new() { EmbeddedFileBytes = value },
            };
            using var result = PdfReader.Open(Merge([input], limits), PdfDocumentOpenMode.Import);
            Assert.Equal(exact ? ["", "g", "h"] : budget == "strings" ? ["", "g"] : new[] { "" }, Keys(result));
            if (exact)
            {
                Assert.Same(D(At(result, 0).Elements["/Metadata"]), At(result, 1));
                Assert.Same(At(result, 1), At(result, 2));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_rejected_long_key_does_not_reserve_the_first_free_suffix_or_the_specification(bool unicode)
    {
        PdfString Key() => new("a", unicode ? PdfStringEncoding.Unicode : PdfStringEncoding.RawEncoding);
        var first = Source(d => Tree(d, Key(), Specification(d, "x").Reference!));
        var second = Source(d =>
        {
            var large = Specification(d, "x");
            large.Elements["/X"] = new PdfString("");
            Tree(d, Key(), large.Reference!, Key(), Specification(d, "y").Reference!);
        });
        var items = 0;
        var costs = 0;
        var limits = new PdfMergeStructure.Limits
        {
            // Raw: 34 + 36. UTF-16: 37 + 41. The 35-byte graph fits with the raw key, but not its suffix.
            EmbeddedFileStringBytes = unicode ? 78 : 70,
            BeforeEmbeddedFileItem = () => items++,
            BeforeEmbeddedFileCostItem = () => costs++,
        };
        using var result = PdfReader.Open(Merge([first, second], limits), PdfDocumentOpenMode.Import);
        Assert.Equal(["a", "a-2"], Keys(result));
        AssertPayload(At(result, 1), "y");
        // Three three-object graphs leave two item hooks for suffix checks, including the rejected candidate.
        Assert.Equal(9, costs);
        Assert.Equal(2, items - costs);
    }

    [Theory]
    [InlineData("type")]
    [InlineData("ef")]
    [InlineData("filename")]
    [InlineData("ef-value")]
    [InlineData("rf")]
    [InlineData("rf-odd")]
    [InlineData("rf-name")]
    [InlineData("rf-stream")]
    [InlineData("ci")]
    [InlineData("page")]
    [InlineData("pages")]
    [InlineData("catalog")]
    [InlineData("external-specification")]
    [InlineData("crypt")]
    [InlineData("crypt-array")]
    [InlineData("crypt-indirect")]
    [InlineData("filter-number")]
    [InlineData("embedded-type")]
    public void Invalid_graphs_drop_only_the_bad_pair_and_leave_pages_and_annotations(string kind)
    {
        var input = Source(d =>
        {
            var bad = Specification(d, "bad");
            var ef = D(bad.Elements["/EF"]);
            var stream = D(ef.Elements["/F"]);
            switch (kind)
            {
                case "type": bad.Elements["/Type"] = new PdfName("/Other"); break;
                case "ef": bad.Elements["/EF"] = new PdfInteger(3); break;
                case "filename": bad.Elements["/F"] = new PdfInteger(3); break;
                case "ef-value":
                    bad.Elements["/UF"] = new PdfString("u.bin");
                    ef.Elements["/UF"] = new PdfInteger(3);
                    break;
                case "rf": bad.Elements["/RF"] = new PdfInteger(3); break;
                case "ci": bad.Elements["/CI"] = Items(d); break;
                case "page":
                case "pages":
                case "catalog":
                    var forbidden = Object(d);
                    forbidden.Elements["/Type"] = new PdfName("/" + char.ToUpperInvariant(kind[0]) + kind[1..]);
                    bad.Elements["/Test"] = forbidden.Reference!;
                    break;
                case "external-specification":
                    bad.Elements.Remove("/EF");
                    bad.Elements["/F"] = new PdfString("outside.bin");
                    break;
                case "crypt": stream.Elements["/Filter"] = new PdfName("/Crypt"); break;
                case "crypt-array": stream.Elements["/Filter"] = Items(d, new PdfName("/Crypt")); break;
                case "crypt-indirect":
                    var filter = new PdfNameObject(d, "/Crypt");
                    d.Internals.AddObject(filter);
                    stream.Elements["/Filter"] = filter.Reference!;
                    break;
                case "filter-number": stream.Elements["/Filter"] = new PdfInteger(3); break;
                case "embedded-type": stream.Elements["/Type"] = new PdfName("/Other"); break;
                default:
                    var rf = new PdfDictionary(d);
                    rf.Elements["/F"] = kind switch
                    {
                        "rf-odd" => Items(d, new PdfString("one")),
                        "rf-name" => Items(d, new PdfInteger(1), stream.Reference!),
                        _ => Items(d, new PdfString("one"), new PdfInteger(1)),
                    };
                    bad.Elements["/RF"] = rf;
                    break;
            }
            var good = Specification(d, "good");
            Tree(d, new PdfString("bad"), bad.Reference!, new PdfString("good"), good.Reference!);
            Annotation(d, good);
        });
        if (kind == "ef-value")
        {
            using var source = PdfReader.Open(input, PdfDocumentOpenMode.Import);
            var bad = At(source, 0);
            Assert.Equal("u.bin", S(bad.Elements["/UF"]));
            Assert.Equal(3, Assert.IsType<PdfInteger>(D(bad.Elements["/EF"]).Elements["/UF"]).Value);
        }
        foreach (var rebuild in new[] { false, true })
        {
            using var result = PdfReader.Open(rebuild ? Save([new(input, 1), new(input, 0)]) : Merge([input]), PdfDocumentOpenMode.Import);
            Assert.Equal(["good"], Keys(result));
            AssertPayload(At(result, 0), "good");
            Assert.Equal(2, result.PageCount);
            var annotation = D(A(result.Pages[rebuild ? 1 : 0].Elements["/Annots"]).Elements[0]);
            AssertPayload(D(annotation.Elements["/FS"]), "good");
        }
    }

    [Theory]
    [InlineData("names")]
    [InlineData("root")]
    [InlineData("null")]
    [InlineData("indirect-null")]
    [InlineData("keys")]
    [InlineData("odd")]
    public void Broken_name_tree_slots_do_not_create_empty_attachment_trees(string kind)
    {
        var input = Source(d =>
        {
            var good = Specification(d);
            Tree(d, new PdfString("good"), good.Reference!);
            var names = D(d.Internals.Catalog.Elements["/Names"]);
            switch (kind)
            {
                case "names": d.Internals.Catalog.Elements["/Names"] = new PdfInteger(1); break;
                case "root": names.Elements["/EmbeddedFiles"] = new PdfInteger(1); break;
                case "null": names.Elements["/EmbeddedFiles"] = PdfNull.Value; break;
                case "indirect-null":
                    var value = new PdfNullObject();
                    d.Internals.AddObject(value);
                    names.Elements["/EmbeddedFiles"] = value.Reference!;
                    break;
                case "keys": Tree(d, PdfNull.Value, good.Reference!, new PdfInteger(1), good.Reference!, new PdfName("/bad"), good.Reference!); break;
                case "odd": Tree(d, new PdfString("unpaired")); break;
            }
        });
        using var result = PdfReader.Open(Merge([input]), PdfDocumentOpenMode.Import);
        Assert.Null(result.Internals.Catalog.Elements["/Names"]);
        Assert.Equal(2, result.PageCount);
    }

    private string RawRealSource(bool indirect, bool negative)
    {
        var number = (negative ? "-" : "") + new string('9', 400) + ".0";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Names [(bad) 5 0 R (good) 6 0 R] >> >> >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 300] /Annots [8 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 300] >>",
            "<< /Type /Filespec /F (p.bin) /EF << /F 7 0 R >> /Test " + (indirect ? "9 0 R" : number) + " >>",
            "<< /Type /Filespec /F (p.bin) /EF << /F 7 0 R >> >>",
            "<< /Length 4 >>\nstream\ngood\nendstream",
            "<< /Type /Annot /Subtype /FileAttachment /Rect [0 0 20 20] /FS 6 0 R >>",
            indirect ? number : "null",
        };
        var content = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int> { 0 };
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(content.ToString()));
            content.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = Encoding.ASCII.GetByteCount(content.ToString());
        content.Append($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1))
            content.Append(offset.ToString("D10", System.Globalization.CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        content.Append($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        var path = Path.Combine(fx.NewFolder(), "nonfinite.pdf");
        File.WriteAllText(path, content.ToString(), Encoding.ASCII);
        using var opened = PdfReader.Open(path, PdfDocumentOpenMode.Import);
        var value = At(opened, 0).Elements["/Test"];
        var actual = indirect
            ? Assert.IsType<PdfRealObject>(Assert.IsType<PdfReference>(value).Value).Value
            : Assert.IsType<PdfReal>(value).Value;
        Assert.False(double.IsFinite(actual));
        return path;
    }

    private static void AssertFiniteRecovery(PdfDocument result, bool rebuild)
    {
        Assert.Equal(["good"], Keys(result));
        AssertPayload(At(result, 0), "good");
        Assert.Equal(rebuild ? [200d, 100d] : new[] { 100d, 200d },
            result.Pages.Cast<PdfPage>().Select(page => page.Width.Point));
        var annotation = D(A(result.Pages[rebuild ? 1 : 0].Elements["/Annots"]).Elements[0]);
        AssertPayload(D(annotation.Elements["/FS"]), "good");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Merge_drops_attachments_with_non_finite_reals(bool indirect, bool negative)
    {
        var input = RawRealSource(indirect, negative);
        using var result = PdfReader.Open(Merge([input]), PdfDocumentOpenMode.Import);
        AssertFiniteRecovery(result, false);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Rebuild_drops_attachments_with_non_finite_reals(bool indirect, bool negative)
    {
        var input = RawRealSource(indirect, negative);
        using var result = PdfReader.Open(Save([new(input, 1), new(input, 0)]), PdfDocumentOpenMode.Import);
        AssertFiniteRecovery(result, true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Non_finite_object_values_are_rejected_before_copying(bool indirect)
    {
        var input = Source(d => Tree(d, new PdfString("bad"), Specification(d).Reference!));
        var path = Path.Combine(fx.NewFolder(), "nan.pdf");
        using (var output = new PdfDocument())
        {
            using (var source = PdfReader.Open(input, PdfDocumentOpenMode.Import))
            {
                if (indirect)
                {
                    var number = new PdfRealObject(double.NaN);
                    source.Internals.AddObject(number);
                    At(source, 0).Elements["/Test"] = number.Reference!;
                }
                else
                    At(source, 0).Elements["/Test"] = new PdfReal(double.NaN);
                output.AddPage(source.Pages[0]);
                var structure = new PdfMergeStructure(output, new());
                structure.Attachments(source, TestContext.Current.CancellationToken);
                structure.Write(TestContext.Current.CancellationToken);
            }
            output.Save(path);
        }
        using var result = PdfReader.Open(path, PdfDocumentOpenMode.Import);
        Assert.Null(result.Internals.Catalog.Elements["/Names"]);
        Assert.Single(result.Pages);
    }

    [Fact]
    public void Literal_object_values_are_rejected_before_copying()
    {
        var input = Source(d =>
        {
            var bad = Specification(d, "bad");
            var good = Specification(d, "good");
            Tree(d, new PdfString("bad"), bad.Reference!, new PdfString("good"), good.Reference!);
            Annotation(d, good);
        });
        using var source = PdfReader.Open(input, PdfDocumentOpenMode.Import);
        At(source, 0).Elements["/Test"] = new PdfLiteral("arbitrary syntax");
        using var output = new PdfDocument();
        foreach (var page in source.Pages)
            output.AddPage(page);
        var structure = new PdfMergeStructure(output, new());
        structure.Attachments(source, TestContext.Current.CancellationToken);
        structure.Write(TestContext.Current.CancellationToken);
        Assert.Equal(["good"], Keys(output));
        AssertPayload(At(output, 0), "good");
        Assert.Equal(2, output.PageCount);
        var annotation = D(A(output.Pages[0].Elements["/Annots"]).Elements[0]);
        AssertPayload(D(annotation.Elements["/FS"]), "good");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void General_metadata_visits_do_not_bypass_filter_roles(bool decodeParameters)
    {
        var input = Source(d =>
        {
            var bad = Specification(d, "bad");
            var filter = Items(d, new PdfName("/Crypt"));
            d.Internals.AddObject(filter);
            var stream = Object(d);
            stream.CreateStream("opaque"u8.ToArray());
            stream.Elements["/Filter"] = filter.Reference!;
            if (decodeParameters)
            {
                var first = Object(d);
                first.CreateStream("opaque"u8.ToArray());
                first.Elements["/DecodeParms"] = filter.Reference!;
                bad.Elements["/Graph"] = Items(d, first.Reference!, stream.Reference!);
            }
            else
                bad.Elements["/Graph"] = Items(d, filter.Reference!, stream.Reference!);
            Tree(d, new PdfString("bad"), bad.Reference!, new PdfString("good"), Specification(d, "good").Reference!);
        });
        using var result = PdfReader.Open(Merge([input]), PdfDocumentOpenMode.Import);
        Assert.Equal(["good"], Keys(result));
        AssertPayload(At(result, 0), "good");
    }

    [Theory]
    [InlineData("filename")]
    [InlineData("rf-parent")]
    [InlineData("rf-role")]
    [InlineData("stream-role")]
    [InlineData("ci-role")]
    [InlineData("root-role")]
    public void Shared_objects_are_checked_for_each_role_and_parent(string kind)
    {
        var input = Source(d =>
        {
            var first = Specification(d, "good");
            var second = Specification(d, "bad");
            second.Elements["/EF"] = first.Elements["/EF"];
            switch (kind)
            {
                case "filename": second.Elements.Remove("/F"); break;
                case "rf-parent":
                    var ef = D(first.Elements["/EF"]);
                    ef.Elements["/UF"] = ef.Elements["/F"];
                    first.Elements["/UF"] = new PdfString("u.bin");
                    var ownEf = new PdfDictionary(d);
                    ownEf.Elements["/F"] = ef.Elements["/F"];
                    second.Elements["/EF"] = ownEf;
                    var related = new PdfDictionary(d);
                    related.Elements["/UF"] = Items(d, new PdfString("u"), ef.Elements["/F"]!);
                    first.Elements["/RF"] = related;
                    second.Elements["/RF"] = related;
                    break;
                case "rf-role":
                    var array = Items(d, new PdfInteger(1), D(first.Elements["/EF"]).Elements["/F"]!);
                    d.Internals.AddObject(array);
                    first.Elements["/Metadata"] = array.Reference!;
                    var rf = new PdfDictionary(d);
                    rf.Elements["/F"] = array.Reference!;
                    second.Elements["/RF"] = rf;
                    break;
                case "stream-role":
                    var stream = Object(d);
                    stream.CreateStream("opaque"u8.ToArray());
                    stream.Elements["/Type"] = new PdfName("/Other");
                    first.Elements["/Metadata"] = stream.Reference!;
                    var badEf = new PdfDictionary(d);
                    badEf.Elements["/F"] = stream.Reference!;
                    second.Elements["/EF"] = badEf;
                    break;
                case "ci-role":
                    var ci = Items(d, new PdfString("data"));
                    d.Internals.AddObject(ci);
                    first.Elements["/Metadata"] = ci.Reference!;
                    second.Elements["/CI"] = ci.Reference!;
                    break;
                case "root-role":
                    second.Elements["/Type"] = new PdfName("/Other");
                    first.Elements["/Metadata"] = second.Reference!;
                    break;
            }
            Tree(d, new PdfString("first"), first.Reference!, new PdfString("second"), second.Reference!,
                new PdfString("second"), Specification(d, "fallback").Reference!);
        });
        using var result = PdfReader.Open(Merge([input]), PdfDocumentOpenMode.Import);
        Assert.Equal(["first", "second"], Keys(result));
        AssertPayload(At(result, 0), "good");
        AssertPayload(At(result, 1), "fallback");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Attachment_metadata_keeps_the_final_shared_link_rewrite(bool importedSpecification)
    {
        var first = Source(d => Destinations(d, 0));
        var second = Source(d =>
        {
            Destinations(d, 1);
            var link = Object(d);
            link.Elements["/Subtype"] = new PdfName("/Link");
            link.Elements["/Rect"] = Items(d, new PdfInteger(0), new PdfInteger(0), new PdfInteger(20), new PdfInteger(20));
            var action = new PdfDictionary(d);
            action.Elements["/S"] = new PdfName("/GoTo");
            action.Elements["/D"] = new PdfString("a");
            link.Elements["/A"] = action;
            var spec = Specification(d);
            spec.Elements["/SharedLink"] = link.Reference!;
            if (importedSpecification)
                Annotation(d, spec);
            var annotations = V(d.Pages[0].Elements["/Annots"]) as PdfArray ?? new PdfArray(d);
            annotations.Elements.Add(link.Reference!);
            d.Pages[0].Elements["/Annots"] = annotations;
            Tree(d, new PdfString("a"), spec.Reference!);
        });
        using (var merged = PdfReader.Open(Merge([first, second]), PdfDocumentOpenMode.Import))
        {
            var link = D(At(merged, 0).Elements["/SharedLink"]);
            Assert.Contains(A(merged.Pages[2].Elements["/Annots"]).Elements, item => ReferenceEquals(V(item), link));
            var destination = D(link.Elements["/A"]).Elements["/D"];
            if (V(destination) is not PdfArray)
            {
                Assert.Equal("a-2", S(destination));
                var pairs = A(D(D(merged.Internals.Catalog.Elements["/Names"]).Elements["/Dests"]).Elements["/Names"]);
                var index = Enumerable.Range(0, pairs.Elements.Count / 2).Single(i => S(pairs.Elements[2 * i]) == "a-2");
                destination = pairs.Elements[2 * index + 1];
            }
            Assert.Equal(merged.Pages[3].Reference, A(destination).Elements[0]);
            AssertPayload(At(merged, 0), "payload");
        }
        using var rebuilt = PdfReader.Open(Save([new(first, 0), new(second, 0)]), PdfDocumentOpenMode.Import);
        var shared = D(At(rebuilt, 0).Elements["/SharedLink"]);
        Assert.Null(shared.Elements["/A"]);
        var remaining = V(rebuilt.Pages[1].Elements["/Annots"]) as PdfArray;
        Assert.True(remaining is null || remaining.Elements.All(item => !ReferenceEquals(V(item), shared)));
        AssertPayload(At(rebuilt, 0), "payload");
    }

    [Theory]
    [InlineData("entry", 1)]
    [InlineData("carry", 1)]
    [InlineData("item", 2)]
    [InlineData("item", 3)]
    [InlineData("copy", 2)]
    [InlineData("copy", 3)]
    public void Cancellation_propagates_from_attachment_inspection_and_copying(string phase, int cancelAt)
    {
        var input = Source(d => Tree(d, new PdfString("a"), Specification(d).Reference!));
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        void Cancel()
        {
            if (++calls == cancelAt)
                cancellation.Cancel();
        }
        var limits = new PdfMergeStructure.Limits
        {
            BeforeCarry = phase == "carry" ? Cancel : null,
            BeforeEmbeddedFileItem = phase == "item" ? Cancel : null,
            BeforeEmbeddedFileCopy = phase == "copy" ? Cancel : null,
        };
        if (phase == "entry")
            cancellation.Cancel();
        var output = Path.Combine(fx.NewFolder(), "cancelled.pdf");
        Assert.ThrowsAny<OperationCanceledException>(() => PdfSharpConverter.Merge([new(input, "source")],
            output, false, null, cancellation.Token, limits));
        Assert.False(File.Exists(output));
    }

    [Theory]
    [InlineData("Filter")]
    [InlineData("RF")]
    public void Cancellation_during_a_role_array_is_not_cached_as_success(string role)
    {
        var input = Source(d =>
        {
            var spec = Specification(d);
            if (role == "Filter")
                D(D(spec.Elements["/EF"]).Elements["/F"]).Elements["/Filter"] =
                    Items(d, new PdfName("/FlateDecode"), new PdfName("/FlateDecode"), new PdfName("/FlateDecode"));
            else
            {
                var rf = new PdfDictionary(d);
                var stream = D(spec.Elements["/EF"]).Elements["/F"]!;
                rf.Elements["/F"] = Items(d, new PdfString("one"), stream, new PdfString("two"), stream);
                spec.Elements["/RF"] = rf;
            }
            Tree(d, new PdfString("a"), spec.Reference!);
        });
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        var limits = new PdfMergeStructure.Limits
        {
            BeforeEmbeddedFileRoleItem = current =>
            {
                Assert.Equal(role, current);
                if (++calls == 3)
                    cancellation.Cancel();
            },
        };
        Assert.ThrowsAny<OperationCanceledException>(() => PdfSharpConverter.Merge([new(input, "source")],
            Path.Combine(fx.NewFolder(), "cancelled.pdf"), false, null, cancellation.Token, limits));
        Assert.Equal(3, calls);
    }

    [Fact]
    public void Cached_attachment_collection_still_checks_cancellation()
    {
        var input = Source(d => Tree(d, new PdfString("a"), Specification(d).Reference!));
        using var source = PdfReader.Open(input, PdfDocumentOpenMode.Import);
        using var output = new PdfDocument();
        var structure = new PdfMergeStructure(output, new());
        structure.Attachments(source, TestContext.Current.CancellationToken);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => structure.Attachments(source, cancellation.Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ordinary_encrypted_imports_preserve_decrypted_attachment_payloads(bool rebuild)
    {
        var input = Source(d =>
        {
            Tree(d, new PdfString("a"), Specification(d, "decrypted payload").Reference!);
            d.SecuritySettings.UserPassword = "";
            d.SecuritySettings.OwnerPassword = "owner-password";
        });
        var raw = Encoding.Latin1.GetString(File.ReadAllBytes(input));
        Assert.Contains("/Encrypt", raw, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"/Crypt(?=[\s<>\[\]/])", raw);
        using (var source = PdfReader.Open(input, PdfDocumentOpenMode.Import))
            AssertPayload(At(source, 0), "decrypted payload");
        using var result = PdfReader.Open(rebuild ? Save([new(input, 1), new(input, 0)]) : Merge([input]), PdfDocumentOpenMode.Import);
        Assert.Equal(["a"], Keys(result));
        AssertPayload(At(result, 0), "decrypted payload");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Password_required_imports_keep_the_existing_error(bool rebuild)
    {
        var input = Source(d =>
        {
            Tree(d, new PdfString("a"), Specification(d).Reference!);
            d.SecuritySettings.UserPassword = "secret";
            d.SecuritySettings.OwnerPassword = "owner-password";
        });
        var error = Assert.Throws<InvalidOperationException>(() =>
            rebuild ? Save([new(input, 1), new(input, 0)]) : Merge([input]));
        Assert.Equal("The PDF is password-protected. Open it with its password and save a copy without one, then convert that copy.",
            error.Message);
    }

    [Theory]
    [InlineData("attachment-shared-kids")]
    [InlineData("attachment-shared-names")]
    [InlineData("attachment-cycle")]
    [InlineData("attachment-wide-kids")]
    [InlineData("attachment-collisions")]
    [InlineData("attachment-suffix-rejections")]
    [InlineData("attachment-suffix-progress")]
    [InlineData("attachment-long-key-rejections")]
    [InlineData("attachment-overlap-retries")]
    [InlineData("attachment-shared-filter")]
    [InlineData("attachment-shared-rf")]
    [InlineData("attachment-aliases")]
    [InlineData("attachment-rejected-aliases")]
    public void Attachment_structure_beyond_the_limits_is_cut_in_bounded_time_and_memory(string kind)
    {
        var limits = new PdfMergeStructure.Limits();
        string[] inputs;
        var expected = 1;
        var expectedCosts = -1;
        var expectedRoles = 0;
        if (kind is "attachment-suffix-rejections" or "attachment-suffix-progress" or "attachment-long-key-rejections")
        {
            var longKey = kind == "attachment-long-key-rejections";
            var keys = longKey ? new[] { new string('k', 1024 * 1024) }
                : Enumerable.Range(1, 50_000).Select(i => i == 1 ? "a" : $"a-{i}").ToArray();
            var first = Source(d =>
            {
                var spec = Specification(d, "x");
                Tree(d, keys.SelectMany(key => new PdfItem[] { new PdfString(key, PdfStringEncoding.RawEncoding), spec.Reference! }).ToArray());
            });
            var second = Source(d =>
            {
                var spec = Specification(d, "x");
                var repeated = new PdfStringObject(longKey ? keys[0] : "a", PdfStringEncoding.RawEncoding);
                d.Internals.AddObject(repeated);
                var pairs = new List<PdfItem> { new PdfString(""), spec.Reference! };
                for (var i = 0; i < 250_000; i++)
                {
                    pairs.Add(repeated.Reference!);
                    pairs.Add(spec.Reference!);
                }
                Tree(d, pairs.ToArray());
            });
            using (var source = PdfReader.Open(second, PdfDocumentOpenMode.Import))
            {
                var pairs = Pairs(source);
                var text = Assert.IsType<PdfReference>(pairs.Elements[2]).Value;
                Assert.IsType<PdfStringObject>(text);
                Assert.Same(text, Assert.IsType<PdfReference>(pairs.Elements[^2]).Value);
            }
            var remaining = longKey ? keys[0].Length + 1 : kind == "attachment-suffix-progress" ? 6 : 1;
            limits = limits with { EmbeddedFileStringBytes = keys.Sum(key => key.Length) + 66 + remaining };
            inputs = [first, second];
            expected = keys.Length + 1;
        }
        else if (kind == "attachment-overlap-retries")
        {
            inputs = [Source(d =>
            {
                var g = Specification(d, "x");
                var data = Enumerable.Range(0, 50_000).Select(_ => Object(d)).ToArray();
                foreach (var entry in data)
                    entry.Elements["/Data"] = new PdfString(new string('x', 32), PdfStringEncoding.RawEncoding);
                g.Elements["/Graph"] = Items(d, data.Select(entry => (PdfItem)entry.Reference!).ToArray());
                var key = new PdfStringObject(new string('k', 1024 * 1024), PdfStringEncoding.RawEncoding);
                d.Internals.AddObject(key);
                var pairs = new List<PdfItem> { key.Reference!, g.Reference! };
                for (var i = 0; i < 5_000; i++)
                {
                    var spec = Specification(d, "unused");
                    spec.Elements["/EF"] = g.Elements["/EF"];
                    spec.Elements["/Share"] = data[i].Reference!;
                    pairs.Add(new PdfString($"s{i + 1:D4}"));
                    pairs.Add(spec.Reference!);
                    pairs.Add(key.Reference!);
                    pairs.Add(g.Reference!);
                }
                Tree(d, pairs.ToArray());
            })];
            limits = limits with { EmbeddedFileStringBytes = 2_898_614 };
            expected = 5_000;
            expectedCosts = 70_004;
        }
        else if (kind == "attachment-collisions")
        {
            var input = Source(d =>
            {
                var spec = Specification(d, "x");
                Tree(d, Enumerable.Range(0, 10_000).SelectMany(i =>
                    new PdfItem[] { new PdfString($"a{i}"), spec.Reference! }).ToArray());
            });
            inputs = [input, input, input];
            expected = 30_000;
        }
        else
        {
            inputs = [Source(d =>
            {
                var spec = Specification(d, "x");
                Tree(d, new PdfString("a"), spec.Reference!);
                var root = D(D(d.Internals.Catalog.Elements["/Names"]).Elements["/EmbeddedFiles"]);
                switch (kind)
                {
                    case "attachment-cycle":
                        d.Internals.AddObject(root);
                        D(d.Internals.Catalog.Elements["/Names"]).Elements["/EmbeddedFiles"] = root.Reference!;
                        root.Elements["/Kids"] = Items(d, root.Reference!);
                        break;
                    case "attachment-wide-kids":
                        var wide = new PdfArray(d);
                        for (var i = 0; i < 150_000; i++)
                            wide.Elements.Add(PdfNull.Value);
                        root.Elements["/Kids"] = wide;
                        break;
                    case "attachment-shared-kids":
                    case "attachment-shared-names":
                        var leaf = Object(d);
                        leaf.Elements["/Names"] = Items(d, new PdfString("a"), spec.Reference!);
                        var shared = new PdfArray(d);
                        for (var i = 0; i < 50_000; i++)
                        {
                            shared.Elements.Add(kind == "attachment-shared-kids" ? leaf.Reference! : new PdfString("a"));
                            if (kind == "attachment-shared-names")
                                shared.Elements.Add(spec.Reference!);
                        }
                        d.Internals.AddObject(shared);
                        var kids = new PdfArray(d);
                        for (var i = 0; i < 50_000; i++)
                        {
                            var child = Object(d);
                            child.Elements[kind == "attachment-shared-kids" ? "/Kids" : "/Names"] = shared.Reference!;
                            kids.Elements.Add(child.Reference!);
                        }
                        root.Elements.Remove("/Names");
                        root.Elements["/Kids"] = kids;
                        break;
                    case "attachment-shared-filter":
                        var filter = new PdfArray(d);
                        for (var i = 0; i < 50_000; i++)
                            filter.Elements.Add(new PdfName("/FlateDecode"));
                        d.Internals.AddObject(filter);
                        var streams = new PdfArray(d);
                        for (var i = 0; i < 50_000; i++)
                        {
                            var stream = Object(d);
                            stream.CreateStream([0]);
                            stream.Elements["/Filter"] = filter.Reference!;
                            streams.Elements.Add(stream.Reference!);
                        }
                        spec.Elements["/Graph"] = streams;
                        break;
                    case "attachment-shared-rf":
                        var ef = D(spec.Elements["/EF"]);
                        var related = new PdfArray(d);
                        for (var i = 0; i < 25_000; i++)
                        {
                            related.Elements.Add(new PdfString("r"));
                            related.Elements.Add(ef.Elements["/F"]!);
                        }
                        d.Internals.AddObject(related);
                        var rf = new PdfDictionary(d);
                        foreach (var key in new[] { "/F", "/UF", "/DOS", "/Mac", "/Unix" })
                        {
                            spec.Elements[key] = new PdfString("p.bin");
                            ef.Elements[key] = ef.Elements["/F"];
                            rf.Elements[key] = related.Reference!;
                        }
                        spec.Elements["/RF"] = rf;
                        break;
                    case "attachment-aliases":
                    case "attachment-rejected-aliases":
                        if (kind == "attachment-rejected-aliases")
                        {
                            var graph = Items(d);
                            for (var i = 0; i < 50_000; i++)
                            {
                                var entry = Object(d);
                                entry.Elements["/Data"] = new PdfString("x");
                                graph.Elements.Add(entry.Reference!);
                            }
                            D(graph.Elements[^1]).Elements["/Type"] = new PdfName("/Page");
                            spec.Elements["/Graph"] = graph;
                        }
                        Tree(d, Enumerable.Range(0, 50_000).SelectMany(i =>
                            new PdfItem[] { new PdfString($"a{i}"), spec.Reference! }).ToArray());
                        break;
                    default: throw new ArgumentOutOfRangeException(nameof(kind));
                }
            })];
            if (kind == "attachment-wide-kids")
                limits = limits with { EmbeddedFileItems = 16 };
            if (kind == "attachment-aliases")
                expected = 50_000;
            if (kind == "attachment-rejected-aliases")
                expected = 0;
            if (kind is "attachment-shared-filter" or "attachment-shared-rf")
                expectedRoles = 50_000;
        }
        // Parse and import every source outside the measured run, just as the production merge does.
        var pagesOnly = GC.GetAllocatedBytesForCurrentThread();
        using (var baseline = new PdfDocument())
        {
            foreach (var input in inputs)
            {
                using var source = PdfReader.Open(input, PdfDocumentOpenMode.Import);
                foreach (var page in source.Pages)
                    baseline.AddPage(page);
            }
            baseline.Save(Path.Combine(fx.NewFolder(), "pages-only.pdf"));
        }
        pagesOnly = GC.GetAllocatedBytesForCurrentThread() - pagesOnly;
        // The pages-only save omits 50,000 output streams; the role counter checks filter caching exactly.
        var allocationLimit = (kind == "attachment-shared-filter" ? 5 : 3) * pagesOnly + 64 * 1024 * 1024;
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var timer = Stopwatch.StartNew();
        var checks = 0;
        var costs = 0;
        var roles = 0;
        long lastCopy = 0;
        void Bounded()
        {
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(60), $"{kind}: {timer.Elapsed}");
            var used = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Assert.True(used < allocationLimit, $"{kind}: {used} bytes, pages only {pagesOnly} bytes");
        }
        limits = limits with
        {
            BeforeEmbeddedFileCopy = kind == "attachment-shared-filter"
                ? () => lastCopy = GC.GetAllocatedBytesForCurrentThread() - allocated
                : null,
            BeforeEmbeddedFileItem = () =>
            {
                if (++checks % 1024 == 0)
                    Bounded();
            },
            BeforeEmbeddedFileCostItem = () =>
            {
                costs++;
                if (expectedCosts >= 0)
                    Assert.True(costs <= expectedCosts, $"{kind}: {costs} cost contributions, limit {expectedCosts}");
                if (costs % 1024 == 0)
                    Bounded();
            },
            BeforeEmbeddedFileRoleItem = role =>
            {
                Assert.Equal(kind == "attachment-shared-filter" ? "Filter" : "RF", role);
                roles++;
                Assert.True(roles <= expectedRoles, $"{role}: {roles} reads, limit {expectedRoles}");
            },
        };
        var path = Merge(inputs, limits);
        Bounded();
        timer.Stop();
        var used = GC.GetAllocatedBytesForCurrentThread() - allocated;
        TestContext.Current.TestOutputHelper?.WriteLine($"{kind}: {timer.Elapsed.TotalSeconds:F3} s, {used:N0} bytes, pages only {pagesOnly:N0} bytes, limit {allocationLimit:N0} bytes, costs {costs}, roles {roles}");
        if (kind == "attachment-shared-filter")
            TestContext.Current.TestOutputHelper?.WriteLine($"Allocation phases: before last copy {lastCopy:N0} bytes, after last copy {used - lastCopy:N0} bytes");
        using var result = PdfReader.Open(path, PdfDocumentOpenMode.Import);
        Assert.Equal(inputs.Length * 2, result.PageCount);
        if (expected == 0)
            Assert.Null(result.Internals.Catalog.Elements["/Names"]);
        else
        {
            var keys = Keys(result);
            Assert.Equal(expected, keys.Length);
            Assert.Equal(keys.Order(StringComparer.Ordinal), keys);
            Assert.Equal(expected, keys.Distinct(StringComparer.Ordinal).Count());
            AssertPayload(At(result, 0), "x");
            if (kind is "attachment-suffix-rejections" or "attachment-suffix-progress")
                Assert.DoesNotContain("a-50001", keys);
            if (kind == "attachment-long-key-rejections")
                Assert.DoesNotContain(keys, key => key.EndsWith("-2", StringComparison.Ordinal));
            if (kind == "attachment-overlap-retries")
            {
                Assert.All(keys, key => Assert.StartsWith("s", key, StringComparison.Ordinal));
                Assert.All(Enumerable.Range(0, keys.Length), i =>
                    Assert.Equal(new string('x', 32), S(D(At(result, i).Elements["/Share"]).Elements["/Data"])));
                Assert.Single(result.Internals.GetAllObjects().OfType<PdfDictionary>(), dictionary =>
                    dictionary.Stream is { } stream && stream.UnfilteredValue.AsSpan().SequenceEqual("x"u8));
            }
            if (kind == "attachment-shared-filter")
            {
                var streams = A(At(result, 0).Elements["/Graph"]);
                Assert.Equal(50_000, streams.Elements.Count);
                var filter = D(streams.Elements[0]).Elements["/Filter"];
                Assert.Equal(50_000, A(filter).Elements.Count);
                Assert.Equal(filter, D(streams.Elements[^1]).Elements["/Filter"]);
            }
            if (kind == "attachment-shared-rf")
            {
                var rf = D(At(result, 0).Elements["/RF"]);
                Assert.Equal(50_000, A(rf.Elements["/F"]).Elements.Count);
                Assert.Equal(rf.Elements["/F"], rf.Elements["/Unix"]);
            }
        }
        Assert.Equal(expectedRoles, roles);
        if (expectedCosts >= 0)
            Assert.Equal(expectedCosts, costs);
    }
}
