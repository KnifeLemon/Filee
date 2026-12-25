// The content of the update progress dialog: download progress and status while an in-app update is downloading or being installed.

using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Filee.App.Services;
using Filee.Core.Localization;

namespace Filee.App.Views;

/// <summary>
/// The progress bar and status of an update that is downloading or installing. It follows <see cref="UpdateService"/>
/// from <see cref="Bind"/> until <see cref="Unbind"/>, and asks its host to close (<see cref="CloseRequested"/>) when the
/// user presses Close or the update is over.
/// </summary>
public partial class UpdateProgressPanel : UserControl
{
    private UpdateService? _updates;
    private ILocalizer? _loc;

    public UpdateProgressPanel()
    {
        InitializeComponent();
    }

    /// <summary>Close was pressed, or the update is over (the step is back to idle).</summary>
    public event EventHandler? CloseRequested;

    /// <summary>Starts showing <paramref name="updates"/>; a panel bound before is let go first.</summary>
    public void Bind(UpdateService updates, ILocalizer loc)
    {
        Unbind();
        _updates = updates;
        _loc = loc;
        TitleText.Text = loc["about.updates"];
        VersionText.Text = updates.LatestVersion is { } ver ? loc.Format("general.update_available", ver) : "";

        updates.PropertyChanged += OnUpdatesChanged;
        UpdateState();
    }

    /// <summary>Stops following the update (the host is closing or hiding).</summary>
    public void Unbind()
    {
        if (_updates is not null)
            _updates.PropertyChanged -= OnUpdatesChanged;
        _updates = null;
    }

    private void OnClose(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    private void OnUpdatesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (UpdateTexts.Affects(e.PropertyName))
        {
            if (Dispatcher.UIThread.CheckAccess())
                UpdateState();
            else
                Dispatcher.UIThread.Post(UpdateState);
        }
    }

    private void UpdateState()
    {
        if (_updates is null || _loc is null)
            return;

        if (_updates.LatestVersion is { } ver)
            VersionText.Text = _loc.Format("general.update_available", ver);

        switch (_updates.Step)
        {
            case UpdateStep.Downloading:
                ProgressBar.IsVisible = true;
                ProgressBar.IsIndeterminate = false;
                ProgressBar.Value = _updates.DownloadPercent;
                PercentText.Text = $"{_updates.DownloadPercent}%";
                var text = _loc["update.downloading"];
                var ellipsis = text.IndexOf('…');
                StatusText.Text = ellipsis >= 0 ? text[..(ellipsis + 1)] : text;
                break;

            case UpdateStep.Installing:
                ProgressBar.IsVisible = true;
                ProgressBar.IsIndeterminate = true;
                PercentText.Text = "";
                StatusText.Text = _loc["update.installing"];
                break;

            case UpdateStep.Cancelled:
                ProgressBar.IsVisible = false;
                PercentText.Text = "";
                StatusText.Text = _loc["update.cancelled"];
                break;

            case UpdateStep.Failed:
                ProgressBar.IsVisible = false;
                PercentText.Text = "";
                StatusText.Text = _loc["update.failed"];
                break;

            case UpdateStep.Idle:
                ProgressBar.IsVisible = false;
                PercentText.Text = "";
                StatusText.Text = "";
                CloseRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }
}
