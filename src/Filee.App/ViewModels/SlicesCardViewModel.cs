// The "Slice into pictures" card (#1701) in the preset editor: the tile ratio, padding colour, tile limit, overlap
// and scale kept on the preset itself, so each ratio preset keeps its own values if the defaults ever change.

using System.ComponentModel;
using System.Runtime.CompilerServices;
using Filee.Core.Presets;

namespace Filee.App.ViewModels;

/// <summary>Editable options of <see cref="ImageSlicesOptions"/>.</summary>
public sealed class SlicesCardViewModel(ImageSlicesOptions? options) : INotifyPropertyChanged
{
    /// <summary>The six ratios offered by the built-in presets (a custom one keeps its own text).</summary>
    public IReadOnlyList<string> Ratios { get; } =
        options is { Ratio: var ratio } && !ImageSlicesOptions.Ratios.Contains(ratio)
            ? [ratio, .. ImageSlicesOptions.Ratios]
            : ImageSlicesOptions.Ratios;

    public event PropertyChangedEventHandler? PropertyChanged;

    private string _ratio = options?.Ratio ?? "16:9";
    private string _background = options?.Background ?? "#FFFFFF";
    private int _maxTiles = options?.MaxTiles ?? ImageSlicesOptions.DefaultMaxTiles;
    private int _overlapPercent = options?.OverlapPercent ?? 0;
    private int _scalePercent = options?.ScalePercent ?? 100;
    private bool _isOn = options is not null;

    /// <summary>True when this preset slices its picture into tiles.</summary>
    public bool IsOn
    {
        get => _isOn;
        set => Set(ref _isOn, value);
    }

    public string Ratio
    {
        get => _ratio;
        set => Set(ref _ratio, value);
    }

    public string Background
    {
        get => _background;
        set => Set(ref _background, value);
    }

    public int MaxTiles
    {
        get => _maxTiles;
        set => Set(ref _maxTiles, Math.Clamp(value, ImageSlicesOptions.MinMaxTiles, ImageSlicesOptions.MaxMaxTiles));
    }

    public int OverlapPercent
    {
        get => _overlapPercent;
        set => Set(ref _overlapPercent, Math.Clamp(value, 0, ImageSlicesOptions.MaxOverlapPercent));
    }

    public int ScalePercent
    {
        get => _scalePercent;
        set => Set(ref _scalePercent, Math.Clamp(value, ImageSlicesOptions.MinScalePercent, ImageSlicesOptions.MaxScalePercent));
    }

    /// <summary>The options to save on the preset, or null when the card is off.</summary>
    public ImageSlicesOptions? ToOptions() => IsOn
        ? new ImageSlicesOptions
        {
            Ratio = Ratio,
            Background = Background,
            MaxTiles = MaxTiles,
            OverlapPercent = OverlapPercent,
            ScalePercent = ScalePercent,
        }
        : null;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value))
            return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
