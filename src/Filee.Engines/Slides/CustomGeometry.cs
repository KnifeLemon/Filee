// Custom geometry (a:custGeom, ECMA-376 Part 1, 20.1.9.8) read as a definition ShapeGeometry evaluates, for readers of
// single shapes (DOCX and PPTX documents, spreadsheets). The slide reader has its own, which counts what a whole deck costs.

using System.Globalization;
using System.Xml.Linq;

namespace Filee.Engines.Slides;

internal static class CustomGeometry
{
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";

    /// <summary>
    /// The adjust values, guides, text rectangle and paths of <paramref name="custom"/>; null when its paths have more than
    /// <paramref name="maxCommands"/> commands together, each path counting as one more. Paths without commands draw nothing
    /// and are left out.
    /// </summary>
    public static GeometryDefinition? Read(XElement custom, int maxCommands)
    {
        var definition = new GeometryDefinition();
        foreach (var (list, target) in new[] { ("avLst", definition.Adjust), ("gdLst", definition.Guides) })
        {
            foreach (var guide in custom.Element(A + list)?.Elements(A + "gd").Take(ShapeGeometry.MaxGuides) ?? [])
                target.Add(((string?)guide.Attribute("name") ?? "", (string?)guide.Attribute("fmla") ?? ""));
        }
        if (custom.Element(A + "rect") is { } rect)
        {
            definition.TextRect = ((string?)rect.Attribute("l") ?? "l", (string?)rect.Attribute("t") ?? "t", (string?)rect.Attribute("r") ?? "r",
                (string?)rect.Attribute("b") ?? "b");
        }
        var count = 0;
        foreach (var path in custom.Element(A + "pathLst")?.Elements(A + "path") ?? [])
        {
            if (++count > maxCommands)
                return null;
            var commands = new List<GeometryCommand>();
            foreach (var element in path.Elements())
            {
                if (Command(element) is not { } command)
                    continue;
                if (++count > maxCommands)
                    return null;
                commands.Add(command);
            }
            if (commands.Count > 0)
            {
                definition.Paths.Add(new GeometryPathDefinition(Number(path, "w"), Number(path, "h"),
                    ShapeGeometry.FillMode((string?)path.Attribute("fill")), (string?)path.Attribute("stroke") is not ("0" or "false"), commands));
            }
        }
        return definition;
    }

    private static GeometryCommand? Command(XElement element)
    {
        string[] Points() => [.. element.Elements(A + "pt").Take(3).SelectMany(p => new[] { (string?)p.Attribute("x") ?? "0", (string?)p.Attribute("y") ?? "0" })];
        string Argument(string name) => (string?)element.Attribute(name) ?? "0";
        return element.Name.LocalName switch
        {
            "moveTo" => new GeometryCommand('M', Points()),
            "lnTo" => new GeometryCommand('L', Points()),
            "quadBezTo" => new GeometryCommand('Q', Points()),
            "cubicBezTo" => new GeometryCommand('C', Points()),
            "arcTo" => new GeometryCommand('A', [Argument("wR"), Argument("hR"), Argument("stAng"), Argument("swAng")]),
            "close" => new GeometryCommand('Z', []),
            _ => null,
        };
    }

    private static double Number(XElement element, string name) =>
        double.TryParse((string?)element.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : 0;
}
