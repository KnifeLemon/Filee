// MindManager maps (.mmap) and templates (.mmat), #2375: a ZIP whose Document.xml is the map (ap:Map, the
// "schemas.mindjet.com/MindManager/Application/2003" schema), its pictures beside it (mmarch://bin/…).
//  * Topics: ap:OneTopic's topic is the central one, ap:SubTopics its main topics and theirs; ap:FloatingTopics hold
//    the central topic's floating topics (ap:Offset, millimetres from the central topic's centre) and every other
//    topic's callouts. A flowchart is a map of floating topics whose central topic is empty: that one is left out.
//  * A topic's text is ap:Text PlainText with ap:FontRange parts of their own format; notes are XHTML
//    (ap:NotesXhtmlData), comments and links ap:Comments and ap:Hyperlink; ap:IconsGroup holds its icons (stock ones by
//    name, own ones as pictures), ap:Task progress, priority, dates and resources, ap:TextLabels its tags, ap:OneImage
//    its picture, ap:BusinessDataGroup properties and a table. Its look comes from MindMaps/MindManagerStyles.
//  * ap:Relationships: arrows between topics with where they leave and reach them, and the topics written on them.
//    ap:OneBoundary: a frame or a summary's brace around a topic and its subtopics. ap:BackgroundObjects: shapes,
//    swimlanes, tables, texts and pictures behind the topics.
// In the outline the floating topics follow the central topic's branches in the order of their arrows (else left to
// right), each arrow a line under its topic ("→ Pay (Yes)"); dates, resources, properties, tables, attachments and
// the names of icons without a symbol are lines too.
// Refused: a package whose Document.xml is encrypted (error.mindmanager_password), a file that isn't a MindManager map
// or is damaged (error.mindmanager_not_map), a map with no topic (error.mindmanager_empty). Not read: pictures in notes,
// charts, slides, formulas, conditional formatting rules (their result is in the topics) and arrows to anything but topics.
// Untrusted input as the other maps: DocumentPackage and SafeXml, no recursion, pictures and relationships counted,
// pictures by what their bytes are, numbers clamped (MindManagerStyles).

using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Engines.Documents;
using Filee.Engines.Metafiles;
using Filee.Engines.MindMaps;
using Filee.Engines.Slides;
using SkiaSharp;

namespace Filee.Engines.Hwp.Hwpx.Markup;

internal sealed partial class MindMapReader
{
    /// <summary>MindManager maps and templates.</summary>
    public const string MindManager = "mmap";

    /// <summary>The refusal of a MindManager file whose map is encrypted.</summary>
    public const string MindManagerPasswordKey = "error.mindmanager_password";

    /// <summary>The refusal of a file that isn't a MindManager map or can't be read.</summary>
    public const string NotMindManagerKey = "error.mindmanager_not_map";

    /// <summary>The refusal of a MindManager map with no topic.</summary>
    public const string MindManagerEmptyKey = "error.mindmanager_empty";

    private const string MindManagerNamespace = "http://schemas.mindjet.com/MindManager/Application/";

    /// <summary>Swimlanes, rows or columns of one shape behind the topics at most.</summary>
    private const int MaxLanes = 200;

    /// <summary>Rows of a topic's table read at most.</summary>
    private const int MaxTableRows = 1000;

    /// <summary>The larger side of a picture MindManager shows as a thumbnail, in points (20 mm).</summary>
    private const float ThumbnailSide = 20 * MindManagerStyles.PointsPerMm;

    /// <summary>Pictures already unpacked, by their address in the package; null = one that can't be used.</summary>
    private readonly Dictionary<string, string?> _packed = new(StringComparer.Ordinal);

    public static HDocument ReadMindManager(string path, string media) => ReadMindManager(path, media, headingsOnly: false);

    private static HDocument ReadMindManager(string path, string media, bool headingsOnly) =>
        MindManagerFile(path, stream => ReadMindManager(stream, Folder(path), media, DocumentLimits.Default, headingsOnly));

    internal static HDocument ReadMindManager(Stream stream, string baseFolder, string media, DocumentLimits limits, bool headingsOnly = false)
    {
        var reader = new MindMapReader(baseFolder, media, limits, headingsOnly);
        return reader.Build(reader.MindManagerRoots(stream));
    }

    internal static Drawn DrawMindManager(Stream stream, string baseFolder, string media, DocumentLimits limits)
    {
        var reader = new MindMapReader(baseFolder, media, limits, headingsOnly: false) { _drawing = true };
        reader.MindManagerRoots(stream);
        return new Drawn(reader._sheets, reader);
    }

    private static T MindManagerFile<T>(string path, Func<Stream, T> read)
    {
        using var stream = File.OpenRead(path);
        try
        {
            return read(stream);
        }
        catch (InvalidDataException ex)
        {
            throw new ConversionRefusedException(NotMindManagerKey, ex.Message);
        }
    }

    /// <summary>A topic element still to be read, and what it takes from where it hangs.</summary>
    /// <param name="Side">The side its parent's subtopics go to, 0 for either.</param>
    /// <param name="Index">Its place among its parent's subtopics.</param>
    private readonly record struct Waiting(XElement Element, Topic? Parent, TopicKind Kind, MindManagerPlace Place, int Level, bool Chart,
        BranchLine Line, int Side, int Index);

