// Opens windows and dialogs: the main (settings) window, the preset popup, confirmations and toasts.

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Redaction;
using Filee.Core.Settings;
using Filee.Core.Shrink;
using Filee.Engines.Media;
using Filee.Engines.Ocr;
using Filee.Engines.Pdf.Signing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Filee.App.Services;

public sealed class WindowService(ILocalizer loc, IServiceProvider services, MemoryTrimmer trimmer)
{
    private MainWindow? _main;
    private MainWindowPlacement? _mainPlacement;
    private ToastWindow? _toast;
    private EngineSetupWindow? _engineSetup;
    private UpdateNoticeWindow? _updateNotice;
    private UpdateProgressWindow? _updateProgress;
    internal UpdateProgressWindow? UpdateProgress => _updateProgress;
    private EngineUpdateNoticeWindow? _engineNotice;
    private FeedbackNoticeWindow? _feedbackNotice;
    private FormatRequestNoticeWindow? _formatRequestNotice;
    private WhatsNewWindow? _whatsNew;
    private FileeConnectQrWindow? _connectQrWindow;
    private FileeConnectWindow? _connectWindow;

    internal FileeConnectQrWindow? ConnectQrWindow => _connectQrWindow;
    internal FileeConnectWindow? ConnectWindow => _connectWindow;

    internal FormatRequestNoticeWindow? FormatRequestNotice => _formatRequestNotice;
    private bool _isOpeningConnect;

