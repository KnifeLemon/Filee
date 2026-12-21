using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Filee.App.Services;
using Filee.App.ViewModels.Pages;
using Filee.Core.Localization;
using Filee.Core.Settings;

namespace Filee.App.Views.Pages;

public partial class GeneralPage : UserControl
{
    private static readonly FilePickerFileType JsonType = new("Juanvert presets") { Patterns = ["*.json"] };

    /// <summary>Below this width (DIPs) the Network and History cards are stacked instead of side by side.</summary>
    internal const double StackBelowWidth = 760;

    /// <summary>
    /// Below this width (DIPs) of a card's inside, the two columns of the language and default-save-location cards are
    /// stacked. The card has 19 DIPs of padding and border on each side, so this changes at the same page width as
    /// <see cref="StackBelowWidth"/>.
    /// </summary>
    internal const double SplitBelowWidth = StackBelowWidth - 38;

    public GeneralPage()
    {
        InitializeComponent();
        foreach (var grid in new[] { StartupSplitGrid, SaveSplitGrid })
            grid.SizeChanged += (_, e) => grid.Classes.Set("stacked", e.NewSize.Width < SplitBelowWidth);
        NetworkHistoryGrid.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width < StackBelowWidth)
                NetworkHistoryGrid.Classes.Add("stacked");
            else
                NetworkHistoryGrid.Classes.Remove("stacked");
        };
    }

    private GeneralPageViewModel? Vm => DataContext as GeneralPageViewModel;

    private async void OnExport(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || TopLevel.GetTopLevel(this) is not MainWindow owner)
            return;
        // What goes in the file is the user's to choose; the settings are never added on their own.
        if (await owner.AskLibraryPartsAsync(forImport: false) is not { } parts || parts == BundleParts.None)
            return;
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = parts switch
            {
                BundleParts.Settings => "filee-settings.json",
                BundleParts.Library => "filee-presets.json",
                _ => "filee-export.json",
            },
            DefaultExtension = "json",
            FileTypeChoices = [JsonType],
        });
        if (file?.TryGetLocalPath() is { } path)
            Vm.Export(path, parts);
    }

    private async void OnBrowseDefaultFolder(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || TopLevel.GetTopLevel(this) is not { } top)
            return;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path)
            Vm.DefaultFolder = path;
    }

    private async void OnBrowseBrowserFolder(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || TopLevel.GetTopLevel(this) is not { } top)
            return;
        var start = await top.StorageProvider.TryGetFolderFromPathAsync(Vm.BrowserFolderInUse);
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false, SuggestedStartLocation = start });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path)
            Vm.BrowserFolder = path;
    }

    private async void OnImport(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || TopLevel.GetTopLevel(this) is not MainWindow owner)
            return;
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { FileTypeFilter = [JsonType] });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path || Vm.PartsIn(path) is not { } has)
            return;
        // Asked only when the file has both; with one part (or none, an empty file) there is nothing to choose.
        var parts = has == BundleParts.All
            ? await owner.AskLibraryPartsAsync(forImport: true)
            : has == BundleParts.None ? BundleParts.Library : has;
        if (parts is { } chosen && chosen != BundleParts.None)
            Vm.Import(path, chosen);
    }

    private async void OnReset(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || TopLevel.GetTopLevel(this) is not Window owner)
            return;
        var loc = AppHost.Get<ILocalizer>();
        if (await AppHost.Get<WindowService>().ConfirmAsync(owner, loc["general.reset_confirm"]))
            Vm.ResetLibrary();
    }
}
