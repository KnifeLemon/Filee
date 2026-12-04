using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Filee.App.ViewModels;

namespace Filee.App.Views;

/// <summary>
/// The "Metadata" window (<see cref="MetadataViewModel"/>): the keys, and where the focus goes as values are edited,
/// removed and put back.
/// </summary>
public partial class MetadataWindow : Window
{
    /// <summary>The focus came from the keyboard (Tab, arrows), not from a click.</summary>
    private bool _focusByKeyboard;

    public MetadataWindow()
    {
        InitializeComponent();
        AddHandler(GotFocusEvent, (_, e) =>
        {
            _focusByKeyboard = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
            KeepLaidOut(e.Source as Control);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(GettingFocusEvent, (_, e) => BackOnScreen(e.NewFocusedElement as Control, onlyIfAway: true), RoutingStrategies.Bubble,
            handledEventsToo: true);
        AddHandler(KeyDownEvent, OnKeyDownFirst, RoutingStrategies.Tunnel);
        // Enter is the window's own (save), so a button that was clicked can't be pressed by it later; nor by its
        // key-up (as in Pixelate / blur, Annotate and Add background).
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space && !ControlTakes(e) && Editing() is null && FocusManager?.GetFocusedElement() is not TextBox)
                e.Handled = true;
        }, RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not MetadataViewModel vm)
                return;
            vm.CloseRequested += Close;
            vm.ListRestarted += () =>
            {
                _anchor = null;
                Fields.Offset = default;
            };
            vm.PropertyChanging += (_, e) =>
            {
                if (e.PropertyName == nameof(MetadataViewModel.Items))
                    _anchor = ItemsAtTheTop();
            };
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MetadataViewModel.Items))
                    KeepThePlace();
            };
            // Its row may be far from the rows laid out (a search cleared for it): there, so its box can take the keys.
            vm.RowAdded += row =>
            {
                _anchor = null;
                FieldItems.ScrollIntoView(row);
            };
            Closed += (_, _) => vm.Dispose();
        };
        // Back from Settings › Engines with ExifTool installed: editing becomes possible without opening the window
        // again.
        Activated += async (_, _) =>
        {
            if (DataContext is MetadataViewModel vm)
                await vm.RecheckEngineAsync();
        };
    }

    private MetadataViewModel? ViewModel => DataContext as MetadataViewModel;

    /// <summary>
    /// The items on screen before the list was made again, from the top (each a row, or a group's header or end, as
    /// <see cref="KeyOf"/> tells it), and how far below the list's top each was.
    /// </summary>
    private List<(object Key, double Y)>? _anchor;

    /// <summary>
    /// The row holding <paramref name="focused"/> stays laid out while it is scrolled away, its box open, so the keys
    /// go on where they were. The panel keeps the item the list remembers as the one it last had the focus in, and the
    /// list remembers the control itself, not its item: given the item's container. Focus elsewhere, nothing is
    /// remembered, so Tab doesn't go back to a place reused for another row.
    /// </summary>
    private void KeepLaidOut(Control? focused) =>
        KeyboardNavigation.SetTabOnceActiveElement(FieldItems, focused is null ? null : ItemHolding(focused)?.Container);

    /// <summary>
    /// The row kept laid out while scrolled away comes back on screen before the focus moves within it (Tab, a box
    /// opened or closed, × and the arrow) or a button in it is pressed: the list then remembers the control, no longer
    /// the row, and the panel would put the row away with the focus in it. With <paramref name="onlyIfAway"/>, only
    /// when it is wholly away: a row partly on screen is left where it is, so a click on × doesn't move it from under
    /// the pointer.
    /// </summary>
    private void BackOnScreen(Control? focusing, bool onlyIfAway = false)
    {
        if (focusing is not null && ItemHolding(focusing) is { } holder && holder.Container == KeyboardNavigation.GetTabOnceActiveElement(FieldItems)
            && !(onlyIfAway && FieldItems.GetRealizedContainers().Contains(holder.Container)))
            FieldItems.ScrollIntoView(holder.Index);
    }

    /// <summary>
    /// Any item, not only a row: near the top the first is a group's header, and a row below it would be put back
    /// where the panel reckons it by an average height, leaving the header cut off above the list's top. All of those
    /// on screen, in order: the one at the top may be the item that goes (an added field left empty).
    /// </summary>
    private List<(object Key, double Y)> ItemsAtTheTop()
    {
        var shown = new Rect(Fields.Viewport);
        return [.. FieldItems.GetRealizedContainers().OfType<Control>()
            .Where(c => c is { IsEffectivelyVisible: true, DataContext: not null } && c.TransformToVisual(Fields) is not null)
            .Select(c => (Item: c.DataContext!, At: new Rect(c.Bounds.Size).TransformToAABB(c.TransformToVisual(Fields)!.Value)))
            .Where(c => c.At.Bottom > 0 && c.At.Top < shown.Bottom).OrderBy(c => c.At.Top)
            .Select(c => (KeyOf(c.Item), c.At.Top))];
    }

    /// <summary>
    /// What an item is across a list made again: a row is the same object; a group's header and end are made anew,
    /// so they are told by their group.
    /// </summary>
    private static object KeyOf(object item) => item switch
    {
        MetadataGroupViewModel group => (nameof(MetadataGroupViewModel), group.Family, group.Raw),
        MetadataGroupEndViewModel end => (nameof(MetadataGroupEndViewModel), end.Group.Family, end.Group.Raw),
        _ => item,
    };

    /// <summary>
    /// A list made again with the same rows (the language changed, a field dropped) shows the same rows: the panel
    /// would place them by the offset and an average height, which rows of different heights make another part of the
    /// list. A new list (another file, a search) then goes to its top as before.
    /// </summary>
    private void KeepThePlace(bool posted = false)
    {
        if (_anchor is not { Count: > 0 } anchor || ViewModel is not { } vm)
            return;
        if (!ReferenceEquals(FieldItems.ItemsSource, vm.Items) && !posted)
        {
            // The list hasn't been given the new items yet: once it has.
            Dispatcher.UIThread.Post(() => KeepThePlace(posted: true), DispatcherPriority.Send);
            return;
        }
        _anchor = null;
        if (!ReferenceEquals(FieldItems.ItemsSource, vm.Items))
            return;
        // The first item that was on screen and is still in the list: one pass, the few keys looked up as it goes.
        var wanted = anchor.Select(a => a.Key).ToHashSet();
        var found = new Dictionary<object, int>();
        for (var i = 0; i < vm.Items.Count && found.Count < wanted.Count; i++)
        {
            var key = KeyOf(vm.Items[i]);
            if (wanted.Contains(key))
                found.TryAdd(key, i);
        }
        if (anchor.FirstOrDefault(a => found.ContainsKey(a.Key)) is not ({ } kept, var y))
            return;
        var index = found[kept];
        FieldItems.ScrollIntoView(index);
        if (FieldItems.ContainerFromIndex(index)?.TranslatePoint(default, Fields) is { } at)
            Fields.Offset = new Vector(Fields.Offset.X, Math.Max(0, Fields.Offset.Y + at.Y - y));
    }

    /// <summary>
    /// Up, Down, Home and End that the control in a row leaves alone stop at the list. It would look for the next item
    /// that takes the focus, and none does (the controls in it do), so it laid out item after item to the list's end.
    /// As before the list was virtualized, they do nothing there.
    /// </summary>
    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down or Key.Home or Key.End)
            e.Handled = true;
    }

    /// <summary>The value being edited, when its box has the focus.</summary>
    private MetadataRowViewModel? Editing() =>
        FocusManager?.GetFocusedElement() is TextBox { DataContext: MetadataRowViewModel { IsEditing: true } row } ? row : null;

    /// <summary>
    /// The control that has the focus, reached with the keyboard, takes <paramref name="e"/>'s key as it would anywhere
    /// else: Space and Enter press a button (a value opens its box), Space ticks "Replace the original".
    /// </summary>
    private bool ControlTakes(KeyEventArgs e)
    {
        if (!_focusByKeyboard || e.KeyModifiers != KeyModifiers.None)
            return false;
        return FocusManager?.GetFocusedElement() switch
        {
            CheckBox => e.Key == Key.Space,
            Button => e.Key is Key.Space or Key.Enter,
            _ => false,
        };
    }

    /// <summary>
    /// Before the focused control: in a value's box Enter keeps it and Esc puts it back (Shift+Enter starts a new
    /// line); in the search Esc clears it; Ctrl+F searches; elsewhere Enter saves (on the summary, closes) and Esc
    /// closes.
    /// </summary>
    private void OnKeyDownFirst(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;
        if (e.Key == Key.Tab && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift && TabThroughTheList(e.KeyModifiers == KeyModifiers.Shift))
        {
            e.Handled = true;
            return;
        }
        if (Editing() is { } row && FocusManager?.GetFocusedElement() is TextBox editor)
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
            {
                row.CommitCommand.Execute(null);
                FocusValueOf(editor);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                row.CancelEditCommand.Execute(null);
                FocusValueOf(editor);
                e.Handled = true;
            }
            return;
        }
        if (e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && vm.IsEditing)
        {
            Search.Focus(NavigationMethod.Tab);
            Search.SelectAll();
            e.Handled = true;
            return;
        }
        if (ControlTakes(e))
        {
            // Pressed on a row scrolled away: back on screen, with the menu Add field opens.
            BackOnScreen(FocusManager?.GetFocusedElement() as Control);
            return;
        }
        var inSearch = FocusManager?.GetFocusedElement() == Search;
        switch (e.Key)
        {
            case Key.Escape when inSearch && vm.SearchText.Length > 0:
                vm.SearchText = "";
                e.Handled = true;
                break;
            case Key.Escape:
                vm.CloseCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Enter when vm.IsFinished:
                vm.CloseCommand.Execute(null);
                e.Handled = true;
                break;
            // The search's Enter is the search's: the list follows as one types.
            case Key.Enter when inSearch:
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
    /// Tab and Shift+Tab in the list go from row to row in the list's order, on past the rows laid out: only those on
    /// screen are, so the next is laid out and brought on screen first. Into the list from outside, they come in at
    /// the top (Tab) or bottom (Shift+Tab) of what it shows. False at either end of the list, where the keys go on out
    /// of it as anywhere else, and for a key elsewhere that doesn't lead into it.
    /// </summary>
    private bool TabThroughTheList(bool back)
    {
        if (ViewModel is not { } vm || FocusManager?.GetFocusedElement() is not Control focused)
            return false;
        if (ItemHolding(focused) is not { } holder)
            return FocusManager?.FindNextElement(back ? NavigationDirection.Previous : NavigationDirection.Next) is Visual into
                && FieldItems.IsVisualAncestorOf(into) && FocusOnScreen(back);
        var stops = TabStopsIn(holder.Container);
        var at = stops.IndexOf(focused);
        var next = at < 0 ? null : stops.ElementAtOrDefault(back ? at - 1 : at + 1);
        var step = back ? -1 : 1;
        for (var i = holder.Index + step; next is null && i >= 0 && i < vm.Items.Count; i += step)
        {
            // Headers have nothing to reach, nor the end of a group with no Add field: they aren't laid out for it.
            if (vm.Items[i] is MetadataGroupViewModel or MetadataGroupEndViewModel { Group.CanAdd: false })
                continue;
            FieldItems.ScrollIntoView(i);
            if (FieldItems.ContainerFromIndex(i) is { } container && TabStopsIn(container) is { Count: > 0 } found)
                next = back ? found[^1] : found[0];
        }
        return next?.Focus(NavigationMethod.Tab) == true;
    }

    /// <summary>
    /// The first (or with <paramref name="back"/> the last) control to reach in the items the list shows whole. The
    /// panel's children aren't in the list's order once rows have been laid out again for a scroll, so not theirs.
    /// </summary>
    private bool FocusOnScreen(bool back)
    {
        // A pixel of leeway, for rounding.
        var shown = new Rect(Fields.Viewport).Inflate(1);
        var items = FieldItems.GetRealizedContainers().OfType<Control>()
            .Where(c => c.IsEffectivelyVisible && c.TransformToVisual(Fields) is { } to && shown.Contains(new Rect(c.Bounds.Size).TransformToAABB(to)))
            .OrderBy(FieldItems.IndexFromContainer).Select(TabStopsIn).Where(stops => stops.Count > 0).ToList();
        if (items.Count == 0)
            return false;
        return (back ? items[^1][^1] : items[0][0]).Focus(NavigationMethod.Tab);
    }

    /// <summary>The item of the list <paramref name="control"/> is in, and where it is in the list.</summary>
    private (Control Container, int Index)? ItemHolding(Control control)
    {
        foreach (var c in control.GetSelfAndVisualAncestors().OfType<Control>())
            if (FieldItems.IndexFromContainer(c) is >= 0 and var index)
                return (c, index);
        return null;
    }

    private static List<Control> TabStopsIn(Control container) =>
        [.. container.GetVisualDescendants().OfType<Control>().Where(c => c.Focusable && KeyboardNavigation.GetIsTabStop(c) && c.IsEffectivelyVisible && c.IsEffectivelyEnabled)];

    /// <summary>After a value's box closes with the keyboard, the focus goes back to that value.</summary>
    private void FocusValueOf(Control editor)
    {
        var row = editor.FindAncestorOfType<Grid>();
        Dispatcher.UIThread.Post(() => row?.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => b.Classes.Contains("value") && b.IsEffectivelyVisible)?.Focus(NavigationMethod.Tab), DispatcherPriority.Input);
    }

    /// <summary>The box takes the focus as it appears, its text selected, ready to be typed over.</summary>
    private void OnEditorPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (sender is Panel editor && e.Property == IsVisibleProperty)
            FocusBoxOf(editor);
    }

    /// <summary>A field just added has its box from the start: it never appears.</summary>
    private void OnEditorAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Panel editor)
            FocusBoxOf(editor);
    }

    private static void FocusBoxOf(Panel editor)
    {
        if (editor.IsVisible && editor.Children.OfType<TextBox>().FirstOrDefault() is { } box)
            Dispatcher.UIThread.Post(() =>
            {
                box.Focus(NavigationMethod.Tab);
                box.SelectAll();
            });
    }

    private void OnEditorLostFocus(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is MetadataRowViewModel { IsEditing: true } row)
            row.CommitCommand.Execute(null);
    }

    /// <summary>× hides as the field goes: the focus moves to the arrow that puts it back, beside it.</summary>
    private void OnRemoveClick(object? sender, RoutedEventArgs e) => FocusSibling(sender as Control, undo: true);

    /// <summary>The arrow hides as the field is back: the focus moves to ×, or the value.</summary>
    private void OnUndoClick(object? sender, RoutedEventArgs e) => FocusSibling(sender as Control, undo: false);

    private void FocusSibling(Control? button, bool undo)
    {
        if (button?.FindAncestorOfType<Grid>() is not { } row)
            return;
        var how = _focusByKeyboard ? NavigationMethod.Tab : NavigationMethod.Pointer;
        Dispatcher.UIThread.Post(() =>
        {
            var buttons = row.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
            var next = undo ? buttons.FirstOrDefault(b => b.Command is { } c && c == (row.DataContext as MetadataRowViewModel)?.UndoCommand)
                : buttons.FirstOrDefault(b => b.Classes.Contains("remove")) ?? buttons.FirstOrDefault(b => b.Classes.Contains("value"));
            // The row itself may be gone (a field just added): the search, not nowhere.
            if (next is null && TopLevel.GetTopLevel(row) is null)
                Search.Focus(how);
            next?.Focus(how);
        }, DispatcherPriority.Input);
    }
}
