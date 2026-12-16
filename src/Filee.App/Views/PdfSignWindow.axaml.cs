// The Sign PDF window (#2290): the three ways of making a signature (drawing it, typing a name or framing it in a
// photo), and placing it on the page shown. Moving and resizing go through the view model, which keeps a signature on
// its page; saving writes a new file and closes the window.

using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.Engines.Pdf.Signing;

namespace Filee.App.Views;

public partial class PdfSignWindow : Window
{
    /// <summary>A photo larger than this is not read: a signature never needs one.</summary>
    private const long MaxPhotoBytes = 40 * 1024 * 1024;

    private static readonly FilePickerFileType Pictures = new("Images")
    {
        Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.gif"],
        MimeTypes = ["image/*"],
        AppleUniformTypeIdentifiers = ["public.image"],
    };

    private PhotoSignature? _photo;
    private bool _extracting;
    private bool _extractAgain;

    public PdfSignWindow()
    {
        InitializeComponent();
        Motion.Track(this);
        Pad.Changed += Refresh;
        Cropper.CropChanged += async () => await ExtractPhotoAsync();
        PageView.PlacementMoved += (placement, bounds) => Model?.Move(placement, bounds);
        PageView.PlacementRemoved += placement =>
        {
            if (Model is { } vm)
            {
                vm.Selected = placement;
                vm.RemoveSelectedCommand.Execute(null);
            }
        };
        FontBox.ItemsSource = TypedSignature.InstalledFamilies();
        FontBox.SelectedIndex = 0;
    }

    private PdfSignViewModel? Model => DataContext as PdfSignViewModel;

    private InkColor Ink => Model?.Ink ?? InkColor.Blue;

    private async void OnOpened(object? sender, EventArgs e)
    {
        if (Model is { } vm)
            await vm.LoadAsync();
    }

    protected override void OnClosed(EventArgs e)
    {
        _photo?.Dispose();
        _photo = null;
        Model?.Dispose();
        base.OnClosed(e);
    }

    /// <summary>The signature made in the mode shown, or null when there is none yet.</summary>
    internal SignatureArt? CurrentSignature()
    {
        if (DrawMode.IsChecked == true)
            return Pad.ToSignature();
        if (TypeMode.IsChecked == true)
            return TypedPreview.Art;
        return PhotoPreview.Art;
    }

    private void Refresh()
    {
        PadHint.IsVisible = Pad.IsBlank;
        PlaceButton.IsEnabled = DrawMode.IsChecked == true ? !Pad.IsBlank : CurrentSignature() is not null;
    }

    private void OnModeChanged(object? sender, RoutedEventArgs e)
    {
        if (DrawPanel is null)
            return; // still being built
        DrawPanel.IsVisible = DrawMode.IsChecked == true;
        TypePanel.IsVisible = TypeMode.IsChecked == true;
        PhotoPanel.IsVisible = PhotoMode.IsChecked == true;
        Refresh();
    }

    private async void OnInkChanged(object? sender, RoutedEventArgs e)
    {
        if (Pad is null)
            return;
        Pad.Ink = Ink;
        UpdateTyped();
        await ExtractPhotoAsync();
    }

    private void OnPlace(object? sender, RoutedEventArgs e)
    {
        if (Model is { } vm && CurrentSignature() is { } art)
        {
            vm.Place(art);
            PageView.Focus();
        }
    }

    private void OnUndoStroke(object? sender, RoutedEventArgs e) => Pad.UndoStroke();

    private void OnClearPad(object? sender, RoutedEventArgs e) => Pad.Clear();

    private void OnSmoothChanged(object? sender, RoutedEventArgs e)
    {
        if (Pad is not null)
            Pad.Smoothing = SmoothBox.IsChecked == true ? 0.5 : null;
    }

    private void OnNameChanged(object? sender, TextChangedEventArgs e) => UpdateTyped();

    private void OnFontChanged(object? sender, SelectionChangedEventArgs e) => UpdateTyped();

    private void UpdateTyped()
    {
        if (TypedPreview is null || NameBox is null)
            return;
        var text = (NameBox.Text ?? "").Trim();
        TypedPreview.Art = text.Length == 0 || FontBox.SelectedItem is not string family
            ? null
            : TypedSignature.Create(text, family, Ink);
        Refresh();
    }

    private async void OnChoosePhoto(object? sender, RoutedEventArgs e)
    {
        var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = this.FindResource("pdf_sign.photo_choose")?.ToString(),
            FileTypeFilter = [Pictures],
        });
        if (picked.Count == 0)
            return;
        try
        {
            await using var stream = await picked[0].OpenReadAsync();
            if (stream.CanSeek && stream.Length > MaxPhotoBytes)
            {
                ShowPhoto(null, "pdf_sign.photo_unreadable");
                return;
            }
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            await LoadPhotoAsync(buffer.ToArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowPhoto(null, "pdf_sign.photo_unreadable");
        }
    }

    /// <summary>Starts working with a photo, all of it framed.</summary>
    internal async Task LoadPhotoAsync(byte[] image)
    {
        var (photo, preview) = await Task.Run(() =>
        {
            var opened = PhotoSignature.Open(image);
            return (opened, opened?.Preview());
        });
        if (photo is null || preview is null)
        {
            photo?.Dispose();
            ShowPhoto(null, "pdf_sign.photo_unreadable");
            return;
        }
        Cropper.Show(preview);
        ShowPhoto(photo, null);
        await ExtractPhotoAsync();
    }

    private void ShowPhoto(PhotoSignature? photo, string? messageKey)
    {
        _photo?.Dispose();
        _photo = photo;
        if (photo is null)
            Cropper.Show(null);
        PhotoPreview.Art = null;
        PhotoMessage.Text = messageKey is null ? "" : this.FindResource(messageKey)?.ToString();
        PhotoMessage.IsVisible = messageKey is not null;
        Refresh();
    }

    private async void OnSensitivityChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e) =>
        await ExtractPhotoAsync();

    private async Task ExtractPhotoAsync()
    {
        if (_photo is null)
            return;
        // Until it finishes, the result shown is not what would be placed.
        if (PhotoMode.IsChecked == true)
            PlaceButton.IsEnabled = false;
        // Moving the slider asks for dozens of results: one is worked out at a time, and then the latest.
        _extractAgain = true;
        if (_extracting)
            return;
        _extracting = true;
        while (_extractAgain && _photo is { } photo)
        {
            _extractAgain = false;
            var (ink, sensitivity, crop) = (Ink, Sensitivity.Value, Cropper.Crop);
            var art = await Task.Run(() => photo.Extract(ink, sensitivity, crop));
            if (photo != _photo)
                continue;
            PhotoPreview.Art = art;
            PhotoMessage.Text = art is null ? this.FindResource("pdf_sign.photo_none")?.ToString() : "";
            PhotoMessage.IsVisible = art is null;
        }
        _extracting = false;
        Refresh();
    }

    private async void OnSave(object? sender, RoutedEventArgs e)
    {
        if (Model is { } vm && await vm.SaveAsync())
            Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
