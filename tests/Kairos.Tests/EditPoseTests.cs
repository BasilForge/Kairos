using System.Globalization;
using System.Windows;
using Kairos.Engine.Edit;

namespace Kairos.Tests;

/// <summary>Where an item is, how big, how turned and how see-through at a moment: its own values, its keys, a text's coming and going.</summary>
public static class EditPoseTests
{
    static ImageItem Image(double start = 2, double end = 6) => new(Guid.NewGuid(), start, end, @"D:\Pictures\logo.png", new Rect(0.3, 0.3, 0.3, 0.3));

    static TextItem Text(double start = 1, double end = 3, string words = "GG WP") =>
        new(Guid.NewGuid(), start, end, words, new Rect(0.1, 0.1, 0.3, 0.1), "#FFFFFF", 0.06, TextEffect.Plain);

    static void Same(Pose expected, Pose actual, string what)
    {
        Assert.Near(expected.Dx, actual.Dx, 1e-9, what + ": dx");
        Assert.Near(expected.Dy, actual.Dy, 1e-9, what + ": dy");
        Assert.Near(expected.Scale, actual.Scale, 1e-9, what + ": scale");
        Assert.Near(expected.Rotation, actual.Rotation, 1e-9, what + ": rotation");
        Assert.Near(expected.Opacity, actual.Opacity, 1e-9, what + ": opacity");
    }

    [Test]
    public static void An_item_without_keys_rests_at_its_own_scale_rotation_and_opacity()
    {
        var plain = Image();
        Assert.True(plain.PoseAt(3).IsRest && plain.PoseAt(3) == Pose.Rest && !plain.Moves, "nothing set: at rest, still");
        var set = plain with { Scale = 1.5, Rotation = 30, Opacity = 0.4 };
        Same(new Pose(0, 0, 1.5, 30, 0.4), set.PoseAt(2), "at its start");
        Same(new Pose(0, 0, 1.5, 30, 0.4), set.PoseAt(5.9), "near its end");
        Assert.True(!set.Moves && !set.PoseAt(3).IsRest, "fixed values do not move it, and it is not at rest");
    }

    [Test]
    public static void Between_two_keys_the_value_follows_the_first_keys_ease()
    {
        var item = Image().WithKey(new PoseKey(1, KeyProp.Opacity, 0.2, Ease: Ease.Linear)).WithKey(new PoseKey(3, KeyProp.Opacity, 1));
        Assert.True(item.Moves, "keys move it");
        Assert.Near(0.6, item.PoseAt(2 + 2).Opacity, 1e-9, "linear, half-way: the mean");
        var smooth = Image().WithKey(new PoseKey(0, KeyProp.Position, 0, 0)).WithKey(new PoseKey(4, KeyProp.Position, 0.4, -0.2));
        var quarter = smooth.PoseAt(2 + 1);
        Assert.Near(0.4 * 0.15625, quarter.Dx, 1e-9, "smooth at a quarter of the time: 0.15625 of the way");
        Assert.Near(-0.2 * 0.15625, quarter.Dy, 1e-9, "both of a place's values");
        var turned = Image().WithKey(new PoseKey(0, KeyProp.Rotation, 0, Ease: Ease.EaseIn)).WithKey(new PoseKey(2, KeyProp.Rotation, 90));
        Assert.Near(90 * 0.25, turned.PoseAt(2 + 1).Rotation, 1e-9, "ease in at half: a quarter");
        var grown = Image().WithKey(new PoseKey(0, KeyProp.Scale, 1, Ease: Ease.EaseOut)).WithKey(new PoseKey(2, KeyProp.Scale, 2));
        Assert.Near(1.75, grown.PoseAt(2 + 1).Scale, 1e-9, "ease out at half: three quarters");
    }

    [Test]
    public static void Before_the_first_key_and_after_the_last_the_value_holds()
    {
        var item = (Image() with { Scale = 3 }).WithKey(new PoseKey(1, KeyProp.Scale, 0.5)).WithKey(new PoseKey(2, KeyProp.Scale, 2));
        Assert.Near(0.5, item.PoseAt(2).Scale, 1e-9, "before the first key: its value, not the item's own");
        Assert.Near(0.5, item.PoseAt(2 + 1).Scale, 1e-9, "on the first key");
        Assert.Near(2, item.PoseAt(2 + 2).Scale, 1e-9, "on the last key");
        Assert.Near(2, item.PoseAt(6).Scale, 1e-9, "after it");
        var one = Image().WithKey(new PoseKey(1, KeyProp.Rotation, 45));
        Assert.True(one.PoseAt(2).Rotation == 45 && one.PoseAt(5).Rotation == 45, "one key holds everywhere");
    }

