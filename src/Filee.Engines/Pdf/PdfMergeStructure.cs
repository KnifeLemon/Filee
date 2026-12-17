// Carries bookmarks, destinations, labels, links and page-backed AcroForm fields when PDFsharp imports pages.
// The extra catalog graphs are untrusted: traversal is iterative, bounded and checked before linking.

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;

namespace Filee.Engines.Pdf;

internal sealed class PdfMergeStructure(PdfDocument output, PdfMergeStructure.Limits limits)
{
    internal sealed record Limits
    {
        public int OutlineItems { get; init; } = 100_000;
        public int OutlineDepth { get; init; } = 64;
        public int StringBytes { get; init; } = 4 * 1024 * 1024;
        public int NameTreeNodes { get; init; } = 100_000;
        public int NameTreeDepth { get; init; } = 64;
        public int NamedDestinations { get; init; } = 100_000;
        public int FieldDepth { get; init; } = 64;
        public int FieldItems { get; init; } = 100_000;
        public int ResourceObjects { get; init; } = 10_000;
        public int ResourceBytes { get; init; } = 4 * 1024 * 1024;
        public int ResourceItems { get; init; } = 1_000_000;
        public int AppearanceLength { get; init; } = 4096;
        public int AppearanceBytes { get; init; } = 1024 * 1024;
        public int AnnotationEntries { get; init; } = 1_000_000;
        public int AnnotationCopyItems { get; init; } = 1_000_000;
        public int AnnotationCopyBytes { get; init; } = 4 * 1024 * 1024;
        public int EmbeddedFiles { get; init; } = 100_000;
        public int EmbeddedFileObjects { get; init; } = 100_000;
        public int EmbeddedFileDepth { get; init; } = 64;
        public int EmbeddedFileItems { get; init; } = 1_000_000;
        public int EmbeddedFileStringBytes { get; init; } = 4 * 1024 * 1024;
        public long EmbeddedFileBytes { get; init; } = 256L * 1024 * 1024;
        public Action? BeforeEmbeddedFileItem { get; init; }
        public Action? BeforeEmbeddedFileCopy { get; init; }
        public Action<string>? BeforeEmbeddedFileRoleItem { get; init; }
        public Action? BeforeEmbeddedFileCostItem { get; init; }
        public Action? BeforeCarry { get; init; }
        public PdfMergePaperFitter.Limits? Paper { get; init; }
    }

    private sealed class Outline(PdfDictionary dictionary, bool opened)
    {
        public PdfDictionary Dictionary { get; } = dictionary;
        public bool Opened { get; } = opened;
        public List<Outline> Children { get; } = [];
        public int VisibleChildren { get; set; }
        public bool Dead { get; init; }
    }

    private readonly List<Outline> _outlines = [];
    // Raw byte strings have exactly the same ordinal ordering as their bytes.
    private readonly SortedDictionary<string, (PdfItem Name, PdfArray Destination)> _destinations = new(StringComparer.Ordinal);
    private readonly PdfArray _fields = new(output);
    private readonly PdfDictionary _resources = new(output);
    private readonly HashSet<string> _fieldNames = new(StringComparer.Ordinal);
    private static readonly string[] ResourceKinds = ["/Font", "/ColorSpace", "/Pattern", "/ExtGState"];
    private int _filePosition;
    private int _stringBytes;
    private bool _needAppearances;
    private IReadOnlyDictionary<PdfObjectID, PdfMergePaperFitter.Transform>? _transforms;
    private readonly Dictionary<PdfPage, List<(PdfDictionary Original, PdfDictionary Imported)>> _annotations = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfDocument, Dictionary<PdfObjectID, List<(PdfDictionary Original, PdfDictionary Imported)>>> _sourceAnnotations = [];
    private readonly HashSet<PdfDictionary> _rejectedLinks = new(ReferenceEqualityComparer.Instance);
    private sealed record Page(string? Style, PdfString? Prefix, int TextId, int Number);
    private sealed record Range(int Index, string? Style, PdfString? Prefix, int TextId, long Start);
    private readonly Dictionary<string, int> _labelTexts = new(StringComparer.Ordinal) { [""] = 0 };
    private readonly Dictionary<PdfDocument, Range[]?> _labelRanges = new(ReferenceEqualityComparer.Instance);
    private readonly List<Page> _labels = [];
    private bool _anyLabels;

    private sealed class AttachmentSuffix
    {
        public long Next { get; set; } = 2;
    }

    private sealed class AttachmentKey(int length)
    {
        public int Length { get; } = length;
        public string? Bytes { get; set; }
        public AttachmentSuffix? Suffix { get; set; }
        public bool Accepted { get; set; }
        public int KeyCount { get; set; } = -1;
    }

    // PdfObjectID has no typed equality; compare its fields without boxing on every cache hit.
    private static readonly IEqualityComparer<(PdfObjectID Id, PdfObject? Direct)> AttachmentIdentities =
        EqualityComparer<(PdfObjectID Id, PdfObject? Direct)>.Create((x, y) =>
            x.Id.ObjectNumber == y.Id.ObjectNumber && x.Id.GenerationNumber == y.Id.GenerationNumber &&
            ReferenceEquals(x.Direct, y.Direct), value =>
            HashCode.Combine(value.Id.GetHashCode(), value.Direct is null ? 0 : RuntimeHelpers.GetHashCode(value.Direct)));

    private sealed class AttachmentSource
    {
        public bool Read { get; set; }
        public HashSet<string> Keys { get; } = new(StringComparer.Ordinal);
        public Dictionary<PdfItem, AttachmentKey> Texts { get; } = new(ReferenceEqualityComparer.Instance);
        public Dictionary<(PdfObjectID Id, PdfObject? Direct), AttachmentGraph?> Graphs { get; } = new(AttachmentIdentities);
        public Dictionary<(PdfObjectID Id, PdfObject? Direct), PdfObject> Copies { get; } = new(AttachmentIdentities);
        public Dictionary<(PdfObjectID Id, PdfObject? Direct), bool> Filters { get; } = new(AttachmentIdentities);
        public Dictionary<(PdfObjectID Id, PdfObject? Direct), bool> Streams { get; } = new(AttachmentIdentities);
        public Dictionary<(PdfObjectID Id, PdfObject? Direct), bool> EmbeddedStreams { get; } = new(AttachmentIdentities);
        public Dictionary<(PdfObjectID Id, PdfObject? Direct), bool> RelatedFiles { get; } = new(AttachmentIdentities);
        public HashSet<(PdfDictionary Original, PdfDictionary Imported)> Annotations { get; } = [];
        public Dictionary<(PdfObjectID Id, PdfObject? Direct), List<(PdfDictionary Specification, PdfDictionary Annotation)>> Files { get; } = new(AttachmentIdentities);
    }

    private sealed class AttachmentNode(PdfObject source)
    {
        public PdfObject Source { get; } = source;
        public List<(string? Key, PdfItem Value)> Items { get; } = new(source is PdfDictionary dictionary
            ? Math.Min(4, Math.Max(0, dictionary.Elements.Count - (dictionary.Stream is null ? 0 : 1))) : 0);
        public byte[]? Stream { get; init; }
    }

    private readonly record struct GraphCost(long Objects, long StringBytes, long Bytes);
    private sealed class AttachmentGraph(PdfDictionary root, Dictionary<(PdfObjectID Id, PdfObject? Direct), AttachmentNode> nodes,
        GraphCost cost, bool typeMissing, PdfDictionary? ci)
    {
        public PdfDictionary Root { get; } = root;
        public Dictionary<(PdfObjectID Id, PdfObject? Direct), AttachmentNode> Nodes { get; } = nodes;
        public GraphCost Cost { get; } = cost;
        public bool TypeMissing { get; } = typeMissing;
        public PdfDictionary? CI { get; } = ci;
        public PdfDictionary? Accepted { get; set; }
    }

    private struct AttachmentFrame(AttachmentNode node, int depth)
    {
        public AttachmentNode Node { get; } = node;
        public int Depth { get; } = depth;
        public int Index { get; set; }
        public IEnumerator<KeyValuePair<string, PdfItem?>>? Entries { get; } =
            node.Source is PdfDictionary dictionary ? dictionary.Elements.GetEnumerator() : null;
    }

    private static readonly string[] EmbeddedFileKeys = ["/F", "/UF", "/DOS", "/Mac", "/Unix"];
    private readonly Dictionary<PdfDocument, AttachmentSource> _attachmentSources = new(ReferenceEqualityComparer.Instance);
    private readonly SortedDictionary<string, (PdfItem Name, PdfDictionary Specification)> _attachments = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AttachmentSuffix> _attachmentSuffixes = new(StringComparer.Ordinal);
    private long _attachmentObjects;
    private long _attachmentStrings;
    private long _attachmentBytes;
    private int _attachmentItems;
    private bool _attachmentsStopped;

    private AttachmentSource AttachmentState(PdfDocument source)
    {
        if (!_attachmentSources.TryGetValue(source, out var state))
        {
            state = new AttachmentSource();
            _attachmentSources.Add(source, state);
        }
        return state;
    }

    private bool TakeAttachmentItems(int count)
    {
        if (_attachmentsStopped)
            return false;
        if (count > limits.EmbeddedFileItems - _attachmentItems)
        {
            _attachmentsStopped = true;
            return false;
        }
        _attachmentItems += count;
        return true;
    }

