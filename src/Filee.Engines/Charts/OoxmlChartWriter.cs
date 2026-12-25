// The chart model → a DrawingML chart part (c:chartSpace, ECMA-376 Part 1, 21.2) and the workbook behind it, so a chart
// read from an OpenDocument presentation is a chart in the PPTX writer's output: drawn from the values cached in the
// part, edited from the workbook ("Edit Data"). ChartReader reads the part back into the same model.
//
// Written: every plot the model has but Office 2016's kinds (waterfall, funnel, treemap, sunburst, box and whisker; such
// a chart stays its picture): bars, lines, areas, pies, doughnuts, scatter, radar, bubble, surface, bar and pie of pie, flat
// and in 3D, several in one plot area on their axes; grouping, gaps, overlap, markers, smooth lines, high-low lines, up
// and down bars, drop lines, exploded slices, trendlines, error bars, data labels (single points' too), number formats,
// titles, axes, gridlines, the legend, the 3D view with its floor and walls, fills (solid, gradient, pattern) and lines.
// Colours are written as drawn: a series without one of its own has the colour the model's palette gives it (the file's
// theme is another one).
//
// The workbook has one sheet: the categories (their outer levels before them) in the first columns, then a column per
// series, with a column of X values before it and one of sizes after it where the series has them.
//
// dLblPos is written only where Office allows it for the kind of plot: a position a plot doesn't have makes PowerPoint
// refuse the whole file.

using System.Globalization;
using System.Text;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Office.Sheets;
using SkiaSharp;

namespace Filee.Engines.Charts;

internal static class OoxmlChartWriter
{
    /// <summary>The content type of a chart part.</summary>
    public const string ContentType = "application/vnd.openxmlformats-officedocument.drawingml.chart+xml";

    /// <summary>The content type of the workbook embedded with a chart.</summary>
    public const string WorkbookType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private const string Sheet = "Sheet1";

    /// <summary>EMU per point.</summary>
    private const double Emu = 12700;

    /// <summary>Points of a plot in varied colours that get their colour written.</summary>
    private const int MaxVaried = 1000;

    /// <summary>Whether the chart can be written: no plot of a kind only Office 2016's own chart parts have.</summary>
    public static bool CanWrite(Chart chart) =>
        chart.Plots.Any(p => p.Series.Count > 0)
        && chart.Plots.All(p => p.Kind is not (ChartKind.Waterfall or ChartKind.Funnel or ChartKind.Treemap or ChartKind.Sunburst or ChartKind.BoxWhisker));

    // ───────────────────────── Data ─────────────────────────

    /// <summary>Where a series' values are in the sheet (0-based columns); null for what it doesn't have.</summary>
    private sealed record Columns(int Values, int? X, int? Sizes);

    /// <summary>The sheet's layout: columns of category levels, and each series' columns.</summary>
    private sealed record SheetLayout(int CategoryLevels, IReadOnlyDictionary<ChartSeries, Columns> Series, ChartSeries? Categories)
    {
        /// <summary>For a chart on a sheet: the workbook's own cells the series come from (what has none is written as values).</summary>
        public IReadOnlyDictionary<ChartSeries, ChartCells>? Cells { get; init; }
    }

    private static SheetLayout Arrange(Chart chart)
    {
        var all = chart.Plots.SelectMany(p => p.Series.Select(s => (Plot: p, Series: s))).ToList();
        var categories = all.Select(s => s.Series).FirstOrDefault(s => s.Categories is { Count: > 0 });
        var levels = 1 + (categories?.CategoryLevels?.Count ?? 0);
        var column = levels;
        var places = new Dictionary<ChartSeries, Columns>(ReferenceEqualityComparer.Instance);
        foreach (var (plot, series) in all)
        {
            int? x = Free(plot) && series.XValues is not null ? column++ : null;
            var values = column++;
            int? sizes = plot.Kind == ChartKind.Bubble ? column++ : null;
            places[series] = new Columns(values, x, sizes);
        }
        return new SheetLayout(levels, places, categories);
    }

    /// <summary>A plot with numbers along both axes.</summary>
    private static bool Free(ChartPlot plot) => plot.Kind is ChartKind.Scatter or ChartKind.Bubble;

    private static bool Round(ChartPlot plot) => plot.Kind is ChartKind.Pie or ChartKind.Doughnut or ChartKind.OfPie;

    /// <summary>The workbook behind the chart.</summary>
    public static byte[] Workbook(Chart chart)
    {
        var layout = Arrange(chart);
        var sheet = new Worksheet(Sheet);
        void Text(int row, int column, string? text)
        {
            if (!string.IsNullOrEmpty(text))
                sheet.Set(row, column, new SheetCell(text, CellStyle.Default));
        }
        void Numbers(int column, IReadOnlyList<double?>? values, string? format)
        {
            for (var i = 0; i < (values?.Count ?? 0); i++)
            {
                if (values![i] is { } value && double.IsFinite(value))
                    sheet.Set(i + 1, column, new SheetCell(Number(value), CellStyle.Default, IsNumber: true) { Value = value, NumberFormat = format });
            }
        }
        if (layout.Categories is { } categories)
        {
            for (var i = 0; i < categories.Categories!.Count; i++)
                Text(i + 1, layout.CategoryLevels - 1, categories.Categories[i]);
            for (var level = 0; level < layout.CategoryLevels - 1; level++)
            {
                // The levels go outwards from the one next to the categories: the outermost is the first column.
                var labels = categories.CategoryLevels![level];
                for (var i = 0; i < labels.Count; i++)
                    Text(i + 1, layout.CategoryLevels - 2 - level, labels[i]);
            }
        }
        foreach (var (series, place) in layout.Series)
        {
            Text(0, place.Values, series.Name);
            Numbers(place.Values, series.Values, series.Format);
            if (place.X is { } x)
                Numbers(x, series.XValues, null);
            if (place.Sizes is { } sizes)
                Numbers(sizes, series.BubbleSizes, null);
        }
        var book = new Workbook();
        book.Sheets.Add(sheet);
        return XlsxWriter.ToBytes(book);
    }

