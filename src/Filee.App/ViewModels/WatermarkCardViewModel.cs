// The preset editor's Watermark card (#2093): a logo of one's own on every picture the preset writes, at one of nine
// places, sized and spaced from each picture's shorter side, at an opacity, in its own colours or white or black. The
// logo is copied into Filee's data folder when it is chosen; the preset names the copy. The preview draws the settings
// with the converter's own code on a tall dark picture and a wide light one, so the Automatic colour shows both ways.

using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Filee.App.Services;
using Filee.Core.Conversion;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Engines.Magick;
using ImageMagick;

namespace Filee.App.ViewModels;

/// <summary>
/// One of the nine places of the position picker; <see cref="Name"/> ("Bottom right") for screen readers and the
/// tooltip.
/// </summary>
public sealed record WatermarkSpot(WatermarkPosition Position, string Name)
{
    public override string ToString() => Name;
}

public sealed partial class WatermarkCardViewModel : ObservableObject
{
    /// <summary>How long the preview waits for the next change before drawing.</summary>
    private static readonly TimeSpan PreviewDelay = TimeSpan.FromMilliseconds(120);

    // The preview's two pictures, drawn once; each preview draws on a copy.
    private static readonly Lazy<MagickImage> TallScene = new(() => Scene(150, 225, dusk: true));
    private static readonly Lazy<MagickImage> WideScene = new(() => Scene(300, 150, dusk: false));

    private readonly ILocalizer _loc;
    private int _previewVersion;
    private int _choice;   // counts each Choose… and ✕, so only the latest of them applies
    // The logo the previews are drawn from, read once (small): a setting changed draws them without reading it again.
    // One drawing at a time uses it.
    private (string Logo, MagickImage Picture)? _previewLogo;
    private readonly SemaphoreSlim _drawing = new(1, 1);
    private const int PreviewLogoSide = 512;
    // The logo and colour the thumbnail shows: it is drawn again only when one of them changes.
    private (string? Logo, WatermarkColour Colour)? _thumbnailOf;

    /// <param name="options">The preset's watermark; null when it has none.</param>
    public WatermarkCardViewModel(WatermarkOptions? options, ILocalizer loc)
    {
        _loc = loc;
        var opened = (options ?? new WatermarkOptions()).Clamped();
        _isOn = options is not null;
        _logo = opened.Logo;
        _logoName = opened.LogoName;
        _size = opened.Size;
        _margin = opened.Margin;
        _opacity = opened.Opacity;
        Spots = Enum.GetValues<WatermarkPosition>().Select(p => new WatermarkSpot(p, loc[$"watermark.position.{p}"])).ToList();
        _selectedSpot = Spots.Single(s => s.Position == opened.Position);
        Colours = Enum.GetValues<WatermarkColour>().Select(c => new Choice<WatermarkColour>(c, loc[$"watermark.colour.{c}"])).ToList();
        _colour = Colours.Single(c => c.Value == opened.Colour);
        RefreshPreview();
    }

    /// <summary>
    /// The card adds a watermark: a logo was chosen, or the preset came with one whose logo is still to choose.
    /// </summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(LogoMissing))]
    private bool _isOn;

    /// <summary>The name of Filee's copy of the logo (WatermarkLogos), null until one is chosen.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(LogoMissing), nameof(HasLogo))]
    private string? _logo;

