// Shared before/after picture compare (#2092, #2069): split drag, Fit / 100 % / 200 % zoom, pan, linked zoom for both
// sides, the labels and keys. The picture stays LeftToRight in a right-to-left UI; only the surrounding window mirrors.

using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels;

namespace Filee.App.Controls;

/// <summary>How far the compare is zoomed: fit the panel, one picture pixel per screen pixel, or twice that.</summary>
public enum CompareZoom
{
    Fit,
    Hundred,
    TwoHundred,
}

public partial class CompareView : UserControl
{
    public static readonly StyledProperty<Bitmap?> BeforeImageProperty =
        AvaloniaProperty.Register<CompareView, Bitmap?>(nameof(BeforeImage));

    public static readonly StyledProperty<Bitmap?> AfterImageProperty =
        AvaloniaProperty.Register<CompareView, Bitmap?>(nameof(AfterImage));

    public static readonly StyledProperty<RawCompare> CompareProperty =
        AvaloniaProperty.Register<CompareView, RawCompare>(nameof(Compare), RawCompare.Split);

    public static readonly StyledProperty<double> SplitPositionProperty =
        AvaloniaProperty.Register<CompareView, double>(nameof(SplitPosition), 0.5);

    public static readonly StyledProperty<CompareZoom> ZoomProperty =
        AvaloniaProperty.Register<CompareView, CompareZoom>(nameof(Zoom));

    public static readonly StyledProperty<string> BeforeLabelProperty =
        AvaloniaProperty.Register<CompareView, string>(nameof(BeforeLabel), "");

    public static readonly StyledProperty<string> AfterLabelProperty =
        AvaloniaProperty.Register<CompareView, string>(nameof(AfterLabel), "");

    public static readonly StyledProperty<string?> WorkingTextProperty =
        AvaloniaProperty.Register<CompareView, string?>(nameof(WorkingText));

    public static readonly StyledProperty<string?> ErrorTextProperty =
        AvaloniaProperty.Register<CompareView, string?>(nameof(ErrorText));

    public static readonly StyledProperty<string?> CounterTextProperty =
        AvaloniaProperty.Register<CompareView, string?>(nameof(CounterText));

    public static readonly StyledProperty<bool> ShowNavigationProperty =
        AvaloniaProperty.Register<CompareView, bool>(nameof(ShowNavigation));

    public static readonly StyledProperty<bool> ShowZoomProperty =
        AvaloniaProperty.Register<CompareView, bool>(nameof(ShowZoom), true);

    public static readonly StyledProperty<bool> ShowControlsProperty =
        AvaloniaProperty.Register<CompareView, bool>(nameof(ShowControls), true);

    public static readonly StyledProperty<bool> CanGoPrevProperty =
        AvaloniaProperty.Register<CompareView, bool>(nameof(CanGoPrev));

    public static readonly StyledProperty<bool> CanGoNextProperty =
        AvaloniaProperty.Register<CompareView, bool>(nameof(CanGoNext));

    public static readonly StyledProperty<ICommand?> PrevCommandProperty =
        AvaloniaProperty.Register<CompareView, ICommand?>(nameof(PrevCommand));

    public static readonly StyledProperty<ICommand?> NextCommandProperty =
        AvaloniaProperty.Register<CompareView, ICommand?>(nameof(NextCommand));

    public static readonly StyledProperty<string> BeforeModeTextProperty =
        AvaloniaProperty.Register<CompareView, string>(nameof(BeforeModeText), "Original");

    public static readonly StyledProperty<string> SplitModeTextProperty =
        AvaloniaProperty.Register<CompareView, string>(nameof(SplitModeText), "Split");

    public static readonly StyledProperty<string> AfterModeTextProperty =
        AvaloniaProperty.Register<CompareView, string>(nameof(AfterModeText), "Compressed");

    public static readonly StyledProperty<string> FitTextProperty =
        AvaloniaProperty.Register<CompareView, string>(nameof(FitText), "Fit");

