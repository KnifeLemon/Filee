// Watches one folder (WatchRule) and converts files that arrive in it. Used by the tray app (Settings → Watch folders)
// and by "filee watch". A file is converted only once it is complete: it must keep the same size and time for
// SettleTime and open without sharing (on Windows; macOS and Linux don't lock files being written, so there only
// the longer wait and Finder's copy-in-progress date count), so downloads and copies still in progress are left alone. Temporary files,
// the output folder and the originals folder are never picked up, so converted files can't loop back in.

using System.Collections.Concurrent;
using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Platform;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Filee.Core.Watching;

/// <summary>Converts files that land in a watched folder.</summary>
public sealed class FolderWatcher : IAsyncDisposable
{
    /// <summary>Converts a batch of complete files and returns the finished job (null when it could not start).</summary>
    public delegate Task<ConversionJob?> ConvertFiles(IReadOnlyList<string> files, CancellationToken cancellationToken);

    /// <summary>
    /// Default time a file must stay unchanged before it is converted. Longer on macOS and Linux: there a file
    /// still being written can be opened exclusively all the same, so only the wait tells a paused copy from a
    /// finished one.
    /// </summary>
    public static readonly TimeSpan DefaultSettleTime = TimeSpan.FromSeconds(OperatingSystem.IsWindows() ? 2 : 5);

    /// <summary>The creation date Finder gives a file while it is still copying it (24 January 1984).</summary>
    private static readonly DateTime FinderCopyInProgress = new(1984, 1, 24);

