// The pad of the Sign PDF window (#2290) where a signature is drawn with a mouse, a finger or a pen. A pen's pressure
// makes the line thicker; the strokes become filled curves, so the signature stays vector in the PDF.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Filee.Engines.Pdf.Signing;

namespace Filee.App.Controls.Signing;

/// <summary>Surface to sign on with a mouse, a finger or a pressure-sensitive pen.</summary>
public sealed class SignatureInkPad : Control
{
    // The stroke as it was drawn, and what is shown: the same one or a smoothed copy.
    private sealed record PadStroke(InkStroke Drawn, InkStroke Shown, Geometry Shape);

    private readonly List<PadStroke> _strokes = [];
    private InkStroke? _current;
    private double _lastTime;
    private InkColor _ink = InkColor.Blue;
    private double? _smoothing;

    public SignatureInkPad()
    {
        ClipToBounds = true;
        Focusable = false;
        Cursor = new Cursor(StandardCursorType.Cross);
    }

    /// <summary>Raised when a stroke is added, changed or removed.</summary>
    public event Action? Changed;

    public bool IsBlank => _strokes.Count == 0;

    public InkColor Ink
    {
        get => _ink;
        set
        {
            _ink = value;
            InvalidateVisual();
        }
    }

    /// <summary>How much the strokes are smoothed, from 0 to 1, or null to leave them as they were drawn.</summary>
    public double? Smoothing
    {
        get => _smoothing;
        set
        {
            if (_smoothing == value)
                return;
            _smoothing = value;
            for (var i = 0; i < _strokes.Count; i++)
                _strokes[i] = Show(_strokes[i].Drawn);
            Refresh();
        }
    }

    /// <summary>The strokes as one signature, or null when nothing was drawn.</summary>
    public VectorSignature? ToSignature() => InkStroke.ToArtwork(_strokes.Select(s => s.Shown), Ink);

    public void Clear()
    {
        _current = null; // a stroke still being drawn goes too
        _strokes.Clear();
        Refresh();
    }

    public void UndoStroke()
    {
        _current = null; // a stroke still being drawn is the last one
        if (_strokes.Count > 0)
            _strokes.RemoveAt(_strokes.Count - 1);
        Refresh();
    }

    public override void Render(DrawingContext context)
    {
        // Without a fill the empty areas would not receive the pointer.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var brush = new SolidColorBrush(Color.FromRgb(Ink.R, Ink.G, Ink.B));
        foreach (var stroke in _strokes)
            context.DrawGeometry(brush, null, stroke.Shape);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed || _current is not null)
            return;
        e.Pointer.Capture(this);
        _current = new InkStroke(usesPressure: e.Pointer.Type == PointerType.Pen);
        _lastTime = e.Timestamp;
        AddPoint(point, _lastTime);
        _strokes.Add(Show(_current));
        Refresh();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_current is null)
            return;
        // One event can carry several readings; spread them over the time since the last event.
        var points = e.GetIntermediatePoints(this);
        for (var i = 0; i < points.Count; i++)
            AddPoint(points[i], _lastTime + (e.Timestamp - _lastTime) * (i + 1) / points.Count);
        _lastTime = e.Timestamp;
        _strokes[^1] = Show(_current);
        Refresh();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        EndStroke();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndStroke();
    }

    private void AddPoint(PointerPoint point, double time) =>
        _current!.Add(new(point.Position.X, point.Position.Y, point.Properties.Pressure, time));

    private void EndStroke()
    {
        if (_current is not { } stroke)
            return;
        _current = null;
        _strokes[^1] = Show(stroke);
        Refresh();
    }

    // The line under the pointer is smoothed when it ends, so it doesn't move while drawing.
    private PadStroke Show(InkStroke drawn)
    {
        var shown = Smoothing is { } strength && drawn != _current ? drawn.Smoothed(strength) : drawn;
        var path = new SignaturePath();
        shown.AppendTo(path);
        return new(drawn, shown, SignatureArtView.ToGeometry(path));
    }

    private void Refresh()
    {
        InvalidateVisual();
        Changed?.Invoke();
    }
}
