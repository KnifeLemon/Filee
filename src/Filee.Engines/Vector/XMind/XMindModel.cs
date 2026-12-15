// In-memory model of an XMind mind map workbook (.xmind, #1004): sheets, hierarchical topics, detached (floating)
// topics, cross-topic relationships and optional style colours read from either XMind Zen/2020+ (content.json) or
// XMind 8 (content.xml).

namespace Filee.Engines.Vector.XMind;

/// <summary>The layout direction of a sheet's root topic.</summary>
internal enum XMindStructure
{
    /// <summary>Default mind map: root in the centre, main branches balanced to the right and left.</summary>
    BalancedMap,

    /// <summary>Logic chart / tree expanding to the right.</summary>
    LogicRight,

    /// <summary>Logic chart / tree expanding to the left.</summary>
    LogicLeft,

    /// <summary>Top-down organisation chart.</summary>
    OrgChartDown,
}

/// <summary>Optional styling carried by a topic, sheet or relationship.</summary>
internal sealed record XMindStyle(
    string? Fill = null,
    string? LineColor = null,
    string? TextColor = null,
    bool Bold = false,
    bool Italic = false);

/// <summary>One topic node in an XMind tree.</summary>
internal sealed record XMindTopic(
    string Id,
    string Title,
    IReadOnlyList<XMindTopic> Children,
    IReadOnlyList<string> Labels,
    bool HasNotes,
    string? Href,
    bool HasImage,
    XMindStyle? Style);

/// <summary>A labelled or unlabelled dashed relationship curve between two topics on a sheet.</summary>
internal sealed record XMindRelationship(
    string End1Id,
    string End2Id,
    string? Title,
    string? LineColor);

/// <summary>One sheet (tab) in an XMind workbook.</summary>
internal sealed record XMindSheet(
    string Id,
    string Title,
    XMindTopic Root,
    IReadOnlyList<XMindTopic> Detached,
    IReadOnlyList<XMindRelationship> Relationships,
    XMindStyle? Style,
    XMindStructure Structure);

/// <summary>A parsed XMind workbook containing one or more sheets.</summary>
internal sealed record XMindWorkbook(IReadOnlyList<XMindSheet> Sheets);
