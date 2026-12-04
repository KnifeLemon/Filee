// "Remove BG": cuts the background out of pictures with rembg (https://github.com/danielgatis/rembg), run by the
// Python script Resources/RemoveBg/remove_bg.py in a private virtual environment. The list lives here, not in the
// page: pages are recreated on every visit, and files also arrive from the donut and the file manager.
// Used on the UI thread.

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using Filee.Core.Localization;
using Filee.Core.Settings;
using Microsoft.Extensions.Logging;

namespace Filee.App.Services;

public sealed partial class RemoveBgItem(string path) : ObservableObject
{
    public string Path { get; } = path;
    public string Name { get; } = System.IO.Path.GetFileName(path);
    [ObservableProperty] private string _status = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsDone))] private string? _output;
    public bool IsDone => Output is not null;
    internal bool Pending { get; set; } = true;
}

public sealed partial class RemoveBgService(ILocalizer loc, ILogger<RemoveBgService> log) : ObservableObject
{
    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp", ".tif", ".tiff", ".gif"];
    private const string Package = "rembg[cpu]>=2.0.67,<3";

    // Hundreds of MB: kept out of the roaming profile.
    private static readonly string Folder = Path.Combine(
        UserDataStore.OverrideDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Filee"),
        "removebg");

    private static string VenvPython => Path.Combine(Folder, "venv",
        OperatingSystem.IsWindows() ? "Scripts" : "bin", OperatingSystem.IsWindows() ? "python.exe" : "python");

    private static string ReadyMarker => Path.Combine(Folder, "ready");

    public ObservableCollection<RemoveBgItem> Items { get; } = [];

    [ObservableProperty] private bool _isInstalled = File.Exists(ReadyMarker) && File.Exists(VenvPython);
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _message = "";

    public static bool CanOpen(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Queues the pictures among <paramref name="files"/>; ones already waiting are not added twice.</summary>
    public void Add(IEnumerable<string> files)
    {
        foreach (var file in files.Where(f => CanOpen(f) && File.Exists(f)).Select(Path.GetFullPath))
        {
            if (!Items.Any(i => i.Pending && i.Path == file))
                Items.Add(new RemoveBgItem(file) { Status = loc["removebg.waiting"] });
        }
    }

    public void ClearFinished()
    {
        foreach (var item in Items.Where(i => !i.Pending).ToList())
            Items.Remove(item);
    }

    /// <summary>Creates the virtual environment and installs rembg into it, then processes what is waiting.</summary>
    public async Task InstallAsync()
    {
        if (IsBusy)
            return;
        IsBusy = true;
        Message = loc["removebg.installing"];
        try
        {
            if (await FindPythonAsync() is not { } python)
            {
                Message = loc["removebg.no_python"];
                return;
            }
            Directory.CreateDirectory(Folder);
            File.Delete(ReadyMarker);
            await RunAsync(python.File, [.. python.Args, "-m", "venv", "--clear", Path.Combine(Folder, "venv")]);
            await RunAsync(VenvPython, ["-I", "-m", "pip", "install", "--disable-pip-version-check", Package]);
            await RunAsync(VenvPython, ["-I", "-c", "import rembg"]);
            File.WriteAllText(ReadyMarker, Package);
            IsInstalled = true;
            Message = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            log.LogError(ex, "Remove BG setup failed");
            Message = loc.Format("removebg.setup_failed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
        await ProcessAsync();
    }

    /// <summary>Processes every waiting picture, including ones added meanwhile. Nothing happens before setup.</summary>
    public async Task ProcessAsync()
    {
        if (IsBusy || !IsInstalled || !Items.Any(i => i.Pending))
            return;
        IsBusy = true;
        Process? worker = null;
        try
        {
            var script = Path.Combine(Folder, "remove_bg.py");
            await using (var source = typeof(RemoveBgService).Assembly.GetManifestResourceStream("Filee.App.Resources.RemoveBg.remove_bg.py")
                                      ?? throw new InvalidOperationException("remove_bg.py is missing from this build."))
            await using (var target = File.Create(script))
                await source.CopyToAsync(target);

            var start = StartInfo(VenvPython, ["-I", "-X", "utf8", script]);
            start.RedirectStandardInput = true;
            start.StandardInputEncoding = new UTF8Encoding(false);
            worker = Process.Start(start) ?? throw new InvalidOperationException("Python did not start.");
            // Drained all along (model download progress), or the pipe fills and Python stops.
            var errors = worker.StandardError.ReadToEndAsync();

            Message = loc["removebg.first_run"];
            while (Items.FirstOrDefault(i => i.Pending) is { } item)
            {
                item.Status = loc["removebg.working"];
                var output = Path.Combine(Path.GetDirectoryName(item.Path)!, Path.GetFileNameWithoutExtension(item.Path) + "_nobg.png");
                var job = new JsonObject { ["input"] = item.Path, ["output"] = output };
                await worker.StandardInput.WriteLineAsync(job.ToJsonString());
                await worker.StandardInput.FlushAsync();
                var line = await worker.StandardOutput.ReadLineAsync()
                           ?? throw new InvalidOperationException(Tail(await errors));
                using var reply = JsonDocument.Parse(line);
                item.Pending = false;
                if (reply.RootElement.GetProperty("ok").GetBoolean())
                {
                    item.Output = reply.RootElement.GetProperty("output").GetString();
                    item.Status = loc.Format("removebg.saved", Path.GetFileName(item.Output!));
                }
                else
                {
                    item.Status = loc.Format("removebg.failed", reply.RootElement.GetProperty("error").GetString() ?? "");
                }
                Message = "";
            }
            worker.StandardInput.Close();
            await worker.WaitForExitAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or JsonException)
        {
            log.LogError(ex, "Remove BG failed");
            Message = loc.Format("removebg.failed", ex.Message);
            foreach (var item in Items.Where(i => i.Pending))
            {
                item.Pending = false;
                item.Status = Message;
            }
        }
        finally
        {
            if (worker is { HasExited: false })
                worker.Kill(entireProcessTree: true);
            worker?.Dispose();
            IsBusy = false;
        }
    }

    /// <summary>A Python that rembg supports (3.11 to 3.13).</summary>
    private static async Task<(string File, string[] Args)?> FindPythonAsync()
    {
        (string File, string[] Args)[] candidates = OperatingSystem.IsWindows()
            ? [("py", ["-3.13"]), ("py", ["-3.12"]), ("py", ["-3.11"]), ("python", [])]
            : [("python3.13", []), ("python3.12", []), ("python3.11", []), ("python3", [])];
        foreach (var candidate in candidates)
        {
            try
            {
                await RunAsync(candidate.File, [.. candidate.Args, "-c", "import sys; sys.exit(not (3, 11) <= sys.version_info[:2] < (3, 14))"]);
                return candidate;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                // Not there, or another version: try the next.
            }
        }
        return null;
    }

    private static ProcessStartInfo StartInfo(string file, IEnumerable<string> args)
    {
        var start = new ProcessStartInfo(file)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        start.Environment["REMBG_HOME"] = Path.Combine(Folder, "models");
        return start;
    }

    private static async Task RunAsync(string file, IEnumerable<string> args)
    {
        using var process = Process.Start(StartInfo(file, args)) ?? throw new InvalidOperationException($"{file} did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        await output;
        if (process.ExitCode != 0)
            throw new InvalidOperationException(Tail(await errors));
    }

    private static string Tail(string text) => text.Length > 600 ? text[^600..] : text.Trim();
}
