// rhwp (https://github.com/edwardkim/rhwp, MIT), an independent reader, writer and renderer of HWP and HWPX, for tests
// only: it checks the HWP files Filee writes, makes HWP files Filee didn't write, and is the yardstick of the render
// quality harness. Filee neither ships nor runs it. It is looked for in engines/rhwp in the repository, where
// build/fetch-engines.ps1 -Only rhwp puts it (the CI's Windows x64 job does); without it these tests are skipped.

using Filee.Engines.Infrastructure;

namespace Filee.Engines.Tests;

internal static class Rhwp
{
    public const string Missing = "rhwp not found (pwsh build/fetch-engines.ps1 -Only rhwp)";

    /// <summary>The program, or null when it wasn't fetched.</summary>
    public static string? Executable { get; } = Find();

    public static void SkipUnlessThere() => Assert.SkipUnless(Executable is not null, Missing);

    /// <summary>HWPX → HWP.</summary>
    public static Task ToHwpAsync(string hwpx, string hwp, CancellationToken cancellationToken) =>
        RunAsync(["convert", hwpx, hwp], hwpx, hwp, cancellationToken);

    /// <summary>HWP → HWPX.</summary>
    public static Task ToHwpxAsync(string hwp, string hwpx, CancellationToken cancellationToken) =>
        RunAsync(["export-hwpx", hwp, hwpx], hwp, hwpx, cancellationToken);

    /// <summary>HWPX or HWP → PDF.</summary>
    public static Task ToPdfAsync(string document, string pdf, CancellationToken cancellationToken) =>
        RunAsync(["export-pdf", document, "-o", pdf], document, pdf, cancellationToken);

    private static async Task RunAsync(string[] arguments, string input, string output, CancellationToken cancellationToken)
    {
        ProcessResult result;
        try
        {
            result = await ProcessRunner.RunAsync(Executable ?? throw new InvalidOperationException(Missing), arguments, TimeSpan.FromMinutes(5), cancellationToken);
        }
        catch (TimeoutException ex)
        {
            throw new TimeoutException($"rhwp hangs on {Path.GetFileName(input)}", ex);
        }
        if (!File.Exists(output) || new FileInfo(output).Length == 0)
            throw new InvalidOperationException($"rhwp {arguments[0]} failed on {Path.GetFileName(input)} (exit {result.ExitCode}): {result.StandardError.Trim()}");
    }

    private static string? Find()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Filee.slnx")))
                return Path.Combine(dir.FullName, "engines", "rhwp", OperatingSystem.IsWindows() ? "rhwp.exe" : "rhwp") is var exe && File.Exists(exe) ? exe : null;
        return null;
    }
}
