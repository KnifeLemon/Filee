using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Filee.App.Services;
using Filee.App.ViewModels.Pages;

namespace Filee.App.Views.Pages;

public partial class RemoveBgPage : UserControl
{
    public RemoveBgPage()
    {
        InitializeComponent();
        DragDrop.AddDragOverHandler(DropArea, (_, e) =>
            e.DragEffects = DraggedFiles.Offered(e.DataTransfer) ? DragDropEffects.Copy : DragDropEffects.None);
        DragDrop.AddDropHandler(DropArea, (_, e) =>
            (DataContext as RemoveBgPageViewModel)?.Add(DraggedFiles.Read(e.DataTransfer, forDrop: true).Files));
    }

    private async void OnChoose(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
            return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = true });
        (DataContext as RemoveBgPageViewModel)?.Add(files.Select(f => f.TryGetLocalPath()).OfType<string>());
    }
}
