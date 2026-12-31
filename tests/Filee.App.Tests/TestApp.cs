using Avalonia;
using Avalonia.Headless;
using Filee.App;
using Filee.App.Services;
using Filee.Core.Settings;

[assembly: AvaloniaTestApplication(typeof(Filee.App.Tests.TestAppBuilder))]
// One application for all tests. Per test, Avalonia disposes the font manager and loads the embedded Noto fonts
// again, and on Windows the test process then crashed with 0xC0000005 (only builds with the fonts, i.e. releases).
[assembly: AvaloniaTestIsolation(AvaloniaTestIsolationLevel.PerAssembly)]
[assembly: AssemblyFixture(typeof(Filee.App.Tests.AvaloniaStartedFirst))]

namespace Filee.App.Tests;

/// <summary>Headless Avalonia with real Skia rendering so views can be captured as images.</summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHarfBuzz()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFontCollection(new FileeFontCollection());
                fonts.AddFontCollection(new SystemUiFontCollection());
            })
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// Starts the headless application before any test runs. The first thread to use Avalonia's dispatcher or make a brush
/// becomes its UI thread: when that was a plain <c>[Fact]</c>'s, every Avalonia test after it failed ("a different
/// thread owns it"). xUnit's order varies, so the suite failed on some runs only.
/// </summary>
public sealed class AvaloniaStartedFirst
{
    // Waits here rather than with await, which would go on with the run on Avalonia's own thread and could hang it.
    public AvaloniaStartedFirst() =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(TestAppBuilder).Assembly)
            .Dispatch(() => { }, CancellationToken.None).GetAwaiter().GetResult();
}

/// <summary>Builds the service container once against a throw-away data folder (never touches %APPDATA%).</summary>
internal static class TestServices
{
    private static Application? _initializedFor;

    public static string DataDirectory { get; } =
        Path.Combine(Path.GetTempPath(), "filee-app-tests", Guid.NewGuid().ToString("N")[..8]);

    /// <summary>
    /// The headless runner may create a new Application per test, so services (and the localization
    /// dictionary attached to Application.Resources) are rebuilt whenever the application changes.
    /// </summary>
    public static void EnsureInitialized(string language = "en")
    {
        var app = Application.Current!;
        if (!ReferenceEquals(_initializedFor, app))
        {
            AppHost.Build(DataDirectory);
            AppHost.Get<UserDataStore>().Load();
            // Existing app tests expect every format, like an existing user's settings.
            // Field-switch tests set their own switches and restore them afterwards.
            AppHost.Get<UserDataStore>().Settings.TurnedOffFields.Clear();
            AppHost.Get<LocalizationService>().Attach(app);
            _initializedFor = app;
        }

        var store = AppHost.Get<UserDataStore>();
        store.Settings.Language = language;
        LocalizationService.EarlyLanguageOverride.Value = language;
        AppHost.Get<LocalizationService>().SetLanguage(language);
        AppHost.Get<ThemeService>().Apply(store.Settings.Theme, language);
    }

    /// <summary>Where rendered screenshots go: tests/Filee.App.Tests/bin/.../screenshots.</summary>
    public static string ScreenshotDirectory
    {
        get
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "screenshots");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>
    /// Where a screenshot is saved: in a folder for its language (screenshots/en, screenshots/pt-BR, ...) when the
    /// file name has one of Filee's language codes, such as page-theme-en.png, otherwise in screenshots itself.
    /// </summary>
    public static string ScreenshotPath(string name)
    {
        var folder = ScreenshotDirectory;
        var language = ScreenshotLanguage(name);
        if (language is not null)
        {
            folder = Path.Combine(folder, language);
            Directory.CreateDirectory(folder);
        }

        return Path.Combine(folder, name);
    }

    /// <summary>
    /// The language code in a file name, or null. The code must be a whole piece of the name, split at hyphens
    /// (donut-download-badge-dark.png has none, although "dark" contains "ar").
    /// </summary>
    public static string? ScreenshotLanguage(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        foreach (var (code, _) in AppLanguages.All.OrderByDescending(l => l.Code.Length))
        {
            for (var at = stem.IndexOf(code, StringComparison.OrdinalIgnoreCase); at >= 0;
                 at = stem.IndexOf(code, at + 1, StringComparison.OrdinalIgnoreCase))
            {
                var end = at + code.Length;
                if ((at == 0 || stem[at - 1] == '-') && (end == stem.Length || stem[end] == '-'))
                    return code;
            }
        }

        return null;
    }
}
