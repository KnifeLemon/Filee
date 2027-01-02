// State of the "Develop RAW" window (#1551): one camera RAW at a time, its preview developed live with the Camera RAW
// settings (the RAW read once, scaled down, then each slider on a copy: RawPreview), before, split or after; the
// settings, one for all pictures or one each. Opened two ways: by a preset that adjusts each picture (each Save starts
// that picture's conversion, in the toast like any other), or from the preset editor's Camera RAW card on a RAW the
// user chose (Use these settings gives them back to the editor; nothing is converted).

using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.App.Controls;
using Filee.App.Services;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines.Magick;
using Microsoft.Extensions.Logging;

namespace Filee.App.ViewModels;

/// <summary>How the preview shows the picture: as it is converted today, half and half, or with the settings.</summary>
public enum RawCompare
{
    Before,
    Split,
    After,
}

/// <summary>
/// One slider of the "Develop RAW" card: its name, range and value, which it reads from and writes to the settings
/// shown.
/// </summary>
public sealed partial class RawSlider : ObservableObject
{
    private readonly Func<RawDevelopOptions, double> _get;
    private readonly Action<RawDevelopOptions, double> _set;
    private readonly Func<double, string> _text;
    private bool _showing;

    internal RawSlider(string key, double minimum, double maximum, double step, Func<RawDevelopOptions, double> get,
        Action<RawDevelopOptions, double> set, Func<double, string> text)
    {
        (Key, Minimum, Maximum, Step, _get, _set, _text) = (key, minimum, maximum, step, get, set, text);
    }

    /// <summary>The name's key in the language files (raw.exposure).</summary>
    internal string Key { get; }

    public double Minimum { get; }
    public double Maximum { get; }

    /// <summary>The smallest step (the arrow keys); Page Up and Page Down move ten.</summary>
    public double Step { get; }

    public double LargeStep => Step * 10;

    [ObservableProperty] private string _label = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text))]
    private double _value;

    /// <summary>The value as shown beside the name: +5, −0.50 EV, 40.</summary>
    public string Text => TextOf(Value);

    internal string TextOf(double value) => _text(value);

    /// <summary>Moved by the user (not by <see cref="Show"/>).</summary>
    internal event Action<RawSlider>? Moved;

    /// <summary>Shows the value of <paramref name="options"/> without taking it as a move.</summary>
    internal void Show(RawDevelopOptions options)
    {
        _showing = true;
        try
        {
            Value = _get(options);
        }
        finally
        {
            _showing = false;
        }
    }

    internal double ValueIn(RawDevelopOptions options) => _get(options);

    internal void WriteTo(RawDevelopOptions options) => _set(options, Value);

    partial void OnValueChanged(double value)
    {
        if (!_showing)
            Moved?.Invoke(this);
    }
}

public sealed partial class RawDevelopViewModel : ObservableObject, IDisposable
{
    /// <summary>
    /// The preview's longer side, in pixels (judgement: sharp on a large window at 2×). On it a tone or colour slider
    /// redraws in about 20 ms, noise reduction or sharpening adds about 100 ms each (measured on real NEF, ARW and CR3
    /// files with single-threaded ImageMagick, listed in #1551's PR); the latest change is shown, so a drag never
    /// queues.
    /// </summary>
    internal const uint PreviewSide = 1600;

    /// <summary>The demosaicing methods offered, in this order, with the names LibRaw gives them.</summary>
    private static readonly (RawDemosaic Method, string Name)[] DemosaicNames =
    [
        (RawDemosaic.Ahd, "AHD"), (RawDemosaic.ModifiedAhd, "AAHD"), (RawDemosaic.Dht, "DHT"), (RawDemosaic.Dcb, "DCB"),
        (RawDemosaic.Ppg, "PPG"), (RawDemosaic.Vng, "VNG"), (RawDemosaic.Linear, "Linear"),
    ];

    /// <summary>What a conversion without the settings reads the RAW with.</summary>
    private static readonly (RawPicture, RawWhiteBalance, RawDemosaic) NeutralKey = RawPreview.DecodeKey(new RawDevelopOptions());

    private readonly IReadOnlyList<string> _files;
    private readonly ILocalizer _loc;
    private readonly ILogger? _log;
    private readonly Func<string, RawDevelopOptions, RawPreviewPicture> _decode;

