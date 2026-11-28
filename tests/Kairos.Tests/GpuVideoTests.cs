using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Kairos.Engine.Edit;
using Kairos.Engine.Gpu;
using Kairos.Engine.Share;
using Kairos.Ui;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

public static class GpuVideoTests
{
    static string H264 => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", "clip-h264.mp4");

    static void Pump(int ms = 60)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    static Window OffScreen(UIElement content, int width = 800, int height = 500) => new()
    {
        Width = width,
        Height = height,
        Left = -32000,
        Top = -32000,
        ShowInTaskbar = false,
        ShowActivated = false,
        WindowStyle = WindowStyle.None,
        Content = content,
    };

    [Test]
    public static void The_picture_takes_exactly_the_pixels_of_its_place()
    {
        var (w, h) = GpuVideo.PixelsFor(1000, 1000, 16.0 / 9);
        Assert.True(w == 1000 && h == 562, $"wide picture, tall area ({w}x{h})");
        (w, h) = GpuVideo.PixelsFor(1920, 500, 16.0 / 9);
        Assert.True(w == 889 && h == 500, $"wide area ({w}x{h})");
        (w, h) = GpuVideo.PixelsFor(0, 0, 16.0 / 9);
        Assert.True(w >= 2 && h >= 2, "never nothing");
    }

