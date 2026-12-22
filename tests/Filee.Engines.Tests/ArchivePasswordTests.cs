// Encrypted archives (#1791): the app asks for the password and tries again until it opens or is cancelled, the CLI
// gives it up front, and the password is never part of a message. 7-Zip is hidden: Filee's own readers decrypt.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Archives;

namespace Filee.Engines.Tests;

public sealed class ArchivePasswordTests(EngineFixture fx) : IClassFixture<EngineFixture>, IDisposable
{
    private const string Password = "s3cret pass-w0rd!";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Preset Extract => BuiltInData.CreatePresets().Single(p => p.Id == "extract");

    private static string Problems(ConversionJob job) => string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}"));

    private readonly IDisposable _hidden = SevenZip.Hide();

    public void Dispose() => _hidden.Dispose();

    private static readonly TestEntry Secret = new("secret.txt", "hidden text"u8.ToArray());

    /// <summary>
    /// A ZIP (entries encrypted), a 7z with encrypted names (even the listing needs the password) and a RAR; the 7z
    /// second.
    /// </summary>
    private static async Task<string[]> LockedAsync(string dir)
    {
        string[] paths = [Path.Combine(dir, "locked.zip"), Path.Combine(dir, "locked7.7z"), Path.Combine(dir, "lockedr.rar")];
        await File.WriteAllBytesAsync(paths[0], EncryptedArchiveBuilders.Zip([new(Secret, ZipLock.Aes256)], Password), Ct);
        await File.WriteAllBytesAsync(paths[1], ArchiveFormatBuilders.SevenZip([Secret], password: Password, lockNames: true), Ct);
        await File.WriteAllBytesAsync(paths[2], EncryptedArchiveBuilders.Rar5([Secret], Password), Ct);
        return paths;
    }

    [Fact]
    public async Task The_typed_password_unpacks_and_is_tried_on_the_next_archive()
    {
        var dir = fx.NewFolder();
        var asked = new List<ArchivePasswordRequest>();

        var job = await fx.ConvertAsync(await LockedAsync(dir), Extract, askArchivePassword: (request, _) =>
        {
            asked.Add(request);
            return Task.FromResult<string?>(Password);
        });

        Assert.True(job.State == JobState.Completed, Problems(job));
        // The failed try's folder name is freed: "locked", never "locked (2)".
        Assert.Equal(["locked", "locked7", "lockedr"], job.Outputs.Select(Path.GetFileName).Order());
        // Kept only while the job runs.
        Assert.Null(job.ArchivePassword);
        foreach (var folder in job.Outputs)
            Assert.Equal("hidden text", await File.ReadAllTextAsync(Path.Combine(folder, "secret.txt"), Ct));
        // Asked once: the other archives opened with the password that worked. Either may ask first, as files run in
        // parallel.
        var request = Assert.Single(asked);
        Assert.False(request.WrongPassword);
    }

    [Fact]
    public async Task A_wrong_password_is_asked_again_and_cancel_fails_the_file()
    {
        var dir = fx.NewFolder();
        var sevenZip = (await LockedAsync(dir))[1];
        var answers = new Queue<string?>(["wrong one", Password]);
        var asked = new List<ArchivePasswordRequest>();
        Task<string?> Answer(ArchivePasswordRequest request, CancellationToken _)
        {
            asked.Add(request);
            return Task.FromResult(answers.Dequeue());
        }

        var job = await fx.ConvertAsync([sevenZip], Extract, askArchivePassword: Answer);

        Assert.True(job.State == JobState.Completed, Problems(job));
        Assert.Equal([false, true], asked.Select(r => r.WrongPassword));

        answers = new Queue<string?>(["wrong one", null]);
        asked.Clear();
        job = await fx.ConvertAsync([sevenZip], Extract, askArchivePassword: Answer);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Contains("password is wrong", job.Files[0].ErrorDetail);
        Assert.DoesNotContain("wrong one", job.Files[0].ErrorDetail);
        Assert.Equal(2, asked.Count);
    }

    [Fact]
    public async Task A_password_given_up_front_unpacks_without_asking()
    {
        var dir = fx.NewFolder();
        var archives = await LockedAsync(dir);

        var job = await fx.ConvertAsync(archives, Extract, archivePassword: new ArchivePassword(Password));
        Assert.True(job.State == JobState.Completed, Problems(job));

        job = await fx.ConvertAsync(archives, Extract, archivePassword: new ArchivePassword("not it"));
        Assert.Equal(JobState.Failed, job.State);
        Assert.All(job.Files, file =>
        {
            Assert.Contains("the password is wrong", file.ErrorDetail);
            Assert.DoesNotContain("not it", file.ErrorDetail);
        });
        Assert.Equal("(hidden)", new ArchivePassword(Password).ToString());
    }

    [Fact]
    public async Task With_skip_on_a_name_clash_the_retry_is_not_skipped()
    {
        var dir = fx.NewFolder();
        var sevenZip = (await LockedAsync(dir))[1];
        var preset = Extract;
        preset.Output.Conflict = ConflictPolicy.Skip;

        var job = await fx.ConvertAsync([sevenZip], preset, askArchivePassword: (_, _) => Task.FromResult<string?>(Password));

        Assert.True(job.State == JobState.Completed, Problems(job));
        var folder = Assert.Single(job.Outputs);
        Assert.Equal("locked7", Path.GetFileName(folder));
        Assert.Equal("hidden text", await File.ReadAllTextAsync(Path.Combine(folder, "secret.txt"), Ct));
    }

    [Fact]
    public async Task A_korean_password_opens_a_7z()
    {
        var dir = fx.NewFolder();
        const string korean = "비밀번호 열쇠";
        var sevenZip = Path.Combine(dir, "korean.7z");
        await File.WriteAllBytesAsync(sevenZip, ArchiveFormatBuilders.SevenZip([Secret], password: korean, lockNames: true), Ct);

        var job = await fx.ConvertAsync([sevenZip], Extract, askArchivePassword: (_, _) => Task.FromResult<string?>(korean));

        Assert.True(job.State == JobState.Completed, Problems(job));
        Assert.Equal("hidden text", await File.ReadAllTextAsync(Path.Combine(Assert.Single(job.Outputs), "secret.txt"), Ct));
    }

    [Fact]
    public async Task Cancelling_while_asked_ends_as_cancelled()
    {
        var dir = fx.NewFolder();
        var sevenZip = (await LockedAsync(dir))[1];
        ConversionJob? running = null;

        var job = await fx.ConvertAsync([sevenZip], Extract, askArchivePassword: (_, _) =>
        {
            running!.Cancel();
            return Task.FromResult<string?>(null);
        }, onJob: j => running = j);

        Assert.Equal(JobState.Cancelled, job.State);
    }

    [Fact]
    public async Task Without_a_password_it_fails_as_before()
    {
        var dir = fx.NewFolder();

        var job = await fx.ConvertAsync(await LockedAsync(dir), Extract);

        Assert.Equal(JobState.Failed, job.State);
        Assert.All(job.Files, file => Assert.Contains("password-protected", file.ErrorDetail));
    }
}