    public async void ShowFileeConnect()
    {
        if (_isOpeningConnect) return;
        _isOpeningConnect = true;

        try
        {
            if (_connectWindow is not null && _connectWindow.IsVisible)
            {
                _connectWindow.Activate();
                return;
            }

            if (_connectQrWindow is not null && _connectQrWindow.IsVisible)
            {
                _connectQrWindow.Activate();
                return;
            }

            var connect = services.GetRequiredService<Filee.App.Services.Connect.FileeConnectService>();
            var platform = services.GetRequiredService<Filee.Core.Platform.IPlatformServices>();

            if (!connect.IsRunning)
            {
                await connect.StartSessionAsync();
            }

            var topWindow = MainWindowOrNull();
            var clipboard = topWindow?.Clipboard;

            var vm = new FileeConnectViewModel(connect, platform, loc, clipboard);

            if (connect.IsMobileConnected)
            {
                ShowFileeConnectMainWindow(vm, connect);
                return;
            }

            var qrWindow = new FileeConnectQrWindow { DataContext = vm };
            vm.SetClipboard(qrWindow.Clipboard);
            PrepareWindow(qrWindow);
            _connectQrWindow = qrWindow;

            bool deviceConnected = false;

            Action<string>? onMobileConnected = null;
            onMobileConnected = (deviceName) =>
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    deviceConnected = true;
                    if (_connectQrWindow == qrWindow)
                    {
                        _connectQrWindow = null;
                        qrWindow.Close();
                    }

                    ShowFileeConnectMainWindow(vm, connect);
                });
            };

            connect.MobileConnected += onMobileConnected;

            qrWindow.Closed += (_, _) =>
            {
                connect.MobileConnected -= onMobileConnected;
                if (_connectQrWindow == qrWindow)
                    _connectQrWindow = null;

                if (!deviceConnected && (_connectWindow is null || !_connectWindow.IsVisible))
                {
                    _ = connect.StopSessionAsync();
                    vm.Dispose();
                }
            };

            qrWindow.Show();
            qrWindow.Activate();
        }
        catch (Exception ex)
        {
            services.GetService<ILogger<WindowService>>()?.LogError(ex, "Could not start Filee Connect session");
            await MessageAsync(null, loc["connect.no_network_message"] ?? "Could not start Filee Connect. Please ensure this device is connected to a local Wi-Fi or Ethernet network.");
        }
        finally
        {
            _isOpeningConnect = false;
        }
    }

    private void ShowFileeConnectMainWindow(FileeConnectViewModel vm, Filee.App.Services.Connect.FileeConnectService connect)
    {
        if (_connectWindow is not null && _connectWindow.IsVisible)
        {
            _connectWindow.Activate();
            return;
        }

        var connectWindow = new FileeConnectWindow { DataContext = vm };
        vm.SetClipboard(connectWindow.Clipboard);
        PrepareWindow(connectWindow);
        _connectWindow = connectWindow;

        connectWindow.Closed += (_, _) =>
        {
            if (_connectWindow == connectWindow)
                _connectWindow = null;
            _ = connect.StopSessionAsync();
            vm.Dispose();
        };

        connectWindow.Show();
        connectWindow.Activate();
    }

    private CropOverlayWindow? _cropOverlay;
    private ClipWindow? _clipWindow;
    private HideWindow? _hideWindow;
    private AnnotateWindow? _annotateWindow;
    private BackgroundWindow? _backgroundWindow;
    private RawDevelopWindow? _rawDevelopWindow;
    private MetadataWindow? _metadataWindow;
    private WindowPlacement? _metadataPlacement;
    private ImageEditWindow? _imageEdit;
    private UpscaleWindow? _upscaleWindow;
    private ShiftDatesWindow? _shiftDatesWindow;
    private CoverArtWindow? _coverArtWindow;

    internal ClipWindow? ClipWindow => _clipWindow;
    internal HideWindow? HideWindow => _hideWindow;
    internal AnnotateWindow? AnnotateWindow => _annotateWindow;
    internal BackgroundWindow? BackgroundWindow => _backgroundWindow;

    /// <summary>The "Develop RAW" window, while open: what the tests drive.</summary>
    internal RawDevelopWindow? RawDevelopWindow => _rawDevelopWindow;
    internal MetadataWindow? MetadataWindow => _metadataWindow;
    internal ImageEditWindow? ImageEdit => _imageEdit;
    internal UpscaleWindow? UpscaleWindow => _upscaleWindow;
    internal ShiftDatesWindow? ShiftDatesWindow => _shiftDatesWindow;
    private readonly HashSet<SpreadsheetPrintStudioWindow> _spreadsheetStudios = [];

    internal IReadOnlyCollection<SpreadsheetPrintStudioWindow> SpreadsheetStudios => _spreadsheetStudios;
    private MergeOrderWindow? _mergeOrder;
    private PdfPageEditorWindow? _pdfPageEditor;

    internal MergeOrderWindow? MergeOrder => _mergeOrder;
    internal PdfPageEditorWindow? PdfPageEditor => _pdfPageEditor;
    private readonly HashSet<PdfSignWindow> _pdfSigners = [];

    internal IReadOnlyCollection<PdfSignWindow> PdfSigners => _pdfSigners;

    private void PrepareWindow(Window window) => services.GetService<ThemeService>()?.ApplyWindowClass(window);

    /// <summary>
    /// Reviews the order of a merge (<paramref name="preset"/>, when given, names the button). For "Merge images" the
    /// layout is chosen too, for "Merge videos" the music, and written into <paramref name="preset"/>. Closing or
    /// cancelling starts no conversion.
    /// <paramref name="keepOrder"/>: the files start in the order given (see <see cref="MergeOrderViewModel"/>).
    /// </summary>
    public async Task<IReadOnlyList<string>?> ChooseMergeOrderAsync(IReadOnlyList<string> files, Preset? preset = null, bool keepOrder = false)
    {
        _mergeOrder?.Close();
        var images = preset is { JoinsImages: true };
        var videos = preset is { JoinsIntoOneMedia: true, TargetFormat: "mp4", Media.Slideshow: false };
        var vm = new MergeOrderViewModel(files, images ? preset!.Image : null, keepOrder, loc, videos ? preset!.Media : null);
        var dialog = new MergeOrderWindow { DataContext = vm };
        if (preset is not null)
            dialog.StartMerge.Content = loc.DisplayName(preset);
        if (images)
        {
            // Room for the layout below the list.
            dialog.Height = 690;
            dialog.MinHeight = 590;
        }
        else if (videos)
        {
            // Room for the music below the list.
            dialog.Height = 640;
            dialog.MinHeight = 580;
        }
        PrepareWindow(dialog);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Closed += (_, _) =>
        {
            if (_mergeOrder == dialog) _mergeOrder = null;
            closed.TrySetResult();
        };
        _mergeOrder = dialog;
        dialog.Show();
        dialog.Activate();
        await closed.Task;
        if (dialog.Result is not null && images)
            vm.ApplyTo(preset!.Image);
        if (dialog.Result is not null && videos)
            vm.ApplyTo(preset!.Media);
        vm.Dispose();
        return dialog.Result;
    }

    private readonly SemaphoreSlim _askArchivePassword = new(1, 1);

    internal AskArchivePasswordWindow? AskArchivePassword { get; private set; }

    /// <summary>
    /// Asks for the password of an encrypted archive (#1791), from a job's thread. One window at a time: jobs that ask
    /// together wait their turn. Null when cancelled, or when the job is cancelled meanwhile.
    /// </summary>
    public async Task<string?> AskArchivePasswordAsync(ArchivePasswordRequest request, CancellationToken cancellationToken)
    {
        await _askArchivePassword.WaitAsync(cancellationToken);
        try
        {
            return await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var dialog = new AskArchivePasswordWindow(request.ArchivePath, request.WrongPassword);
                PrepareWindow(dialog);
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                dialog.Closed += (_, _) =>
                {
                    if (AskArchivePassword == dialog) AskArchivePassword = null;
                    closed.TrySetResult();
                };
                await using var cancel = cancellationToken.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(dialog.Close));
                AskArchivePassword = dialog;
                dialog.Show();
                dialog.Activate();
                await closed.Task;
                return cancellationToken.IsCancellationRequested ? null : dialog.Result;
            });
        }
        finally
        {
            _askArchivePassword.Release();
        }
    }

    internal AskIsoLabelWindow? AskIsoLabel { get; private set; }

    public async Task<string?> AskIsoLabelAsync(string path, Preset preset, int index = 0, int total = 1)
    {
        AskIsoLabel?.Close();
        var dialog = new AskIsoLabelWindow { DataContext = new AskIsoLabelViewModel(path, preset, loc, index, total) };
        dialog.StartIso.Content = loc.DisplayName(preset);
        PrepareWindow(dialog);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Closed += (_, _) =>
        {
            if (AskIsoLabel == dialog) AskIsoLabel = null;
            closed.TrySetResult();
        };
        AskIsoLabel = dialog;
        dialog.Show();
        dialog.Activate();
        await closed.Task;
        return dialog.Result;
    }

    private AskPagesWindow? _askPages;

    internal AskPagesWindow? AskPages => _askPages;

    /// <summary>
    /// "Choose pages" (#981) for one PDF dropped on <paramref name="preset"/>: its page count (read first; none when the
    /// file can't be read, then only the form of the range is checked), the range and, for a PDF target, one PDF or one
    /// file per page. <paramref name="index"/> of <paramref name="total"/> PDFs dropped together. Null when cancelled.
    /// </summary>
    public async Task<PageChoice?> AskPagesAsync(string path, Preset preset, int index = 0, int total = 1)
    {
        _askPages?.Close();
        var count = await Task.Run(() => CountPages(path));
        var vm = new AskPagesViewModel(path, count, preset, loc, index, total);
        var dialog = new AskPagesWindow { DataContext = vm };
        dialog.StartPages.Content = loc.DisplayName(preset);
        PrepareWindow(dialog);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Closed += (_, _) =>
        {
            if (_askPages == dialog) _askPages = null;
            closed.TrySetResult();
        };
        _askPages = dialog;
        dialog.Show();
        dialog.Activate();
        await closed.Task;
        return dialog.Result;
    }

    private AskDvdWindow? _askDvd;

    internal AskDvdWindow? AskDvd => _askDvd;

    /// <summary>
    /// "Choose the DVD title" for one DVD-Video disc image dropped on <paramref name="preset"/>, with its
    /// <paramref name="titles"/> (DvdVideoIso.TitlesOf): the title and the audio and subtitle tracks to keep.
    /// <paramref name="index"/> of <paramref name="total"/> discs dropped together. Null when cancelled.
    /// </summary>
    internal async Task<DvdChoice?> AskDvdAsync(string path, IReadOnlyList<DvdVideoIso.Title> titles, Preset preset, int index = 0, int total = 1)
    {
        _askDvd?.Close();
        using var vm = new AskDvdViewModel(path, titles, (title, token) => DvdVideoIso.TracksAsync(path, title, token), loc,
            preset.TargetFormat, index, total, [.. OcrLanguages.Parse(preset.Pdf.OcrLanguage).Select(l => l.Code)],
            readsAsText: preset.Media.ReadPictureSubtitles && Filee.Engines.Ocr.VideoSubtitleOcr.RecognizersFor(preset) is not null);
        var dialog = new AskDvdWindow { DataContext = vm };
        dialog.StartDvd.Content = loc.DisplayName(preset);
        PrepareWindow(dialog);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Closed += (_, _) =>
        {
            if (_askDvd == dialog) _askDvd = null;
            closed.TrySetResult();
        };
        _askDvd = dialog;
        dialog.Show();
        dialog.Activate();
        await closed.Task;
        return dialog.Result;
    }

    private AskCompressionWindow? _askCompression;

    internal AskCompressionWindow? AskCompression => _askCompression;

    /// <summary>
    /// "Choose the compression" (#1353) for the files dropped on <paramref name="preset"/>: the setting of each kind
    /// among them and the size they will roughly come to, read from the files while the window is open. Null when
    /// cancelled.
    /// </summary>
    public async Task<CompressionAnswer?> AskCompressionAsync(IReadOnlyList<string> files, Preset preset)
    {
        _askCompression?.Close();
        var asked = files.Where(f => AskedCompression.KindOf(preset, f) is not null).ToList();
        var sourceBytes = asked.Sum(f => File.Exists(f) ? new FileInfo(f).Length : 0);
        var logger = services.GetService<ILogger<WindowService>>();
        using var closing = new CancellationTokenSource();
        var reading = Filee.Engines.CompressionEstimator.ReadAsync(asked, preset, logger, closing.Token);
        using var vm = new AskCompressionViewModel(preset, asked, sourceBytes,
            async (choice, ct) => await (await reading).EstimateAsync(choice, ct), loc);
        var dialog = new AskCompressionWindow { DataContext = vm };
        dialog.StartCompression.Content = loc.DisplayName(preset);
        PrepareWindow(dialog);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Closed += (_, _) =>
        {
            if (_askCompression == dialog) _askCompression = null;
            closed.TrySetResult();
        };
        _askCompression = dialog;
        dialog.Show();
        dialog.Activate();
        await closed.Task;
        // The pictures read for the estimate are let go once it is no longer shown, after the estimate under way ends.
        vm.Dispose();
        await closing.CancelAsync();
        try
        {
            var estimator = await reading;
            await Task.Run(estimator.Dispose);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (ex is not OperationCanceledException)
                logger?.LogInformation(ex, "Reading the files for the compression estimate failed");
        }
        return dialog.Result;
    }

    /// <summary>The pages of a PDF, or null when it can't be read (damaged, locked with a password, gone).</summary>
    internal int? CountPages(string path)
    {
        try
        {
            return Filee.Engines.Pdf.PdfPageTools.PageCount(path);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            services.GetService<ILogger<WindowService>>()?.LogInformation(ex, "Could not count the pages of {File}", Path.GetFileName(path));
            return null;
        }
    }

    /// <summary>
    /// "Ask every time" (#521): one save dialog for the batch, starting in the first source's folder. One result is
    /// saved under a name (<see cref="AskedLocation.ForFile"/>), several go into a folder. Null when cancelled.
    /// </summary>
    /// <param name="oneResult">The batch makes one file (a single source, or a merge of several).</param>
    public async Task<Preset?> AskSaveLocationAsync(IReadOnlyList<string> sources, Preset preset, bool oneResult)
    {
        if (sources.Count == 0)
            return null;

        // The donut has closed and the main window may be in the tray: a small window of its own owns the dialog.
        var host = new Window
        {
            Width = 1,
            Height = 1,
            Opacity = 0,
            ShowInTaskbar = false,
            // Keep activated on Windows so SetForegroundWindow brings the dialog above Explorer; macOS suppresses it to stay on the active Space.
            ShowActivated = !OperatingSystem.IsMacOS(),
            WindowDecorations = WindowDecorations.None,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Title = "Filee",
        };
        var platform = services.GetRequiredService<Filee.Core.Platform.IPlatformServices>();
        // Move to active Space before Show() so collection behavior is set before Avalonia maps the NSWindow onto WindowServer (#596).
        if (host.TryGetPlatformHandle()?.Handle is { } handle)
            platform.MoveToActiveSpace(handle);
        host.Show();
        try
        {
            var storage = host.StorageProvider;
            var startFolder = Path.GetDirectoryName(Path.GetFullPath(sources[0]));
            // A DVD in the drive can't be written: its film is saved like one from a browser, and named after the disc.
            var disc = Filee.Core.Formats.DvdVideoFolders.DiscOf(sources[0]) is not null;
            if (string.IsNullOrEmpty(startFolder) || (preset.IsCopyToFolder && !Directory.Exists(startFolder)) || disc)
                startFolder = platform.DownloadsFolder;
            var start = await storage.TryGetFolderFromPathAsync(startFolder);
            if (oneResult)
            {
                var extension = AskedLocation.Extension(preset, sources[0]);
                var file = await storage.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
                {
                    Title = loc["ask.save_title"],
                    SuggestedStartLocation = start,
                    SuggestedFileName = AskedLocation.SuggestedName(disc ? Filee.Core.Formats.DvdVideoFolders.ForDiscs(preset, sources, startFolder) : preset,
                        loc.DisplayName(preset), sources[0], Directory.Exists(sources[0])),
                    DefaultExtension = extension.Length == 0 ? null : extension,
                    ShowOverwritePrompt = !preset.IsCopyToFolder,
                });
                return file?.TryGetLocalPath() is { } path ? AskedLocation.ForFile(preset, path) : null;
            }
            var folders = await storage.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions
            {
                Title = loc["ask.folder_title"],
                SuggestedStartLocation = start,
                AllowMultiple = false,
            });
            return folders.FirstOrDefault()?.TryGetLocalPath() is { } folder ? AskedLocation.ForFolder(preset, folder) : null;
        }
        finally
        {
            host.Close();
        }
    }

    public MainWindow? Main => _main;

    /// <summary>
    /// Opens the window of a tool preset (crop, cut a clip, edit pictures, pixelate / blur, the spreadsheet print studio:
    /// one per workbook, the PDF page editor) on the files. A tool this version doesn't know opens nothing.
    /// </summary>
    public void ShowTool(IReadOnlyList<string> files, Preset preset, PixelPoint? near = null)
    {
        if (preset.IsClipTool)
            ShowClipWindow(files, preset, near);
        else if (preset.IsCleanTool)
            ShowCleanWindow(files, preset, near);
        else if (preset.IsHideTool)
            ShowHideWindow(files, preset, near);
        else if (preset.IsAnnotateTool)
            ShowAnnotateWindow(files, preset);
        else if (preset.IsBackgroundTool)
            ShowBackgroundWindow(files, preset);
        else if (preset.IsMetadataTool)
            ShowMetadataWindow(files, preset);
        else if (preset.IsImageEditTool)
            ShowImageEditWindow(files, preset);
        else if (preset.IsUpscaleTool)
        {
            if (!AiPolicy.DisablesAi) // a trigger may still name it (#1592)
                ShowUpscaleWindow(files, preset, near);
        }
        else if (preset.IsShiftDatesTool)
            ShowShiftDatesWindow(files, preset);
        else if (preset.IsCoverArtTool)
            ShowCoverArtWindow(files, preset);
        // Before the crop: the print studio and the PDF page tools have no Tool of their own, which reads as a crop
        // ("Crop PDF" is one and opens the crop overlay).
        else if (preset.Id == "tool-sheet-studio")
        {
            foreach (var workbook in files.Where(file => Path.GetExtension(file).Equals(".xlsx", StringComparison.OrdinalIgnoreCase)))
                ShowSpreadsheetPrintStudio(workbook);
        }
        else if (preset.Id == "tool-pdf-pages")
            ShowPdfPageEditor(files, preset);
        else if (preset.Id == "tool-pdf-add")
            ShowPdfPageEditor(files, preset, addPages: true);
        else if (preset.Id == BuiltInData.PdfSignId)
            _ = ShowPdfSignersAsync(files, preset);
        else if (preset.IsCropTool)
            ShowCropOverlay(files, preset, near);
    }

    /// <summary>
    /// Opens the "Cut a clip" window on the videos and sounds among the files. Each clip is written by an ordinary conversion,
    /// shown in the toast.
    /// </summary>
    public void ShowClipWindow(IReadOnlyList<string> files, Preset preset, PixelPoint? near = null) =>
        ShowClipWindow(files, preset, near, ringtone: false);

    /// <summary>
    /// Opens the "Cut a clip" window on the sounds among the files to choose the part that becomes an iPhone ringtone
    /// (<see cref="MediaOptions.AskRingtonePart"/>, #1291). Its Save starts an ordinary M4R conversion of that part.
    /// </summary>
    public void ShowRingtoneWindow(IReadOnlyList<string> files, Preset preset, PixelPoint? near = null) =>
        ShowClipWindow(files, preset, near, ringtone: true);

    private void ShowClipWindow(IReadOnlyList<string> files, Preset preset, PixelPoint? near, bool ringtone)
    {
        var catalog = services.GetRequiredService<ConverterCatalog>();
        var cutters = catalog.CreatePlanner();
        var videos = files.Where(f => FormatRegistry.Detect(f) is { } format
            && (ringtone ? format.IsSound
                : (format.Category == FormatCategory.Video || format.IsSound) && ClipTool.CanCut(format.Id, cutters))).ToList();
        if (videos.Count == 0)
            return;
        _clipWindow?.Close();
        var store = services.GetRequiredService<UserDataStore>();
        var conversions = services.GetRequiredService<ConversionService>();
        var log = services.GetService<ILogger<ClipWindowViewModel>>();
        var vm = new ClipWindowViewModel(videos, preset, loc, store, new FfmpegFrameSource(),
            path => ClipTool.TargetFor(FormatRegistry.Detect(path)?.Id ?? ClipTool.FallbackTarget, catalog.CreatePlanner()),
            (path, conversion) => conversions.Start([path], conversion), log, ringtone,
            services.GetRequiredService<MarkedFrames>(), AnnotateFrame, (copies, export) => conversions.Start(copies, export));
        var win = new ClipWindow { DataContext = vm };
        win.PositionOnScreen(near);
        win.Closed += (_, _) =>
        {
            if (_clipWindow == win)
                _clipWindow = null;
            KeepAnnotateAboveClip();
            trimmer.Request();
        };
        _clipWindow = win;
        KeepAnnotateAboveClip();
        win.Show();
        win.Activate();
    }

    /// <summary>
    /// Opens the "Edit pictures" window on the pictures among the files. Its Convert starts ordinary conversions, shown
    /// in the toast.
    /// </summary>
    public void ShowImageEditWindow(IReadOnlyList<string> files, Preset preset)
    {
        var pictures = files.Where(f => FormatRegistry.Detect(f) is { } format && ImageEditTool.CanEdit(format.Id)).ToList();
        if (pictures.Count == 0)
            return;
        _imageEdit?.Close();
        var store = services.GetRequiredService<UserDataStore>();
        var catalog = services.GetRequiredService<ConverterCatalog>();
        var conversions = services.GetRequiredService<ConversionService>();
        var log = services.GetService<ILogger<ImageEditViewModel>>();
        var planner = catalog.CreatePlanner();
        var formats = pictures.Select(path => FormatRegistry.Detect(path)?.Id ?? "").ToList();
        var vm = new ImageEditViewModel(pictures, preset, loc, store,
            (path, chosen) => ImageEditTool.TargetFor(FormatRegistry.Detect(path)?.Id ?? "", chosen, planner),
            (paths, conversion) => conversions.Start(paths, conversion), PictureSize, log, ImageEditTool.TargetsFrom(formats, planner));
        var win = new ImageEditWindow { DataContext = vm };
        PrepareWindow(win);
        win.Closed += (_, _) =>
        {
            if (_imageEdit == win)
                _imageEdit = null;
            trimmer.Request();
        };
        _imageEdit = win;
        win.Show();
        win.Activate();
    }

    /// <summary>
    /// Opens the "Upscale Quality" window on the pictures among the files.
    /// </summary>
    public void ShowUpscaleWindow(IReadOnlyList<string> files, Preset preset, PixelPoint? near = null)
    {
        var pictures = files.Where(f => FormatRegistry.Detect(f) is { } format && UpscaleTool.CanUpscale(format.Id)).ToList();
        if (pictures.Count == 0)
            return;
        if (_upscaleWindow is { DataContext: IDisposable oldVm })
        {
            oldVm.Dispose();
        }
        _upscaleWindow?.Close();
        var store = services.GetRequiredService<UserDataStore>();
        var conversions = services.GetRequiredService<ConversionService>();
        var log = services.GetService<ILogger<UpscaleViewModel>>();
        var vm = new UpscaleViewModel(pictures, preset, loc, store, PictureSize,
            (files, conversion) => conversions.Start(files, conversion), log);
        var win = new UpscaleWindow { DataContext = vm };
        PrepareWindow(win);
        win.Closed += (_, _) =>
        {
            if (_upscaleWindow == win)
                _upscaleWindow = null;
            vm.Dispose();
            trimmer.Request();
        };
        _upscaleWindow = win;
        win.Show();
        win.Activate();
    }

    /// <summary>
    /// Opens the "Pixelate / blur" window on the pictures among the files. Each picture is written by an ordinary
    /// conversion, shown in the toast.
    /// </summary>
    public void ShowHideWindow(IReadOnlyList<string> files, Preset preset, PixelPoint? near = null)
    {
        var pictures = files.Where(f => FormatRegistry.Detect(f) is { } format && HideService.CanOpen(format.Id)).ToList();
        if (pictures.Count == 0)
            return;
        _hideWindow?.Close();
        var store = services.GetRequiredService<UserDataStore>();
        var catalog = services.GetRequiredService<ConverterCatalog>();
        var conversions = services.GetRequiredService<ConversionService>();
        var log = services.GetService<ILogger<HideWindowViewModel>>();
        var planner = catalog.CreatePlanner();
        var vm = new HideWindowViewModel(pictures, preset, loc, store,
            path => HideTool.TargetFor(FormatRegistry.Detect(path)?.Id ?? "", planner),
            (path, conversion) => conversions.Start([path], conversion), log);
        var win = new HideWindow { DataContext = vm };
        PrepareWindow(win);
        win.PositionOnScreen(near);
        win.Closed += (_, _) =>
        {
            if (_hideWindow == win)
                _hideWindow = null;
            trimmer.Request();
        };
        _hideWindow = win;
        win.Show();
        win.Activate();
    }

    /// <summary>
    /// "Clean": PDFs among the files only lose their metadata, straight away; pictures open in the Pixelate / blur window
    /// in its Clean mode, to review what was found.
    /// </summary>
    /// <param name="toClipboard">The cleaned copies go on the clipboard too (a Clean shortcut with the clipboard).</param>
    /// <param name="outputFolder">"Next to the source" means this folder (a screenshot from the clipboard).</param>
    /// <param name="deleteWhenDone">
    /// A folder of Filee's own holding the files (the clipboard's screenshot, uncleaned): deleted once the window is
    /// closed and every conversion it started has ended, so the original isn't kept.
    /// </param>
    public void ShowCleanWindow(IReadOnlyList<string> files, Preset preset, PixelPoint? near = null, bool toClipboard = false,
        string? outputFolder = null, string? deleteWhenDone = null)
    {
        if (outputFolder is not null)
        {
            preset = preset.Clone();
            preset.Output.SourceFolder = outputFolder;
        }
        var store = services.GetRequiredService<UserDataStore>();
        var conversions = services.GetRequiredService<ConversionService>();
        var planner = services.GetRequiredService<ConverterCatalog>().CreatePlanner();
        var sizes = SizePresets.Load(store.Directory);

        // A PDF only loses its metadata here (redacting PDFs is #2091's, with its own review); no size is applied to it.
        var pdfs = files.Where(f => FormatRegistry.Detect(f)?.Id == "pdf").ToList();
        if (pdfs.Count > 0)
            conversions.Start(pdfs, CleanTool.ConversionOf(preset, "pdf", planner, null), toClipboard: toClipboard);

        var pictures = files.Where(f => FormatRegistry.Detect(f) is { } format && HideService.CanOpen(format.Id)).ToList();
        if (pictures.Count == 0)
        {
            DeleteWorkFolder(deleteWhenDone);
            return;
        }
        _hideWindow?.Close();
        var log = services.GetService<ILogger<HideWindowViewModel>>();
        var started = new List<JobViewModel>();
        IOcrProvider? ocr = null;
        try
        {
            ocr = OcrProviders.Best();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log?.LogInformation(ex, "No text recognizer for Clean");
        }
        var clean = new CleanContext(ocr, sizes,
            (path, areas, bytes) => CleanTool.ConversionOf(preset, FormatRegistry.Detect(path)?.Id ?? "", planner, areas, bytes));
        var vm = new HideWindowViewModel(pictures, preset, loc, store,
            path => HideTool.TargetFor(FormatRegistry.Detect(path)?.Id ?? "", planner),
            (path, conversion) =>
            {
                if (conversions.Start([path], conversion, toClipboard: toClipboard) is { } job)
                    started.Add(job);
            }, log, clean);
        var win = new HideWindow { DataContext = vm };
        PrepareWindow(win);
        win.PositionOnScreen(near);
        win.Closed += (_, _) =>
        {
            if (_hideWindow == win)
                _hideWindow = null;
            trimmer.Request();
            if (deleteWhenDone is not null)
            {
                var jobs = started.ToList();
                _ = Task.Run(async () =>
                {
                    await Task.WhenAll(jobs.Select(conversions.WhenFinished));
                    DeleteWorkFolder(deleteWhenDone);
                });
            }
        };
        _hideWindow = win;
        win.Show();
        win.Activate();
    }

    /// <summary>Deletes a work folder of Filee's own (the sweep after a crash takes one left behind).</summary>
    private static void DeleteWorkFolder(string? folder)
    {
        try
        {
            if (folder is not null && Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Opens the "Annotate" window on the pictures among the files. Each picture is written by an ordinary conversion,
    /// shown in the toast; for a frame from "Mark this frame", "next to the source" is next to its video
    /// (<see cref="MarkedFrames"/>).
    /// </summary>
    public void ShowAnnotateWindow(IReadOnlyList<string> files, Preset preset) => OpenAnnotateWindow(files, preset);

    private AnnotateViewModel? OpenAnnotateWindow(IReadOnlyList<string> files, Preset preset)
    {
        var pictures = files.Where(f => FormatRegistry.Detect(f) is { } format && HideService.CanOpen(format.Id)).ToList();
        if (pictures.Count == 0)
            return null;
        _annotateWindow?.Close();
        var conversions = services.GetRequiredService<ConversionService>();
        var marks = services.GetRequiredService<MarkedFrames>();
        var planner = services.GetRequiredService<ConverterCatalog>().CreatePlanner();
        AnnotateViewModel? vm = null;
        vm = new AnnotateViewModel(pictures, preset, loc, services.GetRequiredService<UserDataStore>(),
            path => AnnotateTool.TargetFor(FormatRegistry.Detect(path)?.Id ?? "", planner),
            (path, conversion) =>
            {
                if (marks.VideoOf(path) is null)
                    conversions.Start([path], marks.Apply(path, conversion));
                else
                    _ = SaveFrameAsync(path, conversion, vm!.FrameNoteFor(path), marks, conversions);
            }, services.GetService<ILogger<AnnotateViewModel>>());
        var win = new AnnotateWindow { DataContext = vm };
        PrepareWindow(win);
        win.Closed += (_, _) =>
        {
            if (_annotateWindow == win)
                _annotateWindow = null;
            // Frames left unsaved aren't needed any more; a picture of one's own is left alone.
            foreach (var file in vm.UnsavedFiles)
                marks.Discard(file);
            trimmer.Request();
        };
        _annotateWindow = win;
        vm.PictureSkipped += marks.Discard; // nor is a frame skipped: there is no way back to it
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AnnotateViewModel.CurrentIndex) or nameof(AnnotateViewModel.IsFinished) && _annotateWindow == win)
                KeepAnnotateAboveClip();
        };
        if (pictures.Any(file => marks.VideoOf(file) is not null))
            KeepAnnotateAboveClip(); // above the clip window from the start, not a moment after
        foreach (var picture in pictures)
            PrepareFrame(vm, picture);
        win.Show();
        win.Activate();
        return vm;
    }

    /// <summary>
    /// "Mark this frame" in Cut a clip: opens <paramref name="frame"/> in Annotate with <paramref name="note"/> under
    /// it, or, while Annotate is open on pictures still to mark, adds it as the next one, so the picture being marked
    /// isn't lost. Annotate comes up over the clip window, which stays on top.
    /// </summary>
    internal void AnnotateFrame(string frame, string? note = null)
    {
        if (_annotateWindow is { DataContext: AnnotateViewModel { IsDone: false } open } window)
        {
            open.Add(frame, note);
            PrepareFrame(open, frame);
            KeepAnnotateAboveClip();
            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;
            window.Activate();
            return;
        }
        var tool = services.GetRequiredService<UserDataStore>().AnnotateTool();
        if (OpenAnnotateWindow([frame], tool) is { } opened)
            opened.SetNote(frame, note);
        else
            services.GetRequiredService<MarkedFrames>().Discard(frame); // nothing can open it: it isn't needed
    }

    /// <summary>
    /// A frame's save (#1205 step 3): once its number is counted, the conversion with the frame's facts and the note
    /// typed with it, so its copy is found again in Cut a clip's tray and exported with its time and note.
    /// </summary>
    private async Task SaveFrameAsync(string frame, Preset conversion, string note, MarkedFrames marks, ConversionService conversions)
    {
        try
        {
            conversions.Start([frame], await marks.ApplyAsync(frame, conversion, note, CancellationToken.None));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            services.GetService<ILogger<WindowService>>()?.LogError(ex, "Could not save the marked frame {Frame}", frame);
            // Annotate has moved on by now: said here, as it would have said it (step 2's save started at once).
            await MessageAsync(_annotateWindow, loc["error.conversion_failed"]);
        }
    }

    /// <summary>
    /// A frame from Cut a clip in Annotate: its time shows at once, its number once counted, and the note of an earlier
    /// copy of the same frame is offered while none is typed; any other picture is left alone.
    /// </summary>
    private void PrepareFrame(AnnotateViewModel vm, string frame)
    {
        var marks = services.GetRequiredService<MarkedFrames>();
        if (marks.FrameOf(frame) is not { } info)
            return;
        var word = loc["clip.frame_number"];
        vm.SetFrame(frame, FrameTags.Label(info.Seconds, "…", word, CultureInfo.CurrentCulture));
        _ = NumberAsync();
        _ = EarlierNoteAsync();

        // The number and the earlier note each as soon as found: the note isn't held up by a slow count.
        async Task NumberAsync()
        {
            long? number;
            try
            {
                number = await info.Number;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                number = null;
            }
            vm.SetFrameLabel(frame, FrameTags.Label(info.Seconds, number?.ToString("N0", CultureInfo.CurrentCulture), word, CultureInfo.CurrentCulture));
        }

        async Task EarlierNoteAsync()
        {
            try
            {
                var copies = await marks.CopiesOfAsync(info.Video, info.VideoSeconds, services.GetRequiredService<UserDataStore>().AnnotateToolAsSaved(),
                    CancellationToken.None);
                var at = FrameTags.Milliseconds(info.Seconds);
                if (copies.FirstOrDefault(c => FrameTags.Milliseconds(c.Facts.FrameSeconds) == at) is { } earlier
                    && !string.IsNullOrWhiteSpace(earlier.Facts.Note))
                    vm.OfferEarlierNote(frame, earlier.Facts.Note);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                services.GetService<ILogger<WindowService>>()?.LogWarning(ex, "Could not read the earlier copies of the marked frame {Frame}", frame);
            }
        }
    }

    /// <summary>
    /// Annotate sits above the clip window, which stays on top, while it holds frames from it still to mark; otherwise
    /// it is an ordinary window. Applied when a frame arrives, when Annotate moves to another picture and when a clip
    /// window opens or closes.
    /// </summary>
    private void KeepAnnotateAboveClip()
    {
        if (_annotateWindow is not { DataContext: AnnotateViewModel vm } window)
            return;
        window.Topmost = AnnotateOnTop(_clipWindow is not null, vm.RemainingFiles, services.GetRequiredService<MarkedFrames>());
    }

    /// <summary>
    /// The rule of <see cref="KeepAnnotateAboveClip"/>: a clip window is open, and frames from it wait.
    /// </summary>
    internal static bool AnnotateOnTop(bool clipWindowOpen, IEnumerable<string> unsaved, MarkedFrames marks) =>
        clipWindowOpen && unsaved.Any(file => marks.VideoOf(file) is not null);

    /// <summary>
    /// Opens "Develop RAW" on camera RAW files (<paramref name="raws"/>) for a preset that adjusts each picture
    /// (<see cref="AskedRaw"/>, #1551). Each Save gives <paramref name="export"/> that picture and the preset it runs
    /// with, which starts an ordinary conversion, shown in the toast. It opens on the screen of <paramref name="near"/>
    /// (the donut's).
    /// </summary>
    public void ShowRawDevelopWindow(IReadOnlyList<string> raws, Preset preset, Action<string, Preset> export,
        PixelPoint? near = null) =>
        ShowRawDevelopWindow(near, new RawDevelopViewModel(raws, preset, loc, services.GetRequiredService<UserDataStore>(), export,
            services.GetService<ILogger<RawDevelopViewModel>>()));

    /// <summary>
    /// Opens "Develop RAW" from the preset editor's Camera RAW card on <paramref name="file"/>, with the editor's
    /// <paramref name="settings"/>; Use these settings gives them to <paramref name="use"/>, and nothing is converted.
    /// It is a dialog of the editor's window (<paramref name="owner"/>): above it, even when that stays on top, and the
    /// editor can't be saved or closed under it. A drop's "Develop RAW" doesn't close it.
    /// </summary>
    public RawDevelopWindow ShowRawDevelopWindow(string file, RawDevelopOptions settings, Action<RawDevelopOptions> use, Window owner)
    {
        var win = new RawDevelopWindow
        {
            DataContext = new RawDevelopViewModel(file, settings, loc, use, services.GetService<ILogger<RawDevelopViewModel>>()),
        };
        PrepareWindow(win);
        win.PositionOnScreen(owner.Position);
        win.Closed += (_, _) => trimmer.Request();
        _ = win.ShowDialog(owner);
        return win;
    }

    private void ShowRawDevelopWindow(PixelPoint? near, RawDevelopViewModel vm)
    {
        _rawDevelopWindow?.Close();
        var win = new RawDevelopWindow { DataContext = vm };
        PrepareWindow(win);
        win.PositionOnScreen(near);
        win.Closed += (_, _) =>
        {
            if (_rawDevelopWindow == win)
                _rawDevelopWindow = null;
            trimmer.Request();
        };
        _rawDevelopWindow = win;
        win.Show();
        win.Activate();
    }

    /// <summary>
    /// Opens the "Add background" window on the pictures among the files. Each picture is written by an ordinary
    /// conversion, shown in the toast.
    /// </summary>
    public void ShowBackgroundWindow(IReadOnlyList<string> files, Preset preset)
    {
        var pictures = files.Where(f => FormatRegistry.Detect(f) is { } format && HideService.CanOpen(format.Id)).ToList();
        if (pictures.Count == 0)
            return;
        _backgroundWindow?.Close();
        var conversions = services.GetRequiredService<ConversionService>();
        var vm = new BackgroundViewModel(pictures, preset, loc, services.GetRequiredService<UserDataStore>(),
            (path, conversion) => conversions.Start([path], conversion), services.GetService<ILogger<BackgroundViewModel>>());
        var win = new BackgroundWindow { DataContext = vm };
        PrepareWindow(win);
        win.Closed += (_, _) =>
        {
            if (_backgroundWindow == win)
                _backgroundWindow = null;
            trimmer.Request();
        };
        _backgroundWindow = win;
        win.Show();
        win.Activate();
    }

    /// <summary>
    /// Opens the "Metadata" window on the files it reads (pictures, PDFs, video, sound), one after another. Each file
    /// is written by an ordinary conversion, shown in the toast.
    /// </summary>
    public void ShowMetadataWindow(IReadOnlyList<string> files, Preset preset)
    {
        var readable = files.Where(f => MetadataReadable(FormatRegistry.Detect(f))).ToList();
        if (readable.Count == 0)
            return;
        _metadataWindow?.Close();
        var store = services.GetRequiredService<UserDataStore>();
        var conversions = services.GetRequiredService<ConversionService>();
        var vm = new MetadataViewModel(readable, preset, loc, store, new MetadataEngines(),
            (path, conversion) => conversions.Start([path], conversion), services.GetService<ILogger<MetadataViewModel>>());
        var win = new MetadataWindow { DataContext = vm };
        vm.InstallRequested += () => ShowMain("engines");
        PrepareWindow(win);
        // Where it was last time: this run's, else the one settings.json kept from the last run (#2139).
        var placement = _metadataPlacement ?? WindowPlacement.From(store.Settings.MetadataWindow);
        placement.ApplyTo(win);
        win.Closing += (_, _) =>
        {
            // While it is still on screen: a hidden window's position may no longer be known.
            if (!win.IsVisible)
                return;
            // Maximized or minimized it keeps the size it had before: on the first close of a run, the one it opened with.
            _metadataPlacement = WindowPlacement.Of(win, _metadataPlacement ?? placement);
            if (_metadataPlacement != WindowPlacement.Empty)
                store.SaveMetadataWindow(_metadataPlacement.ToBounds());
        };
        win.Closed += (_, _) =>
        {
            if (_metadataWindow == win)
                _metadataWindow = null;
            trimmer.Request();
        };
        _metadataWindow = win;
        win.Show();
        win.Activate();
    }

    /// <summary>
    /// Opens the "Shift dates" window on the files (#2094): every one listed, the photos' dates read, and one
    /// conversion of those that change, shown in the toast.
    /// </summary>
    public void ShowShiftDatesWindow(IReadOnlyList<string> files, Preset preset)
    {
        if (files.Count == 0)
            return;
        _shiftDatesWindow?.Close();
        var conversions = services.GetRequiredService<ConversionService>();
        var vm = new ShiftDatesViewModel(files, preset, loc, services.GetRequiredService<UserDataStore>(), new ShiftDatesEngines(),
            (paths, conversion) => conversions.Start(paths, conversion), services.GetService<ILogger<ShiftDatesViewModel>>());
        var win = new ShiftDatesWindow { DataContext = vm };
        vm.InstallRequested += () => ShowMain("engines");
        PrepareWindow(win);
        win.Closed += (_, _) =>
        {
            if (_shiftDatesWindow == win)
                _shiftDatesWindow = null;
            trimmer.Request();
        };
        _shiftDatesWindow = win;
        win.Show();
        win.Activate();
    }

    internal CoverArtWindow? CoverArtWindow => _coverArtWindow;

    /// <summary>Opens the Cover art editor for supported audio files.</summary>
    public void ShowCoverArtWindow(IReadOnlyList<string> files, Preset preset)
    {
        var supported = files.Where(path => CoverEditor.Extensions.Contains(Path.GetExtension(path).TrimStart('.'), StringComparer.OrdinalIgnoreCase)).ToArray();
        if (supported.Length == 0)
            return;
        _coverArtWindow?.Close();
        var conversions = services.GetRequiredService<ConversionService>();
        var vm = new CoverArtViewModel(supported, preset, loc, services.GetRequiredService<UserDataStore>(),
            (paths, conversion) => conversions.Start(paths, conversion), services.GetService<ILogger<CoverArtViewModel>>());
        var win = new CoverArtWindow { DataContext = vm };
        PrepareWindow(win);
        win.Closed += (_, _) =>
        {
            if (_coverArtWindow == win)
                _coverArtWindow = null;
            trimmer.Request();
        };
        _coverArtWindow = win;
        win.Show();
        win.Activate();
    }

    /// <summary>The files the Metadata tool opens: pictures, PDFs, video and sound.</summary>
    internal static bool MetadataReadable(Filee.Core.Formats.FileFormat? format) =>
        format?.Category is FormatCategory.Image or FormatCategory.Pdf or FormatCategory.Video || format?.IsSound == true;

    /// <summary>
    /// The pixel size of a picture as it is seen, read from its headers: turned as its EXIF orientation says, and the
    /// largest of an icon's sizes (the one converted). Null when ImageMagick can't read it.
    /// </summary>
    internal static (int Width, int Height)? PictureSize(string path)
    {
        try
        {
            var info = ImageMagick.MagickImageInfo.ReadCollection(path).MaxBy(frame => (long)frame.Width * frame.Height);
            if (info is null)
                return null;
            return info.Orientation is ImageMagick.Orientation.LeftTop or ImageMagick.Orientation.RightTop
                or ImageMagick.Orientation.RightBottom or ImageMagick.Orientation.LeftBottom
                ? ((int)info.Height, (int)info.Width)
                : ((int)info.Width, (int)info.Height);
        }
        catch (Exception ex) when (ex is ImageMagick.MagickException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Opens the interactive crop overlay for the files.</summary>
    public void ShowCropOverlay(IReadOnlyList<string> files, Preset preset, PixelPoint? near = null)
    {
        if (files.Count == 0)
            return;
        _cropOverlay?.Close();
        var store = services.GetRequiredService<UserDataStore>();
        var log = services.GetService<ILogger<CropOverlayViewModel>>();
        var vm = new CropOverlayViewModel(files, preset, loc, store, log);
        var win = new CropOverlayWindow { DataContext = vm };
        PrepareWindow(win);
        win.PositionOnScreen(near);
        win.Closed += (_, _) =>
        {
            if (_cropOverlay == win)
                _cropOverlay = null;
            trimmer.Request();
        };
        _cropOverlay = win;
        win.Show();
        win.Activate();
    }

    /// <summary>Opens the lossless PDF page organiser. The Add-pages action starts with its file picker open.</summary>
    public void ShowPdfPageEditor(IReadOnlyList<string> files, Preset preset, bool addPages = false)
    {
        if (files.Count == 0)
            return;
        _pdfPageEditor?.Close();
        var store = services.GetRequiredService<UserDataStore>();
        var log = services.GetService<ILogger<PdfPageEditorViewModel>>();
        var vm = new PdfPageEditorViewModel(files, preset, loc, store, log);
        var win = new PdfPageEditorWindow { DataContext = vm };
        PrepareWindow(win);
        win.Closed += (_, _) =>
        {
            if (_pdfPageEditor == win)
                _pdfPageEditor = null;
            trimmer.Request();
        };
        if (addPages)
            win.Opened += async (_, _) => await win.PickAndAddAsync();
        _pdfPageEditor = win;
        win.Show();
        win.Activate();
    }

    /// <summary>
    /// "Clean up PDF" (#2091): the PDFs among <paramref name="files"/> with a digital signature made with a certificate,
    /// which cleaning would remove. One that can't be read isn't counted: the conversion says what is wrong with it.
    /// </summary>
    public async Task<IReadOnlyList<string>> SignedPdfsAsync(IReadOnlyList<string> files)
    {
        var log = services.GetService<ILogger<WindowService>>();
        return await Task.Run(() => files.Where(AskedPages.IsPdf).Where(file =>
        {
            try
            {
                return PdfSignatureStamper.HasCertificateSignature(file);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                log?.LogInformation(ex, "Could not look for signatures in {File}", file);
                return false;
            }
        }).ToList());
    }

    /// <summary>"Clean up PDF" on signed PDFs (#2091): true when the user agrees that their signatures are removed.</summary>
    public Task<bool> AskRemoveSignaturesAsync(IReadOnlyList<string> signed) =>
        ShowMessageAsync(null, loc.Format("clean_up_pdf.signed_warning", string.Join(", ", signed.Select(Path.GetFileName))),
            destructive: false, withCancel: true);

    /// <summary>Opens a "Sign PDF" window for each PDF among the files, one after another (#2290).</summary>
    public async Task ShowPdfSignersAsync(IReadOnlyList<string> files, Preset preset)
    {
        foreach (var file in files.Where(file => Path.GetExtension(file).Equals(".pdf", StringComparison.OrdinalIgnoreCase)))
            await ShowPdfSignerAsync(file, preset);
    }

    /// <summary>
    /// Opens the "Sign PDF" window on one PDF. A PDF that needs a password is refused, and one with a certificate
    /// signature opens only after a clear yes, as the signed copy would invalidate that signature.
    /// </summary>
    /// <returns>The window, or null when it was not opened.</returns>
    public async Task<PdfSignWindow?> ShowPdfSignerAsync(string file, Preset preset)
    {
        var name = Path.GetFileName(file);
        SigningCheck check;
        try
        {
            check = await Task.Run(() => PdfSignatureStamper.Check(file));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            services.GetService<ILogger<WindowService>>()?.LogWarning(ex, "Could not open {File} to sign it", file);
            await MessageAsync(null, loc.Format("pdf_sign.unreadable", name));
            return null;
        }
        if (check == SigningCheck.PasswordProtected)
        {
            await MessageAsync(null, loc.Format("pdf_sign.password", name));
            return null;
        }
        if (check == SigningCheck.CertificateSigned
            && !await ShowMessageAsync(null, loc.Format("pdf_sign.certified_warning", name), destructive: false, withCancel: true))
            return null;

        var store = services.GetRequiredService<UserDataStore>();
        var log = services.GetService<ILogger<PdfSignViewModel>>();
        var vm = new PdfSignViewModel(file, preset, loc, store, log);
        var win = new PdfSignWindow { DataContext = vm };
        PrepareWindow(win);
        win.Closed += (_, _) =>
        {
            _pdfSigners.Remove(win);
            trimmer.Request();
        };
        _pdfSigners.Add(win);
        win.Show();
        win.Activate();
        return win;
    }

    /// <summary>Opens the non-destructive XLSX print studio. One workbook owns one window and print plan.</summary>
    public void ShowSpreadsheetPrintStudio(string file)
    {
        SpreadsheetPrintStudioViewModel vm;
        try
        {
            vm = ActivatorUtilities.CreateInstance<SpreadsheetPrintStudioViewModel>(services, file);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            services.GetService<ILogger<WindowService>>()?.LogWarning(ex, "Could not open spreadsheet print studio for {File}", file);
            _ = MessageAsync(null, ex.Message);
            return;
        }
        var window = new SpreadsheetPrintStudioWindow { DataContext = vm };
        window.Closed += (_, _) =>
        {
            _spreadsheetStudios.Remove(window);
            trimmer.Request();
        };
        _spreadsheetStudios.Add(window);
        window.Show();
        window.Activate();
    }

    /// <summary>
    /// Shows (or brings to front) the main window, optionally on a page. Going to the tray closes it
    /// (<see cref="MainWindow.HideToTray"/>): a new one opens where and on the page the last one was. There is never
    /// more than one: a call made while one is being built (a tray click handled meanwhile) goes to that one, and one
    /// that is being released is left to close while a new one opens.
    /// </summary>
    public void ShowMain(string? page = null)
    {
        if (_openingMain)
        {
            _openingMainPage = page ?? _openingMainPage;
            return;
        }
        Motion.Refresh();
        if (_main is { IsReleased: true })
            _main = null; // closing for real (or closed): it can't be shown again
        if (_main is null)
        {
            _openingMain = true;
            _openingMainPage = null;
            try
            {
                _main = CreateMain(page);
            }
            finally
            {
                _openingMain = false;
            }
            page = _openingMainPage ?? page;
        }
        var main = _main;
        // Any other main window still alive goes to the tray (and is released) instead of staying next to this one.
        foreach (var other in _mains.ToArray())
            if (other != main && !other.IsReleased)
                other.HideToTray();
        if (page is not null && main.DataContext is MainWindowViewModel vm)
            vm.Navigate(page);

        if (!main.IsVisible)
            main.Show();
        if (main.WindowState == WindowState.Minimized)
            main.WindowState = WindowState.Normal;
        main.Activate();
        MainShown?.Invoke(this, EventArgs.Empty);
    }

    private MainWindow CreateMain(string? page)
    {
        var model = ActivatorUtilities.CreateInstance<MainWindowViewModel>(services);
        var main = new MainWindow { DataContext = model };
        PrepareWindow(main);
        var store = services.GetService<UserDataStore>();
        // Where it was last time: this run's, else the one settings.json kept from the last run (#586).
        var placement = _mainPlacement ?? MainWindowPlacement.From(store?.Settings.MainWindow);
        placement.ApplyTo(main);
        if (page is null && placement.Page.Length > 0)
            model.Navigate(placement.Page);
        main.Activated += (_, _) => MainActivated?.Invoke(this, EventArgs.Empty);
        main.Closing += (_, _) =>
        {
            // While it is still on screen: the release closes it hidden, when its position may no longer be known.
            if (!main.IsVisible)
                return;
            // Maximized or minimized it keeps the size it had before: on the first close of a run, the one it opened with.
            _mainPlacement = MainWindowPlacement.Of(main, model, _mainPlacement ?? placement);
            store?.SaveMainWindow(_mainPlacement.ToBounds());
        };
        main.Closed += (_, _) =>
        {
            _mains.Remove(main);
            if (_main == main)
                _main = null;
            model.Dispose();
            trimmer.Request();
        };
        _mains.Add(main);
        return main;
    }

    // Every main window that isn't closed yet: normally just _main, plus one that is being released.
    private readonly List<MainWindow> _mains = [];
    private bool _openingMain;
    private string? _openingMainPage;

    /// <summary>Raised whenever <see cref="ShowMain"/> showed the main window (the user opened Filee).</summary>
    public event EventHandler? MainShown;

    /// <summary>Raised whenever the main window becomes the active window (shown, or the user switched to it).</summary>
    public event EventHandler? MainActivated;

    /// <summary>
    /// Shows a version's "What's new" slides, centred on the main window when it is open; a second call replaces the
    /// open window's slides.
    /// </summary>
    public void ShowWhatsNew(Controls.SlideDeck deck)
    {
        _whatsNew?.Close();
        Motion.Refresh();
        var window = new WhatsNewWindow(deck, loc);
        PrepareWindow(window);
        window.Closed += (_, _) =>
        {
            if (_whatsNew == window)
                _whatsNew = null;
            trimmer.Request();
        };
        _whatsNew = window;
        if (_main is { IsVisible: true } main && main.WindowState != WindowState.Minimized)
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            window.Show(main);
        }
        else
            window.Show();
        window.Activate();
    }

    internal WhatsNewWindow? WhatsNew => _whatsNew;

    private PresetGalleryWindow? _gallery;
    private GalleryExportWindow? _galleryExport;

    internal GalleryExportWindow? GalleryExport => _galleryExport;

    /// <summary>
    /// Opens "Export for the gallery" (#1530) with <paramref name="selected"/> ticked; a second call brings the open one
    /// to the front.
    /// </summary>
    public void ShowGalleryExport(Preset? selected)
    {
        if (_galleryExport is not null)
        {
            _galleryExport.Activate();
            return;
        }
        GalleryExportWindow? window = null;
        var vm = new GalleryExportViewModel(services.GetRequiredService<UserDataStore>(), loc, selected,
            async uri =>
            {
                if (window is not null)
                    await window.Launcher.LaunchUriAsync(uri);
            },
            async () =>
            {
                if (window is null)
                    return null;
                var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    SuggestedFileName = "preset.json",
                    DefaultExtension = "json",
                    FileTypeChoices = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }],
                });
                return file?.TryGetLocalPath();
            });
        window = new GalleryExportWindow { DataContext = vm };
        PrepareWindow(window);
        window.Closed += (_, _) =>
        {
            if (_galleryExport == window)
                _galleryExport = null;
            trimmer.Request();
        };
        _galleryExport = window;
        if (_main is { IsVisible: true } main && main.WindowState != WindowState.Minimized)
            window.Show(main);
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            window.Show();
        }
        window.Activate();
    }

    internal PresetGalleryWindow? Gallery => _gallery;

    /// <summary>
    /// Opens the preset gallery (#1530), centred on the main window; a second call brings the open one to the front.
    /// filee.sh is contacted from now until it closes. <paramref name="installed"/> is told after each install.
    /// </summary>
    public void ShowPresetGallery(Action<Filee.Core.Gallery.GalleryInstallResult>? installed = null)
    {
        if (_gallery is not null)
        {
            _gallery.Activate();
            return;
        }
        var client = new PresetGalleryClient();
        PresetGalleryWindow? window = null;
        var vm = new PresetGalleryViewModel(client, services.GetRequiredService<UserDataStore>(), loc, PresetGalleryViewModel.CurrentVersion,
            async uri =>
            {
                if (window is not null)
                    await window.Launcher.LaunchUriAsync(uri);
            },
            installed);
        window = new PresetGalleryWindow { DataContext = vm };
        PrepareWindow(window);
        window.Closed += (_, _) =>
        {
            if (_gallery == window)
                _gallery = null;
            vm.Dispose();
            client.Dispose();
            trimmer.Request();
        };
        _gallery = window;
        if (_main is { IsVisible: true } main && main.WindowState != WindowState.Minimized)
            window.Show(main);
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            window.Show();
        }
        window.Activate();
        _ = vm.LoadAsync();
    }

    /// <summary>Opens the optional-engine choice (first run); a second call brings the open window to front.</summary>
    /// <summary>
    /// Shows the engine choice. With <paramref name="install"/> (packages picked in the installer) the downloads start
    /// right away, and nothing opens when all of them are installed already.
    /// </summary>
    public void ShowEngineSetup(IReadOnlyCollection<string>? install = null)
    {
        if (_engineSetup is not null)
        {
            if (install is not null && _engineSetup.DataContext is EngineSetupViewModel open)
                open.InstallNow(install);
            _engineSetup.Activate();
            return;
        }
        var vm = ActivatorUtilities.CreateInstance<EngineSetupViewModel>(services);
        if (install is not null && !vm.InstallNow(install))
            return;
        _engineSetup = new EngineSetupWindow { DataContext = vm };
        PrepareWindow(_engineSetup);
        _engineSetup.Closed += (_, _) => _engineSetup = null;
        _engineSetup.Show();
    }

    /// <summary>Creates the toast window once; it shows and hides itself with the job list.</summary>
    public void EnsureToast()
    {
        if (_toast is null)
        {
            _toast = new ToastWindow { DataContext = services.GetRequiredService<ConversionService>() };
            PrepareWindow(_toast);
        }
    }

    /// <summary>
    /// Shows the "new version available" card in the bottom-right corner (above a visible toast). <paramref name="later"/>
    /// and <paramref name="skip"/> run when the user presses Later (or the X) and Skip this version.
    /// </summary>
    public void ShowUpdateNotice(string version, Action? later = null, Action? skip = null)
    {
        _updateNotice?.Close();
        var notice = new UpdateNoticeWindow(services.GetRequiredService<UpdateService>(), loc, loc.Format("update.notice_title", version))
        {
            BottomOffset = _toast is { IsVisible: true } toast
                ? (int)Math.Ceiling(toast.Bounds.Height * (toast.Screens.Primary?.Scaling ?? 1))
                : 0,
            LaterChosen = later,
            SkipChosen = skip,
        };
        PrepareWindow(notice);
        notice.Closed += (_, _) =>
        {
            if (_updateNotice == notice)
                _updateNotice = null;
        };
        _updateNotice = notice;
        notice.Show();
    }

    /// <summary>
    /// Starts downloading and installing an update, and opens the progress dialog.
    /// Used by the sidebar, About page, and tray menu (the update notice has its own progress bar).
    /// </summary>
    public async Task StartUpdateAsync(UpdateService updates)
    {
        if (updates.IsBusy)
        {
            ShowUpdateProgress(updates);
            return;
        }

        var update = updates.UpdateAsync();
        ShowUpdateProgress(updates);
        await update;
    }

    /// <summary>
    /// Shows the update download progress dialog with a progress bar: a card over the main window while it is up, a window
    /// of its own when it is hidden (in the tray) or minimized.
    /// </summary>
    public void ShowUpdateProgress(UpdateService updates)
    {
        if (!updates.IsBusy && updates.Step == UpdateStep.Idle)
            return;

        if (_main is { IsVisible: true } main && main.WindowState != WindowState.Minimized)
        {
            _updateNotice?.Close();
            _updateProgress?.Close();
            main.ShowUpdateCard(updates, loc);
            // Opened from the tray menu, the window can be behind other programs: bring it up so the card is seen.
            main.Activate();
            return;
        }

        if (_updateProgress is not null)
        {
            _updateProgress.Activate();
            return;
        }

        _updateNotice?.Close();
        _main?.HideUpdateCard();
        var dialog = new UpdateProgressWindow(updates, loc)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = true,
        };
        dialog.Show();

        dialog.Closed += (_, _) =>
        {
            if (_updateProgress == dialog)
                _updateProgress = null;
        };
        _updateProgress = dialog;
        dialog.Activate();
    }

    /// <summary>
    /// Says that engines the user downloaded have a newer version. "Update" queues them (one after another) and opens
    /// Settings → Engines to show the progress.
    /// </summary>
    public void ShowEngineUpdateNotice(IReadOnlyList<EnginePackageState> outdated)
    {
        _engineNotice?.Close();
        var downloads = services.GetRequiredService<EngineDownloadService>();
        var caption = string.Join(" · ", outdated.Select(p => $"{p.Name.Split(" (")[0]} {p.Version}"));
        var notice = new EngineUpdateNoticeWindow(caption, () =>
        {
            foreach (var package in outdated)
                _ = downloads.InstallAsync(package);
            ShowMain("engines");
        })
        {
            BottomOffset = _updateNotice is { IsVisible: true } update
                ? (int)Math.Ceiling(update.Bounds.Height * (update.Screens.Primary?.Scaling ?? 1))
                : 0,
        };
        PrepareWindow(notice);
        notice.Closed += (_, _) =>
        {
            if (_engineNotice == notice)
                _engineNotice = null;
        };
        _engineNotice = notice;
        notice.Show();
    }

    /// <summary>Shows the one-time "Is Filee helping you?" card in the bottom-right corner.</summary>
    public void ShowFeedbackNotice()
    {
        if (_feedbackNotice is not null)
            return;
        _feedbackNotice = new FeedbackNoticeWindow();
        PrepareWindow(_feedbackNotice);
        _feedbackNotice.Closed += (_, _) => _feedbackNotice = null;
        _feedbackNotice.Show();
    }

    /// <summary>Shows the "Filee is running as administrator" card in the bottom-right corner (once per run).</summary>
    public void ShowElevationNotice()
    {
        if (_elevationNoticeShown)
            return;
        _elevationNoticeShown = true;
        var elevation = new ElevationNoticeWindow(services.GetRequiredService<ElevationService>());
        PrepareWindow(elevation);
        elevation.Show();
    }

    private bool _elevationNoticeShown;

    /// <summary>
    /// Shows the "Filee can't convert .ncm files yet" card with "Request this format", replacing an earlier one.
    /// </summary>
    public void ShowFormatRequestNotice(IReadOnlyList<string> extensions)
    {
        _formatRequestNotice?.Close();
        var notice = new FormatRequestNoticeWindow(extensions, loc.Format("format_request.notice_title", FormatRequest.Label(extensions)));
        PrepareWindow(notice);
        notice.Closed += (_, _) =>
        {
            if (_formatRequestNotice == notice)
                _formatRequestNotice = null;
        };
        _formatRequestNotice = notice;
        notice.Show();
    }

    /// <summary>Opens the preset popup. Returns true when the user saved (the preset object was updated).</summary>
    public async Task<bool> EditPresetAsync(Preset preset, Window? owner, bool folderInput = false)
    {
        // A group converts nothing: it gets its own editor (name and the presets it fans out).
        if (preset.IsGroup)
            return await EditGroupAsync(preset, owner, folderInput: folderInput);
        var dialog = new PresetEditorWindow
        {
            DataContext = new PresetEditorViewModel(preset, loc, services.GetRequiredService<UserDataStore>().Settings.TurnedOffFieldSet(), folderInput),
            Topmost = owner?.Topmost ?? false,
        };
        PrepareWindow(dialog);
        owner ??= _main ?? MainWindowOrNull();
        if (owner is null || !owner.IsVisible)
        {
            // No visible owner (e.g. the donut was opened from the tray): show as a normal window.
            var closed = new TaskCompletionSource();
            dialog.Closed += (_, _) => closed.TrySetResult();
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.Show();
            await closed.Task;
            return dialog.Saved;
        }
        return await dialog.ShowDialog<bool>(owner);
    }

    /// <summary>
    /// Opens the group editor. Returns true when the user saved (the group was updated) or deleted it (it was removed
    /// from the presets and every donut). <paramref name="isNew"/>: not in the store yet, so it can't be deleted.
    /// </summary>
    public async Task<bool> EditGroupAsync(Preset group, Window? owner, bool isNew = false, bool folderInput = false)
    {
        owner ??= _main ?? MainWindowOrNull();
        var visibleOwner = owner is { IsVisible: true } ? owner : null;
        var dialog = new GroupEditorWindow
        {
            DataContext = new GroupEditorViewModel(group, services.GetRequiredService<UserDataStore>(), loc, isNew, folderInput),
            Topmost = owner?.Topmost ?? false,
            Confirm = (editor, message) => ConfirmAsync(editor, message, destructive: true),
        };
        PrepareWindow(dialog);
        if (visibleOwner is null)
        {
            var closed = new TaskCompletionSource();
            dialog.Closed += (_, _) => closed.TrySetResult();
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.Show();
            await closed.Task;
            return dialog.Changed;
        }
        return await dialog.ShowDialog<bool>(visibleOwner);
    }

    /// <summary>
    /// "Add model…" of the Upscale window and the preset editor (#1869): picks a .param file (its .bin beside it), asks
    /// once how many times the model upscales, and adds it. Null when cancelled or refused, after saying why.
    /// </summary>
    public async Task<Filee.Engines.Upscale.UpscaleModel?> AddUpscaleModelAsync(Window owner)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = loc["upscale.add_model_title"],
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("NCNN (.param)") { Patterns = ["*.param"] }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path)
            return null;
        if (await AskModelScaleAsync(owner, Path.GetFileNameWithoutExtension(path)) is not { } scale)
            return null;
        try
        {
            return await Task.Run(() => Filee.Engines.Upscale.UpscaleModels.AddCustom(path, scale));
        }
        catch (ConversionRefusedException e)
        {
            await MessageAsync(owner, loc.Format(e.ErrorKey, e.Detail ?? ""));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await MessageAsync(owner, e.Message);
        }
        return null;
    }

    /// <summary>Asks how many times a custom model upscales: 2, 3 or 4, or null when cancelled.</summary>
    private async Task<int?> AskModelScaleAsync(Window owner, string name)
    {
        var dialog = new Window
        {
            Title = loc["app.name"],
            Width = 400,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        PrepareWindow(dialog);
        Motion.Track(dialog);
        int? answer = null;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = loc["common.cancel"], IsCancel = true };
        cancel.Click += (_, _) => dialog.Close();
        buttons.Children.Add(cancel);
        foreach (var scale in new[] { 2, 3, 4 })
        {
            var button = new Button { Content = $"{scale}×", IsDefault = scale == 4 };
            if (scale == 4)
                button.Classes.Add("accent");
            button.Click += (_, _) => { answer = scale; dialog.Close(); };
            buttons.Children.Add(button);
        }
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(22),
            Spacing = 18,
            Children = { new TextBlock { Text = loc.Format("upscale.add_model_scale", name), TextWrapping = TextWrapping.Wrap }, buttons },
        };
        UiZoom.Track(dialog);
        await dialog.ShowDialog(owner);
        return answer;
    }

    /// <summary>Simple yes/no confirmation.</summary>
    public Task<bool> ConfirmAsync(Window owner, string message, bool destructive = false) =>
        ShowMessageAsync(owner, message, destructive, withCancel: true);

    /// <summary>
    /// The "Run a program" confirmation: shows the full command a preset will run in a scrolling box, with its own
    /// title and buttons outside the box, and asks once (issue #966). True when the user approves.
    /// </summary>
    public Task<bool> ConfirmProgramAsync(Window? owner, string message) =>
        ShowProgramMessageAsync(owner, message);

    /// <summary>A message with only an OK button. Without a visible owner it shows on its own, centred on the screen.</summary>
    public Task MessageAsync(Window? owner, string message) => ShowMessageAsync(owner, message, destructive: false, withCancel: false);

    /// <summary>
    /// The in-app update failed: say so (that it wasn't Filee's, when the check refused it), then open the website to
    /// download the new version there.
    /// </summary>
    public async Task ShowUpdateFailedAsync()
    {
        _updateNotice?.Close();
        _updateProgress?.Close();
        _main?.HideUpdateCard();
        var updates = services.GetRequiredService<UpdateService>();
        var message = updates.LastError is UpdateVerificationException ? "update.unverified_alert" : "update.failed_alert";
        await MessageAsync(_main is { IsVisible: true } main ? main : null, loc[message]);
        updates.OpenDownloadPage();
    }

    /// <summary>
    /// The last run's in-app update (Linux) failed while installing and the installer put the old version back: say so,
    /// with the log that has the details, then open the website to download the new version there.
    /// </summary>
    public async Task ShowUpdateRolledBackAsync(string? logPath)
    {
        _updateNotice?.Close();
        var message = loc["update.rolled_back_alert"];
        if (!string.IsNullOrWhiteSpace(logPath))
            message += "\n\n" + loc.Format("update.rolled_back_log", logPath);
        await MessageAsync(_main is { IsVisible: true } main ? main : null, message);
        services.GetRequiredService<UpdateService>().OpenDownloadPage();
    }

    private async Task<bool> ShowMessageAsync(Window? owner, string message, bool destructive, bool withCancel)
    {
        var dialog = new Window
        {
            Title = loc["app.name"],
            Width = 400,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        PrepareWindow(dialog);
        Motion.Track(dialog);
        var yes = new Button { Content = destructive ? loc["common.delete"] : loc["common.ok"], IsDefault = true };
        yes.Classes.Add("accent");
        var no = new Button { Content = loc["common.cancel"], IsCancel = true };
        var answer = false;
        yes.Click += (_, _) => { answer = true; dialog.Close(true); };
        no.Click += (_, _) => dialog.Close(false);
        no.IsVisible = withCancel;
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(22),
            Spacing = 18,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { no, yes },
                },
            },
        };
        UiZoom.Track(dialog);
        if (owner is { IsVisible: true })
            return await dialog.ShowDialog<bool>(owner);

        // From the tray or the bottom-right notice there is no window to sit on: a normal window on top instead.
        var closed = new TaskCompletionSource();
        dialog.Closed += (_, _) => closed.TrySetResult();
        dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dialog.ShowInTaskbar = true;
        dialog.Topmost = true;
        dialog.Show();
        dialog.Activate();
        await closed.Task;
        return answer;
    }

    /// <summary>The program confirmation: the command is in its own scrolling box so a long template never pushes the
    /// buttons off screen, and its wording stays fully readable (issue #966 review).</summary>
    private async Task<bool> ShowProgramMessageAsync(Window? owner, string message)
    {
        var dialog = new Window
        {
            Title = loc["confirm.program_title"],
            Width = 560,
            MaxHeight = 620,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        PrepareWindow(dialog);
        Motion.Track(dialog);
        var yes = new Button { Content = loc["confirm.program_ok"], IsDefault = true };
        yes.Classes.Add("accent");
        var no = new Button { Content = loc["confirm.program_cancel"], IsCancel = true };
        var answer = false;
        yes.Click += (_, _) => { answer = true; dialog.Close(true); };
        no.Click += (_, _) => dialog.Close(false);
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(22),
            Spacing = 18,
            Children =
            {
                new TextBlock { Text = loc["confirm.program_title"], Classes = { "h2" } },
                new ScrollViewer
                {
                    MaxHeight = 320,
                    HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                    Content = new Avalonia.Controls.TextBox
                    {
                        Text = message,
                        IsReadOnly = true,
                        TextWrapping = TextWrapping.Wrap,
                        AcceptsReturn = true,
                    },
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { no, yes },
                },
            },
        };
        UiZoom.Track(dialog);
        if (owner is { IsVisible: true })
            return await dialog.ShowDialog<bool>(owner);

        var closed = new TaskCompletionSource();
        dialog.Closed += (_, _) => closed.TrySetResult();
        dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dialog.ShowInTaskbar = true;
        dialog.Topmost = true;
        dialog.Show();
        dialog.Activate();
        await closed.Task;
        return answer;
    }

    private static Window? MainWindowOrNull() =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    /// <summary>
    /// Where the main window was and which page it showed, for the next one. The page stays within this run; the rest is
    /// also kept in settings.json for the next start (<see cref="AppSettings.MainWindow"/>).
    /// </summary>
    internal sealed record MainWindowPlacement(WindowPlacement Bounds, string Page)
    {
        public PixelPoint? Position => Bounds.Position;
        public Size? Size => Bounds.Size;
        public bool Maximized => Bounds.Maximized;

        /// <summary>Room left between the window and the edges of its screen's working area.</summary>
        internal const double Margin = WindowPlacement.Margin;

        /// <summary>The title bar and borders around the content, which the size (the content's) doesn't count.</summary>
        internal const double Frame = WindowPlacement.Frame;

        /// <summary>The window's placement. Maximized or minimized, it keeps the position and size it had before.</summary>
        public static MainWindowPlacement Of(MainWindow window, MainWindowViewModel vm, MainWindowPlacement? last) =>
            new(WindowPlacement.Of(window.WindowState, window.PlaceToRemember,
                window.RestPlace?.ClientSize ?? (window.WidthOwed is { } width ? window.ClientSize.WithWidth(width) : window.ClientSize),
                last?.Bounds), vm.SelectedItem.Key);

        /// <summary>The placement settings.json kept, without a page; nothing (the designed size) when it kept none.</summary>
        public static MainWindowPlacement From(WindowBounds? bounds) => new(WindowPlacement.From(bounds), "");

        public WindowBounds ToBounds() => Bounds.ToBounds();

        public void ApplyTo(MainWindow window) => Bounds.ApplyTo(window);

        internal static (Size Size, Size Min, PixelPoint? Position) Fit(PixelRect area, double scaling, PixelPoint? position, Size size, Size min) =>
            WindowPlacement.Fit(area, scaling, position, size, min);
    }
}
