// The writer's shapes in a spreadsheet (Office/Sheets/OdsWriter.Drawings.cs): the same draw: elements, placed from the
// corner of the cell they are anchored to, with their automatic styles, named fills, pictures and chart objects. A
// chart there can take its values from the spreadsheet's cells instead of a table of its own.

using System.Text;
using Filee.Engines.Charts;
using Filee.Engines.Documents;
using Filee.Engines.Slides;
using SkiaSharp;

namespace Filee.Engines.Odf.Draw;

internal sealed partial class OdpWriter
{
    /// <summary>For a spreadsheet: the cells a chart's series come from, or null for a chart that keeps its own values.</summary>
    private Func<Chart, IReadOnlyDictionary<ChartSeries, ChartCells>?>? _chartCells;

    /// <summary>The drawings of one spreadsheet.</summary>
    internal sealed class ForSheets : IDisposable
    {
        private readonly OdpWriter _writer;

        /// <param name="cells">The cells of the spreadsheet a chart's series come from, all of them, or null.</param>
        public ForSheets(DocumentLimits limits, Func<Chart, IReadOnlyDictionary<ChartSeries, ChartCells>?> cells, CancellationToken token = default)
        {
            _writer = new OdpWriter(new SlideDeck { Width = 1, Height = 1 }, limits, token, drawing: true) { _styles = new StyleSet("D"), _chartCells = cells };
            _writer._media.Name = "drawing";
        }

        /// <summary>The element of a shape, or null for one that shows nothing or can't be written.</summary>
        /// <param name="attributes">Attributes the spreadsheet adds: where it ends, its place from back to front.</param>
        public string? Element(SlideShape shape, string attributes)
        {
            var sb = new StringBuilder();
            _writer.Element(sb, shape, SKMatrix.Identity, 0, onMaster: false);
            if (sb.Length == 0)
                return null;
            var at = 1;
            while (sb[at] is not (' ' or '>' or '/'))
                at++;
            _characters += sb.Length;
            if (_characters > MaxXmlCharacters)
                throw DocumentLimits.TooLarge($"The spreadsheet's drawings would need more than {DocumentLimits.Count(MaxXmlCharacters)} characters of XML.");
            return sb.Insert(at, attributes).ToString();
        }

        private long _characters;

        /// <summary>The automatic styles, for content.xml.</summary>
        public string Styles => _writer._styles.Xml;

        /// <summary>The named fills, dashes and markers and the style the automatic ones build on, for office:styles.</summary>
        public string Named => "<style:style style:name=\"standard\" style:family=\"graphic\"><style:graphic-properties draw:stroke=\"solid\" draw:fill=\"solid\"/></style:style>" + _writer._named.Xml;

        /// <summary>The pictures and chart objects of the package.</summary>
        public IEnumerable<OdfPart> Parts => _writer._media.Parts.Concat(_writer._objects);

        public void Dispose() => _writer.Dispose();
    }

    /// <summary>The ranges a chart of a spreadsheet follows, for draw:notify-on-update-of-ranges.</summary>
    private static string Ranges(IReadOnlyDictionary<ChartSeries, ChartCells> cells) =>
        string.Join(' ', cells.Values.SelectMany(c => new[] { c.Name, c.Categories, c.Values, c.X, c.Sizes }).OfType<string>().Distinct());
}
