// State of the "Download the AI model" window (Juanvert Fase 3): the one-time RMBG-1.4 download behind
// "Remove background with AI". Nothing is downloaded until the user presses the download button here; the
// window says the size, the source and that it runs offline afterwards before that. The download itself is
// Filee.Core's RmbgModel (agen 1); this view model only shows its progress and lets the user cancel it.

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.Core.Ai;
using Filee.Core.Localization;

namespace Filee.App.ViewModels;

public sealed partial class RmbgDownloadViewModel(ILocalizer loc) : ObservableObject, IDisposable
{
    /// <summary>Model size in bytes (176,153,355, about 168 MB), for the "x of 168 MB" progress line.</summary>
    public const long ModelBytes = 176_153_355;

    private CancellationTokenSource? _download;

    /// <summary>True once the model is on this computer, verified by RmbgModel; the window may close then.</summary>
    public bool Downloaded => RmbgModel.IsDownloaded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowConfirm), nameof(ShowProgress), nameof(CanClose))]
    private bool _isDownloading;

    /// <summary>Download progress as a fraction, 0 to 1.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PercentText), nameof(SizeText))]
    private double _progress;

    /// <summary>Why the last download failed, or null; shown in the window, never swallowed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorText;

    /// <summary>The explanation and the download button, before (or after a failed) download.</summary>
    public bool ShowConfirm => !IsDownloading;

    public bool ShowProgress => IsDownloading;

    /// <summary>Closing mid-download cancels it (see <see cref="CancelDownload"/>), so closing is always allowed.</summary>
    public bool CanClose => true;

    public bool HasError => ErrorText is not null;

    public string PercentText => $"{Math.Clamp(Progress, 0, 1) * 100:0}%";

    public string SizeText => loc.Format("rmbg.progress_size",
        (Math.Clamp(Progress, 0, 1) * ModelBytes / 1024 / 1024).ToString("0"),
        (ModelBytes / 1024.0 / 1024).ToString("0"));

    /// <summary>
    /// Raised on the UI thread when the download finished and the model is ready, so the window can close
    /// itself and the conversion that asked for the model can start.
    /// </summary>
    public event EventHandler? DownloadFinished;

    [RelayCommand]
    private async Task DownloadAsync()
    {
        if (IsDownloading)
            return;
        if (Downloaded)
        {
            DownloadFinished?.Invoke(this, EventArgs.Empty);
            return;
        }
        ErrorText = null;
        Progress = 0;
        IsDownloading = true;
        _download = new CancellationTokenSource();
        try
        {
            var progress = new Progress<double>(value => Progress = Math.Clamp(value, 0, 1));
            await RmbgModel.DownloadAsync(progress, _download.Token);
            Progress = 1;
            DownloadFinished?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException)
        {
            // The user cancelled: back to the explanation, nothing half-downloaded is kept (RmbgModel's side).
            ErrorText = loc["rmbg.cancelled"];
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ErrorText = loc.Format("rmbg.failed", ex.Message);
        }
        finally
        {
            IsDownloading = false;
            _download.Dispose();
            _download = null;
        }
    }

    [RelayCommand]
    private void CancelDownload() => _download?.Cancel();

    public void Dispose() => _download?.Cancel();
}
