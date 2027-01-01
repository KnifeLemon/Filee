// The local preview of "Geotag from a track" (#2094): the GPX track and the photos on it, drawn from coordinates with
// no map tiles and no network. North is up, the scale bar is measured on the Earth, and photos are marked by whether
// they were placed on the track, kept their old position, or were left out. Left to right even in a right-to-left UI.

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Filee.Core.Presets;

namespace Filee.App.Controls;

/// <summary>One photo dot on the track preview.</summary>
public sealed record TrackPreviewPhoto(double? Latitude, double? Longitude, TrackPreviewKind Kind, bool Selected = false);

public enum TrackPreviewKind
{
    Placed,
    Kept,
    Outside,
    Skipped,
}

/// <summary>Draws a timed GPX track and its photos locally, without a map server.</summary>
public sealed class TrackPreview : Control
{
    public static readonly StyledProperty<GpxTrack?> TrackProperty =
        AvaloniaProperty.Register<TrackPreview, GpxTrack?>(nameof(Track));

    public static readonly StyledProperty<IReadOnlyList<TrackPreviewPhoto>?> PhotosProperty =
        AvaloniaProperty.Register<TrackPreview, IReadOnlyList<TrackPreviewPhoto>?>(nameof(Photos));

    public static readonly StyledProperty<IBrush?> TrackBrushProperty =
        AvaloniaProperty.Register<TrackPreview, IBrush?>(nameof(TrackBrush), Brushes.MediumPurple);

    public static readonly StyledProperty<IBrush?> PhotoBrushProperty =
        AvaloniaProperty.Register<TrackPreview, IBrush?>(nameof(PhotoBrush), Brushes.SeaGreen);

    public static readonly StyledProperty<IBrush?> MutedBrushProperty =
        AvaloniaProperty.Register<TrackPreview, IBrush?>(nameof(MutedBrush), Brushes.Gray);

    public static readonly StyledProperty<IBrush?> KeptBrushProperty =
        AvaloniaProperty.Register<TrackPreview, IBrush?>(nameof(KeptBrush), Brushes.DarkOrange);

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<TrackPreview>();

