// Keeps the floating Shelf panel, its persistence, placement and actions. Holds references, never copies or deletes.

using Avalonia;
using Avalonia.Threading;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Conversion;
using Filee.Core.Files;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Settings;
using Filee.Core.Web;
using Filee.Platform.MacOS;
using Microsoft.Extensions.Logging;

namespace Filee.App.Services;

public sealed class ShelfService : IDisposable
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(5);

    private readonly UserDataStore _store;
    private readonly ILocalizer _loc;
    private readonly IPlatformServices _platform;
    private readonly WebDownloader _downloader;
    private readonly ILogger<ShelfService> _log;

    private ShelfWindow? _window;
    private DispatcherTimer? _refreshTimer;
    private bool _subscribed;

    public Shelf Shelf { get; } = new();
    public ShelfViewModel ViewModel { get; }
    internal ShelfWindow? Window => _window;

    public ShelfService(UserDataStore store, ILocalizer loc, IPlatformServices platform,
        WebDownloader downloader, ILogger<ShelfService> log)
    {
        _store = store;
        _loc = loc;
        _platform = platform;
        _downloader = downloader;
        _log = log;
        ViewModel = new ShelfViewModel(this, store, loc);
    }

    public ShelfService() : this(
        AppHost.Get<UserDataStore>(), AppHost.Get<ILocalizer>(), AppHost.Get<IPlatformServices>(),
        AppHost.Get<WebDownloader>(), AppHost.Get<ILogger<ShelfService>>())
    {
    }

    /// <summary>Reads shelf.json after the settings have loaded and starts saving every change.</summary>
    public void Load()
    {
        if (!_subscribed)
        {
            _subscribed = true;
            Shelf.Changed += OnShelfChanged;
            _loc.LanguageChanged += (_, _) => Dispatcher.UIThread.Post(() => ViewModel.RefreshStrings());
            _store.SettingsChanged += (_, _) => Dispatcher.UIThread.Post(() => ViewModel.RefreshStrings());
        }
        Shelf.Apply(_store.LoadShelf());
        Shelf.Refresh(Exists, _platform.ResolveBookmark);
        ViewModel.RefreshRows();
    }

    /// <summary>Shows the panel without taking focus, either where it was left or beside the pointer.</summary>
    public void Show(PixelPoint? near = null)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var window = EnsureWindow();
            ViewModel.RefreshRows();
            Refresh();
            ShelfPlacement.Apply(window, _store.Settings.ShelfWindow);
            if (near is { } pointer)
                window.Position = ShelfPlacement.Beside(pointer, window);
            window.Topmost = _store.Settings.ShelfPinned;
            if (!window.IsVisible)
                window.Show();
            if (window.TryGetPlatformHandle()?.Handle is { } handle)
            {
                _platform.RaiseTopmost(handle);
                // On macOS a non-activating window needs file drag types registered before Finder drops reach it.
                if (OperatingSystem.IsMacOS() && _platform is MacOSPlatformServices mac)
                    mac.AcceptFileDrags(handle);
            }
            StartRefresh();
            ViewModel.LoadThumbnails(WindowVisibleRows(window));
        });
    }

    /// <summary>Hides the panel, remembering its place and size. The Shelf's list stays as it is.</summary>
    public void Hide()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_window is not { } window)
                return;
            StopRefresh();
            _store.Settings.ShelfWindow = ShelfPlacement.Capture(window);
            _store.SaveQuietly();
            window.Hide();
        });
    }

    public void TogglePin()
    {
        _store.Settings.ShelfPinned = !_store.Settings.ShelfPinned;
        _store.SaveQuietly();
        if (_window is { } window)
            window.Topmost = _store.Settings.ShelfPinned;
        ViewModel.IsPinned = _store.Settings.ShelfPinned;
    }

    /// <summary>Adds files from the donut or a drop, saving browser files first as the download folder says.</summary>
    public Task AddAsync(IReadOnlyList<string> paths, PixelPoint? near = null, WebDrop? web = null)
    {
        var webDrop = web;
        return Task.Run(async () =>
        {
            var saved = paths;
            try
            {
                if (webDrop is not null)
                    saved = await SaveBrowserFilesAsync(webDrop).ConfigureAwait(false);
                else
                    saved = _platform.ResolveShortcuts(paths);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log.LogWarning(ex, "Could not save or resolve the files added to the Shelf");
                saved = [];
            }
            finally
            {
                webDrop?.Dispose();
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (saved.Count > 0)
                    Shelf.Add(saved, _platform.CreateBookmark, Exists);
                Show(near);
            });
        });
    }

    /// <summary>Saves a browser drop into the configured downloads folder before parking its references on the Shelf.</summary>
    private async Task<IReadOnlyList<string>> SaveBrowserFilesAsync(WebDrop web)
    {
        var options = _store.Settings.BrowserDrops;
        var folder = string.IsNullOrWhiteSpace(options.Folder) ? _platform.DownloadsFolder : options.Folder;
        var fetcher = web.CreateFetcher(new WebDropOptions(folder, SaveOnlyConverted: false, options.AllowLocalNetwork), _downloader);
        var saved = new List<string>();
        foreach (var placeholder in web.Placeholders)
            saved.Add(await fetcher.FetchAsync(placeholder, new Progress<TransferProgress>(_ => { }), CancellationToken.None).ConfigureAwait(false));
        return saved;
    }

    public bool Remove(Guid id) => Shelf.Remove(id);
    public int Remove(IEnumerable<Guid> ids) => Shelf.Remove(ids);
    public bool Clear() => Shelf.Clear();
    public bool Undo() => Shelf.Undo();

    /// <summary>Refresh availability (and follow moved macOS bookmarks), on show and periodically while visible.</summary>
    public void Refresh()
    {
        if (Shelf.Refresh(Exists, _platform.ResolveBookmark))
            ViewModel.RefreshRows();
        else
            ViewModel.RefreshStrings();
    }

    /// <summary>Opens the donut on the shelf's available files, as dragging them out with the gesture modifier held does.</summary>
    public void OpenDonutFor(IEnumerable<ShelfItem> items)
    {
        var paths = items.Where(item => !item.Missing).Select(item => item.Path).ToList();
        if (paths.Count == 0)
            return;
        int x, y;
        if (_platform.CursorPosition() is { } cursor)
            (x, y) = cursor;
        else if (_window is { } window)
            (x, y) = (window.Position.X + 80, window.Position.Y + 40);
        else
            (x, y) = (400, 300);
        _platform.RememberFrontApp();
        AppHost.Get<RadialController>().ShowForFiles(x, y, paths);
    }

    /// <summary>The paths a row drag should offer: available, existing and in the Shelf's order, once each.</summary>
    public static IReadOnlyList<string> DragPaths(IEnumerable<ShelfItem> items) =>
        items.Where(item => !item.Missing)
            .Select(item => item.Path)
            .Distinct(FileSystemPaths.Comparer)
            .Where(path => Exists(path))
            .ToList();

    public static bool HasDragModifier(Avalonia.Input.KeyModifiers keys, AppSettings settings)
    {
        if (settings.Triggers.FirstOrDefault(g => g.Enabled && g.Kind == TriggerKind.Drag) is not { } drag
            || drag.Modifiers == ModifierKeys.None)
            return false;
        var held = ModifierKeys.None;
        if (keys.HasFlag(Avalonia.Input.KeyModifiers.Control)) held |= ModifierKeys.Ctrl;
        if (keys.HasFlag(Avalonia.Input.KeyModifiers.Alt)) held |= ModifierKeys.Alt;
        if (keys.HasFlag(Avalonia.Input.KeyModifiers.Shift)) held |= ModifierKeys.Shift;
        if (keys.HasFlag(Avalonia.Input.KeyModifiers.Meta)) held |= ModifierKeys.Meta;
        return (held & drag.Modifiers) == drag.Modifiers;
    }

    private void OnShelfChanged(object? sender, ShelfChange change)
    {
        try { _store.SaveShelf(Shelf.ToState()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "Could not save shelf.json");
        }
        if (Dispatcher.UIThread.CheckAccess())
            AfterChange(change);
        else
            Dispatcher.UIThread.Post(() => AfterChange(change));
    }

    private void AfterChange(ShelfChange change)
    {
        ViewModel.RefreshRows();
        // Hides when the last row is removed or cleared; Show Shelf can still open the empty panel on purpose.
        if (Shelf.Count == 0 && change.Kind is ShelfChangeKind.Remove or ShelfChangeKind.Clear)
            Hide();
        if (_window is { IsVisible: true } window)
            ViewModel.LoadThumbnails(WindowVisibleRows(window));
    }

    private ShelfWindow EnsureWindow()
    {
        if (_window is not null)
            return _window;
        var window = new ShelfWindow { DataContext = ViewModel };
        void RestoreNative() => _platform.RestoreWindow(window.TryGetPlatformHandle()?.Handle ?? 0);
        window.Closing += (_, _) => RestoreNative();
        window.PropertyChanged += (_, change) =>
        {
            if (change.Property == ShelfWindow.IsVisibleProperty)
            {
                if (!change.GetNewValue<bool>())
                {
                    RestoreNative();
                    StopRefresh();
                }
                else
                    StartRefresh();
            }
        };
        // Native Wayland destroys hidden surfaces, so the next Show creates a fresh window.
        if (Filee.Platform.Linux.WaylandSupport.NativeWaylandRequested)
            window.Closed += (_, _) => { if (ReferenceEquals(_window, window)) _window = null; };
        window.Screens.Changed += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            ShelfPlacement.FitOnScreens(window);
            _store.Settings.ShelfWindow = ShelfPlacement.Capture(window);
            _store.SaveQuietly();
        });
        window.ScalingChanged += (_, _) => Dispatcher.UIThread.Post(() => ShelfPlacement.FitOnScreens(window));
        window.PositionChanged += (_, _) => RememberPlacement(window);
        window.SizeChanged += (_, _) => RememberPlacement(window);
        _window = window;
        return window;
    }

    private void RememberPlacement(ShelfWindow window)
    {
        if (!window.IsVisible)
            return;
        _store.Settings.ShelfWindow = ShelfPlacement.Capture(window);
        _store.SaveQuietly();
    }

    private void StartRefresh()
    {
        if (_refreshTimer is not null)
            return;
        _refreshTimer = new DispatcherTimer { Interval = RefreshInterval };
        _refreshTimer.Tick += (_, _) => Refresh();
        _refreshTimer.Start();
    }

    private void StopRefresh()
    {
        _refreshTimer?.Stop();
        _refreshTimer = null;
    }

    internal static IReadOnlyList<ShelfRowViewModel> WindowVisibleRows(ShelfWindow window) =>
        window.VisibleRows().ToList();

    private static bool Exists(string path)
    {
        try { return File.Exists(path) || Directory.Exists(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        StopRefresh();
        ViewModel.Dispose();
    }
}
