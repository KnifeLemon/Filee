// Notices nobody asked for (a new version, newer engines) once appeared over full-screen games: one user took the card
// for a virus and uninstalled Filee. While the user is busy (IPlatformServices.IsUserBusy, asked once, when the notice
// is due) such a notice is held, with no timer, until they next use Filee: the main window comes up, the donut opens,
// or a conversion they started ends.

using Microsoft.Extensions.Logging;

namespace Filee.App.Services;

/// <summary>The kinds of notice <see cref="QuietNotices"/> holds; a newer one replaces a held one of its kind.</summary>
public enum QuietNotice
{
    /// <summary>A new version of Filee (the bottom-right update card).</summary>
    Update,

    /// <summary>Newer versions of engines the user downloaded. After <see cref="Update"/>: its card goes above that one.</summary>
    EngineUpdate,
}

/// <summary>
/// Shows a notice the user didn't ask for now, unless they are busy; then holds it until <see cref="UserIsBack"/>.
/// Not for notices that answer something the user did (an update that failed, its progress). UI thread only.
/// </summary>
public sealed class QuietNotices(Func<bool> isUserBusy, ILogger<QuietNotices>? log = null)
{
    private readonly SortedDictionary<QuietNotice, Action> _held = [];

    /// <summary>
    /// Runs <paramref name="show"/> now if the user is free, else holds it in place of a held notice of the same kind.
    /// Whatever records the notice as seen belongs in <paramref name="show"/>, so a notice held when Filee quits comes
    /// back next time.
    /// </summary>
    public void Show(QuietNotice kind, Action show)
    {
        if (!isUserBusy())
        {
            _held.Remove(kind); // an older one of its kind is out of date now
            show();
            return;
        }
        _held[kind] = show;
        log?.LogInformation("The {Kind} notice waits: a full-screen app or presentation is in front", kind);
    }

    /// <summary>Whether a notice of <paramref name="kind"/> is held.</summary>
    public bool IsHeld(QuietNotice kind) => _held.ContainsKey(kind);

    /// <summary>
    /// The user is using Filee: shows the held notices, once, and forgets them. Without asking whether they are busy:
    /// they are here.
    /// </summary>
    public void UserIsBack()
    {
        if (_held.Count == 0)
            return;
        var held = _held.ToList();
        _held.Clear();
        foreach (var (kind, show) in held)
        {
            log?.LogInformation("Showing the {Kind} notice that waited", kind);
            show();
        }
    }
}
