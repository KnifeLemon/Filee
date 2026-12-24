using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Filee.App.Services;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines.Magick;
using SkiaSharp;

namespace Filee.App.Views;

/// <summary>
/// Standalone "Watermark" tool window with live preview, matching the two-tab layout (Basic / Text Watermark).
/// </summary>
public partial class WatermarkWindow : Window
{
    private readonly List<string> _files = [];
    private readonly Preset _preset;
    private readonly UserDataStore _store;
    private readonly Action<string, Preset> _export;
    private readonly Func<string, string> _targetFor;
    private readonly ILocalizer _loc;
    private bool _loading;
    private bool _watermarkCleared;
    private int _previewIndex;
    private Bitmap? _previewBitmap;

    public WatermarkWindow(
        IReadOnlyList<string> files,
        Preset preset,
        UserDataStore store,
        Action<string, Preset> export,
        Func<string, string> targetFor)
    {
        _preset = preset;
        _store = store;
        _export = export;
        _targetFor = targetFor;
        _loc = AppHost.Get<ILocalizer>();

        InitializeComponent();
        _files.AddRange(files);

        LoadFonts();
        ApplyOptions(WatermarkTool.OptionsOf(preset));
        WireEvents();
        UpdateCount();
        RenderPreview();
        _loc.LanguageChanged += OnLanguageChanged;

        Closed += (_, _) =>
        {
            _loc.LanguageChanged -= OnLanguageChanged;
            SaveOptions();
            _previewBitmap?.Dispose();
            _previewBitmap = null;
        };
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        UpdateCount();
        if (_files.Count == 0)
            StatusText.Text = _loc["watermark.status_empty"];
        else
            RenderPreview();
    }

    private void SaveOptions()
    {
        var opts = ReadOptions();
        WatermarkTool.Remember(_preset, opts);
        if (_store.FindPreset(_preset.Id) is { IsWatermarkTool: true } saved)
        {
            WatermarkTool.Remember(saved, opts);
            try
            {
                _store.SaveLibrary();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                StatusText.Text = _loc.Format("watermark.status_save_failed", ex.Message);
            }
        }
    }

