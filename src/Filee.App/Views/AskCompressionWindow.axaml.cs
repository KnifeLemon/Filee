using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.Core.Localization;
using Microsoft.Extensions.DependencyInjection;

namespace Filee.App.Views;

public partial class AskCompressionWindow : Window
{
    private const double CompactWidth = 540;
    private const double PreviewWidth = 1000;
    private const double PreviewHeight = 606;

    public AskCompressionWindow()
    {
        InitializeComponent();
        Motion.Track(this);
        UiZoom.Track(this);
        Compare.ViewportChanged += (_, size) =>
        {
            if (DataContext is AskCompressionViewModel vm)
                vm.SetViewport(size.Width, size.Height, size.Scaling);
        };
        Compare.PanRequested += (_, delta) =>
        {
            if (DataContext is AskCompressionViewModel vm)
                vm.Pan(delta);
        };
        DataContextChanged += (_, _) => ApplyModel();
        // Ready for the arrow keys: the first setting shown has the focus.
        Opened += (_, _) =>
        {
            PositionOnScreen();
            Control? first = CompactBody.IsEffectivelyVisible ? QualitySlider.IsEffectivelyVisible ? QualitySlider
                    : VideoQuality.IsEffectivelyVisible ? VideoQuality
                    : AudioBitrate.IsEffectivelyVisible ? AudioBitrate
                    : PdfLevel.IsEffectivelyVisible ? PdfLevel : StartCompression
                : PreviewQualitySlider;
            first.Focus();
        };
    }

    /// <summary>The settings chosen, or null when the window was cancelled or closed.</summary>
    public CompressionAnswer? Result { get; private set; }

    private void ApplyModel()
    {
        if (DataContext is not AskCompressionViewModel vm)
            return;
        if (vm.IsPicturePreview)
        {
            Width = PreviewWidth;
            Height = PreviewHeight;
            MinWidth = 760;
            MinHeight = 500;
            CanResize = true;
            SizeToContent = SizeToContent.Manual;
        }
        else
        {
            Width = CompactWidth;
            MinWidth = 0;
            MinHeight = 0;
            CanResize = false;
            SizeToContent = SizeToContent.Height;
        }
        if (vm.IsForPreset)
            StartCompression.Content = AppHost.Services.GetRequiredService<ILocalizer>()["compression.use_quality"];
    }

    /// <summary>Keeps the preview on small screens (on a 1366 × 768 laptop the picture simply gets smaller).</summary>
    internal void PositionOnScreen()
    {
        if (DataContext is not AskCompressionViewModel { IsPicturePreview: true })
            return;
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null)
            return;
        var scaling = Math.Max(0.01, screen.Scaling * UiZoom.Scale);
        var area = screen.WorkingArea;
        Width = Math.Min(Width, Math.Max(MinWidth, area.Width / scaling - 24));
        Height = Math.Min(Height, Math.Max(MinHeight, area.Height / scaling - 24));
        var x = area.X + Math.Max(0, (area.Width - (int)(Width * scaling)) / 2);
        var y = area.Y + Math.Max(0, (area.Height - (int)(Height * scaling)) / 2);
        Position = new PixelPoint(x, y);
    }

    private void OnStart(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AskCompressionViewModel vm)
            return;
        Result = vm.Answer();
        Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
