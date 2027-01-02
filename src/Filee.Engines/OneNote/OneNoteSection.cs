// OneNote section, page, block, table, run and ink model shared by both section readers.

using System.Buffers.Binary;
using System.Text;
using Filee.Engines.Hwp.Hwpx;

namespace Filee.Engines.OneNote;

internal sealed class OneNoteSection
{
    public string DisplayName { get; set; } = "";
    public List<OneNotePage> Pages { get; } = [];
}

internal sealed class OneNotePage
{
    public string? Title { get; set; }
    public int Level { get; set; }
    public float Width { get; set; }
    public float Height { get; set; }
    public float MarginLeft { get; set; }
    public float MarginRight { get; set; }
    public float MarginTop { get; set; }
    public float MarginBottom { get; set; }
    public List<OneNoteBlock> Blocks { get; } = [];
}

internal abstract class OneNoteBlock;

internal sealed class OneNoteParagraph : OneNoteBlock
{
    public int Level { get; set; }
    public string? ListMarker { get; set; }
    public HAlign Align { get; set; } = HAlign.Left;
    public int? SpaceBefore { get; set; }
    public int? SpaceAfter { get; set; }
    public float? LineSpacing { get; set; }
    public bool IsTitle { get; set; }
    public List<OneNoteRun> Runs { get; } = [];

    public string Text => string.Concat(Runs.Select(run => run.Text));
}

internal sealed class OneNoteRun
{
    public string Text { get; set; } = "";
    public bool? Bold { get; set; }
    public bool? Italic { get; set; }
    public bool? Underline { get; set; }
    public bool? Strike { get; set; }
    public bool? Superscript { get; set; }
    public bool? Subscript { get; set; }
    public int? FontSize { get; set; }
    public string? Font { get; set; }
    public string? Color { get; set; }
    public string? Highlight { get; set; }
    public string? Link { get; set; }
    public bool LineBreak { get; set; }
}

internal sealed class OneNoteTable : OneNoteBlock
{
    public int ColumnCount { get; set; }
    public List<float> ColumnWidths { get; } = [];
    public List<OneNoteTableRow> Rows { get; } = [];
}

internal sealed class OneNoteTableRow
{
    public List<OneNoteTableCell> Cells { get; } = [];
}

internal sealed class OneNoteTableCell
{
    public string? Fill { get; set; }
    public List<OneNoteBlock> Blocks { get; } = [];
}

internal sealed class OneNoteImage : OneNoteBlock
{
    public byte[]? Data { get; set; }
    public string? Extension { get; set; }
    public float? Width { get; set; }
    public float? Height { get; set; }
    public string? AltText { get; set; }
    public bool Background { get; set; }
}

internal sealed class OneNoteEmbeddedFile : OneNoteBlock
{
    public string? Name { get; set; }
    public byte[]? Data { get; set; }
    public byte[]? IconData { get; set; }
    public string? IconExtension { get; set; }
    public float? Width { get; set; }
    public float? Height { get; set; }
}

internal sealed class OneNoteInk : OneNoteBlock
{
    public List<OneNoteInkStroke> Strokes { get; } = [];
    public float Left { get; set; }
    public float Top { get; set; }
    public float Width { get; set; }
    public float Height { get; set; }
}

internal sealed class OneNoteInkStroke
{
    public List<OneNoteInkPoint> Points { get; } = [];
    public float Diameter { get; set; } = 35f;
    public string Color { get; set; } = "#000000";
    public byte Alpha { get; set; } = 255;
}

internal readonly record struct OneNoteInkPoint(float X, float Y);

internal sealed class OneNoteCharStyle
{
    public bool? Bold { get; init; }
    public bool? Italic { get; init; }
    public bool? Underline { get; init; }
    public bool? Strike { get; init; }
    public bool? Superscript { get; init; }
    public bool? Subscript { get; init; }
    public string? Font { get; init; }
    public int? FontSize { get; init; }
    public string? FontColor { get; init; }
    public string? Highlight { get; init; }
    public HAlign? Align { get; init; }
    public float? SpaceBefore { get; init; }
    public float? SpaceAfter { get; init; }
    public float? LineSpacing { get; init; }
    public bool? Hidden { get; init; }
    public bool? Hyperlink { get; init; }
    public bool? HyperlinkProtected { get; init; }
    public bool? MathFormatting { get; init; }
    public bool? EmbeddedObject { get; init; }
}

internal sealed class OneNoteListFormat
{
    public string Format { get; init; } = "";
    public int? Restart { get; init; }
}

/// <summary>Reads the OneNote section objects into a simple page/block model.</summary>
internal sealed class OneNoteSectionReader
{
    private const uint JcidSectionNode = 0x00060007;
    private const uint JcidPageSeriesNode = 0x00060008;
    private const uint JcidPageNode = 0x0006000B;
    private const uint JcidOutlineNode = 0x0006000C;
    private const uint JcidOutlineElementNode = 0x0006000D;
    private const uint JcidRichTextNode = 0x0006000E;
    private const uint JcidImageNode = 0x00060011;
    private const uint JcidNumberListNode = 0x00060012;
    private const uint JcidOutlineGroup = 0x00060019;
    private const uint JcidTableNode = 0x00060022;
    private const uint JcidTableRowNode = 0x00060023;
    private const uint JcidTableCellNode = 0x00060024;
    private const uint JcidTitleNode = 0x0006002C;
    private const uint JcidPageManifestNode = 0x00060037;
    private const uint JcidEmbeddedFileNode = 0x00060035;
    private const uint JcidEmbeddedFileContainer = 0x00080036;
    private const uint JcidPictureContainer = 0x00080039;
    private const uint JcidXpsContainer = 0x0008003A;
    private const uint JcidParagraphStyleObject = 0x0012004D;
    private const uint JcidInkContainer = 0x00060014;
    private const uint JcidInkDataNode = 0x0002003B;
    private const uint JcidInkStrokeNode = 0x00020047;
    private const uint JcidStrokePropertiesNode = 0x00120048;

