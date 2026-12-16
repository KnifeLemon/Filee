using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Filee.App.Controls;
using Filee.App.Services;
using Filee.App.ViewModels;

namespace Filee.App.Views;

/// <summary>
/// The "Cut a clip" window: placement, keys (Space plays, C cuts at the playhead, Delete cuts a piece out or puts it
/// back, Ctrl+Z / Ctrl+Y undo and redo, M the magnet, Z zooms the timeline in on the clip, S / E pick the start or end handle, P the playhead, the arrow keys
/// move it by 0.1 s, with Shift by 1 s, Enter saves, Esc stops playing or closes), the timeline's drags and moving,
/// sizing and maximizing the frameless window.
/// </summary>
public partial class ClipWindow : Window
{
    /// <summary>How far the arrow keys move a handle, in seconds; with Shift <see cref="LargeStep"/>.</summary>
    public const double SmallStep = 0.1, LargeStep = 1;

    private ClipWindowViewModel? _vm;

    /// <summary>The focus came from the keyboard (Tab, arrows), not from a click.</summary>
    private bool _focusByKeyboard;

    public ClipWindow()
    {
        InitializeComponent();
        Motion.Track(this);
        DataContextChanged += OnDataContextChanged;
        AddHandler(GotFocusEvent, (_, e) => _focusByKeyboard = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional,
            RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnKeyDownFirst, RoutingStrategies.Tunnel);
        // Space and Enter are the window's own (play, save), so a button that was clicked can't be pressed by them
        // later; their key-up must not press it either. A button reached with Tab is pressed by them as usual.
        AddHandler(KeyUpEvent, (_, e) =>
        {
            // The export card's controls get their key-ups: a choice clicked and then given Space mustn't stay pressed.
            if (e.Key is Key.Space or Key.Enter && !ControlTakes(e) && _vm is not { IsExporting: true })
                e.Handled = true;
        }, RoutingStrategies.Tunnel);
        ResizeGrip.PointerPressed += OnGripPressed;
        // The marked frames' list and music list close on a press anywhere else, which still does what it does.
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (_vm is { IsTrayOpen: true } vm && e.Source is Visual source
                && !source.GetSelfAndVisualAncestors().Any(v => v == MarkedFramesList || v == MarkedFramesButton))
            {
                _focusByKeyboard = false; // a click: Space and Enter go back to playing and saving
                vm.IsTrayOpen = false;
            }
            if (_vm is { IsMusicListOpen: true } musicVm && e.Source is Visual musicSource
                && !musicSource.GetSelfAndVisualAncestors().Any(v => v == MusicList || v == MusicButton))
            {
                _focusByKeyboard = false;
                musicVm.IsMusicListOpen = false;
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    internal ClipTimeline ClipTimeline => Timeline;
    internal ClipSequence ClipSequence => Sequence;

    /// <summary>Music: picks one or more songs when A2 is empty, or opens the playlist card when songs are already there.</summary>
    private async void OnMusicClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is not { } vm)
            return;
        if (vm.HasMusic)
        {
            vm.ToggleMusicList();
            return;
        }
        await PickAndAddMusicAsync(vm);
    }

    /// <summary>"Add music…": picks one or more sound (or video) files and appends them to A2.</summary>
    private async void OnAddMoreMusic(object? sender, RoutedEventArgs e)
    {
        if (_vm is not { } vm)
            return;
        await PickAndAddMusicAsync(vm);
    }

