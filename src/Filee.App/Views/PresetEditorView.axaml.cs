using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.Core.Formats;

namespace Filee.App.Views;

public partial class PresetEditorView : UserControl
{
    private bool _wide;

    public PresetEditorView()
    {
        InitializeComponent();
        ApplyImageLayout();
        PdfFields.PropertyChanged += (_, change) =>
        {
            if (change.Property == BoundsProperty)
                ApplyPdfFields();
        };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != BoundsProperty)
            return;
        var wide = Bounds.Width >= SliceLabelFieldsView.WideWidth;
        if (wide == _wide)
            return;
        _wide = wide;
        ApplyImageLayout();
        ApplyPdfFields();
    }

    /// <summary>
    /// The PDF card's fields flow in a wrapping panel: each cell gets a third of the row when wide, half of it in the
    /// preset dialog. The cells that do not apply to the target are hidden and leave no gap: the width is the cells'
    /// own, since WrapPanel.ItemWidth keeps a place for a hidden cell too.
    /// </summary>
    private void ApplyPdfFields()
    {
        var width = PdfFields.Bounds.Width;
        if (width <= 0)
            return;
        var cell = Math.Floor(width / (_wide ? 3 : 2));
        foreach (var field in PdfFields.Children)
            field.Width = Math.Max(0, cell - field.Margin.Left - field.Margin.Right);
    }

    /// <summary>
    /// Lays out the Image card's fields. Wide: Resize, Rotate and Flip in one row (the extra size fields of the chosen
    /// resize mode under them), then DPI, Clean up as a scan and the transparency background in the next. Narrow (the
    /// preset dialog): the pairs the card always had, so translated labels still have room.
    /// </summary>
    private void ApplyImageLayout()
    {
        Control[] extras = [PercentCell, LongEdgeCell, WidthCell, CustomCell, MinShortEdgeCell];
        if (_wide)
        {
            ImageGrid.ColumnDefinitions = ColumnDefinitions.Parse("*,12,*,12,*");
            SliceLabelFieldsView.Place(ResizeCell, 0, 0, 1);
            SliceLabelFieldsView.Place(RotateCell, 0, 2, 1);
            SliceLabelFieldsView.Place(FlipCell, 0, 4, 1);
            foreach (var extra in extras)
                SliceLabelFieldsView.Place(extra, 1, 0, 3, 10);
            SliceLabelFieldsView.Place(DpiCell, 2, 0, 1, 10);
            SliceLabelFieldsView.Place(CleanCell, 2, 2, 1, 10);
            SliceLabelFieldsView.Place(BackgroundCell, 2, 4, 1, 10);
            SliceLabelFieldsView.Place(TiffIcoCell, 3, 0, 1);
            SliceLabelFieldsView.Place(SpeedCell, 3, 2, 1, 10);
            return;
        }

        ImageGrid.ColumnDefinitions = ColumnDefinitions.Parse("*,12,*");
        SliceLabelFieldsView.Place(ResizeCell, 0, 0, 1);
        foreach (var extra in extras)
            SliceLabelFieldsView.Place(extra, 0, 2, 1);
        SliceLabelFieldsView.Place(RotateCell, 1, 0, 1, 10);
        SliceLabelFieldsView.Place(FlipCell, 1, 2, 1, 10);
        SliceLabelFieldsView.Place(DpiCell, 2, 0, 3, 10);
        SliceLabelFieldsView.Place(CleanCell, 3, 0, 3, 10);
        SliceLabelFieldsView.Place(BackgroundCell, 4, 0, 1, 10);
        SliceLabelFieldsView.Place(TiffIcoCell, 4, 2, 1);
        SliceLabelFieldsView.Place(SpeedCell, 5, 0, 1, 10);
    }

    private async void OnBrowseFolder(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PresetEditorViewModel vm || TopLevel.GetTopLevel(this) is not { } top)
            return;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
        var path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (path is not null)
            vm.CustomFolder = path;
    }

    /// <summary>
    /// "Adjust with a preview…" (#1551): a RAW of one's own opens in "Develop RAW" with the card's settings, and Use
    /// these settings brings them back here (saved with the preset).
    /// </summary>
    private async void OnAdjustRaw(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PresetEditorViewModel vm || TopLevel.GetTopLevel(this) is not Window top)
            return;
        var raw = FormatRegistry.FindById("raw")!;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(Avalonia.Application.Current?.FindResource("raw.camera_files") as string ?? "Camera RAW")
            {
                Patterns = [.. raw.Extensions.SelectMany(x => new[] { $"*.{x}", $"*.{x.ToUpperInvariant()}" })],
            }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path)
            return;
        AppHost.Get<WindowService>().ShowRawDevelopWindow(path, vm.RawSettingsForPreview, vm.UsePreviewSettings, top);
    }

    private async void OnAddUpscaleModel(object? sender, RoutedEventArgs e)
    {
        if (DataContext is PresetEditorViewModel vm && TopLevel.GetTopLevel(this) is Window window
            && await AppHost.Get<WindowService>().AddUpscaleModelAsync(window) is { } model)
            vm.AddedUpscaleModel(model);
    }
}