    private const uint PropLayoutTightLayout = 0x08001C00;
    private const uint PropPageWidth = 0x14001C01;
    private const uint PropPageHeight = 0x14001C02;
    private const uint PropOutlineElementChildLevel = 0x0C001C03;
    private const uint PropBold = 0x08001C04;
    private const uint PropItalic = 0x08001C05;
    private const uint PropUnderline = 0x08001C06;
    private const uint PropStrikethrough = 0x08001C07;
    private const uint PropSuperscript = 0x08001C08;
    private const uint PropSubscript = 0x08001C09;
    private const uint PropFont = 0x1C001C0A;
    private const uint PropFontSize = 0x10001C0B;
    private const uint PropFontColor = 0x14001C0C;
    private const uint PropHighlight = 0x14001C0D;
    private const uint PropRgOutlineIndentDistance = 0x1C001C12;
    private const uint PropBodyTextAlignment = 0x0C001C13;
    private const uint PropOffsetFromParentHoriz = 0x14001C14;
    private const uint PropOffsetFromParentVert = 0x14001C15;
    private const uint PropNumberListFormat = 0x1C001C1A;
    private const uint PropLayoutMaxWidth = 0x14001C1B;
    private const uint PropLayoutMaxHeight = 0x14001C1C;
    private const uint PropContentChildNodes = 0x24001C1F;
    private const uint PropElementChildNodes = 0x24001C20;
    private const uint PropRichEditTextUnicode = 0x1C001C22;
    private const uint PropListNodes = 0x24001C26;
    private const uint PropNotebookManagementEntityGuid = 0x1C001C30;
    private const uint PropOutlineElementRtl = 0x08001C34;
    private const uint PropLanguageId = 0x14001C3B;
    private const uint PropLayoutAlignmentInParent = 0x14001C3E;
    private const uint PropPictureContainer = 0x20001C3F;
    private const uint PropWebPictureContainer14 = 0x200034C8;
    private const uint PropPageMarginTop = 0x14001C4C;
    private const uint PropPageMarginBottom = 0x14001C4D;
    private const uint PropPageMarginLeft = 0x14001C4E;
    private const uint PropPageMarginRight = 0x14001C4F;
    private const uint PropListFont = 0x1C001C52;
    private const uint PropTopologyCreationTimeStamp = 0x18001C65;
    private const uint PropIsTitleTime = 0x08001C87;
    private const uint PropIsBoilerText = 0x08001C88;
    private const uint PropPortraitPage = 0x08001C8E;
    private const uint PropEditRootRtl = 0x08001C92;
    private const uint PropCannotBeSelected = 0x08001CB2;
    private const uint PropIsTitleText = 0x08001CB4;
    private const uint PropIsTitleDate = 0x08001CB5;
    private const uint PropListRestart = 0x14001CB7;
    private const uint PropCachedTitleString = 0x1C001CF3;
    private const uint PropRichEditTextLangId = 0x10001CFE;
    private const uint PropCharset = 0x0C001D01;
    private const uint PropDeletable = 0x08001D0C;
    private const uint PropIsBackground = 0x08001D13;
    private const uint PropCachedTitleStringFromPage = 0x1C001D3C;
    private const uint PropRowCount = 0x14001D57;
    private const uint PropColumnCount = 0x14001D58;
    private const uint PropTableBordersVisible = 0x08001D5E;
    private const uint PropStructureElementChildNodes = 0x24001D5F;
    private const uint PropChildGraphSpaceElementNodes = 0x2C001D63;
    private const uint PropTableColumnWidths = 0x1C001D66;
    private const uint PropAuthor = 0x1C001D75;
    private const uint PropLastModifiedTime = 0x14001D7A;
    private const uint PropIsConflictPage = 0x08001D7C;
    private const uint PropTableColumnsLocked = 0x1C001D7D;
    private const uint PropSchemaRevisionInOrderToRead = 0x14001D82;
    private const uint PropEmbeddedFileContainer = 0x20001D9B;
    private const uint PropEmbeddedFileName = 0x1C001D9C;
    private const uint PropSourceFilepath = 0x1C001D9D;
    private const uint PropImageFilename = 0x1C001DD7;
    private const uint PropPageLevel = 0x14001DFF;
    private const uint PropTextRunIndex = 0x1C001E12;
    private const uint PropTextRunFormatting = 0x24001E13;
    private const uint PropHyperlink = 0x08001E14;
    private const uint PropUnderlineType = 0x0C001E15;
    private const uint PropHidden = 0x08001E16;
    private const uint PropHyperlinkProtected = 0x08001E19;
    private const uint PropWzHyperlinkUrl = 0x1C001E20;
    private const uint PropTextRunIsEmbeddedObject = 0x08001E22;
    private const uint PropCellShadingColor = 0x14001E26;
    private const uint PropImageAltText = 0x1C001E58;
    private const uint PropMathFormatting = 0x08003401;
    private const uint PropParagraphStyle = 0x2000342C;
    private const uint PropParagraphSpaceBefore = 0x1400342E;
    private const uint PropParagraphSpaceAfter = 0x1400342F;
    private const uint PropParagraphLineSpacingExact = 0x14003430;
    private const uint PropTextRunDataObject = 0x24003458;
    private const uint PropParagraphStyleId = 0x1C00345A;
    private const uint PropActionItemStatus = 0x10003470;
    private const uint PropActionItemType = 0x10003463;
    private const uint PropNoteTagShape = 0x10003464;
    private const uint PropNoteTagLabel = 0x1C003468;
    private const uint PropNoteTagDefinitionOid = 0x20003488;
    private const uint PropNoteTags = 0x40003489;
    private const uint PropParagraphAlignment = 0x0C003477;
    private const uint PropSectionDisplayName = 0x1C00349B;
    private const uint PropTextExtendedAscii = 0x1C003498;
    private const uint PropPictureWidth = 0x140034CD;
    private const uint PropPictureHeight = 0x140034CE;
    private const uint PropPageMarginOriginX = 0x14001D0F;
    private const uint PropPageMarginOriginY = 0x14001D10;
    private const uint PropPageSize = 0x14001C8B;
    private const uint PropPictureFileExtension = 0x24003424;
    private const uint PropInkStrokeProperties = 0x20003409;
    private const uint PropInkDimensions = 0x1C00340A;
    private const uint PropInkPath = 0x1C00340B;
    private const uint PropInkHeight = 0x1400340C;
    private const uint PropInkWidth = 0x1400340D;
    private const uint PropInkColor = 0x1400340F;
    private const uint PropInkTransparency = 0x0C003414;
    private const uint PropInkData = 0x20003415;
    private const uint PropInkStrokes = 0x24003416;
    private const uint PropInkBias = 0x0C00341C;
    private const uint PropInkScalingX = 0x14001C46;
    private const uint PropInkScalingY = 0x14001C47;

    private static readonly Guid InkDimensionX = new("598a6a8f-52c0-4ba0-93af-af357411a561");
    private static readonly Guid InkDimensionY = new("b53f9f75-04e0-4498-a7ee-c30dbb5a9011");

    private readonly OneNoteStore _store;
    private readonly string _fileName;

    public OneNoteSectionReader(OneNoteStore store, string fileName)
    {
        _store = store;
        _fileName = fileName;
    }

