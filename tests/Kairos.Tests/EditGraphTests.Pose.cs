using System.Windows;
using Kairos.Engine.Edit;

namespace Kairos.Tests;

/// <summary>The graph text of an edit with tracks and keys: the order its items are laid in, and a moving item's chain.</summary>
public static partial class EditGraphTests
{
    static bool Has(string text, string part) => text.Contains(part, StringComparison.Ordinal);

    [Test]
    public static void A_keyed_item_is_written_as_expressions_of_time()
    {
        var image = (ImageItem)new ImageItem(Id(1), 2, 6, @"D:\Pictures\logo.png", new Rect(0.4, 0.4, 0.2, 0.2))
            .WithKey(new PoseKey(0, KeyProp.Position, -0.25, 0, Ease.Linear)).WithKey(new PoseKey(2, KeyProp.Position, 0.25, 0.1))
            .WithKey(new PoseKey(1, KeyProp.Scale, 1, Ease: Ease.EaseIn)).WithKey(new PoseKey(3, KeyProp.Scale, 2))
            .WithKey(new PoseKey(0, KeyProp.Rotation, 0)).WithKey(new PoseKey(4, KeyProp.Rotation, 90))
            .WithKey(new PoseKey(0, KeyProp.Opacity, 1, Ease: Ease.EaseOut)).WithKey(new PoseKey(1, KeyProp.Opacity, 0.5)).WithKey(new PoseKey(2, KeyProp.Opacity, 0.5));
        var pngs = new Dictionary<Guid, Overlay> { [image.Id] = new(@"C:\o\logo.png", 768, 432) { Middle = new Point(960, 540), Scale = 2 } };
        string video = Build(EditProject.For("c.mp4", 30).With(image), pngs: pngs).Video;
        Assert.True(Has(video, "movie='C\\:/o/logo.png',format=rgba,loop=loop=-1:size=1,setpts=(N/60+2)/TB,trim=start=2:end=6,"),
            "its picture at the clip's own pace, from its start to its end: " + video);
        Assert.True(Has(video, "sendcmd=c='0-2 [expr] colorchannelmixer@p0 aa 1;2-3 [expr] colorchannelmixer@p0 aa 1+(-0.5)*(1-(1-(TI))*(1-(TI)));"
                               + "3-4 [expr] colorchannelmixer@p0 aa 0.5;4-7 [expr] colorchannelmixer@p0 aa 0.5',colorchannelmixer@p0=aa=1,"),
            "its opacity set on every picture, one stretch for each pair of keys: " + video);
        Assert.True(Has(video, ",rotate=a='(if(lt(t,6),0+90*(clip((t-2)/4,0,1))*(clip((t-2)/4,0,1))*(3-2*(clip((t-2)/4,0,1))),90))*PI/180':ow='hypot(iw,ih)':oh=ow:c=black@0,"),
            "turned by the clock in a square that holds it at any angle: " + video);
        Assert.True(Has(video, ",scale=w='max(2,iw*(if(lt(t,5),1+1*(clip((t-3)/2,0,1))*(clip((t-3)/2,0,1)),2))/2)':h='max(2,ih*(if(lt(t,5),1+1*(clip((t-3)/2,0,1))*(clip((t-3)/2,0,1)),2))/2)':eval=frame:flags=bilinear[v0];"),
            "sized by the clock, down from the size it was drawn at: " + video);
        Assert.True(Has(video, "[vin][v0]overlay=x='960+1920*((if(lt(t,4),-0.25+0.5*(clip((t-2)/2,0,1)),0.25)))-overlay_w/2':"
                               + "y='540+1080*((if(lt(t,4),0+0.1*(clip((t-2)/2,0,1)),0.1)))-overlay_h/2':eval=frame:eof_action=pass:enable='between(t,2,6)'[v1];"),
            "laid by its middle, off its place by the clock: " + video);
        // A picture drawn the old way (no middle given) keeps the chain it always had.
        string plain = Build(EditProject.For("c.mp4", 30).With(image), pngs: new Dictionary<Guid, Overlay> { [image.Id] = new(@"C:\o\logo.png", 768, 432) }).Video;
        Assert.True(!Has(plain, "rotate") && Has(plain, "overlay=768:432"), plain);
    }

