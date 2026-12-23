// The Sign PDF window (#2290): the three ways of making a signature (drawing it, typing a name or framing it in a
// photo), and placing it on the page shown. Moving and resizing go through the view model, which keeps a signature on
// its page; saving writes a new file and closes the window. Zooming (#2339) makes the page view larger inside its
// scroll viewer, keeping the point under the pointer (or the middle) where it was; nothing placed moves, as placements
// are kept in fractions of the page. Once the zoom settles, the page is rendered again to stay sharp.

using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Filee.App.Controls.Signing;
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

    /// <summary>How much one notch of the wheel zooms.</summary>
    private const double WheelZoom = 1.2;

    /// <summary>How long the zoom has to stay put before the page is rendered again.</summary>
    internal static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(300);

    private readonly DispatcherTimer _settle = new() { Interval = SettleDelay };
    private PhotoSignature? _photo;
    private bool _extracting;
    private bool _extractAgain;
    private PdfSignViewModel? _watched;
    private Point? _zoomAnchor;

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

        // The wheel before the scroll viewer, which would scroll with it.
        PageScroller.AddHandler(PointerWheelChangedEvent, OnPageWheel, RoutingStrategies.Tunnel);
        PageScroller.AddHandler(PointerTouchPadGestureMagnifyEvent, OnPageMagnify);
        PageScroller.SizeChanged += (_, _) => ApplyZoom();
        PageView.PanRequested += delta => PageScroller.Offset = Clamp(PageScroller.Offset + delta);
        AddHandler(KeyDownEvent, OnZoomKey, RoutingStrategies.Bubble);
        _settle.Tick += (_, _) => RenderSharper();
        DataContextChanged += (_, _) => WatchModel();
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
        _settle.Stop();
        if (_watched is not null)
            _watched.PropertyChanged -= OnModelChanged;
        _watched = null;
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

    private async void OnOwnColorsChanged(object? sender, RoutedEventArgs e) => await ExtractPhotoAsync();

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
            var (ink, sensitivity, crop, own) = (Ink, Sensitivity.Value, Cropper.Crop, OwnColorsBox.IsChecked == true);
            var art = await Task.Run(() => photo.Extract(ink, sensitivity, crop, keepColors: own));
            if (photo != _photo)
                continue;
            PhotoPreview.Art = art;
            PhotoMessage.Text = art is null ? this.FindResource("pdf_sign.photo_none")?.ToString() : "";
            PhotoMessage.IsVisible = art is null;
        }
        _extracting = false;
        Refresh();
    }

    // Zoom ---------------------------------------------------------------------------------------------------------

    private void WatchModel()
    {
        if (_watched is not null)
            _watched.PropertyChanged -= OnModelChanged;
        _watched = Model;
        if (_watched is not null)
            _watched.PropertyChanged += OnModelChanged;
        ApplyZoom();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PdfSignViewModel.Zoom))
            ApplyZoom(_zoomAnchor);
        else if (e.PropertyName == nameof(PdfSignViewModel.PageAspect))
            ApplyZoom();
        else if (e.PropertyName == nameof(PdfSignViewModel.PageIndex))
            RestartSettle(); // the new page comes at the size of the zoom
        _zoomAnchor = null;
    }

    /// <summary>Zooms towards <paramref name="at"/>, a point of the page scroller (its middle when null).</summary>
    internal void ZoomAt(double zoom, Point? at)
    {
        if (Model is not { } vm)
            return;
        _zoomAnchor = at;
        vm.ZoomTo(zoom);
        _zoomAnchor = null;
    }

    // Ctrl + wheel (Cmd on a Mac) zooms towards the pointer; Windows sends pinching on a touchpad the same way. The
    // plain wheel is left to the scroll viewer, which scrolls the page once it is larger than the room it has.
    private void OnPageWheel(object? sender, PointerWheelEventArgs e)
    {
        if (Model is not { } vm || e.Delta.Y == 0 || !IsCommand(e.KeyModifiers))
            return;
        e.Handled = true;
        ZoomAt(vm.Zoom * Math.Pow(WheelZoom, e.Delta.Y), e.GetPosition(PageScroller));
    }

    // Pinching on a Mac touchpad.
    private void OnPageMagnify(object? sender, PointerDeltaEventArgs e)
    {
        if (Model is not { } vm || e.Delta.X == 0)
            return;
        e.Handled = true;
        ZoomAt(vm.Zoom * (1 + e.Delta.X), e.GetPosition(PageScroller));
    }

    // Ctrl (Cmd) with plus, minus or 0, Shift allowed: Ctrl + Shift + = is "Ctrl +" on a US keyboard. Not Alt, as
    // AltGr is Ctrl + Alt on Windows. Filee's own window zoom isn't on in this window, so the keys are free.
    private void OnZoomKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || Model is not { } vm || !IsCommand(e.KeyModifiers & ~KeyModifiers.Shift))
            return;
        var zoom = e.Key switch
        {
            Key.OemPlus or Key.Add => vm.Zoom * PdfSignViewModel.ZoomStep,
            Key.OemMinus or Key.Subtract => vm.Zoom / PdfSignViewModel.ZoomStep,
            Key.D0 or Key.NumPad0 => PdfSignViewModel.MinZoom,
            _ => double.NaN,
        };
        if (double.IsNaN(zoom))
            return;
        e.Handled = true;
        ZoomAt(zoom, null);
    }

    private bool IsCommand(KeyModifiers modifiers) =>
        modifiers == (this.GetPlatformSettings()?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control);

    // Sizes the page view for the zoom and scrolls so that the point of the page under at stays under it.
    private void ApplyZoom(Point? at = null)
    {
        if (Model is not { } vm)
            return;
        var room = PageScroller.Bounds.Size;
        if (room.Width <= 0 || room.Height <= 0)
            return;
        var size = new Size(room.Width * vm.Zoom, room.Height * vm.Zoom);
        var point = at ?? new Point(room.Width / 2, room.Height / 2);
        var before = PageView.PageArea;
        var offset = PageScroller.Offset;
        var fraction = before.Width > 0
            ? new Point((offset.X + point.X - before.X) / before.Width, (offset.Y + point.Y - before.Y) / before.Height)
            : new Point(0.5, 0.5);

        PageView.Width = size.Width;
        PageView.Height = size.Height;
        PageScroller.UpdateLayout();

        var after = PageView.PageArea; // as laid out: layout rounds the size, which adds up over a pinch's many small steps
        PageScroller.Offset = Clamp(new Vector(
            after.X + fraction.X * after.Width - point.X,
            after.Y + fraction.Y * after.Height - point.Y));
        RestartSettle();
    }

    private Vector Clamp(Vector offset)
    {
        var most = PageScroller.Extent - PageScroller.Viewport;
        return new Vector(Math.Clamp(offset.X, 0, Math.Max(0, most.Width)), Math.Clamp(offset.Y, 0, Math.Max(0, most.Height)));
    }

    private void RestartSettle()
    {
        _settle.Stop();
        _settle.Start();
    }

    // The page as large as it is now shown, in the screen's own pixels.
    internal void RenderSharper()
    {
        _settle.Stop();
        var area = PageView.PageArea;
        if (Model is { } vm && area.Width > 0)
            _ = vm.RenderForAsync((int)Math.Ceiling(Math.Max(area.Width, area.Height) * RenderScaling));
    }

    private async void OnSave(object? sender, RoutedEventArgs e)
    {
        if (Model is { } vm && await vm.SaveAsync())
            Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
