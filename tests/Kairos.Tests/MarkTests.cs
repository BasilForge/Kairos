using Kairos.App;
using Kairos.Settings;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>The "Mark the moment" key: marks land at their place in the clip that holds them and show on the player's bar.</summary>
public static class MarkTests
{
    static readonly DateTime T = new(2026, 11, 10, 12, 0, 0, DateTimeKind.Utc);

    [Test]
    public static void Marks_inside_a_saved_clip_land_at_their_place_in_it()
    {
        var log = new MarkLog();
        log.Add(T.AddSeconds(-400));
        log.Add(T.AddSeconds(-30));
        log.Add(T.AddSeconds(-10));
        Assert.Equal("30,50", string.Join(",", log.ForClip(T, 60)), "a 60 s clip ending now holds the last two");
        Assert.Equal("30", string.Join(",", log.ForClip(T.AddSeconds(-15), 45)), "15 s cut off its end (the phrase): the mark in it is gone");
    }

    [Test]
    public static void Marks_older_than_the_longest_replay_are_forgotten()
    {
        var log = new MarkLog();
        log.Add(T);
        log.Add(T.AddMinutes(22)); // the first is now 22 minutes old: past 20 minutes and one more
        Assert.Equal("1200", string.Join(",", log.ForClip(T.AddMinutes(22), 1200)), "only the new mark, at the clip's end");
    }

    /// <summary>
    /// The player (the window's process) reads the list while the engine (another) has it open to add a line, and the other
    /// way round: neither shuts the other out.
    /// </summary>
    [Test]
    public static void The_list_is_read_while_the_engine_writes_it()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kairos-tests", Guid.NewGuid().ToString("N"));
        try
        {
            string list = Path.Combine(dir, "marks.txt"), clip = Path.Combine(dir, "Sam a.mp4");
            var marks = new ClipMarks(list);
            marks.Add(clip, [4]);
            using (new FileStream(list, FileMode.Append, FileAccess.Write, FileShare.Read)) // as the engine's append holds it
                Assert.Equal(1, marks.For(clip).Count, "read during the engine's write");
            bool added;
            using (var reading = new ClipMarks(list).Reading())
            {
                marks.Add(clip, [4, 9]);
                added = true;
            }
            Assert.True(added && marks.For(clip).Count == 2, "written during the player's read");
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void Marks_are_kept_per_file_and_follow_a_rename()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kairos-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var marks = new ClipMarks(Path.Combine(dir, "marks.txt"));
            string a = Path.Combine(dir, "Sam a.mp4"), b = Path.Combine(dir, "Alex b.mp4");
            Assert.Equal(0, marks.For(a).Count, "no file yet: none, and no exception");
            marks.Add(a, [20, 5.25]);
            marks.Add(b, [1]);
            marks.Add(a, []); // nothing to keep: nothing written
            Assert.Equal("5.3,20", string.Join(",", marks.For(a.ToUpperInvariant()).Select(s => s.ToString(System.Globalization.CultureInfo.InvariantCulture))),
                "in order, one decimal, the path in any case");
            string renamed = Path.Combine(dir, "Sam renamed.mp4");
            marks.Rename(a, renamed);
            Assert.Equal(0, marks.For(a).Count, "the old name has none");
            Assert.Equal(2, marks.For(renamed).Count, "the new one has them");
            Assert.Equal(1, marks.For(b).Count, "the other clip keeps its own");
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
    }

    [Test]
    public static void The_mark_key_is_none_until_chosen()
    {
        Assert.Equal("", new HotkeySettings().Mark, "no default key");
        Assert.True(new HotkeySettings().ByAction().Any(k => k.Id == "mark"), "the engine watches it once chosen");
        var s = SettingsStore.Deserialize("""{ "hotkeys": { "save": "Alt+F8" } }""");
        s.Normalize();
        Assert.Equal("", s.Hotkeys.Mark, "an older file without it");
    }

    [Test]
    public static void Ticks_sit_where_the_thumb_stands_at_their_time()
    {
        Assert.Equal("9,59,109", string.Join(",", VideoViewer.TickPlaces([0, 30, 60], 60, 118)), "the thumb's middle runs 9 in from each end");
        Assert.Equal("", string.Join(",", VideoViewer.TickPlaces([70, -1], 60, 118)), "outside the clip: none");
        Assert.Equal("", string.Join(",", VideoViewer.TickPlaces([5], 0, 118)), "no length yet: none");
    }
}