    // ───────────────────────── Chart part ─────────────────────────

    /// <summary>The chart part; <paramref name="workbook"/> is its relationship to the embedded workbook.</summary>
    public static string Xml(Chart chart, string workbook) => Xml(chart, Arrange(chart), workbook);

    /// <summary>
    /// The chart part of a chart on a sheet: its series refer to <paramref name="cells"/> of the workbook the chart is in,
    /// and hold what isn't in them themselves (c:numLit, c:strLit). It has no workbook of its own.
    /// </summary>
    public static string Xml(Chart chart, IReadOnlyDictionary<ChartSeries, ChartCells> cells) => Xml(chart, Arrange(chart) with { Cells = cells }, null);

    private static string Xml(Chart chart, SheetLayout layout, string? workbook)
    {
        var sb = new StringBuilder("<c:chartSpace xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
                                   "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
        sb.Append(Bool("date1904", chart.Date1904)).Append(Bool("roundedCorners", chart.RoundedCorners)).Append("<c:chart>");
        if (chart.Title is { } title)
            sb.Append(Title(title));
        sb.Append(Bool("autoTitleDeleted", chart.Title is null));
        if (chart.View3D is { } view)
        {
            sb.Append("<c:view3D>").Append(Val("rotX", (int)Math.Clamp(Math.Round(view.RotX), -90, 90)));
            if (view.HeightPercent != 100)
                sb.Append(Val("hPercent", Math.Clamp(view.HeightPercent, 5, 500)));
            sb.Append(Val("rotY", (int)Math.Clamp(Math.Round(view.RotY), 0, 360))).Append(Val("depthPercent", Math.Clamp(view.DepthPercent, 20, 2000)))
              .Append(Bool("rAngAx", view.RightAngleAxes)).Append(Val("perspective", Math.Clamp(view.Perspective, 0, 240))).Append("</c:view3D>");
            foreach (var (name, style) in new[] { ("floor", chart.Floor), ("sideWall", chart.SideWall), ("backWall", chart.BackWall) })
                sb.Append($"<c:{name}>{Val("thickness", 0)}{Shape(style)}</c:{name}>");
        }
        sb.Append("<c:plotArea>").Append(chart.PlotLayout is null ? "<c:layout/>" : Placed(chart.PlotLayout, plot: true));
        var axes = Axes(chart);
        foreach (var plot in chart.Plots)
            sb.Append(Plot(chart, plot, layout));
        foreach (var axis in axes.OrderBy(a => a.Id))
            sb.Append(Axis(axis));
        sb.Append(Shape(chart.PlotArea)).Append("</c:plotArea>");
        if (chart.Legend is { } legend)
        {
            sb.Append("<c:legend>").Append(Val("legendPos", legend.Position is "l" or "t" or "b" or "tr" ? legend.Position : "r"));
            foreach (var entry in legend.Deleted.Order())
                sb.Append("<c:legendEntry>").Append(Val("idx", entry)).Append(Bool("delete", true)).Append("</c:legendEntry>");
            sb.Append(Placed(legend.Layout, plot: false)).Append(Bool("overlay", legend.Overlay)).Append(TextProperties(legend.Style)).Append("</c:legend>");
        }
        sb.Append(Bool("plotVisOnly", true)).Append(Val("dispBlanksAs", chart.BlanksAs is "zero" or "span" ? chart.BlanksAs : "gap")).Append("</c:chart>");
        sb.Append(Shape(chart.Area)).Append(TextProperties(chart.Text));
        return sb.Append(workbook is null ? "" : $"<c:externalData r:id=\"{workbook}\"><c:autoUpdate val=\"0\"/></c:externalData>").Append("</c:chartSpace>").ToString();
    }

    // ───────────────────────── Axes ─────────────────────────

    /// <summary>
    /// The axes the plots name: the chart's own, each once, and hidden ones for ids the chart doesn't define, since a
    /// plot's axes must be there.
    /// </summary>
    private static List<ChartAxis> Axes(Chart chart)
    {
        var axes = new List<ChartAxis>();
        foreach (var plot in chart.Plots.Where(p => !Round(p)))
        {
            var ids = Ids(plot);
            for (var i = 0; i < ids.Length; i++)
            {
                if (axes.Any(a => a.Id == ids[i]))
                    continue;
                var known = chart.Axis(ids[i]) ?? new ChartAxis { Id = ids[i], Deleted = true, Position = i == 0 ? "b" : "l" };
                axes.Add(known with { CrossAxis = ids[i == 0 ? 1 : 0], IsValue = i == 1 || i == 0 && Free(plot), IsSeries = i == 2 });
            }
        }
        return axes;
    }

    /// <summary>A plot's axis ids: category (or X), value, and the series axis where its series stand in depth.</summary>
    private static uint[] Ids(ChartPlot plot)
    {
        var first = plot.AxisIds.ElementAtOrDefault(0) is > 0 and var x ? x : 1;
        var second = plot.AxisIds.ElementAtOrDefault(1) is > 0 and var y && y != first ? y : first ^ 0x100;
        if (plot.Kind != ChartKind.Surface && !(plot.ThreeD && plot.SeriesInDepth))
            return [first, second];
        var third = plot.AxisIds.ElementAtOrDefault(2) is > 0 and var z && z != first && z != second ? z : first ^ 0x200;
        return [first, second, third];
    }

    private static string Axis(ChartAxis axis)
    {
        var name = axis.IsSeries ? "serAx" : axis.IsValue ? "valAx" : "catAx";
        var sb = new StringBuilder($"<c:{name}>").Append(Val("axId", axis.Id)).Append("<c:scaling>");
        if (axis.IsValue && axis.LogBase is { } log)
            sb.Append(Val("logBase", Number(Math.Clamp(log, 2, 1000))));
        sb.Append(Val("orientation", axis.Reversed ? "maxMin" : "minMax"));
        // A scale with its ends the wrong way round is one Office refuses.
        var ordered = !(axis.Min >= axis.Max);
        if (axis.IsValue && ordered && axis.Max is { } max)
            sb.Append(Val("max", Number(max)));
        if (axis.IsValue && ordered && axis.Min is { } min)
            sb.Append(Val("min", Number(min)));
        sb.Append("</c:scaling>").Append(Bool("delete", axis.Deleted)).Append(Val("axPos", axis.Position is "l" or "r" or "t" ? axis.Position : "b"));
        foreach (var (grid, line) in new[] { ("majorGridlines", axis.MajorGridlines), ("minorGridlines", axis.MinorGridlines) })
        {
            if (line is { None: false })
                sb.Append(Extra(grid, line));
        }
        if (axis.Title is { } title)
            sb.Append(Title(title));
        sb.Append($"<c:numFmt formatCode=\"{Escape(axis.Format ?? "General")}\" sourceLinked=\"{(axis.Format is null ? 1 : 0)}\"/>")
          .Append(Val("majorTickMark", axis.MajorTicks is "in" or "cross" or "none" ? axis.MajorTicks : "out")).Append(Val("minorTickMark", "none"))
          .Append(Val("tickLblPos", axis.LabelPosition is "low" or "high" or "none" ? axis.LabelPosition : "nextTo"));
        if (axis.Line is not null)
            sb.Append("<c:spPr>").Append(Line(axis.Line)).Append("</c:spPr>");
        sb.Append(TextProperties(axis.Style, axis.LabelRotation)).Append(Val("crossAx", axis.CrossAxis));
        sb.Append(axis.Crosses == ChartCrossing.At ? Val("crossesAt", Number(axis.CrossesAt))
            : Val("crosses", axis.Crosses switch { ChartCrossing.Min => "min", ChartCrossing.Max => "max", _ => "autoZero" }));
        if (axis.IsValue)
        {
            sb.Append(Val("crossBetween", axis.Between ? "between" : "midCat"));
            if (axis.MajorUnit is > 0 and var unit)
                sb.Append(Val("majorUnit", Number(unit)));
        }
        else
        {
            if (!axis.IsSeries)
                sb.Append(Bool("auto", true)).Append(Val("lblAlgn", "ctr")).Append(Val("lblOffset", 100));
            if (axis.LabelSkip > 0)
                sb.Append(Val("tickLblSkip", axis.LabelSkip));
            if (!axis.IsSeries)
                sb.Append(Bool("noMultiLvlLbl", false));
        }
        return sb.Append($"</c:{name}>").ToString();
    }

    // ───────────────────────── Plots ─────────────────────────

    private static string Plot(Chart chart, ChartPlot plot, SheetLayout layout)
    {
        var three = plot.ThreeD && plot.Kind is ChartKind.Bar or ChartKind.Line or ChartKind.Area or ChartKind.Pie or ChartKind.Surface;
        var name = plot.Kind switch
        {
            ChartKind.Line => "line",
            ChartKind.Area => "area",
            ChartKind.Pie => "pie",
            ChartKind.Doughnut => "doughnut",
            ChartKind.Scatter => "scatter",
            ChartKind.Radar => "radar",
            ChartKind.Bubble => "bubble",
            ChartKind.Surface => "surface",
            ChartKind.OfPie => "ofPie",
            _ => "bar",
        } + (three ? "3DChart" : "Chart");
        var grouping = plot.Grouping switch
        {
            ChartGrouping.Stacked => "stacked",
            ChartGrouping.PercentStacked => "percentStacked",
            _ => plot.Kind == ChartKind.Bar && !(three && plot.SeriesInDepth) ? "clustered" : "standard",
        };
        var sb = new StringBuilder($"<c:{name}>");
        switch (plot.Kind)
        {
            case ChartKind.Bar:
                sb.Append(Val("barDir", plot.Horizontal ? "bar" : "col")).Append(Val("grouping", grouping));
                break;
            case ChartKind.Line or ChartKind.Area:
                sb.Append(Val("grouping", grouping));
                break;
            case ChartKind.Scatter:
                sb.Append(Val("scatterStyle", !plot.Lines ? "marker" : plot.Markers ? "lineMarker" : "line"));
                break;
            case ChartKind.Radar:
                sb.Append(Val("radarStyle", plot.Filled ? "filled" : plot.Markers ? "marker" : "standard"));
                break;
            case ChartKind.OfPie:
                sb.Append(Val("ofPieType", plot.OfPieBar ? "bar" : "pie"));
                break;
            case ChartKind.Surface:
                sb.Append(Bool("wireframe", plot.Wireframe));
                break;
        }
        if (plot.Kind != ChartKind.Surface)
            sb.Append(Bool("varyColors", plot.VaryColors));
        // c:order: the series' place among all of the chart's.
        var order = chart.Plots.TakeWhile(p => p != plot).Sum(p => p.Series.Count);
        foreach (var series in plot.Series)
            sb.Append(Series(chart, plot, series, layout, order++, three));
        if (plot.Kind != ChartKind.Surface && plot.Labels is { } labels)
            sb.Append(Labels(labels, null, plot, three));
        switch (plot.Kind)
        {
            case ChartKind.Bar:
                sb.Append(Val("gapWidth", Math.Clamp(plot.GapWidth, 0, 500)));
                if (three)
                    sb.Append(Val("gapDepth", Math.Clamp(plot.GapDepth, 0, 500))).Append(Val("shape", "box"));
                else
                    sb.Append(Val("overlap", Math.Clamp(plot.Overlap, -100, 100)));
                break;
            case ChartKind.Line:
                sb.Append(Extra("dropLines", plot.DropLines));
                if (three)
                {
                    sb.Append(Val("gapDepth", Math.Clamp(plot.GapDepth, 0, 500)));
                    break;
                }
                sb.Append(Extra("hiLowLines", plot.HighLowLines));
                if (plot.UpDownBars is { } bars)
                {
                    sb.Append("<c:upDownBars>").Append(Val("gapWidth", Math.Clamp(bars.GapWidth, 0, 500)))
                      .Append($"<c:upBars>{Shape(bars.Up)}</c:upBars><c:downBars>{Shape(bars.Down)}</c:downBars></c:upDownBars>");
                }
                sb.Append(Bool("marker", plot.Markers));
                break;
            case ChartKind.Area:
                sb.Append(Extra("dropLines", plot.DropLines));
                if (three)
                    sb.Append(Val("gapDepth", Math.Clamp(plot.GapDepth, 0, 500)));
                break;
            case ChartKind.Pie when !three:
                sb.Append(Val("firstSliceAng", Slice(plot)));
                break;
            case ChartKind.Doughnut:
                sb.Append(Val("firstSliceAng", Slice(plot))).Append(Val("holeSize", Math.Clamp(plot.HoleSize, 1, 90)));
                break;
            case ChartKind.Bubble:
                sb.Append(Val("bubbleScale", Math.Clamp(plot.BubbleScale, 0, 300))).Append(Bool("showNegBubbles", plot.NegativeBubbles))
                  .Append(Val("sizeRepresents", plot.BubbleWidth ? "w" : "area"));
                break;
            case ChartKind.Surface when plot.Bands.Count > 0:
                sb.Append("<c:bandFmts>");
                foreach (var (band, style) in plot.Bands.OrderBy(b => b.Key))
                    sb.Append("<c:bandFmt>").Append(Val("idx", band)).Append(Shape(style)).Append("</c:bandFmt>");
                sb.Append("</c:bandFmts>");
                break;
            case ChartKind.OfPie:
                sb.Append(Val("gapWidth", Math.Clamp(plot.GapWidth, 0, 500)));
                sb.Append(Val("splitType", plot.SplitType is "val" or "percent" or "cust" ? plot.SplitType : "pos"));
                if (plot.SplitPosition is { } split)
                    sb.Append(Val("splitPos", Number(split)));
                if (plot.SplitType == "cust")
                    sb.Append("<c:custSplit>").Append(string.Concat(plot.CustomSplit.Order().Select(p => Val("secondPiePt", p)))).Append("</c:custSplit>");
                sb.Append(Val("secondPieSize", Math.Clamp(plot.SecondPieSize, 5, 200))).Append(Extra("serLines", plot.SeriesLines));
                break;
        }
        if (!Round(plot))
        {
            foreach (var id in Ids(plot))
                sb.Append(Val("axId", id));
        }
        return sb.Append($"</c:{name}>").ToString();
    }

    private static int Slice(ChartPlot plot) =>
        double.IsFinite(plot.FirstSliceAngle) ? (int)Math.Clamp(Math.Round((plot.FirstSliceAngle % 360 + 360) % 360), 0, 360) : 0;

    private static string Series(Chart chart, ChartPlot plot, ChartSeries series, SheetLayout layout, int order, bool three)
    {
        var place = layout.Series[series];
        var cells = layout.Cells is null ? null : layout.Cells.GetValueOrDefault(series) ?? new ChartCells(null, null, null, null, null);
        // Where values are: the chart's own workbook, the cells of the workbook it is in, or nowhere.
        string? At(int column, int count, string? own) => cells is null ? Range(column, column, count) : own;
        var color = chart.Palette.Color(series.Index);
        var lined = !three && (plot.Kind is ChartKind.Line or ChartKind.Scatter || plot.Kind == ChartKind.Radar && !plot.Filled);
        var sb = new StringBuilder("<c:ser>").Append(Val("idx", series.Index)).Append(Val("order", order));
        if (series.Name is { } name && cells is not null && cells.Name is null)
            sb.Append($"<c:tx><c:v>{Escape(name)}</c:v></c:tx>");
        else if (series.Name is { } shown)
            sb.Append($"<c:tx><c:strRef><c:f>{Escape(cells?.Name ?? $"{Sheet}!{Cell(place.Values, 0)}")}</c:f><c:strCache>{Val("ptCount", 1)}<c:pt idx=\"0\"><c:v>{Escape(shown)}</c:v></c:pt></c:strCache></c:strRef></c:tx>");
        // The look, with the palette's colour where the series has none of its own.
        var style = series.Style;
        if (lined)
        {
            var line = style.Line ?? new ChartLine();
            style = style with { Line = plot.Kind == ChartKind.Scatter && !plot.Lines ? ChartLine.Hidden : line.None ? line : line with { Color = line.Color ?? color } };
        }
        else if (style.Fill is null && style.Gradient is null && style.Hatch is null)
        {
            style = style with { Fill = color };
        }
        if (plot.Kind != ChartKind.Surface)
            sb.Append(Shape(style));
        if (plot.Kind is ChartKind.Bar or ChartKind.Bubble)
            sb.Append(Bool("invertIfNegative", false));
        if (plot.Kind is ChartKind.Line or ChartKind.Scatter or ChartKind.Radar && series.Marker is { } marker)
            sb.Append(Marker(marker, color));
        if (plot.Kind is ChartKind.Pie or ChartKind.OfPie && series.Explosion.TryGetValue(-1, out var whole))
            sb.Append(Val("explosion", Math.Clamp(whole, 0, 400)));
        if (plot.Kind != ChartKind.Surface)
        {
            sb.Append(Points(chart, plot, series, lined, color));
            if (series.Labels is not null || series.PointLabels.Count > 0)
                sb.Append(Labels(series.Labels ?? plot.Labels ?? new ChartLabels(false, false, false, false, null, null, chart.Text), series.PointLabels, plot, three));
        }
        if (!three && plot.Kind is ChartKind.Bar or ChartKind.Line or ChartKind.Area or ChartKind.Scatter or ChartKind.Bubble)
        {
            foreach (var trend in series.Trendlines)
                sb.Append(Trendline(trend, color));
            foreach (var bars in series.ErrorBars.Take(Free(plot) ? 2 : 1))
                sb.Append(ErrorBars(bars, Free(plot)));
        }
        if (Free(plot))
        {
            if (place.X is { } x)
                sb.Append("<c:xVal>").Append(Numbers(At(x, series.XValues!.Count, cells?.X), series.XValues!, null)).Append("</c:xVal>");
            else if (series.Categories is { Count: > 0 })
                sb.Append("<c:xVal>").Append(Categories(series, layout, cells)).Append("</c:xVal>");
            sb.Append("<c:yVal>").Append(Numbers(At(place.Values, series.Values.Count, cells?.Values), series.Values, series.Format)).Append("</c:yVal>");
        }
        else
        {
            if (series.Categories is { Count: > 0 })
                sb.Append("<c:cat>").Append(Categories(series, layout, cells)).Append("</c:cat>");
            sb.Append("<c:val>").Append(Numbers(At(place.Values, series.Values.Count, cells?.Values), series.Values, series.Format)).Append("</c:val>");
        }
        if (!three && plot.Kind == ChartKind.Line || plot.Kind == ChartKind.Scatter)
            sb.Append(Bool("smooth", series.Smooth));
        if (place.Sizes is { } sizes)
            sb.Append("<c:bubbleSize>").Append(Numbers(At(sizes, series.BubbleSizes?.Count ?? 0, cells?.Sizes), series.BubbleSizes ?? [], null)).Append("</c:bubbleSize>").Append(Bool("bubble3D", series.Bubble3D));
        return sb.Append("</c:ser>").ToString();
    }

    /// <summary>The points with a look of their own (c:dPt): slices each in its colour, styled points, slices pulled out.</summary>
    private static string Points(Chart chart, ChartPlot plot, ChartSeries series, bool lined, SKColor color)
    {
        var round = Round(plot);
        var varied = plot.VaryColors && !lined && (round || plot.Kind is ChartKind.Bar or ChartKind.Bubble && chart.Plots.Sum(p => p.Series.Count) == 1);
        var points = new SortedSet<int>(series.Points.Keys);
        if (round)
            points.UnionWith(series.Explosion.Keys);
        if (varied)
            points.UnionWith(Enumerable.Range(0, Math.Min(series.Values.Count, MaxVaried)));
        var sb = new StringBuilder();
        foreach (var index in points.Where(i => i >= 0 && i < series.Values.Count))
        {
            var own = series.Points.GetValueOrDefault(index) ?? ChartShapeStyle.Auto;
            if (!lined && own.Fill is null && own.Gradient is null && own.Hatch is null)
                own = own with { Fill = varied ? chart.Palette.Color(index) : series.Style.Fill ?? color, Gradient = varied ? null : series.Style.Gradient, Hatch = varied ? null : series.Style.Hatch };
            if (own.Line is null && series.Style.Line is not null)
                own = own with { Line = series.Style.Line };
            sb.Append("<c:dPt>").Append(Val("idx", index));
            if (plot.Kind is ChartKind.Bar or ChartKind.Bubble)
                sb.Append(Bool("invertIfNegative", false));
            sb.Append(Bool("bubble3D", false));
            if (round && series.Explosion.TryGetValue(index, out var pulled))
                sb.Append(Val("explosion", Math.Clamp(pulled, 0, 400)));
            sb.Append(Shape(own)).Append("</c:dPt>");
        }
        return sb.ToString();
    }

    private static string Marker(ChartMarker marker, SKColor color)
    {
        var symbol = marker.Symbol is "none" or "circle" or "dash" or "diamond" or "dot" or "plus" or "square" or "star" or "triangle" or "x" ? marker.Symbol : "auto";
        if (symbol == "none")
            return "<c:marker><c:symbol val=\"none\"/></c:marker>";
        var style = marker.Style with { Fill = marker.Style.Fill ?? color, Line = marker.Style.Line ?? new ChartLine(color) };
        return $"<c:marker>{(symbol == "auto" ? "" : Val("symbol", symbol))}{Val("size", (int)Math.Clamp(Math.Round(marker.Size), 2, 72))}{Shape(style)}</c:marker>";
    }

    private static string Trendline(ChartTrendline trend, SKColor color)
    {
        var sb = new StringBuilder("<c:trendline>");
        if (trend.Name is { Length: > 0 } name)
            sb.Append($"<c:name>{Escape(name)}</c:name>");
        sb.Append("<c:spPr>").Append(Line((trend.Line ?? new ChartLine()) with { Color = trend.Line?.Color ?? color })).Append("</c:spPr>");
        sb.Append(Val("trendlineType", trend.Kind switch
        {
            TrendKind.Exponential => "exp",
            TrendKind.Logarithmic => "log",
            TrendKind.Polynomial => "poly",
            TrendKind.Power => "power",
            TrendKind.MovingAverage => "movingAvg",
            _ => "linear",
        }));
        if (trend.Kind == TrendKind.Polynomial)
            sb.Append(Val("order", Math.Clamp(trend.Order, 2, 6)));
        if (trend.Kind == TrendKind.MovingAverage)
            sb.Append(Val("period", Math.Clamp(trend.Period, 2, 255)));
        if (trend.Forward > 0)
            sb.Append(Val("forward", Number(trend.Forward)));
        if (trend.Backward > 0)
            sb.Append(Val("backward", Number(trend.Backward)));
        if (trend.Intercept is { } intercept)
            sb.Append(Val("intercept", Number(intercept)));
        sb.Append(Bool("dispRSqr", trend.ShowRSquared)).Append(Bool("dispEq", trend.ShowEquation));
        if (trend.ShowEquation || trend.ShowRSquared)
        {
            sb.Append("<c:trendlineLbl>").Append(Moved(trend.LabelOffset))
              .Append($"<c:numFmt formatCode=\"{Escape(trend.Format ?? "General")}\" sourceLinked=\"0\"/>").Append(TextProperties(trend.Style)).Append("</c:trendlineLbl>");
        }
        return sb.Append("</c:trendline>").ToString();
    }

    private static string ErrorBars(ChartErrorBars bars, bool free)
    {
        var sb = new StringBuilder("<c:errBars>");
        if (free)
            sb.Append(Val("errDir", bars.AlongX ? "x" : "y"));
        sb.Append(Val("errBarType", bars is { Plus: true, Minus: false } ? "plus" : bars is { Plus: false, Minus: true } ? "minus" : "both"));
        // Office has no variance: the bars are as long as the value the source gives.
        sb.Append(Val("errValType", bars.Amount switch
        {
            ErrorAmount.Percentage => "percentage",
            ErrorAmount.StandardDeviation => "stdDev",
            ErrorAmount.StandardError => "stdErr",
            ErrorAmount.Custom => "cust",
            _ => "fixedVal",
        })).Append(Bool("noEndCap", !bars.EndCap));
        if (bars.Amount == ErrorAmount.Custom)
        {
            foreach (var (name, values) in new[] { ("plus", bars.PlusValues), ("minus", bars.MinusValues) })
                sb.Append($"<c:{name}><c:numLit><c:formatCode>General</c:formatCode>{Cache(values ?? [])}</c:numLit></c:{name}>");
        }
        else
        {
            sb.Append(Val("val", Number(Math.Max(0, bars.Value))));
        }
        if (bars.Line is { } line)
            sb.Append("<c:spPr>").Append(Line(line)).Append("</c:spPr>");
        return sb.Append("</c:errBars>").ToString();
    }

    // ───────────────────────── Labels ─────────────────────────

    /// <summary>A label position this kind of plot has; null for one Office doesn't allow there.</summary>
    private static string? Position(string? position, ChartPlot plot, bool three)
    {
        string[] allowed = plot.Kind switch
        {
            ChartKind.Bar when !three => plot.Grouping == ChartGrouping.Standard ? ["outEnd", "ctr", "inEnd", "inBase"] : ["ctr", "inEnd", "inBase"],
            ChartKind.Line when !three => ["t", "b", "l", "r", "ctr"],
            ChartKind.Scatter or ChartKind.Bubble => ["t", "b", "l", "r", "ctr"],
            ChartKind.Pie or ChartKind.OfPie => ["bestFit", "ctr", "inEnd", "outEnd"],
            _ => [],
        };
        return allowed.Contains(position) ? position : null;
    }

    private static string Labels(ChartLabels labels, IReadOnlyDictionary<int, ChartLabels>? points, ChartPlot plot, bool three)
    {
        var sb = new StringBuilder("<c:dLbls>");
        foreach (var (index, label) in (points ?? new Dictionary<int, ChartLabels>()).OrderBy(p => p.Key))
        {
            sb.Append("<c:dLbl>").Append(Val("idx", index));
            if (label.Any)
            {
                sb.Append(Moved(label.Offset));
                if (label.Text is { Count: > 0 } text)
                    sb.Append("<c:tx>").Append(Rich(text, label.Style)).Append("</c:tx>");
                sb.Append(Shown(label, plot, three));
            }
            else
            {
                sb.Append(Bool("delete", true));
            }
            sb.Append("</c:dLbl>");
        }
        sb.Append(Shown(labels, plot, three));
        if (Round(plot))
            sb.Append(Bool("showLeaderLines", labels.LeaderLines));
        return sb.Append("</c:dLbls>").ToString();
    }

    private static string Shown(ChartLabels labels, ChartPlot plot, bool three)
    {
        var sb = new StringBuilder();
        if (labels.Format is { Length: > 0 } format)
            sb.Append($"<c:numFmt formatCode=\"{Escape(format)}\" sourceLinked=\"0\"/>");
        sb.Append("<c:spPr><a:noFill/><a:ln><a:noFill/></a:ln></c:spPr>").Append(TextProperties(labels.Style));
        if (Position(labels.Position, plot, three) is { } position)
            sb.Append(Val("dLblPos", position));
        sb.Append(Bool("showLegendKey", false)).Append(Bool("showVal", labels.Value)).Append(Bool("showCatName", labels.Category))
          .Append(Bool("showSerName", labels.Series)).Append(Bool("showPercent", labels.Percent)).Append(Bool("showBubbleSize", false));
        if (labels.Separator is { } separator)
            sb.Append($"<c:separator>{Escape(separator)}</c:separator>");
        return sb.ToString();
    }

    private static string Moved((double X, double Y)? offset) =>
        offset is not { } o ? "" : $"<c:layout><c:manualLayout>{Val("x", Number(o.X))}{Val("y", Number(o.Y))}</c:manualLayout></c:layout>";

    // ───────────────────────── Values ─────────────────────────

    /// <param name="cells">For a chart on a sheet, the cells of the workbook it is in.</param>
    private static string Categories(ChartSeries series, SheetLayout layout, ChartCells? cells)
    {
        var inner = layout.CategoryLevels - 1;
        var count = series.Categories!.Count;
        // Labels of several levels can't be written without cells: the inner ones are.
        if (cells is { Categories: null })
            return $"<c:strLit>{Val("ptCount", count)}{Strings(series.Categories)}</c:strLit>";
        if (series.CategoryLevels is { Count: > 0 } outer)
        {
            var sb = new StringBuilder($"<c:multiLvlStrRef><c:f>{Escape(cells?.Categories ?? Range(0, inner, count))}</c:f><c:multiLvlStrCache>{Val("ptCount", count)}");
            foreach (var level in outer.Prepend(series.Categories))
                sb.Append("<c:lvl>").Append(Strings(level)).Append("</c:lvl>");
            return sb.Append("</c:multiLvlStrCache></c:multiLvlStrRef>").ToString();
        }
        return $"<c:strRef><c:f>{Escape(cells?.Categories ?? Range(inner, inner, count))}</c:f><c:strCache>{Val("ptCount", count)}{Strings(series.Categories)}</c:strCache></c:strRef>";
    }

    private static string Strings(IReadOnlyList<string?> labels)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < labels.Count; i++)
        {
            if (labels[i] is { Length: > 0 } text)
                sb.Append($"<c:pt idx=\"{N(i)}\"><c:v>{Escape(text)}</c:v></c:pt>");
        }
        return sb.ToString();
    }

    /// <param name="cells">Where the values are; null for values the chart holds itself.</param>
    private static string Numbers(string? cells, IReadOnlyList<double?> values, string? format) => cells is null
        ? $"<c:numLit><c:formatCode>{Escape(format ?? "General")}</c:formatCode>{Cache(values)}</c:numLit>"
        : $"<c:numRef><c:f>{Escape(cells)}</c:f><c:numCache><c:formatCode>{Escape(format ?? "General")}</c:formatCode>{Cache(values)}</c:numCache></c:numRef>";

    private static string Cache(IReadOnlyList<double?> values)
    {
        var sb = new StringBuilder(Val("ptCount", values.Count));
        for (var i = 0; i < values.Count; i++)
        {
            if (values[i] is { } value && double.IsFinite(value))
                sb.Append($"<c:pt idx=\"{N(i)}\"><c:v>{Number(value)}</c:v></c:pt>");
        }
        return sb.ToString();
    }

    /// <summary>The <paramref name="count"/> rows under the header of columns <paramref name="from"/> to <paramref name="to"/>, as a formula.</summary>
    private static string Range(int from, int to, int count) =>
        $"{Sheet}!{Cell(from, 1)}" + (from == to && count <= 1 ? "" : ":" + Cell(to, Math.Max(1, count)));

    private static string Cell(int column, int row)
    {
        var letters = "";
        for (var n = column + 1; n > 0; n = (n - 1) / 26)
            letters = (char)('A' + (n - 1) % 26) + letters;
        return $"${letters}${N(row + 1)}";
    }

    // ───────────────────────── Text ─────────────────────────

    private static string Title(ChartTitle title)
    {
        var lines = title.Runs ?? [.. title.Lines.Select(l => (IReadOnlyList<ChartRun>)[new ChartRun(l, title.Style)])];
        return $"<c:title><c:tx>{Rich(lines, title.Style)}</c:tx>{Placed(title.Layout, plot: false)}{Bool("overlay", title.Overlay)}</c:title>";
    }

    private static string Rich(IReadOnlyList<IReadOnlyList<ChartRun>> lines, ChartTextStyle style)
    {
        var sb = new StringBuilder("<c:rich><a:bodyPr/><a:lstStyle/>");
        foreach (var line in lines)
        {
            sb.Append($"<a:p><a:pPr>{Run("defRPr", style)}</a:pPr>");
            foreach (var run in line.Where(r => r.Text.Length > 0))
            {
                // The model has a raised run at two thirds of its size, the file its full one.
                var full = run.Raise == 0 ? run.Style : run.Style with { Size = run.Style.Size * 1.5f };
                sb.Append("<a:r>").Append(Run("rPr", full, run.Raise)).Append($"<a:t>{Escape(run.Text)}</a:t></a:r>");
            }
            sb.Append("</a:p>");
        }
        if (lines.Count == 0)
            sb.Append("<a:p/>");
        return sb.Append("</c:rich>").ToString();
    }

    private static string TextProperties(ChartTextStyle style, double? rotation = null)
    {
        var turn = rotation is { } degrees && double.IsFinite(degrees) ? $" rot=\"{N((int)Math.Round(Math.Clamp(degrees, -90, 90) * 60000))}\" vert=\"horz\"" : "";
        return $"<c:txPr><a:bodyPr{turn}/><a:lstStyle/><a:p><a:pPr>{Run("defRPr", style)}</a:pPr><a:endParaRPr lang=\"en-US\"/></a:p></c:txPr>";
    }

    private static string Run(string element, ChartTextStyle style, float raise = 0)
    {
        var size = (int)Math.Round(Math.Clamp(float.IsFinite(style.Size) ? style.Size : 10, 1, 400) * 100);
        var sb = new StringBuilder($"<a:{element} sz=\"{N(size)}\" b=\"{(style.Bold ? 1 : 0)}\" i=\"{(style.Italic ? 1 : 0)}\"");
        if (raise != 0 && float.IsFinite(raise))
            sb.Append($" baseline=\"{N((int)Math.Round(raise / 1.5 * 100_000))}\"");
        sb.Append($"><a:solidFill>{Color(style.Color)}</a:solidFill>");
        if (style.Family is { Length: > 0 } family)
            sb.Append($"<a:latin typeface=\"{Escape(family)}\"/><a:ea typeface=\"{Escape(family)}\"/><a:cs typeface=\"{Escape(family)}\"/>");
        return sb.Append($"</a:{element}>").ToString();
    }

    // ───────────────────────── Fills and lines ─────────────────────────

    /// <summary>A c:spPr; empty when everything is automatic.</summary>
    private static string Shape(ChartShapeStyle style)
    {
        var fill = style.Gradient is { Stops.Count: >= 2 } gradient ? Gradient(gradient)
            : style.Hatch is { } hatch ? Hatch(hatch)
            : style.Fill is not { } color ? ""
            : color.Alpha == 0 ? "<a:noFill/>"
            : $"<a:solidFill>{Color(color)}</a:solidFill>";
        var line = style.Line is null ? "" : Line(style.Line);
        return fill.Length + line.Length == 0 ? "" : $"<c:spPr>{fill}{line}</c:spPr>";
    }

    private static string Gradient(ChartGradient gradient)
    {
        var stops = string.Concat(gradient.Stops.OrderBy(s => s.Position).Select(s => $"<a:gs pos=\"{Share(s.Position)}\">{Color(s.Color)}</a:gs>"));
        if (!gradient.Radial)
        {
            var angle = double.IsFinite(gradient.Angle) ? (int)Math.Round((gradient.Angle % 360 + 360) % 360 * 60000) % 21_600_000 : 0;
            return $"<a:gradFill rotWithShape=\"1\"><a:gsLst>{stops}</a:gsLst><a:lin ang=\"{N(angle)}\" scaled=\"0\"/></a:gradFill>";
        }
        return $"<a:gradFill rotWithShape=\"1\"><a:gsLst>{stops}</a:gsLst><a:path path=\"circle\"><a:fillToRect l=\"{Share(gradient.CenterX)}\" t=\"{Share(gradient.CenterY)}\" " +
               $"r=\"{Share(1 - gradient.CenterX)}\" b=\"{Share(1 - gradient.CenterY)}\"/></a:path></a:gradFill>";
    }

    private static string Hatch(ChartHatch hatch)
    {
        var angle = double.IsFinite(hatch.Angle) ? ((int)Math.Round(hatch.Angle % 360 / 45) % 4 + 4) % 4 : 0;
        var preset = hatch.Blend is { } blend
            ? "pct" + N(new[] { 5, 10, 20, 25, 30, 40, 50, 60, 70, 75, 80, 90 }.MinBy(p => Math.Abs(p - blend * 100)))
            : (angle, hatch.Crossings) switch
            {
                (0 or 2, > 1) => "cross",
                (_, > 1) => "diagCross",
                (0, _) => "horz",
                (1, _) => "upDiag",
                (2, _) => "vert",
                _ => "dnDiag",
            };
        return $"<a:pattFill prst=\"{preset}\"><a:fgClr>{Color(hatch.Color)}</a:fgClr><a:bgClr>{Color(hatch.Background ?? SKColors.White.WithAlpha(0))}</a:bgClr></a:pattFill>";
    }

    /// <summary>Lines of a plot or axis (gridlines, drop lines, ...) with their look; empty for none.</summary>
    private static string Extra(string name, ChartLine? line) =>
        line is null ? "" : line == new ChartLine() ? $"<c:{name}/>" : $"<c:{name}><c:spPr>{Line(line)}</c:spPr></c:{name}>";

    private static string Line(ChartLine line)
    {
        if (line.None)
            return "<a:ln><a:noFill/></a:ln>";
        var width = line.Width is { } w && float.IsFinite(w) ? $" w=\"{N((int)Math.Round(Math.Clamp(w, 0, 1584) * Emu))}\"" : "";
        var fill = line.Color is { } color ? $"<a:solidFill>{Color(color)}</a:solidFill>" : "";
        var dash = line.Dash switch
        {
            null or { Length: 0 } => "",
            { Length: >= 6 } => "lgDashDotDot",
            { Length: >= 4 } d => d[0] > 6 ? "lgDashDot" : "dashDot",
            [<= 2, ..] => "sysDot",
            [> 6, ..] => "lgDash",
            _ => "dash",
        };
        return $"<a:ln{width}>{fill}{(dash.Length > 0 ? $"<a:prstDash val=\"{dash}\"/>" : "")}<a:round/></a:ln>";
    }

    private static string Color(SKColor color) =>
        $"<a:srgbClr val=\"{color.Red:X2}{color.Green:X2}{color.Blue:X2}\"" + (color.Alpha == 255 ? "/>" : $"><a:alpha val=\"{Share(color.Alpha / 255.0)}\"/></a:srgbClr>");

    // ───────────────────────── Small parts ─────────────────────────

    /// <summary>A box placed from the chart's edges (c:layout); empty for the automatic place.</summary>
    private static string Placed(ChartLayout? layout, bool plot)
    {
        if (layout is not { } box)
            return "";
        var sb = new StringBuilder("<c:layout><c:manualLayout>");
        if (plot)
            sb.Append(Val("layoutTarget", box.Inner ? "inner" : "outer"));
        sb.Append(Val("xMode", "edge")).Append(Val("yMode", "edge")).Append(Val("x", Number(box.X))).Append(Val("y", Number(box.Y)));
        if (box.Width is { } width)
            sb.Append(Val("w", Number(width)));
        if (box.Height is { } height)
            sb.Append(Val("h", Number(height)));
        return sb.Append("</c:manualLayout></c:layout>").ToString();
    }

    private static string Val(string name, string value) => $"<c:{name} val=\"{value}\"/>";

    private static string Val(string name, long value) => Val(name, value.ToString(CultureInfo.InvariantCulture));

    private static string Bool(string name, bool value) => Val(name, value ? "1" : "0");

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>A fraction in 100 000ths.</summary>
    private static string Share(double fraction) => N((int)Math.Round(Math.Clamp(double.IsFinite(fraction) ? fraction : 0, 0, 1) * 100_000));

    private static string Number(double value) => (double.IsFinite(value) ? value : 0).ToString("R", CultureInfo.InvariantCulture);

    private static string Escape(string text) => HwpxWriter.Escape(text);
}
