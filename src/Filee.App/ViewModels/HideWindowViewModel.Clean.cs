// "Clean" in the Pixelate / blur window: the same stage and frames, drawn by hand (manual only: text recognition is
// out of scope in Fase 1), the warning that blur and pixelate can sometimes be undone on small text, and the size to
// shrink the cleaned copy to. Saving starts CleanTool's conversion: the boxes, no metadata, and the shrink last.

using CommunityToolkit.Mvvm.ComponentModel;
using Filee.Core.Presets;
using Filee.Core.Shrink;
using Microsoft.Extensions.Logging;

namespace Filee.App.ViewModels;

/// <summary>What the Clean window needs beyond Pixelate / blur.</summary>
/// <param name="SizePresets">The sizes offered to shrink to.</param>
/// <param name="Conversion">The conversion that cleans a file (its path, the boxes, the target in bytes; 0 = none).</param>
public sealed record CleanContext(IReadOnlyList<SizePreset> SizePresets,
    Func<string, IReadOnlyList<HiddenArea>, long, Preset> Conversion);

public sealed partial class HideWindowViewModel
{
    private readonly CleanContext? _clean;

    /// <summary>The window is "Clean" (else Pixelate / blur).</summary>
    public bool IsClean => _clean is not null;

    public string WindowTitle => _loc[IsClean ? "preset.clean" : "preset.hide"];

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

    partial void OnPickedSizePresetChanged(SizePreset? value)
    {
        if (value is not null)
            TargetSize = value.Size;
    }

    /// <summary>The target in bytes, 0 for none; null when what is typed isn't a size.</summary>
    private long? TargetBytes() =>
        string.IsNullOrWhiteSpace(TargetSize) ? 0 : Core.Shrink.SizePresets.Resolve(TargetSize, SizePresets);

    private void RememberClean()
    {
        CleanTool.Remember(_tool, CleanMode.Manual, Areas.DefaultStyle, TargetSize);
        if (_store.FindPreset(_tool.Id) is not { IsCleanTool: true } saved)
            return;
        CleanTool.Remember(saved, CleanMode.Manual, Areas.DefaultStyle, TargetSize);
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
