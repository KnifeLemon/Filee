// Ink on a slide (p:contentPart). PowerPoint writes it as the choice of an mc:AlternateContent with a picture of the ink
// as the fallback; the picture, which PowerPoint drew itself, is what is drawn then. Without one the ink is drawn from
// its InkML part (InkReader), in the box of p14:xfrm. How that box and the ink's points go together isn't in the
// published schema of p14; in PowerPoint's files it is the box of the points.

using System.Xml.Linq;
using Filee.Engines.Documents;
using SkiaSharp;

namespace Filee.Engines.Slides;

internal sealed partial class PptxSlideReader
{
    /// <summary>Points of ink drawn in a deck, however often its slides show the same part.</summary>
    private const int MaxInkPoints = 4 * InkReader.MaxPoints;

    private int _inkPoints;

    /// <summary>The choice of an mc:AlternateContent that holds ink its fallback has no picture of; null for any other.</summary>
    internal static XElement? InkChoice(XElement alternate) =>
        alternate.Elements().Any(e => e.Name.LocalName == "Fallback" && e.Descendants().Any(d => d.Name.LocalName is "pic" or "sp"))
            ? null : alternate.Elements().FirstOrDefault(e => e.Name.LocalName == "Choice" && e.Elements().Any(c => c.Name.LocalName == "contentPart"));

    private SlideGroup? Ink(string part, XElement content)
    {
        if (_package.Ink(part, content, _cancellationToken) is not { } ink)
            return null;
        _inkPoints += ink.Strokes.Sum(s => s.Points.Length);
        if (_inkPoints > MaxInkPoints)
            throw DocumentLimits.Exceeded($"The slides hold more than {DocumentLimits.Count(MaxInkPoints)} points of ink.");
        var group = new SlideGroup();
        Place(group, content.Elements().First(e => e.Name.LocalName == "xfrm"));
        group.ChildBounds = SKRect.Create(group.Bounds.Width, group.Bounds.Height);
        foreach (var shape in InkOutlines.Shapes(ink, group.Bounds.Size, _editable))
        {
            _budget.Object();
            group.Children.Add(shape);
        }
        return group;
    }
}
