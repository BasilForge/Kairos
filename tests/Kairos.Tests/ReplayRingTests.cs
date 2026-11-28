using Kairos.Engine.Replay;

namespace Kairos.Tests;

/// <summary>The replay's ring file: written in a loop at a fixed size, read back from a keyframe, never half-overwritten.</summary>
public static class ReplayRingTests
{
    static string NewPath() => Path.Combine(Path.GetTempPath(), "kairos-tests", Guid.NewGuid().ToString("N"), DiskReplayPlace.FileName);

    /// <summary>One second of 60 fps video (a keyframe each second) and 47 audio packets, each packet filled with its number.</summary>
    static void FeedSecond(ReplayRing ring, int second, int videoBytes = 400, int audioBytes = 50)
    {
        for (int f = 0; f < 60; f++)
        {
            long usec = second * 1_000_000L + f * 1_000_000L / 60;
            long frame = second * 60L + f;
            ring.Append(new RingPacket(frame, frame, usec, 1, 60, 0, f == 0), Fill(videoBytes, (byte)(frame % 251)));
            if (f * 47 / 60 != (f + 1) * 47 / 60) // 47 a second
                ring.Append(new RingPacket(usec * 48 / 1000, usec * 48 / 1000, usec, 1, 48000, 1, true), Fill(audioBytes, 7));
        }
    }

    static byte[] Fill(int n, byte v) => Enumerable.Repeat(v, n).ToArray();

    [Test]
    public static void The_file_keeps_its_size_and_the_newest_seconds_while_it_loops()
    {
        string path = NewPath();
        using (var ring = new ReplayRing(path, capacity: 256 * 1024, keepSeconds: 60, blockBytes: 16 * 1024))
        {
            for (int s = 0; s < 40; s++)
                FeedSecond(ring, s); // ~26 KB a second: the 256 KB file loops about four times
            var slice = ring.Take(5)!;
            Assert.True(slice.Packets[0].Track == 0 && slice.Packets[0].Key, "starts on a video keyframe");
            Assert.Equal(35 * 1_000_000L, slice.Packets[0].DtsUsec, "the keyframe 5 s before the newest frame");
            Assert.True(slice.Packets.Where(p => p.Track == 1).All(p => p.DtsUsec >= slice.Packets[0].DtsUsec), "sound from that moment on");
            int read = 0;
            foreach (var (packet, data) in slice.ReadAll()) // each packet's bytes are valid until the next one is read
            {
                read++;
                if (packet.Track == 0)
                    Assert.True(data.Length == 400 && data.ToArray().All(b => b == (byte)(packet.Pts % 251)), $"frame {packet.Pts}'s own bytes");
            }
            Assert.Equal(slice.Packets.Count, read, "every packet read back");
            Assert.True(ring.BytesWritten > 3 * 256 * 1024, "it really looped");
        }
        Assert.Equal(256L * 1024, new FileInfo(path).Length, "the file stays at its size");
    }

    /// <summary>
    /// The picture's encoder behind the sound (a game holding the graphics card): the clip ends with its last picture, not
    /// seconds of sound over a frozen one (a user's report, 1.1.0).
    /// </summary>
    [Test]
    public static void A_clip_ends_with_its_last_picture_when_the_sound_ran_ahead()
    {
        using var ring = new ReplayRing(NewPath(), capacity: 1 << 20, keepSeconds: 60, blockBytes: 16 * 1024);
        for (int s = 0; s < 10; s++)
            FeedSecond(ring, s);
        for (int a = 0; a < 3 * 47; a++) // 3 s of sound, no picture
        {
            long usec = 10_000_000L + a * 1_000_000L / 47;
            ring.Append(new RingPacket(usec * 48 / 1000, usec * 48 / 1000, usec, 1, 48000, 1, true), Fill(50, 7));
        }
        var slice = ring.Take(5)!;
        long lastPicture = slice.Packets.Where(p => p.Track == 0).Max(p => p.DtsUsec);
        long lastSound = slice.Packets.Where(p => p.Track != 0).Max(p => p.DtsUsec);
        Assert.True(lastSound <= lastPicture + 1_000_000L / 60, $"sound to {lastSound / 1e6:F2} s, picture to {lastPicture / 1e6:F2} s");
        Assert.True(lastSound >= lastPicture - 1_000_000L / 47 * 2, "the sound still reaches the last picture");
    }