    [Test]
    public static void A_key_at_the_same_moment_replaces()
    {
        var item = Image().WithKey(new PoseKey(2, KeyProp.Opacity, 0.3)).WithKey(new PoseKey(1, KeyProp.Opacity, 1)).WithKey(new PoseKey(2 + PoseKey.Near / 2, KeyProp.Opacity, 0.8));
        Assert.Equal(2, item.Keys.Count, "the third landed on the first: replaced");
        Assert.True(item.Keys[0].At < item.Keys[1].At, "kept in time order");
        Assert.Near(0.8, item.Keys[1].A, 1e-9, "the newer value");
        Assert.True(item.KeyNear(KeyProp.Opacity, 2) is { A: 0.8 } && item.KeyNear(KeyProp.Opacity, 1.5) == null && item.KeyNear(KeyProp.Scale, 2) == null, "the key at a moment");
        Assert.True(item.KeyBefore(KeyProp.Opacity, 1.5) is { A: 1 } && item.KeyBefore(KeyProp.Opacity, 0.5) == null && item.KeyBefore(KeyProp.Opacity, 9) is { A: 0.8 }, "the key at or before a moment");
        var less = item.WithoutKey(KeyProp.Opacity, 2);
        Assert.True(less.Keys.Count == 1 && less.Keys[0].At == 1, "taken away by its moment");
        Assert.True(ReferenceEquals(less, less.WithoutKey(KeyProp.Opacity, 3)), "no key there: the same item");
        Assert.True(item is ImageItem { File: @"D:\Pictures\logo.png" }, "still the item it was");
    }

    [Test]
    public static void Keys_of_one_property_leave_the_others_alone()
    {
        var item = (Image() with { Scale = 1.5, Opacity = 0.5 }).WithKey(new PoseKey(0, KeyProp.Rotation, 0, Ease: Ease.Linear)).WithKey(new PoseKey(2, KeyProp.Rotation, 90));
        Same(new Pose(0, 0, 1.5, 45, 0.5), item.PoseAt(2 + 1), "turning only");
        item = item.WithKey(new PoseKey(0, KeyProp.Scale, 1));
        Assert.True(item.Keys.Count == 3 && item.KeyNear(KeyProp.Rotation, 0) != null, "a key of another property at the same moment replaces nothing");
        Assert.Near(1, item.PoseAt(2 + 1).Scale, 1e-9, "the keyed property follows its keys");
    }

    [Test]
    public static void A_texts_in_and_out_multiply_into_its_pose()
    {
        var text = Text() with { In = TextMotion.Rise, Out = TextMotion.Fade, Opacity = 0.5, Scale = 2 };
        Assert.True(text.Moves, "a coming in moves it");
        var start = text.PoseAt(1);
        Assert.True(start.Opacity == 0 && Math.Abs(start.Dy - TextItem.MotionTravel) < 1e-9 && start.Scale == 2, "below its place, unseen, its own size");
        Same(new Pose(0, 0, 2, 0, 0.5), text.PoseAt(2), "in its place: its own values");
        Assert.Near(0.25, text.PoseAt(1 + TextItem.MotionSeconds / 2).Opacity, 1e-9, "half-way in: half of its own opacity");
        var keyed = text.WithKey(new PoseKey(0, KeyProp.Position, 0.1, 0));
        Assert.Near(0.1, keyed.PoseAt(2).Dx, 1e-9, "a key's place");
        Assert.Near(TextItem.MotionTravel, keyed.PoseAt(1).Dy, 1e-9, "and the coming in on top of it");
        Assert.True(!Text().Moves && Text().PoseAt(1).IsRest, "a plain text is at rest");
    }

