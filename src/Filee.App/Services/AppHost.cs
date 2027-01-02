// Composition root: every long-lived service is created here. Views get services through AppHost.Get<T>().

using Filee.App.Services.Triggers;
using Filee.App.ViewModels;
using Filee.Core.Conversion;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Core.Web;
using Filee.Engines;
using Filee.Engines.Infrastructure;
using Filee.Platform.Linux;
using Filee.Platform.MacOS;
using Filee.Platform.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Filee.App.Services;

public static class AppHost
{
    private static IServiceProvider? _services;

    public static IServiceProvider Services => _services ?? throw new InvalidOperationException("AppHost not built.");

    public static T Get<T>() where T : notnull => Services.GetRequiredService<T>();

    public static IServiceProvider Build(string? dataDirectory = null, UserDataStore? preloadedStore = null)
    {
        var dataDir = dataDirectory ?? UserDataStore.DefaultDirectory;
        var services = new ServiceCollection();

        services.AddLogging(b => b
            .AddProvider(new FileLoggerProvider(Path.Combine(dataDir, "logs")))
            .SetMinimumLevel(LogLevel.Information));

        services.AddSingleton(sp => preloadedStore ?? new UserDataStore(dataDir, sp.GetRequiredService<ILogger<UserDataStore>>()));
        services.AddSingleton<IPlatformServices>(_ =>
            OperatingSystem.IsWindows() ? new WindowsPlatformServices()
            : OperatingSystem.IsMacOS() ? new MacOSPlatformServices()
            : OperatingSystem.IsLinux() ? new LinuxPlatformServices()
            : new NullPlatformServices());

        services.AddSingleton<LocalizationService>();
        services.AddSingleton<ILocalizer>(sp => sp.GetRequiredService<LocalizationService>());
        services.AddSingleton<ThemeService>();
        services.AddSingleton<SystemIntegrationService>();
        services.AddSingleton<ElevationService>();

        // Conversion engines
        services.AddSingleton(_ => new EngineEnvironment(dataDir));
        services.AddSingleton(sp => EngineRegistry.CreateAll(sp.GetRequiredService<EngineEnvironment>(), sp.GetRequiredService<ILoggerFactory>()));
        services.AddSingleton(sp => new ConverterCatalog(sp.GetRequiredService<IReadOnlyList<IConverter>>()));
        services.AddSingleton(sp => new ImageMemoryGate(sp.GetRequiredService<IPlatformServices>().ReadPhysicalMemory));
        services.AddSingleton(sp => new JobQueue(
            sp.GetRequiredService<ConverterCatalog>(),
            EngineRegistry.FindPdfMerger(sp.GetRequiredService<IReadOnlyList<IConverter>>()),
            sp.GetRequiredService<ILogger<JobQueue>>(),
            EngineRegistry.FindFileCombiner(sp.GetRequiredService<IReadOnlyList<IConverter>>()),
            EngineRegistry.FindTiffMerger(sp.GetRequiredService<IReadOnlyList<IConverter>>()),
            EngineRegistry.FindMediaJoiner(sp.GetRequiredService<IReadOnlyList<IConverter>>()),
            sp.GetRequiredService<IPlatformServices>().MoveToTrash,
            sp.GetRequiredService<ImageMemoryGate>(),
            sp.GetRequiredService<UserDataStore>()));

        // Files dragged from a browser with only an address are downloaded without the browser's cookies.
        services.AddSingleton(_ => new WebDownloader(userAgent: $"Filee/{typeof(AppHost).Assembly.GetName().Version?.ToString(3)}"));
        services.AddSingleton<EngineDownloadService>();
        // No-conversion donut actions (#857): AirDrop uses NSSharingService on macOS and is greyed out elsewhere.
        services.AddSingleton<IAirDropService>(_ => OperatingSystem.IsMacOS() ? new MacOSAirDrop() : new UnsupportedAirDropService());
        services.AddSingleton<ITextClipboard, AvaloniaTextClipboard>();
        services.AddSingleton<ITerminalLauncher, TerminalLauncher>();
        services.AddSingleton<DonutActionService>();
        services.AddSingleton<PresetAvailability>();
        services.AddSingleton<RadialViewModel>();
        services.AddSingleton<ConversionService>();
        // "Mark this frame": the frames on their way to Annotate, deleted once marked (and when Filee quits); the
        // folders their copies went to, remembered for Cut a clip's tray; an earlier copy of a frame marked again to
        // the Trash.
        services.AddSingleton(sp => new MarkedFrames(JobQueue.DefaultWorkRoot, sp.GetRequiredService<JobQueue>(),
            sp.GetRequiredService<UserDataStore>().Directory, sp.GetRequiredService<IPlatformServices>().MoveToTrash,
            sp.GetService<ILogger<MarkedFrames>>()));
        services.AddSingleton<SpreadsheetPrintService>();
        services.AddSingleton<WatchFolderService>();
        services.AddSingleton<Filee.App.Services.Connect.SharedFolderManager>();
        services.AddSingleton<Filee.App.Services.Connect.FileeConnectService>();
        services.AddSingleton<TriggerService>();
        services.AddSingleton<RadialController>();
        services.AddSingleton<StagedFiles>();
        services.AddSingleton<TrayService>();
        services.AddSingleton<UpdateService>();
        services.AddSingleton(sp => new QuietNotices(sp.GetRequiredService<IPlatformServices>().IsUserBusy,
            sp.GetRequiredService<ILogger<QuietNotices>>()));
        services.AddSingleton<MemoryTrimmer>();
        services.AddSingleton<WindowService>();
        services.AddSingleton<WhatsNewService>();

        _services = services.BuildServiceProvider();
        return _services;
    }
}