    [Test]
    public static void A_pop_and_a_bounce_are_written_with_their_fades()
    {
        var text = new TextItem(Id(1), 2, 6, "GG", Box, "#FFFFFF", 0.06, TextEffect.Plain) { In = TextMotion.Bounce, Out = TextMotion.Pop };
        var pngs = new Dictionary<Guid, Overlay> { [text.Id] = new(@"C:\o\t.png", 480, 432) { Middle = new Point(960, 486) } };
        string video = Build(EditProject.For("c.mp4", 30).With(text), pngs: pngs).Video;
        Assert.True(Has(video, ",fade=t=in:st=2:d=0.133333:alpha=1,fade=t=out:st=5.6:d=0.4:alpha=1,"), "whole after a third of the bounce, fading as it shrinks away: " + video);
        Assert.True(Has(video, ",scale=w='max(2,iw*(1-0.4*clip((t-5.6)/0.4,0,1)))'"), "shrinking to 0.6 on its way out: " + video);
        Assert.True(Has(video, "y='486+1080*(-0.06*(1-clip((t-2)/0.4,0,1))*abs(cos(2.5*PI*clip((t-2)/0.4,0,1))))-overlay_h/2'") && Has(video, "x='960-overlay_w/2'"),
            "dropping from above, bouncing twice: " + video);
        // A typed text is its pictures one after another: nothing fades.
        var typed = text with { In = TextMotion.Type, Out = TextMotion.None };
        var states = new Dictionary<Guid, Overlay>
        {
            [typed.Id] = new(@"C:\o\t0.png", 480, 432) { States = [(2, 2.2, @"C:\o\t0.png", 480, 432), (2.2, 6, @"C:\o\t1.png", 480, 432)] },
        };
        string plain = Build(EditProject.For("c.mp4", 30).With(typed), pngs: states).Video;
        Assert.True(!Has(plain, "fade=") && Has(plain, "overlay=480:432:enable='between(t,2,2.2)'") && Has(plain, "overlay=480:432:enable='between(t,2.2,6)'"), plain);
    }

    [Test]
    public static void A_hidden_tracks_items_are_left_out()
    {
        var text = new TextItem(Id(1), 2, 9, "GG", Box, "#FFFFFF", 0.06, TextEffect.Plain);
        var image = new ImageItem(Id(2), 2, 9, @"D:\Pictures\logo.png", new Rect(0.7, 0.05, 0.2, 0.2));
        var sound = new SoundItem(Id(3), 4, 6, @"C:\S\m.wav");
        var pngs = new Dictionary<Guid, Overlay> { [text.Id] = new(@"C:\o\text.png", 480, 432), [image.Id] = new(@"C:\o\image.png", 1344, 54) };
        var p = Tracks.Packed(EditProject.For("c.mp4", 30)).With(text).With(image).With(sound);
        var all = Build(p, pngs: pngs);
        Assert.True(Has(all.Video, "text.png") && Has(all.Video, "image.png") && Has(all.Audio, "m.wav"), "all of it at first");
        var hidden = Tracks.WithTrack(p, p.Tracks.Single(t => t.Family == TrackFamily.Over) with { Hidden = true });
        hidden = Tracks.WithTrack(hidden, hidden.Tracks.Single(t => t.Family == TrackFamily.Sound) with { Muted = true });
        var less = Build(hidden, pngs: pngs);
        Assert.True(Has(less.Video, "text.png") && !Has(less.Video, "image.png"), "the hidden track's picture is not saved: " + less.Video);
        Assert.True(!Has(less.Audio, "m.wav"), "nor the muted track's sound: " + less.Audio);
    }

    [Test]
    public static void Items_are_laid_in_track_order()
    {
        var text = new TextItem(Id(1), 2, 9, "GG", Box, "#FFFFFF", 0.06, TextEffect.Plain);
        var image = new ImageItem(Id(2), 2, 9, @"D:\Pictures\logo.png", new Rect(0.2, 0.3, 0.6, 0.4));
        var blur = new BlurItem(Id(3), 0, 30, new Rect(0.1, 0.1, 0.2, 0.2));
        var pngs = new Dictionary<Guid, Overlay> { [text.Id] = new(@"C:\o\text.png", 480, 432), [image.Id] = new(@"C:\o\image.png", 384, 324) };
        // The text first, the picture over it, a blur box added last.
        var p = Tracks.Packed(EditProject.For("c.mp4", 30)).With(text).With(image).With(blur);
        string video = Build(p, pngs: pngs).Video;
        int At(string part) => video.IndexOf(part, StringComparison.Ordinal);
        Assert.True(At("boxblur") >= 0 && At("boxblur") < At("text.png") && At("text.png") < At("image.png"), "the blur under all, the picture over the text: " + video);
        // The text's track moved to the top: it is laid last.
        string moved = Build(Tracks.Reordered(p, p.Items.Single(i => i.Id == text.Id).Track, 0), pngs: pngs).Video;
        Assert.True(moved.IndexOf("image.png", StringComparison.Ordinal) < moved.IndexOf("text.png", StringComparison.Ordinal), "the top track is laid last: " + moved);
    }
}
