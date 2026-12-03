using Avalonia.Controls;
using Avalonia.Interactivity;
using Filee.App.Services;

namespace Filee.App.Views;

/// <summary>Asks for the password of an encrypted archive (#1791). <see cref="Result"/> is null when cancelled.</summary>
public partial class AskArchivePasswordWindow : Window
{
    public AskArchivePasswordWindow()
    {
        InitializeComponent();
        Motion.Track(this);
        UiZoom.Track(this);
        PasswordBox.TextChanged += (_, _) => UnpackButton.IsEnabled = !string.IsNullOrEmpty(PasswordBox.Text);
        Opened += (_, _) => PasswordBox.Focus();
    }

    public AskArchivePasswordWindow(string archivePath, bool wrongPassword) : this()
    {
        FileNameText.Text = Path.GetFileName(archivePath);
        ToolTip.SetTip(FileNameText, archivePath);
        WrongText.IsVisible = wrongPassword;
    }

    public string? Result { get; private set; }

    private void OnUnpack(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(PasswordBox.Text)) return;
        Result = PasswordBox.Text;
        Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