    static void OnWindowThread(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                test();
            }
            catch (Exception e)
            {
                failure = e;
            }
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Test]
    public static void A_real_element_shows_the_card_picture_resizes_and_lets_go() => OnWindowThread(() =>
    {
        TestFfmpeg.Load();
        var image = new Image();
        var area = new Grid();
        area.Children.Add(image);
        var window = OffScreen(area);
        window.Show();
        Pump();
        using var video = GpuVideo.Create(image, area, 16.0 / 9);
        if (video == null)
        {
            window.Close();
            Assert.Skip("no usable graphics card");
        }
        try
        {
            Assert.True(image.Source is D3DImage, "the element shows the shared surface");
            using var grabber = new FrameGrabber(H264, video.Gpu);
            var frame = grabber.GrabOnCard(1, exact: true, null);
            Assert.True(frame != null, "a picture");
            Assert.True(video.Swap(frame!) == null, "nothing shown before");
            Pump();
            Assert.Equal(frame, video.Held, "it is on show");
            double before = image.Width;
            window.Width = 400;
            Pump();
            Assert.True(image.Width < before, "smaller place, fewer pixels");
            var second = grabber.GrabOnCard(2, exact: true, null)!;
            Assert.Equal(frame, video.Swap(second), "the one before comes back");
            frame!.Dispose();
            bool lost = false;
            video.Lost += () => lost = true;
            video.Recipe = _ => (new PictureRecipe("eq=saturation=0"), null);
            video.Redraw();
            Assert.True(!lost, "a look draws");
        }
        finally
        {
            window.Close();
        }
        video.Dispose();
        Assert.True(image.Source == null, "the element is let go");
    });

    [Test]
    public static void A_picture_ready_to_show_waits_for_the_card_or_twelve_ms()
    {
        Assert.True(GpuVideo.ReadyToShow(cardDone: true, msSinceDraw: 0), "the card has finished it: at once");
        Assert.True(!GpuVideo.ReadyToShow(cardDone: false, msSinceDraw: 5), "the card is still drawing: a later frame");
        Assert.True(GpuVideo.ReadyToShow(cardDone: false, msSinceDraw: 12), "a card that never says: after 12 ms, as before");
    }

    /// <summary>The card picture on a real element, laid out off screen; null (and the window closed) without a usable card.</summary>
    static (Window Window, Image Image, GpuVideo? Video) Shown()
    {
        TestFfmpeg.Load();
        var image = new Image();
        var area = new Grid();
        area.Children.Add(image);
        var window = OffScreen(area);
        window.Show();
        Pump();
        var video = GpuVideo.Create(image, area, 16.0 / 9);
        if (video == null)
        {
            window.Close();
            Assert.Skip("no usable graphics card");
        }
        return (window, image, video);
    }

    /// <summary>Frames go by until the picture is with WPF; false if it took over a second.</summary>
    static bool Delivered(GpuVideo video)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (video.Waiting && waited.Elapsed.TotalSeconds < 1)
            Pump(10);
        return !video.Waiting;
    }

    [Test]
    public static void A_waiting_picture_is_shown_on_a_later_frame() => OnWindowThread(() =>
    {
        var (window, image, video) = Shown();
        if (video == null)
            return;
        try
        {
            using var grabber = new FrameGrabber(H264, video.Gpu);
            var frame = grabber.GrabOnCard(1, exact: true, null)!;
            video.Swap(frame);
            Assert.True(Delivered(video), "handed to WPF within a second, nothing waited for");
            Assert.Equal(frame, video.Held, "the frame is on show");
            Assert.True(image.Source is D3DImage, "on the shared surface");
        }
        finally
        {
            window.Close();
            video.Dispose();
        }
    });

    /// <summary>2026-11-11: a new size showed black frames (full screen and back) until its first picture was drawn.</summary>
    [Test]
    public static void A_new_size_keeps_the_last_picture_until_its_own_is_drawn() => OnWindowThread(() =>
    {
        var (window, image, video) = Shown();
        if (video == null)
            return;
        try
        {
            using var grabber = new FrameGrabber(H264, video.Gpu);
            video.Swap(grabber.GrabOnCard(1, exact: true, null)!);
            Assert.True(Delivered(video) && video.AtSize, "the first picture, at its size");
            var shown = (D3DImage)image.Source;
            int before = shown.PixelWidth;
            window.Width = 400;
            window.UpdateLayout();
            // Right after the resize: the last picture, or the new size's already drawn one (a fast card), never an empty surface.
            Assert.True(shown.PixelWidth == before || video.AtSize, $"an undrawn surface on show ({shown.PixelWidth} px)");
            Assert.True(Delivered(video), "the new size's picture reaches WPF");
            Assert.True(video.AtSize && shown.PixelWidth < before, $"then the new size's own ({shown.PixelWidth} px)");
        }
        finally
        {
            window.Close();
            video.Dispose();
        }
    });

    /// <summary>2026-11-09: each picture could hold the window's thread up to 12 ms for the card and 50 ms more for WPF.</summary>
    [Test]
    public static void Redraw_never_holds_the_window_thread() => OnWindowThread(() =>
    {
        var (window, _, video) = Shown();
        if (video == null)
            return;
        try
        {
            using var grabber = new FrameGrabber(H264, video.Gpu);
            video.Swap(grabber.GrabOnCard(1, exact: true, null)!);
            video.Recipe = _ => (new PictureRecipe("eq=saturation=0"), null);
            video.Redraw(); // the look's shader is made once, the first time
            Assert.True(Delivered(video), "the first picture with its look");
            // WPF can take no picture while this thread is busy here: the old hand-over waited up to 50 ms for it, each time.
            var busy = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 20; i++)
                video.Redraw();
            Assert.True(busy.Elapsed.TotalMilliseconds < 40, $"20 redraws while WPF could take none: {busy.Elapsed.TotalMilliseconds:F0} ms");
            Assert.True(Delivered(video), "the last one reaches WPF once frames go by");
            // Frames going by: each picture holds the thread for its few draw calls and the card's fraction of a millisecond
            // (at most 2 ms of it); 10 ms leaves room for a busy PC pausing the thread, far under the old 12 + 50 ms.
            GpuVideo.LongestRedrawMs = 0;
            for (int i = 0; i < 20; i++)
            {
                video.Redraw();
                Assert.True(Delivered(video), $"redraw {i} reached WPF");
            }
            Assert.True(GpuVideo.LongestRedrawMs < 10, $"the longest a picture held the window's thread: {GpuVideo.LongestRedrawMs:F1} ms");
        }
        finally
        {
            window.Close();
            video.Dispose();
        }
    });

    /// <summary>
    /// The editor's own way to the card: a blended item is a layer of the picture the card draws (the canvas leaves it out),
    /// it draws without the card being given up, and with no blended item the recipe has no layer and nothing is kept for one.
    /// </summary>
    [Test]
    public static void A_blended_item_is_a_layer_of_the_cards_picture() => OnWindowThread(() =>
    {
        TestFfmpeg.Load();
        var image = new Image();
        var area = new Grid();
        area.Children.Add(image);
        var window = OffScreen(area);
        window.Show();
        Pump();
        var video = GpuVideo.Create(image, area, 16.0 / 9);
        if (video == null)
        {
            window.Close();
            Assert.Skip("no usable graphics card");
        }
        string dir = TestKit.Folder();
        try
        {
            string red = EditMaskTests.Png(dir, "red.png", 100, 100, System.Windows.Media.Colors.Red);
            var item = new ImageItem(Guid.NewGuid(), 0, 6, red, new Rect(0.25, 0.25, 0.25, 0.5)) { Blend = Blend.Add };
            var vm = new EditorViewModel(EditProject.For(H264, 6).With(item), isPicture: false, EditorMode.Library, aspect: 16 / 9.0, audioStreams: 1);
            var canvas = new EditCanvas(vm);
            bool lost = false;
            video.Lost += () => lost = true;
            using var playback = new EditorPlayback(vm, _ => { }, _ => { }, new EditorUiTests.FakeSession());
            playback.UseVideo(video);
            Assert.True(video.Recipe!(1).Recipe.Layers == null, "until the page says a card draws the preview, the canvas keeps the item");
            vm.CardMixes = true;
            var layers = video.Recipe!(1).Recipe.Layers;
            Assert.True(layers is { Count: 1 } && layers[0].Blend == Blend.Add && canvas.ForCard().Count == 1, "the blended item is a layer of the card's picture");
            var (wide, high) = video.Pixels;
            Assert.Near(0.25 * wide, layers![0].Quad.Width * wide, 5, "drawn for the surface's own pixels: 100x100 fitted in a quarter of its width, with room for its soft edge");

            // A picture on show is drawn with the layer on it, and again when the item is dragged.
            using var grabber = new FrameGrabber(H264, video.Gpu);
            video.Swap(grabber.GrabOnCard(1, exact: true, null)!)?.Dispose();
            Pump(200);
            vm.TellBlendedMoved();
            Pump(200);
            Assert.True(!lost && video.Held != null, "the card draws it and stays");

            vm.Select(vm.Project.Items[0]);
            vm.ItemBlend = Blend.Normal;
            Assert.True(video.Recipe!(1).Recipe.Layers == null && canvas.ForCard().Count == 0, "Normal again: no layer");
            Pump(200);
            Assert.True(!lost, "and the picture draws as it always did");
        }
        finally
        {
            window.Close();
            video.Dispose();
            EditMaskTests.Remove(dir);
        }
    });
}
