// Shows the photo of a signature in the Sign PDF window (#2290) with a frame around the part that is used. Dragging
// draws a new frame, moves it from the inside or resizes it from its edges and corners.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Filee.Engines.Pdf.Signing;

namespace Filee.App.Controls.Signing;

/// <summary>A photo with a frame around the part of it that holds the signature.</summary>
public sealed class SignaturePhotoCropper : Control
{
    private const double PhotoMargin = 9;
    private const double MinSize = 12;
    private const double GrabDistance = 9;

    private static readonly IBrush Shade = new SolidColorBrush(Color.Parse("#99000000"));
    private static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#7F77DD"));

    [Flags]
    private enum Grip { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8, Inside = 16 }

    private Bitmap? _photo;
    private Grip _grip;
    private bool _dragging;
    private Point _start;
    private Rect _frameBefore;

    /// <summary>Raised when the frame is released with another position or size.</summary>
    public event Action? CropChanged;

    /// <summary>The chosen part, in fractions of the photo: 0 is the left or top and 1 the other side.</summary>
    public RectD Crop { get; private set; } = new(0, 0, 1, 1);

    /// <summary>Where the photo is drawn, in this control.</summary>
    internal Rect PhotoArea
    {
        get
        {
            if (_photo is null)
                return default;
            var room = new Rect(Bounds.Size).Deflate(PhotoMargin);
            var scale = Math.Min(room.Width / _photo.Size.Width, room.Height / _photo.Size.Height);
            return scale > 0 ? room.CenterRect(new Rect(_photo.Size * scale)) : default;
        }
    }

    private Rect Frame
    {
        get
        {
            var area = PhotoArea;
            return new(area.X + Crop.X * area.Width, area.Y + Crop.Y * area.Height, Crop.Width * area.Width, Crop.Height * area.Height);
        }
        set
        {
            var area = PhotoArea;
            Crop = new((value.X - area.X) / area.Width, (value.Y - area.Y) / area.Height,
                value.Width / area.Width, value.Height / area.Height);
            InvalidateVisual();
        }
    }

    /// <summary>Shows another photo, with the frame around all of it, or none.</summary>
    public void Show(byte[]? photo)
    {
        _photo?.Dispose();
        _photo = null;
        if (photo is not null)
        {
            using var stream = new MemoryStream(photo);
            _photo = new Bitmap(stream);
        }
        _dragging = false;
        Crop = new(0, 0, 1, 1);
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _photo?.Dispose();
        _photo = null;
    }

    public override void Render(DrawingContext context)
    {
        // Without a fill the empty areas would not receive the pointer.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_photo is null)
            return;
        var (area, frame) = (PhotoArea, Frame);
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
            context.DrawImage(_photo, area);
        var outside = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(area), new RectangleGeometry(frame));
        context.DrawGeometry(Shade, null, outside);
        context.DrawRectangle(null, new Pen(Accent, 2), frame);
        foreach (var corner in new[] { frame.TopLeft, frame.TopRight, frame.BottomLeft, frame.BottomRight })
            context.DrawEllipse(Accent, new Pen(Brushes.White, 2), corner, 5, 5);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_photo is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        e.Handled = true;
        e.Pointer.Capture(this);
        _dragging = true;
        _start = Inside(e.GetPosition(this));
        _frameBefore = Frame;
        _grip = GripAt(e.GetPosition(this));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_photo is null)
            return;
        if (_dragging)
            DragTo(Inside(e.GetPosition(this)));
        else
            Cursor = new Cursor(CursorFor(GripAt(e.GetPosition(this))));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        EndDrag();
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndDrag();
    }

    private void DragTo(Point pointer)
    {
        var (area, old) = (PhotoArea, _frameBefore);
        if (_grip == Grip.None)
        {
            Frame = new Rect(_start, pointer).Normalize();
            return;
        }
        var move = pointer - _start;
        if (_grip == Grip.Inside)
        {
            Frame = new(
                Math.Clamp(old.X + move.X, area.X, Math.Max(area.X, area.Right - old.Width)),
                Math.Clamp(old.Y + move.Y, area.Y, Math.Max(area.Y, area.Bottom - old.Height)),
                old.Width, old.Height);
            return;
        }
        var left = _grip.HasFlag(Grip.Left) ? Math.Clamp(old.Left + move.X, area.Left, old.Right - MinSize) : old.Left;
        var top = _grip.HasFlag(Grip.Top) ? Math.Clamp(old.Top + move.Y, area.Top, old.Bottom - MinSize) : old.Top;
        var right = _grip.HasFlag(Grip.Right) ? Math.Clamp(old.Right + move.X, old.Left + MinSize, area.Right) : old.Right;
        var bottom = _grip.HasFlag(Grip.Bottom) ? Math.Clamp(old.Bottom + move.Y, old.Top + MinSize, area.Bottom) : old.Bottom;
        Frame = new(new Point(left, top), new Point(right, bottom));
    }

    private void EndDrag()
    {
        if (!_dragging)
            return;
        _dragging = false;
        // A click, or a frame too small to hold anything, is not a new choice.
        if (Frame.Width < MinSize || Frame.Height < MinSize)
            Frame = _frameBefore;
        if (Frame != _frameBefore)
            CropChanged?.Invoke();
    }

    private Point Inside(Point point)
    {
        var area = PhotoArea;
        return new(Math.Clamp(point.X, area.Left, area.Right), Math.Clamp(point.Y, area.Top, area.Bottom));
    }

    private Grip GripAt(Point point)
    {
        var frame = Frame;
        if (!frame.Inflate(GrabDistance).Contains(point))
            return Grip.None;
        var grip = Grip.None;
        if (Math.Abs(point.X - frame.Left) <= GrabDistance)
            grip |= Grip.Left;
        else if (Math.Abs(point.X - frame.Right) <= GrabDistance)
            grip |= Grip.Right;
        if (Math.Abs(point.Y - frame.Top) <= GrabDistance)
            grip |= Grip.Top;
        else if (Math.Abs(point.Y - frame.Bottom) <= GrabDistance)
            grip |= Grip.Bottom;
        if (grip != Grip.None)
            return grip;
        // Around the whole photo there is nowhere to move it, so a new frame is drawn instead.
        return Crop is { Width: > 0.99, Height: > 0.99 } ? Grip.None : Grip.Inside;
    }

    private static StandardCursorType CursorFor(Grip grip) => grip switch
    {
        Grip.Inside => StandardCursorType.SizeAll,
        Grip.Left or Grip.Right => StandardCursorType.SizeWestEast,
        Grip.Top or Grip.Bottom => StandardCursorType.SizeNorthSouth,
        Grip.Left | Grip.Top => StandardCursorType.TopLeftCorner,
        Grip.Right | Grip.Top => StandardCursorType.TopRightCorner,
        Grip.Left | Grip.Bottom => StandardCursorType.BottomLeftCorner,
        Grip.Right | Grip.Bottom => StandardCursorType.BottomRightCorner,
        _ => StandardCursorType.Cross,
    };
}
