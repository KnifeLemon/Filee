using Avalonia.Controls;
using Avalonia.Interactivity;
using Filee.App.Services;
using Filee.App.ViewModels;

namespace Filee.App.Views;

/// <summary>
/// The one-time RMBG-1.4 model download (Juanvert Fase 3). <see cref="Result"/> is true only when the
/// model is downloaded and verified; cancelling, closing or a failed download leaves it false and the
/// conversion that asked for the model does not start.
/// </summary>
public partial class RmbgDownloadWindow : Window
{
    public RmbgDownloadWindow()
    {
        InitializeComponent();
        Motion.Track(this);
        UiZoom.Track(this);
        Opened += (_, _) => StartDownload.Focus();
        Closed += (_, _) =>
        {
            if (DataContext is RmbgDownloadViewModel vm)
            {
                vm.DownloadFinished -= OnDownloadFinished;
                vm.Dispose(); // closing mid-download cancels it
            }
        };
    }

    /// <summary>True when the model is ready to use.</summary>
    public bool Result { get; private set; }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is RmbgDownloadViewModel vm)
            vm.DownloadFinished += OnDownloadFinished;
    }

    private void OnDownloadFinished(object? sender, EventArgs e)
    {
        Result = true;
        Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
