// Floating Shelf window: drag files out with a normal system drag, drop files in, multi-select, keyboard and resizing.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.Core.Files;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Settings;

namespace Filee.App.Views;

public partial class ShelfWindow : Window
{
    private readonly ShelfService _shelf = AppHost.Get<ShelfService>();
    private readonly UserDataStore _store = AppHost.Get<UserDataStore>();
    private readonly IPlatformServices _platform = AppHost.Get<IPlatformServices>();

    private PointerPressedEventArgs? _pressed;
    private Point _pressAt;
    private KeyModifiers _pressModifiers;
    private bool _dragStarted;
    private bool _dropActive;
    private PointerPressedEventArgs? _resizePressed;
    private Point _resizeAt;
    private Size _resizeSize;

    public ShelfWindow()
    {
        InitializeComponent();
        DragDrop.SetAllowDrop(Card, true);
        DragDrop.AddDragEnterHandler(Card, OnDragEnter);
        DragDrop.AddDragOverHandler(Card, OnDragOver);
        DragDrop.AddDragLeaveHandler(Card, OnDragLeave);
        DragDrop.AddDropHandler(Card, OnDrop);

        RowsList.AddHandler(PointerPressedEvent, OnRowPointerPressed, RoutingStrategies.Tunnel);
        RowsList.AddHandler(PointerMovedEvent, OnRowPointerMoved, RoutingStrategies.Tunnel);
        RowsList.AddHandler(PointerReleasedEvent, OnRowPointerReleased, RoutingStrategies.Tunnel);
        ResizeGrip.PointerPressed += OnResizePressed;
        ResizeGrip.PointerMoved += OnResizeMoved;
        ResizeGrip.PointerReleased += OnResizeReleased;
        AppHost.Get<ILocalizer>().LanguageChanged += (_, _) =>
            (DataContext as ShelfViewModel)?.RefreshStrings();
    }

    /// <summary>Rows currently in the list's viewport, plus a few neighbours, for lazy thumbnail decoding.</summary>
    internal IReadOnlyList<ShelfRowViewModel> VisibleRows()
    {
        if (DataContext is not ShelfViewModel vm)
            return [];
        var visible = new List<ShelfRowViewModel>();
        if (RowsList.ItemsPanelRoot is { } panel)
            foreach (var child in panel.Children)
                if (child.DataContext is ShelfRowViewModel row)
                    visible.Add(row);
        if (visible.Count == 0)
            return vm.Rows.Take(40).ToList();
        var first = Math.Max(0, vm.Rows.IndexOf(visible[0]) - 5);
        var last = Math.Min(vm.Rows.Count, vm.Rows.IndexOf(visible[^1]) + 6);
        return vm.Rows.Skip(first).Take(Math.Max(1, last - first)).ToList();
    }

    private ShelfViewModel? Model => DataContext as ShelfViewModel;

    private void OnDragEnter(object? sender, DragEventArgs e)
    {
        _dropActive = DraggedFiles.Offered(e.DataTransfer);
        e.DragEffects = _dropActive ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = DraggedFiles.Offered(e.DataTransfer) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDragLeave(object? sender, DragEventArgs e)
    {
        _dropActive = false;
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        _dropActive = false;
        e.DragEffects = DragDropEffects.Copy;
        var dropped = DraggedFiles.Read(e.DataTransfer, forDrop: true);
        if (dropped.Files.Count > 0 || dropped.Web is not null)
            _ = _shelf.AddAsync(dropped.Files, null, dropped.Web);
        else
            dropped.Web?.Dispose();
        e.Handled = true;
    }

    private void OnRowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Button or ScrollBar || e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
            return;
        _pressed = e;
        _pressAt = e.GetPosition(this);
        _pressModifiers = e.KeyModifiers;
        _dragStarted = false;
    }