    private PdfItem? AttachmentItem(PdfDictionary dictionary, string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!dictionary.Elements.ContainsKey(key) || !TakeAttachmentItems(1))
            return null;
        return dictionary.Elements[key];
    }

    private void RememberAttachment(PdfDocument source, PdfDictionary annotation, PdfDictionary mapped, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_attachmentsStopped)
            return;
        var state = AttachmentState(source);
        if (state.Annotations.Contains((annotation, mapped)) || !TakeAttachmentItems(2))
            return;
        state.Annotations.Add((annotation, mapped));
        if (Dictionary(annotation.Elements["/FS"]) is not { } original ||
            Dictionary(mapped.Elements["/FS"]) is not { } imported)
            return;
        var id = Identity(original);
        if (!state.Files.TryGetValue(id, out var files))
            state.Files.Add(id, files = []);
        files.Add((imported, mapped));
    }

    internal void Attachments(PdfDocument source, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var state = AttachmentState(source);
        if (state.Read)
            return;
        state.Read = true;
        if (!_attachmentsStopped && _attachments.Count < limits.EmbeddedFiles)
            ReadAttachments(source, state, ct);
    }

    private void ReadAttachments(PdfDocument source, AttachmentSource state, CancellationToken ct)
    {
        if (Dictionary(source.Internals.Catalog.Elements["/Names"]) is not { } names ||
            Dictionary(names.Elements["/EmbeddedFiles"]) is not { } tree)
            return;
        WalkTree(tree, "/Names", pairs =>
        {
            for (var i = 0; i < pairs.Elements.Count;)
            {
                ct.ThrowIfCancellationRequested();
                if (_attachments.Count >= limits.EmbeddedFiles)
                    return;
                var count = Math.Min(2, pairs.Elements.Count - i);
                if (!TakeAttachmentItems(count))
                    return;
                if (count == 1)
                    break;
                var keyItem = pairs.Elements[i++];
                var item = pairs.Elements[i++];
                var identity = keyItem is PdfReference reference ? reference.Value : keyItem;
                if (identity is not (PdfString or PdfStringObject))
                    continue;
                if (!state.Texts.TryGetValue(identity, out var key))
                    state.Texts.Add(identity, key = new AttachmentKey(ByteCount(Text(keyItem)!)));
                if (key.Accepted || key.Length > limits.EmbeddedFileStringBytes - _attachmentStrings ||
                    Dictionary(item) is not { Stream: null } specification)
                    continue;
                var id = Identity(specification);
                if (!state.Graphs.TryGetValue(id, out var graph))
                {
                    graph = ReadAttachment(specification, state, ct);
                    if (!_attachmentsStopped)
                        state.Graphs.Add(id, graph);
                }
                if (_attachmentsStopped)
                    return;
                if (graph is null)
                    continue;
                var cost = graph.Accepted is null ? graph.Cost : new GraphCost(0, 0, 0);
                if (cost.Objects > limits.EmbeddedFileObjects - _attachmentObjects ||
                    cost.Bytes > limits.EmbeddedFileBytes - _attachmentBytes ||
                    cost.StringBytes > limits.EmbeddedFileStringBytes - _attachmentStrings)
                    continue;
                var remaining = limits.EmbeddedFileStringBytes - _attachmentStrings - cost.StringBytes;
                if (key.Length > remaining)
                    continue;
                key.Bytes ??= Bytes(Text(keyItem)!);
                // Accepted keys only grow; avoid hashing a repeatedly rejected long key until that set changes.
                if (key.KeyCount != state.Keys.Count)
                {
                    key.Accepted = state.Keys.Contains(key.Bytes);
                    key.KeyCount = state.Keys.Count;
                }
                if (key.Accepted)
                    continue;
                var renamed = key.Bytes;
                if (key.Suffix is null && _attachments.ContainsKey(renamed))
                {
                    if (!_attachmentSuffixes.TryGetValue(renamed, out var suffix))
                        _attachmentSuffixes.Add(renamed, suffix = new AttachmentSuffix());
                    key.Suffix = suffix;
                }
                if (key.Suffix is { } progress)
                {
                    var width = key.Bytes.Length % 2 == 0 && key.Bytes.StartsWith("\xfe\xff", StringComparison.Ordinal) ? 2 : 1;
                    while (true)
                    {
                        limits.BeforeEmbeddedFileItem?.Invoke();
                        ct.ThrowIfCancellationRequested();
                        var digits = 1;
                        for (var n = progress.Next; n >= 10; n /= 10)
                            digits++;
                        if (width * (1L + digits) > remaining - key.Length)
                        {
                            renamed = null;
                            break;
                        }
                        var suffix = "-" + progress.Next.ToString(CultureInfo.InvariantCulture);
                        renamed = key.Bytes + (width == 2
                            ? Encoding.Latin1.GetString(Encoding.BigEndianUnicode.GetBytes(suffix)) : suffix);
                        if (!_attachments.ContainsKey(renamed))
                            break;
                        progress.Next++;
                    }
                }
                if (renamed is null)
                    continue;
                var copied = CopyAttachment(graph, state, ct);
                _attachments.Add(renamed, (Raw(renamed), copied));
                state.Keys.Add(key.Bytes);
                key.Accepted = true;
                if (key.Suffix is not null)
                    key.Suffix.Next++;
                _attachmentObjects += cost.Objects;
                _attachmentStrings += cost.StringBytes + renamed.Length;
                _attachmentBytes += cost.Bytes;
                graph.Accepted = copied;
            }
        }, ct, count => _attachments.Count < limits.EmbeddedFiles && TakeAttachmentItems(count));
    }

    private bool CheckAttachmentFilter(PdfItem? item, AttachmentSource state, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var value = Present(item);
        if (value is null)
            return true;
        if (value is PdfName name)
            return name.Value != "/Crypt";
        if (value is not PdfArray array)
            return false;
        var id = Identity(array);
        if (state.Filters.TryGetValue(id, out var valid))
            return valid;
        valid = true;
        for (var i = 0; i < array.Elements.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (!TakeAttachmentItems(1))
                return false;
            limits.BeforeEmbeddedFileRoleItem?.Invoke("Filter");
            ct.ThrowIfCancellationRequested();
            if (Name(array.Elements[i]) is not { } filter || filter == "/Crypt")
            {
                valid = false;
                break;
            }
        }
        state.Filters.Add(id, valid);
        return valid;
    }

    private bool CheckAttachmentStream(PdfDictionary stream, AttachmentSource state, CancellationToken ct, bool embedded)
    {
        ct.ThrowIfCancellationRequested();
        var id = Identity(stream);
        if (!state.Streams.TryGetValue(id, out var valid))
        {
            valid = stream.Stream is not null &&
                CheckAttachmentFilter(AttachmentItem(stream, "/Filter", ct), state, ct);
            if (!_attachmentsStopped)
                state.Streams.Add(id, valid);
        }
        if (!valid || !embedded)
            return valid;
        if (!state.EmbeddedStreams.TryGetValue(id, out valid))
        {
            var type = Present(AttachmentItem(stream, "/Type", ct));
            valid = type is null || type is PdfName { Value: "/EmbeddedFile" };
            if (!_attachmentsStopped)
                state.EmbeddedStreams.Add(id, valid);
        }
        return valid;
    }

    private bool CheckRelatedFiles(PdfArray array, AttachmentSource state, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var id = Identity(array);
        if (state.RelatedFiles.TryGetValue(id, out var valid))
            return valid;
        valid = array.Elements.Count % 2 == 0;
        for (var i = 0; valid && i < array.Elements.Count; i += 2)
        {
            ct.ThrowIfCancellationRequested();
            if (!TakeAttachmentItems(1))
                return false;
            limits.BeforeEmbeddedFileRoleItem?.Invoke("RF");
            ct.ThrowIfCancellationRequested();
            if (Text(array.Elements[i]) is null)
            {
                valid = false;
                break;
            }
            if (!TakeAttachmentItems(1))
                return false;
            limits.BeforeEmbeddedFileRoleItem?.Invoke("RF");
            ct.ThrowIfCancellationRequested();
            valid = Dictionary(array.Elements[i + 1]) is { } stream &&
                CheckAttachmentStream(stream, state, ct, true);
        }
        if (!_attachmentsStopped)
            state.RelatedFiles.Add(id, valid);
        return valid;
    }

    private AttachmentGraph? ReadAttachment(PdfDictionary specification, AttachmentSource state, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var type = Present(AttachmentItem(specification, "/Type", ct));
        if (specification.Stream is not null || type is not null and not PdfName { Value: "/Filespec" } ||
            Dictionary(AttachmentItem(specification, "/EF", ct)) is not { } ef)
            return null;
        var rfItem = Present(AttachmentItem(specification, "/RF", ct));
        var ciItem = Present(AttachmentItem(specification, "/CI", ct));
        if (rfItem is not null and not PdfDictionary || ciItem is not null and not PdfDictionary)
            return null;
        var found = false;
        var filename = false;
        foreach (var key in EmbeddedFileKeys)
        {
            filename |= Text(AttachmentItem(specification, key, ct)) is not null;
            var embedded = Present(AttachmentItem(ef, key, ct));
            if (embedded is not null)
            {
                if (embedded is not PdfDictionary stream ||
                    !CheckAttachmentStream(stream, state, ct, true))
                    return null;
                found = true;
            }
            if (rfItem is PdfDictionary rf && Present(AttachmentItem(rf, key, ct)) is { } related &&
                (embedded is null || related is not PdfArray array || !CheckRelatedFiles(array, state, ct)))
                return null;
        }
        if (!found || !filename || _attachmentsStopped)
            return null;
        var nodes = new Dictionary<(PdfObjectID Id, PdfObject? Direct), AttachmentNode>(AttachmentIdentities);
        var stack = new Stack<AttachmentFrame>();
        long objects = 0, strings = type is null ? 14 : 0, bytes = 0;
        bool Fits() => objects <= limits.EmbeddedFileObjects && strings <= limits.EmbeddedFileStringBytes &&
            bytes <= limits.EmbeddedFileBytes && !_attachmentsStopped;
        bool Visit(PdfItem item, int depth)
        {
            ct.ThrowIfCancellationRequested();
            var original = item is PdfReference reference ? reference.Value : item;
            if (original is null)
                return false;
            if (original is PdfStringObject shared)
            {
                if (nodes.ContainsKey(Identity(shared)))
                    return true;
                limits.BeforeEmbeddedFileCostItem?.Invoke();
                ct.ThrowIfCancellationRequested();
                strings += ByteCount(new PdfString(shared.Value, shared.Encoding));
                nodes.Add(Identity(shared), new AttachmentNode(shared));
                return Fits();
            }
            if (original is not (PdfDictionary or PdfArray))
            {
                var scalar = ValueObject(original);
                strings += scalar switch
                {
                    PdfString text => ByteCount(text),
                    PdfName name => name.Value.Length,
                    _ => 0,
                };
                return scalar is PdfNull or PdfString or PdfName or PdfBoolean or PdfInteger or PdfLongInteger ||
                    scalar is PdfReal real && double.IsFinite(real.Value);
            }
            var obj = (PdfObject)original;
            if (nodes.ContainsKey(Identity(obj)))
                return true;
            limits.BeforeEmbeddedFileItem?.Invoke();
            ct.ThrowIfCancellationRequested();
            if (depth > limits.EmbeddedFileDepth)
                return false;
            limits.BeforeEmbeddedFileCostItem?.Invoke();
            ct.ThrowIfCancellationRequested();
            objects++;
            if (obj is PdfDictionary dictionary)
            {
                if (Name(AttachmentItem(dictionary, "/Type", ct)) is "/Page" or "/Pages" or "/Catalog")
                    return false;
                if (dictionary.Stream is not null)
                {
                    if (!CheckAttachmentStream(dictionary, state, ct, false))
                        return false;
                    strings += 7; // CreateStream writes the actual /Length.
                    bytes += dictionary.Stream.Value.LongLength;
                }
            }
            if (!Fits())
                return false;
            var node = new AttachmentNode(obj) { Stream = (obj as PdfDictionary)?.Stream?.Value };
            nodes.Add(Identity(obj), node);
            stack.Push(new AttachmentFrame(node, depth));
            return true;
        }
        try
        {
            if (!Visit(specification, 1))
                return null;
            while (stack.TryPeek(out var frame))
            {
                ct.ThrowIfCancellationRequested();
                string? key = null;
                PdfItem? item;
                if (frame.Entries is { } entries)
                {
                    // MoveNext reads one entry; reserve its work before advancing the enumerator.
                    if (frame.Index >= ((PdfDictionary)frame.Node.Source).Elements.Count)
                    {
                        entries.Dispose();
                        stack.Pop();
                        continue;
                    }
                    if (!TakeAttachmentItems(1))
                        return null;
                    entries.MoveNext();
                    frame.Index++;
                    stack.Pop();
                    stack.Push(frame);
                    (key, item) = entries.Current;
                    if (item is PdfReference unresolved && unresolved.Value is null)
                        return null;
                    if (frame.Node.Stream is not null && key == "/Length" || Present(item) is null)
                        continue;
                    strings += key.Length;
                }
                else
                {
                    var array = (PdfArray)frame.Node.Source;
                    if (frame.Index >= array.Elements.Count)
                    {
                        stack.Pop();
                        continue;
                    }
                    if (!TakeAttachmentItems(1))
                        return null;
                    item = array.Elements[frame.Index++];
                    stack.Pop();
                    stack.Push(frame);
                }
                frame.Node.Items.Add((key, item ?? PdfNull.Value));
                if (!Visit(item ?? PdfNull.Value, frame.Depth + 1) || !Fits())
                    return null;
            }
            return new AttachmentGraph(specification, nodes, new GraphCost(objects, strings, bytes), type is null,
                ciItem as PdfDictionary);
        }
        finally
        {
            foreach (var frame in stack)
                frame.Entries?.Dispose();
        }
    }

    private PdfDictionary CopyAttachment(AttachmentGraph graph, AttachmentSource state, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (graph.Accepted is { } accepted)
            return accepted;
        state.Copies.EnsureCapacity(Math.Max(state.Copies.Count, graph.Nodes.Count));
        var fresh = new List<AttachmentNode>(graph.Nodes.Count);
        PdfObject Target(PdfObject original)
        {
            ct.ThrowIfCancellationRequested();
            var id = Identity(original);
            if (state.Copies.TryGetValue(id, out var copy))
                return copy;
            limits.BeforeEmbeddedFileCopy?.Invoke();
            ct.ThrowIfCancellationRequested();
            copy = Imported(original);
            if (copy?.Owner != output || copy.GetType() != original.GetType() &&
                !(copy is PdfDictionary && original is PdfDictionary))
                copy = null;
            if (copy is null && state.Files.TryGetValue(id, out var files))
                copy = files.Select(file => file.Specification).FirstOrDefault(spec => spec.Owner == output);
            if (copy is null)
            {
                copy = original switch
                {
                    PdfDictionary => new PdfDictionary(output),
                    PdfArray => new PdfArray(output),
                    PdfStringObject text => new PdfStringObject(text.Value, text.Encoding),
                    _ => throw new InvalidOperationException("Unsupported attachment copy"),
                };
                fresh.Add(graph.Nodes[id]);
            }
            if (copy.Reference is null)
                output.Internals.AddObject(copy);
            state.Copies.Add(id, copy);
            return copy;
        }
        var root = (PdfDictionary)Target(graph.Root);
        if (graph.CI is { } ci && Dictionary(root.Elements["/CI"]) is { } current)
        {
            if (!state.Copies.TryGetValue(Identity(ci), out var normalized))
            {
                // Imported objects retain their current contents; only the CI slot becomes indirect.
                if (current.Owner == output)
                {
                    if (current.Reference is null)
                        output.Internals.AddObject(current);
                    state.Copies.Add(Identity(ci), current);
                    normalized = current;
                }
                else
                    normalized = Target(ci);
            }
            root.Elements["/CI"] = normalized.Reference!;
        }
        for (var i = 0; i < fresh.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var entry in fresh[i].Items)
            {
                ct.ThrowIfCancellationRequested();
                var value = entry.Value is PdfReference reference ? reference.Value : entry.Value;
                if (value is PdfDictionary or PdfArray or PdfStringObject)
                    Target((PdfObject)value);
            }
        }
        PdfItem Copy(PdfItem item)
        {
            ct.ThrowIfCancellationRequested();
            var value = item is PdfReference reference ? reference.Value : item;
            if (value is PdfDictionary or PdfArray or PdfStringObject)
                return state.Copies[Identity((PdfObject)value)].Reference!;
            var scalar = ValueObject(value);
            // Direct scalars have no document owner; only strings have mutable values.
            return scalar is PdfString text ? new PdfString(text.Value, text.Encoding) : scalar ?? PdfNull.Value;
        }
        foreach (var node in fresh)
        {
            limits.BeforeEmbeddedFileCopy?.Invoke();
            ct.ThrowIfCancellationRequested();
            var copy = state.Copies[Identity(node.Source)];
            foreach (var (key, value) in node.Items)
            {
                ct.ThrowIfCancellationRequested();
                if (copy is PdfDictionary dictionary)
                    dictionary.Elements[key!] = Copy(value);
                else
                    ((PdfArray)copy).Elements.Add(Copy(value));
            }
            if (node.Stream is not null)
            {
                ct.ThrowIfCancellationRequested();
                var data = (byte[])node.Stream.Clone();
                ct.ThrowIfCancellationRequested();
                ((PdfDictionary)copy).CreateStream(data);
            }
        }
        if (graph.TypeMissing && Present(root.Elements["/Type"]) is null)
            root.Elements["/Type"] = new PdfName("/Filespec");
        if (state.Files.TryGetValue(Identity(graph.Root), out var annotations))
            foreach (var (_, annotation) in annotations)
            {
                ct.ThrowIfCancellationRequested();
                annotation.Elements["/FS"] = root.Reference!;
            }
        return root;
    }

    internal void Label(PdfDocument source, int index, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!_labelRanges.TryGetValue(source, out var ranges))
        {
            ranges = ReadLabels(source, ct);
            _labelRanges.Add(source, ranges);
        }
        var page = new Page("/D", null, 0, index + 1);
        if (ranges is not null)
        {
            _anyLabels = true;
            var low = 0;
            var high = ranges.Length - 1;
            while (low <= high)
            {
                var middle = low + (high - low) / 2;
                if (ranges[middle].Index <= index)
                    low = middle + 1;
                else
                    high = middle - 1;
            }
            if (high >= 0)
            {
                var range = ranges[high];
                var offset = index - range.Index;
                if (range.Style is null)
                    page = new Page(null, range.Prefix, range.TextId, 1);
                else if (range.Start <= int.MaxValue - offset)
                    page = new Page(range.Style, range.Prefix, range.TextId, (int)range.Start + offset);
            }
        }
        _labels.Add(page);
    }

    internal void BlankPageLabel() => _labels.Add(new Page(null, null, 0, 1));

    private Range[]? ReadLabels(PdfDocument source, CancellationToken ct)
    {
        if (Dictionary(source.Internals.Catalog.Elements["/PageLabels"]) is not { } tree)
            return null;
        var ranges = new SortedDictionary<int, Range>();
        var prefixes = new Dictionary<PdfItem, int>(ReferenceEqualityComparer.Instance);
        var accepted = false;
        WalkTree(tree, "/Nums", pairs =>
        {
            for (var i = 0; i + 1 < pairs.Elements.Count; i += 2)
            {
                ct.ThrowIfCancellationRequested();
                if (Integer(pairs.Elements[i]) is not { } index || index < 0 ||
                    Dictionary(pairs.Elements[i + 1]) is not { } section)
                    continue;
                var style = Present(section.Elements["/S"]);
                var prefix = Present(section.Elements["/P"]);
                var start = Present(section.Elements["/St"]);
                if (style is not null && (style is not PdfName name || name.Value is not ("/D" or "/R" or "/r" or "/A" or "/a")) ||
                    prefix is not null and not PdfString ||
                    start is not null && (Integer(start) is not { } number || number < 1))
                    continue;
                accepted = true;
                // Valid entries beyond the document still enable labels, but cannot apply to a page.
                if (index >= source.PageCount || ranges.ContainsKey((int)index))
                    continue;
                var textId = 0;
                if (prefix is PdfString value)
                {
                    // Value wraps indirect strings; cache by the original string object instead.
                    PdfItem key = section.Elements["/P"] is PdfReference reference ? reference.Value : value;
                    if (!prefixes.TryGetValue(key, out textId))
                    {
                        string text;
                        if (value.Encoding == PdfStringEncoding.Unicode)
                        {
                            var visible = new StringBuilder(value.Value.Length);
                            for (var position = 0; position < value.Value.Length; position++)
                            {
                                if (value.Value[position] == '\u001B' && value.Value.IndexOf('\u001B', position + 1) is var end && end >= 0)
                                    position = end;
                                else
                                    visible.Append(value.Value[position]);
                            }
                            text = visible.ToString();
                        }
                        else
                            text = DocText(value.Value);
                        if (!_labelTexts.TryGetValue(text, out textId))
                        {
                            textId = _labelTexts.Count;
                            _labelTexts.Add(text, textId);
                        }
                        prefixes.Add(key, textId);
                    }
                }
                ranges.Add((int)index, new Range((int)index, (style as PdfName)?.Value, prefix as PdfString,
                    textId, start is null ? 1 : Integer(start)!.Value));
            }
        }, ct);
        return accepted ? ranges.Values.ToArray() : null;
    }

    internal static string DocText(string value)
    {
        const string Low = "\u02D8\u02C7\u02C6\u02D9\u02DD\u02DB\u02DA\u02DC";
        const string High = "\u2022\u2020\u2021\u2026\u2014\u2013\u0192\u2044\u2039\u203A\u2212\u2030\u201E\u201C\u201D\u2018\u2019\u201A\u2122\uFB01\uFB02\u0141\u0152\u0160\u0178\u017D\u0131\u0142\u0153\u0161\u017E";
        var text = new StringBuilder(value.Length);
        foreach (var c in value)
            text.Append(c switch
            {
                >= '\u0018' and <= '\u001F' => Low[c - '\u0018'],
                >= '\u0080' and <= '\u009E' => High[c - '\u0080'],
                '\u00A0' => '\u20AC',
                _ => c,
            });
        return text.ToString();
    }

    /// <summary>
    /// Copies the outline and its destinations when the output contains rebuilt pages. With <paramref name="partial"/>
    /// only some of the source's pages are in the output: bookmarks to the others go.
    /// </summary>
    internal void CarryBookmarks(PdfDocument source, IReadOnlyDictionary<PdfObjectID, PdfPage> pages, CancellationToken ct,
        bool partial = false)
    {
        var catalog = source.Internals.Catalog;
        if (catalog.Elements["/Outlines"] is null)
            return;
        var names = ReadDestinations(catalog, pages, ct);
        CarryOutlines(catalog, pages, names, _outlines, 1, 0, ct, partial);
    }

    internal void Carry(PdfDocument source, IReadOnlyDictionary<PdfObjectID, PdfPage> pages, CancellationToken ct,
        string? sourceName = null, PdfPage? firstPage = null,
        IReadOnlyDictionary<PdfObjectID, PdfMergePaperFitter.Transform>? transforms = null, bool partial = false)
    {
        _transforms = transforms;
        if (++_filePosition == 1)
            limits.BeforeCarry?.Invoke();
        ct.ThrowIfCancellationRequested();
        _stringBytes = 0;
        Outline? parent = null;
        if (sourceName is not null && firstPage is not null && limits.OutlineItems >= 1 && limits.OutlineDepth >= 1)
        {
            var title = new PdfString(SourceTitle(sourceName), PdfStringEncoding.Unicode);
            if (SpendStrings(ByteCount(title)))
            {
                var dictionary = new PdfDictionary(output);
                dictionary.Elements["/Title"] = title;
                var destination = new PdfArray(output);
                destination.Elements.Add(firstPage.Reference!);
                destination.Elements.Add(new PdfName("/Fit"));
                dictionary.Elements["/Dest"] = destination;
                parent = new Outline(dictionary, true);
                _outlines.Add(parent);
            }
        }
        _lookups.Clear();
        var catalog = source.Internals.Catalog;
        var names = ReadDestinations(catalog, pages, ct);
        if (sourceName is null)
            CarryOutlines(catalog, pages, names, _outlines, 1, 0, ct, partial);
        else if (parent is not null)
            CarryOutlines(catalog, pages, names, parent.Children, 2, 1, ct, partial);
        CarryLinks(source, pages, names, ct, partial);
        HashSet<PdfDictionary>? widgets = null;
        if (partial)
        {
            widgets = new(ReferenceEqualityComparer.Instance);
            foreach (var page in pages.Values)
            {
                ct.ThrowIfCancellationRequested();
                foreach (var (_, annotation) in _annotations[page])
                {
                    ct.ThrowIfCancellationRequested();
                    if (Name(annotation.Elements["/Subtype"]) == "/Widget")
                        widgets.Add(annotation);
                }
            }
        }
        CarryFields(catalog, ct, widgets);
    }

    internal void Normalize(IReadOnlyList<(PdfDocument Source, PdfPage Original, PdfPage Imported)> occurrences, CancellationToken ct)
    {
        var arrays = new Dictionary<PdfArray, List<(PdfDictionary Original, PdfDictionary Imported)>>(ReferenceEqualityComparer.Instance);
        var entries = 0;
        var exhausted = false;
        foreach (var (source, original, imported) in occurrences)
        {
            ct.ThrowIfCancellationRequested();
            List<(PdfDictionary Original, PdfDictionary Imported)> pairs = [];
            if (!exhausted && Array(original.Elements["/Annots"]) is { } annotations)
            {
                if (!arrays.TryGetValue(annotations, out pairs!))
                {
                    pairs = [];
                    if (annotations.Elements.Count > limits.AnnotationEntries - entries)
                        exhausted = true;
                    else
                    {
                        entries += annotations.Elements.Count;
                        var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
                        var importedArray = Array(imported.Elements["/Annots"]);
                        for (var i = 0; i < annotations.Elements.Count; i++)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (Dictionary(annotations.Elements[i]) is not { } annotation || !seen.Add(annotation))
                                continue;
                            var mapped = Imported(annotation) as PdfDictionary;
                            mapped ??= importedArray is not null && i < importedArray.Elements.Count
                                ? Dictionary(importedArray.Elements[i]) : null;
                            if (mapped is not null)
                                pairs.Add((annotation, mapped));
                        }
                        arrays.Add(annotations, pairs);
                    }
                }
                if (pairs.Count > limits.AnnotationEntries - entries)
                    exhausted = true;
                if (!exhausted)
                    entries += pairs.Count;
            }
            if (exhausted)
            {
                imported.Elements.Remove("/Annots");
                pairs = [];
            }
            else
            {
                var normalized = new PdfArray(output);
                foreach (var (_, annotation) in pairs)
                {
                    ct.ThrowIfCancellationRequested();
                    normalized.Elements.Add(annotation.Reference is { } reference ? reference : annotation);
                }
                imported.Elements["/Annots"] = normalized;
            }
            _annotations.Add(imported, pairs);
            if (!_sourceAnnotations.TryGetValue(source, out var pages))
                _sourceAnnotations.Add(source, pages = []);
            // Retain the first occurrence even when the budget removed all of its annotations.
            pages.TryAdd(original.Reference!.ObjectID, pairs);
        }
    }

    internal void Separate(PdfPages pages, CancellationToken ct)
    {
        var owners = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var sharedValues = new Dictionary<PdfDictionary, Dictionary<PdfItem, PdfItem>>(ReferenceEqualityComparer.Instance);
        var items = 0;
        var bytes = 0;
        var exhausted = false;
        foreach (var page in pages)
        {
            ct.ThrowIfCancellationRequested();
            if (Array(page.Elements["/Annots"]) is not { } annotations)
                continue;
            var separate = new PdfArray(output);
            foreach (var item in annotations.Elements)
            {
                ct.ThrowIfCancellationRequested();
                if (Dictionary(item) is not { } annotation || _rejectedLinks.Contains(annotation))
                    continue;
                if (owners.Add(annotation))
                {
                    if (annotation.Elements.ContainsKey("/P"))
                        annotation.Elements["/P"] = page.Reference;
                    separate.Elements.Add(item);
                    continue;
                }
                if (exhausted || Name(annotation.Elements["/Subtype"]) is "/Widget" or "/Popup")
                    continue;
                var count = annotation.Elements.ContainsKey("/P") ? 0 : 1;
                var size = annotation.Elements.ContainsKey("/P") ? 0L : 2L;
                foreach (var entry in annotation.Elements)
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry.Key == "/Popup")
                        continue;
                    count++;
                    size += entry.Key.Length;
                    if (entry.Value is PdfName name)
                        size += name.Value.Length;
                    if (count > limits.AnnotationCopyItems - items || size > limits.AnnotationCopyBytes - bytes)
                        break;
                }
                if (count > limits.AnnotationCopyItems - items || size > limits.AnnotationCopyBytes - bytes)
                {
                    exhausted = true;
                    continue;
                }
                items += count;
                bytes += (int)size;
                // Promote direct payloads once, so a large string or graph is not written once per page.
                if (!sharedValues.ContainsKey(annotation))
                {
                    var cache = new Dictionary<PdfItem, PdfItem>(ReferenceEqualityComparer.Instance);
                    sharedValues.Add(annotation, cache);
                    foreach (var key in annotation.Elements.Keys.ToArray())
                    {
                        ct.ThrowIfCancellationRequested();
                        var value = annotation.Elements[key]!;
                        if (value is PdfReference || value is not (PdfString or PdfArray or PdfDictionary))
                            continue;
                        if (!cache.TryGetValue(value, out var shared))
                        {
                            PdfObject obj = value is PdfString text
                                ? new PdfStringObject(output, text.Value) { Encoding = text.Encoding }
                                : (PdfObject)value;
                            if (obj.Reference is null)
                                output.Internals.AddObject(obj);
                            shared = obj.Reference!;
                            cache.Add(value, shared);
                        }
                        annotation.Elements[key] = shared;
                    }
                }
                var copy = new PdfDictionary(output);
                foreach (var entry in annotation.Elements)
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry.Key != "/Popup")
                        copy.Elements[entry.Key] = entry.Value;
                }
                copy.Elements["/P"] = page.Reference;
                output.Internals.AddObject(copy);
                separate.Elements.Add(copy.Reference!);
            }
            page.Elements["/Annots"] = separate;
        }
    }

    private static string SourceTitle(string sourceName)
    {
        var truncated = sourceName.Length > 1024;
        var length = truncated ? 1023 : sourceName.Length;
        if (truncated && char.IsHighSurrogate(sourceName[length - 1]) && char.IsLowSurrogate(sourceName[length]))
            length--;
        var title = new StringBuilder(1024);
        for (var i = 0; i < length; i++)
        {
            var c = sourceName[i];
            if (char.IsHighSurrogate(c) && i + 1 < length && char.IsLowSurrogate(sourceName[i + 1]))
            {
                title.Append(c).Append(sourceName[++i]);
                continue;
            }
            title.Append(char.IsSurrogate(c) ? '\uFFFD'
                : char.GetUnicodeCategory(c) == UnicodeCategory.Control ||
                  c is '\u061C' or '\u200E' or '\u200F' or >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069'
                    ? ' ' : c);
        }
        if (truncated)
            title.Append('\u2026');
        return title.ToString();
    }

    internal static PdfItem? Value(PdfItem? item) => item is PdfReference reference ? ValueObject(reference.Value) : ValueObject(item);

    internal static PdfItem? ValueObject(PdfItem? item) => item switch
    {
        PdfStringObject text => new PdfString(text.Value, text.Encoding),
        PdfIntegerObject integer => new PdfInteger(integer.Value),
        PdfLongIntegerObject integer => new PdfLongInteger(integer.Value),
        PdfRealObject real => new PdfReal(real.Value),
        PdfNameObject name => new PdfName(name.Value),
        PdfBooleanObject boolean => new PdfBoolean(boolean.Value),
        PdfNullObject => PdfNull.Value,
        _ => item,
    };

    internal static PdfDictionary? Dictionary(PdfItem? item) => Value(item) as PdfDictionary;
    internal static PdfArray? Array(PdfItem? item) => Value(item) as PdfArray;
    internal static string? Name(PdfItem? item) => (Value(item) as PdfName)?.Value;
    internal static PdfString? Text(PdfItem? item) => Value(item) as PdfString;
    private static PdfItem? Present(PdfItem? item) => Value(item) is { } value and not PdfNull ? value : null;
    private static long? Integer(PdfItem? item) => Value(item) switch
    {
        PdfInteger integer => integer.Value,
        PdfLongInteger integer => integer.Value,
        _ => null,
    };

    internal static (PdfObjectID Id, PdfObject? Direct) Identity(PdfObject item) =>
        item.Reference is { } reference ? (reference.ObjectID, null) : (default, item);

    private PdfObject? Imported(PdfObject external)
    {
        if (external.Reference is null)
            return null;
        try
        {
            return output.Internals.MapExternalObject(external);
        }
        catch (KeyNotFoundException)
        {
            return null;
        }
    }

    private bool SpendStrings(int count)
    {
        if (count > limits.StringBytes - _stringBytes)
            return false;
        _stringBytes += count;
        return true;
    }

    internal static string Bytes(PdfString text)
    {
        if (text.Encoding != PdfStringEncoding.Unicode && !text.Value.Any(c => c > 255))
            return text.Value;
        return "\xfe\xff" + Encoding.Latin1.GetString(Encoding.BigEndianUnicode.GetBytes(text.Value));
    }

    // One indirect string read at many places yields the same string instance, so a long one is measured
    // and looked up once. Short strings are cheap and may be shared instances such as string.Empty.
    private const int CacheLength = 256;
    private const int SharedNameBytes = 32;
    private readonly Dictionary<string, int> _byteCounts = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, (PdfItem Name, PdfArray Destination)?> _lookups = new(ReferenceEqualityComparer.Instance);
    // The next suffix to try for a name already taken, so later sources do not walk the taken ones again.
    private readonly Dictionary<string, int> _destinationSuffixes = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Kind, string Name), int> _resourceSuffixes = new();
    private readonly Dictionary<PdfDictionary, PdfDictionary?> _actions = new(ReferenceEqualityComparer.Instance);
    // Null when none of the entries of the imported /AA is left.
    private readonly Dictionary<PdfDictionary, PdfDictionary?> _additionalActions = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<PdfDictionary> _rewrittenAnnotations = new(ReferenceEqualityComparer.Instance);

    private int ByteCount(PdfString text)
    {
        if (text.Value.Length < CacheLength)
            return Count(text);
        if (!_byteCounts.TryGetValue(text.Value, out var count))
        {
            count = Count(text);
            _byteCounts.Add(text.Value, count);
        }
        return count;
    }

    internal static int Count(PdfString text) =>
        text.Encoding == PdfStringEncoding.Unicode || text.Value.Any(c => c > 255)
            ? 2 + Encoding.BigEndianUnicode.GetByteCount(text.Value)
            : text.Value.Length;

    private static string DecodeName(string name)
    {
        var decoded = new StringBuilder(name.Length);
        for (var i = name.StartsWith('/') ? 1 : 0; i < name.Length; i++)
        {
            if (name[i] == '#' && i + 2 < name.Length &&
                byte.TryParse(name.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            {
                decoded.Append((char)b);
                i += 2;
            }
            else
                decoded.Append(name[i]);
        }
        return decoded.ToString();
    }

    private static PdfString Raw(string bytes) => new(bytes, PdfStringEncoding.RawEncoding);

    internal static int DestinationLength(string? kind) => kind switch
    {
        "/XYZ" => 5,
        "/Fit" or "/FitB" => 2,
        "/FitH" or "/FitBH" or "/FitV" or "/FitBV" => 3,
        "/FitR" => 6,
        _ => -1,
    };

    private PdfArray? MapDestination(PdfItem? item, IReadOnlyDictionary<PdfObjectID, PdfPage> pages)
    {
        var source = Array(item);
        if (source is null || source.Elements.Count < 2 || source.Elements[0] is not PdfReference reference ||
            !pages.TryGetValue(reference.ObjectID, out var page))
            return null;
        var kind = Name(source.Elements[1]);
        var length = DestinationLength(kind);
        if (length < 0 || source.Elements.Count > length ||
            (kind == "/FitR" && source.Elements.Count != length))
            return null;
        var values = new List<PdfItem>(length) { page.Reference!, new PdfName(kind!) };
        for (var i = 2; i < length; i++)
        {
            var value = i < source.Elements.Count ? Value(source.Elements[i]) : PdfNull.Value;
            if (value is not (PdfInteger or PdfReal) && !(value is PdfNull && kind != "/FitR"))
                return null;
            values.Add(value switch
            {
                PdfInteger integer => new PdfInteger(integer.Value),
                PdfReal real => new PdfReal(real.Value),
                _ => PdfNull.Value,
            });
        }
        var result = new PdfArray(output);
        foreach (var value in values)
            result.Elements.Add(value);
        if (_transforms is not null && _transforms.TryGetValue(reference.ObjectID, out var transform) &&
            !PdfMergePaperFitter.Destination(result, transform))
            return null;
        return result;
    }

    private Dictionary<(bool Legacy, string Bytes), string> ReadDestinations(PdfDictionary catalog,
        IReadOnlyDictionary<PdfObjectID, PdfPage> pages, CancellationToken ct)
    {
        var names = new Dictionary<(bool, string), string>();
        var count = 0;
        // Returns false when the destination is not usable; the key is only built for a usable one.
        bool Register(bool legacy, Func<string> keyOf, PdfItem? item)
        {
            if (count >= limits.NamedDestinations)
                return false;
            if (Dictionary(item) is { } dictionary)
                item = dictionary.Elements["/D"];
            if (MapDestination(item, pages) is not { } destination)
                return false;
            var key = keyOf();
            if (names.ContainsKey((legacy, key)))
                return true;
            var renamed = key;
            var suffix = _destinationSuffixes.GetValueOrDefault(key, 2);
            while (_destinations.ContainsKey(renamed))
                renamed = key + "-" + (suffix++).ToString(CultureInfo.InvariantCulture);
            if (!SpendStrings(renamed.Length))
                return true;
            // Direct short names have bounded size; long names must not be written once per link.
            PdfItem name = Raw(renamed);
            if (renamed.Length >= SharedNameBytes)
            {
                var shared = new PdfStringObject(output, renamed) { Encoding = PdfStringEncoding.RawEncoding };
                output.Internals.AddObject(shared);
                name = shared.Reference!;
            }
            names.Add((legacy, key), renamed);
            _destinations.Add(renamed, (name, destination));
            if (!ReferenceEquals(renamed, key))
                _destinationSuffixes[key] = suffix;
            count++;
            return true;
        }

        if (Dictionary(catalog.Elements["/Names"]) is { } catalogNames &&
            Dictionary(catalogNames.Elements["/Dests"]) is { } tree)
        {
            var seenKeys = new HashSet<string>(ReferenceEqualityComparer.Instance);
            WalkTree(tree, "/Names", pairs =>
            {
                for (var i = 0; i + 1 < pairs.Elements.Count; i += 2)
                {
                    ct.ThrowIfCancellationRequested();
                    // Keys are unique in a name tree; a long key repeated by reference would be converted
                    // and hashed again for every pair.
                    if (Text(pairs.Elements[i]) is { } key && ByteCount(key) <= limits.StringBytes - _stringBytes &&
                        (key.Value.Length < CacheLength || !seenKeys.Contains(key.Value)) &&
                        Register(false, () => Bytes(key), pairs.Elements[i + 1]) && key.Value.Length >= CacheLength)
                        seenKeys.Add(key.Value);
                }
            }, ct);
        }
        if (Dictionary(catalog.Elements["/Dests"]) is { } old)
            foreach (var key in old.Elements.Keys)
            {
                ct.ThrowIfCancellationRequested();
                // The reader has already decoded PDF name escapes in dictionary keys and PdfName.Value.
                if (key.Length - 1 <= limits.StringBytes - _stringBytes)
                    Register(true, () => key[1..], old.Elements[key]);
            }
        return names;
    }

    private void WalkTree(PdfDictionary root, string leaf, Action<PdfArray> pairs, CancellationToken ct,
        Func<int, bool>? takeItems = null) =>
        WalkTree(root, leaf, limits.NameTreeDepth, limits.NameTreeNodes, pairs, ct, takeItems);

    internal static void WalkTree(PdfDictionary root, string leaf, int maxDepth, int maxNodes, Action<PdfArray> pairs,
        CancellationToken ct, Func<int, bool>? takeItems = null)
    {
        var stack = new Stack<(PdfDictionary? Node, PdfArray? Kids, int Index, int Depth)>();
        var visited = new HashSet<(PdfObjectID Id, PdfObject? Direct)>();
        // Shared leaves are read once. Shared /Kids are read again only from a shallower depth,
        // where children cut by the depth limit may fit.
        var expandedLeaves = new HashSet<(PdfObjectID Id, PdfObject? Direct)>();
        var expandedKids = new Dictionary<(PdfObjectID Id, PdfObject? Direct), int>();
        stack.Push((root, null, 0, 1));
        while (stack.TryPop(out var entry))
        {
            ct.ThrowIfCancellationRequested();
            if (takeItems is not null && !takeItems(0))
                return;
            if (entry.Kids is { } children)
            {
                if (entry.Index >= children.Elements.Count)
                    continue;
                if (takeItems is not null && !takeItems(1))
                    return;
                var child = Dictionary(children.Elements[entry.Index]);
                stack.Push((null, children, entry.Index + 1, entry.Depth));
                if (child is not null)
                    stack.Push((child, null, 0, entry.Depth + 1));
                continue;
            }
            if (entry.Depth > maxDepth)
                continue;
            if (visited.Count >= maxNodes)
                return;
            if (!visited.Add(Identity(entry.Node!)))
                continue;
            if (Array(entry.Node!.Elements[leaf]) is { } values && expandedLeaves.Add(Identity(values)))
                pairs(values);
            if (takeItems is not null && !takeItems(0))
                return;
            if (Array(entry.Node.Elements["/Kids"]) is { } kids &&
                (!expandedKids.TryGetValue(Identity(kids), out var depth) || entry.Depth < depth))
            {
                expandedKids[Identity(kids)] = entry.Depth;
                stack.Push((null, kids, 0, entry.Depth));
            }
        }
    }

    private PdfItem? Destination(PdfItem? item, IReadOnlyDictionary<PdfObjectID, PdfPage> pages,
        Dictionary<(bool Legacy, string Bytes), string> names, bool link)
    {
        item = Value(item);
        if (item is PdfArray)
            return MapDestination(item, pages);
        if (item is PdfString textKey && ByteCount(textKey) > limits.StringBytes)
            return null;
        if (item is PdfName nameKey && nameKey.Value.Length - 1 > limits.StringBytes)
            return null;
        // A PdfName and a PdfString never share one string instance, so one cache serves both kinds.
        var value = item switch
        {
            PdfName name => name.Value,
            PdfString text => text.Value,
            _ => null,
        };
        if (value is null)
            return null;
        if (value.Length < CacheLength || !_lookups.TryGetValue(value, out var resolved))
        {
            var key = item is PdfString text ? (false, Bytes(text)) : (true, value[1..]);
            resolved = names.TryGetValue(key, out var found) ? _destinations[found] : null;
            if (value.Length >= CacheLength)
                _lookups.Add(value, resolved);
        }
        if (resolved is not { } hit)
            return null;
        return link ? hit.Name : hit.Destination;
    }

    private void CarryOutlines(PdfDictionary catalog, IReadOnlyDictionary<PdfObjectID, PdfPage> pages,
        Dictionary<(bool Legacy, string Bytes), string> names, List<Outline> into, int depth, int count, CancellationToken ct,
        bool partial)
    {
        if (Dictionary(catalog.Elements["/Outlines"]) is not { } root)
            return;
        var stack = new Stack<(PdfDictionary Source, List<Outline> Into, int Depth)>();
        if (Dictionary(root.Elements["/First"]) is { } first)
            stack.Push((first, into, depth));
        var visited = new HashSet<(PdfObjectID Id, PdfObject? Direct)>();
        while (stack.TryPop(out var entry))
        {
            ct.ThrowIfCancellationRequested();
            if (count >= limits.OutlineItems)
                break;
            if (!visited.Add(Identity(entry.Source)))
                continue;
            if (Dictionary(entry.Source.Elements["/Next"]) is { } next)
                stack.Push((next, entry.Into, entry.Depth));
            if (entry.Depth > limits.OutlineDepth)
                continue;
            var title = Text(entry.Source.Elements["/Title"]);
            if (title is null || !SpendStrings(ByteCount(title)))
                continue;
            var dictionary = new PdfDictionary(output);
            dictionary.Elements["/Title"] = new PdfString(title.Value, title.Encoding);
            var destination = Destination(entry.Source.Elements["/Dest"], pages, names, false);
            if (destination is null && Dictionary(entry.Source.Elements["/A"]) is { } action && Name(action.Elements["/S"]) == "/GoTo")
                destination = Destination(action.Elements["/D"], pages, names, false);
            if (destination is not null)
                dictionary.Elements["/Dest"] = destination;
            if (Array(entry.Source.Elements["/C"]) is { Elements.Count: 3 } color &&
                color.Elements.All(item => Value(item) is PdfInteger or PdfReal))
            {
                var copy = new PdfArray(output);
                foreach (var item in color.Elements)
                    copy.Elements.Add(Value(item)!);
                dictionary.Elements["/C"] = copy;
            }
            if (Value(entry.Source.Elements["/F"]) is PdfInteger style)
                dictionary.Elements["/F"] = new PdfInteger(style.Value);
            var outline = new Outline(dictionary, Value(entry.Source.Elements["/Count"]) is PdfInteger { Value: > 0 })
            {
                Dead = partial && destination is null && (entry.Source.Elements.ContainsKey("/Dest") ||
                    Dictionary(entry.Source.Elements["/A"]) is { } target && Name(target.Elements["/S"]) == "/GoTo"),
            };
            entry.Into.Add(outline);
            count++;
            if (Dictionary(entry.Source.Elements["/First"]) is { } child)
                stack.Push((child, outline.Children, entry.Depth + 1));
        }
    }

    private void CarryLinks(PdfDocument source, IReadOnlyDictionary<PdfObjectID, PdfPage> pages,
        Dictionary<(bool Legacy, string Bytes), string> names, CancellationToken ct, bool partial)
    {
        IEnumerable<(PdfDictionary Original, PdfDictionary Imported)> Pairs(PdfPage page)
        {
            if (partial)
            {
                if (pages.ContainsKey(page.Reference!.ObjectID) &&
                    _sourceAnnotations[source].TryGetValue(page.Reference.ObjectID, out var pairs))
                    foreach (var pair in pairs)
                    {
                        ct.ThrowIfCancellationRequested();
                        yield return pair;
                    }
                yield break;
            }
            if (Array(page.Elements["/Annots"]) is not { } annotations ||
                Array(pages[page.Reference!.ObjectID].Elements["/Annots"]) is not { } imported)
                yield break;
            for (var i = 0; i < annotations.Elements.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (Dictionary(annotations.Elements[i]) is not { } annotation)
                    continue;
                var mapped = Imported(annotation) as PdfDictionary;
                mapped ??= i < imported.Elements.Count ? Dictionary(imported.Elements[i]) : null;
                if (mapped is not null)
                    yield return (annotation, mapped);
            }
        }
        foreach (var page in source.Pages)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var (annotation, mapped) in Pairs(page))
            {
                ct.ThrowIfCancellationRequested();
                var subtype = Name(annotation.Elements["/Subtype"]);
                if (subtype == "/FileAttachment")
                    RememberAttachment(source, annotation, mapped, ct);
                var link = subtype == "/Link";
                if (!link && subtype != "/Widget")
                    continue;
                // An /Annots array may list one annotation many times; rewriting it again would copy its action again.
                if (!_rewrittenAnnotations.Add(mapped))
                    continue;
                if (link && annotation.Elements.ContainsKey("/Dest"))
                {
                    var destination = Destination(annotation.Elements["/Dest"], pages, names, true);
                    if (destination is not null)
                        mapped.Elements["/Dest"] = destination;
                    else
                    {
                        mapped.Elements.Remove("/Dest");
                        if (partial)
                            _rejectedLinks.Add(mapped);
                    }
                }
                if (Dictionary(annotation.Elements["/A"]) is { } action && Name(action.Elements["/S"]) == "/GoTo")
                {
                    if (RewriteGoTo(action, Dictionary(mapped.Elements["/A"]), pages, names) is { } rewritten)
                        mapped.Elements["/A"] = rewritten.Reference;
                    else
                    {
                        mapped.Elements.Remove("/A");
                        // A button without its jump is still a field; a link without one is nothing.
                        if (partial && link)
                            _rejectedLinks.Add(mapped);
                    }
                }
                if (!link)
                    RewriteAdditionalActions(annotation, mapped, pages, names, ct);
            }
        }
    }

    // The rewritten action, or null when its destination doesn't resolve. Annotations sharing one action share the
    // result; copying it per annotation would write a large direct /Next graph once per annotation.
    private PdfDictionary? RewriteGoTo(PdfDictionary action, PdfDictionary? imported,
        IReadOnlyDictionary<PdfObjectID, PdfPage> pages, Dictionary<(bool Legacy, string Bytes), string> names)
    {
        if (imported is not null && _actions.TryGetValue(imported, out var done))
            return done;
        PdfDictionary? copy = null;
        if (Destination(action.Elements["/D"], pages, names, true) is { } destination)
        {
            // A fresh dictionary, as the imported action may be shared; its other entries such as /Next are already
            // output objects and stay.
            copy = new PdfDictionary(output);
            if (imported is not null)
                foreach (var entry in imported.Elements)
                    copy.Elements[entry.Key] = entry.Value;
            copy.Elements["/S"] = new PdfName("/GoTo");
            copy.Elements["/D"] = destination;
            output.Internals.AddObject(copy);
        }
        if (imported is not null)
            _actions.Add(imported, copy);
        return copy;
    }

    // Writers also store a button's jump under /AA (LibreOffice in /D, dvipdfmx in /U). The imported dictionary may be
    // shared with a parent field, whose own actions stay, so the rewritten entries go into a copy.
    private void RewriteAdditionalActions(PdfDictionary annotation, PdfDictionary mapped,
        IReadOnlyDictionary<PdfObjectID, PdfPage> pages, Dictionary<(bool Legacy, string Bytes), string> names,
        CancellationToken ct)
    {
        if (Dictionary(annotation.Elements["/AA"]) is not { } source ||
            Dictionary(mapped.Elements["/AA"]) is not { } imported)
            return;
        if (!_additionalActions.TryGetValue(imported, out var result))
        {
            result = imported;
            PdfDictionary? copy = null;
            foreach (var key in source.Elements.Keys.ToArray())
            {
                ct.ThrowIfCancellationRequested();
                if (Dictionary(source.Elements[key]) is not { } action || Name(action.Elements["/S"]) != "/GoTo")
                    continue;
                if (copy is null)
                {
                    copy = new PdfDictionary(output);
                    foreach (var entry in imported.Elements)
                        copy.Elements[entry.Key] = entry.Value;
                }
                if (RewriteGoTo(action, Dictionary(imported.Elements[key]), pages, names) is { } rewritten)
                    copy.Elements[key] = rewritten.Reference;
                else
                    copy.Elements.Remove(key);
            }
            if (copy is not null)
            {
                result = copy.Elements.Count > 0 ? copy : null;
                if (result is not null)
                    output.Internals.AddObject(result);
            }
            _additionalActions.Add(imported, result);
        }
        if (result is null)
            mapped.Elements.Remove("/AA");
        else if (!ReferenceEquals(result, imported))
            mapped.Elements["/AA"] = result.Reference;
    }

    private void CarryFields(PdfDictionary catalog, CancellationToken ct, HashSet<PdfDictionary>? widgets)
    {
        if (Dictionary(catalog.Elements["/AcroForm"]) is not { } form)
            return;
        _needAppearances |= Value(form.Elements["/NeedAppearances"]) is PdfBoolean { Value: true };
        if (Array(form.Elements["/Fields"]) is not { } fields)
            return;
        var visited = new HashSet<(PdfObjectID Id, PdfObject? Direct)>();
        var expanded = new HashSet<(PdfObjectID Id, PdfObject? Direct)>();
        var prepared = new List<(PdfDictionary Root, PdfDictionary Imported, List<PdfDictionary> Nodes)>();
        // Names a field's own /DR uses (LibreOffice writes one) are kept free when form resources are renamed.
        var localNames = new HashSet<(string Kind, string Name)>();
        var collected = new HashSet<(string Kind, (PdfObjectID Id, PdfObject? Direct) Dictionary)>();
        var fieldItems = 0;
        foreach (var item in fields.Elements)
        {
            ct.ThrowIfCancellationRequested();
            if (item is not PdfReference || Dictionary(item) is not { } root)
                continue;
            var stack = new Stack<(PdfDictionary Field, PdfDictionary? Parent, int Depth, string? Type)>();
            var nodes = new List<PdfDictionary>();
            stack.Push((root, null, 1, null));
            var valid = true;
            var signature = false;
            while (stack.TryPop(out var entry))
            {
                ct.ThrowIfCancellationRequested();
                if (++fieldItems > limits.FieldItems || entry.Depth > limits.FieldDepth || !visited.Add(Identity(entry.Field)) ||
                    (entry.Parent is null ? Value(entry.Field.Elements["/Parent"]) is not (null or PdfNull) :
                        !ReferenceEquals(Dictionary(entry.Field.Elements["/Parent"]), entry.Parent)) ||
                    (entry.Field.Elements.ContainsKey("/T") && Text(entry.Field.Elements["/T"]) is null))
                {
                    valid = false;
                    break;
                }
                var type = Name(entry.Field.Elements["/FT"]) ?? entry.Type;
                signature |= type == "/Sig";
                nodes.Add(entry.Field);
                if (entry.Field.Elements.ContainsKey("/Kids"))
                {
                    // A /Kids array shared by two fields gives its children two parents.
                    if (Array(entry.Field.Elements["/Kids"]) is not { } kids || !expanded.Add(Identity(kids)))
                    {
                        valid = false;
                        break;
                    }
                    for (var i = kids.Elements.Count - 1; i >= 0; i--)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (kids.Elements[i] is not PdfReference || Dictionary(kids.Elements[i]) is not { } child ||
                            visited.Contains(Identity(child)))
                        {
                            valid = false;
                            break;
                        }
                        stack.Push((child, entry.Field, entry.Depth + 1, type));
                    }
                    if (!valid)
                        break;
                }
            }
            if (!valid || signature || Imported(root) is not PdfDictionary imported)
                continue;
            if (widgets is not null)
            {
                var kept = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
                for (var i = nodes.Count - 1; i >= 0; i--)
                {
                    ct.ThrowIfCancellationRequested();
                    if (Imported(nodes[i]) is not PdfDictionary mapped)
                        continue;
                    if (Array(mapped.Elements["/Kids"]) is { } kids)
                    {
                        var remaining = new PdfArray(output);
                        foreach (var kid in kids.Elements)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (Dictionary(kid) is { } child && kept.Contains(child))
                                remaining.Elements.Add(kid);
                        }
                        mapped.Elements["/Kids"] = remaining;
                        if (remaining.Elements.Count > 0)
                            kept.Add(mapped);
                    }
                    else if (widgets.Contains(mapped))
                        kept.Add(mapped);
                }
                if (!kept.Contains(imported))
                    continue;
            }
            foreach (var node in nodes)
                if (Dictionary(node.Elements["/DR"]) is { } local)
                    foreach (var kind in ResourceKinds)
                        if (Dictionary(local.Elements[kind]) is { } own && collected.Add((kind, Identity(own))))
                            foreach (var key in own.Elements.Keys)
                            {
                                ct.ThrowIfCancellationRequested();
                                localNames.Add((kind, key));
                            }
            prepared.Add((root, imported, nodes));
        }

        var resourceNames = CarryResources(Dictionary(form.Elements["/DR"]), localNames, ct);
        var cache = new Dictionary<(string Value, PdfStringEncoding Encoding), PdfString>();
        var candidates = new List<(string? Name, PdfDictionary Field)>();
        var appearanceBytes = 0;
        var aliased = new HashSet<(string Kind, (PdfObjectID Id, PdfObject? Direct) Dictionary)>();
        foreach (var (root, imported, nodes) in prepared)
        {
            ct.ThrowIfCancellationRequested();
            var writes = new List<(PdfDictionary Field, PdfString Appearance)>();
            var bytes = 0;
            foreach (var node in nodes)
            {
                ct.ThrowIfCancellationRequested();
                var appearance = Text(node.Elements["/DA"]);
                if (ReferenceEquals(node, root) && !node.Elements.ContainsKey("/DA"))
                    appearance = Text(form.Elements["/DA"]);
                if (appearance is null || ByteCount(appearance) > limits.AppearanceLength ||
                    Imported(node) is not PdfDictionary mapped)
                    continue;
                var key = (appearance.Value, appearance.Encoding);
                if (!cache.TryGetValue(key, out var rewritten))
                {
                    rewritten = RewriteAppearance(appearance, resourceNames, ct);
                    cache.Add(key, rewritten);
                }
                bytes += ByteCount(rewritten);
                if (bytes > limits.AppearanceBytes - appearanceBytes)
                    break;
                writes.Add((mapped, rewritten));
            }
            if (bytes > limits.AppearanceBytes - appearanceBytes)
                continue;
            appearanceBytes += bytes;
            foreach (var (field, appearance) in writes)
            {
                ct.ThrowIfCancellationRequested();
                field.Elements["/DA"] = appearance;
            }
            // Some writers (LibreOffice) also put a /DR on the field itself, and viewers such as poppler look the
            // /DA names up there first; give the renamed names the same resources in that dictionary too. A kid
            // that inherits its /DA needs them as much as a field with its own.
            foreach (var node in nodes)
            {
                ct.ThrowIfCancellationRequested();
                if (Imported(node) is not PdfDictionary field ||
                    Dictionary(field.Elements["/DR"]) is not { } local)
                    continue;
                foreach (var kind in ResourceKinds)
                {
                    if (Dictionary(local.Elements[kind]) is not { } own || !aliased.Add((kind, Identity(own))))
                        continue;
                    foreach (var name in own.Elements.Keys.ToArray())
                    {
                        ct.ThrowIfCancellationRequested();
                        if (resourceNames.TryGetValue((kind, name), out var renamed) && renamed != name &&
                            !own.Elements.ContainsKey(renamed))
                            own.Elements[renamed] = own.Elements[name];
                    }
                }
            }
            if (!root.Elements.ContainsKey("/Q") && Value(form.Elements["/Q"]) is PdfInteger alignment)
                imported.Elements["/Q"] = new PdfInteger(alignment.Value);
            candidates.Add((Text(root.Elements["/T"])?.Value, imported));
        }

        // Names this source adds; names of earlier sources stay in _fieldNames and are not copied.
        var reserved = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, _) in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (name is not null && !_fieldNames.Contains(name))
                reserved.Add(name);
        }
        PdfDictionary? prefix = null;
        PdfArray? prefixedKids = null;
        foreach (var (name, field) in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (field.Reference is null)
                output.Internals.AddObject(field);
            if (name is not null && _fieldNames.Contains(name))
            {
                if (prefix is null)
                {
                    var basis = _filePosition.ToString(CultureInfo.InvariantCulture);
                    var prefixName = basis;
                    for (var suffix = 2; reserved.Contains(prefixName) || _fieldNames.Contains(prefixName); suffix++)
                        prefixName = basis + "_" + suffix.ToString(CultureInfo.InvariantCulture);
                    prefix = new PdfDictionary(output);
                    prefixedKids = new PdfArray(output);
                    prefix.Elements["/T"] = new PdfString(prefixName);
                    prefix.Elements["/Kids"] = prefixedKids;
                    output.Internals.AddObject(prefix);
                    _fields.Elements.Add(prefix.Reference!);
                    reserved.Add(prefixName);
                }
                field.Elements["/Parent"] = prefix.Reference;
                prefixedKids!.Elements.Add(field.Reference!);
            }
            else
                _fields.Elements.Add(field.Reference!);
        }
        _fieldNames.UnionWith(reserved);
    }

    private Dictionary<(string Kind, string Name), string> CarryResources(PdfDictionary? source,
        HashSet<(string Kind, string Name)> localNames, CancellationToken ct)
    {
        // Also after a resource limit stops the copy: the resources already carried keep their defaults.
        var names = CopyResources(source, localNames, ct);
        KeepDefaultSpaces(names);
        return names;
    }

    private Dictionary<(string Kind, string Name), string> CopyResources(PdfDictionary? source,
        HashSet<(string Kind, string Name)> localNames, CancellationToken ct)
    {
        var names = new Dictionary<(string, string), string>();
        if (source is null)
            return names;
        var copied = new Dictionary<PdfObject, PdfObject>(ReferenceEqualityComparer.Instance);
        var objectCount = 0;
        var scalarBytes = 0;
        // Entries read while checking resources, kept or left out, so a wide shared array is not read again per resource.
        var work = 0;
        foreach (var kind in ResourceKinds)
        {
            ct.ThrowIfCancellationRequested();
            if (Dictionary(source.Elements[kind]) is not { } resources)
                continue;
            var target = Dictionary(_resources.Elements[kind]) ?? new PdfDictionary(output);
            var reserved = new HashSet<string>(resources.Elements.Keys, StringComparer.Ordinal);
            foreach (var key in resources.Elements.Keys)
            {
                ct.ThrowIfCancellationRequested();
                var value = Value(resources.Elements[key]);
                if (kind == "/ColorSpace" ? value is not (PdfName or PdfArray) : value is not PdfDictionary)
                    continue;
                // Preflight the whole resource before allocating or linking any output objects.
                var pending = new Stack<PdfItem>();
                var graph = new List<PdfObject>();
                var visited = new HashSet<(PdfObjectID Id, PdfObject? Direct)>();
                // Strings and names are copied as direct values at every use, so their bytes are budgeted
                // per use; a resource that leads to a page would copy the page graph outside the page tree.
                var bytes = 0;
                var page = false;
                pending.Push(value);
                while (pending.TryPop(out var item))
                {
                    ct.ThrowIfCancellationRequested();
                    item = Value(item)!;
                    bytes += item switch
                    {
                        PdfString text => ByteCount(text),
                        PdfName name => name.Value.Length,
                        _ => 0,
                    };
                    if (bytes > limits.ResourceBytes - scalarBytes)
                        return names;
                    if (item is not (PdfDictionary or PdfArray) || item is not PdfObject obj ||
                        copied.ContainsKey(obj) || !visited.Add(Identity(obj)))
                        continue;
                    if (obj is PdfDictionary { } typed && Name(typed.Elements["/Type"]) is "/Page" or "/Pages" or "/Catalog")
                    {
                        page = true;
                        break;
                    }
                    graph.Add(obj);
                    if (graph.Count > limits.ResourceObjects - objectCount)
                        return names;
                    work += obj is PdfDictionary entries ? entries.Elements.Count : ((PdfArray)obj).Elements.Count;
                    if (work > limits.ResourceItems)
                        return names;
                    if (obj is PdfDictionary dictionary)
                        foreach (var entry in dictionary.Elements)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (dictionary.Stream is null || entry.Key != "/Length")
                                pending.Push(entry.Value!);
                        }
                    else if (obj is PdfArray array)
                        foreach (var entry in array.Elements)
                        {
                            ct.ThrowIfCancellationRequested();
                            pending.Push(entry);
                        }
                }
                if (page)
                {
                    // Count the work of a resource that is left out too, so a shared graph is not walked again
                    // for every resource that leads into it.
                    objectCount += graph.Count;
                    scalarBytes += bytes;
                    continue;
                }
                foreach (var obj in graph)
                {
                    ct.ThrowIfCancellationRequested();
                    PdfObject clone = obj is PdfDictionary ? new PdfDictionary(output) : new PdfArray(output);
                    if (obj.Reference is not null)
                        output.Internals.AddObject(clone);
                    copied.Add(obj, clone);
                }
                PdfItem Copy(PdfItem item)
                {
                    var direct = Value(item) ?? PdfNull.Value;
                    if (direct is PdfObject obj && copied.TryGetValue(obj, out var clone))
                        return item is PdfReference ? clone.Reference! : clone;
                    return direct;
                }
                foreach (var obj in graph)
                {
                    ct.ThrowIfCancellationRequested();
                    if (obj is PdfDictionary dictionary)
                    {
                        var clone = (PdfDictionary)copied[obj];
                        foreach (var entry in dictionary.Elements)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (dictionary.Stream is null || entry.Key != "/Length")
                                clone.Elements[entry.Key] = Copy(entry.Value!);
                        }
                        if (dictionary.Stream is not null)
                            clone.CreateStream((byte[])dictionary.Stream.Value.Clone());
                    }
                    else if (obj is PdfArray array)
                    {
                        var clone = (PdfArray)copied[obj];
                        foreach (var entry in array.Elements)
                        {
                            ct.ThrowIfCancellationRequested();
                            clone.Elements.Add(Copy(entry));
                        }
                    }
                }
                objectCount += graph.Count;
                scalarBytes += bytes;
                var renamed = key;
                // A default colour space silently replaces a device space for every field of the merged form, so it
                // always gets a plain name, and this source's /DA selects it explicitly (RewriteAppearance).
                if (target.Elements.ContainsKey(renamed) || (kind == "/ColorSpace" && DefaultSpaces.ContainsValue(key)))
                {
                    // Only suffixes already in the merged dictionary stay taken for later sources; names this
                    // source reserves are free again for the next one.
                    var suffix = _resourceSuffixes.GetValueOrDefault((kind, key), 2);
                    while (target.Elements.ContainsKey(Suffixed(key, suffix)))
                        suffix++;
                    _resourceSuffixes[(kind, key)] = suffix;
                    do
                        renamed = Suffixed(key, suffix++);
                    while (reserved.Contains(renamed) || localNames.Contains((kind, renamed)) || target.Elements.ContainsKey(renamed));
                }
                target.Elements[renamed] = Copy(resources.Elements[key]!);
                _resources.Elements[kind] = target;
                names.Add((kind, key), renamed);
            }
        }
        return names;
    }

    // A moved default space must still replace its device space wherever this source's colour space resources
    // name that device space: a plain alias such as /CS1 /DeviceRGB, or the base or alternate of an
    // /Indexed, /Pattern, /Separation or /DeviceN array, also as the /ColorSpace of a shading pattern's shading,
    // which has no resources of its own. Tiling patterns resolve defaults in their own /Resources.
    private void KeepDefaultSpaces(Dictionary<(string Kind, string Name), string> names)
    {
        if (Dictionary(_resources.Elements["/ColorSpace"]) is not { } spaces)
            return;
        var defaults = new Dictionary<string, PdfItem>(StringComparer.Ordinal);
        foreach (var (device, space) in DefaultSpaces)
            if (names.TryGetValue(("/ColorSpace", space), out var moved) && spaces.Elements[moved] is { } value)
            {
                // Shared by reference, so a large default array is written once however many aliases use it.
                if (value is PdfObject { Reference: null } direct)
                {
                    output.Internals.AddObject(direct);
                    spaces.Elements[moved] = direct.Reference;
                }
                defaults[device] = spaces.Elements[moved]!;
            }
        if (defaults.Count == 0)
            return;
        // Carried objects may also be used by a tiling pattern's own resources, where a device space follows that
        // pattern's defaults, so a default is applied to a copy made once per object, never to the object itself.
        var kept = new Dictionary<PdfObject, PdfItem?>(ReferenceEqualityComparer.Instance);
        PdfItem Indirect(PdfObject copy)
        {
            output.Internals.AddObject(copy);
            return copy.Reference!;
        }
        // A plain device name, or an array whose base or alternate slot leads to one. ISO 32000 allows at most
        // /Pattern, then /Indexed, then /Separation or /DeviceN above the device space, so three arrays are followed.
        PdfItem? Kept(PdfItem? item, int depth = 0)
        {
            var value = Value(item);
            if (value is PdfName device)
                return defaults.TryGetValue(device.Value, out var alias) ? alias : null;
            if (depth >= 3 || value is not PdfArray array)
                return null;
            if (kept.TryGetValue(array, out var done))
                return done;
            kept[array] = null;
            var slot = Name(array.Elements.Count > 0 ? array.Elements[0] : null) switch
            {
                "/Indexed" or "/Pattern" => 1,
                "/Separation" or "/DeviceN" => 2,
                _ => -1,
            };
            if (slot < 0 || slot >= array.Elements.Count || Kept(array.Elements[slot], depth + 1) is not { } inner)
                return null;
            var copy = new PdfArray(output);
            foreach (var entry in array.Elements)
                copy.Elements.Add(entry);
            copy.Elements[slot] = inner;
            return kept[array] = Indirect(copy);
        }
        // One memo per replaced key: a dictionary used both as a pattern and as a shading needs both copies.
        var keptDictionaries = new Dictionary<string, Dictionary<PdfObject, PdfItem?>>(StringComparer.Ordinal);
        PdfItem? KeptDictionary(PdfDictionary dictionary, string key, Func<PdfItem?, PdfItem?> keep)
        {
            if (!keptDictionaries.TryGetValue(key, out var memo))
                keptDictionaries[key] = memo = new Dictionary<PdfObject, PdfItem?>(ReferenceEqualityComparer.Instance);
            if (memo.TryGetValue(dictionary, out var done))
                return done;
            memo[dictionary] = null;
            if (keep(dictionary.Elements[key]) is not { } replacement)
                return null;
            var copy = new PdfDictionary(output);
            foreach (var entry in dictionary.Elements)
                if (dictionary.Stream is null || entry.Key != "/Length")
                    copy.Elements[entry.Key] = entry.Value;
            // Mesh shadings (types 4 to 7) keep their data in the stream.
            if (dictionary.Stream is not null)
                copy.CreateStream((byte[])dictionary.Stream.Value.Clone());
            copy.Elements[key] = replacement;
            return memo[dictionary] = Indirect(copy);
        }
        var patterns = Dictionary(_resources.Elements["/Pattern"]);
        foreach (var ((kind, name), renamed) in names)
        {
            if (kind == "/ColorSpace" && !DefaultSpaces.ContainsValue(name) && Kept(spaces.Elements[renamed]) is { } alias)
                spaces.Elements[renamed] = alias;
            else if (kind == "/Pattern" && Dictionary(patterns?.Elements[renamed]) is { } pattern &&
                Value(pattern.Elements["/PatternType"]) is PdfInteger { Value: 2 } &&
                KeptDictionary(pattern, "/Shading", shading =>
                    Dictionary(shading) is { } dictionary ? KeptDictionary(dictionary, "/ColorSpace", space => Kept(space)) : null) is { } copy)
                patterns!.Elements[renamed] = copy;
        }
    }

    private static readonly Dictionary<string, string> DefaultSpaces = new(StringComparer.Ordinal)
    {
        ["/DeviceGray"] = "/DefaultGray",
        ["/DeviceRGB"] = "/DefaultRGB",
        ["/DeviceCMYK"] = "/DefaultCMYK",
    };

    // Device colour operators and their colour space, operand count and general replacement operator.
    private static readonly Dictionary<string, (string Space, int Operands, string Operator)> DeviceColours = new(StringComparer.Ordinal)
    {
        ["g"] = ("/DeviceGray", 1, "sc"),
        ["G"] = ("/DeviceGray", 1, "SC"),
        ["rg"] = ("/DeviceRGB", 3, "sc"),
        ["RG"] = ("/DeviceRGB", 3, "SC"),
        ["k"] = ("/DeviceCMYK", 4, "sc"),
        ["K"] = ("/DeviceCMYK", 4, "SC"),
    };

    private static string Encoded(string name)
    {
        var result = new StringBuilder(name.Length + 1).Append('/');
        foreach (var c in name.AsSpan(1))
            if (c < 33 || c > 126 || Delimiter(c) || c == '#')
                result.Append('#').Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
            else
                result.Append(c);
        return result.ToString();
    }

    private static string Suffixed(string key, int suffix) => key + "_" + suffix.ToString(CultureInfo.InvariantCulture);

    private readonly record struct Token(int Start, int Length, string? Name, string? Word);

    private static bool White(char c) => c is '\0' or '\t' or '\n' or '\f' or '\r' or ' ';
    private static bool Delimiter(char c) => White(c) || c is '(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '/' or '%';

    internal static PdfString ScaleAppearance(PdfString source, double scale) =>
        RewriteAppearance(source, new(), CancellationToken.None, scale);

    private static PdfString RewriteAppearance(PdfString source, Dictionary<(string Kind, string Name), string> names,
        CancellationToken ct, double? scale = null)
    {
        var text = source.Value;
        var operands = new List<Token>();
        var changes = new List<(int Start, int Length, string Text)>();
        var compositeDepth = 0;
        string? Default(string device) =>
            names.TryGetValue(("/ColorSpace", DefaultSpaces[device]), out var renamed) ? renamed : null;
        for (var i = 0; i < text.Length;)
        {
            ct.ThrowIfCancellationRequested();
            if (White(text[i]))
            {
                i++;
                continue;
            }
            if (text[i] == '%')
            {
                while (i < text.Length && text[i] is not ('\r' or '\n'))
                    i++;
                continue;
            }
            var start = i;
            string? name = null;
            string? word = null;
            if (text[i] == '/')
            {
                while (++i < text.Length && !Delimiter(text[i])) { }
                name = "/" + DecodeName(text[start..i]);
            }
            else if (text[i] == '(')
            {
                var depth = 1;
                for (i++; i < text.Length && depth > 0; i++)
                {
                    if (text[i] == '\\')
                        i++;
                    else if (text[i] == '(')
                        depth++;
                    else if (text[i] == ')')
                        depth--;
                }
                if (depth != 0)
                    return new PdfString(source.Value, source.Encoding);
            }
            else if (text[i] == '<' && (i + 1 >= text.Length || text[i + 1] != '<'))
            {
                for (i++; i < text.Length && text[i] != '>'; i++)
                    if (!White(text[i]) && !Uri.IsHexDigit(text[i]))
                        return new PdfString(source.Value, source.Encoding);
                if (i == text.Length)
                    return new PdfString(source.Value, source.Encoding);
                i++;
            }
            else if (Delimiter(text[i]))
            {
                // Composite operands are legal, but are not resource-name operands.
                if (scale is not null)
                {
                    if (text[i] is '[' or '{' || text[i] == '<' && i + 1 < text.Length && text[i + 1] == '<')
                    {
                        compositeDepth++;
                        if (text[i] == '<')
                            i++;
                    }
                    else if (text[i] is ']' or '}' || text[i] == '>' && i + 1 < text.Length && text[i + 1] == '>')
                    {
                        compositeDepth--;
                        if (text[i] == '>')
                            i++;
                    }
                }
                i++;
            }
            else
            {
                while (i < text.Length && !Delimiter(text[i]))
                    i++;
                var value = text[start..i];
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _) &&
                    value is not ("true" or "false" or "null"))
                    word = value;
            }
            var token = new Token(start, i - start, name, word);
            if (scale is not null && compositeDepth != 0)
            {
                operands.Clear();
                continue;
            }
            if (word is null)
            {
                operands.Add(token);
                continue;
            }
            var kind = word switch
            {
                "Tf" => "/Font",
                "cs" or "CS" => "/ColorSpace",
                "scn" or "SCN" => "/Pattern",
                "gs" => "/ExtGState",
                _ => null,
            };
            var index = operands.Count - (word == "Tf" ? 2 : 1);
            // Device colour spaces and /Pattern are built-in names for cs and CS, not resource names; a device space
            // this source had a default for selects that default by its new name.
            if (kind == "/ColorSpace" && index >= 0 && operands[index].Name is "/DeviceGray" or "/DeviceRGB" or "/DeviceCMYK" or "/Pattern")
            {
                if (operands[index].Name is { } device && DefaultSpaces.ContainsKey(device) && Default(device) is { } space)
                    changes.Add((operands[index].Start, operands[index].Length, Encoded(space)));
                kind = null;
            }
            if (kind is not null && index >= 0 && operands[index] is { Name: { } resource } operand &&
                names.TryGetValue((kind, resource), out var renamed) && renamed != resource)
                changes.Add((operand.Start, operand.Length, Encoded(renamed)));
            if (word == "Tf" && scale is { } factor && index >= 0 && operands[index].Name is not null &&
                double.TryParse(text.AsSpan(operands[index + 1].Start, operands[index + 1].Length), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var size) && double.IsFinite(size) && size >= 0)
            {
                var changed = size * factor;
                if (!double.IsFinite(changed) || size > 0 && changed <= 0)
                    throw new InvalidDataException("Invalid scaled font size.");
                changes.Add((operands[index + 1].Start, operands[index + 1].Length, PdfMergePaperFitter.NumberText(changed)));
            }
            if (DeviceColours.TryGetValue(word, out var colour) && operands.Count == colour.Operands &&
                Default(colour.Space) is { } replacement)
            {
                changes.Add((operands[0].Start, 0, Encoded(replacement) + (colour.Operator == "sc" ? " cs " : " CS ")));
                changes.Add((token.Start, token.Length, colour.Operator));
            }
            operands.Clear();
        }
        if (changes.Count == 0)
            return new PdfString(source.Value, source.Encoding);
        var result = new StringBuilder(text.Length);
        var position = 0;
        foreach (var (start, length, replacement) in changes)
        {
            ct.ThrowIfCancellationRequested();
            result.Append(text, position, start - position);
            result.Append(replacement);
            position = start + length;
        }
        result.Append(text, position, text.Length - position);
        return new PdfString(result.ToString(), source.Encoding);
    }

    internal void Write(CancellationToken ct)
    {
        var prune = new Stack<(List<Outline> Items, bool Finish)>();
        prune.Push((_outlines, false));
        while (prune.TryPop(out var branch))
        {
            ct.ThrowIfCancellationRequested();
            if (branch.Finish)
            {
                // A dead destination may still head a useful group; only empty dead branches disappear.
                branch.Items.RemoveAll(outline =>
                {
                    ct.ThrowIfCancellationRequested();
                    return outline.Dead && outline.Children.Count == 0;
                });
                continue;
            }
            prune.Push((branch.Items, true));
            foreach (var outline in branch.Items)
            {
                ct.ThrowIfCancellationRequested();
                if (outline.Children.Count > 0)
                    prune.Push((outline.Children, false));
            }
        }
        var catalog = output.Internals.Catalog;
        if (_destinations.Count > 0 || _attachments.Count > 0)
        {
            var names = new PdfDictionary(output);
            if (_destinations.Count > 0)
            {
                var pairs = new PdfArray(output);
                foreach (var value in _destinations.Values)
                {
                    ct.ThrowIfCancellationRequested();
                    pairs.Elements.Add(value.Name);
                    pairs.Elements.Add(value.Destination);
                }
                var tree = new PdfDictionary(output);
                tree.Elements["/Names"] = pairs;
                names.Elements["/Dests"] = tree;
            }
            if (_attachments.Count > 0)
            {
                var pairs = new PdfArray(output);
                foreach (var value in _attachments.Values)
                {
                    ct.ThrowIfCancellationRequested();
                    pairs.Elements.Add(value.Name);
                    pairs.Elements.Add(value.Specification.Reference!);
                }
                var tree = new PdfDictionary(output);
                tree.Elements["/Names"] = pairs;
                names.Elements["/EmbeddedFiles"] = tree;
            }
            catalog.Elements["/Names"] = names;
        }
        if (_outlines.Count > 0)
        {
            var root = new PdfDictionary(output);
            root.Elements["/Type"] = new PdfName("/Outlines");
            output.Internals.AddObject(root);
            var stack = new Stack<(PdfDictionary Parent, List<Outline> Children, bool Finish)>();
            stack.Push((root, _outlines, false));
            while (stack.TryPop(out var entry))
            {
                ct.ThrowIfCancellationRequested();
                if (entry.Finish)
                {
                    var visible = 0;
                    foreach (var child in entry.Children)
                    {
                        ct.ThrowIfCancellationRequested();
                        child.VisibleChildren = child.Children.Sum(c => 1 + (c.Opened ? c.VisibleChildren : 0));
                        if (child.Children.Count > 0)
                            child.Dictionary.Elements["/Count"] = new PdfInteger(child.Opened ? child.VisibleChildren : -child.VisibleChildren);
                        visible += 1 + (child.Opened ? child.VisibleChildren : 0);
                    }
                    if (ReferenceEquals(entry.Parent, root))
                        root.Elements["/Count"] = new PdfInteger(visible);
                    continue;
                }
                stack.Push((entry.Parent, entry.Children, true));
                for (var i = 0; i < entry.Children.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var child = entry.Children[i];
                    output.Internals.AddObject(child.Dictionary);
                }
                for (var i = 0; i < entry.Children.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var child = entry.Children[i];
                    child.Dictionary.Elements["/Parent"] = entry.Parent.Reference;
                    if (i > 0)
                        child.Dictionary.Elements["/Prev"] = entry.Children[i - 1].Dictionary.Reference;
                    if (i + 1 < entry.Children.Count)
                        child.Dictionary.Elements["/Next"] = entry.Children[i + 1].Dictionary.Reference;
                    if (child.Children.Count > 0)
                        stack.Push((child.Dictionary, child.Children, false));
                }
                entry.Parent.Elements["/First"] = entry.Children[0].Dictionary.Reference;
                entry.Parent.Elements["/Last"] = entry.Children[^1].Dictionary.Reference;
            }
            catalog.Elements["/Outlines"] = root.Reference;
        }
        if (_fields.Elements.Count > 0)
        {
            var form = new PdfDictionary(output);
            form.Elements["/Fields"] = _fields;
            if (_resources.Elements.Count > 0)
                form.Elements["/DR"] = _resources;
            if (_needAppearances)
                form.Elements["/NeedAppearances"] = new PdfBoolean(true);
            output.Internals.AddObject(form);
            catalog.Elements["/AcroForm"] = form.Reference;
        }
        if (_anyLabels)
        {
            var nums = new PdfArray(output);
            var remaining = limits.StringBytes;
            Page? previous = null;
            var previousIndex = 0;
            for (var index = 0; index < _labels.Count;)
            {
                ct.ThrowIfCancellationRequested();
                var page = _labels[index];
                var end = index + 1;
                while (end < _labels.Count && Joins(page, _labels[end], end - index))
                {
                    ct.ThrowIfCancellationRequested();
                    end++;
                }
                if (page.Prefix is { Value.Length: > 0 } prefix)
                {
                    var cost = ByteCount(prefix);
                    if (cost <= remaining)
                        remaining -= cost;
                    else
                        page = page with { Prefix = null, TextId = 0 };
                }
                if (previous is null || !Joins(previous, page, index - previousIndex))
                {
                    var section = new PdfDictionary(output);
                    if (page.Style is not null)
                    {
                        section.Elements["/S"] = new PdfName(page.Style);
                        if (page.Number != 1)
                            section.Elements["/St"] = new PdfInteger(page.Number);
                    }
                    if (page.Prefix is { Value.Length: > 0 } text)
                        section.Elements["/P"] = new PdfString(text.Value, text.Encoding);
                    nums.Elements.Add(new PdfInteger(index));
                    nums.Elements.Add(section);
                    previous = page;
                    previousIndex = index;
                }
                index = end;
            }
            var tree = new PdfDictionary(output);
            tree.Elements["/Nums"] = nums;
            output.Internals.AddObject(tree);
            catalog.Elements["/PageLabels"] = tree.Reference;
        }
    }

    private static bool Joins(Page first, Page next, int distance) =>
        first.Style == next.Style && first.TextId == next.TextId &&
        (first.Style is null || (long)first.Number + distance == next.Number);
}
