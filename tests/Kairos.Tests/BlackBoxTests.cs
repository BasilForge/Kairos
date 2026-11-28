using System.Diagnostics;
using System.Text;
using Kairos.Engine;

namespace Kairos.Tests;

/// <summary>The black box: a ring of records in a memory-mapped file that outlives a kill, read back by the next start or a report.</summary>
public static class BlackBoxTests
{
    static string NewPath() => Path.Combine(TestKit.Folder(), "box.bin");

    static string Texts(IEnumerable<BoxRecord> records) => string.Join(",", records.Select(r => r.Text));

    [Test]
    public static void Records_come_back_in_order()
    {
        using var box = BlackBox.Open(NewPath())!;
        box.Write('l', "window", "a");
        box.Write('d', "t5", "b");
        box.Write('s', "window", "c");
        var got = box.TakeNew();
        Assert.Equal("a,b,c", Texts(got), "in the order written");
        Assert.Equal("l,d,s", string.Join(",", got.Select(r => r.Kind)), "their kinds");
        Assert.Equal("window,t5,window", string.Join(",", got.Select(r => r.Thread)), "their threads");
        Assert.True(got.All(r => Math.Abs(DateTime.UtcNow.Ticks - r.Ticks) < TimeSpan.TicksPerMinute), "their times");
    }

    [Test]
    public static void A_full_ring_keeps_the_newest()
    {
        using var box = BlackBox.Open(NewPath(), 64 << 10)!;
        for (int i = 0; i < 5000; i++)
            box.Write('l', "w", $"{i}:{new string('x', 36)}");
        var numbers = box.TakeNew().Select(r => int.Parse(r.Text[..r.Text.IndexOf(':')])).ToList();
        Assert.True(numbers[0] > 0, "the oldest are gone");
        Assert.Equal(4999, numbers[^1], "the newest is kept");
        Assert.True(numbers.Zip(numbers.Skip(1)).All(p => p.Second == p.First + 1), "none lost or out of order in between");
    }

    [Test]
    public static void Each_read_out_holds_only_what_is_new()
    {
        using var box = BlackBox.Open(NewPath())!;
        box.Write('l', "w", "a");
        Assert.Equal("a", Texts(box.TakeNew()), "the first");
        box.Write('l', "w", "b");
        Assert.Equal("b", Texts(box.TakeNew()), "only the new one");
        Assert.Equal("", Texts(box.TakeNew()), "nothing new");
    }

    [Test]
    public static void A_killed_run_is_read_from_its_file()
    {
        string path = NewPath();
        var box = BlackBox.Open(path)!; // never closed before the read: a kill
        try
        {
            box.Write('l', "w", "x");
            box.Write('l', "w", "y");
            Assert.Equal("x,y", Texts(BlackBox.Read(path, markReadOut: true)), "read from the file");
            Assert.Equal("", Texts(BlackBox.Read(path, markReadOut: true)), "read out once");
        }
        finally
        {
            box.Dispose();
        }
    }

    [Test]
    public static void A_cut_record_ends_the_read()
    {
        string path = NewPath();
        using (var box = BlackBox.Open(path)!)
        {
            box.Write('l', "w", "aaaaaaaa");
            box.Write('l', "w", "bbbbbbbb");
        }
        byte[] bytes = File.ReadAllBytes(path);
        int at = bytes.AsSpan().IndexOf("bbbbbbbb"u8);
        bytes[at + 3] = (byte)'?'; // half written when the power went
        File.WriteAllBytes(path, bytes);
        Assert.Equal("aaaaaaaa", Texts(BlackBox.Read(path, markReadOut: false)), "what came before is kept");
    }

    [Test]
    public static void Garbage_reads_as_nothing()
    {
        string folder = TestKit.Folder();
        string empty = Path.Combine(folder, "empty.bin"), random = Path.Combine(folder, "random.bin"), other = Path.Combine(folder, "v2.bin");
        File.WriteAllBytes(empty, []);
        File.WriteAllBytes(random, [1, 2, 3, 4, 5, 6, 7, 8, 9, 10]);
        using (var box = BlackBox.Open(other)!)
            box.Write('l', "w", "a");
        byte[] bytes = File.ReadAllBytes(other);
        bytes[4] = 2; // a later format
        File.WriteAllBytes(other, bytes);
        Assert.Equal(0, BlackBox.Read(empty, markReadOut: true).Count, "an empty file");
        Assert.Equal(0, BlackBox.Read(random, markReadOut: true).Count, "a few random bytes");
        Assert.Equal(0, BlackBox.Read(other, markReadOut: true).Count, "another format");
        Assert.Equal(0, BlackBox.Read(Path.Combine(folder, "none.bin"), markReadOut: true).Count, "no file");
    }

