// The Home card for an interrupted conversion and the file statuses it shows on demand.

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.Core.Conversion;
using Filee.Core.Localization;

namespace Filee.App.ViewModels.Pages;

/// <summary>One saved batch and its current recovery options.</summary>
public sealed partial class InterruptedBatchViewModel : ObservableObject
{
    internal InterruptedBatchViewModel(InterruptedBatch batch, ILocalizer loc, bool showDetails)
    {
        Id = batch.Id;
        PresetName = batch.PresetName;
        Started = batch.CreatedAt == default ? "" : batch.CreatedAt.ToString("g");
        var complete = batch.Files.Count(file => file.State == BatchRecoveryState.Complete);
        var pending = batch.Files.Count(file => file.State == BatchRecoveryState.Pending);
        CanResume = pending > 0;
        Summary = loc.Format("home.recovery_summary", complete, pending, batch.Files.Count - complete - pending);
        Files = batch.Files.Select(file => new InterruptedFileViewModel(Path.GetFileName(file.SourcePath), file.SourcePath,
            loc[file.State switch
            {
                BatchRecoveryState.Pending => "home.recovery_pending",
                BatchRecoveryState.Complete => "home.recovery_complete",
                BatchRecoveryState.MissingSource => "home.recovery_missing_source",
                BatchRecoveryState.ChangedSource => "home.recovery_changed_source",
                BatchRecoveryState.MissingOutput => "home.recovery_missing_output",
                BatchRecoveryState.DestinationConflict => "home.recovery_destination_conflict",
                _ => "home.recovery_unavailable_source",
            }])).ToArray();
        _showDetails = showDetails;
    }

    internal Guid Id { get; }

    /// <summary>The saved name of the preset.</summary>
    public string PresetName { get; }

    /// <summary>When the original batch started, if the journal recorded it.</summary>
    public string Started { get; }

    /// <summary>Counts of finished, resumable and blocked files.</summary>
    public string Summary { get; }

    /// <summary>Whether any file can currently be resumed.</summary>
    public bool CanResume { get; }

    /// <summary>The status of each file, in the original batch order.</summary>
    public IReadOnlyList<InterruptedFileViewModel> Files { get; }

    [ObservableProperty] private bool _showDetails;

    [RelayCommand]
    private void ToggleDetails() => ShowDetails = !ShowDetails;
}

/// <summary>A file in the interrupted batch, with its localized status.</summary>
public sealed record InterruptedFileViewModel(string Name, string SourcePath, string Status);