    public GpxTrack? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public IReadOnlyList<TrackPreviewPhoto>? Photos { get => GetValue(PhotosProperty); set => SetValue(PhotosProperty, value); }
    public IBrush? TrackBrush { get => GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }
    public IBrush? PhotoBrush { get => GetValue(PhotoBrushProperty); set => SetValue(PhotoBrushProperty, value); }
    public IBrush? MutedBrush { get => GetValue(MutedBrushProperty); set => SetValue(MutedBrushProperty, value); }
    public IBrush? KeptBrush { get => GetValue(KeptBrushProperty); set => SetValue(KeptBrushProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    static TrackPreview()
    {
        AffectsRender<TrackPreview>(TrackProperty, PhotosProperty, TrackBrushProperty, PhotoBrushProperty,
            MutedBrushProperty, KeptBrushProperty, ForegroundProperty);
    }

    public TrackPreview() => FlowDirection = FlowDirection.LeftToRight;

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(new Point(10, 10), new Size(Math.Max(0, Bounds.Width - 20), Math.Max(0, Bounds.Height - 20)));
        if (bounds.Width < 40 || bounds.Height < 40 || Track is null || Track.Bounds is not { } extent)
            return;
        var west = extent.West;
        var east = extent.East;
        var south = extent.South;
        var north = extent.North;
        if (Photos is not null)
        {
            foreach (var photo in Photos)
            {
                if (photo.Latitude is not { } lat || photo.Longitude is not { } lon)
                    continue;
                west = Math.Min(west, lon);
                east = Math.Max(east, lon);
                south = Math.Min(south, lat);
                north = Math.Max(north, lat);
            }
        }
        var midLat = (south + north) / 2;
        var cos = Math.Max(0.01, Math.Cos(midLat * Math.PI / 180));
        var spanX = Math.Max(0.004, (east - west) * cos) * 1.16;
        var spanY = Math.Max(0.004, north - south) * 1.16;
        var midX = (west + east) / 2;
        var midY = (south + north) / 2;
        var scale = Math.Min(bounds.Width / spanX, bounds.Height / spanY);
        var centerX = bounds.Center.X;
        var centerY = bounds.Center.Y;
        Point Project(double lon, double lat) => new(centerX + (lon - midX) * cos * scale, centerY - (lat - midY) * scale);

        // A faint frame keeps the preview legible in both themes without drawing any map features.
        context.DrawRectangle(null, new Pen(MutedBrush ?? Brushes.Gray, 0.6), bounds, 8, 8);

        var stroke = new Pen(TrackBrush ?? Brushes.MediumPurple, 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        foreach (var segment in Track.Segments)
        {
            if (segment.Count < 2)
                continue;
            var geometry = new StreamGeometry();
            using (var path = geometry.Open())
            {
                var first = Project(segment[0].Longitude, segment[0].Latitude);
                path.BeginFigure(first, false);
                for (var i = 1; i < segment.Count; i++)
                    path.LineTo(Project(segment[i].Longitude, segment[i].Latitude));
                path.EndFigure(false);
            }
            context.DrawGeometry(null, stroke, geometry);
        }

        if (Photos is not null)
        {
            // Unselected dots first, so a selected one stays on top.
            foreach (var pass in new[] { false, true })
            {
                foreach (var photo in Photos)
                {
                    if (photo.Selected != pass || photo.Latitude is not { } lat || photo.Longitude is not { } lon)
                        continue;
                    var point = Project(lon, lat);
                    var brush = photo.Kind switch
                    {
                        TrackPreviewKind.Placed => PhotoBrush ?? Brushes.SeaGreen,
                        TrackPreviewKind.Kept => KeptBrush ?? Brushes.DarkOrange,
                        _ => MutedBrush ?? Brushes.Gray,
                    };
                    var radius = pass ? 6 : 4.5;
                    context.DrawEllipse(brush, new Pen(Foreground ?? Brushes.White, 1.2), point, radius, radius);
                }
            }
        }

        // North arrow, top right, always pointing up.
        var northX = bounds.Right - 22;
        var northY = bounds.Top + 24;
        var arrow = new StreamGeometry();
        using (var path = arrow.Open())
        {
            path.BeginFigure(new Point(northX, northY - 10), false);
            path.LineTo(new Point(northX - 5, northY + 4));
            path.LineTo(new Point(northX, northY + 1));
            path.LineTo(new Point(northX + 5, northY + 4));
            path.EndFigure(true);
        }
        context.DrawGeometry(Foreground ?? Brushes.White, null, arrow);
        DrawText(context, "N", new Point(northX - 4, northY + 7), 10, Foreground ?? Brushes.White);

        // Scale bar: a round distance in km (or m for a short walk), measured at the map's middle latitude.
        var kmPerPx = 111.195 / scale;
        var targetKm = kmPerPx * Math.Min(110, bounds.Width * 0.28);
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(1e-6, targetKm))));
        var nice = new[] { 1, 2, 5, 10 }.Select(m => m * magnitude)
            .LastOrDefault(v => v <= kmPerPx * bounds.Width * 0.45);
        if (nice <= 0)
            nice = magnitude;
        var barPx = nice / kmPerPx;
        var barY = bounds.Bottom - 16;
        var barX = bounds.Left + 14;
        var barPen = new Pen(Foreground ?? Brushes.White, 1.2);
        context.DrawLine(barPen, new Point(barX, barY - 4), new Point(barX, barY));
        context.DrawLine(barPen, new Point(barX, barY), new Point(barX + barPx, barY));
        context.DrawLine(barPen, new Point(barX + barPx, barY - 4), new Point(barX + barPx, barY));
        var label = nice < 1 ? $"{nice * 1000:0.#} m" : $"{nice:0.##} km";
        DrawText(context, label, new Point(barX + barPx + 6, barY - 9), 10, Foreground ?? Brushes.White);
    }

    private static void DrawText(DrawingContext context, string text, Point at, double size, IBrush brush) =>
        context.DrawText(new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            Typeface.Default, size, brush), at);
}
