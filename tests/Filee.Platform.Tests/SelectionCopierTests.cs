// The selection shortcut's Ctrl + C (TriggerGesture.CopySelection): what is sent, when, and what happens to the
// clipboard. A fake stands in for Windows: the real clipboard and keyboard are never touched.

using Filee.Core.Platform;
using Filee.Platform.Windows;

namespace Filee.Platform.Tests;

public class SelectionCopierTests
{
    private const int Key = 0x20; // Space

    private static string Rooted(string name) => Path.Combine(Path.GetTempPath(), name);

    private static Task<SelectionCopy?> Copy(Fake fake, SelectionCopier? copier = null) =>
        (copier ?? new SelectionCopier(fake)).CopyAsync(Key, () => fake.Calls.Add("sending"));

    [Theory]
    [InlineData("rustyfiles")]
    [InlineData("TOTALCMD64")]
    [InlineData("Files")]
    [InlineData("arke-0.13.2")]
    public async Task A_known_file_manager_gives_its_files_and_the_clipboard_comes_back(string process)
    {
        var fake = new Fake { Process = process, Names = [Rooted("a.png"), Rooted("gone.png"), "relative.png"] };
        fake.Existing.Add(Rooted("a.png"));

        var copy = await Copy(fake);

        Assert.Equal(SelectionCopyOutcome.Copied, copy!.Outcome);
        Assert.Equal([Rooted("a.png")], copy.Files);
        Assert.Equal(process, copy.Process);
        Assert.Equal(["snapshot", "sending", "send", "read", "restore 11"], fake.Calls);
    }

    [Theory]
    [InlineData("explorer")]
    [InlineData("WindowsTerminal")]
    [InlineData("cmd")]
    [InlineData("notepad")]
    [InlineData(null)]
    public async Task No_other_window_is_ever_sent_keys(string? process)
    {
        var fake = new Fake { Process = process };

        Assert.Null(await Copy(fake));
        Assert.Empty(fake.Calls);
    }

