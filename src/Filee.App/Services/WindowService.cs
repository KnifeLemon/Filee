// Opens windows and dialogs: the main (settings) window, the preset popup, confirmations and toasts.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Ai;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Core.Shrink;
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
    private FormatRequestNoticeWindow? _formatRequestNotice;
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
            await MessageAsync(null, loc["connect.no_network_message"] ?? "Could not start Juanvert Connect. Please ensure this device is connected to a local Wi-Fi or Ethernet network.");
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
    private HideWindow? _hideWindow;
    private AnnotateWindow? _annotateWindow;
    private BackgroundWindow? _backgroundWindow;
    private RawDevelopWindow? _rawDevelopWindow;
    private ImageEditWindow? _imageEdit;

    internal HideWindow? HideWindow => _hideWindow;
    internal AnnotateWindow? AnnotateWindow => _annotateWindow;
    internal BackgroundWindow? BackgroundWindow => _backgroundWindow;

    /// <summary>The "Develop RAW" window, while open: what the tests drive.</summary>
    internal RawDevelopWindow? RawDevelopWindow => _rawDevelopWindow;
    internal ImageEditWindow? ImageEdit => _imageEdit;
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
    /// layout is chosen too, and written into <paramref name="preset"/>. Closing or cancelling starts no conversion.
    /// <paramref name="keepOrder"/>: the files start in the order given (see <see cref="MergeOrderViewModel"/>).
    /// </summary>
    public async Task<IReadOnlyList<string>?> ChooseMergeOrderAsync(IReadOnlyList<string> files, Preset? preset = null, bool keepOrder = false)
    {
        _mergeOrder?.Close();
        var images = preset is { JoinsImages: true };
        var vm = new MergeOrderViewModel(files, images ? preset!.Image : null, keepOrder, loc);
        var dialog = new MergeOrderWindow { DataContext = vm };
        if (preset is not null)
            dialog.StartMerge.Content = loc.DisplayName(preset);
        if (images)
        {
            // Room for the layout below the list.
            dialog.Height = 690;
            dialog.MinHeight = 590;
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
        vm.Dispose();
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

    private RmbgDownloadWindow? _rmbgDownload;

    internal RmbgDownloadWindow? RmbgDownload => _rmbgDownload;

    /// <summary>
    /// Makes sure the RMBG-1.4 model behind "Remove background with AI" is on this computer (Juanvert
    /// Fase 3): true at once when it already is, else the download window explains the one-time 168 MB
    /// download and only the user's press on its button starts it. False when the user cancels, closes
    /// the window or the download fails; the caller then starts nothing.
    /// </summary>
    public async Task<bool> EnsureRmbgModelAsync()
    {
        if (RmbgModel.IsDownloaded)
            return true;
        _rmbgDownload?.Close();
        var dialog = new RmbgDownloadWindow { DataContext = new RmbgDownloadViewModel(loc) };
        PrepareWindow(dialog);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Closed += (_, _) =>
        {
            if (_rmbgDownload == dialog) _rmbgDownload = null;
            closed.TrySetResult();
        };
        _rmbgDownload = dialog;
        dialog.Show();
        dialog.Activate();
        await closed.Task;
        return dialog.Result && RmbgModel.IsDownloaded;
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
            Title = "Juanvert",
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
            if (string.IsNullOrEmpty(startFolder) || (preset.IsCopyToFolder && !Directory.Exists(startFolder)))
                startFolder = platform.DownloadsFolder;
            var start = await storage.TryGetFolderFromPathAsync(startFolder);
            if (oneResult)
            {
                var extension = AskedLocation.Extension(preset, sources[0]);
                var file = await storage.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
                {
                    Title = loc["ask.save_title"],
                    SuggestedStartLocation = start,
                    SuggestedFileName = AskedLocation.SuggestedName(preset,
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
    /// Opens the window of a tool preset (crop, edit pictures, pixelate / blur, the spreadsheet print studio:
    /// one per workbook, the PDF page editor) on the files. A tool this version doesn't know opens nothing.
    /// </summary>
    public void ShowTool(IReadOnlyList<string> files, Preset preset, PixelPoint? near = null)
    {
        if (preset.IsCleanTool)
            ShowCleanWindow(files, preset, near);
        else if (preset.IsHideTool)
            ShowHideWindow(files, preset, near);
        else if (preset.IsAnnotateTool)
            ShowAnnotateWindow(files, preset);
        else if (preset.IsBackgroundTool)
            ShowBackgroundWindow(files, preset);
        else if (preset.IsImageEditTool)
            ShowImageEditWindow(files, preset);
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
        // Clean is manual only (Fase 1): no text recognizer runs here any more.
        var clean = new CleanContext(sizes,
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
    /// shown in the toast.
    /// </summary>
    public void ShowAnnotateWindow(IReadOnlyList<string> files, Preset preset) => OpenAnnotateWindow(files, preset);

    private AnnotateViewModel? OpenAnnotateWindow(IReadOnlyList<string> files, Preset preset)
    {
        var pictures = files.Where(f => FormatRegistry.Detect(f) is { } format && HideService.CanOpen(format.Id)).ToList();
        if (pictures.Count == 0)
            return null;
        _annotateWindow?.Close();
        var conversions = services.GetRequiredService<ConversionService>();
        var planner = services.GetRequiredService<ConverterCatalog>().CreatePlanner();
        var vm = new AnnotateViewModel(pictures, preset, loc, services.GetRequiredService<UserDataStore>(),
            path => AnnotateTool.TargetFor(FormatRegistry.Detect(path)?.Id ?? "", planner),
            (path, conversion) => conversions.Start([path], conversion),
            services.GetService<ILogger<AnnotateViewModel>>());
        var win = new AnnotateWindow { DataContext = vm };
        PrepareWindow(win);
        win.Closed += (_, _) =>
        {
            if (_annotateWindow == win)
                _annotateWindow = null;
            trimmer.Request();
        };
        _annotateWindow = win;
        win.Show();
        win.Activate();
        return vm;
    }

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
    /// Juanvert shows no "What's new" slides: they are Filee upstream release notes. Kept as a no-op so any
    /// remaining caller (WhatsNewService) can never open them.
    /// </summary>
    public void ShowWhatsNew(Controls.SlideDeck deck)
    {
    }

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
    /// Juanvert has no preset gallery: it fetched shared presets from filee.sh (upstream). Kept as a no-op so the
    /// Presets page button can never contact filee.sh; removing that button belongs with the Presets page itself.
    /// </summary>
    public void ShowPresetGallery(Action<Filee.Core.Gallery.GalleryInstallResult>? installed = null) => _gallery?.Close();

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
    /// Juanvert shows no update card: the fork must never offer a Filee upstream release (see
    /// UpdateService.UpdatesEnabled). Kept as a no-op so no caller can reopen it.
    /// </summary>
    public void ShowUpdateNotice(string version, Action? later = null, Action? skip = null) => _updateNotice?.Close();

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

    /// <summary>Shows the update download progress dialog with a progress bar.</summary>
    public void ShowUpdateProgress(UpdateService updates)
    {
        if (!updates.IsBusy && updates.Step == UpdateStep.Idle)
            return;

        if (_updateProgress is not null)
        {
            _updateProgress.Activate();
            return;
        }

        _updateNotice?.Close();
        var dialog = new UpdateProgressWindow(updates, loc);
        if (_main is { IsVisible: true } main && main.WindowState != WindowState.Minimized)
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            dialog.Show(main);
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.ShowInTaskbar = true;
            dialog.Show();
        }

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

    /// <summary>Juanvert shows no star/feedback card. Kept as a no-op so no caller can reopen it.</summary>
    public void ShowFeedbackNotice()
    {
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
    /// Juanvert shows no "Request this format" card: it sent the user to the upstream GitHub form. Kept as a
    /// no-op so the donut closing on unknown files stays silent.
    /// </summary>
    public void ShowFormatRequestNotice(IReadOnlyList<string> extensions) => _formatRequestNotice?.Close();

    /// <summary>Opens the preset popup. Returns true when the user saved (the preset object was updated).</summary>
    public async Task<bool> EditPresetAsync(Preset preset, Window? owner)
    {
        // A group converts nothing: it gets its own editor (name and the presets it fans out).
        if (preset.IsGroup)
            return await EditGroupAsync(preset, owner);
        var dialog = new PresetEditorWindow
        {
            DataContext = new PresetEditorViewModel(preset, loc, services.GetRequiredService<UserDataStore>().Settings.TurnedOffFieldSet()),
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
    public async Task<bool> EditGroupAsync(Preset group, Window? owner, bool isNew = false)
    {
        owner ??= _main ?? MainWindowOrNull();
        var visibleOwner = owner is { IsVisible: true } ? owner : null;
        var dialog = new GroupEditorWindow
        {
            DataContext = new GroupEditorViewModel(group, services.GetRequiredService<UserDataStore>(), loc, isNew),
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

    /// <summary>Simple yes/no confirmation.</summary>
    public Task<bool> ConfirmAsync(Window owner, string message, bool destructive = false) =>
        ShowMessageAsync(owner, message, destructive, withCancel: true);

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
