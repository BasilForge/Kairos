using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kairos.Engine.Audio;
using Kairos.Engine.Captions;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;
using Kairos.Settings;
using Kairos.Ui.Edit;
using TextEffect = Kairos.Engine.Edit.TextEffect;

namespace Kairos.Tests;

/// <summary>Word-by-word captions: Whisper's word times, the lines made from them, the word lit as it is said, and the export.</summary>
public static class WordCaptionTests
{
    static Size Measure(string text) => new(text.Length * 0.015, 0.08);

    static Caption Said(double start, double end, params (double At, string Word)[] words) =>
        new(start, end, string.Join(' ', words.Select(w => w.Word)))
        {
            Words = [.. words.Select((w, i) => new CaptionWord(w.At, i + 1 < words.Length ? words[i + 1].At : end, w.Word))],
        };

    [Test]
    public static void Words_make_the_lines_and_keep_their_times()
    {
        var words = Enumerable.Range(0, 12).Select(i => (1 + i * 0.5, i % 2 == 0 ? "alpha" : "bravooo")).ToArray();
        var items = Captions.ToItems([Said(1, 7.5, words)], Measure, "#FFFFFF", 0.05, TextEffect.Words, "segoe");
        Assert.True(items.Count == 2, $"two lines ({items.Count})");
        Assert.Equal(1.0, items[0].Start, "the first line at the caption's start");
        int firstCount = TextWords.Ranges(items[0].Text).Count;
        Assert.Near(1 + firstCount * 0.5, items[1].Start, 1e-9, "the next line from its first word");
        Assert.Equal(7.5, items[1].End, "the last at the caption's end");
        foreach (var item in items)
        {
            Assert.Equal(TextWords.Ranges(item.Text).Count, item.WordStarts!.Count, "a time for each word");
            Assert.Equal(0.0, item.WordStarts[0], "its first word starts it");
        }
        Assert.Near(0.5, items[0].WordStarts![1], 1e-9, "the second word half a second in");
    }

    [Test]
    public static void Sound_words_are_left_out_of_word_captions()
    {
        var items = Captions.ToItems([Said(0, 3, (0, "nice"), (0.5, "[Music]"), (1, "shot"), (2, "again"))], Measure, "#FFFFFF", 0.05, TextEffect.Words, "segoe");
        var line = items.Single();
        Assert.Equal("nice shot again", line.Text, "the sound is not a word");
        Assert.Equal("0 1 2", string.Join(" ", line.WordStarts!), "the others keep their times");
    }

    [Test]
    public static void A_word_said_over_and_over_is_kept_three_times()
    {
        var items = Captions.ToItems([Said(0, 3, (0, "go"), (0.5, "go"), (1, "go"), (1.5, "go"), (2, "go"), (2.5, "now"))], Measure, "#FFFFFF", 0.05, TextEffect.Words, "segoe");
        Assert.Equal("go go go now", items.Single().Text, "as a line's own repeats");
        Assert.Equal(4, items.Single().WordStarts!.Count, "times match the words");
    }

    [Test]
    public static void TextWords_light_the_word_said()
    {
        var text = new TextItem(Guid.NewGuid(), 10, 13, "one two three", default, "#FFFFFF", 0.05, TextEffect.Words) { WordStarts = [0, 1, 2] };
        Assert.Equal(0, TextWords.At(text, 9), "before it: the first");
        Assert.Equal(1, TextWords.At(text, 11.5), "between");
        Assert.Equal(2, TextWords.At(text, 20), "after it: the last");
        var windows = TextWords.Windows(text);
        Assert.Equal(3, windows.Count, "one a word");
        Assert.Equal(10.0, windows[0].Start, "from its start");
        Assert.Equal(13.0, windows[^1].End, "to its end");
        Assert.True(windows.Zip(windows.Skip(1)).All(p => Math.Abs(p.First.End - p.Second.Start) < 1e-9), "end to end");
    }

