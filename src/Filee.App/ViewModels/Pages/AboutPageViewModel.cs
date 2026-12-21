// About: version, license, third-party notices. Verto has no Updates card: the fork does not check for or
// install Filee upstream releases (see UpdateService.UpdatesEnabled).

using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using Filee.App.Services;
using Filee.Core.Localization;

namespace Filee.App.ViewModels.Pages;

public sealed partial class AboutPageViewModel : ObservableObject, IDisposable
{
    public AboutPageViewModel(ILocalizer loc)
    {
        Version = loc.Format("about.version", UpdateService.CurrentVersion);
        VersionBadge = "v" + UpdateService.CurrentVersion;
    }

    public string Version { get; }

    /// <summary>The version as shown in the pill next to the name ("v1.0"); the "v" is not translated.</summary>
    public string VersionBadge { get; }

    /// <summary>Fork repository shown on About (Directory.Build.props points it at github.com/juanKuganda/Filee2), not an update feed.</summary>
    public string RepositoryUrl { get; } = UpdateService.RepositoryUrl;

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