    private List<Topic> MindManagerRoots(Stream stream)
    {
        using var package = DocumentPackage.Open(stream, _budget.Limits, () => new InvalidDataException("The file is not a MindManager map (it is not a ZIP package)."));
        var entry = Part(package, "Document.xml") ?? throw new InvalidDataException("The file is not a MindManager map (it has no Document.xml).");
        if (entry.IsEncrypted)
            throw new ConversionRefusedException(MindManagerPasswordKey);
        XDocument xml;
        try
        {
            xml = package.LoadXml(entry);
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException("The file is not a MindManager map (its Document.xml can't be read).", ex);
        }
        if (xml.Root is not { } map || map.Name.LocalName != "Map" || !map.Name.NamespaceName.StartsWith(MindManagerNamespace, StringComparison.Ordinal))
            throw new InvalidDataException("The file is not a MindManager map.");

        var styles = new MindManagerStyles(Child(map, "StyleGroup"));
        var iconNames = IconNames(map);
        var roots = new List<Topic>();
        var byId = new Dictionary<string, Topic>(StringComparer.Ordinal);
        var stack = new Stack<Waiting>();
        foreach (var element in Children(map, "OneTopic").SelectMany(o => Children(o, "Topic")).Take(1))
            stack.Push(new Waiting(element, null, TopicKind.Attached, MindManagerPlace.Central, 0, false, BranchLine.Default, 0, 0));
        while (stack.Count > 0)
        {
            var item = stack.Pop();
            var topic = MindManagerTopic(package, item, styles, iconNames);
            (item.Parent?.Children ?? roots).Add(topic);
            if (topic.Id is { } id)
                byId.TryAdd(id, topic);
            var next = Below(item, topic, styles);
            Boundary(item, topic, styles, byId, next);
            for (var i = next.Count - 1; i >= 0; i--)
                stack.Push(next[i]);
        }
        if (roots.Count == 0)
            throw new ConversionRefusedException(MindManagerEmptyKey);

        var root = roots[0];
        var arrows = Arrows(package, map, styles, byId, iconNames);
        FollowArrows(root, arrows);
        var backdrops = Backdrops(package, map, styles);
        root.Absent = IsBlank(root) && !root.Children.Any(c => c.Kind == TopicKind.Attached);
        if (root.Absent && root.Children.Count == 0 && backdrops.Count == 0)
            throw new ConversionRefusedException(MindManagerEmptyKey);
        if (_drawing)
        {
            var sheet = new Sheet(root) { KeepPlaces = true, Background = styles.Background };
            foreach (var (link, _, _) in arrows)
                Relate(sheet, link);
            sheet.Backdrops.AddRange(backdrops);
            _sheets.Add(sheet);
            return roots;
        }

        foreach (var (link, from, to) in arrows)
            ArrowLine(link, from, to);
        // What the shapes behind the topics say comes last.
        foreach (var backdrop in backdrops.Where(b => b.Text is not null || b.Titles.Count > 0))
        {
            var topic = new Topic { Text = backdrop.Text ?? "", Kind = TopicKind.Detached };
            topic.Children.AddRange(backdrop.Titles.Select(t => new Topic { Text = t.Text }));
            root.Children.Add(topic);
        }
        if (!root.Absent)
            return roots;
        _untitled = true;
        return root.Children;
    }

