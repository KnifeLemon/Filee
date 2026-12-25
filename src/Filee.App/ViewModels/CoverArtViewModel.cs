// State of the "Cover art" window (#2260): reads each song's current cover one at a time off the UI thread (keeping
// at most three distinct bitmaps in memory), prepares a chosen replacement picture off the UI thread, and starts a
// same-format conversion for Save (all songs) or Remove (only songs that have a picture).

using System.Globalization;
using System.Security.Cryptography;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.Core.Conversion;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines.Media;
using Microsoft.Extensions.Logging;

namespace Filee.App.ViewModels;

/// <summary>One card in the stacked "Now" preview (130 px square positioned on a canvas).</summary>
public sealed record CoverStackItem(Bitmap Image, double Left, double Top);

/// <summary>State of the Cover art window.</summary>
public sealed partial class CoverArtViewModel : ObservableObject, IDisposable
{
    private const int PreviewDecodeWidth = 480;
    private const int StackCardSize = 130;
    private const int StackCardOffset = 18;
    private const int MaxStackCovers = 3;

    private readonly IReadOnlyList<string> _files;
    private readonly Preset _tool;
    private readonly ILocalizer _loc;
    private readonly UserDataStore _store;
    private readonly Action<IReadOnlyList<string>, Preset> _export;
    private readonly ILogger? _log;
    private readonly Func<string, CancellationToken, Task<EmbeddedCover?>> _readCover;
    private readonly CancellationTokenSource _closing = new();
    private CancellationTokenSource? _choosing;
    private int _choiceId;
    private bool _closed;

    private readonly List<Bitmap> _nowBitmaps = [];
    private List<string> _filesWithCover = [];
    private int _readableCount;
    private int _noneCount;
    private int _distinctCovers;
    private string _firstFormat = "";
    private int _firstWidth;
    private int _firstHeight;

    private PreparedCover? _prepared;
    private string _pictureName = "";
    private string? _errorKey;
    private bool _settingErrorKey;

    /// <summary>Creates the window state, remembers the Replace-original setting, and starts reading current covers.</summary>
    public CoverArtViewModel(
        IReadOnlyList<string> files,
        Preset tool,
        ILocalizer loc,
        UserDataStore store,
        Action<IReadOnlyList<string>, Preset> export,
        ILogger? log = null,
        Func<string, CancellationToken, Task<EmbeddedCover?>>? readCover = null)
    {
        _files = [.. files.DistinctBy(Path.GetFullPath, FileSystemPaths.Comparer)];
        _tool = tool;
        _loc = loc;
        _store = store;
        _export = export;
        _log = log;
        _readCover = readCover ?? CoverEditor.ReadAsync;
        _replaceOriginal = CoverArtTool.ReplacesOriginal(tool);
        FilePath = _files.FirstOrDefault() ?? "";
        FileName = Path.GetFileName(FilePath);
        loc.LanguageChanged += OnLanguageChanged;
        _ = ReadSongsAsync();
    }

    /// <summary>Name of the first song shown in the file bar.</summary>
    public string FileName { get; }

    /// <summary>Full path of the first song, shown as the file bar's tooltip.</summary>
    public string FilePath { get; }

    /// <summary>Extra-songs pill text ("and 1 more song" / "and N more songs"), or empty for one song.</summary>
    public string SongsText => _files.Count <= 1 ? ""
        : _files.Count == 2 ? _loc["cover.and_one"]
        : _loc.Format("cover.and_more", _files.Count - 1);

    /// <summary>Direction arrow between Now and New, mirrored in right-to-left languages.</summary>
    public string Arrow => CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? "←" : "→";