    [Test]
    public static void Changed_words_share_the_time_by_length()
    {
        var text = new TextItem(Guid.NewGuid(), 0, 4, "aa bb", default, "#FFFFFF", 0.05, TextEffect.Words) { WordStarts = [0, 1, 3] };
        Assert.Equal("0 2", string.Join(" ", TextWords.Starts(text)), "three times for two words: even by letters");
    }

    [Test]
    public static void Dragging_a_captions_start_keeps_its_words_in_place()
    {
        var text = new TextItem(Guid.NewGuid(), 1, 5, "one two three", default, "#FFFFFF", 0.05, TextEffect.Words) { WordStarts = [0, 1, 2] };
        var p = EditProject.For("c.mp4", 10).With(text);
        var moved = (TextItem)TimelineMath.WithBarEdge(p, text, start: true, 1.5);
        Assert.Equal(1.5, moved.Start, "its start moved");
        Assert.Equal("0 0.5 1.5", string.Join(" ", moved.WordStarts!), "each word said at the same moment");
    }

    [Test]
    public static void Whisper_tokens_become_words()
    {
        byte[] B(string s) => Encoding.UTF8.GetBytes(s);
        var arabic = Encoding.UTF8.GetBytes(" يلا");
        var words = Transcriber.JoinWords([(B(" Okay"), 10, 40), (B(","), 40, 45), (arabic[..2], 50, 60), (arabic[2..], 60, 80), (B(" go"), 90, 120)]);
        Assert.Equal("Okay,|يلا|go", string.Join("|", words.Select(w => w.Text)), "split letters joined before they are read");
        Assert.Equal((50L, 80L), (words[1].T0, words[1].T1), "a word's time from its first token to its last");
    }

    [Test]
    public static void Whispers_token_data_is_56_bytes() =>
        Assert.Equal(56, Marshal.SizeOf<CrispNative.TokenData>(), "crispasr.h 0.8.55's whisper_token_data");

