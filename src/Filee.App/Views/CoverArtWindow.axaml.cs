// File picker, window-wide drag-and-drop, keyboard focus guard, and ViewModel lifecycle for the Cover art window.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Filee.App.Controls;
using Filee.App.Services;
using Filee.App.ViewModels;

namespace Filee.App.Views;

/// <summary>Window for replacing or removing audio cover art.</summary>
public partial class CoverArtWindow : Window
{
    private static readonly string[] PicturePatterns = ["*.jpg", "*.jpeg", "*.png", "*.webp", "*.bmp", "*.gif", "*.tif", "*.tiff"];
    private bool _dragHasFile;

    /// <summary>Initializes the window, its icon, drop handlers, and ViewModel lifecycle wiring.</summary>
    public CoverArtWindow()
    {
        InitializeComponent();
        DropIcon.Data = SliceIcons.Geometry("image-outline");
        AddHandler(KeyDownEvent, OnKeyDownFirst, RoutingStrategies.Tunnel);
        DragDrop.AddDragEnterHandler(this, OnDragEnter);
        DragDrop.AddDragOverHandler(this, OnDragOver);
        DragDrop.AddDragLeaveHandler(this, OnDragLeave);
        DragDrop.AddDropHandler(this, OnDrop);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not CoverArtViewModel vm)
                return;
            vm.CloseRequested += Close;
            Closed += (_, _) => vm.Dispose();
        };
    }

    private void OnKeyDownFirst(object? sender, KeyEventArgs e)
    {
        if (DataContext is not CoverArtViewModel vm || e.KeyModifiers != KeyModifiers.None)
            return;
        // Another button takes its own Enter (a checkbox does not).
        if (e.Source is Control source && source.FindAncestorOfType<Button>(includeSelf: true) is { } button && button is not ToggleButton)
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

    private async void ChooseClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not CoverArtViewModel vm)
            return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(vm.PicturesFilterName) { Patterns = PicturePatterns }],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
            await vm.ChooseAsync(path);
    }

    private void OnDragEnter(object? sender, DragEventArgs e)
    {
        _dragHasFile = DraggedFiles.Local(e.DataTransfer).Count > 0;
        OnDragOver(sender, e);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!_dragHasFile)
        {
            e.DragEffects = DragDropEffects.None;
            SetDragOver(false);
            return;
        }
        e.DragEffects = DragDropEffects.Copy;
        SetDragOver(true);
    }

    private void OnDragLeave(object? sender, DragEventArgs e)
    {
        if (!new Rect(Bounds.Size).Contains(e.GetPosition(this)))
        {
            _dragHasFile = false;
            SetDragOver(false);
        }
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        _dragHasFile = false;
        SetDragOver(false);
        var files = DraggedFiles.Local(e.DataTransfer);
        if (DataContext is CoverArtViewModel vm && files.Count > 0)
        {
            e.DragEffects = DragDropEffects.Copy;
            await vm.ChooseAsync(files[0]);
        }
        else
        {
            e.DragEffects = DragDropEffects.None;
        }
    }

    private void SetDragOver(bool active)
    {
        DropArea.Classes.Set("drag-over", active);
        DropBorder.StrokeThickness = active ? 2 : 1.5;
        DragOverlay.IsVisible = active && DataContext is CoverArtViewModel { Picture: not null };
    }
}

/// <summary>
/// Places the footer's checkbox on the left and buttons on the right on a single row when both fit, or wraps the
/// buttons onto a second right-aligned row for longer translations.
/// </summary>
internal sealed class CoverFooterPanel : Panel
{
    public double ColumnSpacing { get; set; } = 12;
    public double RowSpacing { get; set; } = 10;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count < 2)
            return base.MeasureOverride(availableSize);
        var left = Children[0];
        var right = Children[1];
        left.Measure(availableSize);
        right.Measure(availableSize);
        if (left.DesiredSize.Width + ColumnSpacing + right.DesiredSize.Width <= availableSize.Width)
        {
            var width = double.IsInfinity(availableSize.Width) ? left.DesiredSize.Width + ColumnSpacing + right.DesiredSize.Width : availableSize.Width;
            return new Size(width, Math.Max(left.DesiredSize.Height, right.DesiredSize.Height));
        }
        var maxWidth = double.IsInfinity(availableSize.Width) ? Math.Max(left.DesiredSize.Width, right.DesiredSize.Width) : availableSize.Width;
        return new Size(maxWidth, left.DesiredSize.Height + RowSpacing + right.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count < 2)
            return base.ArrangeOverride(finalSize);
        var left = Children[0];
        var right = Children[1];
        if (left.DesiredSize.Width + ColumnSpacing + right.DesiredSize.Width <= finalSize.Width)
        {
            var h = finalSize.Height;
            left.Arrange(new Rect(0, Math.Max(0, (h - left.DesiredSize.Height) / 2), left.DesiredSize.Width, left.DesiredSize.Height));
            right.Arrange(new Rect(finalSize.Width - right.DesiredSize.Width, Math.Max(0, (h - right.DesiredSize.Height) / 2), right.DesiredSize.Width, right.DesiredSize.Height));
        }
        else
        {
            left.Arrange(new Rect(0, 0, Math.Min(finalSize.Width, left.DesiredSize.Width), left.DesiredSize.Height));
            var y = left.DesiredSize.Height + RowSpacing;
            var rw = Math.Min(finalSize.Width, right.DesiredSize.Width);
            right.Arrange(new Rect(finalSize.Width - rw, y, rw, right.DesiredSize.Height));
        }
        return finalSize;
    }
}
