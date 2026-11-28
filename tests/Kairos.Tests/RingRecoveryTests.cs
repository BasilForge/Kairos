using Kairos.Engine.Replay;
using Kairos.Engine.Share;

namespace Kairos.Tests;

/// <summary>The black box: what the main replay on the disk held when Kairos stopped without closing it, saved at the next start.</summary>
public static class RingRecoveryTests
{
    static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share");

    static string NewFolder() => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "kairos-tests", Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>
    /// A recoverable ring fed with a clip's packets, every block on the drive, then left as a crash or the restart after a
    /// lost graphics card leaves it (writer ended, key, meta and journal kept); its folder.
    /// </summary>
    static string LeaveRing(DateTime gameSeen)
    {
        string folder = NewFolder();
        RingRecovery.NoteGame("Test game");
        RingRecovery.GameInFront(gameSeen);
        var (ring, _, _) = RingMuxerTests.Feed(Path.Combine(Fixtures, "clip-h264-5tracks.mp4"), Path.Combine(folder, DiskReplayPlace.FileName), recoverSeconds: 3);
        try
        {
            _ = ring.Take(60)!.ReadAll().Count(); // every block on the drive, journal and meta with it
            ReplayRing.KeepLeftovers = true;
            ring.Dispose();
        }
        finally
        {
            ReplayRing.KeepLeftovers = false;
        }
        return folder;
    }

    [Test]
    public static void A_ring_left_by_a_crash_gives_back_its_last_seconds()
    {
        TestFfmpeg.Load();
        string folder = LeaveRing(DateTime.UtcNow);
        string? recover = RingRecovery.TakeLeftovers(folder);
        Assert.True(recover != null && !File.Exists(Path.Combine(folder, DiskReplayPlace.FileName)), "taken aside: the new replay makes a fresh ring");
        string clips = NewFolder();
        var clip = RingRecovery.Recover(recover!, clips, perAppFolders: true);
        Assert.True(clip != null, "a clip");
        var made = ClipTranscoder.Probe(clip!.Path);
        Assert.Equal(5, made.AudioStreams, "every sound track");
        Assert.True(made.Duration > 2 && made.Duration < 4.2, $"about the replay's 3 s ({made.Duration:F2} s)");
        Assert.True(clip.Seconds > 1.5 && clip.Seconds < 4.2, $"its length said ({clip.Seconds:F2} s)");
        Assert.True(clip.Path.StartsWith(Path.Combine(clips, "Test game", "Test game "), StringComparison.Ordinal), "named after the game: " + clip.Path);
        Assert.Equal("Track 1,Track 2,Track 3,Track 4,Track 5", string.Join(",", clip.Tracks), "the track names to write into it");
        Assert.True(!Directory.Exists(recover), "the old ring is gone afterwards");
    }

    /// <summary>
    /// Windows started again since the ring was last written (a power cut): only what the flushed mark says reached the
    /// drive is read, never a block Windows still held; a crash of Kairos alone reads every block (the test above).
    /// </summary>
    [Test]
    public static void After_a_power_cut_only_what_reached_the_drive_is_read()
    {
        TestFfmpeg.Load();
        string recover = RingRecovery.TakeLeftovers(LeaveRing(DateTime.UtcNow))!;
        string ring = Path.Combine(recover, DiskReplayPlace.FileName);
        Assert.True(RingJournal.FlushedEnd(ring) > 0, "the writer marks what it flushed, and the mark goes with the ring");
        File.WriteAllBytes(RingJournal.FlushedPath(ring), new byte[8]); // the power went before anything was flushed
        var boot = RingRecovery.BootUtc;
        RingRecovery.BootUtc = () => DateTime.UtcNow; // Windows started after the ring's last write
        try
        {
            Assert.Equal(null, RingRecovery.Recover(recover, NewFolder(), perAppFolders: true), "nothing the drive may not hold");
        }
        finally
        {
            RingRecovery.BootUtc = boot;
        }
    }

    [Test]
    public static void No_game_in_the_replay_recovers_nothing()
    {
        string folder = LeaveRing(DateTime.UtcNow.AddHours(-1));
        string clips = NewFolder();
        string? recover = RingRecovery.TakeLeftovers(folder);
        Assert.True(recover != null && RingRecovery.Recover(recover, clips, perAppFolders: true) == null, "a desktop replay: no clip");
        Assert.True(!Directory.Exists(recover) && !Directory.EnumerateFileSystemEntries(clips).Any(), "and nothing left");
    }

    [Test]
    public static void A_closed_ring_leaves_nothing_to_recover()
    {
        string path = Path.Combine(NewFolder(), DiskReplayPlace.FileName);
        string folder = Path.GetDirectoryName(path)!;
        using (var ring = new ReplayRing(path, capacity: 1 << 20, keepSeconds: 60, blockBytes: 16 * 1024, recoverable: true))
        {
            ring.Describe(10, ["Mix"], () => (new StreamInfo("h264", 64, 64, 0, 0, []), []));
            ring.Append(new RingPacket(0, 0, 0, 1, 60, 0, true), new byte[5000]);
            _ = ring.Take(1)!.ReadAll().Count();
        }
        Assert.True(RingRecovery.TakeLeftovers(folder) == null && File.Exists(path), "a clean end: nothing to take, the ring stays for reuse");
        Assert.True(RingRecovery.Leftovers(path).All(f => !File.Exists(f)), "no key, meta or journal");

        File.WriteAllBytes(path + ".key", [1, 2, 3]);
        Assert.True(RingRecovery.TakeLeftovers(folder) == null && !File.Exists(path + ".key"), "a key without the rest: deleted");
    }

