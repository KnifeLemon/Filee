using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Filee.App.ViewModels;

namespace Filee.App.Views;

/// <summary>
/// The "Geotag from a track" window (<see cref="GeotagViewModel"/>): Enter saves the positions, Esc closes, and
/// coming back from Settings › Engines reads the photos once ExifTool is there.
/// </summary>
public partial class GeotagWindow : Window
{
    public GeotagWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKeyDownFirst, RoutingStrategies.Tunnel);
        Body.SizeChanged += (_, e) => Options.MaxHeight = Math.Max(0, e.NewSize.Height - PreviewArea.Height - PreviewArea.Margin.Top
            - PreviewArea.Margin.Bottom - PhotosArea.MinHeight - PhotosArea.Margin.Top);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not GeotagViewModel vm)
                return;
            vm.CloseRequested += Close;
            vm.ChooseTrackRequested += ChooseTrackAsync;
            Closed += (_, _) => vm.Dispose();
        };
        Opened += (_, _) => CameraBox.Focus();
        Activated += async (_, _) =>
        {
            if (DataContext is GeotagViewModel vm)
                await vm.RecheckEngineAsync();
        };
    }

    private async Task<string?> ChooseTrackAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Application.Current?.TryGetResource("geotag.track", null, out var title) is true && title is string s ? s : "GPX",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("GPX") { Patterns = ["*.gpx"] }],
        });
        return files.Count == 0 ? null : files[0].TryGetLocalPath();
    }

    private void OnKeyDownFirst(object? sender, KeyEventArgs e)
    {
        if (DataContext is not GeotagViewModel vm || e.KeyModifiers != KeyModifiers.None)
            return;
        if (this.GetLogicalDescendants().OfType<ComboBox>().Any(box => box.IsDropDownOpen)
            || e.Source is Control source && source.FindAncestorOfType<Button>(includeSelf: true) is { } button && button is not ToggleButton)
            return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Enter && vm.SaveCommand.CanExecute(null))
        {
            e.Handled = true;
            vm.SaveCommand.Execute(null);
        }
    }
}
