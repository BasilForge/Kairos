using System.Windows;
using Kairos.Engine.Edit;

namespace Kairos.Tests;

/// <summary>The tracks of an edit: which bars share one, what lies over what, and what an eye or a lock on a track means.</summary>
public static class EditTrackTests
{
    static TextItem Text(double start, double end, string words = "GG") =>
        new(Guid.NewGuid(), start, end, words, new Rect(0.1, 0.1, 0.3, 0.1), "#FFFFFF", 0.06, TextEffect.Plain);

    static ImageItem Image(double start, double end) => new(Guid.NewGuid(), start, end, @"D:\Pictures\logo.png", new Rect(0.3, 0.3, 0.3, 0.3));

    static SoundItem Sound(double start, double end) => new(Guid.NewGuid(), start, end, @"D:\Music\tune.wav");

    static EditProject Tracked() => Tracks.Packed(EditProject.For("c.mp4", 30));

    [Test]
    public static void An_edit_without_tracks_draws_in_item_order()
    {
        var (a, b, c) = (Text(0, 5), Image(2, 6), Text(6, 9));
        var p = EditProject.For("c.mp4", 30).With(a).With(b).With(c);
        Assert.True(!p.Tracked && p.Tracks.Count == 0, "an edit made as before has no tracks");
        Assert.Equal($"{a.Id},{b.Id},{c.Id}", string.Join(",", Tracks.InDrawOrder(p).Select(i => i.Id)), "as its items stand");
    }

    [Test]
    public static void An_old_edit_is_packed_keeping_its_order_on_the_picture()
    {
        // A text, a picture over it, a text over both, all at once: three tracks, the same order on the picture.
        var (a, b, c) = (Text(0, 5), Image(2, 6), Text(3, 9));
        var p = Tracks.Packed(EditProject.For("c.mp4", 30).With(a).With(b).With(c));
        Assert.True(p.Tracked, "packed");
        Assert.Equal(3, p.Tracks.Count, "one track each: the second text may not go under the picture");
        Assert.Equal($"{a.Id},{b.Id},{c.Id}", string.Join(",", Tracks.InDrawOrder(p).Select(i => i.Id)), "bottom first, as before");
        Assert.Equal("Text,Over,Text", string.Join(",", p.Tracks.Select(t => t.Family)), "top track first");
        Assert.True(p.Items.All(i => p.Tracks.Any(t => t.Id == i.Track)), "every item is on a track");
        Assert.True(ReferenceEquals(p, Tracks.Packed(p)) || p == Tracks.Packed(p), "packing twice changes nothing");
    }

    [Test]
    public static void Bars_of_one_family_that_do_not_overlap_share_a_track()
    {
        var p = Tracked().With(Text(0, 2)).With(Text(2, 4)).With(Text(6, 8));
        Assert.Equal(1, p.Tracks.Count, "three texts one after another");
        Assert.Equal(TrackFamily.Text, p.Tracks[0].Family);
        p = p.With(Text(1, 3));
        Assert.Equal(2, p.Tracks.Count, "one at the same time as another: a track of its own");
    }

    [Test]
    public static void A_new_thing_lands_on_the_top_free_track_of_its_family()
    {
        var low = Text(0, 4);
        var p = Tracked().With(low).With(Image(0, 4));
        var later = Text(10, 12);
        p = p.With(later);
        Assert.Equal(2, p.Tracks.Count, "nothing over it at its time: the texts' own track");
        Assert.Equal(p.Items.Single(i => i.Id == low.Id).Track, p.Items.Single(i => i.Id == later.Id).Track);
        // A text at the picture's time must be over the picture, as the newest thing always was.
        var over = Text(1, 3);
        p = p.With(over);
        Assert.Equal(p.Items.Single(i => i.Id == over.Id).Track, p.Tracks[0].Id, "a new top track");
        Assert.Equal(over.Id, Tracks.InDrawOrder(p).Last(i => i is not SoundItem).Id, "drawn last");
        var sound = Sound(0, 5);
        p = p.With(sound);
        Assert.Equal(TrackFamily.Sound, p.Tracks[^1].Family, "sounds go under the rest");
    }

