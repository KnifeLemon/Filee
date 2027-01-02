// One toast card per picture for the "Read QR code" action: a selectable row per code with Copy and, for http(s) /
// mailto links only, Open link. Cards with codes stay until closed; "no code" cards go like any other notice.

using System.Diagnostics;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.Core.Localization;
using Filee.Core.Platform;

namespace Filee.App.ViewModels;

/// <summary>One row of a <see cref="CodesNotice"/>: a decoded code and its Copy / Open link commands.</summary>
public sealed partial class CodeRowViewModel : ObservableObject
{
    private readonly ILocalizer _loc;
    private readonly Func<string, Task> _copy;
    private readonly Func<Uri, Task> _open;

    public CodeRowViewModel(DecodedCode code, ILocalizer loc, Func<string, Task>? copy = null, Func<Uri, Task>? open = null)
    {
        Code = code;
        _loc = loc;
        _copy = copy ?? DefaultCopy;
        _open = open ?? DefaultOpen;
        CopyCommand = new AsyncRelayCommand(Copy);
        OpenLinkCommand = code.IsLink && CodeLink.UriOf(code.Text) is { } uri
            ? new AsyncRelayCommand(() => Open(uri))
            : null;
    }

    public DecodedCode Code { get; }

    /// <summary>The payload as shown: text, or a localized label with hex for a binary payload.</summary>
    public string Text => Code.IsBinary ? _loc.Format("toast.read_code.binary", Code.Text) : Code.Text;

    /// <summary>True when Open link may be offered (http(s) and mailto only).</summary>
    public bool IsLink => Code.IsLink;

    public ICommand CopyCommand { get; }
    public ICommand? OpenLinkCommand { get; }

    [ObservableProperty] private bool _copied;

    public void RefreshLanguage() => OnPropertyChanged(nameof(Text));

    private async Task Copy()
    {
        try
        {
            await _copy(Code.Text);
            Copied = true;
            await Task.Delay(1500);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Copying a code failed: {ex.Message}");
        }
        finally
        {
            Copied = false;
        }
    }

    private async Task Open(Uri uri)
    {
        try
        {
            await _open(uri);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Opening a code link failed: {ex.Message}");
        }
    }

    internal static Task DefaultCopy(string text)
    {
        var clipboard = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow?.Clipboard;
        return clipboard is null ? Task.CompletedTask : clipboard.SetTextAsync(text);
    }

    internal static Task DefaultOpen(Uri uri)
    {
        var launcher = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow?.Launcher;
        return launcher is null ? Task.CompletedTask : launcher.LaunchUriAsync(uri);
    }
}

/// <summary>A toast card with the codes read from one picture, or its "no code found" / error state.</summary>
public sealed partial class CodesNotice : ObservableObject
{
    private readonly ILocalizer _loc;
    private readonly Func<string, Task> _copy;
    private readonly Func<Uri, Task> _open;
    private readonly string _fileName;
    private readonly int _count;
    private readonly string? _error;
    private readonly Action<CodesNotice> _dismiss;

    public CodesNotice(string path, IReadOnlyList<DecodedCode> codes, ILocalizer loc, Action<CodesNotice> dismiss,
        string? error = null, Func<string, Task>? copy = null, Func<Uri, Task>? open = null)
    {
        _loc = loc;
        _dismiss = dismiss;
        _copy = copy ?? CodeRowViewModel.DefaultCopy;
        _open = open ?? CodeRowViewModel.DefaultOpen;
        _fileName = Path.GetFileName(path);
        _error = error;
        _count = codes.Count;
        Rows = [.. codes.Select(c => new CodeRowViewModel(c, loc, _copy, _open))];
        DismissCommand = new RelayCommand(() => _dismiss(this));
        CopyAllCommand = new AsyncRelayCommand(CopyAll);
    }

    public IReadOnlyList<CodeRowViewModel> Rows { get; }

    /// <summary>"QR code in menu.png", "2 codes in poster.jpg", "No code found in receipt.jpg", or the error title.</summary>
    public string Title => _error is not null ? _loc.Format("toast.read_code.error", _fileName)
        : _count == 1 ? _loc.Format("toast.read_code.one", _fileName)
        : _count > 1 ? _loc.Format("toast.read_code.many", _count, _fileName)
        : _loc.Format("toast.read_code.none", _fileName);

    public bool HasCodes => Rows.Count > 0;
    public bool CanCopyAll => Rows.Count > 1;

    /// <summary>Shown when no code was found, or an unreadable picture couldn't be opened at all.</summary>
    public string? Hint => HasCodes ? null
        : _error is not null ? _loc["toast.read_code.error_hint"]
        : _loc["toast.read_code.empty_hint"];

    public ICommand DismissCommand { get; }
    public ICommand CopyAllCommand { get; }

    [ObservableProperty] private bool _copiedAll;

    public void RefreshLanguage()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Hint));
        foreach (var row in Rows)
            row.RefreshLanguage();
    }

    private async Task CopyAll()
    {
        var all = string.Join(Environment.NewLine, Rows.Select(r => r.Code.Text));
        try
        {
            await _copy(all);
            CopiedAll = true;
            await Task.Delay(1500);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Copying all codes failed: {ex.Message}");
        }
        finally
        {
            CopiedAll = false;
        }
    }
}