    private async Task PickAndAddMusicAsync(ClipWindowViewModel vm)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = vm.MusicPickerTitle,
                AllowMultiple = true,
                FileTypeFilter =
                [
                    new Avalonia.Platform.Storage.FilePickerFileType(vm.MusicFilesName)
                    {
                        Patterns = [.. ClipWindowViewModel.MusicPatterns],
                    },
                    Avalonia.Platform.Storage.FilePickerFileTypes.All,
                ],
            });
            var paths = files.Select(file => file.TryGetLocalPath()).OfType<string>().ToList();
            if (paths.Count > 0)
                await vm.AddMusicAsync(paths);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The picker isn't there (a test, an unusual desktop): nothing to add.
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    /// <summary>
    /// Opens near <paramref name="near"/> (the screen of the donut), else on the primary screen, centred in its working
    /// area and no larger than most of it.
    /// </summary>
    public void PositionOnScreen(PixelPoint? near = null)
    {
        var screen = (near.HasValue ? Screens.ScreenFromPoint(near.Value) : null)
            ?? Screens.ScreenFromPoint(Screens.Primary?.Bounds.Center ?? default)
            ?? Screens.Primary;
        if (screen is null)
            return;
        var scaling = screen.Scaling;
        var area = screen.WorkingArea;
        Width = Math.Max(MinWidth, Math.Min(Width, area.Width / scaling * 0.94));
        Height = Math.Max(MinHeight, Math.Min(Height, area.Height / scaling * 0.92));
        var x = area.X + Math.Max(0, (area.Width - (int)(Width * scaling)) / 2);
        var y = area.Y + Math.Max(0, (area.Height - (int)(Height * scaling)) / 2);
        Position = new PixelPoint(x, y);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is ClipWindowViewModel vm && !ReferenceEquals(vm, _vm))
        {
            _vm = vm;
            vm.CloseRequested += Close;
            Timeline.HandleMoved += vm.MoveHandle;
            Timeline.ClipMoved += vm.MoveClip;
            Timeline.PlayheadMoved += vm.MovePlayhead;
            Sequence.PlayheadMoved += vm.MoveSequencePlayhead;
            Sequence.PieceSelected += vm.SelectPiece;
            Sequence.MarqueeSelected += vm.SelectAcross;
            Sequence.EdgeDragStarted += vm.BeginTrim;
            Sequence.EdgeDragged += vm.Trim;
            Sequence.GapCloseRequested += vm.CloseGap;
            Sequence.VolumeDragged += vm.SetPieceVolume;
            Sequence.MusicMoved += vm.MoveMusic;
            Sequence.MusicVolumeDragged += vm.SetMusicVolume;
            vm.PropertyChanged += OnViewModelChanged;
            vm.MarkedFrames.CollectionChanged += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(KeepFocusInList);
            vm.MusicSongMoved += FocusMovedMusicSong;
            vm.MusicSongRemoved += FocusAfterMusicSongRemoved;
            Closed += (_, _) => vm.Dispose();
        }
    }

    // ───────────────────────── The marked frames' list and export ─────────────────────────

    /// <summary>
    /// The list and the export card take the keyboard when they open (the card holds it, as a dialog does, and Tab goes
    /// round inside it), and give it back to the Marked frames button when they close.
    /// </summary>
    private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_vm is not { } vm)
            return;
        // As the focus was last moved: by Tab when the keyboard is in use, so Space and Enter press what has it; else
        // quietly, so after a click they still play and save, whatever was clicked last.
        var how = Moved;
        if (e.PropertyName == nameof(ClipWindowViewModel.IsExporting))
        {
            // The card holds the keyboard as a dialog does: its choice has the focus, shown as keyboard focus only when
            // the keyboard opened it; its keys are its own either way. Closed, the focus goes back as it was moving.
            if (vm.IsExporting)
                _beforeCard = how;
            // Closed with a click, quietly; with a key, as the focus was moving before the card opened.
            var back = _focusByKeyboard ? _beforeCard : NavigationMethod.Unspecified;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (vm.IsExporting)
                    (vm.ExportAsPdf ? ExportPdfChoice : ExportPngsChoice).Focus(how);
                else if (FocusIn(ExportCard) || FocusManager?.GetFocusedElement() is null)
                    BackToButton(back);
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        }
        else if (e.PropertyName == nameof(ClipWindowViewModel.IsTrayOpen))
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (vm.IsTrayOpen)
                    FirstRow()?.Focus(how);
                // Hiding the list takes the focus from its row before this runs: nothing has it then.
                else if (!vm.IsExporting && (FocusIn(MarkedFramesList) || FocusManager?.GetFocusedElement() is null))
                    BackToButton(how);
            }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>How the focus was moving when the export card opened.</summary>
    private NavigationMethod _beforeCard = NavigationMethod.Unspecified;

    /// <summary>How the window moves the focus itself: as the user last moved it, with the keyboard or not.</summary>
    private NavigationMethod Moved => _focusByKeyboard ? NavigationMethod.Tab : NavigationMethod.Unspecified;

    /// <summary>
    /// A row gone from under the focus (its ✕, a reload): the focus goes to the first row, not nowhere.
    /// </summary>
    private void KeepFocusInList()
    {
        if (_vm is { IsTrayOpen: true } && (FocusManager?.GetFocusedElement() is not Visual focused || !focused.IsAttachedToVisualTree() || !focused.IsEffectivelyVisible))
            FirstRow()?.Focus(Moved);
    }

    private Button? FirstRow() =>
        MarkedFramesList.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("row") && b.IsEffectivelyVisible)
        ?? (ExportFramesButton.IsEffectivelyVisible ? ExportFramesButton : null);

    private bool FocusIn(Visual area) =>
        FocusManager?.GetFocusedElement() is Visual focused && focused.GetSelfAndVisualAncestors().Contains(area);

    private void BackToButton(NavigationMethod how)
    {
        if (MarkedFramesButton.IsEffectivelyVisible)
            MarkedFramesButton.Focus(how);
        else
            Focus();
    }

    /// <summary>
    /// Keeps focus on a moved song's row after <see cref="ClipWindowViewModel.MusicSongs"/> is rebuilt, falling back
    /// to the other move button when the song reached the top or bottom and its own button became disabled.
    /// </summary>
    private void FocusMovedMusicSong(int index, bool movedUp)
    {
        if (_vm is not { IsMusicListOpen: true } vm)
            return;
        var how = Moved;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_vm != vm || !vm.IsMusicListOpen)
                return;
            var preferred = movedUp ? vm.MoveMusicSongUpCommand : vm.MoveMusicSongDownCommand;
            var fallback = movedUp ? vm.MoveMusicSongDownCommand : vm.MoveMusicSongUpCommand;
            var button = FindMusicRowButton(index, preferred) ?? FindMusicRowButton(index, fallback);
            button?.Focus(how);
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Moves focus to the next song's remove button when a song is removed and the playlist stays open.</summary>
    private void FocusAfterMusicSongRemoved(int index)
    {
        if (_vm is not { IsMusicListOpen: true } vm)
            return;
        var how = Moved;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_vm != vm || !vm.IsMusicListOpen || vm.MusicSongs.Count == 0)
                return;
            var target = Math.Min(index, vm.MusicSongs.Count - 1);
            FindMusicRowButton(target, vm.RemoveMusicSongCommand)?.Focus(how);
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private Button? FindMusicRowButton(int index, ICommand command)
    {
        if (MusicSongsList.ContainerFromIndex(index) is not Visual row)
            return null;
        return row.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => ReferenceEquals(b.Command, command) && b.IsEffectivelyVisible && b.IsEffectivelyEnabled);
    }

    // ───────────────────────── Keys ─────────────────────────

    /// <summary>
    /// The control that has the focus, reached with the keyboard, takes <paramref name="e"/>'s key as it would anywhere
    /// else: Space and Enter press a button, a toggle or a switch; the arrows move a slider or a list.
    /// </summary>
    private bool ControlTakes(KeyEventArgs e)
    {
        if (!_focusByKeyboard || e.KeyModifiers != KeyModifiers.None)
            return false;
        return FocusManager?.GetFocusedElement() switch
        {
            Button => e.Key is Key.Space or Key.Enter,
            Slider => e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown,
            ComboBox => e.Key is Key.Space or Key.Enter or Key.Up or Key.Down,
            _ => false,
        };
    }

    /// <summary>
    /// Before any focused control: Space plays and Enter saves, unless a control was reached with Tab (then its keys are
    /// its own, as everywhere else).
    /// </summary>
    private void OnKeyDownFirst(object? sender, KeyEventArgs e)
    {
        if (_vm is not { } vm)
            return;
        // The export card is over the window: Esc closes it, Enter exports, and the clip's own keys wait.
        if (vm.IsExporting)
        {
            if (e.Key == Key.Escape)
            {
                vm.CancelExportCommand.Execute(null);
                e.Handled = true;
            }
            // Enter exports, unless Cancel or Export itself has the keyboard (a choice of format doesn't keep it).
            else if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None
                     && !(ControlTakes(e) && FocusManager?.GetFocusedElement() is Button and not RadioButton))
            {
                vm.ExportCommand.Execute(null);
                e.Handled = true;
            }
            return;
        }
        // Esc closes the marked frames' list or music list before anything else.
        if (vm.IsTrayOpen && e.Key == Key.Escape)
        {
            vm.IsTrayOpen = false;
            e.Handled = true;
            return;
        }
        if (vm.IsMusicListOpen && e.Key == Key.Escape)
        {
            vm.IsMusicListOpen = false;
            e.Handled = true;
            return;
        }
        if (ControlTakes(e))
            return;
        var plain = e.KeyModifiers == KeyModifiers.None;
        var command = e.KeyModifiers == KeyModifiers.Control || e.KeyModifiers == KeyModifiers.Meta;
        var commandShift = e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) || e.KeyModifiers == (KeyModifiers.Meta | KeyModifiers.Shift);
        switch (e.Key)
        {
            case Key.Escape:
                // Stops playing first, then drops a selection of several pieces, then closes.
                if (vm.IsPlaying)
                    vm.StopPlaying();
                else if (!vm.CollapseSelection())
                    vm.Cancel();
                e.Handled = true;
                break;
            case Key.Space:
                // Always play / pause, whatever was clicked last.
                if (plain && vm.CanEdit)
                    vm.PlayPause();
                e.Handled = true;
                break;
            case Key.A when command && vm.CanEdit:
                vm.SelectAll();
                e.Handled = true;
                break;
            case Key.C when plain && vm.CanEdit:
                vm.Split();
                e.Handled = true;
                break;
            case Key.Delete or Key.Back when (plain || e.KeyModifiers == KeyModifiers.Shift) && vm.CanEdit:
                // Shift+Delete: cut out and close up at once (a ripple delete).
                vm.Delete(closeUp: e.KeyModifiers == KeyModifiers.Shift);
                e.Handled = true;
                break;
            case Key.Z when command && vm.CanEdit:
                vm.Undo();
                e.Handled = true;
                break;
            case Key.Y when command && vm.CanEdit:
            case Key.Z when commandShift && vm.CanEdit:
                vm.Redo();
                e.Handled = true;
                break;
            case Key.M when plain && vm.CanEdit:
                vm.IsMagnet = !vm.IsMagnet;
                e.Handled = true;
                break;
            case Key.Z when plain && vm.CanEdit:
                vm.ToggleZoom();
                e.Handled = true;
                break;
            case Key.P when plain && vm.CanEdit:
                vm.Activate(ClipHandle.Playhead);
                e.Handled = true;
                break;
            case Key.Enter:
                if (vm.IsFinished)
                    vm.Cancel();
                else
                    _ = vm.SaveAsync();
                e.Handled = true;
                break;
            case Key.S when plain && vm.CanEdit:
                vm.Activate(ClipHandle.Start);
                e.Handled = true;
                break;
            case Key.E when plain && vm.CanEdit:
                vm.Activate(ClipHandle.End);
                e.Handled = true;
                break;
            case Key.F when plain && vm.CanEdit:
                // "Mark this frame": the frame in the picture, opened in Annotate.
                if (vm.MarkFrameCommand.CanExecute(null))
                    vm.MarkFrameCommand.Execute(null);
                e.Handled = true;
                break;
            // Time runs left to right on the timeline, also in right-to-left languages: Left is always earlier.
            case Key.Left or Key.Right when vm.CanEdit && (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.None:
                var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? LargeStep : SmallStep;
                vm.Nudge(e.Key == Key.Left ? -step : step);
                e.Handled = true;
                break;
        }
    }

    // ───────────────────────── Moving and sizing the window ─────────────────────────

    /// <summary>The stage beside the picture moves the window; a double click maximizes it.</summary>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.Handled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        if (e.ClickCount == 2)
            ToggleMaximized();
        else if (WindowState == WindowState.Normal)
            BeginMoveDrag(e);
    }

    private void OnGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (WindowState == WindowState.Normal && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginResizeDrag(WindowEdge.SouthEast, e);
        e.Handled = true;
    }

    private void OnMaximize(object? sender, RoutedEventArgs e) => ToggleMaximized();

    private void ToggleMaximized() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty)
        {
            var maximized = WindowState == WindowState.Maximized;
            Classes.Set("maximized", maximized);
            ResizeGrip.IsVisible = !maximized;
            var key = maximized ? "crop.restore" : "crop.maximize";
            MaximizeButton.Bind(ToolTip.TipProperty, MaximizeButton.GetResourceObservable(key));
            MaximizeButton.Bind(Avalonia.Automation.AutomationProperties.NameProperty, MaximizeButton.GetResourceObservable(key));
        }
    }
}
