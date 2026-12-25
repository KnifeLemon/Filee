using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Filee.App.Services;
using Filee.Core.Localization;

namespace Filee.App.Views;

/// <summary>
/// The update progress dialog on a card over the main window, the same look as the export / import question
/// (<see cref="LibraryPartsCard"/>). It is a view of the update, not the update: closing it (Close, Esc, a click outside the
/// card) leaves the download running.
/// </summary>
public partial class UpdateProgressCard : UserControl
{
    private Control? _returnFocusTo;

    public UpdateProgressCard()
    {
        InitializeComponent();
        ProgressPanel.CloseRequested += (_, _) => Hide();
    }

    /// <summary>Shows the card and follows <paramref name="updates"/> until it is closed.</summary>
    public void Show(UpdateService updates, ILocalizer loc)
    {
        if (!IsVisible)
            _returnFocusTo = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        // Visible first: binding can find the update already over and close the card again at once.
        IsVisible = true;
        ProgressPanel.Bind(updates, loc);
        Dispatcher.UIThread.Post(() => ProgressPanel.ActionButton.Focus());
    }

    public void Hide()
    {
        if (!IsVisible)
            return;
        IsVisible = false;
        ProgressPanel.Unbind();
        _returnFocusTo?.Focus();
        _returnFocusTo = null;
    }

    /// <summary>
    /// The window closed with the card open (Filee went to the tray): the update service outlives it and must not hold it.
    /// </summary>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _returnFocusTo = null;
        IsVisible = false;
        ProgressPanel.Unbind();
    }

    /// <summary>A click on the dimmed area around the card closes it, like Esc; one on the card keeps it open.</summary>
    private void OnBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, sender))
        {
            Hide();
            e.Handled = true;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && IsVisible)
        {
            Hide();
            e.Handled = true;
        }
    }
}