    /// <summary>
    /// A game that starved the encoder for minutes (a user's log: 99.9 % of the frames skipped at 30 fps): the clip of the
    /// "last minutes" held a few pictures from long before and seemed old. The save says how full its picture was and how
    /// far the picture was behind the sound, so the log shows it.
    /// </summary>
    [Test]
    public static void A_clip_says_how_full_its_picture_was_and_how_far_it_was_behind()
    {
        using var ring = new ReplayRing(NewPath(), capacity: 1 << 20, keepSeconds: 60, blockBytes: 16 * 1024);
        for (int s = 0; s < 10; s++)
            FeedSecond(ring, s);
        var full = ring.Take(5)!;
        Assert.Equal(300, full.Pictures, "5 s at 60 fps");
        Assert.Near(1, full.PictureShare, 0.01, "every frame there");
        Assert.Near(0, full.PictureBehind, 0.05, "the picture keeps up with the sound");

        for (int s = 10; s < 20; s++) // a starved encoder: one picture (a keyframe) every 2 s, the sound goes on
        {
            long usec = s * 1_000_000L;
            if (s % 2 == 0)
                ring.Append(new RingPacket(s * 60L, s * 60L, usec, 1, 60, 0, true), Fill(400, 1));
            for (int a = 0; a < 47; a++)
            {
                long at = usec + a * 1_000_000L / 47;
                ring.Append(new RingPacket(at * 48 / 1000, at * 48 / 1000, at, 1, 48000, 1, true), Fill(50, 7));
            }
        }
        var starved = ring.Take(6)!;
        Assert.Equal(4, starved.Pictures, "from the keyframe 6 s before the newest picture: 12, 14, 16 and 18 s");
        Assert.True(starved.PictureShare < 0.05, $"a few percent of 60 fps ({starved.PictureShare:P1})");
        Assert.Near(2, starved.PictureBehind, 0.1, "the sound went on 2 s past the newest picture");
    }

    [Test]
    public static void Older_seconds_than_the_file_holds_are_not_offered()
    {
        using var ring = new ReplayRing(NewPath(), capacity: 128 * 1024, keepSeconds: 60, blockBytes: 16 * 1024);
        for (int s = 0; s < 30; s++)
            FeedSecond(ring, s);
        var slice = ring.Take(60)!;
        Assert.True(slice.Packets[0].DtsUsec > 20 * 1_000_000L, $"only what is still in the file: from {slice.Packets[0].DtsUsec / 1e6:F1} s");
        Assert.Equal(slice.Packets.Count, slice.ReadAll().Count(), "and all of it reads back");
    }

    [Test]
    public static void Nothing_is_offered_before_the_first_keyframe_and_clear_starts_empty()
    {
        using var ring = new ReplayRing(NewPath(), capacity: 128 * 1024, keepSeconds: 60, blockBytes: 16 * 1024);
        Assert.True(ring.Take(5) == null, "empty");
        ring.Append(new RingPacket(0, 0, 0, 1, 60, 0, false), Fill(100, 1));
        Assert.True(ring.Take(5) == null, "no keyframe yet");
        FeedSecond(ring, 1);
        Assert.True(ring.Take(5) != null, "a keyframe: a clip");
        long written;
        do // what was queued before the clear reaches the drive first
        {
            written = ring.BytesWritten;
            Thread.Sleep(200);
        } while (ring.BytesWritten != written);
        ring.Clear();
        Thread.Sleep(200);
        Assert.True(ring.Take(5) == null, "start fresh: nothing left");
        Assert.Equal(written, ring.BytesWritten, "clearing writes nothing");
    }

    /// <summary>One picture in the ring (a keyframe, then its sound): a clip of it, no picture before it to time it by.</summary>
    [Test]
    public static void A_single_picture_still_makes_a_clip()
    {
        using var ring = new ReplayRing(NewPath(), capacity: 128 * 1024, keepSeconds: 60, blockBytes: 16 * 1024);
        ring.Append(new RingPacket(0, 0, 0, 1, 60, 0, true), Fill(100, 1));
        ring.Append(new RingPacket(0, 0, 0, 1, 48000, 1, true), Fill(50, 7));
        Assert.True(ring.Take(5) is { } slice && slice.Packets.Count >= 1, "a clip of the one picture");
    }