    /// <summary>
    /// The ring taken aside still counts as the user's (their hard disk is kept, no SSD pick), and a recover folder a start
    /// could not finish (Kairos killed while saving) goes at the next start, even with no new ring to take.
    /// </summary>
    [Test]
    public static void A_taken_ring_keeps_its_drive_and_an_unfinished_one_goes()
    {
        string folder = LeaveRing(DateTime.UtcNow);
        string? recover = RingRecovery.TakeLeftovers(folder);
        Assert.True(recover != null && DiskReplayPlace.HasRing(folder), "the taken ring is still the user's ring there");

        Assert.True(RingRecovery.TakeLeftovers(folder) == null && !Directory.Exists(recover), "never saved: gone at the next start");
        Assert.True(!DiskReplayPlace.HasRing(folder), "and nothing counts as a ring any more");
    }

    /// <summary>A rebuild's new ring took the folder over while the old one was closing: the old one leaves the new one's key.</summary>
    [Test]
    public static void A_ring_closing_after_the_next_one_started_leaves_its_files()
    {
        string path = Path.Combine(NewFolder(), DiskReplayPlace.FileName);
        var ring = new ReplayRing(path, capacity: 1 << 20, keepSeconds: 60, blockBytes: 16 * 1024, recoverable: true);
        File.WriteAllBytes(path + ".key", [9, 9, 9]); // the next ring's key
        ring.Dispose();
        Assert.True(File.Exists(path + ".key"), "not its own: left");
    }

    /// <summary>A crash in the middle of a record: the whole ones before it are read.</summary>
    [Test]
    public static void A_torn_journal_is_read_up_to_its_last_whole_record()
    {
        string ring = Path.Combine(NewFolder(), DiskReplayPlace.FileName);
        using (var journal = new RingJournal(ring, 60, 7))
        {
            for (int i = 0; i < 10; i++)
                journal.Add(new RingEntry(new RingPacket(i, i, i * 16_667L, 1, 60, 0, i == 0), i * 100L, 100));
            journal.Written(long.MaxValue);
        }
        string idx = RingJournal.Paths(ring)[0];
        Assert.Equal(10, RingJournal.Read(ring, 1 << 20, 7).Count, "every record");
        Assert.Equal(0, RingJournal.Read(ring, 1 << 20, 8).Count, "another ring's files: none of it");
        using (var file = new FileStream(idx, FileMode.Open))
            file.SetLength(file.Length - 20);
        var read = RingJournal.Read(ring, 1 << 20, 7);
        Assert.Equal(9, read.Count, "the torn one left out");
        Assert.Equal(800L, read[^1].Pos, "the last whole one");
        Assert.Equal(new RingPacket(8, 8, 8 * 16_667L, 1, 60, 0, false), read[^1].Packet, "with its stamps");
    }

    [Test]
    public static void A_clear_mark_drops_what_came_before()
    {
        string ring = Path.Combine(NewFolder(), DiskReplayPlace.FileName);
        using (var journal = new RingJournal(ring, 60, 7))
        {
            for (int i = 0; i < 5; i++)
                journal.Add(new RingEntry(new RingPacket(i, i, i, 1, 60, 0, true), i * 100L, 100));
            journal.Written(500); // on the drive and journaled: then the ring is cleared
            journal.Add(new RingEntry(new RingPacket(9, 9, 9, 1, 60, 0, true), 500, 100)); // placed, never written
            journal.Clear();
            for (int i = 0; i < 3; i++)
                journal.Add(new RingEntry(new RingPacket(i, i, i, 1, 48000, 1, true), 500 + i * 10L, 10));
            journal.Written(530);
        }
        var read = RingJournal.Read(ring, 1 << 20, 7);
        Assert.Equal("500,510,520", string.Join(",", read.Select(e => e.Pos)), "only what came after the clear");
    }

    /// <summary>Two files take turns, so the journal never grows past twice the replay's length and always holds it.</summary>
    [Test]
    public static void The_journal_takes_turns_and_keeps_the_replays_length()
    {
        string ring = Path.Combine(NewFolder(), DiskReplayPlace.FileName);
        using (var journal = new RingJournal(ring, keepSeconds: 5, id: 7)) // a file spans 15 s at most
            for (int s = 0; s < 60; s++)
            {
                journal.Add(new RingEntry(new RingPacket(s, s, s * 1_000_000L, 1, 60, 0, true), s * 100L, 100));
                journal.Written((s + 1) * 100L);
            }
        var read = RingJournal.Read(ring, 1 << 20, 7);
        Assert.True(read[^1].Packet.DtsUsec == 59_000_000 && read[^1].Packet.DtsUsec - read[0].Packet.DtsUsec >= 15_000_000,
            $"the newest, and at least the replay's length and 10 s: {read[0].Packet.DtsUsec / 1e6} to {read[^1].Packet.DtsUsec / 1e6} s");
        Assert.True(read.Count < 40, $"older files started again ({read.Count} records)");
        Assert.True(read.Zip(read.Skip(1)).All(p => p.First.Pos < p.Second.Pos), "in order across the two files");
    }

    /// <summary>
    /// A journal that could not write (a full drive; here a lock on its file) ends quietly: closing it, which flushes what
    /// it still holds, must not throw on the ring's writer thread, where a throw ends the engine.
    /// </summary>
    [Test]
    public static void A_journal_that_could_not_write_closes_without_throwing()
    {
        string ring = Path.Combine(NewFolder(), DiskReplayPlace.FileName);
        var journal = new RingJournal(ring, 60, 7);
        using (var other = new FileStream(RingJournal.Paths(ring)[0], FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            other.Lock(0, 1 << 20);
            journal.Add(new RingEntry(new RingPacket(0, 0, 0, 1, 60, 0, true), 0, 100));
            journal.Written(long.MaxValue); // the write fails: the journal ends
            journal.Dispose();
        }
    }
}