    private static ZipArchiveEntry? Part(DocumentPackage package, string name) =>
        package.GetEntry(name) ?? package.Entries.FirstOrDefault(e => e.FullName.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static XElement? Child(XElement? parent, string name) => parent?.Elements().FirstOrDefault(e => e.Name.LocalName == name);

    /// <summary>Nothing to show: no text, picture, icon, note or line.</summary>
    private static bool IsBlank(Topic topic) =>
        string.IsNullOrWhiteSpace(topic.Text) && topic.Pictures.Count == 0 && topic.Icons.Count == 0 && topic.Notes.Count == 0 && topic.Info.Count == 0
        && topic.Labels.Count == 0 && topic.Link is null;

    // ───────────────────────── Topics ─────────────────────────

    /// <summary>The topics that hang from <paramref name="topic"/>: its subtopics, and its floating topics or callouts.</summary>
    private static List<Waiting> Below(Waiting item, Topic topic, MindManagerStyles styles)
    {
        var growth = styles.Subtopics(item.Element, item.Place, item.Level, item.Chart);
        var top = item.Place is MindManagerPlace.Central or MindManagerPlace.Floating;
        topic.Down = top && growth.Down;
        if (item.Place == MindManagerPlace.Floating)
            topic.Side = growth.Side;
        var (place, level) = item.Place switch
        {
            MindManagerPlace.Central => (MindManagerPlace.Sub, 0),
            MindManagerPlace.Floating => (MindManagerPlace.FloatingSub, 0),
            MindManagerPlace.Callout => (MindManagerPlace.CalloutSub, 0),
            var same => (same, item.Level + 1),
        };
        var next = new List<Waiting>();
        foreach (var child in Children(item.Element, "SubTopics").SelectMany(s => Children(s, "Topic")))
            next.Add(new Waiting(child, topic, TopicKind.Attached, place, level, item.Chart || topic.Down, growth.Line, top ? growth.Side : 0, next.Count));
        foreach (var child in Children(item.Element, "FloatingTopics").SelectMany(f => Children(f, "Topic")))
        {
            // The central topic's are floating topics unless they have a callout's shape; any other topic's are callouts.
            var floating = item.Place == MindManagerPlace.Central && (Child(child, "CalloutFloatingTopicShape") is null || Child(child, "LabelFloatingTopicShape") is not null);
            next.Add(floating
                ? new Waiting(child, topic, TopicKind.Detached, MindManagerPlace.Floating, 0, false, BranchLine.Default, 0, 0)
                : new Waiting(child, topic, TopicKind.Callout, MindManagerPlace.Callout, 0, false, BranchLine.Default, 0, 0));
        }
        return next;
    }

    /// <summary>
    /// A topic's boundary: a frame around it and its subtopics, or a brace beside them, with its summary topic. An arrow
    /// to the boundary goes to its topic.
    /// </summary>
    private void Boundary(Waiting item, Topic topic, MindManagerStyles styles, Dictionary<string, Topic> byId, List<Waiting> next)
    {
        if (Child(Child(item.Element, "OneBoundary"), "Boundary") is not { } boundary)
            return;
        if ((string?)boundary.Attribute("OId") is { Length: > 0 } id)
            byId.TryAdd(id, topic);
        var (style, brace) = styles.Boundary(boundary);
        var summary = Child(Child(boundary, "OneSummaryTopic"), "Topic");
        if (!brace || summary is null)
            topic.Boundaries.Add(new MindBoundary(0, 0, Master: true, null, style));
        if (summary is null)
            return;
        // A summary topic goes beyond a brace beside what it sums up, which the drawing knows as a range of the parent's subtopics.
        if (item is { Parent: { } parent, Kind: TopicKind.Attached })
        {
            var summaryId = (string?)summary.Attribute("OId") ?? "";
            if (summaryId.Length == 0)
                summary.SetAttributeValue("OId", summaryId = $"summary-{_ids.Count}-{parent.Summaries.Count}");
            parent.Summaries.Add(new MindSummary(item.Index, item.Index, summaryId));
            next.Add(new Waiting(summary, parent, TopicKind.Summary, MindManagerPlace.Callout, 0, false, BranchLine.Default, 0, 0));
        }
        else
        {
            next.Add(new Waiting(summary, topic, TopicKind.Callout, MindManagerPlace.Callout, 0, false, BranchLine.Default, 0, 0));
        }
    }

    private Topic MindManagerTopic(DocumentPackage package, Waiting item, MindManagerStyles styles, Dictionary<string, string> iconNames)
    {
        var element = item.Element;
        var text = Child(element, "Text");
        var topic = new Topic
        {
            Id = (string?)element.Attribute("OId"),
            Text = (string?)text?.Attribute("PlainText") ?? "",
            Kind = item.Kind,
            Style = styles.Topic(element, item.Place, item.Level, item.Chart, item.Line),
            Folded = Children(element, "TopicViewGroup").Select(v => (string?)Child(v, "Collapsed")?.Attribute("Collapsed")).FirstOrDefault() is "true" or "1",
        };
        Remember(topic);
        if (text is not null)
            Runs(text, topic);

        var offset = Child(element, "Offset");
        var place = new SKPoint(MindManagerStyles.Offset((string?)offset?.Attribute("CX")) ?? 0, MindManagerStyles.Offset((string?)offset?.Attribute("CY")) ?? 0);
        if (item.Kind == TopicKind.Detached && offset is not null)
            topic.Position = place;
        if (item is { Place: MindManagerPlace.Sub, Level: 0 })
            topic.Side = item.Side != 0 ? item.Side : Math.Sign(place.X);

        foreach (var link in Children(element, "Hyperlink").Concat(Children(element, "HyperlinkGroup").SelectMany(g => Children(g, "IndexedHyperlink"))))
        {
            if (Link((string?)link.Attribute("Url")) is not { } target || target == topic.Link)
                continue;
            if (topic.Link is null)
                topic.Link = target;
            else if (!target.StartsWith('#'))
                topic.Info.Add(("Link: " + target, false));
        }
        NotesOf(element, topic);
        TaskInfo(element, topic);
        Icons(package, element, topic, iconNames);
        foreach (var label in Children(element, "TextLabels").SelectMany(l => Children(l, "TextLabel")))
        {
            if (((string?)label.Attribute("TextLabelName"))?.Trim() is { Length: > 0 } name)
                topic.Labels.Add(name);
        }
        Data(element, topic);
        foreach (var attachment in Children(element, "AttachmentGroup").SelectMany(g => Children(g, "AttachmentData")))
        {
            if (((string?)attachment.Attribute("FileName"))?.Trim() is { Length: > 0 } name)
                topic.Info.Add(("Attachment: " + name, false));
        }
        TopicPicture(package, Child(Child(element, "OneImage"), "Image"), topic);
        return topic;
    }

    /// <summary>
    /// The parts of a topic's text with a format of their own (ap:FontRange). Whether To is the last character or the one
    /// after it isn't documented: ranges that would otherwise overlap, end past the text or take the space after a word
    /// end before To.
    /// </summary>
    private static void Runs(XElement text, Topic topic)
    {
        var value = topic.Text;
        var ranges = new List<(int From, int To, HCharFormat Format)>();
        foreach (var range in Children(text, "FontRange"))
        {
            if (!int.TryParse((string?)range.Attribute("From"), NumberStyles.None, CultureInfo.InvariantCulture, out var from)
                || !int.TryParse((string?)range.Attribute("To"), NumberStyles.None, CultureInfo.InvariantCulture, out var to) || from >= value.Length || to < from)
                continue;
            var color = MindManagerStyles.Color((string?)range.Attribute("Color"));
            ranges.Add((from, Math.Min(to, value.Length), new HCharFormat(
                Bold: MindManagerStyles.Flag((string?)range.Attribute("Bold")),
                Italic: MindManagerStyles.Flag((string?)range.Attribute("Italic")),
                Underline: MindManagerStyles.Flag((string?)range.Attribute("Underline")),
                Strike: MindManagerStyles.Flag((string?)range.Attribute("Strikethrough")),
                Size: MindManagerStyles.Number((string?)range.Attribute("Size")) is >= 1 and <= 400 and var size ? (int)Math.Round(size * 100) : null,
                Font: MindStyle.FontName((string?)range.Attribute("Name") ?? ""),
                Color: color is { Alpha: > 0 } c ? $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}" : null)));
        }
        if (ranges.Count == 0)
            return;
        ranges.Sort((a, b) => a.From.CompareTo(b.From));
        var before = ranges.Any(r => r.To >= value.Length || r.To > r.From && !char.IsLetterOrDigit(value[r.To]) && char.IsLetterOrDigit(value[r.To - 1]));
        for (var i = 1; i < ranges.Count && !before; i++)
            before = ranges[i].From == ranges[i - 1].To;
        var last = 0;
        foreach (var (from, to, format) in ranges)
        {
            var start = Whole(Math.Max(from, last));
            var end = Whole(Math.Min(value.Length, before ? to : to + 1));
            if (end <= start)
                continue;
            topic.Runs.Add((start, end, format));
            last = end;
        }

        // Never between the halves of a character.
        int Whole(int at) => at > 0 && at < value.Length && char.IsLowSurrogate(value[at]) ? at + 1 : at;
    }

    /// <summary>A topic's text with its parts' formats; only bold and the like in the outline, whose writers size the text.</summary>
    private List<HInline> Formatted(Topic topic)
    {
        var text = topic.Text;
        var inlines = new List<HInline>();
        var at = 0;
        var end = text.Length;
        while (at < end && char.IsWhiteSpace(text[at]))
            at++;
        while (end > at && char.IsWhiteSpace(text[end - 1]))
            end--;
        var run = 0;
        while (at < end)
        {
            if (text[at] is '\r' or '\n' or '\u2028')
            {
                at += text[at] == '\r' && at + 1 < end && text[at + 1] == '\n' ? 2 : 1;
                inlines.Add(new HLineBreak(default));
                continue;
            }
            while (run < topic.Runs.Count && topic.Runs[run].End <= at)
                run++;
            var inside = run < topic.Runs.Count && topic.Runs[run].Start <= at;
            var stop = Math.Min(end, run == topic.Runs.Count ? end : inside ? topic.Runs[run].End : topic.Runs[run].Start);
            var line = text.AsSpan(at, stop - at).IndexOfAny('\r', '\n', '\u2028');
            if (line > 0)
                stop = at + line;
            var format = inside ? topic.Runs[run].Format : default;
            inlines.Add(new HText(text[at..stop], _drawing ? format : format with { Size = null, Font = null, Color = null }));
            at = stop;
        }
        return inlines;
    }

    /// <summary>A topic's notes (XHTML) and its comments.</summary>
    private static void NotesOf(XElement element, Topic topic)
    {
        if (Child(Child(element, "NotesGroup"), "NotesXhtmlData") is { } notes)
        {
            if (Child(notes, "html") is { } html && html.Value.Trim().Length > 0)
            {
                // The HTML reader knows elements by their plain names, not by a prefix.
                foreach (var node in html.DescendantsAndSelf().ToList())
                {
                    node.Name = node.Name.LocalName;
                    node.Attributes().Where(a => a.IsNamespaceDeclaration).Remove();
                }
                topic.Notes.Add(new Note(NoteKind.Html, html.ToString(SaveOptions.DisableFormatting)));
            }
            else if (((string?)notes.Attribute("PreviewPlainText"))?.Trim() is { Length: > 0 } plain)
            {
                topic.Notes.Add(new Note(NoteKind.Plain, plain));
            }
        }
        foreach (var comment in Children(element, "Comments").SelectMany(c => Children(c, "Comment")))
        {
            if (((string?)comment.Attribute("Text"))?.Trim() is { Length: > 0 } text)
                topic.Notes.Add(new Note(NoteKind.Plain, ((string?)comment.Attribute("AuthorName"))?.Trim() is { Length: > 0 } author ? $"{author}: {text}" : text));
        }
    }

    /// <summary>Task information: priority and progress as icons, dates and resources as lines under the topic.</summary>
    private static void TaskInfo(XElement element, Topic topic)
    {
        if (Child(element, "Task") is not { } task)
            return;
        if (MindManagerStyles.Name((string?)task.Attribute("TaskPriority")) is { Length: 5 } priority && priority.StartsWith("Prio", StringComparison.Ordinal)
            && priority[4] is >= '1' and <= '9')
        {
            topic.Icons.Add(new MindIcon(MindIconKind.Priority, priority[4] - '0'));
            topic.Symbols.Add(((char)('①' + (priority[4] - '1'))).ToString());
        }
        if (MindManagerStyles.Number((string?)task.Attribute("TaskPercentage")) is { } done)
        {
            var percent = (int)Math.Clamp(done, 0, 100);
            topic.Icons.Add(new MindIcon(MindIconKind.Progress, percent));
            topic.Symbols.Add(percent switch { 0 => "○", 100 => "✓", _ => "◑" });
        }
        foreach (var (attribute, name) in new[] { ("StartDate", "Start"), ("DeadlineDate", "Due") })
        {
            if (DateTime.TryParse((string?)task.Attribute(attribute), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date))
                topic.Info.Add(($"{name}: {date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}", true));
        }
        if (((string?)task.Attribute("Resources"))?.Trim() is { Length: > 0 } resources)
            topic.Info.Add(("Resources: " + resources, true));
    }

    /// <summary>The names the map's legend gives its own icons, by signature.</summary>
    private static Dictionary<string, string> IconNames(XElement map)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var marker in Child(map, "MarkersSetGroup")?.Descendants().Where(e => e.Name.LocalName == "IconMarker") ?? [])
        {
            if ((string?)Child(marker, "OneCustomIcon")?.Attribute("IconSignature") is { } signature
                && ((string?)Child(marker, "Name")?.Attribute("Name"))?.Trim() is { Length: > 0 } name)
                names.TryAdd(signature, name);
        }
        return names;
    }

    private void Icons(DocumentPackage package, XElement element, Topic topic, Dictionary<string, string> names)
    {
        if (Child(element, "IconsGroup") is not { } group)
            return;
        foreach (var icon in Children(group, "Icons").SelectMany(i => Children(i, "Icon")))
        {
            if (MindManagerStyles.Name((string?)icon.Attribute("IconType")) is { Length: > 0 and <= 64 } stock)
            {
                var drawn = MindMapIcons.Knows(stock);
                if (drawn)
                    topic.Icons.Add(new MindIcon(MindIconKind.Stock, Name: stock));
                if (StockSymbol(stock) is { } symbol)
                    topic.Symbols.Add(symbol);
                else
                    topic.Info.Add(("Icon: " + Words(stock), !drawn));
            }
            else if ((string?)icon.Attribute("IconSignature") is { } signature)
            {
                var data = Children(group, "CustomIconImageData").FirstOrDefault(d => (string?)d.Attribute("IconSignature") == signature);
                if (_drawing && Unpack(package, data) is { } picture)
                    topic.Icons.Add(new MindIcon(MindIconKind.Picture, Name: picture));
                if (names.TryGetValue(signature, out var name))
                    topic.Info.Add(("Icon: " + name, false));
            }
        }
    }

    private static string? StockSymbol(string name) => name switch
    {
        "Check" => "✓",
        "ExclamationMark" => "⚠",
        "QuestionMark" => "?",
        "NoEntry" or "Stop" => "×",
        "ArrowUp" => "↑",
        "ArrowDown" => "↓",
        "ArrowLeft" => "←",
        "ArrowRight" => "→",
        "TwoEndArrow" => "↔",
        "Dollar" => "$",
        "Euro" => "€",
        _ => null,
    };

    /// <summary>"FlagRed" as "Flag red".</summary>
    private static string Words(string name)
    {
        var words = new StringBuilder(name.Length + 4);
        foreach (var c in name)
        {
            if (char.IsUpper(c) && words.Length > 0)
                words.Append(' ').Append(char.ToLowerInvariant(c));
            else
                words.Append(c);
        }
        return words.ToString();
    }

    /// <summary>A topic's properties ("name: value") and the rows of its table, as lines.</summary>
    private static void Data(XElement element, Topic topic)
    {
        if (Child(element, "BusinessDataGroup") is not { } data)
            return;
        foreach (var property in data.Descendants().Where(e => e.Name.LocalName == "CustomProperty"))
        {
            if (((string?)property.Attribute("CustomPropertyName"))?.Trim() is not { Length: > 0 } name || Child(property, "CustomPropertyValue") is not { } value)
                continue;
            var shown = (string?)value.Attribute("Text")
                        ?? (DateTime.TryParse((string?)value.Attribute("DateTime"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date)
                            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null)
                        ?? (string?)value.Attribute("Number") ?? (string?)value.Attribute("Integer");
            if (shown?.Trim() is { Length: > 0 } text)
                topic.Info.Add(($"{name}: {text}", true));
        }
        foreach (var table in data.Descendants().Where(e => e.Name.LocalName == "TableBusinessData"))
        {
            // Cells name their column by its address; a row leaves out its empty ones.
            var columns = Children(table, "Column").Take(MaxLanes)
                .Select(c => (Uri: (string?)c.Attribute("ColumnUri") ?? "", Header: ((string?)c.Attribute("ColumnHeader"))?.Trim() ?? "")).ToList();
            if (columns.Any(c => c.Header.Length > 0))
                topic.Info.Add((string.Join(" | ", columns.Select(c => c.Header)), true));
            foreach (var row in Children(table, "Row").Take(MaxTableRows))
            {
                var cells = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var cell in Children(row, "Cell").Take(MaxLanes))
                {
                    if (Child(cell, "CellValue") is { } value && ((string?)value.Attribute("Text") ?? (string?)value.Attribute("Number"))?.Trim() is { Length: > 0 } text)
                        cells.TryAdd((string?)cell.Attribute("ColumnUri") ?? "", text);
                }
                if (cells.Count > 0)
                    topic.Info.Add((string.Join(" | ", columns.Count > 0 ? columns.Select(c => cells.GetValueOrDefault(c.Uri, "")) : cells.Values), true));
            }
        }
    }

    // ───────────────────────── Pictures ─────────────────────────

    private void TopicPicture(DocumentPackage package, XElement? image, Topic topic)
    {
        if (image is null)
            return;
        // A vector picture (SVG) has a PNG of itself beside it.
        var data = Child(image, "ImageData");
        var other = Child(Child(image, "AlternateImageData"), "AlternateImages");
        if (MindManagerStyles.Name((string?)data?.Attribute("ImageType")) == "SvgImage")
            (data, other) = (other, data);
        if ((Unpack(package, data) ?? Unpack(package, other)) is not { } picture)
            return;
        topic.Pictures.Add(picture);
        var size = Child(image, "ImageSize");
        if (MindManagerStyles.Millimetres((string?)size?.Attribute("Width")) is > 0 and var width && MindManagerStyles.Millimetres((string?)size?.Attribute("Height")) is > 0 and var height)
        {
            var scale = (string?)Child(image, "Thumbnail")?.Attribute("IsThumbnail") is "true" or "1" ? Math.Min(1, ThumbnailSide / Math.Max(width, height)) : 1;
            topic.PictureSize = new SKSize(Math.Min(width * scale, 2000), Math.Min(height * scale, 2000));
        }
    }

    /// <summary>
    /// Writes a picture (cor:Uri "mmarch://bin/….bin" in the package, or cor:Base64) into the media folder, named by what
    /// its bytes are; an icon file becomes a PNG of its largest picture. Null for one that can't be read.
    /// </summary>
    private string? Unpack(DocumentPackage package, XElement? data)
    {
        const string Scheme = "mmarch://";
        if (Child(data, "Uri")?.Value.Trim() is { Length: > 0 } uri && uri.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
        {
            if (_packed.TryGetValue(uri, out var known))
                return known;
            return _packed[uri] = Part(package, uri[Scheme.Length..].TrimStart('/')) is { IsEncrypted: false } entry
                                  && package.ReadBytes(entry, _budget.Limits.MaxPartBytes) is { } bytes
                ? Save(bytes)
                : null;
        }
        if (Child(data, "Base64")?.Value is { Length: > 0 } base64)
        {
            try
            {
                return Save(Convert.FromBase64String(base64));
            }
            catch (FormatException)
            {
                return null;
            }
        }
        return null;
    }

    private string? Save(byte[] bytes)
    {
        var extension = bytes switch
        {
            [0x89, (byte)'P', (byte)'N', (byte)'G', ..] => ".png",
            [0xFF, 0xD8, 0xFF, ..] => ".jpg",
            [(byte)'G', (byte)'I', (byte)'F', (byte)'8', ..] => ".gif",
            [(byte)'B', (byte)'M', ..] => ".bmp",
            [(byte)'R', (byte)'I', (byte)'F', (byte)'F', _, _, _, _, (byte)'W', (byte)'E', (byte)'B', (byte)'P', ..] => ".webp",
            [0, 0, 1, 0, ..] => ".ico",
            _ when Metafile.Detect(bytes.AsSpan(0, Math.Min(bytes.Length, 64))) is { } kind => $".{kind}".ToLowerInvariant(),
            _ when bytes.AsSpan(0, Math.Min(bytes.Length, 1024)).IndexOf("<svg"u8) >= 0 => ".svg",
            _ => null,
        };
        if (extension == ".ico")
            (bytes, extension) = IconPicture(bytes) is { } png ? (png, ".png") : (bytes, null);
        if (extension is null)
            return null;
        using (var stream = new MemoryStream(bytes, writable: false))
        {
            if (PictureSize.Read(stream) is { } size && (long)size.Width * size.Height > _budget.Limits.MaxPicturePixels)
                return null;
        }
        _budget.Object();
        Directory.CreateDirectory(_media);
        var file = Path.Combine(_media, $"mindmanager-{++_pictures}{extension}");
        File.WriteAllBytes(file, bytes);
        return file;
    }

    /// <summary>The largest picture of a Windows icon as a PNG; null for one that can't be decoded or claims more than 1,024 pixels a side.</summary>
    private static byte[]? IconPicture(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.Info.Width is < 1 or > 1024 || codec.Info.Height is < 1 or > 1024)
            return null;
        using var bitmap = SKBitmap.Decode(codec);
        using var png = bitmap?.Encode(SKEncodedImageFormat.Png, 100);
        return png?.ToArray();
    }

    // ───────────────────────── Arrows ─────────────────────────

    private List<(MindLink Link, Topic From, Topic To)> Arrows(DocumentPackage package, XElement map, MindManagerStyles styles,
        Dictionary<string, Topic> byId, Dictionary<string, string> iconNames)
    {
        var arrows = new List<(MindLink, Topic, Topic)>();
        foreach (var relationship in Children(map, "Relationships").SelectMany(r => Children(r, "Relationship")))
        {
            (Topic Topic, MindRouteEnd End)? End(string index)
            {
                var connection = Child(Children(relationship, "ConnectionGroup").FirstOrDefault(g => (string?)g.Attribute("Index") == index), "Connection");
                if ((string?)Child(connection, "ObjectReference")?.Attribute("OIdRef") is not { } id || !byId.TryGetValue(id, out var topic))
                    return null;
                float Offset(string name) => MindManagerStyles.Offset((string?)connection!.Attribute(name)) ?? 0;
                return (topic, new MindRouteEnd(new SKPoint(Offset("EndPointCX"), Offset("EndPointCY")), new SKPoint(Offset("CX"), Offset("CY"))));
            }

            if (End("0") is not { } from || End("1") is not { } to || ReferenceEquals(from.Topic, to.Topic))
                continue;
            if (arrows.Count >= MindMapDrawing.MaxMarks)
                throw DocumentLimits.Exceeded($"The mind map has more than {DocumentLimits.Count(MindMapDrawing.MaxMarks)} relationships, boundaries and summaries to draw.");
            var labels = Children(relationship, "FloatingTopics").SelectMany(f => Children(f, "Topic"))
                .Select(t => MindManagerTopic(package, new Waiting(t, null, TopicKind.Callout, MindManagerPlace.Callout, 0, false, BranchLine.Default, 0, 0), styles, iconNames))
                .Where(t => !IsBlank(t)).ToList();
            var (style, shape) = styles.Relationship(relationship);
            arrows.Add((new MindLink(from.Topic.Id ?? "", to.Topic.Id ?? "", null, style) { Route = new MindRoute(shape, from.End, to.End, labels) }, from.Topic, to.Topic));
        }
        return arrows;
    }

    /// <summary>
    /// Puts the central topic's floating topics in the order a reader follows them: from each one no arrow points to
    /// along its arrows, the rest of them from left to right, then the ones without arrows from top to bottom.
    /// </summary>
    private static void FollowArrows(Topic root, List<(MindLink Link, Topic From, Topic To)> arrows)
    {
        var free = root.Children.Where(c => c.Kind == TopicKind.Detached).ToList();
        if (free.Count < 2)
            return;
        var left = new HashSet<Topic>(free);
        var after = new Dictionary<Topic, List<Topic>>();
        var pointedTo = new HashSet<Topic>();
        foreach (var (link, a, b) in arrows)
        {
            var (from, to) = Backwards(link) ? (b, a) : (a, b);
            if (!left.Contains(from) || !left.Contains(to))
                continue;
            if (!after.TryGetValue(from, out var targets))
                after[from] = targets = [];
            targets.Add(to);
            pointedTo.Add(to);
        }
        float X(Topic topic) => topic.Position?.X ?? 0;
        float Y(Topic topic) => topic.Position?.Y ?? 0;
        var ordered = new List<Topic>(free.Count);
        var queue = new Queue<Topic>();
        foreach (var start in free.Where(after.ContainsKey).OrderBy(pointedTo.Contains).ThenBy(X).ThenBy(Y).ToList())
        {
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var topic = queue.Dequeue();
                if (!left.Remove(topic))
                    continue;
                ordered.Add(topic);
                foreach (var next in (after.GetValueOrDefault(topic) ?? []).OrderBy(Y).ThenBy(X))
                    queue.Enqueue(next);
            }
        }
        ordered.AddRange(free.Where(left.Contains).OrderBy(Y).ThenBy(X));
        root.Children.RemoveAll(c => c.Kind == TopicKind.Detached);
        root.Children.AddRange(ordered);
    }

