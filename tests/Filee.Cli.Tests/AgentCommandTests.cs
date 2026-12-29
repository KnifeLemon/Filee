// 'filee agent' prints the agent guide built into the CLI, without loading settings or engines.

using System.Text.Json;

namespace Filee.Cli.Tests;

public sealed class AgentCommandTests
{
    private static readonly Func<CliHost> NoHost = () => throw new InvalidOperationException("The agent guide must not initialize engines.");

    [Fact]
    public async Task Agent_prints_the_skill_without_loading_engines()
    {
        var output = new StringWriter();
        var errors = new StringWriter();

        var code = await Cli.RunAsync(["agent"], output, errors, TestContext.Current.CancellationToken, NoHost);

        Assert.Equal(Cli.Success, code);
        Assert.Equal("", errors.ToString());
        var text = output.ToString();
        Assert.Contains("name: filee", text);
        Assert.Contains("filee version", text);
        Assert.Contains("filee formats md --json", text);
        Assert.Contains("filee convert", text);
    }

    [Fact]
    public async Task Agent_with_json_prints_one_json_document_with_the_skill()
    {
        var output = new StringWriter();
        var errors = new StringWriter();

        var code = await Cli.RunAsync(["agent", "--json"], output, errors, TestContext.Current.CancellationToken, NoHost);

        Assert.Equal(Cli.Success, code);
        Assert.Equal("", errors.ToString());
        using var doc = JsonDocument.Parse(output.ToString());
        Assert.Contains("filee formats md --json", doc.RootElement.GetProperty("skill").GetString());
    }

    [Fact]
    public async Task Agent_quiet_prints_nothing()
    {
        var output = new StringWriter();
        var errors = new StringWriter();

        var code = await Cli.RunAsync(["agent", "--quiet"], output, errors, TestContext.Current.CancellationToken, NoHost);

        Assert.Equal(Cli.Success, code);
        Assert.Equal("", output.ToString());
        Assert.Equal("", errors.ToString());
    }

    [Fact]
    public async Task Plain_help_points_to_the_agent_command()
    {
        var output = new StringWriter();
        var errors = new StringWriter();

        var code = await Cli.RunAsync([], output, errors, TestContext.Current.CancellationToken, NoHost);

        Assert.Equal(Cli.Success, code);
        Assert.Contains("filee agent [--json]", output.ToString());
        Assert.Contains("run 'filee agent'", output.ToString());

        var detailed = new StringWriter();
        Assert.Equal(Cli.Success, await Cli.RunAsync(["help", "agent"], detailed, errors, TestContext.Current.CancellationToken, NoHost));
        Assert.Contains("Usage: filee agent", detailed.ToString());
    }
}