    [Test]
    public static void A_save_overtaken_by_the_writer_fails_cleanly()
    {
        using var ring = new ReplayRing(NewPath(), capacity: 128 * 1024, keepSeconds: 60, blockBytes: 16 * 1024);
        for (int s = 0; s < 6; s++)
            FeedSecond(ring, s);
        var slice = ring.Take(10)!;
        for (int s = 6; s < 20; s++)
            FeedSecond(ring, s); // the file loops over what the slice holds
        bool failed = false;
        try
        {
            _ = slice.ReadAll().ToList();
        }
        catch (RingOvertakenException)
        {
            failed = true;
        }
        Assert.True(failed, "never a clip with someone else's bytes");
    }

    [Test]
    public static void The_file_is_reused_at_the_same_size()
    {
        string path = NewPath();
        using (var ring = new ReplayRing(path, capacity: 128 * 1024, keepSeconds: 60, blockBytes: 16 * 1024))
            FeedSecond(ring, 0);
        var created = File.GetCreationTimeUtc(path);
        using (var ring = new ReplayRing(path, capacity: 128 * 1024, keepSeconds: 60, blockBytes: 16 * 1024))
            FeedSecond(ring, 0);
        Assert.Equal(created, File.GetCreationTimeUtc(path), "the same file, not a new one");
        using (new ReplayRing(path, capacity: 192 * 1024, keepSeconds: 60, blockBytes: 16 * 1024)) { }
        Assert.Equal(192L * 1024, new FileInfo(path).Length, "a new size: resized");
    }

    [Test]
    public static void A_write_error_is_reported_once_and_appends_then_do_nothing()
    {
        int failures = 0;
        using var ring = new ReplayRing(NewPath(), capacity: 128 * 1024, keepSeconds: 60, blockBytes: 16 * 1024,
            write: (_, _) => throw new IOException("disk full"));
        ring.Failed += _ => Interlocked.Increment(ref failures);
        for (int s = 0; s < 4; s++)
            FeedSecond(ring, s);
        for (int i = 0; i < 100 && failures == 0; i++)
            Thread.Sleep(50); // after its tries (about 2.5 s)
        Assert.Equal(1, failures, "one report, once the tries ran out");
        Assert.True(ring.HasFailed, "failed for good");
    }

    [Test]
    public static void A_quiet_replay_keeps_only_its_own_length_in_the_index()
    {
        // A large file filled slowly (an idle desktop) would otherwise index hours of tiny packets.
        using var ring = new ReplayRing(NewPath(), capacity: 64L << 20, keepSeconds: 5, blockBytes: 1 << 20);
        for (int s = 0; s < 40; s++)
            FeedSecond(ring, s);
        var slice = ring.Take(600)!;
        Assert.True(slice.Packets[0].DtsUsec >= 24 * 1_000_000L, $"no older than its length and a margin: from {slice.Packets[0].DtsUsec / 1e6:F0} s");
        Assert.Equal(slice.Packets.Count, slice.ReadAll().Count(), "read back in runs");
    }

    /// <summary>A clip's runs are read into one buffer (a 2 GB clip made some 275 arrays of 8 MB), each packet right as it comes.</summary>
    [Test]
    public static void A_clip_is_read_through_one_buffer()
    {
        using var ring = new ReplayRing(NewPath(), capacity: 256 * 1024, keepSeconds: 60, blockBytes: 16 * 1024);
        for (int s = 0; s < 40; s++)
            FeedSecond(ring, s); // the file loops: the clip's packets cross its end, two runs at least
        var slice = ring.Take(9)!;
        var arrays = new HashSet<byte[]>();
        int runs = 0;
        foreach (var (packet, data) in slice.ReadAll())
        {
            Assert.True(System.Runtime.InteropServices.MemoryMarshal.TryGetArray(data, out var segment), "a buffer's part");
            arrays.Add(segment.Array!);
            if (segment.Offset == 0)
                runs++;
            byte want = packet.Track == 0 ? (byte)(packet.Pts % 251) : (byte)7;
            Assert.True(data.Span.IndexOfAnyExcept(want) < 0, $"packet {packet.Pts} (track {packet.Track}): its own bytes as it comes");
        }
        Assert.True(runs >= 2, $"read in runs ({runs})");
        Assert.Equal(1, arrays.Count, "one buffer for the whole clip");
    }

