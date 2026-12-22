// The page of the Sign PDF window (#2290) with the signatures placed on it. A signature is picked with a click,
// dragged to move it and resized from its bottom right handle, keeping its shape; the arrow keys nudge it. Zoomed in
// (#2339), the window makes this control larger inside a scroll viewer, and dragging an empty part of the page pans it.

using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Filee.App.ViewModels;
using Filee.Engines.Pdf.Signing;

namespace Filee.App.Controls.Signing;

/// <summary>A page as it is shown, with its signatures on top.</summary>
public sealed class SignaturePageView : Control
{
    public static readonly StyledProperty<Bitmap?> PageProperty =
        AvaloniaProperty.Register<SignaturePageView, Bitmap?>(nameof(Page));

    public static readonly StyledProperty<double> PageAspectProperty =
        AvaloniaProperty.Register<SignaturePageView, double>(nameof(PageAspect), 1 / Math.Sqrt(2));

    public static readonly StyledProperty<IReadOnlyList<SignaturePlacement>?> PlacementsProperty =
        AvaloniaProperty.Register<SignaturePageView, IReadOnlyList<SignaturePlacement>?>(nameof(Placements));

    public static readonly StyledProperty<SignaturePlacement?> SelectedProperty =
        AvaloniaProperty.Register<SignaturePageView, SignaturePlacement?>(nameof(Selected),
            defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    private const double PageMargin = 16;
    private const double HandleRadius = 7;
    private const double NudgeStep = 0.005;

    private static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#7F77DD"));
    private static readonly Pen FramePen = new(Accent, 1.5, new DashStyle([4, 3], 0));
    private static readonly IBrush PageShadow = new SolidColorBrush(Color.Parse("#33000000"));

    private readonly Dictionary<SignatureArt, (Geometry? Shape, IBrush? Ink, Bitmap? Picture)> _drawn =
        new(ReferenceEqualityComparer.Instance);

    private IReadOnlyList<SignaturePlacement> _watched = [];
    private SignaturePlacement? _dragged;
    private bool _resizing;
    private Point _start;
    private RectD _boundsBefore;
    private bool _panning;
    private Point _panFrom;

    static SignaturePageView()
    {
        AffectsRender<SignaturePageView>(PageProperty, PageAspectProperty, PlacementsProperty, SelectedProperty);
        FocusableProperty.OverrideDefaultValue<SignaturePageView>(true);
    }

    public SignaturePageView() => ClipToBounds = true;

    /// <summary>Raised while a signature is dragged or resized, with where it would go.</summary>
    public event Action<SignaturePlacement, RectD>? PlacementMoved;

    /// <summary>Raised when Delete is pressed on the selected signature.</summary>
    public event Action<SignaturePlacement>? PlacementRemoved;

    /// <summary>Raised while an empty part of the page is dragged, with how far the view should scroll.</summary>
    public event Action<Vector>? PanRequested;

    public Bitmap? Page
    {
        get => GetValue(PageProperty);
        set => SetValue(PageProperty, value);
    }

    /// <summary>The page's width over its height.</summary>
    public double PageAspect
    {
        get => GetValue(PageAspectProperty);
        set => SetValue(PageAspectProperty, value);
    }

    public IReadOnlyList<SignaturePlacement>? Placements
    {
        get => GetValue(PlacementsProperty);
        set => SetValue(PlacementsProperty, value);
    }

    public SignaturePlacement? Selected
    {
        get => GetValue(SelectedProperty);
        set => SetValue(SelectedProperty, value);
    }

    /// <summary>Where the page is drawn in this control.</summary>
    internal Rect PageArea => FitPage(Bounds.Size, PageAspect);

    /// <summary>Where a page of <paramref name="aspect"/> is drawn in a control of <paramref name="size"/>.</summary>
    internal static Rect FitPage(Size size, double aspect)
    {
        var room = new Rect(size).Deflate(PageMargin);
        if (room.Width <= 0 || room.Height <= 0 || aspect <= 0)
            return default;
        var width = Math.Min(room.Width, room.Height * aspect);
        return room.CenterRect(new Rect(0, 0, width, width / aspect));
    }

    /// <summary>Where a signature is drawn in this control.</summary>
    internal Rect AreaOf(RectD bounds)
    {
        var page = PageArea;
        return new(page.X + bounds.X * page.Width, page.Y + bounds.Y * page.Height,
            bounds.Width * page.Width, bounds.Height * page.Height);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PlacementsProperty)
            Watch(Placements ?? []);
    }

    // Each placement redraws the page when it moves or changes ink.
    private void Watch(IReadOnlyList<SignaturePlacement> placements)
    {
        foreach (var placement in _watched)
            placement.PropertyChanged -= OnPlacementChanged;
        _watched = placements;
        foreach (var placement in _watched)
            placement.PropertyChanged += OnPlacementChanged;
        if (_dragged is not null && !_watched.Contains(_dragged))
            _dragged = null;
    }

    private void OnPlacementChanged(object? sender, PropertyChangedEventArgs e) => InvalidateVisual();

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Watch([]);
        foreach (var drawn in _drawn.Values)
            drawn.Picture?.Dispose();
        _drawn.Clear();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var page = PageArea;
        if (page.Width <= 0)
            return;
        context.FillRectangle(PageShadow, page.Translate(new Vector(0, 2)).Inflate(1));
        context.FillRectangle(Brushes.White, page);
        if (Page is { } bitmap)
        {
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
                context.DrawImage(bitmap, page);
        }

