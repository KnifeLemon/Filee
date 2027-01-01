// End-to-end CLI tests for age encryption and decryption (#2089), including --passphrase - from stdin.

using System.Text;

namespace Filee.Cli.Tests;

public sealed class AgeCliTests : IDisposable
{
    private readonly string _settings = Path.Combine(Path.GetTempPath(), "filee-age-cli-settings", Guid.NewGuid().ToString("N")[..8]);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "filee-age-cli", Guid.NewGuid().ToString("N")[..8]);

    public AgeCliTests() => Directory.CreateDirectory(_folder);

    [Fact]
    public async Task Passphrase_from_stdin_encrypts_and_decrypts_without_leaking_it()
    {
        var source = Path.Combine(_folder, "notes.txt");
        var content = "Post-quantum age payload\n" + new string('Z', 70_000);
        await File.WriteAllTextAsync(source, content, TestContext.Current.CancellationToken);
        var passphrase = "eight random words for the test";

        var (encryptCode, encryptOut, encryptErr) = await RunWithStdin(passphrase,
            "convert", source, "--to", "age", "--passphrase", "-");
        Assert.True(encryptCode == 0, encryptErr + encryptOut);
        Assert.DoesNotContain(passphrase, encryptOut + encryptErr);
        var ageFile = Path.Combine(_folder, "notes.txt.age");
        Assert.True(File.Exists(ageFile));
        Assert.DoesNotContain(passphrase, Encoding.UTF8.GetString(await File.ReadAllBytesAsync(ageFile, TestContext.Current.CancellationToken)));

        var outFolder = Directory.CreateDirectory(Path.Combine(_folder, "restored")).FullName;
        var (decryptCode, decryptOut, decryptErr) = await RunWithStdin(passphrase,
            "convert", ageFile, "--to", "same", "--passphrase", "-", "-o", outFolder);
        Assert.True(decryptCode == 0, decryptErr + decryptOut);
        Assert.Equal(content, File.ReadAllText(Path.Combine(outFolder, "notes.txt")));
    }

    [Fact]
    public async Task Wrong_passphrase_fails_with_a_clear_error()
    {
        var source = Path.Combine(_folder, "secret.txt");
        await File.WriteAllTextAsync(source, "secret", TestContext.Current.CancellationToken);
        var (code, _, errors) = await Run("convert", source, "--to", "age", "--passphrase", "right");
        Assert.Equal(0, code);
        var ageFile = Path.Combine(_folder, "secret.txt.age");
        var wrong = await Run("convert", ageFile, "--to", "same", "--passphrase", "wrong");
        Assert.Equal(1, wrong.Code);
        Assert.Contains("passphrase", wrong.Output + wrong.Errors, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Options_parse_passphrase_and_same_target()
    {
        var options = CliOptions.Parse(["convert", "a.txt", "--to", "age", "--passphrase", "-"]);
        Assert.Null(options.Error);
        Assert.Equal("-", options.AgePassphrase);
        var same = CliOptions.Parse(["convert", "a.age", "--to", "same", "--passphrase", "words"]);
        Assert.Null(same.Error);
        Assert.Contains("same", Help.Text("convert"), StringComparison.Ordinal);
        Assert.Contains("--passphrase", Help.Text("convert"), StringComparison.Ordinal);
    }

    private async Task<(int Code, string Output, string Errors)> RunWithStdin(string stdin, params string[] args)
    {
        var previous = Console.In;
        using var reader = new StringReader(stdin + "\n");
        try
        {
            Console.SetIn(reader);
            return await Run(args);
        }
        finally
        {
            Console.SetIn(previous);
        }
    }

    private async Task<(int Code, string Output, string Errors)> Run(params string[] args)
    {
        var output = new StringWriter();
        var errors = new StringWriter();
        var code = await Cli.RunAsync(args, output, errors, TestContext.Current.CancellationToken, () => CliHost.Create(_settings));
        return (code, output.ToString(), errors.ToString());
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, true); } catch (IOException) { }
        try { Directory.Delete(_settings, true); } catch (IOException) { }
    }
}
