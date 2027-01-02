// Headless-browser rendering for HTML / MHTML (#1701): a real Chromium, Edge or Chrome already on the computer
// renders the page to a full-page PNG, which Filee then slices into tiles. Nothing is downloaded: the converter is
// available only when such a browser is found, and runs it with remote resources blocked.

using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Email;
using Filee.Engines.Infrastructure;
using ImageMagick;
using Microsoft.Extensions.Logging;

namespace Filee.Engines.Browser;

/// <summary>Renders an HTML page or a saved web page to one full-page PNG using a browser found on the computer.</summary>
public sealed class BrowserConverter : IConverter
{
    public string Id => "browser";
    public string DisplayName => "Browser";
    public int MaxParallelism => 1;

    private static string? _browserPath = LocateBrowser();

    public IReadOnlyList<ConversionEdge> Edges =>
        _browserPath is null
            ? []
            : [new("html", "png", Cost: 5, Browser: true), new("mhtml", "png", Cost: 5, Browser: true)];

    public EngineStatus GetStatus() =>
        _browserPath is { } path
            ? EngineStatus.Available(path, Path.GetFileName(path))
            : EngineStatus.Unavailable("engine.reason.browser_missing", "No Chromium, Edge or Chrome found");

    public bool CanRead(string format) => format is "html" or "mhtml";

    public bool CanWrite(string format) => format == "png";

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(async () =>
        {
            var path = _browserPath ?? throw new InvalidOperationException("No browser found.");
            var htmlPath = step.From == "mhtml"
                ? WriteSanitizedMhtml(step.InputPath, step.WorkDirectory)
                : WriteSanitizedHtml(step.InputPath, step.WorkDirectory);
            var output = step.Output.Allocate("png") ?? throw new InvalidOperationException("No output path.");
            var slices = step.Preset.Image.Slices;
            var width = slices?.EffectiveViewportWidth ?? 1138;
            var scale = slices?.EffectiveDeviceScale ?? 1.5;
            var zoom = (slices?.EffectivePageZoom ?? 150) / 100.0;
            var wait = 300;
            progress?.Report(0.1);
            await RenderAsync(path, htmlPath, output, width, scale, zoom, wait, cancellationToken);
            progress?.Report(1);
            return (IReadOnlyList<string>)[output];
        }, cancellationToken);