    /// <summary>
    /// For a conversion: the preset each picture converts with, the library it is kept in, and the start.
    /// </summary>
    private readonly Preset? _preset;
    private readonly UserDataStore? _store;
    private readonly Action<string, Preset>? _export;

    /// <summary>From the preset editor: where the settings go back.</summary>
    private readonly Action<RawDevelopOptions>? _use;

    /// <summary>The settings of each picture: all the same object while <see cref="SameSettings"/> is on.</summary>
    private readonly RawDevelopOptions[] _settings;

    /// <summary>How each picture went: saved, skipped or failed (none yet while it is open).</summary>
    private readonly CropItemState?[] _outcomes;

    private bool _closed, _syncing, _rendering;

    /// <summary>Asked for by each change; the render loop shows only the latest.</summary>
    private int _wanted;

    /// <summary>The file <see cref="_neutral"/> and <see cref="_decoded"/> are of.</summary>
    private int _readIndex = -1;

    /// <summary>
    /// The RAW read as a conversion without the settings reads it: the before picture, and the after's too while LibRaw
    /// is told nothing else.
    /// </summary>
    private RawPreviewPicture? _neutral;

    /// <summary>
    /// The RAW read with another white balance, demosaicing or the camera's JPEG, and what it was read with.
    /// </summary>
    private RawPreviewPicture? _decoded;
    private (RawPicture, RawWhiteBalance, RawDemosaic) _decodedKey;

    /// <summary>The file has no camera JPEG of the picture's size: asking for it reads the RAW as without it.</summary>
    private bool _noCameraJpeg;

    /// <summary>The picture whose preview is shown (after its first one), so Save saves what was seen.</summary>
    private int _shownIndex = -1;

    /// <summary>
    /// The window converts each picture with <paramref name="preset"/> through <paramref name="export"/> (Save &amp;
    /// next). <paramref name="decode"/> reads a RAW for the preview (tests count the reads).
    /// </summary>
    internal RawDevelopViewModel(IReadOnlyList<string> files, Preset preset, ILocalizer loc, UserDataStore store,
        Action<string, Preset> export, ILogger? log = null, Func<string, RawDevelopOptions, RawPreviewPicture>? decode = null)
        : this(files, preset.Image.RawSettings, loc, log, decode)
    {
        (_preset, _store, _export) = (preset, store, export);
    }

    /// <summary>
    /// The window sets the preset editor's settings on one RAW (<paramref name="file"/>): Use these settings gives them
    /// to <paramref name="use"/>.
    /// </summary>
    internal RawDevelopViewModel(string file, RawDevelopOptions settings, ILocalizer loc, Action<RawDevelopOptions> use, ILogger? log = null)
        : this([file], settings, loc, log, null)
    {
        _use = use;
    }

    private RawDevelopViewModel(IReadOnlyList<string> files, RawDevelopOptions settings, ILocalizer loc, ILogger? log,
        Func<string, RawDevelopOptions, RawPreviewPicture>? decode)
    {
        _files = files;
        _loc = loc;
        _log = log;
        _decode = decode ?? ((path, options) => RawPreview.Decode(path, options, PreviewSide));
        var first = settings.Clone();
        _settings = [.. files.Select(_ => first)];
        _outcomes = new CropItemState?[files.Count];
        _hasMultipleFiles = files.Count > 1;
        DemosaicMethods = [.. DemosaicNames.Select(m => new Choice<RawDemosaic>(m.Method, m.Name))];
        _demosaic = DemosaicMethods[0];
        var sliders = NewSliders();
        (WhiteBalanceSliders, ToneSliders, ColourSliders, DetailSliders) = (sliders[0], sliders[1], sliders[2], sliders[3]);
        foreach (var slider in Sliders)
            slider.Moved += moved => Change(moved.WriteTo);
        NameSliders();
        loc.LanguageChanged += OnLanguageChanged;
        _ = LoadFileAsync(0);
    }

