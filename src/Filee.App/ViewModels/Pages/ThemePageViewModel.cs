// Theme: light/dark, accent colour, softness (corner radius), the donut's opacity, the system font, reduce animations,
// and the window size (UiZoom). Changes apply live.

using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.App.Controls;
using Filee.App.Services;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Settings;

namespace Filee.App.ViewModels.Pages;

public sealed partial class ThemePageViewModel : ObservableObject, IDisposable
{
    private readonly UserDataStore _store;
    private readonly ILocalizer _loc;
    private readonly bool _loading;
    private bool _settingPresetOrMode;

    public ThemePageViewModel(UserDataStore store, ILocalizer loc, IPlatformServices platform)
    {
        _store = store;
        _loc = loc;
        _loading = true;
        var theme = store.Settings.Theme;
        Styles = Enum.GetValues<ThemeStyle>().Select(s => new Choice<ThemeStyle>(s, loc[$"theme.style.{s}"])).ToList();
        Style = Styles.FirstOrDefault(s => s.Value == theme.Style) ?? Styles[0];
        Modes = Enum.GetValues<ThemeMode>().Select(m => new Choice<ThemeMode>(m, loc[$"theme.mode.{m}"])).ToList();
        Mode = Modes.First(m => m.Value == theme.Mode);
        ProgressRing = theme.ProgressRing;
        ProgressRingSeconds = ThemeSettings.NormalizeProgressRingSeconds(theme.ProgressRingSeconds);
        if (!string.IsNullOrEmpty(theme.PresetKey) &&
            ThemeService.Presets.FirstOrDefault(p => string.Equals(p.Key, theme.PresetKey, StringComparison.OrdinalIgnoreCase)) is { } initialPreset)
        {
            var isDark = theme.Mode == ThemeMode.Dark ||
                         (theme.Mode == ThemeMode.System && Application.Current?.ActualThemeVariant == ThemeVariant.Dark);
            Accent = initialPreset.ActiveColor(isDark);
        }
        else
        {
            Accent = Color.TryParse(theme.Accent, out var c) ? c : Colors.MediumPurple;
        }
        AccentHex = $"#{Accent.R:X2}{Accent.G:X2}{Accent.B:X2}";
        CornerRadius = theme.CornerRadius;
        DonutOpacity = Math.Round(Math.Clamp(store.Settings.Donut.Opacity, DonutSettings.MinOpacity, 1) * 100);
        DonutCaptions = store.Settings.Donut.ShowCaptions;
        ReduceMotion = theme.ReduceMotion ?? platform.PrefersReducedMotion;
        UseSystemFont = theme.UseSystemFont;
        PreviewItems =
        [
            new DonutItem { Id = "a", Label = "PNG" },
            new DonutItem { Id = "b", Label = "PDF" },
            new DonutItem { Id = "c", Label = "WEBP" },
            new DonutItem { Id = "d", Label = "HWPX" },
            new DonutItem { Id = "e", Label = "JPG 70%", Caption = "JPG" },
            new DonutItem { Id = "f", Label = "TIFF" },
        ];
        _loading = false;
        UiZoom.Changed += OnZoomChanged;
        loc.LanguageChanged += OnLanguageChanged;
    }

    public IReadOnlyList<Choice<ThemeStyle>> Styles { get; }
    public IReadOnlyList<Choice<ThemeMode>> Modes { get; }
    public IReadOnlyList<Color> Swatches { get; } = ThemeService.Swatches.Select(Color.Parse).ToList();
    public IReadOnlyList<DonutItem> PreviewItems { get; }

    /// <summary>The output format under the preview's names, as on the donut (see the Donut toolbar page).</summary>
    public bool DonutCaptions { get; }

    public sealed record PresetItem(string Key, string Name, Color Color);

    public IReadOnlyList<PresetItem> PastelPresets =>
        ThemeService.Presets.Select(p => new PresetItem(
            p.Key,
            _loc[$"theme.preset.{p.Key}"],
            p.ActiveColor(IsDarkNow))).ToList();

    private bool IsDarkNow =>
        Mode?.Value == ThemeMode.Dark ||
        (Mode?.Value == ThemeMode.System && Application.Current?.ActualThemeVariant == ThemeVariant.Dark);

    public bool IsMaterialYou => Style?.Value == ThemeStyle.MaterialYou;

