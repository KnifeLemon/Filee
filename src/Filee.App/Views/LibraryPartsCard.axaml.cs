using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Filee.Core.Settings;

namespace Filee.App.Views;

/// <summary>
/// "What do you want to export?" / "What do you want to import?": the presets and toolbars, the app settings, or both, as
/// two toggles on a card over the main window. <see cref="AskAsync"/> answers with the parts switched on, or null when
/// cancelled (Cancel, Esc, or a click outside the card). OK stays off while neither is on.
/// </summary>
public partial class LibraryPartsCard : UserControl
{
    private TaskCompletionSource<BundleParts?>? _answer;
    private Control? _returnFocusTo;

    public LibraryPartsCard()
    {
        InitializeComponent();
        LibraryToggle.IsCheckedChanged += (_, _) => UpdateConfirm();
        SettingsToggle.IsCheckedChanged += (_, _) => UpdateConfirm();
    }

    /// <param name="forImport">The question is what to take from a file (its hint says what each part changes), not what to put in one.</param>
    public Task<BundleParts?> AskAsync(bool forImport)
    {
        // One question at a time: a second ask cancels the first.
        _answer?.TrySetResult(null);
        var answer = _answer = new TaskCompletionSource<BundleParts?>();
        ExportTitle.IsVisible = ExportHint.IsVisible = !forImport;
        ImportTitle.IsVisible = ImportHint.IsVisible = forImport;
        LibraryToggle.IsChecked = SettingsToggle.IsChecked = true;
        _returnFocusTo = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        IsVisible = true;
        Dispatcher.UIThread.Post(() => Confirm.Focus());
        return answer.Task;
    }

    private BundleParts Chosen =>
        (LibraryToggle.IsChecked == true ? BundleParts.Library : BundleParts.None)
        | (SettingsToggle.IsChecked == true ? BundleParts.Settings : BundleParts.None);

    private void UpdateConfirm() => Confirm.IsEnabled = Chosen != BundleParts.None;

    private void Finish(BundleParts? parts)
    {
        IsVisible = false;
        var answer = _answer;
        _answer = null;
        answer?.TrySetResult(parts);
        _returnFocusTo?.Focus();
        _returnFocusTo = null;
    }

    private void OnConfirm(object? sender, RoutedEventArgs e) => Finish(Chosen);

    private void OnCancel(object? sender, RoutedEventArgs e) => Finish(null);

    /// <summary>A click on the dimmed area around the card cancels, like Esc; one on the card or its toggles keeps it open.</summary>
    private void OnBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, sender))
        {
            Finish(null);
            e.Handled = true;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && IsVisible)
        {
            Finish(null);
            e.Handled = true;
        }
    }
}