    public OneNoteSection Read()
    {
        var root = _store.RootSpace ?? throw new InvalidDataException("OneNote section has no data.");
        var contentRoot = root.ContentRoot ?? throw new InvalidDataException("OneNote section has no content root.");
        var content = root.GetObject(contentRoot) ?? throw new InvalidDataException("OneNote section content is missing.");
        if (content.JcId != JcidSectionNode)
            throw new InvalidDataException("OneNote section content has an unexpected type.");
        var section = new OneNoteSection();
        if (root.MetadataRoot is { } metadataId && root.GetObject(metadataId) is { } metadata)
            section.DisplayName = GetString(metadata, PropSectionDisplayName) ?? Path.GetFileNameWithoutExtension(_fileName);
        else
            section.DisplayName = Path.GetFileNameWithoutExtension(_fileName);

        foreach (var seriesId in ObjectRefs(content, PropElementChildNodes))
        {
            var series = root.GetObject(seriesId);
            if (series is null || series.JcId != JcidPageSeriesNode)
                continue;
            foreach (var cellId in ObjectSpaceRefs(series, PropChildGraphSpaceElementNodes))
            {
                var space = _store.FindSpace(cellId);
                if (space is null)
                    continue;
                if (ParsePage(space) is { } page)
                    section.Pages.Add(page);
            }
        }
        return section;
    }

    private OneNotePage? ParsePage(OneNoteObjectSpace space)
    {
        var metadataRoot = space.MetadataRoot;
        var metadata = metadataRoot is { } mid ? space.GetObject(mid) : null;
        var manifestRoot = space.ContentRoot;
        var manifest = manifestRoot is { } cid ? space.GetObject(cid) : null;
        if (manifest is null || manifest.JcId != JcidPageManifestNode)
            return null;
        var pageId = ObjectRefs(manifest, PropContentChildNodes).FirstOrDefault();
        if (pageId.IsNil)
            return null;
        var pageObject = space.GetObject(pageId);
        if (pageObject is null || pageObject.JcId != JcidPageNode)
            return null;

        var page = new OneNotePage
        {
            Width = GetFloat(pageObject, PropPageWidth) ?? 17f,
            Height = GetFloat(pageObject, PropPageHeight) ?? 22f,
            MarginLeft = GetFloat(pageObject, PropPageMarginLeft) ?? 0f,
            MarginRight = GetFloat(pageObject, PropPageMarginRight) ?? 0f,
            MarginTop = GetFloat(pageObject, PropPageMarginTop) ?? 0f,
            MarginBottom = GetFloat(pageObject, PropPageMarginBottom) ?? 0f,
            Level = metadata is null ? 0 : checked((int)(GetU32(metadata, PropPageLevel) ?? 0)),
            Title = GetString(pageObject, PropCachedTitleStringFromPage),
        };

        var titleId = ObjectRefs(pageObject, PropStructureElementChildNodes).FirstOrDefault();
        if (!titleId.IsNil && space.GetObject(titleId) is { } titleObject && titleObject.JcId == JcidTitleNode)
            foreach (var outlineId in ObjectRefs(titleObject, PropElementChildNodes))
                if (space.GetObject(outlineId) is { } outline)
                    ParseOutline(outline, space, page.Blocks, new OutlineState(), isTitle: true);
        if (!string.IsNullOrEmpty(page.Title) && page.Blocks.Count == 0)
            page.Title = GetString(pageObject, PropCachedTitleStringFromPage);

        var firstContent = page.Blocks.Count;
        var pageInk = new List<OneNoteInk>();
        var inkInsertAt = -1;
        foreach (var contentId in ObjectRefs(pageObject, PropElementChildNodes))
        {
            var content = space.GetObject(contentId);
            if (content is null)
                continue;
            switch (content.JcId)
            {
                case JcidOutlineNode:
                    ParseOutline(content, space, page.Blocks, new OutlineState(), isTitle: false);
                    break;
                case JcidImageNode:
                    if (ParseImage(content, space) is { } image)
                        page.Blocks.Add(image);
                    break;
                case JcidEmbeddedFileNode:
                    if (ParseEmbeddedFile(content, space) is { } file)
                        page.Blocks.Add(file);
                    break;
                case JcidInkContainer:
                    if (ParseInk(contentId, space) is { } ink)
                    {
                        if (inkInsertAt < 0)
                            inkInsertAt = page.Blocks.Count;
                        pageInk.Add(ink);
                    }
                    break;
            }
        }
        if (pageInk.Count > 0 && CombineInk(pageInk) is { } combinedInk)
            page.Blocks.Insert(Math.Clamp(inkInsertAt, 0, page.Blocks.Count), combinedInk);
        if (string.IsNullOrEmpty(page.Title))
        {
            var titleParagraph = page.Blocks.OfType<OneNoteParagraph>().FirstOrDefault(p => p.IsTitle && p.Text.Length > 0);
            page.Title = titleParagraph?.Text;
        }
        if (page.Blocks.Count > 0 && page.Blocks.All(b => b is OneNoteParagraph { IsTitle: true }))
        {
            // Keep the title page even when its body is empty.
        }
        while (page.Blocks.Count > 0 && IsEmptyBlock(page.Blocks[^1]))
            page.Blocks.RemoveAt(page.Blocks.Count - 1);
        _ = firstContent;
        return page;
    }

    private static bool IsEmptyBlock(OneNoteBlock block) =>
        block is OneNoteParagraph paragraph && paragraph.Runs.Count == 0 && string.IsNullOrEmpty(paragraph.ListMarker);

    private sealed class OutlineState
    {
        public Dictionary<(int Level, string Format), int> Counters { get; } = [];
        public HashSet<OneNoteExGuid> Visited { get; } = [];
        public int Depth { get; set; }
    }

    private void ParseOutline(OneNoteObject outline, OneNoteObjectSpace space, List<OneNoteBlock> blocks,
        OutlineState state, bool isTitle)
    {
        if (outline.JcId != JcidOutlineNode)
            return;
        var children = ObjectRefs(outline, PropElementChildNodes);
        WalkOutlineItems(children, space, blocks, state, isTitle, 0, 1);
    }

