using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.Core.Formats;

namespace Filee.App.Views;

public partial class PresetEditorView : UserControl
{
    public PresetEditorView() => InitializeComponent();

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
