// How long a translate request waits for the AI server's answer (#2222): its own timer per request, set in the AI
// server window, so a slow model on a long file isn't cut off at a fixed 2 minutes.

using System.Diagnostics;
using System.Net;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines.Translation;
using Xunit;

namespace Filee.Engines.Tests;

[Collection(nameof(AiServerCollection))]
public class AiServerTimeoutTests : IDisposable
{
    private const string V1 = "http://127.0.0.1:8080/v1";

    public void Dispose()
    {
        AiServer.Kind = AiServerKind.Ollama;
        AiServer.OpenAiUrl = null;
        AiServer.AnswerTimeout = AiServer.DefaultAnswerTimeout;
    }

    [Fact]
    public void The_default_is_two_minutes_and_a_value_outside_one_to_sixty_is_clamped()
    {
        Assert.Equal(2, new AppSettings().AiServerTimeoutMinutes);
        Assert.Equal(TimeSpan.FromMinutes(2), new AppSettings().AiServerTimeout);
        Assert.Equal(TimeSpan.FromMinutes(2), AiServer.AnswerTimeout);

        Assert.Equal(TimeSpan.FromMinutes(1), new AppSettings { AiServerTimeoutMinutes = 0 }.AiServerTimeout);
        Assert.Equal(TimeSpan.FromMinutes(1), new AppSettings { AiServerTimeoutMinutes = -5 }.AiServerTimeout);
        Assert.Equal(TimeSpan.FromMinutes(60), new AppSettings { AiServerTimeoutMinutes = 1000 }.AiServerTimeout);
        Assert.Equal(TimeSpan.FromMinutes(17), new AppSettings { AiServerTimeoutMinutes = 17 }.AiServerTimeout);

        // What the app and the CLI hand to the translator.
        AiServer.AnswerTimeout = new AppSettings { AiServerTimeoutMinutes = 1000 }.AiServerTimeout;
        Assert.Equal(TimeSpan.FromMinutes(60), AiServer.AnswerTimeout);
        AiServer.AnswerTimeout = TimeSpan.Zero;
        Assert.Equal(AiServer.DefaultAnswerTimeout, AiServer.AnswerTimeout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_request_that_outlasts_the_timeout_fails_with_the_timeout_error(bool openAi)
    {
        UseServer(openAi);
        AiServer.AnswerTimeout = TimeSpan.FromMilliseconds(200);
        using var http = new HttpClient(new FakeServer(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct); // never answers, until it is cancelled
            return Answer("{}");
        }), disposeHandler: true)
        { Timeout = Timeout.InfiniteTimeSpan };

        var service = new TranslationService(new TranslateOptions { Model = "my-model" }, http);
        var clock = Stopwatch.StartNew();
        var e = await Assert.ThrowsAsync<ConversionRefusedException>(() =>
            service.TranslateTextAsync("Hello", "es", cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal("error.ai_server_timeout", e.ErrorKey);
        Assert.Equal("0", e.Detail); // minutes, as the message shows them: whole in practice (1 to 60)
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), "the call hung instead of timing out");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_slow_answer_within_the_timeout_succeeds(bool openAi)
    {
        UseServer(openAi);
        AiServer.AnswerTimeout = TimeSpan.FromSeconds(20);
        using var http = new HttpClient(new FakeServer(async (_, ct) =>
        {
            await Task.Delay(400, ct);
            return Answer(openAi
                ? """{"choices":[{"message":{"content":"Hola"}}]}"""
                : """{"response":"Hola"}""");
        }), disposeHandler: true)
        { Timeout = Timeout.InfiniteTimeSpan };

        var service = new TranslationService(new TranslateOptions { Model = "my-model" }, http);
        Assert.Equal("Hola", await service.TranslateTextAsync("Hello", "es", cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_callers_cancel_is_still_a_cancel_not_the_timeout_error(bool openAi)
    {
        UseServer(openAi);
        AiServer.AnswerTimeout = TimeSpan.FromMinutes(5);
        using var http = new HttpClient(new FakeServer(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return Answer("{}");
        }), disposeHandler: true)
        { Timeout = Timeout.InfiniteTimeSpan };

        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancel.CancelAfter(200);
        var service = new TranslationService(new TranslateOptions { Model = "my-model" }, http);
        var e = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.TranslateTextAsync("Hello", "es", cancellationToken: cancel.Token));

        Assert.IsNotType<ConversionRefusedException>(e);
        Assert.True(cancel.IsCancellationRequested);
    }

    private static void UseServer(bool openAi)
    {
        AiServer.Kind = openAi ? AiServerKind.OpenAiCompatible : AiServerKind.Ollama;
        AiServer.OpenAiUrl = openAi ? V1 : null;
    }

    private static HttpResponseMessage Answer(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    /// <summary>The model checks answer at once (Ollama's /api/show, the /v1 model list); the translate request is the test's.</summary>
    private sealed class FakeServer(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> translate) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/api/show", StringComparison.Ordinal))
                return Task.FromResult(Answer("{}"));
            if (path.EndsWith("/models", StringComparison.Ordinal))
                return Task.FromResult(Answer("""{"data":[{"id":"my-model"}]}"""));
            return translate(request, cancellationToken);
        }
    }
}
