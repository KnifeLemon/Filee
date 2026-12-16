// Translation through an OpenAI-compatible local server (/v1, #1722): only an address on this computer is used, the
// model list comes from /v1/models and the text goes through /v1/chat/completions. A fake server on loopback plays
// llama.cpp's answers.

using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines.Infrastructure;
using Filee.Engines.Translation;
using Xunit;

namespace Filee.Engines.Tests;

// AiServer is static: these tests run on their own, after the parallel classes.
[CollectionDefinition(nameof(AiServerCollection), DisableParallelization = true)]
public sealed class AiServerCollection;

[Collection(nameof(AiServerCollection))]
public class OpenAiServerTests
{
    [Theory]
    [InlineData("http://localhost:8080/v1", "http://127.0.0.1:8080/v1/")]
    [InlineData("localhost:8080/v1/", "http://127.0.0.1:8080/v1/")]
    [InlineData("http://127.0.0.1:1234", "http://127.0.0.1:1234/v1/")]
    [InlineData("http://[::1]:8000/api/v1", "http://[::1]:8000/api/v1/")]
    [InlineData("http://0.0.0.0:8080/v1", "http://127.0.0.1:8080/v1/")]
    [InlineData(" \"http://LOCALHOST:8080/v1\" ", "http://127.0.0.1:8080/v1/")]
    public void Reads_a_local_v1_address_and_keeps_its_path(string value, string expected) =>
        Assert.Equal(expected, OllamaEndpoint.ParseOpenAiBase(value)?.ToString());

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("http://192.168.1.10:8080/v1")]
    [InlineData("http://example.com/v1")]
    [InlineData("https://api.openai.com/v1")]
    [InlineData("http://127.0.0.1.example.com/v1")]
    [InlineData("http://user@localhost:8080/v1")]
    [InlineData("ftp://127.0.0.1/v1")]
    [InlineData("http://localhost:8080//example.com/v1")]
    [InlineData("http://localhost:8080//192.168.1.10:8080/v1")]
    [InlineData("http://localhost:8080///example.com/v1")]
    public void Refuses_an_address_off_this_computer(string? value) =>
        Assert.Null(OllamaEndpoint.ParseOpenAiBase(value));

    [Theory]
    [InlineData("localhost:8080/v1", "http://127.0.0.1:8080/v1")]
    [InlineData("http://user:secret@localhost:8080/v1", "http://localhost:8080/v1")]
    [InlineData("http://key@192.168.1.10:8080/v1", "http://192.168.1.10:8080/v1")]
    [InlineData("http://example.com/a@b", "http://example.com/a@b")]
    [InlineData("  ", null)]
    public void Keeps_the_parsed_address_and_never_a_password(string value, string? expected) =>
        Assert.Equal(expected, OllamaEndpoint.OpenAiAddressToKeep(value));

    [Fact]
    public async Task Translates_through_chat_completions()
    {
        using var server = new FakeV1Server("""{"object":"list","data":[{"id":"my-model"}]}""",
            """{"choices":[{"index":0,"message":{"role":"assistant","content":"<think>hmm</think> Hola "}}]}""");
        using var _ = UseServer(server.Base);

        var service = new TranslationService(new TranslateOptions { Model = "my-model" });
        var result = await service.TranslateTextAsync("Hello", "es", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("Hola", result);
        var body = Assert.Single(server.Posts);
        Assert.Equal("/v1/chat/completions", body.Path);
        using var json = JsonDocument.Parse(body.Body);
        Assert.Equal("my-model", json.RootElement.GetProperty("model").GetString());
        Assert.False(json.RootElement.GetProperty("stream").GetBoolean());
        var messages = json.RootElement.GetProperty("messages");
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Contains("Spanish", messages[0].GetProperty("content").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        Assert.Equal("Hello", messages[1].GetProperty("content").GetString());
        // No key is sent when FILEE_AI_API_KEY wasn't set.
        Assert.Null(body.Authorization);
    }

    [Fact]
    public async Task The_key_is_sent_as_a_bearer_to_the_v1_server()
    {
        using var server = new FakeV1Server("""{"data":[{"id":"my-model"}]}""",
            """{"choices":[{"message":{"content":"Hola"}}]}""");
        using var _ = UseServer(server.Base);
        AiServer.ApiKey = "sk-local-test";

        var service = new TranslationService(new TranslateOptions { Model = "my-model" });
        Assert.Equal("Hola", await service.TranslateTextAsync("Hello", "es", cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal("Bearer sk-local-test", Assert.Single(server.Posts).Authorization);
        Assert.NotNull(AiServer.Request(HttpMethod.Get, AiServer.ModelsUri!).Headers.Authorization);
    }

    [Fact]
    public void The_key_never_goes_to_ollama_or_another_address()
    {
        AiServer.ApiKey = "sk-local-test";
        try
        {
            // Ollama's own API.
            Assert.Null(AiServer.Request(HttpMethod.Get, AiServer.ModelsUri!).Headers.Authorization);
            Assert.Null(AiServer.Request(HttpMethod.Post, new Uri(OllamaEndpoint.Base, "/api/chat")).Headers.Authorization);

            // A /v1 address that isn't on this computer, and a local one outside the /v1 base.
            using (UseServer("http://192.168.1.10:8080/v1"))
            {
                AiServer.ApiKey = "sk-local-test";
                Assert.Null(AiServer.Request(HttpMethod.Get, new Uri("http://192.168.1.10:8080/v1/models")).Headers.Authorization);
            }
            using (UseServer("http://127.0.0.1:8080/v1"))
            {
                AiServer.ApiKey = "sk-local-test";
                Assert.Null(AiServer.Request(HttpMethod.Get, new Uri("http://127.0.0.1:8080/api/tags")).Headers.Authorization);
                Assert.NotNull(AiServer.Request(HttpMethod.Get, new Uri("http://127.0.0.1:8080/v1/models")).Headers.Authorization);
            }
        }
        finally
        {
            AiServer.ApiKey = null;
        }
    }

    [Fact]
    public void The_key_is_taken_out_of_the_environment_when_read()
    {
        Environment.SetEnvironmentVariable(AiServer.ApiKeyVariable, "  sk-local-test  ");
        Assert.Equal("sk-local-test", AiServer.TakeApiKey());
        Assert.Null(Environment.GetEnvironmentVariable(AiServer.ApiKeyVariable));

        Environment.SetEnvironmentVariable(AiServer.ApiKeyVariable, " ");
        Assert.Null(AiServer.TakeApiKey());
    }

    [Fact]
    public async Task A_started_program_does_not_see_the_key()
    {
        Environment.SetEnvironmentVariable(AiServer.ApiKeyVariable, "sk-local-test");
        try
        {
            var (program, args) = OperatingSystem.IsWindows()
                ? (Path.Combine(Environment.SystemDirectory, "cmd.exe"), new[] { "/c", "set" })
                : ("/usr/bin/env", Array.Empty<string>());
            var result = await ProcessRunner.RunAsync(program, args, TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("PATH", result.StandardOutput, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("sk-local-test", result.StandardOutput);
            Assert.DoesNotContain(AiServer.ApiKeyVariable, result.StandardOutput);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AiServer.ApiKeyVariable, null);
        }
    }

    [Fact]
    public async Task Picks_a_listed_model_and_skips_cloud_ones()
    {
        using var server = new FakeV1Server("""{"data":[{"id":"big-cloud"},{"id":"local-one"}]}""", "{}");
        using var _ = UseServer(server.Base);

        Assert.True(await TranslationService.IsLocalOllamaAvailableAsync(TestContext.Current.CancellationToken));
        Assert.Equal("local-one", await TranslationService.GetPreferredLocalOllamaModelAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_model_the_server_does_not_list_is_a_missing_model()
    {
        using var server = new FakeV1Server("""{"data":[{"id":"local-one"}]}""", "{}");
        using var _ = UseServer(server.Base);

        var service = new TranslationService(new TranslateOptions { Model = "llama3.2" });
        var e = await Assert.ThrowsAsync<ConversionRefusedException>(() =>
            service.TranslateTextAsync("Hello", "es", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("error.ai_server_model_not_found", e.ErrorKey);
        Assert.Empty(server.Posts);
    }

    [Fact]
    public async Task An_address_off_this_computer_is_refused_and_shown()
    {
        using var _ = UseServer("http://192.168.1.10:8080/v1");

        Assert.False(await TranslationService.IsLocalOllamaAvailableAsync(TestContext.Current.CancellationToken));
        var service = new TranslationService(new TranslateOptions { Model = "my-model" });
        var e = await Assert.ThrowsAsync<ConversionRefusedException>(() =>
            service.TranslateTextAsync("Hello", "es", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("error.ai_server_not_local", e.ErrorKey);
        Assert.Equal("http://192.168.1.10:8080/v1", e.Detail);
    }

    [Fact]
    public void Ollama_stays_the_default()
    {
        Assert.Equal(AiServerKind.Ollama, new AppSettings().AiServer);
        Assert.Equal(AiServerKind.Ollama, AiServer.Kind);
        Assert.Equal(new Uri(OllamaEndpoint.Base, "/api/tags"), AiServer.ModelsUri);
        // The Ollama model picked in Manage Ollama isn't asked of a /v1 server.
        var settings = new AppSettings { PreferredOllamaModel = "llama3.2" };
        Assert.Equal("llama3.2", settings.PreferredTranslateModel);
        settings.AiServer = AiServerKind.OpenAiCompatible;
        Assert.Null(settings.PreferredTranslateModel);
    }

    /// <summary>Switches the translator to the /v1 server at <paramref name="url"/>, and back to Ollama when disposed.</summary>
    private static Restore UseServer(object url)
    {
        AiServer.Kind = AiServerKind.OpenAiCompatible;
        AiServer.OpenAiUrl = url.ToString();
        return new Restore();
    }

    private sealed class Restore : IDisposable
    {
        public void Dispose()
        {
            AiServer.Kind = AiServerKind.Ollama;
            AiServer.OpenAiUrl = null;
            AiServer.ApiKey = null;
        }
    }

    /// <summary>Answers GET /v1/models and POST /v1/chat/completions like llama.cpp, and records the posts.</summary>
    private sealed class FakeV1Server : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly string _models;
        private readonly string _completion;

        public FakeV1Server(string models, string completion)
        {
            _models = models;
            _completion = completion;
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            Base = new Uri($"http://127.0.0.1:{port}/v1");
            _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            _listener.Start();
            new Thread(Accept) { IsBackground = true, Name = "FakeV1Server" }.Start();
        }

        public Uri Base { get; }

        public List<(string Path, string Body, string? Authorization)> Posts { get; } = [];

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
                catch
                {
                    return;
                }

                var request = context.Request;
                string answer;
                var status = 200;
                if (request.HttpMethod == "GET" && request.Url!.AbsolutePath == "/v1/models")
                    answer = _models;
                else if (request.HttpMethod == "POST" && request.Url!.AbsolutePath == "/v1/chat/completions")
                {
                    using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
                    lock (Posts)
                        Posts.Add((request.Url.AbsolutePath, reader.ReadToEnd(), request.Headers["Authorization"]));
                    answer = _completion;
                }
                else
                {
                    status = 404;
                    answer = "{}";
                }

                var bytes = Encoding.UTF8.GetBytes(answer);
                context.Response.StatusCode = status;
                context.Response.ContentType = "application/json";
                context.Response.ContentLength64 = bytes.Length;
                context.Response.OutputStream.Write(bytes);
                context.Response.Close();
            }
        }
    }
}