    /// <summary>The sliders, in the card's groups: white balance, tone, colour, detail.</summary>
    private static RawSlider[][] NewSliders()
    {
        static RawSlider Adjust(string key, Func<RawDevelopOptions, int> get, Action<RawDevelopOptions, int> set) =>
            new(key, -RawDevelopOptions.MaxAdjust, RawDevelopOptions.MaxAdjust, 1, o => get(o), (o, v) => set(o, (int)Math.Round(v)),
                v => Signed((int)Math.Round(v)));
        static RawSlider Detail(string key, Func<RawDevelopOptions, int> get, Action<RawDevelopOptions, int> set) =>
            new(key, 0, RawDevelopOptions.MaxDetail, 1, o => get(o), (o, v) => set(o, (int)Math.Round(v)),
                v => ((int)Math.Round(v)).ToString(CultureInfo.CurrentCulture));
        return
        [
            [
                Adjust("raw.temperature", o => o.Temperature, (o, v) => o.Temperature = v),
                Adjust("raw.tint", o => o.Tint, (o, v) => o.Tint = v),
            ],
            [
                new("raw.exposure", -RawDevelopOptions.MaxExposure, RawDevelopOptions.MaxExposure, 0.05, o => o.Exposure,
                    (o, v) => o.Exposure = v, ExposureLabel),
                Adjust("raw.contrast", o => o.Contrast, (o, v) => o.Contrast = v),
                Adjust("raw.highlights", o => o.Highlights, (o, v) => o.Highlights = v),
                Adjust("raw.shadows", o => o.Shadows, (o, v) => o.Shadows = v),
                Adjust("raw.whites", o => o.Whites, (o, v) => o.Whites = v),
                Adjust("raw.blacks", o => o.Blacks, (o, v) => o.Blacks = v),
            ],
            [Adjust("raw.saturation", o => o.Saturation, (o, v) => o.Saturation = v)],
            [
                Detail("raw.sharpening", o => o.Sharpening, (o, v) => o.Sharpening = v),
                Detail("raw.noise_reduction", o => o.NoiseReduction, (o, v) => o.NoiseReduction = v),
            ],
        ];
    }

    /// <summary>Opened from the preset editor: one picture, its settings go back to the editor.</summary>
    public bool IsForPreset => _use is not null;

    /// <summary>The settings shown, of the picture shown.</summary>
    internal RawDevelopOptions Current => _settings[CurrentIndex];

    public IReadOnlyList<RawSlider> WhiteBalanceSliders { get; }
    public IReadOnlyList<RawSlider> ToneSliders { get; }
    public IReadOnlyList<RawSlider> ColourSliders { get; }
    public IReadOnlyList<RawSlider> DetailSliders { get; }

    private IEnumerable<RawSlider> Sliders => [.. WhiteBalanceSliders, .. ToneSliders, .. ColourSliders, .. DetailSliders];

    /// <summary>The slider of <paramref name="key"/> (raw.exposure).</summary>
    internal RawSlider Slider(string key) => Sliders.Single(s => s.Key == key);

    public IReadOnlyList<Choice<RawDemosaic>> DemosaicMethods { get; }

    [ObservableProperty] private int _currentIndex;
    [ObservableProperty] private string _currentFileName = "";
    [ObservableProperty] private string _counterText = "";
    [ObservableProperty] private bool _hasMultipleFiles;

    /// <summary>The picture as a conversion without these settings gives it.</summary>
    [ObservableProperty] private Bitmap? _beforeImage;

    /// <summary>The picture with the settings shown.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private Bitmap? _afterImage;

    /// <summary>The RAW is being read (the first time, or again for another white balance or demosaicing).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReadingText))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private bool _isReading = true;