        var shown = new HashSet<SignatureArt>(ReferenceEqualityComparer.Instance);
        foreach (var placement in _watched)
        {
            shown.Add(placement.Art);
            DrawArt(context, placement.Art, AreaOf(placement.Bounds));
        }
        Forget(shown);

        if (Selected is { } selected && _watched.Contains(selected))
        {
            var frame = AreaOf(selected.Bounds);
            context.DrawRectangle(null, FramePen, frame);
            context.DrawEllipse(Accent, new Pen(Brushes.White, 2), frame.BottomRight, HandleRadius, HandleRadius);
        }
    }

    private void DrawArt(DrawingContext context, SignatureArt art, Rect area)
    {
        if (!_drawn.TryGetValue(art, out var drawn))
        {
            drawn = art switch
            {
                VectorSignature vector => (SignatureArtView.ToGeometry(SignaturePath.Parse(vector.PathData)),
                    new SolidColorBrush(Color.Parse(vector.Ink)), null),
                RasterSignature raster => (null, null, new Bitmap(new MemoryStream(raster.Png))),
                _ => (null, null, null),
            };
            _drawn[art] = drawn;
        }
        if (drawn.Picture is { } picture)
        {
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
                context.DrawImage(picture, area);
        }
        else if (drawn.Shape is { } shape && art.Width > 0 && art.Height > 0)
        {
            var transform = Matrix.CreateScale(area.Width / art.Width, area.Height / art.Height)
                * Matrix.CreateTranslation(area.X, area.Y);
            using (context.PushTransform(transform))
                context.DrawGeometry(drawn.Ink, null, shape);
        }
    }

    // Lets go of the drawings of signatures no longer shown, such as one recoloured or removed.
    private void Forget(HashSet<SignatureArt> shown)
    {
        foreach (var art in _drawn.Keys.Where(art => !shown.Contains(art)).ToList())
        {
            _drawn[art].Picture?.Dispose();
            _drawn.Remove(art);
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        Focus();
        var point = e.GetPosition(this);
        var (hit, resizing) = HitTest(point);
        Selected = hit;
        e.Handled = true;
        e.Pointer.Capture(this);
        if (hit is null)
        {
            // Measured against the window: the page itself moves under the pointer as it scrolls.
            _panning = true;
            _panFrom = e.GetPosition(TopLevel.GetTopLevel(this));
            return;
        }
        _dragged = hit;
        _resizing = resizing;
        _start = point;
        _boundsBefore = hit.Bounds;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_panning)
        {
            var now = e.GetPosition(TopLevel.GetTopLevel(this));
            PanRequested?.Invoke(_panFrom - now);
            _panFrom = now;
            return;
        }
        var point = e.GetPosition(this);
        if (_dragged is null)
        {
            Cursor = HitTest(point) switch
            {
                (not null, true) => new Cursor(StandardCursorType.BottomRightCorner),
                (not null, false) => new Cursor(StandardCursorType.SizeAll),
                _ => Cursor.Default,
            };
            return;
        }
        var page = PageArea;
        if (page.Width <= 0)
            return;
        var dx = (point.X - _start.X) / page.Width;
        var dy = (point.Y - _start.Y) / page.Height;
        var old = _boundsBefore;
        RectD moved;
        if (_resizing)
        {
            // The shape stays: the width follows the pointer, the height follows the width.
            var width = Math.Max(old.Width + Math.Max(dx, dy * old.Width / old.Height), PdfSignViewModel.MinSize);
            moved = old with { Width = width, Height = width * old.Height / old.Width };
        }
        else
        {
            moved = old with { X = old.X + dx, Y = old.Y + dy };
        }
        PlacementMoved?.Invoke(_dragged, moved);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragged = null;
        _panning = false;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragged = null;
        _panning = false;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Selected is not { } selected || e.Handled)
            return;
        var (dx, dy) = e.Key switch
        {
            Key.Left => (-NudgeStep, 0.0),
            Key.Right => (NudgeStep, 0.0),
            Key.Up => (0.0, -NudgeStep),
            Key.Down => (0.0, NudgeStep),
            _ => (0.0, 0.0),
        };
        if (e.Key is Key.Delete or Key.Back)
        {
            PlacementRemoved?.Invoke(selected);
            e.Handled = true;
        }
        else if (dx != 0 || dy != 0)
        {
            var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 5 : 1;
            PlacementMoved?.Invoke(selected, selected.Bounds with
            {
                X = selected.Bounds.X + dx * step,
                Y = selected.Bounds.Y + dy * step,
            });
            e.Handled = true;
        }
    }

    // The topmost signature under the point, and whether the point is on its resize handle. The selected one's
    // handle comes first, as it may stick out of the signature.
    private (SignaturePlacement? Hit, bool OnHandle) HitTest(Point point)
    {
        if (Selected is { } selected && _watched.Contains(selected)
            && Distance(point, AreaOf(selected.Bounds).BottomRight) <= HandleRadius + 3)
            return (selected, true);
        for (var i = _watched.Count - 1; i >= 0; i--)
        {
            if (AreaOf(_watched[i].Bounds).Contains(point))
                return (_watched[i], false);
        }
        return (null, false);
    }

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