    private static readonly HashSet<string> TemporaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tmp", ".temp", ".part", ".partial", ".crdownload", ".download", ".opdownload", ".!ut", ".filepart",
    };

    private static readonly HashSet<string> SystemFiles = new(StringComparer.OrdinalIgnoreCase) { "desktop.ini", "thumbs.db" };

    /// <summary>
    /// How long a file that starts with nothing but zeros may wait for its data (see <see cref="HasDataAtStart"/>). Then
    /// it goes to the conversion all the same: some formats do start that way, and a damaged file gets its error.
    /// </summary>
    private static readonly TimeSpan NoDataLimit = TimeSpan.FromSeconds(30);

    /// <summary>How long a file that failed waits for its one retry, for whatever kept it from being read to let go.</summary>
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(10);

    private readonly ConvertFiles _convert;
    private readonly ILogger _log;
    private readonly TimeSpan _settleTime;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, Candidate> _pending = new(FileSystemPaths.Comparer);
    private readonly GeneratedWatchOutputs _results;
    private readonly HashSet<string> _handled = new(FileSystemPaths.Comparer);
    private readonly HashSet<string> _retried = new(FileSystemPaths.Comparer);
    private readonly SemaphoreSlim _busy = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private FileSystemWatcher? _watcher;
    private ITimer? _timer;

    /// <param name="rule">The folder and its options; the watcher keeps its own copy.</param>
    /// <param name="convert">Runs the conversion (the app's queue or the command line's).</param>
    /// <param name="settleTime">How long a file must stay unchanged; <see cref="DefaultSettleTime"/> if null.</param>
    /// <param name="time">Clock (tests use a fake one).</param>
    public FolderWatcher(WatchRule rule, ConvertFiles convert, ILogger? log = null, TimeSpan? settleTime = null, TimeProvider? time = null)
    {
        Rule = rule.Clone();
        _convert = convert;
        _log = log ?? NullLogger.Instance;
        _settleTime = settleTime ?? DefaultSettleTime;
        _time = time ?? TimeProvider.System;
        _results = new GeneratedWatchOutputs(Rule);
        try { _results.Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            _log.LogWarning(ex, "Could not load generated results for watch folder {Folder}", Rule.Folder);
        }
    }

    public WatchRule Rule { get; }

    /// <summary>Why the folder is not being watched (it does not exist, access denied), or null.</summary>
    public string? Error { get; private set; }

    /// <summary>Raised after each converted batch (on a background thread).</summary>
    public event EventHandler<ConversionJob>? Converted;

    /// <summary>
    /// Starts watching. With <see cref="AfterConversion.MoveToOriginals"/> the files already in the folder are
    /// converted too (they are what arrived while nobody was watching); with <see cref="AfterConversion.Keep"/>
    /// only new files are, because the old ones were converted before. Returns false when the folder can't be watched.
    /// </summary>
    public bool Start()
    {
        if (!Directory.Exists(Rule.Folder))
        {
            Error = $"Folder not found: {Rule.Folder}";
            return false;
        }
        try
        {
            _watcher = new FileSystemWatcher(Rule.Folder)
            {
                IncludeSubdirectories = Rule.IncludeSubfolders,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                InternalBufferSize = 64 * 1024,
            };
            _watcher.Created += (_, e) => Notice(e.FullPath);
            _watcher.Changed += (_, e) => Notice(e.FullPath);
            _watcher.Renamed += (_, e) => Notice(e.FullPath);
            _watcher.Error += (_, e) =>
            {
                // The change buffer overflowed (thousands of files at once): look at the folder itself.
                _log.LogWarning(e.GetException(), "Watching {Folder} missed changes; rescanning", Rule.Folder);
                ScanExisting();
            };
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Error = ex.Message;
            return false;
        }

        if (Rule.Originals == AfterConversion.MoveToOriginals)
            ScanExisting();
        _timer = _time.CreateTimer(_ => _ = ProcessPendingAsync(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        Error = null;
        return true;
    }

    /// <summary>Registers a file that appeared or changed; it is converted once it has settled.</summary>
    public void Notice(string path)
    {
        if (Presets.FolderCopy.IsWorkPath(path))
            return;
        // A complete folder can arrive in one rename (Copy to folder publishes it atomically).
        if (Rule.IncludeSubfolders && Directory.Exists(path))
        {
            try
            {
                if (IsLink(new DirectoryInfo(path)))
                    return;
                foreach (var file in FilesInside(path, recurse: true))
                    Notice(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex, "Could not list arriving folder {Folder}", path);
            }
            return;
        }
        if (ShouldIgnore(path, Rule))
            return;
        var now = _time.GetUtcNow();
        _pending.AddOrUpdate(path, _ => Candidate.Of(path, now), (_, old) => old.Refresh(path, now));
    }

    /// <summary>
    /// Converts the pending files that are complete. Called every second by the timer; tests call it directly.
    /// Returns how many files were handed to the conversion.
    /// </summary>
    public async Task<int> ProcessPendingAsync()
    {
        if (!await _busy.WaitAsync(0))
            return 0; // the previous batch is still converting; new files wait for the next tick
        var ready = new List<string>();
        // The version each file of this batch was taken at, so the move below compares against it and not against
        // the history of handled versions (which keeps keys of files that failed their turn).
        var picked = new Dictionary<string, string>(FileSystemPaths.Comparer);
        try
        {
            var now = _time.GetUtcNow();
            // A file that belongs to another one here (the .sub of an .idx) has its turn with it.
            foreach (var path in CompanionFiles.WithoutCompanions([.. _pending.Keys]))
            {
                var current = _pending[path].Refresh(path, now);
                // Checked again now: a file can be swapped for a link while it waits, also for its second turn.
                if (!current.Exists || _results.Contains(path) || IsLinkNow(path))
                {
                    _pending.TryRemove(path, out _);
                    continue;
                }
                _pending[path] = current;
                string[] files = [path, .. CompanionFiles.Of(path)];
                if (now - current.StableSince < _settleTime || files.Any(file => !CanOpenExclusively(file) || IsBeingCopiedByFinder(file)
                    || now - current.StableSince < NoDataLimit && !HasDataAtStart(file)))
                    continue;
                foreach (var file in files)
                    _pending.TryRemove(file, out _);
                // A file that was converted before (same size and time) is not converted again.
                if (_handled.Add(current.Key(path)))
                {
                    picked[path] = current.Key(path);
                    ready.Add(path);
                }
            }
            if (ready.Count == 0 || _stop.IsCancellationRequested)
                return 0;

            ready.Sort(FileSystemPaths.Comparer);
            _log.LogInformation("Watch folder {Folder}: converting {Count} file(s)", Rule.Folder, ready.Count);
            var count = ready.Count;
            var job = await _convert(ready, _stop.Token);
            if (job is null)
                ready.ForEach(RetryOnce);
            ready.Clear(); // they had their turn; the job says how each of them went
            if (job is not null)
            {
                // A shared input/output folder cannot be excluded wholesale. Remember exactly what this batch
                // wrote before the next batch runs, including results noticed while the conversion was busy.
                var resultsChanged = false;
                foreach (var output in job.Outputs.Distinct(FileSystemPaths.Comparer))
                {
                    // Dedicated output trees are already excluded. Only shared results need a state file.
                    if (SameFolder(Rule.ResolvedOutputFolder, Rule.Folder)
                        || !IsInside(Rule.ResolvedOutputFolder, Rule.Folder))
                        resultsChanged |= _results.Remember(output);
                    if (!Directory.Exists(output))
                    {
                        var result = Candidate.Of(output, _time.GetUtcNow());
                        if (result.Exists)
                            _handled.Add(result.Key(output));
                    }
                }
                if (resultsChanged)
                {
                    try { _results.Save(); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _log.LogWarning(ex, "Could not save generated results for watch folder {Folder}; they may be retried after restart", Rule.Folder);
                    }
                }
                if (Rule.Originals == AfterConversion.MoveToOriginals)
                    foreach (var file in job.Files.Where(f => f.State == FileState.Done))
                    {
                        // Only the version this batch took goes to the originals folder. A file written again, or put
                        // back to an older version, is not that one: moving it would take it away before its turn.
                        var current = Candidate.Of(file.SourcePath, _time.GetUtcNow());
                        if (picked.TryGetValue(file.SourcePath, out var pickedKey)
                            && current.Exists && current.Key(file.SourcePath) != pickedKey)
                        {
                            _pending[file.SourcePath] = current;
                            continue;
                        }
                        MoveToOriginals(Rule, file.SourcePath, _log);
                    }
                foreach (var file in job.Files.Where(f => f.State == FileState.Failed))
                    RetryOnce(file.SourcePath);
                Converted?.Invoke(this, job);
            }
            return count;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.LogError(ex, "Watch folder {Folder} failed", Rule.Folder);
            ready.ForEach(RetryOnce); // a batch that could not run
            return 0;
        }
        finally
        {
            _busy.Release();
        }
    }

    /// <summary>True for files a watch folder never converts: temporary, hidden or system files, backups of the previous
    /// save ("sketch.kra~", and "plan.bak" unless the rule asks for .bak), programs, unknown formats, anything inside the output or originals folder, and names the
    /// rule's <see cref="WatchRule.Include"/> leaves out.</summary>
    public static bool ShouldIgnore(string path, WatchRule rule)
    {
        if (Presets.FolderCopy.IsWorkPath(path))
            return true;
        var name = Path.GetFileName(path);
        // A backup is written next to the file on every save; converting it too would put the previous picture under the
        // same output name.
        if (name.Length == 0 || name.StartsWith("~$", StringComparison.Ordinal) || name.StartsWith('.') || name.EndsWith('~')
            || SystemFiles.Contains(name) || TemporaryExtensions.Contains(Path.GetExtension(name)))
            return true;
        // Programs rewrite plan.bak on every save of plan.dwg: the same, unless one of the rule's patterns asks for .bak.
        // "plan*" doesn't, though it matches the name.
        if (Path.GetExtension(name).Equals(".bak", StringComparison.OrdinalIgnoreCase)
            && !rule.Include.Any(pattern => pattern.Contains("bak", StringComparison.OrdinalIgnoreCase)))
            return true;
        // Exclude a dedicated output subtree, but never exclude the entire watch root when output is the same
        // folder or one of its parents (issue #234). The running watcher suppresses its actual results instead.
        if (!SameFolder(rule.ResolvedOutputFolder, rule.Folder)
            && IsInside(rule.ResolvedOutputFolder, rule.Folder) && IsInside(path, rule.ResolvedOutputFolder)
            || IsInside(path, rule.OriginalsFolder))
            return true;
        if (!rule.IncludeSubfolders && !SameFolder(Path.GetDirectoryName(path), rule.Folder))
            return true;
        // A program is read as its icon only when one is dropped or named: a watched Downloads folder would otherwise turn
        // every installer into a picture, and "Move to originals" would move the installer away.
        if (FormatRegistry.Detect(path) is null || FormatRegistry.IsProgram(path))
            return true;
        if (!FileNameFilter.Of(rule.Include).Matches(name))
            return true;
        try
        {
            var info = new FileInfo(path);
            return (info.Attributes & (FileAttributes.Directory | FileAttributes.Hidden | FileAttributes.System)) != 0
                   || IsLink(info);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true; // gone already, or not ours to read
        }
    }

    /// <summary>
    /// The files in <paramref name="folder"/> (and with <paramref name="recurse"/> its subfolders), never through a
    /// link: a junction, a folder or file symbolic link or a mount point could lead outside the watched folder, and
    /// "Move to originals" would then move files from there. Other reparse points, such as OneDrive's online-only files
    /// and deduplicated files, are ordinary files here. Folders that can't be read are skipped.
    /// </summary>
    internal static IEnumerable<string> FilesInside(string folder, bool recurse)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = 0 };
        var pending = new Stack<DirectoryInfo>([new DirectoryInfo(folder)]);
        while (pending.TryPop(out var directory))
        {
            foreach (var entry in directory.EnumerateFileSystemInfos("*", options))
            {
                if (IsLink(entry))
                    continue;
                if (entry is DirectoryInfo subfolder)
                {
                    if (recurse)
                        pending.Push(subfolder);
                }
                else
                {
                    yield return entry.FullName;
                }
            }
        }
    }

    /// <summary>
    /// True for a link (junction, mount point, symbolic link to a folder or file), whose target can be anywhere; false
    /// for other reparse points (cloud placeholders, deduplicated files). One whose kind can't be read counts as a link.
    /// </summary>
    private static bool IsLink(FileSystemInfo entry)
    {
        if (!entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            return false;
        try
        {
            return entry.LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool IsLinkNow(string path)
    {
        try
        {
            return IsLink(new FileInfo(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// Gives a file that didn't convert one more turn after <see cref="RetryAfter"/>, as nothing else would look at it
    /// again before it changes, while what kept it from converting may have been there only for a moment (issue #767).
    /// </summary>
    private void RetryOnce(string path)
    {
        var candidate = Candidate.Of(path, _time.GetUtcNow() + RetryAfter);
        var key = candidate.Key(path);
        if (!candidate.Exists || !_retried.Add(key))
            return;
        _log.LogInformation("Watch folder {Folder}: {File} didn't convert; trying it once more", Rule.Folder, path);
        _handled.Remove(key);
        _pending[path] = candidate;
    }

    private void ScanExisting()
    {
        try
        {
            foreach (var file in FilesInside(Rule.Folder, Rule.IncludeSubfolders))
                Notice(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "Could not list {Folder}", Rule.Folder);
        }
    }

    /// <summary>
    /// Moves a converted source into the rule's originals folder (keeping its subfolder), numbering it when the name is
    /// taken. Its companion files go with it under the same number: without them it can't be converted again.
    /// A file outside the watched folder stays where it is.
    /// </summary>
    public static void MoveToOriginals(WatchRule rule, string source, ILogger log)
    {
        if (!IsInside(source, rule.Folder) || IsInside(source, rule.OriginalsFolder))
            return;
        try
        {
            var folder = Path.GetDirectoryName(Path.Combine(rule.OriginalsFolder, Path.GetRelativePath(rule.Folder, source)))!;
            Directory.CreateDirectory(folder);
            var nameLength = Path.GetFileNameWithoutExtension(source).Length;
            // The source last: when another program holds a companion, the source stays with it.
            string[] files = [.. CompanionFiles.Of(source), source];
            var number = "";
            string Target(string file) => Path.Combine(folder, Path.GetFileName(file).Insert(nameLength, number));
            for (var n = 2; files.Any(file => File.Exists(Target(file))); n++)
                number = $" ({n})";
            foreach (var file in files)
                File.Move(file, Target(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.LogWarning(ex, "Could not move {File} to the originals folder", source);
        }
    }

    /// <summary>A writer still holding the file (download, copy) makes an exclusive open fail.</summary>
    private static bool IsBeingCopiedByFinder(string path)
    {
        if (!OperatingSystem.IsMacOS())
            return false;
        try
        {
            return File.GetCreationTime(path).Date == FinderCopyInProgress;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool CanOpenExclusively(string path)
    {
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// False while a file starts with nothing but zeros. A program can reserve a file's full size and write to it later:
    /// between its writes the file keeps its size and time and opens without sharing, but holds no data yet.
    /// </summary>
    private static bool HasDataAtStart(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Span<byte> start = stackalloc byte[4096];
            var read = stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
            return read == 0 || start[..read].IndexOfAnyExcept((byte)0) >= 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsInside(string path, string folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return false;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(root, FileSystemPaths.Comparison);
    }

    private static bool SameFolder(string? a, string b) =>
        a is not null && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), FileSystemPaths.Comparison);

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _watcher?.Dispose();
        if (_timer is not null)
            await _timer.DisposeAsync();
        // Let a running batch finish moving its originals.
        await _busy.WaitAsync();
        _busy.Release();
    }

    /// <summary>
    /// Size and time of a pending file with its companions, and since when they have not changed: an .idx is there long
    /// before the last byte of its .sub.
    /// </summary>
    private readonly record struct Candidate(bool Exists, long Length, DateTime LastWriteUtc, DateTimeOffset StableSince)
    {
        public static Candidate Of(string path, DateTimeOffset now)
        {
            var info = new FileInfo(path);
            FileInfo[] files = [info, .. CompanionFiles.Of(path).Select(own => new FileInfo(own)).Where(own => own.Exists)];
            return info.Exists
                ? new Candidate(true, files.Sum(file => file.Length), files.Max(file => file.LastWriteTimeUtc), now)
                : new Candidate(false, 0, default, now);
        }

        public Candidate Refresh(string path, DateTimeOffset now)
        {
            var fresh = Of(path, now);
            return fresh.Exists && fresh.Length == Length && fresh.LastWriteUtc == LastWriteUtc ? this : fresh;
        }

        public string Key(string path) => $"{path}|{Length}|{LastWriteUtc.Ticks}";
    }
}
