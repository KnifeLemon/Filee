// The chart model → an OpenDocument chart object's content.xml (OpenDocument 1.3 Part 3, 11), so a chart read from a
// PowerPoint or OpenDocument deck stays a chart in the ODP writer's output (a draw:object beside the picture of it).
// OdfChartReader reads it back into the same model.
//
// Written: the plots' kinds (bar and column, line, area, pie, doughnut, scatter, radar, bubble) with a series' own
// chart:class in a combination and its axis (primary or secondary y), stacking and percent stacking, horizontal bars,
// 3D (chart:three-dimensional, chart:deep), markers and smooth lines, the pie's first slice (chart:angle-offset); the
// title, axis titles, axes (minimum, maximum, major interval, logarithmic, reversed, hidden, gridlines), the legend's
// position, data labels (value, percent, category, series, and where they stand); the colours of series and points as
// drawn (Office's or LibreOffice's palette resolved), the lines, tick marks and markers as drawn too (what Office draws by
// itself has to be written out: ODF programs have other defaults), the chart and plot area fills, gradients and hatches as named
// drawing styles in the object's styles.xml; the values in the chart's own table, a column per series (X and sizes
// beside them for scatter and bubble series, custom error lengths after them); number formats of axes, labels and
// equations as data styles; trendlines (chart:regression-curve) and error bars (chart:error-indicator); the 3D view as
// the plot area's dr3d:transform and dr3d:projection.
//
// What ODF can't say is written as near as it gets (the picture beside the object shows it as drawn): Excel's standard
// deviation bars stand around the series' mean, here around each point, and its statistics become constant lengths where
// ODF's own are worked out in another way; bars without end caps, the 3D view's depth and height, a moved equation, a
// trendline's place in the legend, a label's own text or place, a blended pattern (a plain colour) and the chart area's rounded corners lose that much.
//
// Kinds the ODF chart has no counterpart for (surface, bar or pie of pie, the Office 2016 kinds) are not written:
// such a chart stays its picture.

using System.Globalization;
using System.Text;
using Filee.Engines.Odf;
using Filee.Engines.Office.Sheets;
using SkiaSharp;
using OdfNames = Filee.Engines.Hwp.Hwpx.Odt.Odf;

namespace Filee.Engines.Charts;

internal static class OdfChartWriter
{
    /// <summary>The namespaces of a chart object's content.xml and styles.xml.</summary>
    private const string Namespaces =
        OdfNames.Namespaces + " xmlns:chart=\"urn:oasis:names:tc:opendocument:xmlns:chart:1.0\" xmlns:dr3d=\"urn:oasis:names:tc:opendocument:xmlns:dr3d:1.0\"" +
        " xmlns:number=\"urn:oasis:names:tc:opendocument:xmlns:datastyle:1.0\" xmlns:loext=\"urn:org:documentfoundation:names:experimental:office:xmlns:loext:1.0\"";

    /// <summary>A chart object's media type (its folder's manifest entry).</summary>
    public const string MediaType = "application/vnd.oasis.opendocument.chart";

    /// <summary>The name of the chart's own table, as LibreOffice names it.</summary>
    private const string Table = "local-table";

    /// <summary>Whether the chart can be written as an ODF chart: every plot of a kind ODF charts have.</summary>
    public static bool CanWrite(Chart chart) =>
        chart.Plots.Count > 0 && chart.Plots.All(p => p.Kind is ChartKind.Bar or ChartKind.Line or ChartKind.Area or ChartKind.Pie or ChartKind.Doughnut
            or ChartKind.Scatter or ChartKind.Radar or ChartKind.Bubble) && chart.Plots.Any(p => p.Series.Count > 0);

    /// <summary>The automatic styles of a chart object, and the gradients and hatches its styles.xml defines for them.</summary>
    private sealed class StyleSheet
    {
        private readonly StringBuilder _styles = new();
        private readonly StringBuilder _data = new();
        private readonly StringBuilder _drawing = new();
        private readonly Dictionary<string, string?> _formats = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
        private int _count;

        /// <summary>The automatic styles; data styles first, the styles that name them after.</summary>
        public string Automatic => $"{_data}{_styles}";

        /// <summary>The named draw:gradient and draw:hatch elements.</summary>
        public string Drawing => _drawing.ToString();

        /// <summary>A chart style with these properties, showing numbers in an Excel format code (null = as they are).</summary>
        public string Add(string properties, string? format = null)
        {
            var name = "ch" + (++_count).ToString(CultureInfo.InvariantCulture);
            var data = Format(format) is { } number ? $" style:data-style-name=\"{number}\"" : "";
            _styles.Append($"<style:style style:name=\"{name}\" style:family=\"chart\"{data}>{properties}</style:style>");
            return name;
        }

        /// <summary>The data style of a format code, or null for General and codes no data style says.</summary>
        private string? Format(string? code)
        {
            if (code is null)
                return null;
            if (!_formats.TryGetValue(code, out var name))
            {
                name = "N" + (_formats.Count + 1).ToString(CultureInfo.InvariantCulture);
                if (OdsNumberStyles.ToOdf(code, name) is var (xml, _))
                    _data.Append(xml);
                else
                    name = null;
                _formats[code] = name;
            }
            return name;
        }

