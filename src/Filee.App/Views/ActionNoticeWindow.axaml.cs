using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Filee.App.Services;

namespace Filee.App.Views;

/// <summary>Brief bottom-right status card for a no-output action such as "Copy image" (#1597).</summary>
public partial class ActionNoticeWindow : Window
{
    private const int ScreenMargin = 12;
    private static readonly TimeSpan SuccessLife = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan ErrorLife = TimeSpan.FromSeconds(7);

    private IDisposable? _closeTimer;

    public ActionNoticeWindow() => InitializeComponent();

    public ActionNoticeWindow(string message, bool isError) : this()
    {
        MessageText.Text = message;
        if (isError)
            MessageText.Classes.Add("danger");
        Motion.Track(this);
        SizeChanged += (_, _) => PlaceBottomRight();
        Opened += (_, _) => _closeTimer = DispatcherTimer.RunOnce(Close, isError ? ErrorLife : SuccessLife);
        Closed += (_, _) => _closeTimer?.Dispose();
    }

    /// <summary>Extra distance from the bottom of the screen, e.g. to stay above another card.</summary>
    public int BottomOffset { get; set; }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    private void PlaceBottomRight()
    {
        var screen = Screens.Primary;
        if (screen is null)
            return;
        var area = screen.WorkingArea;
        var width = (int)Math.Ceiling(Bounds.Width * screen.Scaling);
        var height = (int)Math.Ceiling(Bounds.Height * screen.Scaling);
        Position = new PixelPoint(area.Right - width - ScreenMargin, area.Bottom - height - ScreenMargin - BottomOffset);
    }
}
