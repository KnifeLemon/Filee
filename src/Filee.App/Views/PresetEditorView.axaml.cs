using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Microsoft.Extensions.DependencyInjection;

namespace Filee.App.Views;

public partial class PresetEditorView : UserControl
{
    private bool _wide;

    public PresetEditorView()
    {
        InitializeComponent();
        ApplyImageLayout();
        WatermarkSpots.AddHandler(KeyDownEvent, OnWatermarkSpotKey, RoutingStrategies.Tunnel);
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
    /// "Adjust with a preview…" (#2092): a picture of one's own opens in the before/after compression view with the
    /// editor's current settings; "Use this quality" puts the chosen quality back into the editor.
    /// </summary>
    private async void OnAdjustQualityPreview(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PresetEditorViewModel vm || TopLevel.GetTopLevel(this) is not Window top)
            return;
        var lossyExtensions = AskedCompression.LossyImageTargets
            .SelectMany(id => FormatRegistry.FindById(id)?.Extensions ?? [])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var extensions = vm.PreviewTargetId == BuiltInData.SameAsSource
            ? lossyExtensions
            : FormatRegistry.FindById(vm.PreviewTargetId)?.Extensions ?? lossyExtensions;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(AppHost.Services.GetRequiredService<ILocalizer>()["compression.preview_picture_files"])
            {
                Patterns = [.. extensions.SelectMany(x => new[] { $"*.{x}", $"*.{x.ToUpperInvariant()}" })],
            }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path)
            return;
        AppHost.Get<WindowService>().ShowCompressionPreviewAsync(path, vm.ForQualityPreview(), q => vm.Quality = q, top);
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

    /// <summary>
    /// The Watermark card's Choose… (#2093): a PNG, WebP or SVG logo, copied into Filee's data folder.
    /// </summary>
    private async void OnChooseWatermarkLogo(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PresetEditorViewModel vm || TopLevel.GetTopLevel(this) is not { } top)
            return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(Avalonia.Application.Current?.FindResource("watermark.logo_files") as string ?? "Logos")
            {
                Patterns = [.. Filee.Core.Presets.WatermarkLogos.Extensions.SelectMany(x => new[] { $"*{x}", $"*{x.ToUpperInvariant()}" })],
            }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
            await vm.LogoWatermark.ChooseAsync(path);
    }

    /// <summary>The arrow keys, Home and End on the 3 × 3 picker of the watermark's place.</summary>
    private void OnWatermarkSpotKey(object? sender, KeyEventArgs e)
    {
        if (DataContext is not PresetEditorViewModel { LogoWatermark: { } card } || e.KeyModifiers != KeyModifiers.None)
            return;
        (int Columns, int Rows)? move = e.Key switch
        {
            Key.Left => (-1, 0),
            Key.Right => (1, 0),
            Key.Up => (0, -1),
            Key.Down => (0, 1),
            Key.Home => (-2, -2),
            Key.End => (2, 2),
            _ => null,
        };
        if (move is not { } by)
            return;
        card.MoveSpot(by.Columns, by.Rows);
        // The keyboard focus goes with it: a screen reader reads the place chosen, and Space keeps it.
        WatermarkSpots.ContainerFromItem(card.SelectedSpot)?.Focus(NavigationMethod.Directional);
        e.Handled = true;
    }

    private void OnRemoveWatermark(object? sender, RoutedEventArgs e)
    {
        if (DataContext is PresetEditorViewModel vm)
        {
            vm.LogoWatermark.Clear();
            WatermarkChoose.Focus();
        }
    }

    private async void OnAddUpscaleModel(object? sender, RoutedEventArgs e)
    {
        if (DataContext is PresetEditorViewModel vm && TopLevel.GetTopLevel(this) is Window window
            && await AppHost.Get<WindowService>().AddUpscaleModelAsync(window) is { } model)
            vm.AddedUpscaleModel(model);
    }
}