        /// <summary>The name of the draw:<paramref name="element"/> with these attributes and content.</summary>
        public string Named(string element, string attributes, string content = "")
        {
            var key = element + attributes + content;
            if (!_names.TryGetValue(key, out var name))
            {
                _names[key] = name = element + (_names.Count + 1).ToString(CultureInfo.InvariantCulture);
                _drawing.Append($"<draw:{element} draw:name=\"{name}\"{attributes}").Append(content.Length == 0 ? "/>" : $">{content}</draw:{element}>");
            }
            return name;
        }
    }

    /// <summary>
    /// The content.xml and styles.xml of the chart object, <paramref name="width"/> × <paramref name="height"/> points;
    /// null when the chart can't be written as one.
    /// </summary>
    /// <param name="source">Where the values are, for a chart on a sheet: ".." in the spreadsheet around it (<paramref name="cells"/>), "." in its own table.</param>
    /// <param name="cells">The cells the series come from, all of them, as addresses ("'My sheet'.$B$2:.$B$9"); the chart's own table is a copy then.</param>
    public static (string Content, string Styles)? Write(Chart chart, float width, float height, string? source = null, IReadOnlyDictionary<ChartSeries, ChartCells>? cells = null)
    {
        if (!CanWrite(chart))
            return null;
        var sheet = new StyleSheet();
        string Style(string properties, string? format = null) => sheet.Add(properties, format);
        string Fill(ChartShapeStyle style, SKColor automatic) => FillOf(sheet, style, automatic);

        var first = chart.Plots[0];
        var series = chart.Plots.SelectMany(p => p.Series.Select(s => (Plot: p, Series: s))).ToList();
        var scatter = chart.Plots.Any(p => p.Kind is ChartKind.Scatter or ChartKind.Bubble);
        var pie = chart.Plots.All(p => p.Kind is ChartKind.Pie or ChartKind.Doughnut);

        // The table: a header row of names; per row a category, then each series' columns.
        var categories = series.Select(s => s.Series.Categories).FirstOrDefault(c => c is { Count: > 0 });
        var rows = Math.Max(series.Max(s => s.Series.Values.Count), categories?.Count ?? 0);
        var columns = new List<(string Header, Func<int, double?>? Value, Func<int, string?>? Text)>
        {
            ("", null, i => categories is not null && i < categories.Count ? categories[i] : (i + 1).ToString(CultureInfo.InvariantCulture)),
        };
        var addresses = new List<(int Values, int? X, int? Y, int Label)>();
        foreach (var (plot, s) in series)
        {
            int? x = null, y = null;
            if (plot.Kind == ChartKind.Scatter && s.XValues is { } xs)
            {
                columns.Add(($"{s.Name} X", i => i < xs.Count ? xs[i] : null, null));
                x = columns.Count - 1;
            }
            if (plot.Kind == ChartKind.Bubble)
            {
                var xs2 = s.XValues;
                columns.Add(($"{s.Name} X", i => xs2 is not null && i < xs2.Count ? xs2[i] : i + 1, null));
                x = columns.Count - 1;
                columns.Add(($"{s.Name} Y", i => i < s.Values.Count ? s.Values[i] : null, null));
                y = columns.Count - 1;
                var sizes = s.BubbleSizes ?? [];
                columns.Add((s.Name ?? "", i => i < sizes.Count ? sizes[i] : null, null));
            }
            else
            {
                columns.Add((s.Name ?? "", i => i < s.Values.Count ? s.Values[i] : null, null));
            }
            addresses.Add((columns.Count - 1, x, y, columns.Count - 1));
        }
        // Custom error lengths that differ by point stand in columns of their own, after the series.
        int? Lengths(string? name, string side, IReadOnlyList<double?>? values)
        {
            if (values is not { Count: > 0 })
                return null;
            columns.Add(($"{name} {side}", i => i < values.Count ? values[i] : null, null));
            return columns.Count - 1;
        }
        var errors = series.Select(s => ErrorBars(s.Series).Select(bars => (Bars: bars,
            Upper: PerPoint(bars) ? Lengths(s.Series.Name, "+", bars.PlusValues) : null,
            Lower: PerPoint(bars) ? Lengths(s.Series.Name, "−", bars.MinusValues) : null)).ToList()).ToList();

        string Cell(int column, int row) => $".${Letters(column)}${(row + 1).ToString(CultureInfo.InvariantCulture)}";
        string Range(int column) => $"{Table}{Cell(column, 1)}:{Cell(column, Math.Max(1, rows))}";

        var body = new StringBuilder();
        var area = Style($"<style:graphic-properties{Fill(chart.Area, SKColors.White)}{Stroke(chart.Area.Line, hidden: false, chart.Area.Line is null ? ChartDrawer.GridGray : null)}/>" + Text(chart.Text));
        body.Append($"<chart:chart{(source is null ? "" : $" xlink:href=\"{source}\" xlink:type=\"simple\"")} svg:width=\"{Pt(width)}\" svg:height=\"{Pt(height)}\" chart:class=\"{Class(first)}\" chart:style-name=\"{area}\">");
        if (chart.Title is { Lines.Count: > 0 } title)
        {
            var titleStyle = Style(Text(title.Style));
            body.Append($"<chart:title chart:style-name=\"{titleStyle}\">");
            foreach (var line in title.Lines)
                body.Append("<text:p>").Append(OdfXml.Escape(line)).Append("</text:p>");
            body.Append("</chart:title>");
        }
        if (chart.Legend is { } legend)
        {
            var position = legend.Position switch { "l" => "start", "t" => "top", "b" => "bottom", "tr" => "top-end", _ => "end" };
            body.Append($"<chart:legend chart:legend-position=\"{position}\" chart:style-name=\"{Style(Text(legend.Style))}\"/>");
        }

        var plotProperties = new StringBuilder();
        if (first.Horizontal)
            plotProperties.Append(" chart:vertical=\"true\"");
        if (first.Grouping == ChartGrouping.Stacked)
            plotProperties.Append(" chart:stacked=\"true\"");
        else if (first.Grouping == ChartGrouping.PercentStacked)
            plotProperties.Append(" chart:percentage=\"true\"");
        var view = first.ThreeD ? chart.View3D ?? (pie ? new ChartView3D(30, 0) : new ChartView3D()) : null;
        if (view is not null)
        {
            plotProperties.Append(" chart:three-dimensional=\"true\"").Append(first.SeriesInDepth ? " chart:deep=\"true\"" : "")
                .Append(view.RightAngleAxes && !pie ? " chart:right-angled-axes=\"true\"" : " chart:right-angled-axes=\"false\"");
        }
        if (first.Kind is ChartKind.Line or ChartKind.Scatter or ChartKind.Radar)
            plotProperties.Append(first.Markers ? " chart:symbol-type=\"automatic\"" : " chart:symbol-type=\"none\"");
        if (first.Kind == ChartKind.Scatter && !first.Lines)
            plotProperties.Append(" chart:lines=\"false\"");
        if (first.Kind is ChartKind.Pie or ChartKind.Doughnut)
            plotProperties.Append($" chart:angle-offset=\"{Number(((90 - first.FirstSliceAngle - (view?.RotY ?? 0)) % 360 + 360) % 360)}\"");
        if (first.Kind == ChartKind.Bar)
            plotProperties.Append($" chart:gap-width=\"{first.GapWidth.ToString(CultureInfo.InvariantCulture)}\" chart:overlap=\"{first.Overlap.ToString(CultureInfo.InvariantCulture)}\"");
        plotProperties.Append(LabelProperties(first.Labels));
        var plotStyle = Style($"<style:chart-properties chart:series-source=\"columns\"{plotProperties}/>");
        var whole = cells is not null ? "" : $" table:cell-range-address=\"{Table}.$A$1:.${Letters(columns.Count - 1)}${(rows + 1).ToString(CultureInfo.InvariantCulture)}\" chart:data-source-has-labels=\"both\"";
        body.Append($"<chart:plot-area chart:style-name=\"{plotStyle}\"{whole}{View(view, pie)}>");
        var categoryCells = cells is null ? Range(0) : series.Select(s => cells.GetValueOrDefault(s.Series)?.Categories).FirstOrDefault(c => c is not null) is { } named ? OdfXml.Escape(named) : null;

        if (!pie)
        {
            var categoryAxis = chart.Axis(first.AxisIds.ElementAtOrDefault(0));
            var valueAxis = chart.Axis(first.AxisIds.ElementAtOrDefault(1));
            body.Append(Axis("x", "primary-x", categoryAxis, scatter ? null : categoryCells, categoryAxis?.Format, sheet));
            body.Append(Axis("y", "primary-y", valueAxis, null, ValueFormat(valueAxis, chart.Plots.Where(p => !Secondary(first, p))), sheet));
            if (chart.Plots.FirstOrDefault(p => Secondary(first, p)) is { } second)
            {
                var secondAxis = chart.Axis(second.AxisIds[1]);
                body.Append(Axis("y", "secondary-y", secondAxis, null, ValueFormat(secondAxis, chart.Plots.Where(p => Secondary(first, p))), sheet));
            }
        }
        else
        {
            // A pie's categories go along its x axis too; ODF's slices go anticlockwise unless that axis is reversed.
            var direction = Style($"<style:chart-properties chart:reverse-direction=\"{(first.Clockwise ? "true" : "false")}\"/>");
            body.Append($"<chart:axis chart:dimension=\"x\" chart:name=\"primary-x\" chart:style-name=\"{direction}\">{(categoryCells is null ? "" : $"<chart:categories table:cell-range-address=\"{categoryCells}\"/>")}</chart:axis>");
        }

        for (var i = 0; i < series.Count; i++)
        {
            var (plot, s) = series[i];
            var (values, x, y, label) = addresses[i];
            var from = cells?.GetValueOrDefault(s);
            // A bubble series' own values are its sizes.
            var valueCells = from is null ? Range(values) : OdfXml.Escape((plot.Kind == ChartKind.Bubble ? from.Sizes : from.Values) ?? "");
            var labelCell = from is null ? Table + Cell(label, 0) : from.Name is { } nameCell ? OdfXml.Escape(nameCell) : null;
            var color = s.Style.Fill is { } own && own != SKColors.Transparent ? own : chart.Palette.Color(s.Index);
            var properties = new StringBuilder();
            if (plot.Kind is ChartKind.Line or ChartKind.Scatter or ChartKind.Radar)
            {
                properties.Append(ChartDrawer.MarkerOf(plot, s) is { } marker
                    ? $" chart:symbol-type=\"named-symbol\" chart:symbol-name=\"{Symbol(marker.Symbol)}\" chart:symbol-width=\"{Pt(marker.Size)}\" chart:symbol-height=\"{Pt(marker.Size)}\""
                    : " chart:symbol-type=\"none\"");
            }
            if (s.Smooth)
                properties.Append(" chart:interpolation=\"cubic-spline\"");
            var labels = s.Labels ?? plot.Labels;
            properties.Append(LabelProperties(labels));
            var line = plot.Kind is ChartKind.Line or ChartKind.Scatter or ChartKind.Radar && !plot.Filled
                ? (plot.Kind == ChartKind.Scatter && !plot.Lines ? " draw:stroke=\"none\"" : Stroke(s.Style.Line, hidden: false, color, plot.Kind == ChartKind.Scatter ? 1.5f : 2.25f))
                : Stroke(s.Style.Line, hidden: false);
            var graphic = plot.Kind is ChartKind.Pie or ChartKind.Doughnut ? "" : $"<style:graphic-properties{Fill(s.Style, color)}{line}/>";
            var seriesStyle = Style($"<style:chart-properties{properties}/>{graphic}{(labels is { Any: true } ? Text(labels.Style) : "")}",
                labels is { Value: true } ? labels.Format ?? s.Format : null);
            body.Append($"<chart:series chart:style-name=\"{seriesStyle}\" chart:values-cell-range-address=\"{valueCells}\"{(labelCell is null ? "" : $" chart:label-cell-address=\"{labelCell}\"")} chart:class=\"{Class(plot)}\"");
            if (Secondary(first, plot))
                body.Append(" chart:attached-axis=\"secondary-y\"");
            body.Append('>');
            if (y is { } yColumn)
                body.Append($"<chart:domain table:cell-range-address=\"{(from is null ? Range(yColumn) : OdfXml.Escape(from.Values ?? ""))}\"/>");
            if (x is { } xColumn)
                body.Append($"<chart:domain table:cell-range-address=\"{(from is null ? Range(xColumn) : OdfXml.Escape(from.X ?? ""))}\"/>");
            foreach (var trend in s.Trendlines)
                body.Append(Trendline(trend, color, sheet));
            foreach (var (bars, upper, lower) in errors[i])
                body.Append(ErrorIndicator(s, bars, upper is { } u ? Range(u) : null, lower is { } l ? Range(l) : null, sheet));
            // Points: their own fills, a pie's slices each in its colour.
            var points = s.Values.Count;
            if (plot.VaryColors || s.Points.Count > 0 || s.Explosion.Count > 0)
            {
                for (var p = 0; p < points; p++)
                {
                    var style = s.Points.GetValueOrDefault(p);
                    var pointColor = style?.Fill is { } f && f != SKColors.Transparent ? f : plot.VaryColors ? chart.Palette.Color(p) : color;
                    var offset = s.Explosion.TryGetValue(p, out var e) || s.Explosion.TryGetValue(-1, out e) ? $"<style:chart-properties chart:pie-offset=\"{e.ToString(CultureInfo.InvariantCulture)}\"/>" : "";
                    var look = style is { Fill: not null } or { Gradient: not null } or { Hatch: not null } ? style : plot.VaryColors ? ChartShapeStyle.Auto : s.Style;
                    var pointStyle = Style($"{offset}<style:graphic-properties{Fill(look, pointColor)}{Stroke(style?.Line ?? s.Style.Line, hidden: false)}/>");
                    body.Append($"<chart:data-point chart:style-name=\"{pointStyle}\"/>");
                }
            }
            else if (points > 0)
            {
                body.Append($"<chart:data-point chart:repeated=\"{points.ToString(CultureInfo.InvariantCulture)}\"/>");
            }
            body.Append("</chart:series>");
        }
        var wall = Style($"<style:graphic-properties{Fill(chart.PlotArea, SKColors.Transparent)}{Stroke(chart.PlotArea.Line, hidden: true)}/>");
        body.Append($"<chart:wall chart:style-name=\"{wall}\"/></chart:plot-area>");

        // The chart's own table.
        body.Append($"<table:table table:name=\"{Table}\"><table:table-header-columns><table:table-column/></table:table-header-columns>");
        body.Append($"<table:table-columns><table:table-column table:number-columns-repeated=\"{Math.Max(1, columns.Count - 1).ToString(CultureInfo.InvariantCulture)}\"/></table:table-columns>");
        body.Append("<table:table-header-rows><table:table-row>");
        foreach (var (header, _, _) in columns)
            body.Append(header.Length == 0 ? "<table:table-cell/>" : $"<table:table-cell office:value-type=\"string\"><text:p>{OdfXml.Escape(header)}</text:p></table:table-cell>");
        body.Append("</table:table-row></table:table-header-rows><table:table-rows>");
        for (var row = 0; row < rows; row++)
        {
            body.Append("<table:table-row>");
            foreach (var (_, value, text) in columns)
            {
                if (text is not null)
                {
                    body.Append($"<table:table-cell office:value-type=\"string\"><text:p>{OdfXml.Escape(text(row) ?? "")}</text:p></table:table-cell>");
                }
                else if (value?.Invoke(row) is { } number && double.IsFinite(number))
                {
                    var written = number.ToString("R", CultureInfo.InvariantCulture);
                    body.Append($"<table:table-cell office:value-type=\"float\" office:value=\"{written}\"><text:p>{written}</text:p></table:table-cell>");
                }
                else
                {
                    body.Append("<table:table-cell/>");
                }
            }
            body.Append("</table:table-row>");
        }
        body.Append("</table:table-rows></table:table></chart:chart>");

        return (OdfPackageWriter.Xml($"<office:document-content {Namespaces} office:version=\"1.3\"><office:automatic-styles>{sheet.Automatic}</office:automatic-styles>" +
                                     $"<office:body><office:chart>{body}</office:chart></office:body></office:document-content>"),
            OdfPackageWriter.Xml($"<office:document-styles {Namespaces} office:version=\"1.3\"><office:styles>{sheet.Drawing}</office:styles></office:document-styles>"));
    }

    // ───────────────────────── 3D view, trendlines, error bars ─────────────────────────

    /// <summary>
    /// The plot area's scene attributes for a 3D view: turned about the vertical axis, then tilted, as a matrix of the
    /// images of the three axes. A pie lies facing the viewer, so its tilt is what is left of 90° (its turn is in the
    /// first slice's angle).
    /// </summary>
    private static string View(ChartView3D? view, bool pie)
    {
        if (view is null)
            return "";
        var (st, ct) = pie ? (0, 1) : Math.SinCos(view.RotY * Math.PI / 180);
        var (se, ce) = Math.SinCos((pie ? Math.Abs(view.RotX) - 90 : view.RotX) * Math.PI / 180);
        double[] matrix = [ct, se * st, -ce * st, 0, ce, se, st, -se * ct, ce * ct];
        var perspective = !view.RightAngleAxes && view.Perspective > 0;
        return $" dr3d:transform=\"matrix ({string.Join(' ', matrix.Select(v => Number(Math.Round(v, 12) + 0.0)))} 0cm 0cm 0cm)\" dr3d:projection=\"{(perspective ? "perspective" : "parallel")}\"";
    }

    /// <summary>A trendline as a chart:regression-curve; its automatic line is the series' colour.</summary>
    private static string Trendline(ChartTrendline trend, SKColor color, StyleSheet sheet)
    {
        var type = trend.Kind switch
        {
            TrendKind.Exponential => "exponential",
            TrendKind.Logarithmic => "logarithmic",
            TrendKind.Polynomial => "polynomial",
            TrendKind.Power => "power",
            TrendKind.MovingAverage => "moving-average",
            _ => "linear",
        };
        var properties = new StringBuilder($" chart:regression-type=\"{type}\"");
        if (trend.Kind == TrendKind.Polynomial)
            properties.Append($" chart:regression-max-degree=\"{trend.Order.ToString(CultureInfo.InvariantCulture)}\"");
        if (trend.Kind == TrendKind.MovingAverage)
            properties.Append($" chart:regression-period=\"{trend.Period.ToString(CultureInfo.InvariantCulture)}\"");
        if (trend.Forward != 0)
            properties.Append($" chart:regression-extrapolate-forward=\"{Number(trend.Forward)}\"");
        if (trend.Backward != 0)
            properties.Append($" chart:regression-extrapolate-backward=\"{Number(trend.Backward)}\"");
        if (trend.Intercept is { } intercept)
            properties.Append($" chart:regression-force-intercept=\"true\" chart:regression-intercept-value=\"{Number(intercept)}\"");
        if (trend.Name is { Length: > 0 } name)
            properties.Append($" chart:regression-name=\"{OdfXml.Escape(name)}\"");
        var sb = new StringBuilder($"<chart:regression-curve chart:style-name=\"{sheet.Add($"<style:chart-properties{properties}/><style:graphic-properties{Stroke(trend.Line, hidden: false, color, 1.5f)}/>")}\">");
        if (trend.ShowEquation || trend.ShowRSquared)
        {
            sb.Append($"<chart:equation chart:display-equation=\"{(trend.ShowEquation ? "true" : "false")}\" chart:display-r-square=\"{(trend.ShowRSquared ? "true" : "false")}\"" +
                      $" chart:style-name=\"{sheet.Add(Text(trend.Style), trend.Format)}\"/>");
        }
        return sb.Append("</chart:regression-curve>").ToString();
    }

    /// <summary>The error bars ODF keeps of a series: one set along Y and one along X.</summary>
    private static IEnumerable<ChartErrorBars> ErrorBars(ChartSeries series) => series.ErrorBars.GroupBy(b => b.AlongX).Select(g => g.First());

    /// <summary>
    /// Whether the chart has values of its own no sheet's cells are named for: error lengths by point, which stand in the
    /// chart's own table only. A chart in a spreadsheet that has them keeps all its values there.
    /// </summary>
    public static bool HasOwnValues(Chart chart) => chart.Plots.SelectMany(p => p.Series).Any(s => ErrorBars(s).Any(PerPoint));

    /// <summary>Whether custom error lengths differ by point (cell ranges) instead of being one for all (constant).</summary>
    private static bool PerPoint(ChartErrorBars bars) =>
        bars.Amount == ErrorAmount.Custom && Math.Max(bars.PlusValues?.Count ?? 0, bars.MinusValues?.Count ?? 0) > 1;

    /// <summary>
    /// Error bars as a chart:error-indicator: a percentage, custom lengths and LibreOffice's statistics as such, a fixed
    /// length and Excel's statistics (which ODF's categories work out in another way) as constant lengths.
    /// </summary>
    private static string ErrorIndicator(ChartSeries series, ChartErrorBars bars, string? upper, string? lower, StyleSheet sheet)
    {
        static string Constant(double plus, double minus) =>
            $" chart:error-category=\"constant\" chart:error-upper-limit=\"{Number(Math.Abs(plus))}\" chart:error-lower-limit=\"{Number(Math.Abs(minus))}\"";
        var (_, deviation, error) = bars.Amount is ErrorAmount.StandardDeviation or ErrorAmount.StandardError or ErrorAmount.Variance
            ? ChartTrend.Statistics((bars.AlongX ? series.XValues ?? [] : series.Values).Where(v => v is not null).Select(v => v!.Value), bars.Office)
            : default;
        var length = bars.Amount switch
        {
            ErrorAmount.Percentage => $" chart:error-category=\"percentage\" chart:error-percentage=\"{Number(bars.Value)}\"",
            ErrorAmount.StandardDeviation when !bars.Office && bars.Value == 1 => " chart:error-category=\"standard-deviation\"",
            ErrorAmount.StandardDeviation => Constant(bars.Value * deviation, bars.Value * deviation),
            ErrorAmount.StandardError when !bars.Office => " chart:error-category=\"standard-error\"",
            ErrorAmount.StandardError => Constant(error, error),
            ErrorAmount.Variance => " chart:error-category=\"variance\"",
            ErrorAmount.Custom when upper is not null || lower is not null => " chart:error-category=\"cell-range\"" +
                (upper is null ? "" : $" chart:error-upper-range=\"{upper}\"") + (lower is null ? "" : $" chart:error-lower-range=\"{lower}\""),
            ErrorAmount.Custom => Constant(bars.PlusValues?.FirstOrDefault() ?? 0, bars.MinusValues?.FirstOrDefault() ?? 0),
            _ => Constant(bars.Value, bars.Value),
        };
        var style = sheet.Add($"<style:chart-properties{length} chart:error-upper-indicator=\"{(bars.Plus ? "true" : "false")}\" chart:error-lower-indicator=\"{(bars.Minus ? "true" : "false")}\"/>" +
                              $"<style:graphic-properties{Stroke(bars.Line, hidden: false, new SKColor(0x40, 0x40, 0x40))}/>");
        return $"<chart:error-indicator chart:dimension=\"{(bars.AlongX ? "x" : "y")}\" chart:style-name=\"{style}\"/>";
    }

    /// <summary>The number format a value axis shows: its own, or that of the first series drawn against it that has one (none for shares of 100 %).</summary>
    private static string? ValueFormat(ChartAxis? axis, IEnumerable<ChartPlot> plots)
    {
        if (axis?.Format is { } own)
            return own;
        var drawn = plots.ToList();
        return drawn.Any(p => p.Grouping == ChartGrouping.PercentStacked) ? "0%" : drawn.SelectMany(p => p.Series).FirstOrDefault(s => s.Format is not null)?.Format;
    }

    /// <summary>A plot drawn against another value axis than the first plot's: the secondary y axis.</summary>
    private static bool Secondary(ChartPlot first, ChartPlot plot) =>
        plot != first && plot.AxisIds.Count > 1 && first.AxisIds.Count > 1 && plot.AxisIds[1] != first.AxisIds[1]
        && plot.Kind is not (ChartKind.Pie or ChartKind.Doughnut);

    private static string Class(ChartPlot plot) => plot.Kind switch
    {
        ChartKind.Line => "chart:line",
        ChartKind.Area => "chart:area",
        ChartKind.Pie => "chart:circle",
        ChartKind.Doughnut => "chart:ring",
        ChartKind.Scatter => "chart:scatter",
        ChartKind.Radar => plot.Filled ? "chart:filled-radar" : "chart:radar",
        ChartKind.Bubble => "chart:bubble",
        _ => "chart:bar",
    };

    private static string Axis(string dimension, string name, ChartAxis? axis, string? categories, string? format, StyleSheet sheet)
    {
        var properties = new StringBuilder();
        properties.Append(axis is null || axis.Deleted ? " chart:visible=\"false\"" : " chart:visible=\"true\"");
        properties.Append(axis?.LabelPosition == "none" ? " chart:display-label=\"false\"" : " chart:display-label=\"true\"");
        if (axis?.Min is { } min)
            properties.Append($" chart:minimum=\"{Number(min)}\"");
        if (axis?.Max is { } max)
            properties.Append($" chart:maximum=\"{Number(max)}\"");
        if (axis?.MajorUnit is { } unit)
            properties.Append($" chart:interval-major=\"{Number(unit)}\"");
        if (axis?.LogBase is not null)
            properties.Append(" chart:logarithmic=\"true\"");
        if (axis?.Reversed == true)
            properties.Append(" chart:reverse-direction=\"true\"");
        if (axis is not null)
            properties.Append($" chart:tick-marks-major-outer=\"{(axis.MajorTicks is "out" or "cross" ? "true" : "false")}\" chart:tick-marks-major-inner=\"{(axis.MajorTicks is "in" or "cross" ? "true" : "false")}\"");
        var sb = new StringBuilder($"<chart:axis chart:dimension=\"{dimension}\" chart:name=\"{name}\" chart:style-name=\"{sheet.Add($"<style:chart-properties{properties}/>" + (axis is null ? "" : $"<style:graphic-properties{Stroke(axis.Line, hidden: false, ChartDrawer.AxisGray)}/>" + Text(axis.Style)), format)}\">");
        if (axis?.Title is { Lines.Count: > 0 } title)
        {
            sb.Append($"<chart:title chart:style-name=\"{sheet.Add(Text(title.Style))}\">");
            foreach (var line in title.Lines)
                sb.Append("<text:p>").Append(OdfXml.Escape(line)).Append("</text:p>");
            sb.Append("</chart:title>");
        }
        if (categories is not null)
            sb.Append($"<chart:categories table:cell-range-address=\"{categories}\"/>");
        Grid(axis?.MajorGridlines, "major");
        Grid(axis?.MinorGridlines, "minor");
        return sb.Append("</chart:axis>").ToString();

        void Grid(ChartLine? line, string kind)
        {
            if (line is { None: false })
                sb.Append($"<chart:grid chart:class=\"{kind}\" chart:style-name=\"{sheet.Add($"<style:graphic-properties{Stroke(line, hidden: false, ChartDrawer.GridGray)}/>")}\"/>");
        }
    }

    /// <summary>The ODF name of a marker's symbol.</summary>
    private static string Symbol(string symbol) => symbol switch
    {
        "circle" or "diamond" or "plus" or "x" => symbol,
        "triangle" => "arrow-up",
        "star" => "asterisk",
        "dash" or "dot" => "horizontal-bar",
        _ => "square",
    };

    private static string LabelProperties(ChartLabels? labels)
    {
        if (labels is not { Any: true })
            return "";
        var number = (labels.Value, labels.Percent) switch
        {
            (true, true) => "value-and-percentage",
            (true, false) => "value",
            (false, true) => "percentage",
            _ => "none",
        };
        var position = labels.Position switch
        {
            "outEnd" => "outside",
            "inEnd" or "inBase" => "inside",
            "ctr" => "center",
            "t" => "top",
            "b" => "bottom",
            "l" => "left",
            "r" => "right",
            "bestFit" => "avoid-overlap",
            _ => null,
        };
        return (position is null ? "" : $" chart:label-position=\"{position}\"") + $" chart:data-label-number=\"{number}\" chart:data-label-text=\"{(labels.Category ? "true" : "false")}\" chart:data-label-series=\"{(labels.Series ? "true" : "false")}\"";
    }

    // ───────────────────────── Fills, lines, text ─────────────────────────

    private static string FillOf(StyleSheet sheet, ChartShapeStyle style, SKColor automatic)
    {
        if (style.Gradient is { Stops.Count: > 1 } gradient)
        {
            // One opacity for the whole: the stops' mean.
            var alpha = (byte)Math.Round(gradient.Stops.Average(s => s.Color.Alpha));
            return $" draw:fill=\"gradient\" draw:fill-gradient-name=\"{Gradient(sheet, gradient)}\" draw:fill-color=\"{Hex(gradient.Stops[0].Color)}\"{Opacity(alpha)}";
        }
        var color = style.Fill ?? automatic;
        if (style.Hatch is { } hatch)
        {
            if (hatch.Blend is { } blend)
            {
                var back = hatch.Background ?? SKColors.White;
                byte Mix(byte from, byte to) => (byte)Math.Clamp(Math.Round(from + (to - from) * (double)blend), 0, 255);
                color = new SKColor(Mix(back.Red, hatch.Color.Red), Mix(back.Green, hatch.Color.Green), Mix(back.Blue, hatch.Color.Blue));
            }
            else
            {
                var lines = hatch.Crossings switch { >= 3 => "triple", 2 => "double", _ => "single" };
                var name = sheet.Named("hatch", $" draw:style=\"{lines}\" draw:color=\"{Hex(hatch.Color)}\" draw:distance=\"{Pt(Math.Clamp(hatch.Spacing, 0.5, 1000))}\" draw:rotation=\"{Degrees(hatch.Angle)}\"");
                return $" draw:fill=\"hatch\" draw:fill-hatch-name=\"{name}\"" +
                       (hatch.Background is { Alpha: > 0 } solid ? $" draw:fill-hatch-solid=\"true\" draw:fill-color=\"{Hex(solid)}\"" : " draw:fill-hatch-solid=\"false\"");
            }
        }
        return color.Alpha == 0 ? " draw:fill=\"none\"" : $" draw:fill=\"solid\" draw:fill-color=\"{Hex(color)}\"{Opacity(color.Alpha)}";
    }

    /// <summary>
    /// The name of a gradient's draw:gradient: two colours (one kept over a part, draw:border), the same at both edges
    /// (axial), or out from a centre (radial). Other gradients add LibreOffice's loext:gradient-stop colours, which plain
    /// ODF readers leave for the first and the last.
    /// </summary>
    private static string Gradient(StyleSheet sheet, ChartGradient gradient)
    {
        // From ODF's start colour: a line's first stop, a radial gradient's outside.
        var given = gradient.Radial ? gradient.Stops.Reverse().Select(s => (Offset: 1.0 - s.Position, s.Color)) : gradient.Stops.Select(s => (Offset: (double)s.Position, s.Color));
        var stops = given.Select(s => (Offset: double.IsFinite(s.Offset) ? Math.Clamp(s.Offset, 0, 1) : 0, s.Color)).OrderBy(s => s.Offset).ToList();
        if (stops[0].Offset > 0)
            stops.Insert(0, (0, stops[0].Color));
        if (stops[^1].Offset < 1)
            stops.Add((1, stops[^1].Color));
        var start = stops[0].Color;
        var end = stops[^1].Color;
        var kept = stops.TakeWhile(s => s.Color == start).Last().Offset;
        var (style, border, extra) = (gradient.Radial ? "radial" : "linear", 0.0, false);
        if (!gradient.Radial && start == end && stops.Find(s => Math.Abs(s.Offset - 0.5) < 0.001) is { Offset: > 0 } middle && middle.Color != start
            && stops.All(s => s == middle || s.Color == start && (Math.Min(s.Offset, 1 - s.Offset) < 0.001 || Math.Abs(Math.Min(s.Offset, 1 - s.Offset) - kept) < 0.001)))
        {
            (style, end, border) = ("axial", middle.Color, kept * 2);
        }
        else if (kept < 1 && stops.SkipWhile(s => s.Color == start).ToList() is [{ Offset: 1 }])
        {
            border = kept;
        }
        else
        {
            extra = start != end || kept < 1;
        }
        var centre = gradient.Radial ? $" draw:cx=\"{Percent(gradient.CenterX)}\" draw:cy=\"{Percent(gradient.CenterY)}\"" : "";
        var colours = extra
            ? string.Concat(stops.Select(s => $"<loext:gradient-stop svg:offset=\"{Number(Math.Round(s.Offset, 5))}\" loext:color-type=\"rgb\" loext:color-value=\"{Hex(s.Color)}\"/>"))
            : "";
        return sheet.Named("gradient", $" draw:style=\"{style}\"{centre} draw:start-color=\"{Hex(start)}\" draw:end-color=\"{Hex(end)}\"" +
                                       $" draw:start-intensity=\"100%\" draw:end-intensity=\"100%\" draw:angle=\"{Degrees(gradient.Radial ? 0 : 90 - gradient.Angle)}\" draw:border=\"{Percent(border)}\"", colours);
    }

    private static string Opacity(byte alpha) => alpha == 255 ? "" : $" draw:opacity=\"{Percent(alpha / 255.0)}\"";

    private static string Percent(double fraction) =>
        (double.IsFinite(fraction) ? Math.Clamp(Math.Round(fraction * 100, 2), 0, 100) : 0).ToString("0.##", CultureInfo.InvariantCulture) + "%";

    /// <summary>An angle from 0 to 360 with its unit (a bare number is tenths of a degree to some readers).</summary>
    private static string Degrees(double angle) =>
        (double.IsFinite(angle) ? Math.Round((angle % 360 + 360) % 360, 2) % 360 : 0).ToString("0.##", CultureInfo.InvariantCulture) + "deg";

    /// <summary>A line's attributes; with an <paramref name="automatic"/> colour, what the file doesn't say is written as drawn.</summary>
    private static string Stroke(ChartLine? line, bool hidden, SKColor? automatic = null, float width = 0.75f)
    {
        if (line is null && automatic is not null)
            line = new ChartLine(automatic);
        if (line is null)
            return hidden ? " draw:stroke=\"none\"" : "";
        if (line.None)
            return " draw:stroke=\"none\"";
        var sb = new StringBuilder(line.Dash is { Length: > 0 } ? " draw:stroke=\"dash\"" : " draw:stroke=\"solid\"");
        if ((line.Color ?? automatic) is { } color)
            sb.Append($" svg:stroke-color=\"{Hex(color)}\"");
        if ((line.Width ?? (automatic is null ? null : width)) is { } drawn && float.IsFinite(drawn))
            sb.Append($" svg:stroke-width=\"{Pt(Math.Clamp(drawn, 0, 100))}\"");
        return sb.ToString();
    }

    private static string Text(ChartTextStyle style)
    {
        var sb = new StringBuilder($"<style:text-properties fo:font-size=\"{Pt(Math.Clamp(style.Size, 1, 400))}\" fo:color=\"{Hex(style.Color)}\"");
        if (style.Family is { Length: > 0 } family)
            sb.Append($" fo:font-family=\"{OdfXml.Escape(family)}\"");
        if (style.Bold)
            sb.Append(" fo:font-weight=\"bold\"");
        if (style.Italic)
            sb.Append(" fo:font-style=\"italic\"");
        return sb.Append("/>").ToString();
    }

    /// <summary>Column letters of a 0-based column (A, B, …, Z, AA, …).</summary>
    private static string Letters(int column)
    {
        var sb = new StringBuilder();
        for (var n = column + 1; n > 0; n = (n - 1) / 26)
            sb.Insert(0, (char)('A' + (n - 1) % 26));
        return sb.ToString();
    }

    private static string Hex(SKColor color) => $"#{color.Red:x2}{color.Green:x2}{color.Blue:x2}";

    private static string Number(double value) => (double.IsFinite(value) ? value : 0).ToString("R", CultureInfo.InvariantCulture);

    private static string Pt(double points) => (double.IsFinite(points) ? Math.Round(points, 2) : 0).ToString("0.##", CultureInfo.InvariantCulture) + "pt";
}