    /// <summary>Raised when the area available to the picture or the display scale changes (for region rendering).</summary>
    public event EventHandler<(double Width, double Height, double Scaling)>? ViewportChanged;

    /// <summary>Raised with the pointer delta in device-independent pixels while panning a zoomed picture.</summary>
    public event EventHandler<Vector>? PanRequested;

    private bool _draggingSplit;
    private bool _draggingPan;
    private Point _panFrom;
    private Rect _clip;
    private double _lastWidth = -1, _lastHeight = -1, _lastScaling = -1;
    private bool _focusByKeyboard;

    public CompareView()
    {
        InitializeComponent();
        AddHandler(GotFocusEvent, (_, e) => _focusByKeyboard = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional,
            RoutingStrategies.Bubble, handledEventsToo: true);
        PreviewArea.PointerPressed += OnPointerPressed;
        PreviewArea.PointerMoved += OnPointerMoved;
        PreviewArea.PointerReleased += OnPointerReleased;
        PreviewArea.PointerCaptureLost += (_, _) => StopDrag();
        PreviewArea.LayoutUpdated += (_, _) => PlaceSplit();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == BeforeImageProperty || e.Property == AfterImageProperty || e.Property == CompareProperty
                || e.Property == SplitPositionProperty || e.Property == ZoomProperty || e.Property == BeforeLabelProperty
                || e.Property == AfterLabelProperty || e.Property == WorkingTextProperty || e.Property == ErrorTextProperty)
                PlaceSplit();
        };
    }

    public Bitmap? BeforeImage { get => GetValue(BeforeImageProperty); set => SetValue(BeforeImageProperty, value); }
    public Bitmap? AfterImage { get => GetValue(AfterImageProperty); set => SetValue(AfterImageProperty, value); }
    public RawCompare Compare { get => GetValue(CompareProperty); set => SetValue(CompareProperty, value); }
    public double SplitPosition { get => GetValue(SplitPositionProperty); set => SetValue(SplitPositionProperty, value); }
    public CompareZoom Zoom { get => GetValue(ZoomProperty); set => SetValue(ZoomProperty, value); }
    public string BeforeLabel { get => GetValue(BeforeLabelProperty); set => SetValue(BeforeLabelProperty, value); }
    public string AfterLabel { get => GetValue(AfterLabelProperty); set => SetValue(AfterLabelProperty, value); }
    public string? WorkingText { get => GetValue(WorkingTextProperty); set => SetValue(WorkingTextProperty, value); }
    public string? ErrorText { get => GetValue(ErrorTextProperty); set => SetValue(ErrorTextProperty, value); }
    public string? CounterText { get => GetValue(CounterTextProperty); set => SetValue(CounterTextProperty, value); }
    public bool ShowNavigation { get => GetValue(ShowNavigationProperty); set => SetValue(ShowNavigationProperty, value); }
    public bool ShowZoom { get => GetValue(ShowZoomProperty); set => SetValue(ShowZoomProperty, value); }
    public bool ShowControls { get => GetValue(ShowControlsProperty); set => SetValue(ShowControlsProperty, value); }
    public bool CanGoPrev { get => GetValue(CanGoPrevProperty); set => SetValue(CanGoPrevProperty, value); }
    public bool CanGoNext { get => GetValue(CanGoNextProperty); set => SetValue(CanGoNextProperty, value); }
    public ICommand? PrevCommand { get => GetValue(PrevCommandProperty); set => SetValue(PrevCommandProperty, value); }
    public ICommand? NextCommand { get => GetValue(NextCommandProperty); set => SetValue(NextCommandProperty, value); }
    public string BeforeModeText { get => GetValue(BeforeModeTextProperty); set => SetValue(BeforeModeTextProperty, value); }
    public string SplitModeText { get => GetValue(SplitModeTextProperty); set => SetValue(SplitModeTextProperty, value); }
    public string AfterModeText { get => GetValue(AfterModeTextProperty); set => SetValue(AfterModeTextProperty, value); }
    public string FitText { get => GetValue(FitTextProperty); set => SetValue(FitTextProperty, value); }

    public bool IsBefore => Compare == RawCompare.Before;
    public bool IsSplit => Compare == RawCompare.Split;
    public bool IsAfter => Compare == RawCompare.After;
    public bool IsFit => Zoom == CompareZoom.Fit;
    public bool IsHundred => Zoom == CompareZoom.Hundred;
    public bool IsTwoHundred => Zoom == CompareZoom.TwoHundred;

    /// <summary>The picture panel as drawn, which tests and windows inspect.</summary>
    internal Panel PreviewPicture => Picture;

    /// <summary>The whole area available to the picture.</summary>
    internal Panel PreviewAreaPanel => PreviewArea;

    /// <summary>Scaling of one device-independent unit in physical pixels, including the window's UI zoom.</summary>
    private double Scaling => (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1) * UiZoom.Scale;

    private void OnBeforeClick(object? sender, RoutedEventArgs e) => Compare = RawCompare.Before;
    private void OnSplitClick(object? sender, RoutedEventArgs e) => Compare = RawCompare.Split;
    private void OnAfterClick(object? sender, RoutedEventArgs e) => Compare = RawCompare.After;
    private void OnFitClick(object? sender, RoutedEventArgs e) => Zoom = CompareZoom.Fit;
    private void OnHundredClick(object? sender, RoutedEventArgs e) => Zoom = CompareZoom.Hundred;
    private void OnTwoHundredClick(object? sender, RoutedEventArgs e) => Zoom = CompareZoom.TwoHundred;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyModifiers != KeyModifiers.None && e.KeyModifiers != KeyModifiers.Shift)
            return;
        var step = e.KeyModifiers == KeyModifiers.Shift ? 0.1 : 0.02;
        switch (e.Key)
        {
            case Key.Left or Key.Right when IsSplit:
                SplitPosition = Math.Clamp(SplitPosition + (e.Key == Key.Right ? step : -step), 0, 1);
                e.Handled = true;
                break;
            case Key.Left or Key.Right or Key.Up or Key.Down when Zoom != CompareZoom.Fit:
                var dx = e.Key == Key.Right ? 32 : e.Key == Key.Left ? -32 : 0;
                var dy = e.Key == Key.Down ? 32 : e.Key == Key.Up ? -32 : 0;
                PanRequested?.Invoke(this, new Vector(dx, dy));
                e.Handled = true;
                break;
        }
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetPosition(PreviewArea);
        var bounds = PictureBounds();
        var nearSplit = Math.Abs(point.X - (bounds.X + bounds.Width * SplitPosition)) <= 22;
        if (IsSplit && (Zoom == CompareZoom.Fit || nearSplit))
            _draggingSplit = true;
        else if (Zoom != CompareZoom.Fit)
        {
            _draggingPan = true;
            _panFrom = point;
        }
        else
            return;
        if (e.GetCurrentPoint(PreviewArea).Properties.IsLeftButtonPressed)
            e.Pointer.Capture(PreviewArea);
        if (_draggingSplit)
            MoveSplit(point);
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        var point = e.GetPosition(PreviewArea);
        if (_draggingSplit)
            MoveSplit(point);
        else if (_draggingPan)
        {
            PanRequested?.Invoke(this, point - _panFrom);
            _panFrom = point;
        }
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        StopDrag();
        e.Pointer.Capture(null);
    }

    private void StopDrag()
    {
        _draggingSplit = false;
        _draggingPan = false;
    }

    private void MoveSplit(Point point)
    {
        var bounds = PictureBounds();
        if (bounds.Width > 0)
            SplitPosition = Math.Clamp((point.X - bounds.X) / bounds.Width, 0, 1);
    }

    /// <summary>Where the picture is drawn inside the area, scaled to fit or to the zoom level.</summary>
    private Rect PictureBounds()
    {
        var origin = Picture.TranslatePoint(default, PreviewArea) ?? default;
        return new Rect(origin, Picture.Bounds.Size);
    }

    /// <summary>Cuts before at the split and lays the line, handle, tags and status pills on the picture.</summary>
    internal void PlaceSplit()
    {
        var area = PreviewArea.Bounds;
        var size = (BeforeImage ?? AfterImage)?.Size ?? default;
        var scaling = Scaling;
        if (area.Width > 0 && Math.Abs(area.Width - _lastWidth) > 0.5 || area.Height > 0
            && Math.Abs(area.Height - _lastHeight) > 0.5 || Math.Abs(scaling - _lastScaling) > 1e-4)
        {
            (_lastWidth, _lastHeight, _lastScaling) = (area.Width, area.Height, scaling);
            ViewportChanged?.Invoke(this, (area.Width, area.Height, scaling));
        }

        var interpolation = Zoom == CompareZoom.Fit ? BitmapInterpolationMode.HighQuality : BitmapInterpolationMode.None;
        RenderOptions.SetBitmapInterpolationMode(BeforePicture, interpolation);
        RenderOptions.SetBitmapInterpolationMode(AfterPicture, interpolation);
        BeforePicture.Stretch = Zoom == CompareZoom.Fit ? Stretch.Uniform : Stretch.Fill;
        AfterPicture.Stretch = Zoom == CompareZoom.Fit ? Stretch.Uniform : Stretch.Fill;

        double width, height;
        if (size.Width <= 0 || size.Height <= 0 || area.Width <= 0 || area.Height <= 0)
            (width, height) = (0, 0);
        else if (Zoom == CompareZoom.Fit)
        {
            var scale = Math.Min(area.Width / size.Width, area.Height / size.Height);
            width = size.Width * scale;
            height = size.Height * scale;
        }
        else
            (width, height) = (area.Width, area.Height); // the VM renders a region matching the viewport

        Picture.Width = width;
        Picture.Height = height;
        Picture.Margin = new Thickness(Math.Max(0, (area.Width - width) / 2), Math.Max(0, (area.Height - height) / 2), 0, 0);
        PreviewArea.Cursor = IsSplit && (Zoom == CompareZoom.Fit || _draggingSplit) ? new Cursor(StandardCursorType.SizeWestEast)
            : Zoom != CompareZoom.Fit ? new Cursor(StandardCursorType.Hand) : null;

        var split = IsSplit ? SplitPosition : IsBefore ? 1 : 0;
        var clip = new Rect(0, 0, width * split, height);
        if (clip != _clip || BeforeClip.Clip is null)
        {
            _clip = clip;
            BeforeClip.Clip = new RectangleGeometry(clip);
        }
        BeforePicture.IsVisible = !IsAfter;
        AfterPicture.IsVisible = !IsBefore;
        SplitLine.IsVisible = IsSplit && width > 0;
        SplitHandle.IsVisible = IsSplit && width > 0;
        BeforeTag.IsVisible = !IsAfter && width > 0;
        AfterTag.IsVisible = !IsBefore && width > 0;

        var bounds = PictureBounds();
        if (bounds.Width <= 0)
            return;
        var x = bounds.X + bounds.Width * SplitPosition;
        Canvas.SetLeft(SplitLine, x - SplitLine.Width / 2);
        Canvas.SetTop(SplitLine, bounds.Y);
        SplitLine.Height = bounds.Height;
        Canvas.SetLeft(SplitHandle, x - SplitHandle.Width / 2);
        Canvas.SetTop(SplitHandle, bounds.Y + (bounds.Height - SplitHandle.Height) / 2);
        Canvas.SetLeft(BeforeTag, bounds.X);
        Canvas.SetTop(BeforeTag, bounds.Y);
        Canvas.SetLeft(AfterTag, bounds.Right - AfterTag.DesiredSize.Width);
        Canvas.SetTop(AfterTag, bounds.Y);
        // The working pill hangs under the bottom-right corner of the picture, out of the way of the split handle.
        WorkingPill.Margin = new Thickness(0, 0, Math.Max(0, area.Right - bounds.Right) + 10, Math.Max(0, area.Bottom - bounds.Bottom) + 10);
    }
}