    [Test]
    public static void A_bar_cannot_move_to_another_family_or_onto_a_bar()
    {
        var (a, b, picture) = (Text(0, 4), Text(2, 6), Image(8, 9));
        var p = Tracked().With(a).With(b).With(picture);
        Guid Of(EditItem i) => p.Items.Single(x => x.Id == i.Id).Track;
        Assert.True(Of(a) != Of(b), "two tracks of texts");
        Assert.True(ReferenceEquals(p, Tracks.Moved(p, b.Id, Of(a))), "onto a bar: refused");
        Assert.True(ReferenceEquals(p, Tracks.Moved(p, b.Id, Of(picture))), "another family: refused");
        var c = Text(10, 12);
        p = p.With(c);
        Guid from = Of(c), to = Of(c) == Of(a) ? Of(b) : Of(a);
        var moved = Tracks.Moved(p, c.Id, to);
        Assert.Equal(to, moved.Items.Single(x => x.Id == c.Id).Track, "where there is room: moved");
        Assert.True(moved.Tracks.Any(t => t.Id == from), "its old track still holds a bar");
    }

    [Test]
    public static void A_hidden_tracks_items_are_not_shown()
    {
        var (a, b) = (Text(0, 4), Image(0, 4));
        var p = Tracked().With(a).With(b);
        var track = p.Tracks.Single(t => t.Family == TrackFamily.Over);
        p = Tracks.WithTrack(p, track with { Hidden = true, Locked = true, Name = "Logos" });
        Assert.True(!Tracks.Shown(p, p.Items.Single(i => i.Id == b.Id)) && Tracks.Shown(p, p.Items.Single(i => i.Id == a.Id)), "only the hidden track's");
        Assert.True(Tracks.Locked(p, p.Items.Single(i => i.Id == b.Id)) && !Tracks.Locked(p, p.Items.Single(i => i.Id == a.Id)), "and locked");
        Assert.Equal("Logos", p.Tracks.Single(t => t.Id == track.Id).Name);
        Assert.True(Tracks.Shown(EditProject.For("c.mp4", 30).With(a), a), "an edit without tracks shows everything");
    }

    [Test]
    public static void The_last_bar_gone_takes_its_track()
    {
        var (a, b) = (Text(0, 4), Image(0, 4));
        var p = Tracked().With(a).With(b);
        Assert.Equal(2, p.Tracks.Count);
        p = p.Without(b.Id);
        Assert.Equal("Text", string.Join(",", p.Tracks.Select(t => t.Family)), "the empty track is gone");
        p = p.Without(a.Id);
        Assert.True(p.Tracks.Count == 0 && p.Tracked, "no tracks, still an edit with tracks");
    }

    [Test]
    public static void A_track_moves_up_and_down_among_the_others()
    {
        var (a, b, c) = (Text(0, 4), Image(0, 4), Text(0, 4));
        var p = Tracked().With(a).With(b).With(c);
        Guid top = p.Tracks[0].Id;
        p = Tracks.Reordered(p, top, 2);
        Assert.Equal(top, p.Tracks[2].Id, "to the bottom");
        Assert.Equal(c.Id, Tracks.InDrawOrder(p).First().Id, "its text is under the others now");
    }

    [Test]
    public static void Blur_boxes_stay_under_everything()
    {
        var text = Text(0, 4);
        var blur = new BlurItem(Guid.NewGuid(), 0, 4, new Rect(0.5, 0.5, 0.2, 0.2));
        var p = Tracked().With(text).With(blur);
        Assert.Equal(blur.Id, Tracks.InDrawOrder(p).First().Id, "added last, still part of the picture");
    }
}
