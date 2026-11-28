using Kairos.App;
using Kairos.Engine;

namespace Kairos.Tests;

/// <summary>The Status page's live preview: small, shaped as the canvas, live, and only while that page is connected.</summary>
public static class PreviewTests
{
    [Test]
    public static void The_preview_keeps_the_canvas_shape()
    {
        Assert.Equal((640, 360), PreviewWire.Size(2560, 1440), "16:9");
        Assert.Equal((202, 360), PreviewWire.Size(1080, 1920), "a tall 9:16 canvas");
        Assert.Equal((640, 268), PreviewWire.Size(3440, 1440), "an ultra-wide one");
        Assert.Equal((0, 0), PreviewWire.Size(0, 0), "no canvas: no picture");
    }

    [Test]
    public static void A_preview_head_is_read_back()
    {
        var head = new byte[PreviewWire.HeadSize];
        PreviewWire.WriteHead(head, 640, 360);
        Assert.Equal<(int, int)?>((640, 360), PreviewWire.ReadHead(head), "a picture's size");
        PreviewWire.WriteHead(head, PreviewWire.None, 0);
        Assert.Equal<(int, int)?>((PreviewWire.None, 0), PreviewWire.ReadHead(head), "no picture now");
        PreviewWire.WriteHead(head, PreviewWire.Same, 0);
        Assert.Equal<(int, int)?>((PreviewWire.Same, 0), PreviewWire.ReadHead(head), "nothing new");
        PreviewWire.WriteHead(head, 4000, 3000);
        Assert.Equal<(int, int)?>(null, PreviewWire.ReadHead(head), "larger than a preview: broken");
        PreviewWire.WriteHead(head, 4, -2);
        Assert.Equal<(int, int)?>(null, PreviewWire.ReadHead(head), "a broken height");
    }

    [Test]
    public static void The_shared_texture_line_is_read_back()
    {
        Assert.Equal<(int, int, uint)?>((1280, 720, 3221226626u), PreviewWire.ParseCard("1280 720 3221226626"), "size and handle");
        Assert.Equal<(int, int, uint)?>(null, PreviewWire.ParseCard(""), "no picture now");
        Assert.Equal<(int, int, uint)?>(null, PreviewWire.ParseCard("1280 720 0"), "no handle");
        Assert.Equal<(int, int, uint)?>(null, PreviewWire.ParseCard("1280 x 5"), "broken");
        Assert.Equal((1280, 720), PreviewWire.Size(2560, 1440, 1280, 720), "the card's box");
    }

    [Test]
    public static void The_card_picture_fills_the_stage_from_its_middle()
    {
        var wide = Kairos.Ui.LiveStage.Crop(16.0 / 9, 2.0);
        Assert.Near(0, wide.X, 1e-9, "a 16:9 picture on a wider stage: all its width");
        Assert.Near(16.0 / 9 / 2.0, wide.Height, 1e-9, "its middle rows");
        Assert.Near((1 - wide.Height) / 2, wide.Y, 1e-9, "centred");
        var tall = Kairos.Ui.LiveStage.Crop(21.0 / 9, 16.0 / 9);
        Assert.Near(16.0 / 21, tall.Width, 1e-9, "an ultra-wide picture: its middle columns");
        Assert.Near(1, tall.Height, 1e-9, "all its height");
    }

    /// <summary>A made-up feed: a new picture every call, each one's first byte its number.</summary>
    sealed class CountingFeed(int[] calls, bool[] disposed) : IPreviewFeed
    {
        readonly ScreenshotFrame _frame = new(new byte[8 * 4 * 4], 8, 4);

        public ScreenshotFrame? Next(out bool none)
        {
            none = false;
            _frame.Bgra[0] = (byte)Interlocked.Increment(ref calls[0]);
            return _frame;
        }

        public void Dispose() => disposed[0] = true;
    }

    /// <summary>Pictures come live (tens a second, whole); the feed, and its drawing, end with the connection.</summary>
    [Test]
    public static void The_preview_stream_is_live_and_ends_with_its_connection()
    {
        string name = "kairos-test-" + Guid.NewGuid().ToString("N");
        int[] calls = [0];
        bool[] disposed = [false];
        using var server = new PipeServer(_ => "ok", () => [], name, preview: () => new CountingFeed(calls, disposed));
        int got = 0, whole = 0;
        using var seen = new ManualResetEventSlim();
        var stream = new PreviewStream(name);
        stream.Changed += f =>
        {
            if (f is { Width: 8, Height: 4 })
                Interlocked.Increment(ref whole);
            if (Interlocked.Increment(ref got) >= 2)
                seen.Set();
        };
        Assert.True(seen.Wait(5000), "pictures came");
        int before = Volatile.Read(ref got);
        Thread.Sleep(1000);
        int inASecond = Volatile.Read(ref got) - before;
        Assert.True(inASecond >= 15, $"live: {inASecond} pictures in a second");
        Assert.Equal(Volatile.Read(ref got), Volatile.Read(ref whole), "whole pictures");
        stream.Dispose();
        Thread.Sleep(1200);
        Assert.True(disposed[0], "the feed ended with the connection");
        int after = Volatile.Read(ref calls[0]);
        Thread.Sleep(500);
        Assert.Equal(after, Volatile.Read(ref calls[0]), "nothing asked of it later");
    }
}