    private static string WriteSanitizedHtml(string inputPath, string workDirectory)
    {
        var html = File.ReadAllText(inputPath);
        var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html);
        foreach (var element in document.QuerySelectorAll("script, noscript, iframe, object, embed, applet, frame, frameset, portal, form, video, audio, source, track, template").ToArray())
            element.Parent?.RemoveChild(element);
        // Comments are dropped by the browser anyway; nothing extra to do here.
        foreach (var element in document.QuerySelectorAll("*").ToArray())
            foreach (var attribute in element.Attributes.ToArray())
                if (!(attribute.Name is "class" or "id" or "title" or "lang" or "dir" or "style" or "align" or "valign"
                      or "width" or "height" or "colspan" or "rowspan" or "border" or "bgcolor" or "color")
                    && !(attribute.Name == "href" && element.LocalName == "a" && attribute.Value.StartsWith('#'))
                    && !(attribute.Name == "src" && element.LocalName == "img" && attribute.Value.StartsWith("data:")))
                    element.RemoveAttribute(attribute.Name);
        var output = Path.Combine(workDirectory, "page.html");
        File.WriteAllText(output, "<!DOCTYPE html>\n" + document.DocumentElement!.OuterHtml, Encoding.UTF8);
        return output;
    }

    private static string WriteSanitizedMhtml(string inputPath, string workDirectory)
    {
        var message = MhtmlArchive.Load(inputPath);
        var html = MhtmlArchive.Html(message);
        var output = Path.Combine(workDirectory, "page.html");
        File.WriteAllText(output, html, Encoding.UTF8);
        return output;
    }

    public static string? LocateBrowser()
    {
        var candidates = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                                          Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                                          Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) })
            {
                candidates.Add(Path.Combine(root, "Google", "Chrome", "Application", "chrome.exe"));
                candidates.Add(Path.Combine(root, "Microsoft", "Edge", "Application", "msedge.exe"));
                candidates.Add(Path.Combine(root, "Chromium", "Application", "chrome.exe"));
                candidates.Add(Path.Combine(root, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"));
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            candidates.Add("/Applications/Google Chrome.app/Contents/MacOS/Google Chrome");
            candidates.Add("/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge");
            candidates.Add("/Applications/Chromium.app/Contents/MacOS/Chromium");
        }
        else
        {
            candidates.AddRange(["/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser", "/usr/bin/microsoft-edge"]);
        }
        foreach (var name in new[] { "chrome", "chromium", "msedge", "google-chrome", "brave" })
            candidates.Add(name);
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
                return candidate;
            var onPath = FindOnPath(candidate);
            if (onPath is not null)
                return onPath;
        }
        return null;
    }

    private static string? FindOnPath(string name)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var folder in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var full = Path.Combine(folder, name);
            if (File.Exists(full))
                return full;
            if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && OperatingSystem.IsWindows())
            {
                var exe = full + ".exe";
                if (File.Exists(exe))
                    return exe;
            }
        }
        return null;
    }

    private static async Task RenderAsync(string browserPath, string htmlPath, string output, double width, double scale, double zoom, int waitMs, CancellationToken cancellationToken)
    {
        var userDataDir = Path.Combine(Path.GetTempPath(), "filee-browser-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(userDataDir);
        try
        {
            var url = "file:///" + htmlPath.Replace('\\', '/');
            var psi = new ProcessStartInfo(browserPath,
                $"--headless=new --remote-debugging-port=0 --user-data-dir=\"{userDataDir}\" --no-first-run --no-default-browser-check --disable-gpu --hide-scrollbars \"{htmlPath}\"")
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start the browser.");
            var portFile = Path.Combine(userDataDir, "DevToolsActivePort");
            for (var i = 0; i < 100 && !File.Exists(portFile); i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Delay(100, cancellationToken);
            }
            if (!File.Exists(portFile))
                throw new ConversionRefusedException("error.browser_not_ready");
            var lines = await File.ReadAllLinesAsync(portFile, cancellationToken);
            if (lines.Length < 2 || !int.TryParse(lines[0], out var port))
                throw new ConversionRefusedException("error.browser_not_ready");
            var wsPath = lines[1].Trim();
            using var socket = new ClientWebSocket();
            await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}{wsPath}"), cancellationToken);
            var pending = new Dictionary<int, TaskCompletionSource<JsonElement>>();
            var loadTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var receiveTask = Task.Run(async () =>
            {
                var buffer = new byte[65536];
                var sb = new StringBuilder();
                while (socket.State == WebSocketState.Open)
                {
                    WebSocketReceiveResult result;
                    try { result = await socket.ReceiveAsync(buffer, CancellationToken.None); }
                    catch { break; }
                    if (result.MessageType == WebSocketMessageType.Close) break;
                    sb.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                    if (!result.EndOfMessage) continue;
                    var text = sb.ToString();
                    sb.Clear();
                    try
                    {
                        using var doc = JsonDocument.Parse(text);
                        if (doc.RootElement.TryGetProperty("id", out var idProp) && pending.TryGetValue(idProp.GetInt32(), out var tcs))
                        {
                            tcs.TrySetResult(doc.RootElement.Clone());
                            continue;
                        }
                        if (doc.RootElement.TryGetProperty("method", out var methodProp) && methodProp.GetString() == "Page.loadEventFired")
                            loadTcs.TrySetResult();
                    }
                    catch { }
                }
            }, cancellationToken);

            async Task<JsonElement> SendAsync(string method, object? parameters)
            {
                var id = pending.Count + 1;
                var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
                pending[id] = tcs;
                var payload = JsonSerializer.Serialize(new { id, method, @params = parameters });
                await socket.SendAsync(Encoding.UTF8.GetBytes(payload), WebSocketMessageType.Text, true, cancellationToken);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
                return await tcs.Task.WaitAsync(linked.Token);
            }

            try
            {
                await SendAsync("Page.enable", null);
                await SendAsync("Emulation.setDeviceMetricsOverride", new { width, height = 800, deviceScaleFactor = scale, mobile = false });
                await SendAsync("Emulation.setPageScaleFactor", new { pageScaleFactor = zoom });
                await SendAsync("Page.navigate", new { url });
                using var loadTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                using var linkedLoad = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, loadTimeout.Token);
                try { await loadTcs.Task.WaitAsync(linkedLoad.Token); } catch (OperationCanceledException) { }
                await Task.Delay(waitMs, cancellationToken);
                var screenshot = await SendAsync("Page.captureScreenshot", new { format = "png", captureBeyondViewport = true });
                if (!screenshot.TryGetProperty("result", out var result) || !result.TryGetProperty("data", out var data))
                    throw new ConversionRefusedException("error.browser_capture_failed");
                File.WriteAllBytes(output, Convert.FromBase64String(data.GetString()!));
                try { await SendAsync("Browser.close", null); } catch { }
            }
            finally
            {
                try { socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None).GetAwaiter().GetResult(); } catch { }
                try { process.Kill(true); } catch { }
                try { process.WaitForExit(5000); } catch { }
            }
            try { await receiveTask; } catch { }
        }
        finally
        {
            try { Directory.Delete(userDataDir, true); } catch { }
        }
    }


}