    /// <summary>File picker filter name for pictures.</summary>
    public string PicturesFilterName => _loc["profile.images"];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    [NotifyPropertyChangedFor(nameof(NowCaption), nameof(ShowNoCover), nameof(NowAccessibleName))]
    private bool _isReading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSingleNowCover))]
    private Bitmap? _nowCover;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCoverStack))]
    private IReadOnlyList<CoverStackItem> _stackItems = [];

    [ObservableProperty]
    private double _stackSize;

    /// <summary>True when a single distinct cover fills the Now square.</summary>
    public bool HasSingleNowCover => NowCover is not null;

    /// <summary>True when two or three distinct covers are stacked in the Now square.</summary>
    public bool HasCoverStack => StackItems.Count > 1;

    /// <summary>True once reading finished and none of the readable songs holds a picture.</summary>
    public bool ShowNoCover => !IsReading && _readableCount > 0 && _filesWithCover.Count == 0;

    /// <summary>Bitmaps kept for the Now preview (at most three distinct covers).</summary>
    public IReadOnlyList<Bitmap> NowCovers => _nowBitmaps;

    /// <summary>Caption beneath the Now square; empty while reading.</summary>
    public string NowCaption
    {
        get
        {
            if (IsReading)
                return "";
            if (_readableCount == 0)
                return _loc["error.cover_audio_unreadable"];
            if (_filesWithCover.Count == 0)
                return _loc["cover.no_cover"];
            var sep = _loc["toolbar.chip_tip.name_separator"];
            var noneText = _noneCount == 0 ? null
                : _noneCount == 1 ? _loc["cover.none_one"]
                : _loc.Format("cover.none_many", _noneCount);
            if (_distinctCovers == 1)
            {
                var size = _firstWidth > 0 && _firstHeight > 0 ? Isolated($"{_firstWidth} × {_firstHeight}") : "";
                var head = size.Length > 0 && _firstFormat.Length > 0 ? size + sep + _firstFormat
                    : size.Length > 0 ? size
                    : _firstFormat;
                return noneText is null ? head
                    : head.Length > 0 ? head + sep + noneText
                    : noneText;
            }
            var diff = _loc.Format("cover.different", _distinctCovers);
            return noneText is null ? diff : diff + sep + noneText;
        }
    }

    /// <summary>Accessible name for the Now preview area.</summary>
    public string NowAccessibleName => NowCaption.Length > 0
        ? $"{_loc["cover.now"]}{_loc["toolbar.chip_tip.name_separator"]}{NowCaption}"
        : _loc["cover.now"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave), nameof(NewCaption), nameof(NewShrunkCaption), nameof(NewAccessibleName))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private Bitmap? _picture;

    /// <summary>Caption beneath the New square: supported formats before choosing, or file name and source size after.</summary>
    public string NewCaption => _prepared is null
        ? _loc["cover.formats"]
        : $"{_pictureName}{_loc["toolbar.chip_tip.name_separator"]}{Isolated($"{_prepared.SourceWidth} × {_prepared.SourceHeight}")}";

    /// <summary>Second line under the New square when the chosen picture was shrunk to fit.</summary>
    public string NewShrunkCaption => _prepared is { Shrunk: true }
        ? _loc.Format("cover.large", _prepared.Width, _prepared.Height)
        : "";

    /// <summary>Accessible name for the New preview area.</summary>
    public string NewAccessibleName => _prepared is not null
        ? $"{_loc["cover.new"]}{_loc["toolbar.chip_tip.name_separator"]}{NewCaption}"
        : _loc["cover.new"];

    [ObservableProperty]
    private string _error = "";

    [ObservableProperty]
    private bool _replaceOriginal;

    /// <summary>Whether Save is enabled (a replacement picture has been chosen).</summary>
    public bool CanSave => _prepared is not null;

    /// <summary>Save button label: "Save" for one song, "Save N songs" for an album.</summary>
    public string SaveText => _files.Count == 1 ? _loc["common.save"] : _loc.Format("cover.save_many", _files.Count);

    /// <summary>Raised when the window should close (Cancel or successful Save/Remove).</summary>
    public event Action? CloseRequested;

    private async Task ReadSongsAsync()
    {
        if (_files.Count == 0)
            return;
        IsReading = true;
        var token = _closing.Token;
        var bitmaps = new List<Bitmap>(MaxStackCovers);
        try
        {
            var result = await Task.Run(async () =>
            {
                var hashes = new HashSet<string>(StringComparer.Ordinal);
                var withCover = new List<string>();
                var readable = 0;
                var none = 0;
                var distinct = 0;
                var firstFormat = "";
                var firstWidth = 0;
                var firstHeight = 0;

                foreach (var file in _files)
                {
                    token.ThrowIfCancellationRequested();
                    EmbeddedCover? cover;
                    try
                    {
                        cover = await _readCover(file, token);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex) when (ex is InvalidDataException or ConversionRefusedException or IOException or UnauthorizedAccessException)
                    {
                        _log?.LogInformation(ex, "Could not read the cover of {File}", Path.GetFileName(file));
                        continue;
                    }
                    readable++;
                    if (cover is null)
                    {
                        none++;
                        continue;
                    }
                    withCover.Add(file);
                    var hash = cover.Bytes.Length > 0 ? Convert.ToHexString(SHA256.HashData(cover.Bytes)) : "";
                    if (!hashes.Add(hash))
                        continue;
                    distinct++;
                    if (distinct == 1)
                        (firstWidth, firstHeight, firstFormat) = (cover.Width, cover.Height, cover.Format);
                    if (cover.Bytes.Length > 0 && bitmaps.Count < MaxStackCovers)
                    {
                        if (TryDecodeBitmap(cover.Bytes, cover.Width) is { } bitmap)
                            bitmaps.Add(bitmap);
                    }
                }
                return (withCover, readable, none, distinct, firstFormat, firstWidth, firstHeight);
            }, token);

            if (_closed)
            {
                DisposeBitmaps(bitmaps);
                return;
            }
            _filesWithCover = result.withCover;
            _readableCount = result.readable;
            _noneCount = result.none;
            _distinctCovers = result.distinct;
            _firstFormat = result.firstFormat;
            _firstWidth = result.firstWidth;
            _firstHeight = result.firstHeight;

            DisposeBitmaps(_nowBitmaps);
            _nowBitmaps.AddRange(bitmaps);
            if (_nowBitmaps.Count == 1)
            {
                NowCover = _nowBitmaps[0];
                StackItems = [];
                StackSize = 0;
            }
            else if (_nowBitmaps.Count > 1)
            {
                NowCover = null;
                var count = _nowBitmaps.Count;
                StackSize = StackCardSize + (count - 1) * StackCardOffset;
                var items = new List<CoverStackItem>(count);
                // Back-to-front so the first cover sits on top in the lower-left corner, matching the sketch.
                for (var i = count - 1; i >= 0; i--)
                    items.Add(new CoverStackItem(_nowBitmaps[i], i * StackCardOffset, (count - 1 - i) * StackCardOffset));
                StackItems = items;
            }
            else
            {
                NowCover = null;
                StackItems = [];
                StackSize = 0;
            }
            IsReading = false;
            OnPropertyChanged(nameof(NowCovers));
            OnPropertyChanged(nameof(NowCaption));
            OnPropertyChanged(nameof(ShowNoCover));
            OnPropertyChanged(nameof(NowAccessibleName));
            RemoveCommand.NotifyCanExecuteChanged();
        }
        catch (OperationCanceledException)
        {
            DisposeBitmaps(bitmaps);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            DisposeBitmaps(bitmaps);
            if (_closed)
                return;
            _log?.LogWarning(ex, "Could not read the songs' covers");
            IsReading = false;
            OnPropertyChanged(nameof(NowCaption));
            OnPropertyChanged(nameof(ShowNoCover));
            RemoveCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>
    /// Reads and prepares <paramref name="path"/> off the UI thread. On failure, shows <c>cover.picture_error</c> and
    /// keeps the earlier picture; a newer call supersedes any still loading.
    /// </summary>
    public async Task ChooseAsync(string path)
    {
        if (_closed)
            return;
        var choice = ++_choiceId;
        CancelChoosing();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        _choosing = cts;
        var token = cts.Token;

        Bitmap? decoded = null;
        try
        {
            var prepared = await Task.Run(async () =>
            {
                var p = await CoverEditor.PrepareAsync(path, token);
                token.ThrowIfCancellationRequested();
                decoded = DecodeBitmap(p.Bytes, p.Width);
                return p;
            }, token);

            if (_closed || choice != _choiceId)
            {
                decoded?.Dispose();
                return;
            }
            var old = Picture;
            _prepared = prepared;
            _pictureName = Path.GetFileName(path);
            Picture = decoded;
            decoded = null;
            old?.Dispose();
            ClearError();
        }
        catch (OperationCanceledException) when (_closed || choice != _choiceId)
        {
            decoded?.Dispose();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            decoded?.Dispose();
            if (_closed || choice != _choiceId)
                return;
            _log?.LogInformation(ex, "Could not read picture {File}", Path.GetFileName(path));
            SetError("cover.picture_error");
        }
    }

    /// <summary>Clears the chosen picture.</summary>
    [RelayCommand]
    private void ClearPicture()
    {
        ++_choiceId;
        CancelChoosing();
        var old = Picture;
        _prepared = null;
        _pictureName = "";
        Picture = null;
        old?.Dispose();
        ClearError();
    }

    /// <summary>Queues a conversion with the chosen cover for all songs.</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        if (_prepared is null)
            return;
        ClearError();
        var edit = new CoverEdit
        {
            Bytes = _prepared.Bytes,
            MimeType = _prepared.MimeType,
            Width = _prepared.Width,
            Height = _prepared.Height,
        };
        try
        {
            _export(_files, CoverArtTool.ConversionOf(_tool, edit, ReplaceOriginal));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogError(ex, "Could not start saving the cover");
            SetError("error.conversion_failed");
            return;
        }
        CloseRequested?.Invoke();
    }

    private bool CanRemove() => !IsReading && _filesWithCover.Count > 0;

    /// <summary>Queues removal of every embedded picture for only the songs that have one.</summary>
    [RelayCommand(CanExecute = nameof(CanRemove))]
    private void Remove()
    {
        if (!CanRemove())
            return;
        ClearError();
        try
        {
            _export(_filesWithCover.ToArray(), CoverArtTool.ConversionOf(_tool, new CoverEdit(), ReplaceOriginal));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.LogError(ex, "Could not start removing the cover");
            SetError("error.conversion_failed");
            return;
        }
        CloseRequested?.Invoke();
    }

    /// <summary>Closes the window without starting a conversion.</summary>
    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();

    partial void OnReplaceOriginalChanged(bool value) => Remember();

    partial void OnErrorChanged(string value)
    {
        if (!_settingErrorKey)
            _errorKey = null;
    }

    private void SetError(string key)
    {
        _errorKey = key;
        _settingErrorKey = true;
        try
        {
            Error = _loc[key];
        }
        finally
        {
            _settingErrorKey = false;
        }
    }

    private void ClearError()
    {
        _errorKey = null;
        Error = "";
    }

    /// <summary>Keeps "Replace the original" in the tool, as given to this window and as saved, and writes the library.</summary>
    private void Remember()
    {
        CoverArtTool.Remember(_tool, ReplaceOriginal);
        if (_store.FindPreset(_tool.Id) is not { IsCoverArtTool: true } saved)
            return;
        CoverArtTool.Remember(saved, ReplaceOriginal);
        try
        {
            _store.SaveLibrary();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.LogWarning(ex, "Could not remember Replace the original");
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(SongsText));
        OnPropertyChanged(nameof(Arrow));
        OnPropertyChanged(nameof(PicturesFilterName));
        OnPropertyChanged(nameof(NowCaption));
        OnPropertyChanged(nameof(NowAccessibleName));
        OnPropertyChanged(nameof(NewCaption));
        OnPropertyChanged(nameof(NewShrunkCaption));
        OnPropertyChanged(nameof(NewAccessibleName));
        OnPropertyChanged(nameof(SaveText));
        if (_errorKey is { } key)
            SetError(key);
    }

    private static Bitmap DecodeBitmap(byte[] bytes, int width)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var targetWidth = width is > 0 and < PreviewDecodeWidth ? width : PreviewDecodeWidth;
        return Bitmap.DecodeToWidth(stream, targetWidth);
    }

    private static Bitmap? TryDecodeBitmap(byte[] bytes, int width)
    {
        try
        {
            return DecodeBitmap(bytes, width);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static string Isolated(string text) =>
        CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? $"\u2066{text}\u2069" : text;

    private static void DisposeBitmaps(List<Bitmap> bitmaps)
    {
        foreach (var bitmap in bitmaps)
            bitmap.Dispose();
        bitmaps.Clear();
    }

    private void CancelChoosing()
    {
        if (_choosing is null)
            return;
        _choosing.Cancel();
        _choosing.Dispose();
        _choosing = null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        var wasOpen = !_closed;
        _closed = true;
        if (wasOpen)
        {
            CancelChoosing();
            _closing.Cancel();
            _closing.Dispose();
        }
        _loc.LanguageChanged -= OnLanguageChanged;
        Picture?.Dispose();
        Picture = null;
        NowCover = null;
        StackItems = [];
        DisposeBitmaps(_nowBitmaps);
    }
}
