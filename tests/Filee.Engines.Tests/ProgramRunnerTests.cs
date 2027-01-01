// The out-of-process runner behind "Run a program" (#966): no shell, one ArgumentList entry per argument,
// stderr captured, and timeout killing the process.

using Filee.Engines.Infrastructure;

namespace Filee.Engines.Tests;

public sealed class ProgramRunnerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("filee-program-runner-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Script(string name, string windowsBody, string unixBody)
    {
        var path = Path.Combine(_root, name);
        if (OperatingSystem.IsWindows())
            File.WriteAllText(path, windowsBody);
        else
        {
            File.WriteAllText(path, unixBody);
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return path;
    }

    [Fact]
    public async Task Arguments_with_spaces_and_special_characters_reach_the_program_as_single_arguments()
    {
        var file = Path.Combine(_root, "arg with spaces & {name}.txt");
        var script = Script(OperatingSystem.IsWindows() ? "echo.cmd" : "echo.sh",
            "@echo off\r\n> \"%~1\" echo \"%~2\"\r\n",
            "#!/bin/sh\nprintf '%s' \"$2\" > \"$1\"\n");

        var result = await new ProgramRunner().RunAsync(script, [file, "one argument with spaces & {name}"],
            TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.True(result.ExitCode == 0, result.StandardError);
        Assert.Equal("one argument with spaces & {name}", File.ReadAllText(file).Trim().Trim('"'));
    }

    [Fact]
    public async Task A_non_zero_exit_code_and_stderr_are_reported()
    {
        var script = Script(OperatingSystem.IsWindows() ? "fail.cmd" : "fail.sh",
            "@echo off\r\necho something went wrong 1>&2\r\nexit /b 7\r\n",
            "#!/bin/sh\necho 'something went wrong' >&2\nexit 7\n");

        var result = await new ProgramRunner().RunAsync(script, [], TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(7, result.ExitCode);
        Assert.Contains("something went wrong", result.StandardError);
    }

    [Fact]
    public async Task A_program_past_its_timeout_is_stopped()
    {
        var (executable, arguments) = OperatingSystem.IsWindows()
            ? ("C:\\Windows\\System32\\WindowsPowerShell\\v1.0\\powershell.exe",
                new[] { "-NoProfile", "-Command", "Start-Sleep -Seconds 30" })
            : ("/bin/sh", new[] { "-c", "sleep 30" });

        await Assert.ThrowsAsync<TimeoutException>(() =>
            new ProgramRunner().RunAsync(executable, arguments, TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
    }
}
