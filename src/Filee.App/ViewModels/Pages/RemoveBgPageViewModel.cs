// "Remove BG" page: a view of RemoveBgService, which keeps the list while other pages are open.

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.App.Services;
using Filee.Core.Platform;

namespace Filee.App.ViewModels.Pages;

public sealed partial class RemoveBgPageViewModel(RemoveBgService service, IPlatformServices platform) : ObservableObject
{
    public RemoveBgService Service { get; } = service;

    public void Add(IEnumerable<string> files)
    {
        Service.Add(files);
        _ = Service.ProcessAsync();
    }

    [RelayCommand]
    private Task Install() => Service.InstallAsync();

    [RelayCommand]
    private void Clear() => Service.ClearFinished();

    [RelayCommand]
    private void OpenFolder(RemoveBgItem item) => platform.RevealInFileManager(item.Output ?? item.Path);
}
