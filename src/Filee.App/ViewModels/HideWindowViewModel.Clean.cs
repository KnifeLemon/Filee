// "Clean" in the Pixelate / blur window: the same stage and frames, with what text recognition and the detectors find
// boxed for review (auto) or a click away (manual), each found item a switch in a list, the warning that blur and
// pixelate can sometimes be undone on small text, and the size to shrink the cleaned copy to. Saving starts
// CleanTool's conversion: the boxes, no metadata, and the shrink last.

using System.Collections.ObjectModel;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Redaction;
using Filee.Core.Shrink;
using Microsoft.Extensions.Logging;

namespace Filee.App.ViewModels;

/// <summary>What the Clean window needs beyond Pixelate / blur.</summary>
/// <param name="Ocr">The text recognizer to read pictures with; null when none runs here (manual only).</param>
/// <param name="SizePresets">The sizes offered to shrink to.</param>
/// <param name="Conversion">The conversion that cleans a file (its path, the boxes, the target in bytes; 0 = none).</param>
public sealed record CleanContext(IOcrProvider? Ocr, IReadOnlyList<SizePreset> SizePresets,
    Func<string, IReadOnlyList<HiddenArea>, long, Preset> Conversion);

/// <summary>One thing found on the picture, which the user can leave in view.</summary>
public sealed partial class CleanFinding : ObservableObject
{
    private readonly Action<CleanFinding> _toggled;

    public CleanFinding(string kind, string text, Rect area, HideStyle style, Action<CleanFinding> toggled)
    {
        Kind = kind;
        Text = text;
        Area = area;
        Style = style;
        _toggled = toggled;
    }

    /// <summary>"Email", "Phone number" … in the UI language.</summary>
    public string Kind { get; }

    /// <summary>What was found, most of it masked: the list itself is often on screen while sharing.</summary>
    public string Text { get; }

    public Rect Area { get; }
    public HideStyle Style { get; }

    [ObservableProperty] private bool _isOn = true;

    partial void OnIsOnChanged(bool value) => _toggled(this);
}

public sealed partial class HideWindowViewModel
{
    private readonly CleanContext? _clean;
    private CancellationTokenSource? _finding;

    /// <summary>The window is "Clean" (else Pixelate / blur).</summary>
    public bool IsClean => _clean is not null;

    public string WindowTitle => _loc[IsClean ? "preset.clean" : "preset.hide"];

    /// <summary>Found items of the current picture, each a switch.</summary>
    public ObservableCollection<CleanFinding> Findings { get; } = [];

