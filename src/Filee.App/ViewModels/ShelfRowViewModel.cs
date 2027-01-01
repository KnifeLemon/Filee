// One row of the floating Shelf: its name, folder, availability and lazily loaded thumbnail.

using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.Core.Files;

namespace Filee.App.ViewModels;

public sealed partial class ShelfRowViewModel : ObservableObject
{
    private readonly Action<ShelfRowViewModel> _remove;

    public ShelfRowViewModel(ShelfItem item, Action<ShelfRowViewModel> remove)
    {
        Item = item;
        _remove = remove;
    }

    public ShelfItem Item { get; }

    public string Name => Item.Name;
    public string FolderName => Item.FolderName;
    public string FullPath => Item.Path;
    public string FolderPath => Item.Folder;
    public string AddedAtText => Item.AddedAt.ToLocalTime().ToString("g");

    [ObservableProperty] private bool _missing;
    [ObservableProperty] private bool _isFolder;
    [ObservableProperty] private string _subtitle = "";
    [ObservableProperty] private string _removeTip = "Remove from Shelf";
    [ObservableProperty] private double _nameOpacity = 1;
    [ObservableProperty] private Bitmap? _thumbnail;
    [ObservableProperty] private string _accessibleName = "";

    /// <summary>True while a thumbnail is being decoded off the UI thread.</summary>
    [ObservableProperty] private bool _thumbnailPending;

    public void Update(string missingText)
    {
        Missing = Item.Missing;
        try { IsFolder = Directory.Exists(Item.Path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            IsFolder = false;
        }
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(FolderName));
        OnPropertyChanged(nameof(FullPath));
        OnPropertyChanged(nameof(FolderPath));
        Subtitle = Missing ? missingText : FolderName;
        NameOpacity = Missing ? 0.45 : 1;
        AccessibleName = Missing ? $"{Name}, {missingText}" : $"{Name}, {FolderName}";
        if (Missing)
            Thumbnail = null;
    }

    [RelayCommand]
    private void Remove() => _remove(this);
}
