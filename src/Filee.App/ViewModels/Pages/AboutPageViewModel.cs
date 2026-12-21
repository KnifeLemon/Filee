// About: version, license, third-party notices. Juanvert has no Updates card: the fork does not check for or
// install Filee upstream releases (see UpdateService.UpdatesEnabled).

using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Filee.App.Services;
using Filee.Core.Localization;

namespace Filee.App.ViewModels.Pages;

public sealed partial class AboutPageViewModel : ObservableObject, IDisposable
{
    // The whatsNew parameter stays only so existing construction/DI keeps working; Juanvert never shows
    // upstream "What's new" slides, from About or anywhere else.
    public AboutPageViewModel(ILocalizer loc, WhatsNewService? whatsNew = null)
    {
        _ = whatsNew;
        Version = loc.Format("about.version", UpdateService.CurrentVersion);
        VersionBadge = "v" + UpdateService.CurrentVersion;
    }

    public string Version { get; }

    /// <summary>The version as shown in the pill next to the name ("v1.0"); the "v" is not translated.</summary>
    public string VersionBadge { get; }

    /// <summary>Upstream repository, kept for attribution and issue links, not as a Juanvert update feed.</summary>
    public string RepositoryUrl { get; } = UpdateService.RepositoryUrl;

    /// <summary>Always null: no "What's new" link on the About page.</summary>
    public string? WhatsNewText => null;

    public bool HasWhatsNew => WhatsNewText is not null;

    [RelayCommand]
    private void ShowWhatsNew()
    {
        // No-op: upstream release slides are not shown in Juanvert.
    }

    /// <summary>Nothing to unsubscribe: the page no longer listens to an update service.</summary>
    public void Dispose()
    {
    }

    public string Notices { get; } = ReadNotices();

    private static string ReadNotices()
    {
        var uri = new Uri("avares://Filee/Assets/THIRD-PARTY-NOTICES.md");
        if (!AssetLoader.Exists(uri))
            return "";
        using var reader = new StreamReader(AssetLoader.Open(uri));
        return reader.ReadToEnd();
    }
}