    private void OnRowPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pressed is not { } pressed || _dragStarted)
            return;
        var at = e.GetPosition(this);
        var threshold = Math.Max(4, _platform.SystemDragThreshold);
        if (Math.Abs(at.X - _pressAt.X) < threshold && Math.Abs(at.Y - _pressAt.Y) < threshold)
            return;
        _dragStarted = true;
        _pressed = null;

        var items = SelectedItems();
        if (ShelfService.HasDragModifier(_pressModifiers, _store.Settings))
        {
            _shelf.OpenDonutFor(items);
            e.Handled = true;
            return;
        }
        var paths = ShelfService.DragPaths(items);
        if (paths.Count == 0)
            return;
        _ = StartDragAsync(pressed, paths);
        e.Handled = true;
    }

    private void OnRowPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _pressed = null;
        _dragStarted = false;
    }

    private async Task StartDragAsync(PointerPressedEventArgs pressed, IReadOnlyList<string> paths)
    {
        var data = new DataTransfer();
        var provider = TopLevel.GetTopLevel(this)?.StorageProvider;
        var first = true;
        foreach (var path in paths)
        {
            var uri = FileUri(path);
            IStorageItem? storage = null;
            if (provider is not null)
                storage = Directory.Exists(path)
                    ? await provider.TryGetFolderFromPathAsync(uri)
                    : await provider.TryGetFileFromPathAsync(uri);
            var item = new DataTransferItem();
            if (storage is not null)
                item.SetFile(storage);
            if (first)
            {
                item.Set(DataFormat.CreateStringPlatformFormat("text/uri-list"),
                    string.Join("\r\n", paths.Select(FileUri)));
                first = false;
            }
            data.Add(item);
        }
        if (data.Items.Count == 0)
            return;
        // Copy | Move lets the destination decide, exactly as a drag from Explorer or Finder does.
        await DragDrop.DoDragDropAsync(pressed, data, DragDropEffects.Copy | DragDropEffects.Move);
    }

    internal static Uri FileUri(string path)
    {
        var full = System.IO.Path.GetFullPath(path).Replace('\\', '/');
        return new Uri("file:///" + full.TrimStart('/'));
    }

    private IReadOnlyList<ShelfItem> SelectedItems()
    {
        if (Model is null)
            return [];
        var selected = RowsList.SelectedItems?.OfType<ShelfRowViewModel>().ToList() ?? [];
        if (selected.Count == 0)
        {
            // A drag started on a row before its selection settled: find the row under the press.
            foreach (var child in RowsList.GetVisualDescendants().OfType<ContentPresenter>())
            {
                if (child.DataContext is ShelfRowViewModel row && _pressAt.Y >= child.Bounds.Top
                    && _pressAt.Y <= child.Bounds.Bottom)
                {
                    selected = [row];
                    break;
                }
            }
        }
        return selected.Select(row => row.Item).ToList();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Model is null)
            return;
        var command = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (e.Key == Key.Delete)
        {
            Model.RemoveSelected(RowsList.SelectedItems);
            e.Handled = true;
        }
        else if (e.Key == Key.A && command)
        {
            RowsList.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Z && command && Model.CanUndo)
        {
            Model.UndoCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Model.CloseCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            foreach (var path in ShelfService.DragPaths(SelectedItems()))
                _platform.OpenFile(path);
            e.Handled = true;
        }
    }

    private void OnResizePressed(object? sender, PointerPressedEventArgs e)
    {
        _resizePressed = e;
        _resizeAt = e.GetPosition(this);
        _resizeSize = new Size(Width, Height);
        e.Handled = true;
    }

    private void OnResizeMoved(object? sender, PointerEventArgs e)
    {
        if (_resizePressed is null)
            return;
        var at = e.GetPosition(this);
        var scaling = Screens.ScreenFromPoint(Position)?.Scaling ?? 1;
        var width = _resizeSize.Width + (at.X - _resizeAt.X) / scaling;
        var height = _resizeSize.Height + (at.Y - _resizeAt.Y) / scaling;
        var screen = Screens.ScreenFromPoint(Position) ?? Screens.Primary;
        if (screen is { Scaling: > 0 } display)
        {
            width = Math.Min(width, display.WorkingArea.Width / display.Scaling - 16);
            height = Math.Min(height, display.WorkingArea.Height / display.Scaling - 16);
        }
        Width = Math.Max(MinWidth, width);
        Height = Math.Max(MinHeight, height);
        e.Handled = true;
    }

    private void OnResizeReleased(object? sender, PointerReleasedEventArgs e)
    {
        _resizePressed = null;
        e.Handled = true;
    }
}
