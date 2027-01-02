using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

/// <summary>No-conversion donut actions (#857): path formatting, terminal choice, platform mocks and schema 168.</summary>
public class DonutActionTests
{
    private static Preset Action(string id) => BuiltInData.CreatePresets().Single(p => p.Id == id);

    private sealed class FakeClipboard : ITextClipboard
    {
        public string? Text { get; private set; }
        public bool Fails { get; set; }
        public bool IsAvailable => !Fails;
        public bool SetText(string text)
        {
            if (Fails)
                return false;
            Text = text;
            return true;
        }
    }

    private sealed class FakeAirDrop(string? reason = null, bool shareFails = false) : IAirDropService
    {
        public int Calls { get; private set; }
        public IReadOnlyList<string>? Shared { get; private set; }
        public string? UnavailableReason(IReadOnlyList<string> paths) => reason;
        public bool TryShare(IReadOnlyList<string> paths, out string? error)
        {
            Calls++;
            Shared = paths;
            error = shareFails ? "AirDrop cannot share these files." : null;
            return !shareFails;
        }
    }

    [Fact]
    public void Copy_path_formats_full_paths_one_per_line_in_the_platform_form()
    {
        string[] paths = ["C:/Photos/a.png", @"C:\Photos\my file.png", "D:/docs/report.pdf"];
        Assert.True(DonutActions.TryFormatPaths(paths, OSPlatform.Windows, out var windows, out var count));
        Assert.Equal(3, count);
        Assert.Equal("\"C:\\Photos\\a.png\"\r\n\"C:\\Photos\\my file.png\"\r\n\"D:\\docs\\report.pdf\"", windows);

        string[] unix = ["/Users/me/photo.png", "/home/me/my file.png"];
        Assert.True(DonutActions.TryFormatPaths(unix, OSPlatform.OSX, out var mac, out count));
        Assert.Equal(2, count);
        Assert.Equal("/Users/me/photo.png\n/home/me/my file.png", mac);
        Assert.True(DonutActions.TryFormatPaths(unix, OSPlatform.Linux, out var linux, out _));
        Assert.Equal(mac, linux);
    }

    [Fact]
    public void Copy_path_refuses_line_breaks_and_deduplicates_while_keeping_order()
    {
        Assert.False(DonutActions.TryFormatPaths(["/a/b.png", "/c\nd.png"], OSPlatform.Linux, out _, out _));
        Assert.True(DonutActions.TryFormatPaths(["/b.png", "/a.png", "/b.png"], OSPlatform.Linux, out var text, out var count));
        Assert.Equal(2, count);
        Assert.Equal("/b.png\n/a.png", text);
    }

    [Fact]
    public void Open_in_terminal_picks_the_folder_itself_or_the_first_file_parent()
    {
        using var root = new TempDir();
        var folder = Directory.CreateDirectory(Path.Combine(root.Path, "one folder")).FullName;
        var other = Directory.CreateDirectory(Path.Combine(root.Path, "two")).FullName;
        var file = Path.Combine(folder, "a.png");
        var second = Path.Combine(other, "b.png");
        File.WriteAllText(file, "a");
        File.WriteAllText(second, "b");

        Assert.Equal(folder, DonutActions.TerminalFolder([folder, other]));
        Assert.Equal(folder, DonutActions.TerminalFolder([file, second]));
        Assert.Equal(folder, DonutActions.TerminalFolder([file]));
        Assert.Null(DonutActions.TerminalFolder([]));
        Assert.Null(DonutActions.TerminalFolder([Path.Combine(root.Path, "gone", "a.png")]));
    }

    [Fact]
    public void Terminal_launcher_passes_the_folder_without_shell_quoting()
    {
        (OSPlatform Os, string Program, string Argument)[] cases =
        [
            (OSPlatform.Windows, "wt.exe", "-d"),
            (OSPlatform.OSX, "/usr/bin/open", "-a"),
            (OSPlatform.Linux, "gnome-terminal", "--working-directory="),
        ];
        using var root = new TempDir();
        var folder = Directory.CreateDirectory(Path.Combine(root.Path, "a folder with spaces")).FullName;
        foreach (var (os, program, argument) in cases)
        {
            var seen = new List<ProcessStartInfo>();
            var launcher = new TerminalLauncher(
                exists: _ => true,
                start: info => seen.Add(info),
                os: os,
                resolve: name => name == program ? program : null);
            Assert.Null(launcher.UnavailableReason());
            var launch = launcher.Find(folder);
            Assert.NotNull(launch);
            Assert.Equal(folder, launch.WorkingDirectory);
            Assert.Contains(launch.Arguments, a => a.StartsWith(argument, StringComparison.Ordinal));
            Assert.True(launcher.Start(launch, out var error));
            Assert.Null(error);
            Assert.Single(seen);
            Assert.Equal(folder, seen[0].WorkingDirectory);
            Assert.False(seen[0].UseShellExecute);
        }
    }

