// Shows a signature (curves or a picture) as large as fits, centred and unstretched. Used by the Sign PDF window
// (#2290) for the signature being made and for the ones placed on the page.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Filee.Engines.Pdf.Signing;

namespace Filee.App.Controls.Signing;

/// <summary>Draws a <see cref="SignatureArt"/> as large as fits, centred and without distortion.</summary>
public sealed class SignatureArtView : Control
{
    public static readonly StyledProperty<SignatureArt?> ArtProperty =
        AvaloniaProperty.Register<SignatureArtView, SignatureArt?>(nameof(Art));

    private Geometry? _geometry;
    private IBrush? _brush;
    private Bitmap? _bitmap;

    static SignatureArtView() => AffectsRender<SignatureArtView>(ArtProperty);

    /// <summary>The signature shown, or null for none.</summary>
    public SignatureArt? Art
    {
        get => GetValue(ArtProperty);
        set => SetValue(ArtProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ArtProperty)
            return;
        _bitmap?.Dispose();
        _bitmap = null;
        _geometry = null;
        switch (Art)
        {
            case RasterSignature raster:
                using (var stream = new MemoryStream(raster.Png))
                    _bitmap = new Bitmap(stream);
                break;
            case VectorSignature vector:
                _geometry = ToGeometry(SignaturePath.Parse(vector.PathData));
                _brush = new SolidColorBrush(Color.Parse(vector.Ink));
                break;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _bitmap?.Dispose();
        _bitmap = null;
    }

    /// <summary>The path as an Avalonia geometry, filled with the nonzero rule like in the PDF.</summary>
    public static Geometry ToGeometry(SignaturePath path)
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        context.SetFillRule(FillRule.NonZero);
        var open = false;
        foreach (var c in path.Commands)
        {
            switch (c.Verb)
            {
                case PathVerb.Move:
                    if (open)
                        context.EndFigure(true);
                    context.BeginFigure(P(c.End), true);
                    open = true;
                    break;
                case PathVerb.Line:
                    context.LineTo(P(c.End));
                    break;
                case PathVerb.Cubic:
                    context.CubicBezierTo(P(c.Control1), P(c.Control2), P(c.End));
                    break;
                case PathVerb.Close:
                    if (open)
                        context.EndFigure(true);
                    open = false;
                    break;
            }
        }
        if (open)
            context.EndFigure(true);
        return geometry;

        static Point P(PointD p) => new(p.X, p.Y);
    }

    public override void Render(DrawingContext context)
    {
        if (Art is not { } art || Bounds.Width <= 0 || Bounds.Height <= 0 || art.Width <= 0 || art.Height <= 0)
            return;
        var scale = Math.Min(Bounds.Width / art.Width, Bounds.Height / art.Height);
        double w = art.Width * scale, h = art.Height * scale;
        double x = (Bounds.Width - w) / 2, y = (Bounds.Height - h) / 2;
        if (_bitmap is not null)
        {
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
                context.DrawImage(_bitmap, new Rect(x, y, w, h));
        }
        else if (_geometry is not null)
        {
            using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(x, y)))
                context.DrawGeometry(_brush, null, _geometry);
        }
    }
}
