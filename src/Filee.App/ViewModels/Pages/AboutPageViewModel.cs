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
    private readonly WhatsNewService? _whatsNew;

    public AboutPageViewModel(ILocalizer loc, WhatsNewService? whatsNew = null)
    {
        _whatsNew = whatsNew;
        Version = loc.Format("about.version", UpdateService.CurrentVersion);
        VersionBadge = "v" + UpdateService.CurrentVersion;
        if (whatsNew?.Latest is { } deck)
            WhatsNewText = loc.Format("whats_new.about_link", deck.DisplayVersion);
    }

    public string Version { get; }

    /// <summary>The version as shown in the pill next to the name ("v1.0"); the "v" is not translated.</summary>
    public string VersionBadge { get; }

    /// <summary>Upstream repository, kept for attribution and issue links, not as a Juanvert update feed.</summary>
    public string RepositoryUrl { get; } = UpdateService.RepositoryUrl;

    /// <summary>"What's new in Juanvert 1.0": the slides of the newest version up to this one; null when there are none.</summary>
    public string? WhatsNewText { get; }

    public bool HasWhatsNew => WhatsNewText is not null;

    [RelayCommand]
    private void ShowWhatsNew() => _whatsNew?.Show();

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