    public bool HasFindings => Findings.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAutoMode), nameof(IsManualMode))]
    private CleanMode _cleanMode;

    public bool IsManualMode
    {
        get => CleanMode == CleanMode.Manual;
        set => CleanMode = value ? CleanMode.Manual : CleanMode.Auto;
    }

    public bool IsAutoMode
    {
        get => CleanMode == CleanMode.Auto;
        set => CleanMode = value ? CleanMode.Auto : CleanMode.Manual;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(FindCommand), nameof(SaveCommand))]
    private bool _isFinding;

    [ObservableProperty] private string _findStatus = "";

    /// <summary>The size typed, or a preset's name; empty for no shrink.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SizeHint))]
    private string _targetSize = "";

    /// <summary>A preset picked from the list fills in <see cref="TargetSize"/>.</summary>
    [ObservableProperty] private SizePreset? _pickedSizePreset;

    private IReadOnlyList<SizePreset>? _sizePresets;

    /// <summary>The sizes offered, the built-in ones named in the UI language.</summary>
    public IReadOnlyList<SizePreset> SizePresets => _sizePresets ??= [.. (_clean?.SizePresets ?? []).Select(p => p.NameKey is { } key
        ? new SizePreset { Id = p.Id, Name = _loc[key], Size = p.Size, NameKey = key }
        : p)];

    /// <summary>"= 200 KB" for what is typed, or why it isn't a size.</summary>
    public string SizeHint => string.IsNullOrWhiteSpace(TargetSize) ? _loc["clean.size_none"]
        : Core.Shrink.SizePresets.Resolve(TargetSize, SizePresets) is { } bytes ? "= " + SizeTarget.Format(bytes)
        : _loc["clean.size_invalid"];

    /// <summary>Blur and pixelate may be undone on small text; shown while either is picked.</summary>
    public bool ShowBlurWarning => IsClean && Style != HideStyle.Box;

    public bool CanFind => IsClean && _clean!.Ocr is not null;

    partial void OnPickedSizePresetChanged(SizePreset? value)
    {
        if (value is not null)
            TargetSize = value.Size;
    }

    partial void OnCleanModeChanged(CleanMode value)
    {
        if (value == CleanMode.Auto && !IsBusy && PreviewImage is not null && Findings.Count == 0)
            _ = FindAsync();
    }

    /// <summary>After a picture opens: auto mode reads it right away.</summary>
    private void OnCleanPictureLoaded()
    {
        CancelFinding();
        Findings.Clear();
        OnPropertyChanged(nameof(HasFindings));
        FindStatus = CanFind ? "" : _loc["clean.no_ocr"];
        if (CleanMode == CleanMode.Auto && CanFind)
            _ = FindAsync();
    }

    /// <summary>Reads the picture and boxes everything the detectors find, ready to review.</summary>
    [RelayCommand(CanExecute = nameof(CanRunFind))]
    public async Task FindAsync()
    {
        if (_clean?.Ocr is not { } ocr || CurrentIndex >= _files.Count || IsFinding)
            return;
        var path = _files[CurrentIndex];
        var index = CurrentIndex;
        CancelFinding();
        var cts = _finding = new CancellationTokenSource();
        IsFinding = true;
        FindStatus = _loc["clean.reading"];
        try
        {
            var page = await ocr.RecognizeAsync(path, cts.Token);
            if (_closed || cts.IsCancellationRequested || index != CurrentIndex)
                return;
            // A new search starts over: the frames of the last one go (frames the user drew stay), then the new finds.
            foreach (var old in Findings.ToList())
                RemoveFrame(old.Area);
            Findings.Clear();
            var style = Areas.DefaultStyle;
            var suggestions = CleanTool.Suggest(page, CleanTool.Detectors(_tool), style);
            foreach (var (hit, area) in suggestions)
            {
                var rect = new Rect(area.X, area.Y, area.Width, area.Height);
                if (!Areas.Add(rect, style))
                    break; // the window's limit of frames: said below
                Findings.Add(new CleanFinding(_loc["clean.kind." + hit.Kind.ToString().ToLowerInvariant()], Mask(hit.Text), rect, style, OnFindingToggled));
            }
            Areas.Select(-1);
            OnPropertyChanged(nameof(HasFindings));
            var unboxed = suggestions.Count - Findings.Count;
            FindStatus = suggestions.Count == 0 ? _loc["clean.found_none"]
                : unboxed > 0 ? _loc.Format("clean.found_unboxed", Findings.Count, unboxed)
                : _loc.Format("clean.found", Findings.Count);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogWarning(ex, "Could not read the text of {File}", path);
            // A late failure of the picture before this one says nothing about this one.
            if (!_closed && ReferenceEquals(_finding, cts))
                FindStatus = _loc["clean.read_failed"];
        }
        finally
        {
            if (ReferenceEquals(_finding, cts))
            {
                IsFinding = false;
                _finding = null;
            }
            cts.Dispose();
        }
    }

    private bool CanRunFind() => CanFind && !IsFinding;

    /// <summary>
    /// Stops the search that runs, and is done with it at once: a recognizer may take a while to stop, and the next
    /// picture (Skip) has to be read without waiting for it. The stopped search then leaves this state alone.
    /// </summary>
    private void CancelFinding()
    {
        var running = _finding;
        _finding = null;
        IsFinding = false;
        try
        {
            running?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// A found item turned off takes its frame away, on again puts it back. The frame may have been moved or resized
    /// since: it is the frame over most of the place found, and turning it on again adds none while one still covers it.
    /// </summary>
    private void OnFindingToggled(CleanFinding finding)
    {
        if (!finding.IsOn)
            RemoveFrame(finding.Area);
        else if (FrameOver(finding.Area) < 0)
            Areas.Add(finding.Area, finding.Style);
    }

    private void RemoveFrame(Rect area)
    {
        if (FrameOver(area) is var index and >= 0)
        {
            Areas.Select(index);
            Areas.RemoveSelected();
        }
    }

    /// <summary>The frame that covers most of <paramref name="area"/> (at least a part of it), or −1.</summary>
    private int FrameOver(Rect area)
    {
        var best = -1;
        var bestCover = 0.0;
        for (var i = 0; i < Areas.Areas.Count; i++)
        {
            var cover = Areas.Areas[i].Intersect(area);
            var size = cover.Width * cover.Height;
            if (size > bestCover)
            {
                best = i;
                bestCover = size;
            }
        }
        return bestCover >= area.Width * area.Height * 0.25 ? best : -1;
    }

    /// <summary>"ja••••••@ex••••••" style: the first two characters of each part, the rest dots.</summary>
    internal static string Mask(string text)
    {
        var chars = text.ToCharArray();
        var run = 0;
        for (var i = 0; i < chars.Length; i++)
        {
            if (char.IsLetterOrDigit(chars[i]))
            {
                if (run++ >= 2)
                    chars[i] = '•';
            }
            else
                run = 0;
        }
        return new string(chars);
    }

    /// <summary>The target in bytes, 0 for none; null when what is typed isn't a size.</summary>
    private long? TargetBytes() =>
        string.IsNullOrWhiteSpace(TargetSize) ? 0 : Core.Shrink.SizePresets.Resolve(TargetSize, SizePresets);

    private void RememberClean()
    {
        CleanTool.Remember(_tool, CleanMode, Areas.DefaultStyle, TargetSize);
        if (_store.FindPreset(_tool.Id) is not { IsCleanTool: true } saved)
            return;
        CleanTool.Remember(saved, CleanMode, Areas.DefaultStyle, TargetSize);
        try
        {
            _store.SaveLibrary();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.LogWarning(ex, "Could not remember the Clean choices");
        }
    }
}
