using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Filee.Engines.Translation;
using Xunit;

namespace Filee.Engines.Tests;

// The slow-answer test times a 2 s limit, so it runs on its own after the parallel classes, not beside them.
[CollectionDefinition(nameof(OllamaTimingCollection), DisableParallelization = true)]
public sealed class OllamaTimingCollection;

[Collection(nameof(OllamaTimingCollection))]
public class OllamaEndpointTests
{
    [Theory]
    [InlineData(null, "http://127.0.0.1:11434/")]
    [InlineData("", "http://127.0.0.1:11434/")]
    [InlineData("   ", "http://127.0.0.1:11434/")]
    [InlineData(":8080", "http://127.0.0.1:8080/")]
    [InlineData("127.0.0.1:8080", "http://127.0.0.1:8080/")]
    [InlineData("127.0.0.1", "http://127.0.0.1:11434/")]
    [InlineData("127.0.0.2:8080", "http://127.0.0.2:8080/")]
    [InlineData("localhost:9000", "http://127.0.0.1:9000/")]
    [InlineData("LOCALHOST", "http://127.0.0.1:11434/")]
    [InlineData("http://127.0.0.1:8080", "http://127.0.0.1:8080/")]
    [InlineData("http://localhost:8080/", "http://127.0.0.1:8080/")]
    [InlineData("http://127.0.0.1:8080/ollama", "http://127.0.0.1:8080/")]
    [InlineData("http://localhost", "http://127.0.0.1:80/")]
    [InlineData("https://127.0.0.1", "https://127.0.0.1:443/")]
    [InlineData("\"127.0.0.1:8080\"", "http://127.0.0.1:8080/")]
    [InlineData("[::1]:8080", "http://[::1]:8080/")]
    [InlineData("::1", "http://[::1]:11434/")]
    [InlineData("0.0.0.0", "http://127.0.0.1:11434/")]
    [InlineData("0.0.0.0:8080", "http://127.0.0.1:8080/")]
    [InlineData("[::]:8080", "http://[::1]:8080/")]
    [InlineData("127.0.0.1:99999", "http://127.0.0.1:11434/")]
    [InlineData("127.0.0.1:abc", "http://127.0.0.1:11434/")]
    public void Follows_OLLAMA_HOST_when_it_names_this_computer(string? value, string expected)
    {
        var (baseUri, ignored) = OllamaEndpoint.Resolve(value);

        Assert.Equal(new Uri(expected), baseUri);
        Assert.Null(ignored);
    }

    [Theory]
    [InlineData("192.168.1.10:11434")]
    [InlineData("10.0.0.5")]
    [InlineData("203.0.113.5:8080")]
    [InlineData("example.com:11434")]
    [InlineData("http://ollama.example.com")]
    [InlineData("https://203.0.113.5:443")]
    [InlineData("ollama.com")]
    [InlineData("localhost.example.com:11434")]
    [InlineData("127.0.0.1.nip.io:11434")]
    [InlineData("[fe80::1]:11434")]
    [InlineData("[2001:db8::1]:11434")]
    [InlineData("ftp://127.0.0.1:21")]
    [InlineData("[::1")]
    [InlineData("[::1]x")]
    public void Ignores_OLLAMA_HOST_that_points_off_this_computer(string value)
    {
        var (baseUri, ignored) = OllamaEndpoint.Resolve(value);

        Assert.Null(OllamaEndpoint.Parse(value));
        Assert.Equal(OllamaEndpoint.DefaultBase, baseUri);
        Assert.Equal(value, ignored);
    }

    [Fact]
    public void Address_has_no_trailing_slash()
    {
        Assert.Equal("http://127.0.0.1:11434", OllamaEndpoint.DefaultBase.GetLeftPart(UriPartial.Authority));
        Assert.False(OllamaEndpoint.Address.EndsWith('/'));
    }

    [Fact]
    public async Task A_slow_Ollama_still_counts_as_running()
    {
        // An Ollama that is busy loading a model can take a while to list its models. The old 250 ms limit called
        // that "not available"; the background check now waits long enough.
        // The short limit is checked against a much slower answer: on a busy test machine its cancellation can fire
        // late, and a quicker answer then sometimes got in first.
        var firstCheckLimit = TimeSpan.FromMilliseconds(250);
        var slowAnswer = TimeSpan.FromMilliseconds(400);
        using var slow = new SlowServer(TimeSpan.Zero);
        using var slower = new SlowServer(TimeSpan.FromSeconds(5));
        var ct = TestContext.Current.CancellationToken;

        Assert.False(await TranslatorConverter.IsServerAnsweringAsync(new Uri(slower.Base, "/api/tags"), firstCheckLimit, ct));

        // One quick answer first, so the timed check below measures the server's delay and not the listener
        // starting up, the first connection or the first-call JIT on a busy runner.
        await TranslatorConverter.IsServerAnsweringAsync(new Uri(slow.Base, "/api/tags"), TranslatorConverter.CheckLimit, ct);
        slow.Delay = slowAnswer;

        var clock = Stopwatch.StartNew();
        var answered = await TranslatorConverter.IsServerAnsweringAsync(new Uri(slow.Base, "/api/tags"), TranslatorConverter.CheckLimit, ct);
        clock.Stop();

        Assert.True(answered, $"A {slowAnswer.TotalMilliseconds} ms answer was refused after {clock.ElapsedMilliseconds} ms");
        Assert.True(clock.Elapsed > firstCheckLimit, $"The answer came after {clock.ElapsedMilliseconds} ms, not slower than the first check allows");
    }

    [Fact]
    public async Task Nothing_listening_is_not_running()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        Assert.False(await TranslatorConverter.IsServerAnsweringAsync(new Uri($"http://127.0.0.1:{port}/api/tags"), TranslatorConverter.CheckLimit, TestContext.Current.CancellationToken));
    }

    /// <summary>Answers <c>/api/tags</c> with an empty model list after a delay, like a busy Ollama.</summary>
    /// <remarks>
    /// Accepting and answering run on threads of their own, not the thread pool: with the other test classes
    /// running alongside, a pool-based server could start its delay late and answer well after it.
    /// </remarks>
    private sealed class SlowServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private long _delayTicks;

        public SlowServer(TimeSpan delay)
        {
            Delay = delay;

            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            Base = new Uri($"http://127.0.0.1:{port}");
            _listener.Prefixes.Add($"{Base}");
            _listener.Start();
            new Thread(Accept) { IsBackground = true, Name = "SlowServer accept" }.Start();
        }

        public Uri Base { get; }

        /// <summary>How long each request waits before its answer; read when the request arrives.</summary>
        public TimeSpan Delay
        {
            get => TimeSpan.FromTicks(Interlocked.Read(ref _delayTicks));
            set => Interlocked.Exchange(ref _delayTicks, value.Ticks);
        }

        public void Dispose() => _listener.Close();

        private void Accept()
        {
            while (true)
            {
                HttpListenerContext context;
                try
                {
                    context = _listener.GetContext();
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }
                var delay = Delay;
                new Thread(() => Answer(context, delay)) { IsBackground = true, Name = "SlowServer answer" }.Start();
            }
        }

        private static void Answer(HttpListenerContext context, TimeSpan delay)
        {
            try
            {
                Thread.Sleep(delay);
                var body = Encoding.UTF8.GetBytes("""{"models":[]}""");
                context.Response.ContentType = "application/json";
                context.Response.ContentLength64 = body.Length;
                context.Response.OutputStream.Write(body);
                context.Response.Close();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or IOException or InvalidOperationException)
            {
                // The client gave up first (the short-limit check), or the test is over.
            }
        }
    }
}