    private void WalkOutlineItems(List<OneNoteExGuid> items, OneNoteObjectSpace space, List<OneNoteBlock> blocks,
        OutlineState state, bool isTitle, int depth, int inheritedLevel)
    {
        if (depth > 64)
            throw new InvalidDataException("OneNote outline is nested too deeply.");
        foreach (var itemId in items)
        {
            if (!state.Visited.Add(itemId))
                throw new InvalidDataException("OneNote outline references the same item more than once.");
            var item = space.GetObject(itemId);
            if (item is null)
                continue;
            if (item.JcId == JcidOutlineGroup)
            {
                var groupChildren = ObjectRefs(item, PropElementChildNodes);
                var level = GetU8(item, PropOutlineElementChildLevel) ?? (byte)inheritedLevel;
                WalkOutlineItems(groupChildren, space, blocks, state, isTitle, depth + 1, level);
            }
            else if (item.JcId == JcidOutlineElementNode)
            {
                var level = GetU8(item, PropOutlineElementChildLevel) ?? (byte)inheritedLevel;
                var listMarker = ParseListMarker(item, space, state, level);
                var before = blocks.Count;
                foreach (var contentId in ObjectRefs(item, PropContentChildNodes))
                {
                    var content = space.GetObject(contentId);
                    if (content is null)
                        continue;
                    switch (content.JcId)
                    {
                        case JcidRichTextNode:
                            foreach (var paragraph in ParseRichText(content, space, isTitle))
                            {
                                paragraph.Level = Math.Max(0, level - 1);
                                if (listMarker is not null)
                                {
                                    paragraph.ListMarker = string.IsNullOrEmpty(paragraph.ListMarker)
                                        ? listMarker
                                        : paragraph.ListMarker + " " + listMarker;
                                    listMarker = null;
                                }
                                blocks.Add(paragraph);
                            }
                            break;
                        case JcidTableNode:
                            if (ParseTable(content, space) is { } table)
                                blocks.Add(table);
                            break;
                        case JcidImageNode:
                            if (ParseImage(content, space) is { } image)
                                blocks.Add(image);
                            break;
                        case JcidEmbeddedFileNode:
                            if (ParseEmbeddedFile(content, space) is { } file)
                                blocks.Add(file);
                            break;
                        case JcidInkContainer:
                            if (ParseInk(contentId, space) is { } ink)
                                blocks.Add(ink);
                            break;
                    }
                }
                if (listMarker is not null && blocks.Count == before)
                {
                    var paragraph = new OneNoteParagraph { Level = Math.Max(0, level - 1), ListMarker = listMarker, IsTitle = isTitle };
                    blocks.Add(paragraph);
                }
                var children = ObjectRefs(item, PropElementChildNodes);
                if (children.Count > 0)
                    WalkOutlineItems(children, space, blocks, state, isTitle, depth + 1, level);
            }
        }
    }

    private string? ParseListMarker(OneNoteObject element, OneNoteObjectSpace space, OutlineState state, int level)
    {
        var listIds = ObjectRefs(element, PropListNodes);
        if (listIds.Count == 0)
            return null;
        var list = space.GetObject(listIds[0]);
        if (list is null || list.JcId != JcidNumberListNode)
            return null;
        var formatUnits = VecU16(list, PropNumberListFormat);
        if (formatUnits is null || formatUnits.Length <= 1)
            return "";
        var format = new string(System.Runtime.InteropServices.MemoryMarshal.Cast<ushort, char>(formatUnits.AsSpan(1)));
        var restart = GetU32(list, PropListRestart);
        var numberMarker = format.IndexOf('\uFFFD');
        if (numberMarker < 0)
            return format.Length > 0 ? format : "â€¢";
        var code = numberMarker + 1 < format.Length ? (int)format[numberMarker + 1] : 0;
        var key = (level, format);
        int value;
        if (restart is { } start)
            value = (int)start;
        else if (!state.Counters.TryGetValue(key, out value))
            value = 1;
        state.Counters[key] = value + 1;
        var number = code switch
        {
            0 => value.ToString(),
            1 or 2 or 3 or 4 => Roman(value, code == 1 || code == 2),
            10 or 11 or 12 or 13 or 14 or 15 or 16 or 17 or 18 or 19 => Letter(value, code >= 10 && code <= 12),
            _ => value.ToString(),
        };
        if (code is 1 or 2 or 10 or 11)
            number = number.ToLowerInvariant();
        return format.Replace("\uFFFD" + (char)code, number);
    }