    // The three Appearance buttons mark the one that is on (the Mode choice is the single source of truth).
    public bool IsModeSystem => Mode?.Value == ThemeMode.System;
    public bool IsModeLight => Mode?.Value == ThemeMode.Light;
    public bool IsModeDark => Mode?.Value == ThemeMode.Dark;

    [ObservableProperty] private Choice<ThemeStyle> _style = null!;
    [ObservableProperty] private Choice<ThemeMode> _mode = null!;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsTickRing))] private ProgressRingStyle _progressRing;

    /// <summary>The dial of ticks is the chosen progress ring (the other card shows the arc).</summary>
    public bool IsTickRing => ProgressRing == ProgressRingStyle.Ticks;

    /// <summary>How long the ring stays at the cursor before the progress card takes over (5, 10, 15 seconds; 0 = Always).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsRing5), nameof(IsRing10), nameof(IsRing15), nameof(IsRingAlways))]
    private int _progressRingSeconds;

    // The four ring-time buttons mark the one that is on.
    public bool IsRing5 => ProgressRingSeconds == 5;
    public bool IsRing10 => ProgressRingSeconds == 10;
    public bool IsRing15 => ProgressRingSeconds == 15;
    public bool IsRingAlways => ProgressRingSeconds == 0;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(AccentBrush), nameof(PreviewBackdrop))] private Color _accent;
    [ObservableProperty] private string _accentHex = "";

    public IBrush AccentBrush => new SolidColorBrush(Accent);

    /// <summary>
    /// What the preview donut floats on, standing in for the desktop: a gradient of the accent, so the slices'
    /// opacity shows (on the plain card, slices of its own colour look the same at any opacity).
    /// </summary>
    public IBrush PreviewBackdrop => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(ThemeService.Shade(Accent, 0.55), 0),
            new GradientStop(Accent, 0.5),
            new GradientStop(ThemeService.Shade(Accent, -0.45), 1),
        },
    };
    [ObservableProperty] private double _cornerRadius;
    [ObservableProperty] private bool _reduceMotion;
    [ObservableProperty] private bool _useSystemFont;

    /// <summary>
    /// The donut toolbar's opacity in percent: the one setting Donut toolbar → Edit Donut Size → Opacity edits too
    /// (each page reads it when it opens). The preview donut follows it at once, the toolbar the next time it opens.
    /// </summary>
    [ObservableProperty] private double _donutOpacity;

    /// <summary>The window size in percent (<see cref="UiZoom.Scale"/>): the same for every window, saved by UiZoom.</summary>
    public double WindowSize => Math.Round(UiZoom.Scale * 100);

    /// <summary>Where the shortcuts do the same, with the platform's key: Ctrl, or Cmd on a Mac.</summary>
    public string WindowSizeHint => _loc.Format("theme.window_size_hint", OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl");

    [RelayCommand(CanExecute = nameof(CanZoomOut))]
    private void ZoomOut() => UiZoom.ZoomOut();

    [RelayCommand(CanExecute = nameof(CanZoomIn))]
    private void ZoomIn() => UiZoom.ZoomIn();

    [RelayCommand(CanExecute = nameof(CanResetZoom))]
    private void ResetZoom() => UiZoom.Reset();

    private static bool CanZoomOut() => UiZoom.Scale > UiZoom.Min + 1e-9;
    private static bool CanZoomIn() => UiZoom.Scale < UiZoom.Max - 1e-9;
    private static bool CanResetZoom() => Math.Abs(UiZoom.Scale - 1) > 1e-9;

    // Ctrl + wheel in any window changes it too.
    private void OnZoomChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(WindowSize));
        ZoomOutCommand.NotifyCanExecuteChanged();
        ZoomInCommand.NotifyCanExecuteChanged();
        ResetZoomCommand.NotifyCanExecuteChanged();
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => OnPropertyChanged(nameof(WindowSizeHint));

    public void Dispose()
    {
        DonutLookSave.Flush();
        UiZoom.Changed -= OnZoomChanged;
        _loc.LanguageChanged -= OnLanguageChanged;
    }

    partial void OnStyleChanged(Choice<ThemeStyle>? oldValue, Choice<ThemeStyle> newValue)
    {
        OnPropertyChanged(nameof(IsMaterialYou));
        if (!Choices.Restore(oldValue, newValue, v => Style = v))
            Save(t => t.Style = newValue.Value);
    }

    partial void OnProgressRingChanged(ProgressRingStyle value) => Save(t => t.ProgressRing = value);

    [RelayCommand]
    private void SetProgressRing(ProgressRingStyle target) => ProgressRing = target;

    partial void OnProgressRingSecondsChanged(int value) => Save(t => t.ProgressRingSeconds = value);

    [RelayCommand]
    private void SetProgressRingSeconds(string seconds) =>
        ProgressRingSeconds = ThemeSettings.NormalizeProgressRingSeconds(int.Parse(seconds, System.Globalization.CultureInfo.InvariantCulture));

    partial void OnModeChanged(Choice<ThemeMode>? oldValue, Choice<ThemeMode> newValue)
    {
        OnPropertyChanged(nameof(PastelPresets));
        OnPropertyChanged(nameof(IsModeSystem));
        OnPropertyChanged(nameof(IsModeLight));
        OnPropertyChanged(nameof(IsModeDark));
        if (!Choices.Restore(oldValue, newValue, v => Mode = v))
        {
            _settingPresetOrMode = true;
            try
            {
                Save(t =>
                {
                    t.Mode = newValue.Value;
                    if (!string.IsNullOrEmpty(t.PresetKey) &&
                        ThemeService.Presets.FirstOrDefault(p => string.Equals(p.Key, t.PresetKey, StringComparison.OrdinalIgnoreCase)) is { } preset)
                    {
                        var isDark = newValue.Value == ThemeMode.Dark ||
                                     (newValue.Value == ThemeMode.System && Application.Current?.ActualThemeVariant == ThemeVariant.Dark);
                        var newColor = preset.ActiveColor(isDark);
                        t.Accent = $"#{newColor.R:X2}{newColor.G:X2}{newColor.B:X2}";
                        Accent = newColor;
                    }
                });
            }
            finally
            {
                _settingPresetOrMode = false;
            }
        }
    }

    [RelayCommand]
    private void PickPreset(PresetItem preset)
    {
        _settingPresetOrMode = true;
        try
        {
            Save(t => t.PresetKey = preset.Key);
            Accent = preset.Color;
        }
        finally
        {
            _settingPresetOrMode = false;
        }
    }

    [RelayCommand]
    private void PickSwatch(Color color)
    {
        Accent = color;
    }

    [RelayCommand]
    private void SetMode(ThemeMode target)
    {
        var match = Modes.FirstOrDefault(m => m.Value == target);
        if (match != null && Mode != match)
            Mode = match;
    }

    [RelayCommand]
    private void SetStyle(ThemeStyle target)
    {
        var match = Styles.FirstOrDefault(s => s.Value == target);
        if (match != null && Style != match)
            Style = match;
    }

    partial void OnAccentChanged(Color value)
    {
        var hex = $"#{value.R:X2}{value.G:X2}{value.B:X2}";
        if (!string.Equals(AccentHex, hex, StringComparison.OrdinalIgnoreCase))
            AccentHex = hex;
        if (!_loading && !_settingPresetOrMode)
        {
            Save(t =>
            {
                t.PresetKey = null;
                t.Accent = hex;
            });
        }
        else
        {
            Save(t => t.Accent = hex);
        }
    }

    // Custom colour typed as #RRGGBB; ignored until it parses.
    partial void OnAccentHexChanged(string value)
    {
        if (Color.TryParse(value.Trim(), out var color) && color != Accent)
        {
            Save(t => t.PresetKey = null);
            Accent = Color.FromRgb(color.R, color.G, color.B);
        }
    }
    partial void OnCornerRadiusChanged(double value) => Save(t => t.CornerRadius = Math.Round(value));
    partial void OnReduceMotionChanged(bool value) => Save(t => t.ReduceMotion = value);
    partial void OnUseSystemFontChanged(bool value) => Save(t => t.UseSystemFont = value);

    partial void OnDonutOpacityChanged(double value)
    {
        if (_loading)
            return;
        _store.Settings.Donut.Opacity = Math.Round(value) / 100;
        DonutLookSave.Schedule(_store); // the donut reads it when it opens: nothing to apply again
    }

    private void Save(Action<ThemeSettings> change)
    {
        if (_loading)
            return;
        change(_store.Settings.Theme);
        _store.SaveSettings(); // App re-applies the theme on SettingsChanged
    }
}
