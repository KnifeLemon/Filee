using Avalonia;
using Avalonia.Controls;

namespace Filee.App.Views;

/// <summary>
/// The slice-label fields of the preset and group editors (<see cref="ViewModels.SliceLabelFields"/>).
/// </summary>
/// <remarks>
/// With a wide enough view and both slots filled (the preset editor's Name and Convert-to), the six fields sit in two
/// rows: Icon, Name, Short name, Convert to; then Show on the slice and Text direction. Anywhere narrower, or without
/// the slots (the group editor), they stack in two-column rows as before.
/// </remarks>
public partial class SliceLabelFieldsView : UserControl
{
    /// <summary>Width from which the editors use their wide, compact layout.</summary>
    internal const double WideWidth = 580;

    public static readonly StyledProperty<object?> NameContentProperty =
        AvaloniaProperty.Register<SliceLabelFieldsView, object?>(nameof(NameContent));

    public static readonly StyledProperty<object?> TargetContentProperty =
        AvaloniaProperty.Register<SliceLabelFieldsView, object?>(nameof(TargetContent));

    private bool _wide;

    public SliceLabelFieldsView()
    {
        InitializeComponent();
        ApplyLayout();
    }

    /// <summary>The editor's Name field, shown first in the narrow layout and after the icon in the wide one.</summary>
    public object? NameContent
    {
        get => GetValue(NameContentProperty);
        set => SetValue(NameContentProperty, value);
    }

    /// <summary>The editor's Convert-to field.</summary>
    public object? TargetContent
    {
        get => GetValue(TargetContentProperty);
        set => SetValue(TargetContentProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == NameContentProperty)
        {
            NameSlot.Content = change.NewValue;
            ApplyLayout();
        }
        else if (change.Property == TargetContentProperty)
        {
            TargetSlot.Content = change.NewValue;
            ApplyLayout();
        }
        else if (change.Property == BoundsProperty)
        {
            var wide = Bounds.Width >= WideWidth;
            if (wide != _wide)
            {
                _wide = wide;
                ApplyLayout();
            }
        }
    }

    private void ApplyLayout()
    {
        var slots = NameContent is not null && TargetContent is not null;
        if (_wide && slots)
        {
            Order(IconCell, NameSlot, ShortNameCell, TargetSlot, ShowCell, DirectionCell);
            Fields.ColumnDefinitions = ColumnDefinitions.Parse("Auto,12,2*,12,120,12,3*");
            Place(IconCell, 0, 0, 1);
            Place(NameSlot, 0, 2, 1);
            Place(ShortNameCell, 0, 4, 1);
            Place(TargetSlot, 0, 6, 1);
            Place(ShowCell, 1, 0, 3, 14);
            Place(DirectionCell, 1, 4, 3, 14);
            return;
        }

        Order(NameSlot, TargetSlot, IconCell, ShortNameCell, ShowCell, DirectionCell);
        Fields.ColumnDefinitions = ColumnDefinitions.Parse("*,12,*");
        var row = 0;
        if (slots)
        {
            Place(NameSlot, 0, 0, 1);
            Place(TargetSlot, 0, 2, 1);
            row = 1;
        }

        Place(IconCell, row, 0, 1, row > 0 ? 14 : 0);
        Place(ShortNameCell, row, 2, 1, row > 0 ? 14 : 0);
        Place(ShowCell, row + 1, 0, 1, 14);
        Place(DirectionCell, row + 1, 2, 1, 14);
    }

    /// <summary>Tab goes through the cells in the order of the grid's children: the order they show in.</summary>
    private void Order(params Control[] cells)
    {
        for (var i = 0; i < cells.Length; i++)
        {
            var at = Fields.Children.IndexOf(cells[i]);
            if (at != i)
                Fields.Children.Move(at, i);
        }
    }

    /// <summary>Puts a control at a row, a column and a column span of its grid, with some space above it.</summary>
    internal static void Place(Control control, int row, int column, int columnSpan, double top = 0)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        Grid.SetColumnSpan(control, columnSpan);
        control.Margin = new Thickness(0, top, 0, 0);
    }
}