    [Fact]
    public void Terminal_launcher_falls_back_to_powershell_and_tries_linux_terminals_in_order()
    {
        using var root = new TempDir();
        var windows = new TerminalLauncher(exists: _ => true, os: OSPlatform.Windows,
            resolve: name => name == "powershell.exe" ? "powershell.exe" : null);
        var ps = windows.Find(root.Path);
        Assert.NotNull(ps);
        Assert.EndsWith("powershell.exe", ps.Program, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(ps.Arguments);
        Assert.Equal(root.Path, ps.WorkingDirectory);

        foreach (var name in TerminalLauncher.LinuxTerminals)
        {
            var linux = new TerminalLauncher(exists: _ => true, os: OSPlatform.Linux,
                resolve: candidate => candidate == name ? "/usr/bin/" + name : null);
            Assert.Equal("/usr/bin/" + name, linux.Find(root.Path)?.Program);
        }
        var none = new TerminalLauncher(exists: _ => false, os: OSPlatform.Linux);
        Assert.Null(none.Find(root.Path));
        Assert.Equal("action.no_terminal", none.UnavailableReason());
    }

    [Fact]
    public void Terminal_launcher_honors_a_configured_terminal_and_reports_a_missing_one()
    {
        using var root = new TempDir();
        var custom = Path.Combine(root.Path, "my-terminal");
        File.WriteAllText(custom, "");
        var launcher = new TerminalLauncher(exists: File.Exists, os: OSPlatform.Linux);
        Assert.Equal(custom, launcher.Find(root.Path, custom)?.Program);
        Assert.Equal("action.terminal_configured_missing", launcher.UnavailableReason(Path.Combine(root.Path, "missing")));
    }

    [Fact]
    public void Terminal_launcher_reports_start_failure()
    {
        using var root = new TempDir();
        var launcher = new TerminalLauncher(
            exists: _ => true,
            start: _ => throw new Win32Exception(2),
            os: OSPlatform.Linux);
        Assert.False(launcher.Start(new TerminalLaunch("xterm", [], root.Path), out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void Copy_path_uses_the_clipboard_mock_and_tells_how_many_paths_were_copied()
    {
        using var root = new TempDir();
        var a = root.File("a.png"); var b = root.File("b.jpg"); var c = root.File("c.txt");
        File.WriteAllText(a, "a"); File.WriteAllText(b, "b"); File.WriteAllText(c, "c");
        var clipboard = new FakeClipboard();
        var os = OperatingSystem.IsWindows() ? OSPlatform.Windows : OSPlatform.Linux;
        var service = new DonutActionService(new UnsupportedAirDropService(), clipboard,
            new TerminalLauncher(), () => os);

        var result = service.Run(Action(Preset.CopyPathId), [a, b, c]);
        Assert.True(result.Succeeded);
        Assert.Equal("action.copied_paths", result.MessageKey);
        Assert.Equal(3, result.Count);
        string[] linePaths = [a, b, c];
        var expected = string.Join(os == OSPlatform.Windows ? "\r\n" : "\n",
            linePaths.Select(p => os == OSPlatform.Windows ? $"\"{Path.GetFullPath(p).Replace('/', '\\')}\"" : Path.GetFullPath(p)));
        Assert.Equal(expected, clipboard.Text);

        clipboard.Fails = true;
        Assert.Equal("action.copy_path_failed", service.Run(Action(Preset.CopyPathId), [a]).MessageKey);
    }

    [Fact]
    public void Airdrop_is_greyed_with_the_macos_only_reason_and_uses_the_platform_share_service()
    {
        using var root = new TempDir();
        var file = root.File("trip.png");
        File.WriteAllText(file, "png");
        var unsupported = new DonutActionService(new UnsupportedAirDropService(), new FakeClipboard(),
            new TerminalLauncher(), () => OSPlatform.Windows);
        Assert.Equal("action.airdrop_macos_only", unsupported.UnavailableReason(Action(Preset.AirDropShareId), [file]));
        Assert.Equal("action.airdrop_macos_only", unsupported.Run(Action(Preset.AirDropShareId), [file]).MessageKey);

        var airDrop = new FakeAirDrop();
        var supported = new DonutActionService(airDrop, new FakeClipboard(), new TerminalLauncher(), () => OSPlatform.OSX);
        Assert.Null(supported.UnavailableReason(Action(Preset.AirDropShareId), [file]));
        Assert.True(supported.Run(Action(Preset.AirDropShareId), [file]).Succeeded);
        Assert.Equal([file], airDrop.Shared);

        var unavailable = new DonutActionService(new FakeAirDrop("action.airdrop_unavailable"),
            new FakeClipboard(), new TerminalLauncher(), () => OSPlatform.OSX);
        Assert.Equal("action.airdrop_unavailable", unavailable.UnavailableReason(Action(Preset.AirDropShareId), [file]));
        Assert.Equal("action.airdrop_unavailable", unavailable.Run(Action(Preset.AirDropShareId), [file]).MessageKey);
        var failed = new DonutActionService(new FakeAirDrop(shareFails: true),
            new FakeClipboard(), new TerminalLauncher(), () => OSPlatform.OSX);
        Assert.Equal("action.airdrop_failed", failed.Run(Action(Preset.AirDropShareId), [file]).MessageKey);
    }

    [Fact]
    public void Open_in_terminal_opens_the_first_folder_with_a_platform_mock()
    {
        using var root = new TempDir();
        var first = Directory.CreateDirectory(Path.Combine(root.Path, "first")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(root.Path, "second")).FullName;
        var a = Path.Combine(first, "a.png"); var b = Path.Combine(second, "b.png");
        File.WriteAllText(a, "a"); File.WriteAllText(b, "b");
        var recorder = new RecordingTerminal();
        var service = new DonutActionService(new UnsupportedAirDropService(), new FakeClipboard(), recorder, () => OSPlatform.Windows);
        var result = service.Run(Action(Preset.OpenTerminalId), [a, b]);
        Assert.True(result.Succeeded);
        Assert.Equal(first, recorder.Launch?.WorkingDirectory);

        var noTerminal = new DonutActionService(new UnsupportedAirDropService(), new FakeClipboard(),
            new TerminalLauncher(exists: _ => false, os: OSPlatform.Linux), () => OSPlatform.Linux);
        Assert.Equal("action.no_terminal", noTerminal.UnavailableReason(Action(Preset.OpenTerminalId), [a]));
        Assert.Equal("action.no_terminal", noTerminal.Run(Action(Preset.OpenTerminalId), [a]).MessageKey);
    }

    private sealed class RecordingTerminal : ITerminalLauncher
    {
        public TerminalLaunch? Launch { get; private set; }
        public string? UnavailableReason(string? preferredTerminal = null) => null;
        public TerminalLaunch? Find(string folder, string? preferredTerminal = null) =>
            Launch = new TerminalLaunch("wt.exe", ["-d", folder], folder);
        public bool Start(TerminalLaunch launch, out string? error) { error = null; return true; }
    }

    [Fact]
    public void Every_action_is_a_tool_that_accepts_any_file_type_and_is_on_no_default_donut()
    {
        var actions = BuiltInData.DonutActionPresets();
        Assert.Equal(3, actions.Count);
        Assert.All(actions, action =>
        {
            Assert.Equal(PresetKind.Action, action.Kind);
            Assert.True(action.IsAction);
            Assert.True(action.IsTool);
            Assert.True(BuiltInData.AcceptsFolders(action));
            Assert.Equal(Preset.ActionTarget, action.TargetFormat);
            Assert.False(string.IsNullOrWhiteSpace(action.NameKey));
        });
        foreach (var profile in BuiltInData.CreateProfiles())
        {
            Assert.DoesNotContain(Preset.AirDropShareId, profile.PresetIds);
            Assert.DoesNotContain(Preset.CopyPathId, profile.PresetIds);
            Assert.DoesNotContain(Preset.OpenTerminalId, profile.PresetIds);
            Assert.DoesNotContain(Preset.AirDropShareId, profile.BackPresetIds ?? []);
            Assert.DoesNotContain(Preset.CopyPathId, profile.BackPresetIds ?? []);
            Assert.DoesNotContain(Preset.OpenTerminalId, profile.BackPresetIds ?? []);
        }
        Assert.All(actions, action => Assert.Contains(action.Id, BuiltInData.CreatePresets().Select(p => p.Id)));
    }

    [Fact]
    public void Real_public_files_are_handled_by_copy_path_and_terminal_folder()
    {
        // Downloaded real public files (never committed) can be passed here for real-file verification.
        var sample = Environment.GetEnvironmentVariable("FILEE_ISSUE_857_SAMPLE");
        if (string.IsNullOrWhiteSpace(sample) || !File.Exists(sample))
            return;
        var clipboard = new FakeClipboard();
        var os = OperatingSystem.IsWindows() ? OSPlatform.Windows : OSPlatform.Linux;
        var service = new DonutActionService(new UnsupportedAirDropService(), clipboard,
            new TerminalLauncher(exists: _ => true, resolve: n => n == "wt.exe" ? "wt.exe" : null, os: os), () => os);
        var result = service.Run(Action(Preset.CopyPathId), [sample]);
        Assert.True(result.Succeeded);
        Assert.Equal(1, result.Count);
        Assert.Contains(Path.GetFileName(sample), clipboard.Text);
        Assert.Equal(Path.GetDirectoryName(Path.GetFullPath(sample)), DonutActions.TerminalFolder([sample]));
    }

    [Fact]
    public void Schema_168_adds_actions_to_existing_libraries_without_changing_any_donut()
    {
        var presets = BuiltInData.CreatePresets().Where(p => !p.IsAction).ToList();
        var profiles = BuiltInData.CreateProfiles();
        var before = profiles.ToDictionary(p => p.Id, p => (PresetIds: p.PresetIds.ToList(), Back: p.BackPresetIds?.ToList()));
        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        foreach (var action in BuiltInData.DonutActionPresets())
            Assert.Contains(action.Id, presets.Select(p => p.Id));
        foreach (var profile in profiles)
        {
            Assert.Equal(before[profile.Id].PresetIds, profile.PresetIds);
            Assert.Equal(before[profile.Id].Back, profile.BackPresetIds);
        }
        Assert.False(SettingsMigrations.ApplyToLibrary(168, presets, profiles));
    }
}