    /// <summary>The chosen file's own name, shown beside the thumbnail.</summary>
    [ObservableProperty] private string? _logoName;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(SizeText))] private int _size;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MarginText))] private int _margin;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(OpacityText))] private int _opacity;
    [ObservableProperty] private WatermarkSpot _selectedSpot;
    [ObservableProperty] private Choice<WatermarkColour> _colour;

    /// <summary>Why the file just chosen can't be the logo; null when it could.</summary>
    [ObservableProperty] private string? _chooseError;

    /// <summary>The logo as the watermark draws it, on the thumbnail's grey.</summary>
    [ObservableProperty] private Bitmap? _logoThumbnail;

    [ObservableProperty] private Bitmap? _tallPreview;
    [ObservableProperty] private Bitmap? _widePreview;

    public IReadOnlyList<WatermarkSpot> Spots { get; }
    public IReadOnlyList<Choice<WatermarkColour>> Colours { get; }

    public bool HasLogo => Logo is not null;

    /// <summary>
    /// A shared or imported preset keeps its watermark without the logo, and a logo's copy can be gone: its pictures
    /// fail until a logo is chosen, which the card says.
    /// </summary>
    public bool LogoMissing => IsOn && (WatermarkLogos.PathOf(Logo) is not { } path || !File.Exists(path));

    public string SizeText => _loc.Format("watermark.percent", Size);
    public string MarginText => _loc.Format("watermark.percent", Margin);
    public string OpacityText => _loc.Format("watermark.percent", Opacity);

    partial void OnSizeChanged(int value) => RefreshPreview();
    partial void OnMarginChanged(int value) => RefreshPreview();
    partial void OnOpacityChanged(int value) => RefreshPreview();
    partial void OnLogoChanged(string? value) => RefreshPreview();
    partial void OnIsOnChanged(bool value) => RefreshPreview();
    partial void OnLogoThumbnailChanged(Bitmap? oldValue, Bitmap? newValue) => oldValue?.Dispose();
    partial void OnTallPreviewChanged(Bitmap? oldValue, Bitmap? newValue) => oldValue?.Dispose();
    partial void OnWidePreviewChanged(Bitmap? oldValue, Bitmap? newValue) => oldValue?.Dispose();

    partial void OnColourChanged(Choice<WatermarkColour>? oldValue, Choice<WatermarkColour> newValue)
    {
        Choices.Restore(oldValue, newValue, v => Colour = v);
        RefreshPreview();
    }

    partial void OnSelectedSpotChanged(WatermarkSpot? oldValue, WatermarkSpot newValue)
    {
        // A list's selection is cleared on its way to another item: the place stays where it was.
        if (newValue is null)
        {
            if (oldValue is not null)
                SelectedSpot = oldValue;
            return;
        }
        RefreshPreview();
    }

    /// <summary>
    /// Moves the place <paramref name="columns"/> across and <paramref name="rows"/> down the 3 × 3 picker, stopping at
    /// its edges: the picker's grid doesn't move a list's selection with the arrow keys on its own.
    /// </summary>
    public void MoveSpot(int columns, int rows)
    {
        var at = (int)SelectedSpot.Position;   // the spots are in reading order, three to a row
        SelectedSpot = Spots[Math.Clamp(at / 3 + rows, 0, 2) * 3 + Math.Clamp(at % 3 + columns, 0, 2)];
    }

    /// <summary>
    /// Takes the file at <paramref name="path"/> as the logo: copied into Filee's data folder and drawn once, so a file
    /// that isn't a logo Filee can draw is refused here rather than at every conversion. Returns false when refused,
    /// with <see cref="ChooseError"/> saying why; the logo before it stays.
    /// </summary>
    public async Task<bool> ChooseAsync(string path)
    {
        ChooseError = null;
        var choice = ++_choice;
        try
        {
            var colour = Colour.Value;
            var (logo, thumbnail) = await Task.Run(() =>
            {
                var name = Watermarker.ImportLogo(path, WatermarkLogos.Folder);
                using var picture = Watermarker.Logo.Preview(name, PreviewLogoSide);
                return (name, Thumbnail(picture, colour));
            });
            // A logo chosen after this one, or the ✕, while this one was read wins.
            if (choice != _choice)
            {
                thumbnail?.Dispose();
                return false;
            }
            _thumbnailOf = (logo, colour);
            LogoThumbnail = thumbnail;
            Logo = logo;
            LogoName = Path.GetFileName(path);
            IsOn = true;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or IOException or UnauthorizedAccessException
                                       or ConversionRefusedException)
        {
            if (choice == _choice)
                ChooseError = _loc["watermark.choose_failed"];
            return false;
        }
    }

    /// <summary>The ✕ beside the logo: no watermark.</summary>
    public void Clear()
    {
        _choice++;
        IsOn = false;
        Logo = null;
        LogoName = null;
        ChooseError = null;
        _thumbnailOf = null;
        LogoThumbnail = null;
    }

    /// <summary>What the preset saves: the settings while the card adds a watermark, else null.</summary>
    public WatermarkOptions? ToOptions() => IsOn ? Settings().Clamped() : null;

    private WatermarkOptions Settings() => new()
    {
        Logo = Logo,
        LogoName = LogoName,
        Position = SelectedSpot.Position,
        Size = Size,
        Margin = Margin,
        Opacity = Opacity,
        Colour = Colour.Value,
    };

    /// <summary>
    /// Draws the preview again once the settings stop changing, while the card adds a watermark; a drawing overtaken
    /// by a change is dropped.
    /// </summary>
    private async void RefreshPreview()
    {
        var version = ++_previewVersion;
        await Task.Delay(PreviewDelay);
        if (version != _previewVersion || !IsOn)
            return;
        var settings = Settings().Clamped();
        var thumbnailOf = (settings.Logo, settings.Colour);
        var thumbnail = _thumbnailOf != thumbnailOf;
        await _drawing.WaitAsync();
        Bitmap? logo, tall, wide;
        try
        {
            if (version != _previewVersion)
                return;
            (logo, tall, wide) = await Task.Run(() =>
            {
                var picture = PreviewLogo(settings.Logo);
                return (thumbnail ? Thumbnail(picture, settings.Colour) : null, Draw(TallScene.Value, settings, picture),
                    Draw(WideScene.Value, settings, picture));
            });
        }
        catch (MagickException)
        {
            // A logo or scene ImageMagick can't draw (out of memory, say): the previews stay as they were.
            return;
        }
        finally
        {
            _drawing.Release();
        }
        if (version != _previewVersion)
        {
            logo?.Dispose();
            tall?.Dispose();
            wide?.Dispose();
            return;
        }
        if (thumbnail)
        {
            _thumbnailOf = thumbnailOf;
            LogoThumbnail = logo;
        }
        TallPreview = tall;
        WidePreview = wide;
    }

    /// <summary>
    /// The logo <paramref name="logo"/> names as the previews draw it, read once while it stays the same; null when
    /// there is none, its copy is gone or it can't be read (the previews then show the pictures alone; a copy that is
    /// gone the card names, and a conversion refuses either).
    /// </summary>
    private MagickImage? PreviewLogo(string? logo)
    {
        if (_previewLogo is { } kept && kept.Logo == logo && File.Exists(WatermarkLogos.PathOf(logo)))
            return kept.Picture;
        _previewLogo?.Picture.Dispose();
        _previewLogo = null;
        try
        {
            if (Watermarker.Logo.Preview(logo, PreviewLogoSide) is not { } picture)
                return null;
            _previewLogo = (logo!, picture);
            return picture;
        }
        catch (ConversionRefusedException)
        {
            return null;
        }
    }

    /// <summary>
    /// <paramref name="logo"/> as the watermark draws it in <paramref name="colour"/>, in the middle of the thumbnail's
    /// grey; null without one.
    /// </summary>
    private static Bitmap? Thumbnail(MagickImage? logo, WatermarkColour colour)
    {
        if (logo is null)
            return null;
        using var image = new MagickImage(new MagickColor("#55606B"), 88, 64);
        var centred = new WatermarkOptions { Position = WatermarkPosition.Centre, Size = WatermarkOptions.MaxSize, Margin = 0, Opacity = 100, Colour = colour };
        using (var drawn = Watermarker.Logo.Over(centred, logo))
            drawn.Apply(image, new ImageOptions().Background);
        return HideService.ToBitmap(image);
    }

    /// <summary>
    /// A copy of <paramref name="scene"/> with the watermark, or without it when there is no logo to draw.
    /// </summary>
    private static Bitmap Draw(MagickImage scene, WatermarkOptions settings, MagickImage? logo)
    {
        using var image = (MagickImage)scene.Clone();
        if (logo is not null)
        {
            using var drawn = Watermarker.Logo.Over(settings, logo);
            drawn.Apply(image, new ImageOptions().Background);
        }
        return HideService.ToBitmap(image);
    }

    /// <summary>
    /// A placeholder photo of the preview, drawn at twice the size given (sharp on a 2× screen): sky, sun and three
    /// layers of hills, a dusk dark at the bottom or a light day.
    /// </summary>
    internal static MagickImage Scene(int width, int height, bool dusk)
    {
        var (w, h) = (width * 2, height * 2);
        var image = new MagickImage(dusk ? "gradient:#232B5E-#F0A070" : "gradient:#6FA8DC-#F4F8FB", (uint)w, (uint)h);
        image.ColorSpace = ColorSpace.sRGB;
        double s = Math.Min(w, h);
        var drawables = new ImageMagick.Drawing.Drawables()
            .FillColor(dusk ? new MagickColor("#FFE3A8") : new MagickColor(255, 255, 255, 220))
            .Circle(w * 0.68, h * 0.36, w * 0.68 + s * 0.08, h * 0.36);
        string[] hills = dusk ? ["#5B4A6E", "#3C3152", "#231E35"] : ["#E6EEF5", "#CBD9E6", "#F7FAFC"];
        var random = new Random(7);
        for (var layer = 0; layer < 3; layer++)
        {
            var baseY = h * (0.55 + layer * 0.1);
            var peaks = Enumerable.Range(0, 10).Select(_ => baseY - random.NextDouble() * s * (0.16 - layer * 0.04)).ToArray();
            var points = new List<PointD> { new(0, h) };
            for (var x = 0; x <= w; x += 4)
            {
                // A smooth line through the peaks, one every ninth of the width.
                var at = x / (double)w * 9;
                var i = (int)Math.Min(at, 8);
                var t = (1 - Math.Cos((at - i) * Math.PI)) / 2;
                points.Add(new(x, peaks[i] + (peaks[i + 1] - peaks[i]) * t));
            }
            points.Add(new(w, h));
            drawables.FillColor(new MagickColor(hills[layer])).Polygon(points);
        }
        drawables.Draw(image);
        return image;
    }
}