    [Test]
    public static void A_real_transcription_gives_word_times()
    {
        if (!CaptionModel.Default.IsPresent)
        {
            Assert.Skip("the captions model is not on this PC");
        }
        TestFfmpeg.Load();
        var captions = CaptionRuntimeTests.Listen(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Voice", "chat_v1_1.wav"));
        var words = captions.SelectMany(c => c.Words ?? []).ToList();
        Console.WriteLine($"  words: {string.Join(" ", words.Select(w => $"{w.Text}@{w.Start:F2}"))}");
        Assert.True(words.Count > 3, "words");
        Assert.True(words.All(w => w.Text.Length > 0), "none empty");
        Assert.True(words.Zip(words.Skip(1)).All(p => p.Second.Start >= p.First.Start - 1e-6), "in order");
        Assert.True(captions.All(c => c.Words == null || c.Words.All(w => w.Start >= c.Start - 1e-6 && w.End <= c.End + 1e-6)), "inside their line");
    }

    [Test]
    public static void A_word_caption_lays_one_picture_per_word()
    {
        var text = new TextItem(Guid.NewGuid(), 1, 4, "one two three", new Rect(0.2, 0.8, 0.6, 0.1), "#FFFFFF", 0.05, TextEffect.Words) { WordStarts = [0, 1, 2] };
        var states = TextWords.Windows(text).Select((w, i) => (w.Start, w.End, $@"C:\t\{i}.png", 10, 20)).ToList();
        var g = EditGraph.Build(EditProject.For("c.mp4", 10).With(text), 1920, 1080, 60, 1,
            new Dictionary<Guid, Overlay> { [text.Id] = new(@"C:\t\0.png", 10, 20) { States = states } });
        Assert.Equal(3, g.Video.Split("movie='C\\:/t/").Length - 1, "one picture each");
        Assert.True(g.Video.Contains("enable='between(t,1,2)'") && g.Video.Contains("enable='between(t,2,3)'") && g.Video.Contains("enable='between(t,3,4)'"), g.Video);
    }

    static void Sta(Action work)
    {
        Exception? failed = null;
        var thread = new Thread(() =>
        {
            try
            {
                work();
            }
            catch (Exception e)
            {
                failed = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failed != null)
            throw new InvalidOperationException(failed.ToString());
    }

    [Test]
    public static void The_word_said_is_drawn_in_the_accent()
    {
        Sta(() =>
        {
            var text = new TextItem(Guid.NewGuid(), 0, 3, "WWW WWW", new Rect(0, 0, 1, 1), "#FFD54A", 0.2, TextEffect.Words) { WordStarts = [0, 1.5] };
            var lit = ((SolidColorBrush)ItemRenderer.Lit(text.ColorHex)).Color;
            int Accented(double at, bool left)
            {
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                    ItemRenderer.Draw(dc, text, new Size(400, 200), at);
                var bitmap = new RenderTargetBitmap(400, 200, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(visual);
                var px = new byte[400 * 200 * 4];
                bitmap.CopyPixels(px, 400 * 4, 0);
                int count = 0;
                for (int y = 0; y < 200; y++)
                    for (int x = left ? 0 : 200; x < (left ? 200 : 400); x++)
                    {
                        int i = (y * 400 + x) * 4;
                        if (Math.Abs(px[i + 2] - lit.R) < 12 && Math.Abs(px[i + 1] - lit.G) < 12 && Math.Abs(px[i] - lit.B) < 12)
                            count++;
                    }
                return count;
            }
            int a = Accented(2, left: false), b = Accented(2, left: true);
            Assert.True(a > 100 && b == 0, $"the second word lit, the first not ({a}, {b})");
            Assert.True(Accented(0.5, left: true) > 100 && Accented(0.5, left: false) == 0, "earlier: the first");
            // Arabic reads from the right: its second word is on the left.
            text = text with { Text = "يلا ادفعوا" };
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("ar");
            int right = Accented(2, left: false), leftSide = Accented(2, left: true);
            Assert.True(leftSide > 2 * right && leftSide > 100, $"Arabic: the second word lit, on the left ({leftSide}, {right})");
        });
    }

    [Test]
    public static void Word_captions_export()
    {
        TestFfmpeg.Load();
        string clip = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", "clip-h264.mp4");
        var info = ClipTranscoder.Probe(clip);
        string dir = Path.Combine(Path.GetTempPath(), "kairos-edit-tests", Guid.NewGuid().ToString("N"));
        var p = EditProject.For(clip, info.Duration);
        var pngs = new Dictionary<Guid, Overlay>();
        Sta(() =>
        {
            for (int i = 0; i < 30; i++)
            {
                double start = i * info.Duration / 30;
                var text = new TextItem(Guid.NewGuid(), start, start + info.Duration / 30, "we go left now", new Rect(0.2, 0.8, 0.6, 0.1), "#FFFFFF", 0.05, TextEffect.Words,
                    "segoe", Guid.Empty) { In = i % 3 == 0 ? TextMotion.Fade : TextMotion.None };
                p = p.With(text);
                pngs[text.Id] = ItemRenderer.RenderStates(text, info.Width, info.Height, dir);
            }
        });
        var graph = EditGraph.Build(p, info.Width, info.Height, info.Fps, info.AudioStreams, pngs, TrackLayout.Of(info));
        var plan = Engine.EncoderPresets.Plan(VideoCodec.H264, QualityPreset.High, info.Width, info.Height, (int)Math.Round(info.Fps), 22, 40, nvencAvailable: true);
        string saved = EditExporter.Export(clip, Path.Combine(dir, "words.mp4"), graph, plan, null, default).Path;
        Assert.Near(info.Duration, ClipTranscoder.Probe(saved).Duration, 0.15, "the whole clip, 120 word pictures in it");
    }
}