    /// <summary>A clip's read is any run of the ring: each part decrypts on its own, whatever its start.</summary>
    [Test]
    public static void The_cipher_round_trips_at_any_offset()
    {
        var plain = new byte[300_000];
        new Random(5).NextBytes(plain);
        var secret = new byte[RingCipher.SecretBytes];
        new Random(6).NextBytes(secret);
        var cipher = new RingCipher(secret);
        var data = plain.ToArray();
        cipher.Apply(13, data); // the bytes at logical 13 on
        Assert.True(!data.AsSpan().SequenceEqual(plain), "encrypted");
        foreach (var (from, to) in new[] { (20, 9_000), (0, 1), (65_530, 131_100), (299_999, 300_000), (0, 300_000) })
        {
            var part = data[from..to];
            cipher.Apply(13 + from, part);
            Assert.True(part.AsSpan().SequenceEqual(plain.AsSpan(from, to - from)), $"[{from}, {to}) decrypted on its own");
        }

        // AES-256-CTR: byte P is XORed with AES(key, nonce || P / 16) at P % 16.
        using var aes = System.Security.Cryptography.Aes.Create();
        aes.Key = secret[..32];
        var counter = new byte[16];
        secret.AsSpan(32).CopyTo(counter);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(counter.AsSpan(8), (13 + 100) / 16);
        byte[] stream = aes.EncryptEcb(counter, System.Security.Cryptography.PaddingMode.None);
        Assert.Equal((byte)(plain[100] ^ stream[(13 + 100) % 16]), data[100], "the key stream of nonce || P / 16");

        var one = plain.ToArray();
        var two = plain.ToArray();
        new RingCipher().Apply(13, one);
        new RingCipher().Apply(13, two);
        Assert.True(!one.AsSpan().SequenceEqual(two), "two rings, two keys: never the same bytes");
    }

    /// <summary>Someone reading the drive (another account, a disk taken out) finds no picture or sound in the file.</summary>
    [Test]
    public static void The_ring_file_holds_no_plain_bytes()
    {
        string path = NewPath();
        using (var ring = new ReplayRing(path, capacity: 1 << 20, keepSeconds: 60, blockBytes: 16 * 1024))
        {
            for (int f = 0; f < 300; f++)
                ring.Append(new RingPacket(f, f, f * 1_000_000L / 60, 1, 60, 0, f % 60 == 0), Fill(1000, 7));
            var slice = ring.Take(10)!;
            int read = 0;
            foreach (var (_, data) in slice.ReadAll())
            {
                Assert.True(data.Span.IndexOfAnyExcept((byte)7) < 0, "a clip reads the packets' own bytes");
                read++;
            }
            Assert.Equal(300, read, "every packet");
        }
        int sevens = File.ReadAllBytes(path).AsSpan(0, 300_000).Count((byte)7);
        Assert.True(sevens < 300_000 / 64, $"the file shows none of them: {sevens} of its 300 000 bytes are 0x07 (1 in 256 by chance)");
    }

    /// <summary>The main replay's key is beside its ring while it runs (a recovery after a crash needs it), never after.</summary>
    [Test]
    public static void A_recoverable_ring_keeps_its_key_only_while_it_runs()
    {
        string path = NewPath();
        string key = path + ".key";
        using (var ring = new ReplayRing(path, capacity: 1 << 20, keepSeconds: 60, blockBytes: 16 * 1024, recoverable: true))
        {
            Assert.True(File.Exists(key), "the key beside the ring as it starts");
            ring.Append(new RingPacket(0, 0, 0, 1, 60, 0, true), Fill(5000, 9));
            Assert.Equal(1, ring.Take(1)!.ReadAll().Count(), "on the drive");
            var secret = System.Security.Cryptography.ProtectedData.Unprotect(File.ReadAllBytes(key), null,
                System.Security.Cryptography.DataProtectionScope.CurrentUser);
            Assert.Equal(RingCipher.SecretBytes, secret.Length, "the key and nonce, for this Windows account only");
            var raw = new byte[5000];
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                file.ReadExactly(raw);
            Assert.True(raw.Count(b => b == 9) < 200, "the file alone shows nothing");
            new RingCipher(secret).Apply(0, raw);
            Assert.True(raw.All(b => b == 9), "with the kept key the packet comes back (what a recovery does)");
        }
        Assert.True(!File.Exists(key), "a clean end: the key goes");

        string other = NewPath();
        using (new ReplayRing(other, capacity: 1 << 20, keepSeconds: 60, blockBytes: 16 * 1024))
            Assert.True(!File.Exists(other + ".key"), "the camera's ring keeps none");
    }
}