    private void WireEvents()
    {
        void OnParamChanged()
        {
            _watermarkCleared = false;
            RenderPreview();
        }

        OpacitySlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty)
            {
                OpacityLabel.Text = $"{(int)Math.Round(OpacitySlider.Value)}%";
                OnParamChanged();
            }
        };
        RotationSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty)
            {
                RotationLabel.Text = $"{(int)Math.Round(RotationSlider.Value)}°";
                OnParamChanged();
            }
        };
        MarginXInput.ValueChanged += (_, _) => OnParamChanged();
        MarginYInput.ValueChanged += (_, _) => OnParamChanged();
        DensityXInput.ValueChanged += (_, _) => OnParamChanged();
        DensityYInput.ValueChanged += (_, _) => OnParamChanged();
        RepeatYes.IsCheckedChanged += (_, _) => OnParamChanged();
        RepeatNo.IsCheckedChanged += (_, _) => OnParamChanged();
        WatermarkTextBox.TextChanged += (_, _) => OnParamChanged();
        FontCombo.SelectionChanged += (_, _) => OnParamChanged();
        FontSizeInput.ValueChanged += (_, _) => OnParamChanged();
        BoldCheck.IsCheckedChanged += (_, _) => OnParamChanged();
        ItalicCheck.IsCheckedChanged += (_, _) => OnParamChanged();
        ColorTextBox.TextChanged += (_, _) =>
        {
            SyncColorSwatchFromText();
            OnParamChanged();
        };
        if (ColorPickerButton.Flyout is not null)
        {
            ColorPickerButton.Flyout.Opened += (_, _) =>
            {
                if (TryParseAvaloniaColor(ColorTextBox.Text, out var c))
                    InlineColorView.Color = c;
            };
        }
    }

    private static bool TryParseAvaloniaColor(string? text, out Color color)
    {
        color = Colors.White;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var s = text.Trim();
        if (!s.StartsWith('#'))
            s = "#" + s;
        return Color.TryParse(s, out color);
    }

    private void SyncColorSwatchFromText()
    {
        if (TryParseAvaloniaColor(ColorTextBox.Text, out var c))
            ColorSwatchPreview.Background = new SolidColorBrush(c);
    }

    private void OnColorClearClick(object? sender, RoutedEventArgs e)
    {
        ColorTextBox.Text = "#FFFFFF";
        InlineColorView.Color = Colors.White;
        ColorSwatchPreview.Background = new SolidColorBrush(Colors.White);
        ColorPickerButton.Flyout?.Hide();
        RenderPreview();
    }

    private void OnColorConfirmClick(object? sender, RoutedEventArgs e)
    {
        var c = InlineColorView.Color;
        ColorTextBox.Text = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        ColorSwatchPreview.Background = new SolidColorBrush(c);
        ColorPickerButton.Flyout?.Hide();
        RenderPreview();
    }

    private void LoadFonts()
    {
        var selected = FontCombo.SelectedItem as string;
        var families = SKFontManager.Default.FontFamilies
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
        families.Insert(0, "");
        FontCombo.ItemsSource = families;
        FontCombo.SelectedItem = selected is not null && families.Contains(selected) ? selected : families[0];
    }

    private void ApplyOptions(ImageWatermarkOptions opts)
    {
        _loading = true;
        try
        {
            OpacitySlider.Value = opts.Opacity;
            OpacityLabel.Text = $"{opts.Opacity}%";
            RotationSlider.Value = opts.Rotation;
            RotationLabel.Text = $"{opts.Rotation}°";
            MarginXInput.Value = opts.MarginX;
            MarginYInput.Value = opts.MarginY;
            RepeatYes.IsChecked = opts.Repeat;
            RepeatNo.IsChecked = !opts.Repeat;
            DensityXInput.Value = opts.DensityX;
            DensityYInput.Value = opts.DensityY;
            WatermarkTextBox.Text = opts.Text;
            FontSizeInput.Value = opts.FontSize;
            BoldCheck.IsChecked = opts.Bold;
            ItalicCheck.IsChecked = opts.Italic;
            ColorTextBox.Text = opts.Color;
            SyncColorSwatchFromText();
            if (!string.IsNullOrEmpty(opts.FontFamily) && FontCombo.ItemsSource is IEnumerable<string> list && list.Contains(opts.FontFamily))
                FontCombo.SelectedItem = opts.FontFamily;
        }
        finally
        {
            _loading = false;
        }
    }

    private ImageWatermarkOptions ReadOptions() => new ImageWatermarkOptions
    {
        Opacity = (int)Math.Round(OpacitySlider.Value),
        Rotation = (int)Math.Round(RotationSlider.Value),
        MarginX = (int)(MarginXInput.Value ?? 30),
        MarginY = (int)(MarginYInput.Value ?? 30),
        Repeat = RepeatYes.IsChecked == true,
        DensityX = (int)(DensityXInput.Value ?? 5),
        DensityY = (int)(DensityYInput.Value ?? 5),
        Text = WatermarkTextBox.Text ?? "",
        FontFamily = FontCombo.SelectedItem as string ?? "",
        FontSize = (int)(FontSizeInput.Value ?? 36),
        Bold = BoldCheck.IsChecked == true,
        Italic = ItalicCheck.IsChecked == true,
        Color = ColorTextBox.Text ?? "#FFFFFF",
    }.Clamped();

    private void UpdateCount()
    {
        CountText.Text = _loc.Format("watermark.selected_count", _files.Count);
        var multi = _files.Count > 1;
        PrevImageButton.IsVisible = multi;
        NextImageButton.IsVisible = multi;
    }

    private void RenderPreview()
    {
        if (_loading)
            return;

        if (_files.Count == 0)
        {
            _previewBitmap?.Dispose();
            _previewBitmap = null;
            PreviewImage.Source = null;
            StatusText.Text = _loc["watermark.status_empty"];
            return;
        }

        if (_previewIndex < 0 || _previewIndex >= _files.Count)
            _previewIndex = 0;
        var path = _files[_previewIndex];
        try
        {
            using var stream = File.OpenRead(path);
            using var src = SKBitmap.Decode(stream);
            if (src is null)
            {
                StatusText.Text = _loc.Format("watermark.status_preview_unreadable", Path.GetFileName(path));
                return;
            }

            var info = new SKImageInfo(src.Width, src.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            using var surface = SKSurface.Create(info);
            if (surface is null)
                return;

            surface.Canvas.DrawBitmap(src, 0, 0);
            if (!_watermarkCleared)
                WatermarkComposer.DrawWatermark(surface.Canvas, src.Width, src.Height, ReadOptions());

            using var image = surface.Snapshot();
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            using var ms = new MemoryStream(data.ToArray());
            var next = new Bitmap(ms);
            _previewBitmap?.Dispose();
            _previewBitmap = next;
            PreviewImage.Source = next;
            StatusText.Text = _files.Count > 1
                ? $"[{_previewIndex + 1}/{_files.Count}] {Path.GetFileName(path)} ({src.Width} × {src.Height})"
                : $"{Path.GetFileName(path)} ({src.Width} × {src.Height})";
        }
        catch (Exception ex)
        {
            StatusText.Text = _loc.Format("watermark.status_preview_failed", ex.Message);
        }
    }

    private async void OnOpenFilesClick(object? sender, RoutedEventArgs e)
    {
        var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = _loc["watermark.picker_title"],
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType(_loc["watermark.picker_images"]) { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.tif", "*.tiff"] },
            ],
        });
        if (picked.Count == 0)
            return;

        _files.Clear();
        foreach (var item in picked)
        {
            if (item.TryGetLocalPath() is { } local && !_files.Contains(local, StringComparer.OrdinalIgnoreCase))
                _files.Add(local);
        }
        _previewIndex = 0;
        UpdateCount();
        RenderPreview();
    }

    private void OnPrevImageClick(object? sender, RoutedEventArgs e)
    {
        if (_files.Count <= 1)
            return;
        _previewIndex = (_previewIndex - 1 + _files.Count) % _files.Count;
        RenderPreview();
    }

    private void OnNextImageClick(object? sender, RoutedEventArgs e)
    {
        if (_files.Count <= 1)
            return;
        _previewIndex = (_previewIndex + 1) % _files.Count;
        RenderPreview();
    }

    private void OnRefreshFontsClick(object? sender, RoutedEventArgs e) => LoadFonts();

    private void OnClearClick(object? sender, RoutedEventArgs e)
    {
        _watermarkCleared = true;
        RenderPreview();
        StatusText.Text = _files.Count == 0
            ? _loc["watermark.status_cleared"]
            : _loc.Format("watermark.status_cleared_kept", _files.Count);
    }

    private void OnApplyOverwriteClick(object? sender, RoutedEventArgs e)
    {
        if (_files.Count == 0)
        {
            StatusText.Text = _loc["watermark.status_no_files"];
            return;
        }

        var opts = ReadOptions();
        WatermarkTool.Remember(_preset, opts);
        if (_store.FindPreset(_preset.Id) is { IsWatermarkTool: true } saved)
        {
            WatermarkTool.Remember(saved, opts);
            _store.SaveLibrary();
        }

        var ok = 0;
        var fail = 0;
        foreach (var path in _files)
        {
            try
            {
                byte[] srcBytes = File.ReadAllBytes(path);
                using var src = SKBitmap.Decode(srcBytes);
                if (src is null)
                {
                    fail++;
                    continue;
                }

                var info = new SKImageInfo(src.Width, src.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
                using var surface = SKSurface.Create(info);
                if (surface is null)
                {
                    fail++;
                    continue;
                }

                surface.Canvas.DrawBitmap(src, 0, 0);
                WatermarkComposer.DrawWatermark(surface.Canvas, src.Width, src.Height, opts);

                var ext = Path.GetExtension(path).ToLowerInvariant();
                var format = ext switch
                {
                    ".jpg" or ".jpeg" => SKEncodedImageFormat.Jpeg,
                    ".webp" => SKEncodedImageFormat.Webp,
                    ".bmp" => SKEncodedImageFormat.Bmp,
                    _ => SKEncodedImageFormat.Png,
                };
                var quality = format is SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp ? 92 : 100;

                using var image = surface.Snapshot();
                using var encoded = image.Encode(format, quality);
                var tmp = path + ".wm_tmp";
                File.WriteAllBytes(tmp, encoded.ToArray());
                File.Move(tmp, path, overwrite: true);
                ok++;
            }
            catch
            {
                fail++;
            }
        }

        StatusText.Text = fail == 0
            ? _loc.Format("watermark.status_applied", ok)
            : _loc.Format("watermark.status_applied_partial", ok, fail);
        RenderPreview();
    }

    private void OnDownloadClick(object? sender, RoutedEventArgs e)
    {
        if (_files.Count == 0)
        {
            StatusText.Text = _loc["watermark.status_no_files"];
            return;
        }

        var opts = ReadOptions();
        WatermarkTool.Remember(_preset, opts);
        if (_store.FindPreset(_preset.Id) is { IsWatermarkTool: true } saved)
        {
            WatermarkTool.Remember(saved, opts);
            _store.SaveLibrary();
        }

        foreach (var path in _files)
            _export(path, WatermarkTool.ConversionOf(_preset, _targetFor(path), opts));

        StatusText.Text = _loc.Format("watermark.status_queued", _files.Count);
    }
}