    /// <summary>An arrow whose only head is at its first topic.</summary>
    private static bool Backwards(MindLink link) => link.Style is { ArrowStart: not (null or LineEndKind.None), ArrowEnd: LineEndKind.None };

    /// <summary>An arrow in the outline: a line under the topic it leaves, "→ Pay (Yes)".</summary>
    private static void ArrowLine(MindLink link, Topic from, Topic to)
    {
        if (Backwards(link))
            (from, to) = (to, from);
        var target = Plain(to.Text);
        if (target.Length == 0)
            return;
        var symbol = link.Style is { ArrowStart: LineEndKind.None, ArrowEnd: LineEndKind.None } ? "—"
            : link.Style is { ArrowStart: LineEndKind.None } or { ArrowEnd: LineEndKind.None } ? "→" : "↔";
        var label = string.Join(", ", link.Route?.Labels.Select(l => Plain(l.Text)).Where(t => t.Length > 0) ?? []);
        from.Info.Add(($"{symbol} {(target.Length > 200 ? target[..199] + "…" : target)}{(label.Length > 0 ? $" ({label})" : "")}", false));
    }

    // ───────────────────────── Behind the topics ─────────────────────────

    /// <summary>
    /// The shapes behind the topics (ap:BackgroundObjects), the last on top; ap:Position is taken as a shape's centre, as
    /// a topic's ap:Offset is its centre.
    /// </summary>
    private List<MindBackdrop> Backdrops(DocumentPackage package, XElement map, MindManagerStyles styles)
    {
        var backdrops = new List<MindBackdrop>();
        foreach (var element in Children(map, "BackgroundObjects").SelectMany(b => Children(b, "BackgroundObject")))
        {
            if (backdrops.Count >= MindMapDrawing.MaxMarks)
                throw DocumentLimits.Exceeded($"The mind map has more than {DocumentLimits.Count(MindMapDrawing.MaxMarks)} shapes behind its topics.");
            var kind = MindManagerStyles.Name((string?)Child(element, "BackgroundObjectType")?.Attribute("BackgroundObjectType")) ?? "Rectangle";
            var upright = MindManagerStyles.Name((string?)Child(element, "Orientation")?.Attribute("Orientation")) == "Vertical";
            var size = Child(element, "Size");
            var width = MindManagerStyles.Millimetres((string?)size?.Attribute("Width")) ?? 0;
            var height = MindManagerStyles.Millimetres((string?)size?.Attribute("Height")) ?? 0;
            if (width == 0 && height == 0)
                continue;
            var position = Child(element, "Position");
            var centre = new SKPoint(MindManagerStyles.Offset((string?)position?.Attribute("CX")) ?? 0, MindManagerStyles.Offset((string?)position?.Attribute("CY")) ?? 0);
            var text = ((string?)Child(element, "Text")?.Attribute("PlainText"))?.Trim();
            if (string.IsNullOrEmpty(text))
                text = Title(Child(element, "TitleGroup"));
            List<float> rows = [], columns = [];
            if (kind == "Swimlanes")
            {
                var lanes = Lanes(Child(element, "Swimlanes"), "Swimlane", (string?)Child(element, "SwimlaneCount")?.Attribute("SwimlaneCount"));
                (rows, columns) = upright ? (rows, lanes) : (lanes, columns);
            }
            else if (kind == "Table")
            {
                var (table, dimensions) = (Child(element, "Table"), Child(element, "TableDimensions"));
                rows = Lanes(table, "TableRow", (string?)dimensions?.Attribute("RowCount"));
                columns = Lanes(table, "TableColumn", (string?)dimensions?.Attribute("ColumnCount"));
            }
            var titles = new List<(int, int, string)>();
            foreach (var part in Children(element, "PartsFormattingGroup").SelectMany(p => Children(p, "PartFormattingGroup")))
            {
                if (Title(Child(part, "TitleGroup")) is not { } title)
                    continue;
                var index = Child(part, "PartIndex");
                var first = (int)Math.Clamp(MindManagerStyles.Number((string?)index?.Attribute("PrimaryIndex")) ?? 0, 0, MaxLanes);
                var second = (int)Math.Clamp(MindManagerStyles.Number((string?)index?.Attribute("SecondaryIndex")) ?? 0, 0, MaxLanes);
                titles.Add(kind == "Table" ? (first, second, title) : upright ? (0, first, title) : (first, 0, title));
            }
            backdrops.Add(new MindBackdrop(kind, SKRect.Create(centre.X - width / 2, centre.Y - height / 2, width, height), styles.Backdrop(element))
            {
                Text = string.IsNullOrEmpty(text) ? null : text,
                Rotation = Math.Clamp(MindManagerStyles.Number((string?)Child(element, "Rotate")?.Attribute("Angle")) ?? 0, -360, 360),
                FlipHorizontal = MindManagerStyles.Flag((string?)Child(element, "Flip")?.Attribute("FlipHorizontal")) == true,
                FlipVertical = MindManagerStyles.Flag((string?)Child(element, "Flip")?.Attribute("FlipVertical")) == true,
                Radius = MindManagerStyles.Millimetres((string?)Child(element, "Fillet")?.Attribute("Radius")) ?? 0,
                Picture = kind == "Image" && _drawing
                    ? Unpack(package, Child(element, "ImageData")) ?? Unpack(package, Child(Child(element, "AlternateImageData"), "AlternateImages"))
                    : null,
                Rows = rows,
                Columns = columns,
                Titles = titles,
            });
        }
        return backdrops;

        static string? Title(XElement? group) =>
            (string?)Child(group, "TitleVisibility")?.Attribute("Hidden") is not ("true" or "1")
            && ((string?)Child(group, "TitleText")?.Attribute("PlainText"))?.Trim() is { Length: > 0 } title ? title : null;

        // The lanes' shares of the whole: by their sizes, else as many equal ones as counted.
        static List<float> Lanes(XElement? owner, string name, string? count)
        {
            List<float> sizes = owner is null ? [] : [.. Children(owner, name).Take(MaxLanes).Select(l => MindManagerStyles.Millimetres((string?)l.Attribute("Size")) ?? 0)];
            var total = sizes.Sum();
            if (total > 0 && sizes.All(s => s > 0))
                return [.. sizes.Select(s => s / total)];
            var lanes = sizes.Count > 0 ? sizes.Count : (int)Math.Clamp(MindManagerStyles.Number(count) ?? 1, 1, MaxLanes);
            return [.. Enumerable.Repeat(1f / lanes, lanes)];
        }
    }
}