    /// <summary>The centred pill while the picture is being read, in the shared compare control (#2092).</summary>
    public string? ReadingText => IsReading ? _loc["raw.reading"] : null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBefore), nameof(IsSplit), nameof(IsAfter))]
    private RawCompare _compare = RawCompare.Split;

    /// <summary>Where the split is, from 0 (all after) to 1 (all before), from the left.</summary>
    [ObservableProperty] private double _splitPosition = 0.5;

    /// <summary>Fit, 100 % or 200 %: one picture pixel per screen pixel at 100 %.</summary>
    [ObservableProperty] private CompareZoom _zoom;

    public bool IsBefore => Compare == RawCompare.Before;
    public bool IsSplit => Compare == RawCompare.Split;
    public bool IsAfter => Compare == RawCompare.After;

    [ObservableProperty] private bool _sameSettings = true;
    [ObservableProperty] private string _statusNotice = "";

    /// <summary>
    /// The notice is a problem (a picture that can't be read, a preset that can't be saved), shown as one.
    /// </summary>
    [ObservableProperty] private bool _statusIsProblem;

    partial void OnStatusNoticeChanged(string value) => StatusIsProblem = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSliders))]
    private bool _isCameraJpeg;

    /// <summary>
    /// The camera's JPEG was asked for but this file has none of the picture's size: its RAW is shown.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSliders))]
    private bool _cameraJpegMissing;

    [ObservableProperty] private bool _isAutoWhiteBalance;

    [ObservableProperty] private Choice<RawDemosaic> _demosaic;

    /// <summary>The sliders apply: the RAW is developed (asked for, or the camera's JPEG is missing).</summary>
    public bool ShowsSliders => !IsCameraJpeg || CameraJpegMissing;

    /// <summary>A both-ways slider's value: +5, 0, −5.</summary>
    internal static string Signed(int value) =>
        value > 0 ? $"+{value}" : value < 0 ? $"−{-value}" : "0";

    /// <summary>An exposure: +0.50 EV, 0 EV, −1.25 EV (in the user's digits and decimal mark).</summary>
    internal static string ExposureLabel(double value)
    {
        var text = Math.Abs(value).ToString("0.00", CultureInfo.CurrentCulture);
        return value > 0 ? $"+{text} EV" : value < 0 ? $"−{text} EV" : "0 EV";
    }

    /// <summary>
    /// <paramref name="options"/> (a preset's, within their ranges) in a line, as the preset editor shows them: "Auto
    /// white balance · Exposure +0.50 EV · Contrast +30 · AAHD", only what changes something.
    /// </summary>
    internal static string SettingsLine(RawDevelopOptions options, ILocalizer loc)
    {
        var parts = new List<string>();
        if (options.WhiteBalance == RawWhiteBalance.Auto)
            parts.Add(loc["raw.summary_auto_wb"]);
        foreach (var slider in NewSliders().SelectMany(group => group))
        {
            if (slider.ValueIn(options) is var value && value != 0)
                parts.Add($"{loc[slider.Key]} {LocalizationService.LeftToRight(slider.TextOf(value))}"); // "+30", not "30+"
        }
        if (options.Demosaic != RawDemosaic.Ahd)
            parts.Add(DemosaicNames.First(m => m.Method == options.Demosaic).Name);
        return parts.Count == 0 ? loc["raw.summary_none"] : string.Join(" · ", parts);
    }

    public string SaveText => IsForPreset ? _loc["raw.use_settings"]
        : _loc[CurrentIndex < _files.Count - 1 ? "background.save_next" : "background.save"];

    /// <summary>All pictures are done and some could not be opened or saved: the summary shows until closed.</summary>
    [ObservableProperty] private bool _isFinished;

    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private int _doneCount;
    [ObservableProperty] private int _skippedCount;
    [ObservableProperty] private int _failedCount;
    public ObservableCollection<string> Problems { get; } = [];

    /// <summary>The picture each line of <see cref="Problems"/> is about, in the same order.</summary>
    private readonly List<int> _problemFiles = [];

    public event Action? CloseRequested;

    // ───────── Settings ─────────

    partial void OnIsCameraJpegChanged(bool value) => Change(o => o.Picture = value ? RawPicture.CameraJpeg : RawPicture.Develop);
    partial void OnIsAutoWhiteBalanceChanged(bool value) => Change(o => o.WhiteBalance = value ? RawWhiteBalance.Auto : RawWhiteBalance.AsShot);

    partial void OnDemosaicChanged(Choice<RawDemosaic>? oldValue, Choice<RawDemosaic> newValue)
    {
        if (!Choices.Restore(oldValue, newValue, v => Demosaic = v))
            Change(o => o.Demosaic = newValue.Value);
    }

    /// <summary>Takes a change of the controls into the settings shown, within their ranges.</summary>
    private void Change(Action<RawDevelopOptions> change)
    {
        if (_syncing)
            return;
        var next = Current.Clone();
        change(next);
        Store(next.Clamped());
    }

    /// <summary>
    /// The settings of the picture shown, or of every picture while <see cref="SameSettings"/> is on.
    /// </summary>
    private void Store(RawDevelopOptions settings)
    {
        if (SameSettings)
            Array.Fill(_settings, settings);
        else
            _settings[CurrentIndex] = settings;
        StatusNotice = "";
        Render();
    }

    /// <summary>
    /// Turning "same settings" on gives every picture the settings of the one shown; off, each its own copy.
    /// </summary>
    partial void OnSameSettingsChanged(bool value)
    {
        for (var i = 0; i < _settings.Length; i++)
            _settings[i] = value ? Current : Current.Clone();
    }

    /// <summary>Shows <see cref="Current"/> on the controls without taking them as changes.</summary>
    private void ShowSettings()
    {
        var o = Current;
        _syncing = true;
        try
        {
            IsCameraJpeg = o.Picture == RawPicture.CameraJpeg;
            IsAutoWhiteBalance = o.WhiteBalance == RawWhiteBalance.Auto;
            Demosaic = DemosaicMethods.First(m => m.Value == o.Demosaic);
            foreach (var slider in Sliders)
                slider.Show(o);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void NameSliders()
    {
        foreach (var slider in Sliders)
            slider.Label = _loc[slider.Key];
    }

    [RelayCommand]
    private void SetCompare(RawCompare compare) => Compare = compare;

    [RelayCommand]
    private void SetPicture(RawPicture picture) => IsCameraJpeg = picture == RawPicture.CameraJpeg;

    [RelayCommand]
    private void SetWhiteBalance(RawWhiteBalance balance) => IsAutoWhiteBalance = balance == RawWhiteBalance.Auto;

    /// <summary>
    /// Back to the settings that change nothing (as converted without them); the picture chosen stays, as the card's
    /// Reset leaves it.
    /// </summary>
    [RelayCommand]
    private void Reset()
    {
        Store(new RawDevelopOptions { Picture = Current.Picture });
        ShowSettings();
    }

    // ───────── Pictures and the preview ─────────

    /// <summary>
    /// Opens picture <paramref name="index"/>; past the last one, closes, or shows the summary when a picture could not
    /// be opened or saved.
    /// </summary>
    public Task LoadFileAsync(int index)
    {
        if (_closed)
            return Task.CompletedTask;
        if (index >= _files.Count)
        {
            Finish();
            return Task.CompletedTask;
        }
        CurrentIndex = index;
        CurrentFileName = Path.GetFileName(_files[index]);
        CounterText = _loc.Format("crop.page_counter", index + 1, _files.Count);
        OnPropertyChanged(nameof(SaveText));
        ShowSettings();
        // The last picture's before and after aren't shown under this one's name while it is read.
        var (before, after) = (BeforeImage, AfterImage);
        (BeforeImage, AfterImage, CameraJpegMissing) = (null, null, false);
        before?.Dispose();
        after?.Dispose();
        return Render();
    }

    /// <summary>
    /// Shows the picture with the settings: reads the RAW when it isn't read yet for them, then develops a copy. Only
    /// one runs at a time; changes meanwhile are shown when it is done, the latest only.
    /// </summary>
    private Task Render()
    {
        _wanted++;
        return _rendering ? Task.CompletedTask : RenderLoopAsync();
    }

    private async Task RenderLoopAsync()
    {
        _rendering = true;
        int? failed = null;
        var index = CurrentIndex;
        try
        {
            while (!_closed)
            {
                var wanted = _wanted;
                index = CurrentIndex;
                var options = Current.Clone();
                if (ReadFor(index, options) is not { } read)
                {
                    IsReading = true;
                    await ReadAsync(index, options);
                    continue; // the settings may have changed while it was read
                }
                var after = await Task.Run(() =>
                {
                    using var developed = RawPreview.Develop(read, options);
                    return HideService.ToBitmap(developed);
                });
                if (_closed || wanted != _wanted)
                {
                    after.Dispose();
                    continue;
                }
                _shownIndex = index;
                var old = AfterImage;
                AfterImage = after;
                old?.Dispose();
                CameraJpegMissing = options.Picture == RawPicture.CameraJpeg && !read.IsCameraJpeg;
                IsReading = false;
                break;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogInformation(ex, "Could not open {File} to develop it", Path.GetFileName(_files[index]));
            failed = index;
            AddProblem(index, ex is NotSupportedException ? "error.unsupported_source" : "error.conversion_failed");
        }
        finally
        {
            _rendering = false;
            if (_closed)
                DisposePictures();
        }
        if (failed is not { } at)
            return;
        if (IsForPreset)
            IsReading = false;
        else
            await LoadFileAsync(at + 1);
    }

    /// <summary>
    /// What LibRaw is told for <paramref name="options"/>; the camera's JPEG of a file that has none is the RAW.
    /// </summary>
    private (RawPicture, RawWhiteBalance, RawDemosaic) KeyOf(RawDevelopOptions options)
    {
        var (picture, balance, demosaic) = RawPreview.DecodeKey(options);
        return (picture == RawPicture.CameraJpeg && _noCameraJpeg ? RawPicture.Develop : picture, balance, demosaic);
    }

    /// <summary>
    /// The RAW of file <paramref name="index"/> as read for <paramref name="options"/>, when it is read.
    /// </summary>
    private RawPreviewPicture? ReadFor(int index, RawDevelopOptions options)
    {
        if (_readIndex != index || _neutral is null)
            return null;
        var key = KeyOf(options);
        return key == NeutralKey ? _neutral : _decodedKey == key ? _decoded : null;
    }

    /// <summary>
    /// Reads file <paramref name="index"/> for <paramref name="options"/>: as without the settings (before) when that
    /// isn't read yet, then with what LibRaw is told when that is something else. One after the other, not at once:
    /// each is a full-size decode, so a large RAW never has two in memory together.
    /// </summary>
    private async Task ReadAsync(int index, RawDevelopOptions options)
    {
        var path = _files[index];
        if (_readIndex != index)
        {
            DisposeRead();
            (_readIndex, _noCameraJpeg) = (index, false);
        }
        (RawPreviewPicture Picture, Bitmap Bitmap)? neutral = null;
        RawPreviewPicture? read = null;
        try
        {
            if (_neutral is null)
                neutral = await Task.Run(() => ReadBefore(path));
            if (KeyOf(options) != NeutralKey && !_closed)
                read = await Task.Run(() => _decode(path, options));
        }
        catch
        {
            if (neutral is { } before)
                DisposeBefore(before);
            throw;
        }
        if (_closed)
        {
            if (neutral is { } before)
                DisposeBefore(before);
            read?.Dispose();
            return;
        }
        if (neutral is { } shown)
        {
            _neutral = shown.Picture;
            var oldBefore = BeforeImage;
            BeforeImage = shown.Bitmap;
            oldBefore?.Dispose();
        }
        if (read is null)
            return;
        if (options.Picture == RawPicture.CameraJpeg && !read.IsCameraJpeg)
            _noCameraJpeg = true;
        var key = KeyOf(options);
        if (key == NeutralKey)
        {
            read.Dispose(); // the same picture as before's
            return;
        }
        var oldRead = _decoded;
        (_decoded, _decodedKey) = (read, key);
        oldRead?.Dispose();
    }

    private (RawPreviewPicture Picture, Bitmap Bitmap) ReadBefore(string path)
    {
        var picture = _decode(path, new RawDevelopOptions());
        try
        {
            return (picture, HideService.ToBitmap(picture.Picture));
        }
        catch
        {
            picture.Dispose();
            throw;
        }
    }

    private static void DisposeBefore((RawPreviewPicture Picture, Bitmap Bitmap) before)
    {
        before.Picture.Dispose();
        before.Bitmap.Dispose();
    }

    private bool CanSave() => !IsFinished && !IsReading && AfterImage is not null && _shownIndex == CurrentIndex;

    /// <summary>
    /// For a conversion: starts the picture's conversion with its settings (shown in the toast) and opens the next or
    /// closes. From the preset editor: gives the settings back and closes.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        var settings = Current.Clone();
        if (IsForPreset)
        {
            _use!(settings);
            Close();
            return;
        }
        try
        {
            _export!(_files[CurrentIndex], AskedRaw.Apply(_preset!, settings));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogError(ex, "Could not start converting {File}", CurrentFileName);
            AddProblem(CurrentIndex, "error.conversion_failed");
            return;
        }
        _outcomes[CurrentIndex] = CropItemState.Done;
        ClearProblems(CurrentIndex); // a save that failed before and has now started isn't a problem any more
        await LoadFileAsync(CurrentIndex + 1);
    }

    [RelayCommand]
    private async Task SkipAsync()
    {
        if (IsFinished || IsForPreset || IsReading) // as Add background's: the picture read is the one skipped
            return;
        _outcomes[CurrentIndex] ??= CropItemState.Skipped;
        await LoadFileAsync(CurrentIndex + 1);
    }

    /// <summary>
    /// Keeps the settings shown in the preset, so its next conversions (watch folders and the command line too) start
    /// from them; it still asks for each picture. When the library can't be written, the preset stays as it was.
    /// </summary>
    [RelayCommand]
    private void SaveToPreset()
    {
        if (_preset is null || _store is null)
            return;
        var settings = Current.IsNeutral ? null : Current.Clone();
        var saved = _store.FindPreset(_preset.Id) is { } found && !ReferenceEquals(found, _preset) ? found : null;
        var (running, kept) = (_preset.Image.Raw, saved?.Image.Raw);
        _preset.Image.Raw = settings;
        if (saved is not null)
            saved.Image.Raw = settings?.Clone();
        try
        {
            _store.SaveLibrary();
            StatusNotice = _loc.Format("raw.saved_to_preset", _loc.DisplayName(saved ?? _preset));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.LogWarning(ex, "Could not save the Camera RAW settings to the preset");
            _preset.Image.Raw = running;
            if (saved is not null)
                saved.Image.Raw = kept;
            StatusNotice = _loc.Format("presets.save_failed", ex.Message);
            StatusIsProblem = true;
        }
    }

    /// <summary>
    /// A picture saved after all: what went wrong with it before is no failure any more, and goes from the notice; any
    /// other notice stays as it is.
    /// </summary>
    private void ClearProblems(int index)
    {
        for (var i = _problemFiles.Count - 1; i >= 0; i--)
        {
            if (_problemFiles[i] != index)
                continue;
            if (StatusIsProblem && StatusNotice == Problems[i])
                (StatusNotice, StatusIsProblem) = ("", false);
            _problemFiles.RemoveAt(i);
            Problems.RemoveAt(i);
        }
    }

    private void AddProblem(int index, string key)
    {
        _outcomes[index] = CropItemState.Failed;
        var line = $"{Path.GetFileName(_files[index])}: {_loc[key]}";
        Problems.Add(line);
        _problemFiles.Add(index);
        StatusNotice = line;
        StatusIsProblem = true;
    }

    /// <summary>
    /// Closes after the last picture, or stays open on the summary when a picture could not be opened or saved.
    /// </summary>
    private void Finish()
    {
        if (Problems.Count == 0)
        {
            Close();
            return;
        }
        FailedCount = _outcomes.Count(o => o == CropItemState.Failed);
        DoneCount = _outcomes.Count(o => o == CropItemState.Done);
        SkippedCount = _outcomes.Count(o => o == CropItemState.Skipped);
        Summary = _loc.Format("toast.done_errors", FailedCount, _files.Count);
        StatusNotice = "";
        IsReading = false;
        IsFinished = true;
    }

    /// <summary>Closes; the pictures not saved yet aren't converted, and from the editor nothing changes.</summary>
    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        CounterText = _loc.Format("crop.page_counter", CurrentIndex + 1, _files.Count);
        OnPropertyChanged(nameof(SaveText));
        NameSliders();
    }

    private void DisposeRead()
    {
        _neutral?.Dispose();
        _decoded?.Dispose();
        (_neutral, _decoded, _decodedKey) = (null, null, default);
    }

    private void DisposePictures()
    {
        DisposeRead();
        BeforeImage?.Dispose();
        BeforeImage = null;
        AfterImage?.Dispose();
        AfterImage = null;
    }

    public void Dispose()
    {
        _closed = true;
        _loc.LanguageChanged -= OnLanguageChanged;
        // A read still running disposes them when it ends (it is using them).
        if (!_rendering)
            DisposePictures();
    }
}