    [Test]
    public static void Pop_grows_and_bounce_lands_at_rest()
    {
        var pop = Text() with { In = TextMotion.Pop, Out = TextMotion.Pop };
        Assert.True(pop.PoseAt(1) is { Opacity: 0 } first && Math.Abs(first.Scale - 0.6) < 1e-9, "starts small and unseen");
        Assert.True(pop.PoseAt(1.2).Scale is > 0.6 and < 1, "growing");
        Assert.True(pop.PoseAt(1 + TextItem.MotionSeconds).IsRest, "at rest when it has come in");
        Assert.True(pop.PoseAt(3) is { Opacity: < 1e-9 } last && Math.Abs(last.Scale - 0.6) < 1e-9, "shrinks away");
        var bounce = Text() with { In = TextMotion.Bounce };
        Assert.Near(-TextItem.MotionTravel, bounce.PoseAt(1).Dy, 1e-9, "starts above its place");
        Assert.True(bounce.PoseAt(1 + TextItem.MotionSeconds).IsRest, "lands at rest");
        // Two bounces: it touches its place, lifts, touches, lifts less, lands.
        var heights = Enumerable.Range(0, 41).Select(i => -bounce.PoseAt(1 + TextItem.MotionSeconds * i / 40).Dy).ToList();
        int touches = Enumerable.Range(1, 39).Count(i => heights[i] < 1e-9 || (heights[i] < heights[i - 1] && heights[i] <= heights[i + 1] && heights[i] < 1e-3));
        Assert.True(touches >= 2 && heights.All(h => h >= -1e-12), $"touches its place twice before landing, never below it ({touches})");
        Assert.True(bounce.PoseAt(2).IsRest && bounce.PoseAt(3).IsRest, "no going out was asked");
    }

    [Test]
    public static void Type_shows_letters_one_by_one()
    {
        var text = Text(1, 5, "GG WP") with { In = TextMotion.Type };
        Assert.Equal(0, text.LettersAt(1), "none at its start");
        var counts = Enumerable.Range(0, 101).Select(i => text.LettersAt(1 + TextItem.TypeSeconds(text) * i / 100)).ToList();
        Assert.True(counts.Zip(counts.Skip(1)).All(p => p.Second >= p.First && p.Second - p.First <= 1), "one more at a time, never fewer");
        Assert.Equal(5, counts[^1], "all of them when it is typed");
        Assert.Equal(5, text.LettersAt(4.9), "and they stay");
        Assert.True(text.PoseAt(1).Opacity == 1 && text.Moves, "typed letters are not faded, and it changes as it plays");
        Assert.Equal(5, Text(1, 5, "GG WP").LettersAt(1), "a text that is not typed shows all of it");
        Assert.True(TextItem.TypeSeconds(Text(1, 1.2, "a long line of many letters") with { In = TextMotion.Type }) <= 0.1 + 1e-9, "never longer than half of its time");
    }

    [Test]
    public static void Every_ease_reads_the_same_in_csharp_and_in_ffmpeg()
    {
        TestFfmpeg.Load();
        foreach (var ease in Enum.GetValues<Ease>())
            foreach (double u in new[] { 0, 0.25, 0.5, 0.75, 1 })
            {
                Assert.Near(Eases.At(ease, u), TestFfmpeg.Eval(Eases.Expr(ease, u.ToString("0.####", CultureInfo.InvariantCulture)), 0), 1e-9, $"{ease} at {u}");
            }
        Assert.True(Eases.At(Ease.Smooth, -1) == 0 && Eases.At(Ease.Smooth, 2) == 1, "outside 0..1 it holds");
    }

    [Test]
    public static void Keys_round_trip_in_a_draft()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kairos-pose-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string clip = Path.Combine(dir, "clip.mp4"), drafts = Path.Combine(dir, "drafts");
            File.WriteAllBytes(clip, new byte[64]);
            var image = (Image() with { Scale = 1.25, Rotation = -15, Opacity = 0.75 })
                .WithKey(new PoseKey(0, KeyProp.Position, 0.1, -0.05, Ease.EaseOut)).WithKey(new PoseKey(1.5, KeyProp.Position, 0, 0)).WithKey(new PoseKey(0.5, KeyProp.Opacity, 0.2, Ease: Ease.Linear));
            var text = Text() with { In = TextMotion.Bounce, Out = TextMotion.Type };
            var p = EditProject.For(clip, 30).With(image).With(text);
            EditDraft.Save(drafts, clip, p);
            var back = EditDraft.Load(drafts, clip, 30);
            Assert.True(back != null, "read back");
            var read = (ImageItem)back!.Items[0];
            Assert.True(read.Keys.SequenceEqual(image.Keys), "every key: its moment, property, values and ease");
            Assert.True(read.Scale == 1.25 && read.Rotation == -15 && read.Opacity == 0.75, "its own size, turn and opacity");
            Assert.True(back.Items[1] is TextItem { In: TextMotion.Bounce, Out: TextMotion.Type }, "the new comings and goings");
            Same(image.PoseAt(2.7), read.PoseAt(2.7), "the same pose");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
