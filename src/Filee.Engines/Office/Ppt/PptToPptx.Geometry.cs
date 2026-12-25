// Custom geometry ([MS-ODRAW] 2.3.6): a freeform, scribble or other shape that isn't a preset (MSOSPT 0, "not
// primitive") keeps its outline as vertices and segments, which OfficeArtOutline reads. It becomes DrawingML custom
// geometry (a:custGeom) with one a:path for each path, in the same space. An outline Filee doesn't draw keeps the shape
// out of the translation (Dropped "freeform shapes"). All the points written for a deck are capped (MaxPathPoints).

using System.Globalization;
using System.Text;
using Filee.Engines.Documents;
using Filee.Engines.Office.OfficeArt;

namespace Filee.Engines.Office.Ppt;

internal sealed partial class PptToPptx
{
    /// <summary>Path points written for a whole deck at most (an arc counts as the Béziers it becomes).</summary>
    public const int MaxPathPoints = 1_000_000;

    private int _pathPoints;

    /// <summary>A complex property of the shape or, when it has none, of the master shape it inherits from.</summary>
    private ArraySegment<byte>? ComplexOf(OfficeArtShape shape, int pid)
    {
        var current = shape;
        for (var level = 0; level <= MaxMasterChain; level++)
        {
            if (current.Complex.TryGetValue(pid, out var at))
                return new ArraySegment<byte>(_file.Stream, at.Start, at.Length);
            if ((current.Flags & HaveMaster) == 0 || !current.Properties.TryGetValue(MasterShape, out var spid)
                || MasterShapeOf((int)spid) is not { } master || master == current)
                return null;
            current = master;
        }
        return null;
    }

    /// <summary>
    /// The a:custGeom of a shape's vertices; null when it has none, or a part of it Filee can't draw (the shape is then
    /// left out and named).
    /// </summary>
    private string? CustomGeometry(OfficeArtShape shape, Dictionary<int, uint> properties)
    {
        // A path Filee can't draw: the shape is named and counted where it is written (WriteShape).
        if (OfficeArtOutline.Read(properties, pid => ComplexOf(shape, pid), Count) is not { } outline)
            return null;
        var xml = new StringBuilder("<a:custGeom><a:avLst/><a:gdLst/><a:ahLst/><a:cxnLst/><a:rect l=\"l\" t=\"t\" r=\"r\" b=\"b\"/><a:pathLst>");
        foreach (var path in outline.Paths)
        {
            xml.Append(CultureInfo.InvariantCulture,
                $"<a:path w=\"{(long)Math.Round(outline.Width)}\" h=\"{(long)Math.Round(outline.Height)}\"{(path.Filled ? "" : " fill=\"none\"")}{(path.Stroked ? "" : " stroke=\"0\"")}>");
            foreach (var step in path.Steps)
            {
                xml.Append(step.Command switch
                {
                    OutlineCommand.Move => $"<a:moveTo>{Point(step.A)}</a:moveTo>",
                    OutlineCommand.Line => $"<a:lnTo>{Point(step.A)}</a:lnTo>",
                    OutlineCommand.Quad => $"<a:quadBezTo>{Point(step.A)}{Point(step.B)}</a:quadBezTo>",
                    OutlineCommand.Cubic => $"<a:cubicBezTo>{Point(step.A)}{Point(step.B)}{Point(step.C)}</a:cubicBezTo>",
                    _ => "<a:close/>",
                });
            }
            xml.Append("</a:path>");
        }
        return xml.Append("</a:pathLst></a:custGeom>").ToString();

        static string Point((double X, double Y) p) => string.Create(CultureInfo.InvariantCulture, $"<a:pt x=\"{(long)Math.Round(p.X)}\" y=\"{(long)Math.Round(p.Y)}\"/>");

        void Count()
        {
            if (++_pathPoints > MaxPathPoints)
                throw DocumentLimits.Exceeded($"The presentation's freeform shapes have more than {DocumentLimits.Count(MaxPathPoints)} points.");
        }
    }
}