    private static string Roman(int value, bool upper)
    {
        var pairs = new (int Value, string Text)[]
        {
            (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"),
            (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I"),
        };
        var builder = new StringBuilder();
        foreach (var (number, text) in pairs)
            while (value >= number)
            {
                builder.Append(text);
                value -= number;
            }
        var result = builder.ToString();
        return upper ? result : result.ToLowerInvariant();
    }

    private static string Letter(int value, bool upper)
    {
        if (value <= 0)
            return value.ToString();
        var letter = (char)('a' + (value - 1) % 26);
        var result = new string(letter, 1 + (value - 1) / 26);
        return upper ? result.ToUpperInvariant() : result;
    }

    private OneNoteTable? ParseTable(OneNoteObject table, OneNoteObjectSpace space)
    {
        if (table.JcId != JcidTableNode)
            return null;
        var result = new OneNoteTable
        {
            ColumnCount = checked((int)(GetU32(table, PropColumnCount) ?? 0)),
        };
        var widths = VecBytes(table, PropTableColumnWidths);
        if (widths is not null && widths.Length > 1)
        {
            for (var offset = 1; offset + 4 <= widths.Length; offset += 4)
                result.ColumnWidths.Add(BinaryPrimitives.ReadSingleLittleEndian(widths.AsSpan(offset, 4)));
        }
        foreach (var rowId in ObjectRefs(table, PropElementChildNodes))
        {
            var rowObject = space.GetObject(rowId);
            if (rowObject is null || rowObject.JcId != JcidTableRowNode)
                continue;
            var row = new OneNoteTableRow();
            foreach (var cellId in ObjectRefs(rowObject, PropElementChildNodes))
            {
                var cellObject = space.GetObject(cellId);
                if (cellObject is null || cellObject.JcId != JcidTableCellNode)
                    continue;
                var cell = new OneNoteTableCell
                {
                    Fill = Color(cellObject, PropCellShadingColor),
                };
                foreach (var childId in ObjectRefs(cellObject, PropElementChildNodes))
                {
                    var child = space.GetObject(childId);
                    if (child is null)
                        continue;
                    if (child.JcId == JcidOutlineElementNode || child.JcId == JcidOutlineGroup)
                        WalkOutlineItems([childId], space, cell.Blocks, new OutlineState(), false, 0, 1);
                    else if (child.JcId == JcidRichTextNode)
                        foreach (var paragraph in ParseRichText(child, space, false))
                            cell.Blocks.Add(paragraph);
                    else if (child.JcId == JcidInkContainer && ParseInk(childId, space) is { } ink)
                        cell.Blocks.Add(ink);
                }
                row.Cells.Add(cell);
            }
            result.Rows.Add(row);
        }
        return result;
    }

    private OneNoteImage? ParseImage(OneNoteObject image, OneNoteObjectSpace space)
    {
        if (image.JcId != JcidImageNode)
            return null;
        var containerId = ObjectRef(image, PropPictureContainer);
        var webContainerId = ObjectRef(image, PropWebPictureContainer14);
        var container = (!containerId.IsNil ? space.GetObject(containerId) : null)
            ?? (!webContainerId.IsNil ? space.GetObject(webContainerId) : null);
        if (container is null)
            return null;
        if (container.FileData is not { } data)
            return null;
        var extension = GetString(container, PropPictureFileExtension);
        if (string.IsNullOrWhiteSpace(extension))
            extension = SniffExtension(data.Span);
        var result = new OneNoteImage
        {
            Data = data.ToArray(),
            Extension = extension,
            Width = GetFloat(image, PropPictureWidth),
            Height = GetFloat(image, PropPictureHeight),
            AltText = GetString(image, PropRichEditTextUnicode) ?? GetString(image, PropImageAltText) ?? GetString(image, PropImageFilename),
            Background = GetBool(image, PropIsBackground) ?? false,
        };
        if (result.Width is <= 0)
            result.Width = null;
        if (result.Height is <= 0)
            result.Height = null;
        return result;
    }

    private static string SniffExtension(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
            return "png";
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
            return "jpg";
        if (data.Length >= 4 && data[0] == 'G' && data[1] == 'I' && data[2] == 'F')
            return "gif";
        if (data.Length >= 2 && data[0] == 'B' && data[1] == 'M')
            return "bmp";
        if (data.Length >= 2 && data[0] == 0xD7 && data[1] == 0xCD)
            return "wmf";
        if (data.Length >= 4 && data[0] == 1 && data[1] == 0 && data[2] == 0 && data[3] == 0)
            return "emf";
        return "bin";
    }

    private OneNoteEmbeddedFile? ParseEmbeddedFile(OneNoteObject file, OneNoteObjectSpace space)
    {
        if (file.JcId != JcidEmbeddedFileNode)
            return null;
        var containerId = ObjectRef(file, PropEmbeddedFileContainer);
        var container = !containerId.IsNil ? space.GetObject(containerId) : null;
        var iconId = ObjectRef(file, PropPictureContainer);
        var icon = !iconId.IsNil ? space.GetObject(iconId) : null;
        var result = new OneNoteEmbeddedFile
        {
            Name = GetString(file, PropEmbeddedFileName) ?? GetString(file, PropSourceFilepath),
            Data = container?.FileData?.ToArray(),
            IconData = icon?.FileData?.ToArray(),
            IconExtension = icon is null ? null : GetString(icon, PropPictureFileExtension),
            Width = GetFloat(file, PropPictureWidth),
            Height = GetFloat(file, PropPictureHeight),
        };
        if (result.IconExtension is null && result.IconData is not null)
            result.IconExtension = SniffExtension(result.IconData);
        return result;
    }

    private OneNoteInk? ParseInk(OneNoteExGuid id, OneNoteObjectSpace space)
    {
        if (id.IsNil || space.GetObject(id) is not { } container || container.JcId != JcidInkContainer)
            return null;
        var strokes = new List<OneNoteInkStroke>();
        CollectInkStrokes(id, container, space, strokes, new HashSet<OneNoteExGuid>(), 0);
        if (strokes.Count == 0)
            return null;
        var minX = float.MaxValue;
        var minY = float.MaxValue;
        var maxX = float.MinValue;
        var maxY = float.MinValue;
        foreach (var stroke in strokes)
        {
            var radius = Math.Max(1f, stroke.Diameter / 2f);
            foreach (var point in stroke.Points)
            {
                minX = Math.Min(minX, point.X - radius);
                minY = Math.Min(minY, point.Y - radius);
                maxX = Math.Max(maxX, point.X + radius);
                maxY = Math.Max(maxY, point.Y + radius);
            }
        }
        if (minX > maxX || minY > maxY)
            return null;
        var ink = new OneNoteInk { Left = minX, Top = minY, Width = maxX - minX, Height = maxY - minY };
        ink.Strokes.AddRange(strokes);
        return ink;
    }

    private static OneNoteInk? CombineInk(List<OneNoteInk> inks)
    {
        if (inks.Count == 0)
            return null;
        if (inks.Count == 1)
            return inks[0];
        var minX = inks.Min(ink => ink.Left);
        var minY = inks.Min(ink => ink.Top);
        var maxX = inks.Max(ink => ink.Left + ink.Width);
        var maxY = inks.Max(ink => ink.Top + ink.Height);
        var combined = new OneNoteInk
        {
            Left = minX,
            Top = minY,
            Width = maxX - minX,
            Height = maxY - minY,
        };
        foreach (var ink in inks)
            combined.Strokes.AddRange(ink.Strokes);
        return combined;
    }

    private void CollectInkStrokes(OneNoteExGuid id, OneNoteObject container, OneNoteObjectSpace space,
        List<OneNoteInkStroke> strokes, HashSet<OneNoteExGuid> visited, int depth)
    {
        if (depth > 16 || container.JcId != JcidInkContainer || !visited.Add(id))
            return;
        var dataId = ObjectRef(container, PropInkData);
        if (!dataId.IsNil)
        {
            var data = space.GetObject(dataId);
            if (data is null || data.JcId != JcidInkDataNode)
                return;
            var scaleX = GetFloat(container, PropInkScalingX) ?? 1f;
            var scaleY = GetFloat(container, PropInkScalingY) ?? 1f;
            if (!float.IsFinite(scaleX) || scaleX <= 0)
                scaleX = 1f;
            if (!float.IsFinite(scaleY) || scaleY <= 0)
                scaleY = 1f;
            foreach (var strokeId in ObjectRefs(data, PropInkStrokes))
            {
                var strokeObject = space.GetObject(strokeId);
                if (strokeObject is null || strokeObject.JcId != JcidInkStrokeNode)
                    continue;
                if (ParseInkStroke(strokeObject, space, scaleX, scaleY) is { } stroke)
                    strokes.Add(stroke);
            }
            return;
        }
        foreach (var childId in ObjectRefs(container, PropContentChildNodes))
        {
            if (space.GetObject(childId) is { } child)
                CollectInkStrokes(childId, child, space, strokes, visited, depth + 1);
        }
    }

    private OneNoteInkStroke? ParseInkStroke(OneNoteObject stroke, OneNoteObjectSpace space, float scaleX, float scaleY)
    {
        var pathData = VecBytes(stroke, PropInkPath);
        if (pathData is null || pathData.Length == 0 || !TryDecodeMultiByteSigned(pathData, out var values) || values.Count == 0)
            return null;
        var propertiesId = ObjectRef(stroke, PropInkStrokeProperties);
        var properties = !propertiesId.IsNil ? space.GetObject(propertiesId) : null;
        var dimensionCount = 2;
        var xIndex = 0;
        var yIndex = 1;
        var dimensions = properties is null ? null : VecBytes(properties, PropInkDimensions);
        if (dimensions is { Length: >= 32 } && dimensions.Length % 32 == 0)
        {
            var count = dimensions.Length / 32;
            var foundX = -1;
            var foundY = -1;
            for (var index = 0; index < count; index++)
            {
                var guid = new Guid(dimensions.AsSpan(index * 32, 16));
                if (guid == InkDimensionX && foundX < 0)
                    foundX = index;
                else if (guid == InkDimensionY && foundY < 0)
                    foundY = index;
            }
            if (foundX >= 0 && foundY >= 0)
            {
                dimensionCount = count;
                xIndex = foundX;
                yIndex = foundY;
            }
            else if (count >= 2)
            {
                dimensionCount = count;
            }
        }
        var perDimension = values.Count / dimensionCount;
        if (perDimension <= 0 || xIndex >= dimensionCount || yIndex >= dimensionCount)
            return null;
        // Older or simpler ink data can carry more dimensions (pressure and so on); only X and Y are drawn.
        var xOffset = xIndex * perDimension;
        var yOffset = yIndex * perDimension;
        var points = new List<OneNoteInkPoint>(perDimension);
        double x = 0;
        double y = 0;
        for (var i = 0; i < perDimension; i++)
        {
            var dx = values[xOffset + i];
            var dy = values[yOffset + i];
            if (i == 0)
            {
                x = dx;
                y = dy;
            }
            else
            {
                x += dx;
                y += dy;
            }
            var px = (float)(x * scaleX);
            var py = (float)(y * scaleY);
            if (float.IsFinite(px) && float.IsFinite(py))
                points.Add(new OneNoteInkPoint(px, py));
        }
        if (points.Count == 0)
            return null;
        var strokeWidth = properties is null ? 0f : GetFloat(properties, PropInkWidth) ?? 0f;
        var strokeHeight = properties is null ? 0f : GetFloat(properties, PropInkHeight) ?? 0f;
        var diameter = Math.Max(strokeWidth, strokeHeight);
        if (!float.IsFinite(diameter) || diameter <= 0)
            diameter = 35f;
        diameter = Math.Clamp(diameter, 5f, 2000f);
        var rawColor = properties is null ? 0u : GetU32(properties, PropInkColor) ?? 0u;
        var transparency = properties is null ? 0 : GetU8(properties, PropInkTransparency) ?? 0;
        var result = new OneNoteInkStroke
        {
            Diameter = diameter,
            Color = $"#{rawColor & 0xFF:X2}{(rawColor >> 8) & 0xFF:X2}{(rawColor >> 16) & 0xFF:X2}",
            Alpha = (byte)(255 - Math.Min(255, transparency)),
        };
        result.Points.AddRange(points);
        return result;
    }

    internal static bool TryDecodeMultiByteSigned(byte[] data, out List<long> values)
    {
        values = [];
        var position = 0;
        if (!TryReadMultiByteUInt(data, ref position, out var encodedLength))
            return false;
        var count = encodedLength >> 1;
        if (count > 4_000_000)
            return false;
        values.Capacity = (int)count;
        for (ulong i = 0; i < count; i++)
        {
            if (!TryReadMultiByteUInt(data, ref position, out var raw))
            {
                values.Clear();
                return false;
            }
            var shifted = (long)(raw >> 1);
            values.Add((raw & 1) != 0 ? -shifted : shifted);
        }
        return true;
    }

    private static bool TryReadMultiByteUInt(byte[] data, ref int position, out ulong value)
    {
        value = 0;
        var shift = 0;
        while (position < data.Length)
        {
            if (shift >= 64)
                return false;
            var current = data[position++];
            value |= (ulong)(current & 0x7F) << shift;
            if ((current & 0x80) == 0)
                return true;
            shift += 7;
        }
        return false;
    }

    private List<OneNoteParagraph> ParseRichText(OneNoteObject richText, OneNoteObjectSpace space, bool isTitle)
    {
        var result = new List<OneNoteParagraph>();
        if (richText.JcId != JcidRichTextNode)
            return result;
        var text = GetString(richText, PropRichEditTextUnicode);
        if (text is null)
        {
            var ascii = VecBytes(richText, PropTextExtendedAscii);
            if (ascii is not null)
                text = Encoding.Latin1.GetString(ascii).TrimEnd('\0');
        }
        text ??= "";
        var baseStyle = ParseStyleObject(ObjectRef(richText, PropParagraphStyle), space);
        var styleIds = ObjectRefs(richText, PropTextRunFormatting);
        var styles = new List<OneNoteCharStyle>();
        foreach (var styleId in styleIds)
            styles.Add(ParseStyleObject(styleId, space));
        if (styles.Count == 0)
            styles.Add(new OneNoteCharStyle());
        var indices = new List<uint>(VecU32(richText, PropTextRunIndex) ?? []);
        if (text.Length > 0 && text[0] == '\u000B' && indices.Count > 0 && indices[0] == 1)
        {
            var dropTrailingStyle = styles.Count - indices.Count;
            if (dropTrailingStyle is 0 or 1)
            {
                var shifted = new List<uint>();
                var valid = true;
                for (var index = 1; index < indices.Count; index++)
                {
                    if (indices[index] < 1)
                    {
                        valid = false;
                        break;
                    }
                    shifted.Add(indices[index] - 1);
                }
                if (valid)
                {
                    text = text[1..];
                    indices = shifted;
                    if (dropTrailingStyle == 1 && styles.Count > 0)
                        styles.RemoveAt(styles.Count - 1);
                }
            }
        }
        var paragraph = new OneNoteParagraph { IsTitle = isTitle };
        var tagPrefix = ParseNoteTagPrefix(richText, space);
        if (!string.IsNullOrEmpty(tagPrefix))
            paragraph.ListMarker = tagPrefix;
        paragraph.Align = GetParagraphAlignment(richText, PropParagraphAlignment) ?? baseStyle.Align ?? HAlign.Left;
        paragraph.SpaceBefore = ToHwpUnits(GetFloat(richText, PropParagraphSpaceBefore) ?? baseStyle.SpaceBefore);
        paragraph.SpaceAfter = ToHwpUnits(GetFloat(richText, PropParagraphSpaceAfter) ?? baseStyle.SpaceAfter);
        paragraph.LineSpacing = GetFloat(richText, PropParagraphLineSpacingExact) ?? baseStyle.LineSpacing;

        var utf16 = text;
        var bounds = new List<int> { 0 };
        foreach (var index in indices)
            bounds.Add((int)Math.Min(index, (uint)Math.Max(0, utf16.Length)));
        bounds.Add(utf16.Length);
        if (bounds.Count < 2)
            bounds.Add(utf16.Length);
        var runCount = bounds.Count - 1;
        var pendingLink = (string?)null;
        for (var i = 0; i < runCount; i++)
        {
            var start = Math.Min(bounds[i], utf16.Length);
            var end = Math.Min(bounds[i + 1], utf16.Length);
            if (end < start)
                end = start;
            var segment = utf16[start..end];
            var style = styles.Count == 0 ? new OneNoteCharStyle() : styles[Math.Min(i, styles.Count - 1)];
            var hidden = style.Hidden ?? false;
            if (hidden)
            {
                pendingLink = ExtractHyperlinkTarget(segment) ?? pendingLink;
                continue;
            }
            if (style.EmbeddedObject == true && segment.Length == 1 && (segment[0] == '\u000B' || segment[0] == '\uFFFC'))
            {
                paragraph.Runs.Add(new OneNoteRun { LineBreak = true });
                continue;
            }
            if (segment.Length == 0)
                continue;
            var link = style.Hyperlink == true ? pendingLink : null;
            if (style.Hyperlink != true)
                pendingLink = null;
            AddTextRuns(paragraph, segment, style, baseStyle, link);
        }
        result.Add(paragraph);
        return result;
    }

    private static string? ExtractHyperlinkTarget(string text)
    {
        const string marker = "\uFDDFHYPERLINK \"";
        var index = text.IndexOf(marker, StringComparison.Ordinal);
        if (index < 0)
            return null;
        var start = index + marker.Length;
        var end = text.IndexOf('"', start);
        return end < start ? null : text[start..end];
    }

    private static void AddTextRuns(OneNoteParagraph paragraph, string segment, OneNoteCharStyle style,
        OneNoteCharStyle baseStyle, string? link)
    {
        var builder = new StringBuilder();
        void Flush()
        {
            if (builder.Length == 0)
                return;
            paragraph.Runs.Add(new OneNoteRun
            {
                Text = builder.ToString(),
                Bold = style.Bold ?? baseStyle.Bold,
                Italic = style.Italic ?? baseStyle.Italic,
                Underline = style.Underline ?? baseStyle.Underline,
                Strike = style.Strike ?? baseStyle.Strike,
                Superscript = style.Superscript ?? baseStyle.Superscript,
                Subscript = style.Subscript ?? baseStyle.Subscript,
                Font = style.Font ?? baseStyle.Font,
                FontSize = style.FontSize ?? baseStyle.FontSize,
                Color = style.FontColor ?? baseStyle.FontColor,
                Highlight = style.Highlight ?? baseStyle.Highlight,
                Link = link,
            });
            builder.Clear();
        }
        foreach (var ch in segment)
        {
            if (ch is '\n' or '\r' or '\u000B')
            {
                Flush();
                paragraph.Runs.Add(new OneNoteRun { LineBreak = true, Link = link });
            }
            else if (ch != '\0' && (ch < '\uFDD0' || ch > '\uFDEF'))
            {
                builder.Append(ch);
            }
        }
        Flush();
    }

    private string ParseNoteTagPrefix(OneNoteObject richText, OneNoteObjectSpace space)
    {
        if (richText.Props.Get(PropNoteTags) is not { Kind: OneNoteValueKind.PropertyValues, Sets: { } sets } || sets.Count == 0)
            return "";
        var offset = CountObjectRefsBefore(richText, PropNoteTags);
        var builder = new StringBuilder();
        foreach (var set in sets)
        {
            var startOffset = offset;
            offset += set.Values.Sum(prop => CountObjectRefs(prop.Value));
            var definitionId = default(OneNoteExGuid);
            if (set.Get(PropNoteTagDefinitionOid) is { Kind: OneNoteValueKind.ObjectId } &&
                startOffset < richText.Props.ObjectIds.Count)
            {
                definitionId = richText.Map.ResolveObject(richText.Props.ObjectIds[startOffset], startOffset) ?? default;
            }
            var completed = false;
            if (set.Get(PropActionItemStatus) is { } status && status.Number is ulong raw)
                completed = (raw & 1) != 0;
            if (definitionId.IsNil)
                continue;
            var definition = space.GetObject(definitionId);
            if (definition is null)
                continue;
            var shape = GetU16(definition, PropNoteTagShape) ?? 0;
            if (IsCheckBoxShape(shape))
                builder.Append(completed ? "â˜‘" : "â˜");
        }
        return builder.ToString();
    }

    private static bool IsCheckBoxShape(ushort shape) =>
        shape is >= 1 and <= 12 or 28 or 30 or 32 or 48 or 50 or 52 or 69 or 71 or 73
            or >= 89 and <= 93 or >= 94 and <= 99;

    private OneNoteCharStyle ParseStyleObject(OneNoteExGuid styleId, OneNoteObjectSpace space)
    {
        if (styleId.IsNil)
            return new OneNoteCharStyle();
        var style = space.GetObject(styleId);
        if (style is null || style.JcId != JcidParagraphStyleObject)
            return new OneNoteCharStyle();
        return new OneNoteCharStyle
        {
            Bold = GetBool(style, PropBold),
            Italic = GetBool(style, PropItalic),
            Underline = GetBool(style, PropUnderline),
            Strike = GetBool(style, PropStrikethrough),
            Superscript = GetBool(style, PropSuperscript),
            Subscript = GetBool(style, PropSubscript),
            Font = GetString(style, PropFont),
            FontSize = GetU16(style, PropFontSize) is { } size ? size : null,
            FontColor = ColorRef(style, PropFontColor),
            Highlight = ColorRef(style, PropHighlight),
            Align = GetParagraphAlignment(style, PropParagraphAlignment),
            SpaceBefore = GetFloat(style, PropParagraphSpaceBefore),
            SpaceAfter = GetFloat(style, PropParagraphSpaceAfter),
            LineSpacing = GetFloat(style, PropParagraphLineSpacingExact),
            Hidden = GetBool(style, PropHidden),
            Hyperlink = GetBool(style, PropHyperlink),
            HyperlinkProtected = GetBool(style, PropHyperlinkProtected),
            MathFormatting = GetBool(style, PropMathFormatting),
            EmbeddedObject = GetBool(style, PropTextRunIsEmbeddedObject),
        };
    }

    private static int? ToHwpUnits(float? value) =>
        value is { } number && !float.IsNaN(number) ? (int)Math.Round(number * 3600) : null;

    private static HAlign? GetParagraphAlignment(OneNoteObject obj, uint property)
    {
        var value = GetU8(obj, property);
        return value switch
        {
            0 => HAlign.Left,
            1 => HAlign.Center,
            2 => HAlign.Right,
            _ => null,
        };
    }

    private static string? ColorRef(OneNoteObject obj, uint property)
    {
        var value = GetU32(obj, property);
        if (value is not { } raw)
            return null;
        if (((raw >> 24) & 0xFF) == 0xFF)
            return null;
        return $"#{(raw >> 16) & 0xFF:X2}{(raw >> 8) & 0xFF:X2}{raw & 0xFF:X2}";
    }

    private static string? Color(OneNoteObject obj, uint property)
    {
        var value = GetU32(obj, property);
        if (value is not { } raw)
            return null;
        return $"#{raw & 0xFF:X2}{(raw >> 8) & 0xFF:X2}{(raw >> 16) & 0xFF:X2}";
    }

    private OneNoteObject? unusedObject(OneNoteObject obj, uint property) => null;

    private static OneNoteExGuid ObjectRef(OneNoteObject obj, uint property, uint? alternate = null)
    {
        var value = obj.Props.Get(alternate ?? property);
        if (value is null || value.Kind != OneNoteValueKind.ObjectId)
            return default;
        var idx = obj.Props.IndexOf(alternate ?? property);
        var offset = 0;
        for (var i = 0; i < idx; i++)
            offset += CountObjectRefs(obj.Props.Values[i].Value);
        if (offset >= obj.Props.ObjectIds.Count)
            return default;
        return obj.Map.ResolveObject(obj.Props.ObjectIds[offset], offset) ?? default;
    }

    private static List<OneNoteExGuid> ObjectRefs(OneNoteObject obj, uint property)
    {
        var value = obj.Props.Get(property);
        if (value is null)
            return [];
        if (value.Kind == OneNoteValueKind.ObjectId)
            return [ObjectRef(obj, property)];
        if (value.Kind != OneNoteValueKind.ObjectIds)
            return [];
        var count = (int)Math.Min(value.Number, (ulong)int.MaxValue);
        var idx = obj.Props.IndexOf(property);
        var offset = 0;
        for (var i = 0; i < idx; i++)
            offset += CountObjectRefs(obj.Props.Values[i].Value);
        var result = new List<OneNoteExGuid>(count);
        for (var j = 0; j < count; j++)
        {
            var streamIndex = offset + j;
            if (streamIndex >= obj.Props.ObjectIds.Count)
                break;
            if (obj.Map.ResolveObject(obj.Props.ObjectIds[streamIndex], streamIndex) is { } id)
                result.Add(id);
        }
        return result;
    }

    private static int CountObjectRefsBefore(OneNoteObject obj, uint property)
    {
        var idx = obj.Props.IndexOf(property);
        var offset = 0;
        for (var i = 0; i < idx; i++)
            offset += CountObjectRefs(obj.Props.Values[i].Value);
        return offset;
    }

    private static List<OneNoteCellId> ObjectSpaceRefs(OneNoteObject obj, uint property)
    {
        var value = obj.Props.Get(property);
        if (value is null || value.Kind != OneNoteValueKind.ObjectSpaceIds)
            return [];
        var count = (int)Math.Min(value.Number, (ulong)int.MaxValue);
        var idx = obj.Props.IndexOf(property);
        var offset = 0;
        for (var i = 0; i < idx; i++)
            offset += CountObjectSpaceRefs(obj.Props.Values[i].Value);
        var result = new List<OneNoteCellId>(count);
        for (var j = 0; j < count; j++)
        {
            var streamIndex = offset + j;
            if (streamIndex >= obj.Props.ObjectSpaceIds.Count)
                break;
            if (obj.Map.ResolveObjectSpace(obj.Props.ObjectSpaceIds[streamIndex], j) is { } id)
                result.Add(id);
        }
        return result;
    }

    private static int CountObjectSpaceRefs(OneNotePropertyValue value)
    {
        switch (value.Kind)
        {
            case OneNoteValueKind.ObjectSpaceId:
                return 1;
            case OneNoteValueKind.ObjectSpaceIds:
                return (int)Math.Min(value.Number, (ulong)int.MaxValue);
            case OneNoteValueKind.PropertyValues when value.Sets is not null:
                return value.Sets.Sum(set => set.Values.Sum(prop => CountObjectSpaceRefs(prop.Value)));
            default:
                return 0;
        }
    }

    private static int CountObjectRefs(OneNotePropertyValue value)
    {
        switch (value.Kind)
        {
            case OneNoteValueKind.ObjectId:
                return 1;
            case OneNoteValueKind.ObjectIds:
                return (int)Math.Min(value.Number, (ulong)int.MaxValue);
            case OneNoteValueKind.PropertyValues when value.Sets is not null:
                return value.Sets.Sum(set => set.Values.Sum(prop => CountObjectRefs(prop.Value)));
            default:
                return 0;
        }
    }

    private static bool? GetBool(OneNoteObject? obj, uint property) =>
        obj?.Props.Get(property) is { Kind: OneNoteValueKind.Bool } value ? value.Bool : null;

    private static byte? GetU8(OneNoteObject? obj, uint property) =>
        obj?.Props.Get(property) switch
        {
            { Kind: OneNoteValueKind.UInt8 } value => (byte)value.Number,
            { Kind: OneNoteValueKind.UInt16 } value when value.Number <= byte.MaxValue => (byte)value.Number,
            { Kind: OneNoteValueKind.UInt32 } value when value.Number <= byte.MaxValue => (byte)value.Number,
            _ => null,
        };

    private static ushort? GetU16(OneNoteObject? obj, uint property) =>
        obj?.Props.Get(property) switch
        {
            { Kind: OneNoteValueKind.UInt16 } value => (ushort)value.Number,
            { Kind: OneNoteValueKind.UInt32 } value when value.Number <= ushort.MaxValue => (ushort)value.Number,
            _ => null,
        };

    private static uint? GetU32(OneNoteObject? obj, uint property) =>
        obj?.Props.Get(property) switch
        {
            { Kind: OneNoteValueKind.UInt32 } value => (uint)value.Number,
            { Kind: OneNoteValueKind.UInt8 } value => (uint)value.Number,
            { Kind: OneNoteValueKind.UInt16 } value => (uint)value.Number,
            _ => null,
        };

    private static float? GetFloat(OneNoteObject? obj, uint property) =>
        obj?.Props.Get(property) is { Kind: OneNoteValueKind.UInt32 } value
            ? BitConverter.Int32BitsToSingle((int)value.Number)
            : null;

    private static string? GetString(OneNoteObject? obj, uint property)
    {
        var bytes = VecBytes(obj, property);
        return bytes is null ? null : Encoding.Unicode.GetString(bytes).TrimEnd('\0');
    }

    private static byte[]? VecBytes(OneNoteObject? obj, uint property) =>
        obj?.Props.Get(property) is { Kind: OneNoteValueKind.Bytes } value ? value.Bytes : null;

    private static ushort[]? VecU16(OneNoteObject? obj, uint property)
    {
        var bytes = VecBytes(obj, property);
        if (bytes is null)
            return null;
        var values = new ushort[bytes.Length / 2];
        for (var i = 0; i < values.Length; i++)
            values[i] = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i * 2, 2));
        return values;
    }

    private static uint[]? VecU32(OneNoteObject? obj, uint property)
    {
        var bytes = VecBytes(obj, property);
        if (bytes is null)
            return null;
        var values = new uint[bytes.Length / 4];
        for (var i = 0; i < values.Length; i++)
            values[i] = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i * 4, 4));
        return values;
    }
}