    [Test]
    public static void No_box_where_it_cannot_be_made()
    {
        string folder = TestKit.Folder();
        string locked = Path.Combine(folder, "locked.bin");
        File.WriteAllBytes(locked, [0]);
        File.SetAttributes(locked, FileAttributes.ReadOnly);
        try
        {
            Assert.Equal(null, BlackBox.Open(locked), "a read-only file");
            Assert.Equal(null, BlackBox.Open(Path.Combine(locked, "box.bin")), "a folder that is a file");
        }
        finally
        {
            File.SetAttributes(locked, FileAttributes.Normal);
        }
    }

    [Test]
    public static void Long_and_arabic_text_round_trips()
    {
        using var box = BlackBox.Open(NewPath())!;
        string libobs = new('o', 4095), arabic = "لعبة 🎮", huge = new('ع', 20_000);
        box.Write('d', "t1", libobs);
        box.Write('l', "window", arabic);
        box.Write('l', "window", huge);
        var got = box.TakeNew();
        Assert.Equal(libobs, got[0].Text, "libobs's longest line");
        Assert.Equal(arabic, got[1].Text, "Arabic and an emoji");
        Assert.True(Encoding.UTF8.GetByteCount(got[2].Text) <= 8192 && got[2].Text.Length > 0 && huge.StartsWith(got[2].Text, StringComparison.Ordinal),
            "a huge line cut to 8 KB at a whole letter");
    }

    [Test]
    public static void A_reader_gets_only_whole_records()
    {
        string path = NewPath();
        using var box = BlackBox.Open(path, 256 << 10)!;
        var writer = new Thread(() =>
        {
            for (int i = 0; i < 50_000; i++)
                box.Write('l', "w", $"n:{i}");
        });
        writer.Start();
        int reads = 0;
        while (reads < 50)
        {
            var got = BlackBox.Read(path, markReadOut: false);
            Assert.True(got.All(r => r.Thread == "w" && r.Text.StartsWith("n:", StringComparison.Ordinal) && int.TryParse(r.Text[2..], out _)),
                "every record whole");
            var numbers = got.Select(r => int.Parse(r.Text[2..])).ToList();
            Assert.True(numbers.Zip(numbers.Skip(1)).All(p => p.Second > p.First), "in order");
            reads++;
        }
        writer.Join();
    }

    /// <summary>The writers' lock, held by a test as a libobs thread would hold it mid-write.</summary>
    static object WritersLock(BlackBox box) =>
        typeof(BlackBox).GetField("_gate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(box)!;

    /// <summary>Whether <paramref name="work"/> ends while the writers' lock is held elsewhere: it never makes a writer wait.</summary>
    static bool EndsWithoutTheWritersLock(BlackBox box, Action work)
    {
        object gate = WritersLock(box);
        Monitor.Enter(gate);
        try
        {
            return Task.Run(work).Wait(TimeSpan.FromSeconds(2));
        }
        finally
        {
            Monitor.Exit(gate);
        }
    }

    [Test]
    public static void A_flush_never_holds_the_writers()
    {
        using var box = BlackBox.Open(NewPath())!;
        box.Write('l', "w", "a");
        Assert.True(EndsWithoutTheWritersLock(box, box.Flush), "a flush waits on the disk: a libobs thread must never wait behind it");
    }

    [Test]
    public static void A_read_out_never_holds_the_writers()
    {
        using var box = BlackBox.Open(NewPath())!;
        box.Write('l', "w", "a");
        IReadOnlyList<BoxRecord> got = [];
        Assert.True(EndsWithoutTheWritersLock(box, () => got = box.TakeNew()), "reading 4 MB out must not hold a libobs thread");
        Assert.Equal("a", Texts(got), "and it read");
    }

    [Test]
    public static void A_whole_read_takes_what_was_read_out_too()
    {
        string path = NewPath();
        using var box = BlackBox.Open(path)!;
        box.Write('l', "w", "a");
        box.TakeNew();
        box.Write('l', "w", "b");
        Assert.Equal("a,b", Texts(BlackBox.Read(path, markReadOut: false, whole: true)), "the whole ring (a report's look)");
        Assert.Equal("b", Texts(BlackBox.Read(path, markReadOut: false)), "not read out yet");
    }

    [Test]
    public static void A_write_is_cheap()
    {
        using var box = BlackBox.Open(NewPath())!;
        string line = new('x', 120);
        var clock = Stopwatch.StartNew();
        var threads = Enumerable.Range(0, 4).Select(t => new Thread(() =>
        {
            for (int i = 0; i < 25_000; i++)
                box.Write('d', "t" + t, line);
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        Assert.True(clock.ElapsedMilliseconds < 1000, $"100 000 writes took {clock.ElapsedMilliseconds} ms");
    }
}
