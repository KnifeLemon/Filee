// One song in Cut a clip's music list (#1432): its place in the order, file name, length and reorder/remove state.

using Filee.Core.Presets;

namespace Filee.App.ViewModels;

/// <summary>One song in the A2 music playlist of the Cut a clip window.</summary>
public sealed class ClipMusicItem(int index, int count, ClipSong song, string removeSpoken)
{
    /// <summary>0-based index in the playlist.</summary>
    public int Index { get; } = index;

    /// <summary>1-based position shown beside the name.</summary>
    public int Position => Index + 1;

    /// <summary>Full path to the song file.</summary>
    public string Path { get; } = song.Path;

    /// <summary>File name shown in the list.</summary>
    public string Name { get; } = System.IO.Path.GetFileName(song.Path);

    /// <summary>Length of the song, in seconds.</summary>
    public double Length { get; } = song.Length;

    /// <summary>Formatted length ("0:40.0").</summary>
    public string LengthText { get; } = ClipRange.Display(song.Length);

    public bool CanMoveUp => Index > 0;
    public bool CanMoveDown => Index < count - 1;

    /// <summary>Accessible name for this row's remove button.</summary>
    public string RemoveSpokenName { get; } = removeSpoken;
}
