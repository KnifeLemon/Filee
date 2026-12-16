// The administrator policy that turns AI off (#1592): the AI engines aren't created, their downloads aren't offered,
// and no request goes to the AI server. Without the policy everything is there as before.

using Filee.Core.Platform;
using Filee.Engines.Infrastructure;
using Filee.Engines.Translation;

namespace Filee.Engines.Tests;

[CollectionDefinition("AI policy", DisableParallelization = true)]
public class AiPolicyCollection;

[Collection("AI policy")]
public class AiPolicyEngineTests
{
    private static void With(bool off, Action check)
    {
        var before = AiPolicy.DisablesAi;
        try
        {
            AiPolicy.DisablesAi = off;
            check();
        }
        finally
        {
            AiPolicy.DisablesAi = before;
        }
    }

    private static HashSet<string> Converters() =>
        [.. EngineRegistry.CreateAll(new EngineEnvironment(Path.GetTempPath())).Select(c => c.Id)];

    [Fact]
    public void The_ai_engines_are_left_out_only_while_the_policy_is_on()
    {
        With(false, () => Assert.Superset(new HashSet<string>(AiPolicy.ConverterIds), Converters()));
        With(true, () =>
        {
            var ids = Converters();
            Assert.Empty(ids.Intersect(AiPolicy.ConverterIds));
            Assert.Contains("ffmpeg", ids);
            Assert.Contains("magick", ids);
        });
    }

    [Fact]
    public void Their_downloads_are_not_offered()
    {
        With(false, () => Assert.Contains(EngineDownloads.Packages, p => p.Id == "upscayl-bin" || p.Id == "whisper"));
        With(true, () =>
        {
            Assert.DoesNotContain(EngineDownloads.Packages, p => AiPolicy.PackageIds.Contains(p.Id));
            Assert.Contains(EngineDownloads.Packages, p => p.Id == "ffmpeg");
        });
    }

    [Fact]
    public async Task The_ai_server_is_not_asked()
    {
        var before = AiPolicy.DisablesAi;
        try
        {
            AiPolicy.DisablesAi = true;
            Assert.False(await TranslatorConverter.IsServerAnsweringAsync(new Uri("http://127.0.0.1:11434/api/tags"), TimeSpan.FromSeconds(1),
                TestContext.Current.CancellationToken));
            Assert.Throws<InvalidOperationException>(() => AiServer.Request(HttpMethod.Get, new Uri("http://127.0.0.1:11434/api/tags")));
        }
        finally
        {
            AiPolicy.DisablesAi = before;
        }
    }
}
