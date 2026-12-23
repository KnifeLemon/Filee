using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Filee.App.ViewModels;

namespace Filee.App.Views;

/// <summary>
/// The "Shift dates" window (<see cref="ShiftDatesViewModel"/>): it opens on how to shift, Enter shifts and Esc closes,
/// as in the Metadata window, and coming back to it (from Settings › Engines) reads the dates once ExifTool is there.
/// </summary>
public partial class ShiftDatesWindow : Window
{
    public ShiftDatesWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKeyDownFirst, RoutingStrategies.Tunnel);
        // The options take the height the photos' few rows leave them, and scroll in the rest.
        Body.SizeChanged += (_, e) => Options.MaxHeight = Math.Max(0, e.NewSize.Height - PhotosArea.MinHeight - PhotosArea.Margin.Top);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not ShiftDatesViewModel vm)
                return;
            vm.CloseRequested += Close;
            Closed += (_, _) => vm.Dispose();
        };
        // Focus starts on the chosen way, for the keyboard and a screen reader; its outline only once the keyboard moves it.
        Opened += (_, _) => new[] { "MoveByChoice", "FirstPhotoChoice", "ZoneOnlyChoice" }.Select(this.FindControl<RadioButton>)
            .FirstOrDefault(choice => choice?.IsChecked == true)?.Focus();
        Activated += async (_, _) =>
        {
            if (DataContext is ShiftDatesViewModel vm)
                await vm.RecheckEngineAsync();
        };
    }

    private void OnKeyDownFirst(object? sender, KeyEventArgs e)
    {
        if (DataContext is not ShiftDatesViewModel vm || e.KeyModifiers != KeyModifiers.None)
            return;
        // A list open in a box takes its own keys (its items sit in a popup, outside the box); a button its own Enter (a
        // radio button or a box to tick doesn't).
        if (this.GetLogicalDescendants().OfType<ComboBox>().Any(box => box.IsDropDownOpen)
            || e.Source is Control source && source.FindAncestorOfType<Button>(includeSelf: true) is { } button && button is not ToggleButton)
            return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Enter && vm.ShiftCommand.CanExecute(null))
        {
            e.Handled = true;
            vm.ShiftCommand.Execute(null);
        }
    }
}