/// <summary>
/// The replay must never go back to RAM for a trifle. A write that fails for a moment, a slow
/// drive, a file another replay is still closing: the disk carries on.
/// </summary>
public static class ReplayRingHardshipTests
{
    static string NewPath() => Path.Combine(Path.GetTempPath(), "kairos-tests", Guid.NewGuid().ToString("N"), DiskReplayPlace.FileName);

    static void Feed(ReplayRing ring, int seconds, int frameBytes = 400)
    {
        for (int s = 0; s < seconds; s++)
            for (int f = 0; f < 60; f++)
            {
                long usec = s * 1_000_000L + f * 1_000_000L / 60;
                ring.Append(new RingPacket(s * 60L + f, s * 60L + f, usec, 1, 60, 0, f == 0), new byte[frameBytes]);
            }
    }

    [Test]
    public static void A_write_that_fails_a_few_times_is_tried_again_and_the_ring_goes_on()
    {
        int failures = 0, calls = 0;
        string path = NewPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = File.OpenHandle(path + ".data", FileMode.Create, FileAccess.ReadWrite, FileShare.Read, FileOptions.None, 1 << 20);
        using var ring = new ReplayRing(path, capacity: 1 << 20, keepSeconds: 60, blockBytes: 16 * 1024, write: (offset, data) =>
        {
            if (Interlocked.Increment(ref calls) is 2 or 3 or 4)
                throw new IOException("the device is busy"); // three failures in a row, then fine
            RandomAccess.Write(file, data.Span, offset);
        });
        ring.Failed += _ => Interlocked.Increment(ref failures);
        Feed(ring, 10);
        var slice = ring.Take(5)!;
        Assert.Equal(slice.Packets.Count, slice.ReadAll().Count(), "a clip after the hiccup");
        Assert.True(!ring.HasFailed && failures == 0, "still on the disk");
    }

    [Test]
    public static void A_slow_drive_still_saves_a_clip()
    {
        // A drive that takes 300 ms a block (an old hard disk busy loading a game): the clip waits for it.
        using var ring = new ReplayRing(NewPath(), capacity: 4 << 20, keepSeconds: 60, blockBytes: 64 * 1024, write: (_, _) => Thread.Sleep(300));
        Feed(ring, 6);
        var slice = ring.Take(3)!;
        Assert.True(slice.Packets.Count > 0 && !ring.HasFailed, "no failure for being slow");
    }

    [Test]
    public static void A_ring_still_being_closed_by_the_last_replay_is_waited_for()
    {
        // A rebuild: the old replay's writer still has the file open as the new one opens it.
        string path = NewPath();
        using (new ReplayRing(path, capacity: 1 << 20, keepSeconds: 60, blockBytes: 16 * 1024)) { }
        var held = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        var release = Task.Run(async () =>
        {
            await Task.Delay(800);
            held.Dispose();
        });
        using var ring = new ReplayRing(path, capacity: 1 << 20, keepSeconds: 60, blockBytes: 16 * 1024);
        release.Wait();
        Feed(ring, 3);
        Assert.True(ring.Take(2) != null && !ring.HasFailed, "opened once the old one let go");
    }

    [Test]
    public static void Only_a_drive_that_cannot_keep_up_for_long_counts_as_failed()
    {
        int failures = 0;
        var gate = new ManualResetEventSlim(false);
        using var ring = new ReplayRing(NewPath(), capacity: 64L << 20, keepSeconds: 600, blockBytes: 1 << 20, write: (_, _) => gate.Wait(),
            backlogLimit: 4L << 20);
        ring.Failed += _ => Interlocked.Increment(ref failures);
        Feed(ring, 30, frameBytes: 4000); // ~7 MB queued behind a drive that never answers: past the (test's) 4 MB limit
        Assert.True(ring.HasFailed && failures == 1, "a drive stuck for good: back to RAM, said once");
        gate.Set();
    }
}
