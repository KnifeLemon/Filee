// Mermaid's default light-theme colours, kept in one place for all diagram types.

namespace Filee.Engines.Vector.Mermaid;

internal static class MermaidPalette
{
    public const string Text = "#333333";
    public const string LabelText = "#333333";
    public const string Line = "#333333";
    public const string PrimaryFill = "#ECECFF";
    public const string PrimaryStroke = "#9370DB";
    public const string SecondaryFill = "#ffffde";
    public const string SecondaryStroke = "#aaaa33";
    public const string ClusterFill = "#ffffde";
    public const string ClusterStroke = "#aaaa33";
    public const string NoteFill = "#fff5ad";
    public const string NoteStroke = "#aaaa33";
    public const string DoneFill = "#8a90dd";
    public const string ActiveFill = "#bfc7ff";
    public const string CritFill = "#ff8888";
    public const string CritActiveFill = "#ffcccc";
    public const string ActorFill = "#ECECFF";
    public const string ActorStroke = "#9370DB";
    public const string Muted = "#666666";

    /// <summary>Twelve distinct, legible wedge/bar colours (Mermaid's cScale0..cScale11).</summary>
    public static readonly string[] Series =
    [
        "#ECECFF", "#ffffde", "#d5e8d4", "#ffe6cc", "#dae8fc", "#f8cecc",
        "#e1d5e7", "#fff2cc", "#c7e9c0", "#f5c7c7", "#cde0f5", "#f0e0c0",
    ];
}
