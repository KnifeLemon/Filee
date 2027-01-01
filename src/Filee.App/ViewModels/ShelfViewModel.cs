// The floating Shelf panel's state: rows, selection, localized labels, commands and lazy thumbnails.

using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.App.Services;
using Filee.Core.Files;
using Filee.Core.Localization;
using Filee.Core.Settings;

namespace Filee.App.ViewModels;

public sealed partial class ShelfViewModel : ObservableObject
{
    private const int MaxThumbnailsPerPass = 60;

    private readonly ShelfService _service;
    private readonly UserDataStore _store;
    private readonly ILocalizer _loc;
    private readonly SemaphoreSlim _loadGate = new(2, 2);
    private CancellationTokenSource _loads = new();

    public ObservableCollection<ShelfRowViewModel> Rows { get; } = [];

    [ObservableProperty] private string _title = "Shelf";
    [ObservableProperty] private string _countText = "";
    [ObservableProperty] private string _emptyText = "";
    [ObservableProperty] private string _hintText = "";
    [ObservableProperty] private string _clearText = "";
    [ObservableProperty] private string _undoText = "";
    [ObservableProperty] private string _closeText = "";
    [ObservableProperty] private string _pinText = "";
    [ObservableProperty] private string _missingText = "";
    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _isPinned = true;

    public bool HasRows => Rows.Count > 0;

    public ShelfViewModel(ShelfService service, UserDataStore store, ILocalizer loc)
    {
        _service = service;
        _store = store;
        _loc = loc;
    }

    public void RefreshStrings()
    {
        Title = _loc["shelf.title"];
        CountText = _loc.Format("shelf.count", Rows.Count);
        EmptyText = _loc["shelf.empty"];
        HintText = _loc["shelf.hint"];
        ClearText = _loc["shelf.clear"];
        UndoText = _loc["shelf.undo"];
        CloseText = _loc["shelf.close"];
        PinText = _loc["shelf.pin"];
        MissingText = _loc["shelf.not_found"];
        IsPinned = _store.Settings.ShelfPinned;
        CanUndo = _service.Shelf.CanUndo;
        foreach (var row in Rows)
        {
            row.Update(MissingText);
            row.RemoveTip = _loc["shelf.remove"];
        }
        OnPropertyChanged(nameof(HasRows));
    }

    /// <summary>Brings the view's rows in line with the Shelf, keeping row objects (and their thumbnails) where possible.</summary>
    public void RefreshRows()
    {
        _loads.Cancel();
        _loads = new CancellationTokenSource();
        var existing = Rows.ToDictionary(row => row.Item.Id);
        var wanted = _service.Shelf.Items;
        for (var i = Rows.Count - 1; i >= 0; i--)
            if (wanted.All(item => item.Id != Rows[i].Item.Id))
                Rows.RemoveAt(i);
        for (var i = 0; i < wanted.Count; i++)
        {
            var item = wanted[i];
            if (!existing.TryGetValue(item.Id, out var row))
            {
                row = new ShelfRowViewModel(item, RemoveRow);
                existing[item.Id] = row;
            }
            row.Update(MissingText);
            row.RemoveTip = _loc["shelf.remove"];
            if (i < Rows.Count && Rows[i] == row)
                continue;
            var at = Rows.IndexOf(row);
            if (at >= 0)
                Rows.Move(at, i);
            else
                Rows.Insert(i, row);
        }
        RefreshStrings();
        OnPropertyChanged(nameof(HasRows));
    }

    /// <summary>Starts decoding thumbnails for visible rows (and a few neighbours) off the UI thread.</summary>
    public void LoadThumbnails(IEnumerable<ShelfRowViewModel> visible)
    {
        var token = _loads.Token;
        var preferred = visible.ToList();
        var candidates = preferred.Concat(Rows)
            .Where(row => !row.Missing && row.Thumbnail is null && !row.ThumbnailPending
                && HistoryThumbnails.CanShow(row.FullPath))
            .Distinct()
            .Take(MaxThumbnailsPerPass)
            .ToList();
        foreach (var row in candidates)
        {
            row.ThumbnailPending = true;
            _ = LoadOneAsync(row, token);
        }
    }

    private async Task LoadOneAsync(ShelfRowViewModel row, CancellationToken token)
    {
        try
        {
            await _loadGate.WaitAsync(token);
            try
            {
                var path = row.FullPath;
                var bitmap = await Task.Run(() => HistoryThumbnails.Load(path), token);
                Dispatcher.UIThread.Post(() =>
                {
                    row.ThumbnailPending = false;
                    if (!token.IsCancellationRequested && row.Item.Path == path && !row.Missing)
                        row.Thumbnail = bitmap;
                });
            }
            finally
            {
                _loadGate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            Dispatcher.UIThread.Post(() => row.ThumbnailPending = false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Dispatcher.UIThread.Post(() => row.ThumbnailPending = false);
        }
    }

    private void RemoveRow(ShelfRowViewModel row) => _service.Remove(row.Item.Id);

    private void RemoveSelected(IReadOnlyList<ShelfRowViewModel> selected) =>
        _service.Remove(selected.Select(row => row.Item.Id));

    [RelayCommand]
    private void Clear() => _service.Clear();

    [RelayCommand]
    private void Undo() => _service.Undo();

    [RelayCommand]
    private void Close() => _service.Hide();

    [RelayCommand]
    private void TogglePin() => _service.TogglePin();

    /// <summary>Calls <see cref="RemoveSelected(IReadOnlyList{ShelfRowViewModel})"/> with the selected rows.</summary>
    public void RemoveSelected(System.Collections.IEnumerable? selected) =>
        RemoveSelected(selected?.Cast<object>().OfType<ShelfRowViewModel>().ToList() ?? []);

    public void Dispose()
    {
        _loads.Cancel();
        _loads.Dispose();
        _loadGate.Dispose();
    }
}