    [Theory]
    [InlineData(0x11)] // Ctrl
    [InlineData(0x12)] // Alt
    [InlineData(0x10)] // Shift
    [InlineData(0x5B)] // left Windows
    [InlineData(0x5C)]
    [InlineData(Key)]
    public async Task Nothing_is_sent_while_a_key_of_the_shortcut_stays_held(int held)
    {
        var fake = new Fake { Held = held, ReleasedAfter = int.MaxValue };

        Assert.Equal(SelectionCopyOutcome.KeysHeld, (await Copy(fake))!.Outcome);
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public async Task The_keys_are_sent_once_the_user_lets_go()
    {
        var fake = new Fake { Held = 0x11, ReleasedAfter = 5 };

        Assert.Equal(SelectionCopyOutcome.NoFiles, (await Copy(fake))!.Outcome);
        Assert.Contains("send", fake.Calls);
    }

    [Fact]
    public async Task Another_window_in_front_by_then_is_left_alone()
    {
        var fake = new Fake { Held = 0x11, ReleasedAfter = 5, WindowAfterRelease = 2 };

        Assert.Equal(SelectionCopyOutcome.WindowChanged, (await Copy(fake))!.Outcome);
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public async Task A_window_that_changes_while_the_clipboard_is_saved_is_not_sent_keys()
    {
        var fake = new Fake { WindowAfterSnapshot = 2 };

        Assert.Equal(SelectionCopyOutcome.WindowChanged, (await Copy(fake))!.Outcome);
        Assert.Equal(["snapshot"], fake.Calls);
    }

    [Fact]
    public async Task A_clipboard_that_cannot_be_saved_whole_means_nothing_is_sent()
    {
        var fake = new Fake { Refusal = "format 512" };

        var copy = await Copy(fake);

        Assert.Equal(SelectionCopyOutcome.ClipboardNotSaved, copy!.Outcome);
        Assert.Equal("format 512", copy.Detail);
        Assert.Equal(["snapshot"], fake.Calls);
    }

    [Fact]
    public async Task A_clipboard_that_does_not_change_is_not_restored()
    {
        var fake = new Fake { CopyChanges = false };

        Assert.Equal(SelectionCopyOutcome.NothingCopied, (await Copy(fake))!.Outcome);
        Assert.Equal(["snapshot", "sending", "send"], fake.Calls);
    }

    [Fact]
    public async Task Keys_that_cannot_be_sent_leave_the_clipboard_alone()
    {
        var fake = new Fake { SendFails = true };

        Assert.Equal(SelectionCopyOutcome.NotSent, (await Copy(fake))!.Outcome);
        Assert.Equal(["snapshot", "sending", "send"], fake.Calls);
    }

    [Fact]
    public async Task Copied_text_gives_no_files_and_is_still_taken_off_the_clipboard()
    {
        var fake = new Fake { Names = null };

        var copy = await Copy(fake);

        Assert.Equal(SelectionCopyOutcome.NoFiles, copy!.Outcome);
        Assert.Empty(copy.Files);
        Assert.Equal("restore 11", fake.Calls[^1]);
    }

    [Fact]
    public async Task Files_that_come_in_a_later_step_are_read()
    {
        var fake = new Fake { Names = [Rooted("a.png")], EmptyReads = 3 };
        fake.Existing.Add(Rooted("a.png"));

        var copy = await Copy(fake);

        Assert.Equal([Rooted("a.png")], copy!.Files);
        Assert.Equal("restore 14", fake.Calls[^1]); // the number of the last step of that copy
    }

    [Fact]
    public async Task The_clipboard_is_restored_when_reading_throws()
    {
        var fake = new Fake { ReadThrows = true };

        await Assert.ThrowsAsync<InvalidOperationException>(() => Copy(fake));
        Assert.Equal("restore 11", fake.Calls[^1]);
    }

    [Fact]
    public async Task Something_copied_meanwhile_stays_on_the_clipboard()
    {
        var fake = new Fake { Names = [Rooted("a.png")], CopiedAfterRead = true };
        fake.Existing.Add(Rooted("a.png"));

        var copy = await Copy(fake);

        Assert.False(copy!.Restored);
        Assert.Equal([Rooted("a.png")], copy.Files);
    }

    [Fact]
    public async Task A_second_press_while_one_runs_is_ignored()
    {
        var gate = new TaskCompletionSource();
        var fake = new Fake { Held = 0x11, ReleasedAfter = 2, Gate = gate.Task };
        var copier = new SelectionCopier(fake);

        var first = Copy(fake, copier);
        var second = await Copy(fake, copier);
        gate.SetResult();

        Assert.Equal(SelectionCopyOutcome.Busy, second!.Outcome);
        Assert.Equal(SelectionCopyOutcome.NoFiles, (await first)!.Outcome);
        Assert.Single(fake.Calls, "send");
        Assert.Equal(SelectionCopyOutcome.NoFiles, (await Copy(fake, copier))!.Outcome); // free again
    }

    [Theory]
    [InlineData(2u, new uint[] { 8, 2 }, ClipboardCopy.Skip)]        // CF_BITMAP, made from CF_DIB
    [InlineData(2u, new uint[] { 2 }, ClipboardCopy.Refuse)]
    [InlineData(9u, new uint[] { 17, 9 }, ClipboardCopy.Skip)]       // CF_PALETTE
    [InlineData(3u, new uint[] { 14, 3 }, ClipboardCopy.Skip)]       // CF_METAFILEPICT
    [InlineData(3u, new uint[] { 3 }, ClipboardCopy.Refuse)]
    [InlineData(14u, new uint[] { 14 }, ClipboardCopy.EnhancedMetaFile)]
    [InlineData(13u, new uint[] { 13 }, ClipboardCopy.Bytes)]
    [InlineData(15u, new uint[] { 15 }, ClipboardCopy.Bytes)]
    [InlineData(0x80u, new uint[] { 0x80 }, ClipboardCopy.Refuse)]   // CF_OWNERDISPLAY
    [InlineData(0x82u, new uint[] { 0x82 }, ClipboardCopy.Refuse)]   // CF_DSPBITMAP
    [InlineData(0x200u, new uint[] { 0x200 }, ClipboardCopy.Refuse)] // private handles
    [InlineData(0x300u, new uint[] { 0x300 }, ClipboardCopy.Refuse)] // GDI objects
    public void Each_clipboard_format_is_copied_left_out_or_refused(uint format, uint[] present, ClipboardCopy expected) =>
        Assert.Equal(expected, SelectionCopier.HowToCopy(format, null, present));

    [Theory]
    [InlineData("DataObject", ClipboardCopy.Skip)]
    [InlineData("Ole Private Data", ClipboardCopy.Skip)]
    [InlineData("HTML Format", ClipboardCopy.Bytes)]
    public void Ole_bookkeeping_is_left_out(string name, ClipboardCopy expected) =>
        Assert.Equal(expected, SelectionCopier.HowToCopy(0xC001, name, [0xC001]));

    /// <summary>
    /// What a shell copy of files offers, measured with the shell's own "copy": FileContents has no single block of data,
    /// and FileGroupDescriptorW describes the files only for it. CF_HDROP (15) names the same files by path.
    /// </summary>
    [Theory]
    [InlineData("FileContents")]
    [InlineData("FileGroupDescriptorW")]
    [InlineData("FileGroupDescriptor")]
    public void The_virtual_view_of_files_that_have_paths_is_left_out(string name)
    {
        Assert.Equal(ClipboardCopy.Skip, SelectionCopier.HowToCopy(0xC001, name, [15, 0xC001]));
        // Attachments and the like exist only this way: leaving them out would lose them.
        Assert.Equal(ClipboardCopy.Refuse, SelectionCopier.HowToCopy(0xC001, name, [0xC001]));
    }

    [Theory]
    [InlineData("Shell IDList Array")]
    [InlineData("Preferred DropEffect")]
    [InlineData("FileNameW")]
    public void The_rest_of_a_shell_copy_is_saved(string name) =>
        Assert.Equal(ClipboardCopy.Bytes, SelectionCopier.HowToCopy(0xC001, name, [15, 0xC001]));

    [Fact]
    public async Task The_file_managers_later_steps_do_not_keep_the_clipboard_from_coming_back()
    {
        var fake = new Fake { Names = [Rooted("a.png")], Owner = Fake.Target, CopiedAfterRead = true };
        fake.Existing.Add(Rooted("a.png"));

        var copy = await Copy(fake);

        Assert.True(copy!.Restored);
        Assert.Equal([Rooted("a.png")], copy.Files);
    }

    [Fact]
    public async Task Another_programs_copy_is_neither_read_nor_replaced()
    {
        var fake = new Fake { Names = [Rooted("a.png")], Owner = 99 };
        fake.Existing.Add(Rooted("a.png"));

        var copy = await Copy(fake);

        Assert.Empty(copy!.Files);
        Assert.False(copy.Restored);
        Assert.DoesNotContain(fake.Calls, c => c.StartsWith("restore", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Another_programs_copy_during_the_wait_for_the_files_stays()
    {
        var fake = new Fake { Names = [Rooted("a.png")], Owner = Fake.Target, EmptyReads = 2, OwnerOnceRead = 99 };
        fake.Existing.Add(Rooted("a.png"));

        var copy = await Copy(fake);

        Assert.Empty(copy!.Files);
        Assert.False(copy.Restored);
    }

    [Theory]
    [InlineData(7, 12u, true)]  // the file manager's own, whatever the number did
    [InlineData(99, 11u, false)] // another program's
    [InlineData(0, 11u, true)]  // no owner to ask: the number decides
    [InlineData(0, 12u, false)]
    public void The_owner_of_the_clipboard_decides_before_its_number(int owner, uint now, bool restores) =>
        Assert.Equal(restores, SelectionCopier.MayRestore(owner, target: 7, now, expected: 11));

    [Fact]
    public void Without_the_file_managers_process_the_number_decides()
    {
        // A late copy has no number to go by: only the owner will do.
        Assert.False(SelectionCopier.MayRestore(owner: 0, target: 7, now: 11, expected: null));
        Assert.True(SelectionCopier.MayRestore(owner: 7, target: 7, now: 11, expected: null));

        Assert.True(SelectionCopier.MayRestore(owner: 99, target: 0, now: 11, expected: 11));
        Assert.False(SelectionCopier.MayRestore(owner: 99, target: 0, now: 12, expected: 11));
    }

    /// <summary>The delays after the keys at which a slow file manager fills the clipboard: past the second waited for.</summary>
    private const int Late = 80;

    [Fact]
    public async Task A_copy_that_comes_after_the_wait_is_taken_off_the_clipboard()
    {
        var fake = new Fake { Names = [Rooted("a.png")], LateAfter = Late, Owner = Fake.Target };

        var copy = await Copy(fake);

        Assert.Equal(SelectionCopyOutcome.NothingCopied, copy!.Outcome);
        Assert.Null(copy.Restored); // not known when the call returns
        Assert.Equal(LateCopy.PutBack, await copy.Late!);
        Assert.Equal(["snapshot", "sending", "send", "read", "restore"], fake.Calls.Select(c => c.Split(' ')[0]));
        Assert.Equal(1, Assert.Single(fake.Snapshots).Disposed);
    }

    [Theory]
    [InlineData(0)] // can't be told: it may be the user's own copy
    [InlineData(99)]
    public async Task A_late_change_that_is_not_the_file_managers_is_left(int owner)
    {
        var fake = new Fake { Names = [Rooted("a.png")], LateAfter = Late, Owner = owner };

        var copy = await Copy(fake);

        Assert.Equal(LateCopy.Left, await copy!.Late!);
        Assert.DoesNotContain(fake.Calls, c => c.StartsWith("restore", StringComparison.Ordinal));
        Assert.Equal(1, Assert.Single(fake.Snapshots).Disposed);
    }

    [Fact]
    public async Task A_late_copy_in_several_steps_is_put_back_after_its_files()
    {
        var fake = new Fake { Names = [Rooted("a.png")], LateAfter = Late, Owner = Fake.Target, EmptyReads = 3 };

        var copy = await Copy(fake);

        Assert.Equal(LateCopy.PutBack, await copy!.Late!);
        Assert.Equal("restore", fake.Calls[^1]);
    }

    [Fact]
    public async Task When_nothing_ever_comes_the_clipboard_is_untouched()
    {
        var fake = new Fake { CopyChanges = false };

        var copy = await Copy(fake);

        Assert.Equal(LateCopy.None, await copy!.Late!);
        Assert.Equal(["snapshot", "sending", "send"], fake.Calls);
        Assert.Equal(1, Assert.Single(fake.Snapshots).Disposed);
        Assert.InRange(fake.Waited, 2500, 4000);
    }

    [Fact]
    public async Task A_late_restore_that_throws_is_reported_not_thrown()
    {
        var fake = new Fake { LateAfter = Late, Owner = Fake.Target, ReadThrows = true };

        var copy = await Copy(fake);

        Assert.Equal(LateCopy.Failed, await copy!.Late!);
        Assert.Equal(1, Assert.Single(fake.Snapshots).Disposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the late copy came just before the second press
    public async Task A_new_copy_ends_the_watch_before_it_saves_the_clipboard(bool came)
    {
        var gate = new TaskCompletionSource();
        var fake = new Fake { Names = [], CopyChanges = false, Owner = Fake.Target, LateGate = gate.Task };
        var copier = new SelectionCopier(fake);
        var first = await Copy(fake, copier);
        if (came)
            fake.Change();

        var second = Copy(fake, copier);
        Assert.Single(fake.Snapshots); // waiting for the watch
        gate.SetResult();

        Assert.Equal(came ? LateCopy.PutBack : LateCopy.None, await first!.Late!);
        Assert.Equal(SelectionCopyOutcome.NothingCopied, (await second)!.Outcome);
        Assert.Equal(2, fake.Snapshots.Count);
        Assert.True(fake.EarlierDisposedAtSnapshot);
        await (await second)!.Late!;
        Assert.All(fake.Snapshots, s => Assert.Equal(1, s.Disposed));
    }

    private sealed class Saved : IDisposable
    {
        public int Disposed { get; private set; }

        public void Dispose() => Disposed++;
    }

    private sealed class Fake : ISelectionCopySystem
    {
        private uint _sequence = 10;
        private int _polls, _reads;
        private bool _snapshot;

        public List<string> Calls { get; } = [];
        public List<Saved> Snapshots { get; } = [];
        public bool EarlierDisposedAtSnapshot { get; private set; } = true;
        public int LateAfter { get; init; }
        public Task? LateGate { get; init; }
        public int Waited { get; private set; }
        private int _sinceSend = -1;

        public void Change() => _sequence++;
        public string? Process { get; init; } = "rustyfiles";
        public int Held { get; init; }
        public int ReleasedAfter { get; init; }
        public nint WindowAfterRelease { get; init; } = 1;
        public nint WindowAfterSnapshot { get; init; } = 1;
        public string? Refusal { get; init; }
        public bool CopyChanges { get; init; } = true;
        public bool SendFails { get; init; }
        public IReadOnlyList<string>? Names { get; init; }
        public int EmptyReads { get; init; }
        public bool ReadThrows { get; init; }
        public bool CopiedAfterRead { get; init; }
        public Task? Gate { get; init; }
        public HashSet<string> Existing { get; } = [];
        public const int Target = 7;
        public int Owner { get; init; }

        /// <summary>Who owns the clipboard from the first read that finds something.</summary>
        public int OwnerOnceRead { get; init; }

        public int ProcessIdOf(nint window) => Target;

        public (nint Window, string? Process) Foreground()
        {
            nint window = _snapshot ? WindowAfterSnapshot : _polls >= ReleasedAfter && ReleasedAfter > 0 ? WindowAfterRelease : 1;
            return (window, Process);
        }

        public bool IsKeyDown(int virtualKey) => virtualKey == Held && _polls < ReleasedAfter;

        public async Task Delay(int milliseconds)
        {
            _polls++;
            if (_sinceSend >= 0)
            {
                Waited += milliseconds;
                if (++_sinceSend == LateAfter)
                    _sequence++;
            }
            // Only the watch for a late copy waits this long at a time.
            if (milliseconds >= 100 && LateGate is not null)
                await LateGate;
            if (Gate is not null)
                await Gate;
        }

        public IDisposable? Snapshot(out string reason)
        {
            Calls.Add("snapshot");
            _snapshot = true;
            reason = Refusal ?? "";
            if (Refusal is not null)
                return null;
            EarlierDisposedAtSnapshot &= Snapshots.All(s => s.Disposed == 1);
            Snapshots.Add(new Saved());
            return Snapshots[^1];
        }

        public uint SequenceNumber() => _sequence;

        public bool SendCopy()
        {
            Calls.Add("send");
            if (SendFails)
                return false;
            _sinceSend = 0;
            if (CopyChanges && LateAfter == 0)
                _sequence++;
            return true;
        }

        public (IReadOnlyList<string>? Names, uint Sequence, int Owner) ReadFiles()
        {
            if (!Calls.Contains("read"))
                Calls.Add("read");
            if (ReadThrows)
                throw new InvalidOperationException();
            if (_reads++ < EmptyReads)
                return (null, _sequence++, Owner);
            var read = (Names, _sequence, OwnerOnceRead != 0 ? OwnerOnceRead : Owner);
            if (CopiedAfterRead)
                _sequence += 5;
            return read;
        }

        public bool Restore(IDisposable snapshot, uint? sequence, int target)
        {
            Assert.Equal(0, ((Saved)snapshot).Disposed);
            Calls.Add(LateAfter > 0 || LateGate is not null ? "restore" : $"restore {sequence}");
            return SelectionCopier.MayRestore(Owner, target, _sequence, sequence);
        }

        public bool Exists(string path) => Existing.Contains(path);
    }
}
