using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using Filee.App.ViewModels;

namespace Filee.App.Views;

/// <summary>
/// The "Develop RAW" window (<see cref="RawDevelopViewModel"/>): the split drawn on the picture and dragged, and the
/// keys.
/// </summary>
public partial class RawDevelopWindow : Window
{
    /// <summary>The focus came from the keyboard (Tab, arrows), not from a click.</summary>
    private bool _focusByKeyboard;

    private bool _dragging;

    /// <summary>
    /// The clip last laid on the before picture: a new one only when the split or the picture changes.
    /// </summary>
    private Rect _clip;

    public RawDevelopWindow()
    {
        InitializeComponent();
        AddHandler(GotFocusEvent, (_, e) => _focusByKeyboard = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional,
            Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnKeyDownFirst, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // Enter is the window's own (save), so a button that was clicked can't be pressed by it later; nor by its
        // key-up.
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space && !ControlTakes(e))
                e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        PreviewArea.PointerPressed += (_, e) =>
        {
            if (ViewModel is not { IsSplit: true } || !e.GetCurrentPoint(PreviewArea).Properties.IsLeftButtonPressed)
                return;
            _dragging = true;
            e.Pointer.Capture(PreviewArea);
            MoveSplit(e);
        };
        PreviewArea.PointerMoved += (_, e) =>
        {
            if (_dragging)
                MoveSplit(e);
        };
        PreviewArea.PointerReleased += (_, e) =>
        {
            _dragging = false;
            e.Pointer.Capture(null);
        };
        PreviewArea.PointerCaptureLost += (_, _) => _dragging = false; // the window lost the mouse mid-drag
        PreviewArea.LayoutUpdated += (_, _) => PlaceSplit();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not RawDevelopViewModel vm)
                return;
            vm.CloseRequested += Close;
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(RawDevelopViewModel.SplitPosition) or nameof(RawDevelopViewModel.Compare)
                    or nameof(RawDevelopViewModel.AfterImage) or nameof(RawDevelopViewModel.BeforeImage))
                    PlaceSplit();
            };
            Closed += (_, _) => vm.Dispose();
        };
    }

    /// <summary>
    /// Opens near <paramref name="near"/> (the editor's or the donut's screen), else on the primary screen, centred in
    /// its working area and no larger than most of it, as the clip and hide windows do: Save &amp; next stays on a
    /// laptop's screen.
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

    private RawDevelopViewModel? ViewModel => DataContext as RawDevelopViewModel;

    /// <summary>The picture as shown (before and after with the split): what the tests look at.</summary>
    internal Panel PreviewPicture => Picture;

    /// <summary>Where the picture is drawn in the preview area, scaled to fit.</summary>
    private Rect PictureBounds()
    {
        var size = (ViewModel?.AfterImage ?? ViewModel?.BeforeImage)?.Size ?? default;
        if (size.Width <= 0 || size.Height <= 0 || Picture.TranslatePoint(default, PreviewArea) is not { } origin)
            return default;
        var scale = Math.Min(PreviewArea.Bounds.Width / size.Width, PreviewArea.Bounds.Height / size.Height);
        return new Rect(origin, new Size(size.Width * scale, size.Height * scale));
    }

    private void MoveSplit(PointerEventArgs e)
    {
        var bounds = PictureBounds();
        if (ViewModel is { } vm && bounds.Width > 0)
            vm.SplitPosition = Math.Clamp((e.GetPosition(PreviewArea).X - bounds.X) / bounds.Width, 0, 1);
    }

    /// <summary>Cuts before at the split and lays the line, the handle and the labels on the picture.</summary>
    private void PlaceSplit()
    {
        if (ViewModel is not { } vm)
            return;
        var size = (vm.AfterImage ?? vm.BeforeImage)?.Size ?? default;
        var split = vm.IsSplit ? vm.SplitPosition : 1;
        var clip = new Rect(0, 0, size.Width * split, size.Height);
        if (clip != _clip || BeforeClip.Clip is null)
        {
            _clip = clip;
            BeforeClip.Clip = new RectangleGeometry(clip);
        }
        var bounds = PictureBounds();
        if (bounds.Width <= 0)
            return;
        var x = bounds.X + bounds.Width * vm.SplitPosition;
        Canvas.SetLeft(SplitLine, x - SplitLine.Width / 2);
        Canvas.SetTop(SplitLine, bounds.Y);
        SplitLine.Height = bounds.Height;
        Canvas.SetLeft(SplitHandle, x - SplitHandle.Width / 2);
        Canvas.SetTop(SplitHandle, bounds.Y + (bounds.Height - SplitHandle.Height) / 2);
        Canvas.SetLeft(BeforeTag, bounds.X);
        Canvas.SetTop(BeforeTag, bounds.Y);
        Canvas.SetLeft(AfterTag, bounds.Right - AfterTag.DesiredSize.Width); // its size with its margin, as before's
        Canvas.SetTop(AfterTag, bounds.Y);
    }

    /// <summary>
    /// The control that has the focus, reached with the keyboard, takes <paramref name="e"/>'s key as it would anywhere
    /// else: Space and Enter press a button, Space chooses or ticks.
    /// </summary>
    private bool ControlTakes(KeyEventArgs e)
    {
        if (!_focusByKeyboard || e.KeyModifiers != KeyModifiers.None)
            return false;
        return FocusManager?.GetFocusedElement() switch
        {
            RadioButton or CheckBox => e.Key == Key.Space,
            Button or ComboBox => e.Key is Key.Space or Key.Enter,
            _ => false,
        };
    }

    /// <summary>
    /// Before the focused control: Enter saves (on the summary, closes) and Esc closes. The arrows go along a row of
    /// choices and choose, as in a group of radio buttons; on a slider they move it, as anywhere.
    /// </summary>
    private void OnKeyDownFirst(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm || ControlTakes(e))
            return;
        // An open list (the demosaicing: the list or an item in it, wherever its popup is) or a popup has its own keys.
        if (FocusManager?.GetFocusedElement() is Visual focused
            && (focused.FindLogicalAncestorOfType<ComboBox>(includeSelf: true) is { IsDropDownOpen: true }
                || TopLevel.GetTopLevel(focused) != this))
            return;
        switch (e.Key)
        {
            case Key.Left or Key.Right or Key.Up or Key.Down when _focusByKeyboard && e.KeyModifiers == KeyModifiers.None
                && FocusManager?.GetFocusedElement() is RadioButton { GroupName: { } group } choice:
                ChooseAlong(choice, group, e.Key);
                e.Handled = true;
                break;
            case Key.Escape:
            case Key.Enter when vm.IsFinished:
                vm.CloseCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Enter when e.KeyModifiers == KeyModifiers.None:
                if (vm.SaveCommand.CanExecute(null))
                    vm.SaveCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    /// <summary>
    /// The arrows go along a row of choices (before, split, after; the picture; the white balance) and choose, as in a
    /// group of radio buttons: Right and Down to the next, Left and Up to the one before, round and round; Left is left
    /// in a right-to-left UI too. As "Add background" does.
    /// </summary>
    private void ChooseAlong(RadioButton choice, string group, Key key)
    {
        var row = this.GetVisualDescendants().OfType<RadioButton>().Where(r => r.GroupName == group && r.IsEffectivelyVisible && r.IsEffectivelyEnabled).ToList();
        var at = row.IndexOf(choice);
        if (at < 0 || row.Count < 2)
            return;
        var step = key is Key.Right or Key.Down ? 1 : -1;
        if (key is Key.Left or Key.Right && choice.FlowDirection == FlowDirection.RightToLeft)
            step = -step;
        var next = row[((at + step) % row.Count + row.Count) % row.Count];
        next.Focus(NavigationMethod.Directional);
        if (next.Command?.CanExecute(next.CommandParameter) == true)
            next.Command.Execute(next.CommandParameter);
    }
}
