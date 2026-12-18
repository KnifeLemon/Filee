// Flows its visible children into equal-width columns; as many as fit, fewer when the window is narrow.

using Avalonia;
using Avalonia.Controls;

namespace Filee.App.Controls;

/// <summary>
/// Lays its visible children out in equal-width columns: as many as fit one <see cref="MinColumnWidth"/> each, up to
/// <see cref="MaxColumns"/>, and fewer (down to one) when there is less room. Children that are not visible take no
/// space, so a row of optional fields closes up on its own. The settings cards use it where a fixed grid either left
/// holes for hidden fields or clipped a long translation in a window that is narrower than the grid expected.
/// </summary>
public sealed class ColumnsPanel : Panel
{
    public static readonly StyledProperty<double> MinColumnWidthProperty =
        AvaloniaProperty.Register<ColumnsPanel, double>(nameof(MinColumnWidth), 220);

    public static readonly StyledProperty<int> MaxColumnsProperty =
        AvaloniaProperty.Register<ColumnsPanel, int>(nameof(MaxColumns), 3);

    public static readonly StyledProperty<double> ColumnSpacingProperty =
        AvaloniaProperty.Register<ColumnsPanel, double>(nameof(ColumnSpacing), 12);

    public static readonly StyledProperty<double> RowSpacingProperty =
        AvaloniaProperty.Register<ColumnsPanel, double>(nameof(RowSpacing), 10);

    public static readonly StyledProperty<double> TopGapProperty =
        AvaloniaProperty.Register<ColumnsPanel, double>(nameof(TopGap));

    static ColumnsPanel()
    {
        AffectsMeasure<ColumnsPanel>(MinColumnWidthProperty, MaxColumnsProperty, ColumnSpacingProperty, RowSpacingProperty, TopGapProperty);
    }

    /// <summary>The narrowest a column may get before the panel drops to one column fewer.</summary>
    public double MinColumnWidth
    {
        get => GetValue(MinColumnWidthProperty);
        set => SetValue(MinColumnWidthProperty, value);
    }

    /// <summary>The most columns the panel uses, however wide it is.</summary>
    public int MaxColumns
    {
        get => GetValue(MaxColumnsProperty);
        set => SetValue(MaxColumnsProperty, value);
    }

    public double ColumnSpacing
    {
        get => GetValue(ColumnSpacingProperty);
        set => SetValue(ColumnSpacingProperty, value);
    }

    public double RowSpacing
    {
        get => GetValue(RowSpacingProperty);
        set => SetValue(RowSpacingProperty, value);
    }

    /// <summary>
    /// Space above the first row, only while at least one child is visible. A panel whose fields are all hidden then
    /// takes no room at all, where a margin or the parent's spacing would still leave a gap.
    /// </summary>
    public double TopGap
    {
        get => GetValue(TopGapProperty);
        set => SetValue(TopGapProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var visible = VisibleChildren();
        if (visible.Count == 0)
            return default;

        var columns = ColumnsFor(availableSize.Width, visible.Count);
        var cell = double.IsInfinity(availableSize.Width)
            ? double.PositiveInfinity
            : Math.Max(0, (availableSize.Width - ColumnSpacing * (columns - 1)) / columns);

        var height = TopGap;
        var widest = 0.0;
        for (var start = 0; start < visible.Count; start += columns)
        {
            var rowHeight = 0.0;
            for (var i = start; i < Math.Min(start + columns, visible.Count); i++)
            {
                visible[i].Measure(new Size(cell, double.PositiveInfinity));
                rowHeight = Math.Max(rowHeight, visible[i].DesiredSize.Height);
                widest = Math.Max(widest, visible[i].DesiredSize.Width);
            }

            height += rowHeight + (start > 0 ? RowSpacing : 0);
        }

        var width = double.IsInfinity(availableSize.Width) ? widest * columns + ColumnSpacing * (columns - 1) : availableSize.Width;
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var visible = VisibleChildren();
        if (visible.Count == 0)
            return finalSize;

        var columns = ColumnsFor(finalSize.Width, visible.Count);
        var cell = Math.Max(0, (finalSize.Width - ColumnSpacing * (columns - 1)) / columns);

        var y = TopGap;
        for (var start = 0; start < visible.Count; start += columns)
        {
            var end = Math.Min(start + columns, visible.Count);

            // Measured again with the width the cell really got; this is a no-op when it matches the measure pass.
            var rowHeight = 0.0;
            for (var i = start; i < end; i++)
            {
                visible[i].Measure(new Size(cell, double.PositiveInfinity));
                rowHeight = Math.Max(rowHeight, visible[i].DesiredSize.Height);
            }

            for (var i = start; i < end; i++)
                visible[i].Arrange(new Rect((i - start) * (cell + ColumnSpacing), y, cell, rowHeight));

            y += rowHeight + RowSpacing;
        }

        return finalSize;
    }

    private List<Control> VisibleChildren() => Children.Where(child => child.IsVisible).ToList();

    /// <summary>How many columns fit in a width: one per <see cref="MinColumnWidth"/>, never more than children or the maximum.</summary>
    private int ColumnsFor(double width, int children)
    {
        var most = Math.Max(1, MaxColumns);
        var fit = double.IsInfinity(width)
            ? most
            : (int)Math.Floor((width + ColumnSpacing) / (Math.Max(1, MinColumnWidth) + ColumnSpacing));
        return Math.Max(1, Math.Min(Math.Min(most, fit), children));
    }
}
