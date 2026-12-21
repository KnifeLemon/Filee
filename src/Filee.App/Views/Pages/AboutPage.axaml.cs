using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Filee.App.Views.Pages;

public partial class AboutPage : UserControl
{
    public AboutPage()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => ApplyVersionColour();
        ActualThemeVariantChanged += (_, _) => ApplyVersionColour();
    }

    /// <summary>
    /// The text of the version pill: the accent itself on dark, the deeper accent on light (enough contrast on both),
    /// like the version pill in Setup. The pill's tint (AccentSoftBrush) follows the accent by itself.
    /// </summary>
    private void ApplyVersionColour()
    {
        var dark = ActualThemeVariant == ThemeVariant.Dark;
        if (Application.Current?.FindResource(dark ? "AccentBrush" : "AccentStrongBrush") is IBrush brush)
            VersionText.Foreground = brush;
    }
}
