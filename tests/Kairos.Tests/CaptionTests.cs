using System.Windows;
using Kairos.Engine.Audio;
using Kairos.Engine.Captions;
using Kairos.Engine.Voice;
using Kairos.Engine.Edit;
using Kairos.Ui;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>Auto captions: lines to text items, the model download, and (when the model is on this PC) real transcriptions.</summary>
public static class CaptionTests
{
    static string Voice(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Voice", name + ".wav");

    /// <summary>Stands in for WPF: the box a line needs, each character 1.5% of the picture wide, 8% high.</summary>
    static Size Measure(string text) => new(text.Length * 0.015, 0.08);

    static IReadOnlyList<TextItem> Items(params Caption[] captions) =>
        Captions.ToItems(captions, Measure, "#FFD54A", 0.05, TextEffect.Box, "almarai");

    /// <summary>The engine in the repository's own folder (git-ignored): the tests do not download it.</summary>
    static readonly string Whisper = CaptionRuntimeTests.EngineFolder() ?? Path.Combine(AppContext.BaseDirectory, "crispasr");

    [Test]
    public static void Captions_become_timed_text_items()
    {
        var items = Items(new Caption(1.0, 2.5, " Hello there "), new Caption(3, 4.25, "مرحبا يا شباب"));
        Assert.Equal(2, items.Count, "items");
        var a = items[0];
        Assert.Equal("Hello there", a.Text, "trimmed text");
        Assert.Near(1.0, a.Start, 1e-9, "start");
        Assert.Near(2.5, a.End, 1e-9, "end");
        Assert.Near(0.5, a.Box.X + a.Box.Width / 2, 1e-9, "centred");
        Assert.True(a.Box.Bottom is > 0.85 and <= 0.95, $"near the bottom ({a.Box.Bottom:F3})");
        Assert.Near(Measure("Hello there").Width, a.Box.Width, 1e-9, "the box the text needs");
        Assert.Near(Measure("Hello there").Height, a.Box.Height, 1e-9, "its height");
        Assert.True(a.Effect == TextEffect.Box && a.Font == "almarai" && a.ColorHex == "#FFD54A" && a.SizeRel == 0.05, "the chosen text style");
        Assert.Equal("مرحبا يا شباب", items[1].Text, "Arabic as spoken");
        Assert.Near(4.25, items[1].End, 1e-9, "second end");
        Assert.True(items[0].Id != items[1].Id, "each its own item");
    }

    [Test]
    public static void Long_lines_are_split()
    {
        const string line = "this is a rather long spoken line that keeps on going"; // 53 characters
        var items = Items(new Caption(10, 16, line));
        Assert.Equal(2, items.Count, "two items");
        Assert.True(items.All(i => i.Text.Length <= Captions.MaxLine), "each fits on one line");
        Assert.Equal(line, items[0].Text + " " + items[1].Text, "every word kept, in order");
        Assert.Near(10, items[0].Start, 1e-9, "first starts with the line");
        Assert.Near(items[0].End, items[1].Start, 1e-9, "second follows the first");
        Assert.Near(16, items[1].End, 1e-9, "second ends with the line");
        double share = items[0].Text.Length / (double)(items[0].Text.Length + items[1].Text.Length);
        Assert.Near(10 + 6 * share, items[0].End, 1e-9, "time follows the share of characters");
    }

    [Test]
    public static void Sounds_that_are_not_speech_are_left_out()
    {
        var items = Items(new Caption(0, 1, "[Music]"), new Caption(1, 2, " (laughs) "), new Caption(2, 3, "  "),
            new Caption(3, 4, "♪ ♪"), new Caption(4, 5, "[BLANK_AUDIO]"), new Caption(5, 6, "GG"));
        Assert.Equal(1, items.Count, "only the spoken line");
        Assert.Equal("GG", items[0].Text, "the spoken line");
    }

    /// <summary>Whisper makes up the credit lines of the subtitle files it learnt from in the quiet; nobody says them.</summary>
    [Test]
    public static void Credit_lines_whisper_makes_up_are_left_out()
    {
        var items = Items(new Caption(0, 1, "ترجمة نانسي قنقر"), new Caption(1, 2, "Subtitles by the Amara.org community"),
            new Caption(2, 3, "Untertitel im Auftrag des ZDF, 2021"), new Caption(3, 4, "Sous-titrage ST' 501"), new Caption(4, 5, "push left"));
        Assert.Equal(1, items.Count, "only the real line");
        Assert.Equal("push left", items[0].Text, "the real line beside them");
    }

    [Test]
    public static void A_word_said_over_and_over_is_kept_three_times()
    {
        Assert.Equal("no no no", Items(new Caption(0, 1, "no no no no no no"))[0].Text, "Whisper's loop");
        Assert.Equal("لا لا لا", Items(new Caption(0, 1, "لا لا لا لا لا"))[0].Text, "in Arabic");
        Assert.Equal("No, no, no, he's there", Items(new Caption(0, 1, "No, no, no, no, he's there"))[0].Text, "with commas, the rest stays");
    }

    [Test]
    public static void Real_lines_are_kept_as_they_are()
    {
        string[] lines = ["no no no", "Thanks for watching", "باقي له طلقة وحدة", "go go go, push", "Nice shot, Sam!"];
        Assert.Equal(string.Join("|", lines), string.Join("|", Items([.. lines.Select((l, i) => new Caption(i * 2, i * 2 + 1, l))]).Select(i => i.Text)), "unchanged");
    }

    [Test]
    public static void A_line_whisper_hears_as_no_speech_is_dropped()
    {
        Assert.True(!Transcriber.Keeps(0.85f), "sure there was no speech: left out");
        Assert.True(Transcriber.Keeps(0.3f), "speech: kept");
    }

    /// <summary>The spoken language is one word in a file: a code, or auto for anything else.</summary>
    [Test]
    public static void The_spoken_language_is_remembered()
    {
        string file = Path.Combine(Folder(), "captions", "language.txt");
        Assert.Equal(CaptionLanguage.Auto, CaptionLanguage.Load(file), "nothing saved yet: detected");
        CaptionLanguage.Save("ar", file);
        Assert.Equal("ar", CaptionLanguage.Load(file), "remembered");
        File.WriteAllText(file, "klingon");
        Assert.Equal(CaptionLanguage.Auto, CaptionLanguage.Load(file), "junk: detected");
        Assert.Equal(string.Join(",", Kairos.App.Text.Languages.Select(l => l.Code.Split('-')[0])), string.Join(",", CaptionLanguage.Codes),
            "Kairos's own languages, in its order");
    }

    /// <summary>--language=&lt;code&gt; may come anywhere and is taken out; the other arguments keep their places.</summary>
    [Test]
    public static void The_captions_helper_takes_the_language()
    {
        var (language, ui, others) = CaptionProcess.Arguments(["--captions", "a.mp4", "--language=ar", "2,3", "out.json", "--ui=pt-BR", "42"]);
        Assert.Equal("ar", language, "the language");
        Assert.Equal("pt-BR", ui, "Kairos's own language");
        Assert.Equal("--captions|a.mp4|2,3|out.json|42", string.Join("|", others), "the rest in order");
        Assert.Equal("en", CaptionProcess.Arguments(["--captions", "a.mp4"]).Ui, "none: English");
        Assert.Equal(CaptionLanguage.Auto, CaptionProcess.Arguments(["--captions", "--language=xx"]).Language, "unknown: detected");
        Assert.Equal(CaptionLanguage.Auto, CaptionProcess.Arguments(["--captions", "a.mp4"]).Language, "none: detected");
    }

    /// <summary>The helper is given stream numbers and names their tracks itself, from the clip.</summary>
    [Test]
    public static void The_captions_helper_names_the_tracks_it_hears()
    {
        string Keys(string[] names, params int[] streams) => string.Join(",", CaptionProcess.Sources(names, streams).Select(s => $"{s.Stream}:{s.Key}"));
        Assert.Equal("1:Game,3:Microphone", Keys(["Mix", "Game", "Discord", "Microphone"], 1, 3), "Kairos's clip");
        Assert.Equal("1:App:TeamSpeak", Keys(["Mix", "TeamSpeak", "Microphone"], 1), "an app's track keeps its name");
        Assert.Equal("0:Mix", Keys([], 0), "a file without names: its mix");
        Assert.Equal("2:Microphone", Keys(["SoundHandler", "SoundHandler", "SoundHandler"], 2), "a clip of Kairos 1.0");
        Assert.Equal("4:Mix", Keys(["Mix", "Game"], 4), "a track the clip does not name is heard all the same");
    }

    /// <summary>
    /// Speech is found from the speech detector's chances (one per 32 ms): short pauses stay inside a line, a click is not
    /// speech, and each part gets a little room before and after.
    /// </summary>
    [Test]
    public static void Speech_is_found_between_silences()
    {
        const double frame = 0.032;
        var chances = new List<float>();
        void Add(int frames, float chance) => chances.AddRange(Enumerable.Repeat(chance, frames));
        Add(100, 0.02f); // 3.2 s quiet
        Add(40, 0.9f);   // 1.28 s talking
        Add(10, 0.1f);   // a 0.32 s breath
        Add(30, 0.9f);   // talking on
        Add(150, 0.05f); // 4.8 s quiet
        Add(3, 0.95f);   // a 0.1 s click
        Add(150, 0.05f);
        Add(60, 0.8f);   // 1.92 s talking
        Add(20, 0.0f);
        var parts = SpeechRegions.From(chances, frame);
        Assert.Equal(2, parts.Count, "two spoken parts (the breath joins, the click is not speech)");
        Assert.Near(100 * frame - SpeechRegions.Before, parts[0].Start, 1e-6, "starts just before the talking");
        Assert.Near(180 * frame + SpeechRegions.After, parts[0].End, 1e-6, "ends just after it");
        Assert.Near((100 + 80 + 150 + 3 + 150) * frame - SpeechRegions.Before, parts[1].Start, 1e-6, "the second part");
    }

    /// <summary>Somebody talking on and on is cut where the talking is weakest, not through a word at the limit.</summary>
    [Test]
    public static void Long_talking_is_cut_at_its_weakest_moment()
    {
        const double frame = 0.032;
        var chances = Enumerable.Repeat(0.95f, (int)(40 / frame)).ToList(); // 40 s without a pause
        int weak = (int)(21 / frame);
        chances[weak] = 0.55f; // a breath: still speech to the detector
        var parts = SpeechRegions.From(chances, frame);
        Assert.Equal(2, parts.Count, "two parts");
        Assert.Near(weak * frame, parts[0].End, frame + 1e-6, "the first ends at the breath");
        Assert.Near(parts[0].End, parts[1].Start, 1e-9, "the second starts there: nothing heard twice, nothing skipped");
        Assert.True(parts.All(p => p.End - p.Start <= 25), "none longer than a model hears in one go");
        Assert.Equal(2, SpeechPieces.From(parts).Count, "and they stay two pieces");
    }

    /// <summary>Finding the speech moves the progress on (it sat at 10% while a long recording was searched).</summary>
    [Test]
    public static void Finding_the_speech_moves_the_progress()
    {
        var seen = new List<double>();
        SpeechRegions.Find(new float[TrackAudio.Rate * 30], CancellationToken.None, new InlineProgress(seen.Add));
        Assert.True(seen.Count >= 10, $"many steps ({seen.Count})");
        Assert.True(seen.Zip(seen.Skip(1)).All(p => p.Second >= p.First), "never backwards");
        Assert.True(seen[0] < 0.2 && seen[^1] > 0.95, $"from the start to the end ({seen[0]:0.00} .. {seen[^1]:0.00})");
    }

    /// <summary>Finding the speech loads only the speech detector, not Smart Save's other two models.</summary>
    [Test]
    public static void Finding_the_speech_needs_only_the_speech_detector()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kairos-tests", "vad-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.Copy(Path.Combine(SpeechModels.DefaultDirectory, "silero_vad.onnx"), Path.Combine(dir, "silero_vad.onnx"));
            var parts = SpeechRegions.Find(new float[TrackAudio.Rate * 5], CancellationToken.None, null, dir);
            Assert.Equal(0, parts.Count, "silence has no speech, with the detector alone in the folder");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Whisper's line limit counts bytes: an Arabic letter takes two, so the limit leaves Arabic lines room.</summary>
    [Test]
    public static void Arabic_lines_get_as_many_letters_as_english()
    {
        Assert.True(Transcriber.LineBytes >= 2 * Captions.MaxLine, $"{Transcriber.LineBytes} bytes for {Captions.MaxLine} letters");
    }

    [Test]
    public static void A_repeated_line_is_shown_once()
    {
        var items = Items(new Caption(1, 2, "push left"), new Caption(2, 3, "Push left."), new Caption(3, 4, "he is one shot"),
            new Caption(9, 10, "push left"));
        Assert.Equal("push left|he is one shot|push left", string.Join("|", items.Select(i => i.Text)), "the repeat right after is dropped");
        Assert.Near(3, items[0].End, 1e-9, "the line stays up while it is repeated");
    }

    /// <summary>
    /// Silence before, between and after two sentences: no lines in the silence (Whisper writes things it never heard
    /// into long quiet parts) and each line starts when its sentence does, not earlier.
    /// </summary>
    [Test]
    public static void Captions_start_when_the_speaking_starts()
    {
        if (!CaptionModel.Default.IsPresent)
        {
            Assert.Skip("the captions model is not on this PC");
        }
        TestFfmpeg.Load();
        var first = WavFile.Read(Voice("chat_v1_1"));
        var second = WavFile.Read(Voice("chat_v1_2"));
        float[] Quiet(double seconds) => new float[(int)(seconds * 16000)];
        var audio = Quiet(4).Concat(first).Concat(Quiet(5)).Concat(second).Concat(Quiet(3)).ToArray();
        string clip = Path.Combine(Folder(), "talk.wav");
        WavFile.Write(clip, audio);
        double firstStarts = 4, secondStarts = 4 + first.Length / 16000.0 + 5;
        var captions = CaptionRuntimeTests.Listen(clip);
        foreach (var c in captions)
            Console.WriteLine($"  {c.Start:F2}-{c.End:F2} {c.Text}");
        Assert.True(captions.Count >= 2, "both sentences");
        Assert.True(captions[0].Start >= firstStarts - 0.5, $"the first line waits for the talking ({captions[0].Start:F2} s)");
        Assert.True(captions.Any(c => c.Start >= secondStarts - 0.5), "a line for the second sentence");
        Assert.True(captions.All(c => c.Start >= secondStarts - 0.5 || c.End <= secondStarts - 4), "nothing in the silence between");
    }

    [Test]
    public static void The_model_is_not_downloaded_without_consent()
    {
        string folder = Path.Combine(Folder(), "models");
        var model = new CaptionModel(folder);
        bool refused = false;
        try
        {
            model.Download(consent: false, null, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (InvalidOperationException)
        {
            refused = true;
        }
        Assert.True(refused, "refused without consent");
        Assert.True(!Directory.Exists(folder) || !Directory.EnumerateFileSystemEntries(folder).Any(), "nothing written");
        Assert.True(!model.IsPresent, "not present");
    }

    [Test]
    public static void A_partial_model_is_not_present_and_removing_deletes_it()
    {
        string folder = Folder();
        var model = new CaptionModel(folder);
        File.WriteAllBytes(model.Path, new byte[1024]);
        Assert.True(!model.IsPresent, "a file of the wrong size is not the model");
        model.Remove();
        Assert.True(!File.Exists(model.Path), "removed");
        model.Remove(); // nothing there: no error
    }

    /// <summary>
    /// An interrupted download (the window closed) leaves its part: the next start keeps a fresh one to carry on from, and
    /// clears the parts older versions named anew each time and a part left for two weeks; Remove clears them all.
    /// </summary>
    [Test]
    public static void Unfinished_downloads_are_cleared()
    {
        string folder = Folder();
        var model = new CaptionModel(folder);
        string old = model.Path + "." + Guid.NewGuid().ToString("N") + ".part";
        File.WriteAllBytes(old, new byte[1024]);
        File.WriteAllBytes(model.PartPath, new byte[1024]);
        string other = Path.Combine(folder, "notes.txt");
        File.WriteAllText(other, "mine");
        model.RemoveParts();
        Assert.True(!File.Exists(old), "an older version's part is gone");
        Assert.True(File.Exists(model.PartPath), "a fresh part stays to carry on from");
        Assert.True(File.Exists(other), "other files stay");
        File.SetLastWriteTimeUtc(model.PartPath, DateTime.UtcNow.AddDays(-15));
        model.RemoveParts();
        Assert.True(!File.Exists(model.PartPath), "a part left for two weeks is gone");
        File.WriteAllBytes(old, new byte[1024]);
        File.WriteAllBytes(model.PartPath, new byte[1024]);
        model.Remove();
        Assert.True(!File.Exists(old) && !File.Exists(model.PartPath), "Remove clears them all");
    }

    /// <summary>A made-up 3 MB file and its fingerprint (no internet: a local file or a server on this PC).</summary>
    static (byte[] Bytes, string Sha) Sample()
    {
        var bytes = new byte[3 << 20];
        new Random(7).NextBytes(bytes);
        return (bytes, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
    }

    /// <summary>A download cut short keeps its part, and the next try carries on from it instead of fetching it all again.</summary>
    [Test]
    public static void An_interrupted_model_download_carries_on()
    {
        var (bytes, sha) = Sample();
        string folder = Folder(), cut = Path.Combine(folder, "cut.bin"), source = Path.Combine(folder, "model.bin"),
            part = Path.Combine(folder, "model.bin.part");
        File.WriteAllBytes(cut, bytes[..(1 << 20)]);
        File.WriteAllBytes(source, bytes);
        bool failed = false;
        try
        {
            VerifiedDownload.To(part, cut, bytes.Length, sha, "test", null, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (IOException)
        {
            failed = true;
        }
        Assert.True(failed && new FileInfo(part).Length == 1 << 20, "cut short: its first megabyte kept");
        var seen = new List<double>();
        VerifiedDownload.To(part, source, bytes.Length, sha, "test", new InlineProgress(seen.Add), CancellationToken.None).GetAwaiter().GetResult();
        Assert.True(File.ReadAllBytes(part).AsSpan().SequenceEqual(bytes), "the whole file");
        Assert.True(seen.Count > 0 && seen[0] >= 0.33, $"carried on from a third ({(seen.Count > 0 ? seen[0] : -1):0.00})");
    }

    /// <summary>
    /// A one-file web server on this PC (a TcpListener: no administrator) for one request: it answers a range, or, told not
    /// to, sends the whole file again. It notes the range it was asked for.
    /// </summary>
    sealed class FileServer : IDisposable
    {
        readonly System.Net.Sockets.TcpListener _listener = new(System.Net.IPAddress.Loopback, 0);
        readonly byte[] _file;
        readonly bool _ranges;
        public string? Asked;

        public FileServer(byte[] file, bool ranges)
        {
            (_file, _ranges) = (file, ranges);
            _listener.Start();
            _ = Serve();
        }

        public string Url => $"http://127.0.0.1:{((System.Net.IPEndPoint)_listener.LocalEndpoint).Port}/model.bin";

        async Task Serve()
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync();
                var stream = client.GetStream();
                var head = new System.Text.StringBuilder();
                var one = new byte[1];
                while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal) && await stream.ReadAsync(one) > 0)
                    head.Append((char)one[0]);
                Asked = head.ToString().Split("\r\n").FirstOrDefault(l => l.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))?[6..].Trim();
                long from = _ranges ? Kairos.Engine.Share.PhoneServer.ParseRange(Asked, _file.Length)?.From ?? 0 : 0;
                string range = from > 0 ? $"Content-Range: bytes {from}-{_file.Length - 1}/{_file.Length}\r\n" : "";
                await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 {(from > 0 ? "206 Partial Content" : "200 OK")}\r\n{range}Content-Length: {_file.Length - from}\r\nConnection: close\r\n\r\n"));
                await stream.WriteAsync(_file.AsMemory((int)from));
            }
            catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
            {
            }
        }

        public void Dispose() => _listener.Stop();
    }

    /// <summary>Carrying on over the internet asks only for the rest: a range from where the part ends.</summary>
    [Test]
    public static void The_rest_is_asked_for_with_a_range()
    {
        var (bytes, sha) = Sample();
        string part = Path.Combine(Folder(), "model.bin.part");
        File.WriteAllBytes(part, bytes[..(1 << 20)]);
        using var server = new FileServer(bytes, ranges: true);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        double first = -1;
        VerifiedDownload.To(part, server.Url, bytes.Length, sha, "test", new InlineProgress(v => first = first < 0 ? v : first), stop.Token)
            .GetAwaiter().GetResult();
        Assert.Equal($"bytes={1 << 20}-", server.Asked, "the rest asked for");
        Assert.True(first >= 0.33, $"carried on ({first:0.00})");
        Assert.True(File.ReadAllBytes(part).AsSpan().SequenceEqual(bytes), "the whole file");
    }

    /// <summary>A server that cannot carry on sends the whole file again: the part is written over from the start.</summary>
    [Test]
    public static void A_server_sending_the_whole_file_again_starts_the_part_over()
    {
        var (bytes, sha) = Sample();
        string part = Path.Combine(Folder(), "model.bin.part");
        File.WriteAllBytes(part, bytes[..(1 << 20)]);
        using var server = new FileServer(bytes, ranges: false);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        VerifiedDownload.To(part, server.Url, bytes.Length, sha, "test", null, stop.Token).GetAwaiter().GetResult();
        Assert.Equal($"bytes={1 << 20}-", server.Asked, "the rest was asked for");
        Assert.True(File.ReadAllBytes(part).AsSpan().SequenceEqual(bytes), "the whole file, once");
    }

    /// <summary>A part that is not the start of the file is deleted with the damaged download: the next try starts afresh.</summary>
    [Test]
    public static void A_damaged_part_is_dropped()
    {
        var (bytes, sha) = Sample();
        string folder = Folder(), source = Path.Combine(folder, "model.bin"), part = Path.Combine(folder, "model.bin.part");
        File.WriteAllBytes(source, bytes);
        File.WriteAllBytes(part, new byte[1 << 20]); // zeros, not the file's first megabyte
        bool refused = false;
        try
        {
            VerifiedDownload.To(part, source, bytes.Length, sha, "test", null, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (IOException)
        {
            refused = true;
        }
        Assert.True(refused && !File.Exists(part), "refused, and no part left");
        VerifiedDownload.To(part, source, bytes.Length, sha, "test", null, CancellationToken.None).GetAwaiter().GetResult();
        Assert.True(File.ReadAllBytes(part).AsSpan().SequenceEqual(bytes), "the next try starts again and works");
    }

    /// <summary>The model comes from one fixed revision of its repository, never from whatever its main branch holds now.</summary>
    [Test]
    public static void The_captions_model_comes_from_one_fixed_revision()
    {
        string url = CaptionModel.Source.ToString();
        Assert.True(System.Text.RegularExpressions.Regex.IsMatch(url, "/resolve/[0-9a-f]{40}/") && !url.Contains("/resolve/main/"), url);
        Assert.True(url.EndsWith("/" + CaptionModel.FileName, StringComparison.Ordinal), "the model's file");
    }

    /// <summary>A whole track is read into one copy of its sound: never a list and then a copy of it (an hour's sound: 230 MB, not 460).</summary>
    [Test]
    public static void A_whole_track_is_read_into_one_copy()
    {
        TestFfmpeg.Load();
        TrackAudio.Read(Voice("chat_v1_1"), 0, null, CancellationToken.None); // FFmpeg's own first-use work
        long before = GC.GetAllocatedBytesForCurrentThread();
        var sound = TrackAudio.Read(Voice("chat_v1_1"), 0, null, CancellationToken.None);
        long made = GC.GetAllocatedBytesForCurrentThread() - before, bytes = sound.Samples.Length * 4L;
        Assert.True(made < bytes * 3 / 2, $"{made:N0} bytes made for {bytes:N0} of sound");
    }

    [Test]
    public static void A_sound_track_becomes_16_khz_mono()
    {
        TestFfmpeg.Load();
        var wav = WavFile.Read(Voice("chat_v1_1"));
        var sound = TrackAudio.Read(Voice("chat_v1_1"), 0, null, CancellationToken.None);
        Assert.Near(wav.Length, sound.Samples.Length, 16, "same length");
        Assert.Near(0, sound.Start, 1e-6, "starts with the clip");
        int n = Math.Min(wav.Length, sound.Samples.Length);
        Assert.True(Enumerable.Range(0, n).All(i => Math.Abs(wav[i] - sound.Samples[i]) < 2e-3f), "same samples");
    }

    [Test]
    public static void Parts_of_a_track_are_read_alone()
    {
        TestFfmpeg.Load();
        var whole = TrackAudio.Read(Voice("chat_v1_1"), 0, null, CancellationToken.None).Samples;
        (double Start, double End)[] windows = [(0.5, 1.25), (1.0, 1.5), (2.0, 2.1)];
        Assert.True(whole.Length > 2.2 * TrackAudio.Rate, "the fixture is long enough");
        var parts = TrackAudio.ReadPieces(Voice("chat_v1_1"), 0, windows, TrackAudio.Rate, CancellationToken.None);
        Assert.Equal(3, parts.Count, "one sound a window, also when two overlap");
        for (int w = 0; w < 3; w++)
        {
            int first = (int)Math.Round(windows[w].Start * TrackAudio.Rate), count = (int)Math.Round(windows[w].End * TrackAudio.Rate) - first;
            Assert.Equal(count, parts[w].Length, $"window {w}: its length");
            Assert.True(Enumerable.Range(0, count).All(i => Math.Abs(whole[first + i] - parts[w][i]) < 1e-6f), $"window {w}: the same samples as the whole read");
        }
    }

    [Test]
    public static void A_real_transcription_finds_words()
    {
        if (!CaptionModel.Default.IsPresent)
        {
            Assert.Skip("the captions model is not on this PC");
        }
        TestFfmpeg.Load();
        double seconds = WavFile.Read(Voice("chat_v1_1")).Length / 16000.0;
        double reached = 0;
        var captions = CaptionRuntimeTests.Listen(Voice("chat_v1_1"), new InlineProgress(v => reached = v));
        string text = string.Join(" ", captions.Select(c => c.Text));
        Console.WriteLine($"  heard: {text}");
        Assert.True(captions.Count > 0, "lines");
        Assert.True(text.Count(char.IsLetter) >= 10, "words");
        Assert.True(captions.All(c => c.Start >= 0 && c.End > c.Start && c.End <= seconds + 0.5), "times within the clip");
        Assert.Near(1, reached, 1e-9, "progress reached the end");
    }

    [Test]
    public static void Captions_run_in_their_own_process()
    {
        if (!CaptionModel.Default.IsPresent)
        {
            Assert.Skip("the captions model is not on this PC");
        }
        string ffmpeg = TestFfmpeg.Folder ?? throw new InvalidOperationException("FFmpeg 8 DLLs from OBS not found");
        double reached = 0;
        var captions = CaptionProcess.Run(Path.Combine(AppContext.BaseDirectory, "Kairos.exe"), Voice("chat_v1_1"), [0],
            new InlineProgress(v => reached = v), CancellationToken.None, ffmpeg, Whisper).GetAwaiter().GetResult();
        Assert.True(captions.Count > 0 && captions.Any(c => c.Text.Any(char.IsLetter)), "lines came back");
        Assert.Near(1, reached, 1e-9, "progress came back");
    }

    [Test]
    public static void A_cancelled_caption_process_stops()
    {
        if (!CaptionModel.Default.IsPresent)
        {
            Assert.Skip("the captions model is not on this PC");
        }
        string ffmpeg = TestFfmpeg.Folder ?? throw new InvalidOperationException("FFmpeg 8 DLLs from OBS not found");
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        bool cancelled = false;
        try
        {
            CaptionProcess.Run(Path.Combine(AppContext.BaseDirectory, "Kairos.exe"), Voice("chat_v1_1"), [0], null, cts.Token, ffmpeg, Whisper)
                .GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        Assert.True(cancelled, "cancelled");
        Assert.True(watch.Elapsed.TotalSeconds < 3, $"stopped quickly ({watch.Elapsed.TotalSeconds:F1}s)");
    }

    // ---------------------------------------------------------------- the editor's Auto captions button

    /// <summary>Stands in for Whisper and the download (no model, no process).</summary>
    sealed class FakeMaker(bool present, params Caption[] lines) : ICaptionMaker
    {
        public bool Here { get; private set; } = present;
        /// <summary>The Arabic model is here too (false: Arabic asks for its download).</summary>
        public bool ArabicHere = true;
        public bool Ready(string language) => Here && (ArabicHere || language != "ar");
        public long DownloadBytes(string language) => (Here ? 0 : CaptionModel.Bytes + CaptionRuntime.Bytes) + (ArabicHere || language != "ar" ? 0 : CaptionModelFile.Arabic.Bytes);
        public int Downloads, Listens;
        public string Streams = "", Language = "";
        public Exception? Fails, DownloadFails;

        public Task Download(string language, IProgress<double> progress, CancellationToken ct)
        {
            Downloads++;
            if (DownloadFails != null)
                return Task.FromException(DownloadFails);
            Here = ArabicHere = true;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<Caption>> Listen(string clip, IReadOnlyList<int> streams, string language, IProgress<double> progress, CancellationToken ct)
        {
            Listens++;
            Streams = string.Join(",", streams);
            Language = language;
            return Fails != null ? Task.FromException<IReadOnlyList<Caption>>(Fails) : Task.FromResult<IReadOnlyList<Caption>>(lines);
        }
    }

    static EditorViewModel Editor(ICaptionMaker maker, int audioStreams = 3, bool picture = false) =>
        new(EditProject.For(picture ? @"C:\Clips\b.png" : @"C:\Clips\a.mp4", picture ? 0 : 30), picture, EditorMode.Library,
            aspect: 16 / 9.0, audioStreams, maker);

    /// <summary>Captions pressed, then Start on the explainer every press shows.</summary>
    static void Press(EditorViewModel vm)
    {
        vm.CaptionsCommand.Execute(null);
        Assert.True(vm.ShowingIntro, "every press explains first");
        vm.IntroStartCommand.Execute(null);
    }

    /// <summary>Arabic has its own model: choosing it in the explainer turns the button into the download question, with its size.</summary>
    [Test]
    public static void The_download_question_follows_the_language()
    {
        Kairos.App.Text.Language = "en";
        var maker = new FakeMaker(present: true) { ArabicHere = false };
        var vm = Editor(maker);
        try
        {
            vm.CaptionLanguage = "en";
            vm.CaptionsCommand.Execute(null);
            Assert.True(!vm.NeedsDownload, "English: all here, the button starts");
            var raised = new List<string?>();
            vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            vm.CaptionLanguage = "ar";
            Assert.True(vm.NeedsDownload, "Arabic: its model is asked for");
            Assert.True(raised.Contains(nameof(vm.IntroButton)) && raised.Contains(nameof(vm.DownloadQuestion)) && raised.Contains(nameof(vm.NeedsDownload)),
                "the explainer follows at once");
            Assert.True(vm.DownloadQuestion.Contains("2311 MB"), vm.DownloadQuestion);
            vm.IntroStartCommand.Execute(null);
            vm.CaptionsTask.GetAwaiter().GetResult();
            Assert.Equal(1, maker.Downloads, "downloaded after the yes");
            Assert.Equal("ar", maker.Language, "then heard in Arabic");
        }
        finally
        {
            vm.CaptionLanguage = CaptionLanguage.Auto;
        }
    }

    [Test]
    public static void Auto_captions_ask_before_downloading_the_model()
    {
        Kairos.App.Text.Language = "en";
        var maker = new FakeMaker(present: false, new Caption(1, 2, "nice shot"));
        var vm = Editor(maker);
        vm.CaptionsCommand.Execute(null);
        Assert.True(vm.ShowingIntro, "asks first");
        Assert.True(vm.DownloadQuestion.Contains("568 MB"), vm.DownloadQuestion); // the engine (21 MB) and the model (547 MB), asked once
        Assert.Equal(0, maker.Downloads, "nothing downloaded yet");
        Assert.Equal(0, maker.Listens, "nothing heard yet");
        vm.IntroStartCommand.Execute(null);
        Assert.True(!vm.ShowingIntro, "answered");
        Assert.Equal(1, maker.Downloads, "downloaded once agreed");
        Assert.Equal(1, maker.Listens, "then listened");
        Assert.Equal(1, vm.Project.Items.OfType<TextItem>().Count(), "the line is a text item");
    }

    [Test]
    public static void Every_press_explains_first_and_once_made_asks_to_make_them_again()
    {
        Kairos.App.Text.Language = "en";
        var maker = new FakeMaker(present: true, new Caption(1, 2, "nice shot"));
        var vm = Editor(maker);
        vm.CaptionsCommand.Execute(null);
        Assert.True(vm.ShowingIntro && !vm.NeedsDownload, "explains first, with nothing to download");
        Assert.Equal("Start", vm.IntroButton, "the button starts");
        Assert.Equal(0, maker.Listens, "nothing heard yet");
        vm.NotNowCommand.Execute(null);
        vm.CaptionsCommand.Execute(null);
        Assert.True(vm.ShowingIntro, "every press, nothing remembered");
        vm.IntroStartCommand.Execute(null);
        Assert.Equal(1, maker.Listens, "then listened");
        vm.DismissCaptionsNote();
        vm.CaptionsCommand.Execute(null);
        Assert.True(vm.ShowingIntro && !vm.AsksToStart && !vm.AskingRecaption, "made already: the panel with their tracks, and no start button");
        vm.MakeAgainCommand.Execute(null);
        Assert.True(vm.AskingRecaption && !vm.ShowingIntro, "making them again is asked first");
        vm.RecaptionCommand.Execute(null);
        Assert.True(!vm.ShowingIntro && maker.Listens == 2, "made again at once, no second question");
    }

    [Test]
    public static void Making_them_again_without_the_model_asks_for_the_download()
    {
        var maker = new FakeMaker(present: false);
        var vm = Editor(maker);
        var caption = new TextItem(Guid.NewGuid(), 1, 2, "gg", new Rect(0.1, 0.8, 0.3, 0.08), "#FFFFFF", 0.06, TextEffect.Box, Group: Guid.NewGuid());
        vm.Apply(vm.Project.With(caption));
        vm.CaptionsCommand.Execute(null);
        vm.MakeAgainCommand.Execute(null);
        vm.RecaptionCommand.Execute(null);
        Assert.True(vm.ShowingIntro && vm.NeedsDownload && vm.AsksToStart && maker.Downloads == 0, "the download is asked for, not started");
    }

    [Test]
    public static void Not_now_downloads_nothing()
    {
        var maker = new FakeMaker(present: false);
        var vm = Editor(maker);
        vm.CaptionsCommand.Execute(null);
        vm.NotNowCommand.Execute(null);
        Assert.True(!vm.ShowingIntro && !vm.CaptionsBusy, "back to editing");
        Assert.Equal(0, maker.Downloads, "no download");
        Assert.Equal(0, maker.Listens, "nothing heard");
        Assert.True(vm.Project.IsUnchanged, "no change");
    }

    [Test]
    public static void Captions_are_added_as_one_step_to_undo()
    {
        Kairos.App.Text.Language = "en";
        var maker = new FakeMaker(present: true, new Caption(1, 2, "push left"), new Caption(3, 4, "he is one shot"));
        var vm = Editor(maker);
        vm.TextColor = "#FFD54A";
        vm.TextFont = "lalezar";
        Press(vm);
        Assert.Equal("1,2", maker.Streams, "Kairos's clip: the system sound (other players) and the mic");
        var items = vm.Project.Items.OfType<TextItem>().OrderBy(i => i.Start).ToList();
        Assert.Equal("push left|he is one shot", string.Join("|", items.Select(i => i.Text)), "the lines");
        Assert.True(items.All(i => i.ColorHex == "#FFD54A" && i.Font == "lalezar"), "in the text tool's colour and font");
        Assert.Near(3, items[1].Start, 1e-9, "at their time");
        Assert.True(vm.CaptionsStatus.Contains('2'), vm.CaptionsStatus);
        vm.UndoCommand.Execute(null);
        Assert.True(vm.Project.IsUnchanged, "one undo takes them all away");
    }

    /// <summary>New captions open on their words, not on the Text tab last used for a typed text.</summary>
    [Test]
    public static void New_captions_open_on_their_words()
    {
        Kairos.App.Text.Language = "en";
        var vm = Editor(new FakeMaker(present: true, new Caption(1, 2, "push left")));
        var typed = new TextItem(Guid.NewGuid(), 5, 7, "GG", new Rect(0.4, 0.4, 0.2, 0.1), "#FFFFFF", 0.06, TextEffect.Box);
        vm.Apply(vm.Project.With(typed));
        vm.Select(typed);
        vm.Tab = InspectorTab.Place;
        Press(vm);
        Assert.True(vm.SelectedItems is [TextItem { Group: not null }] && vm.Tab == InspectorTab.Words, "the captions chosen, on their words");
    }

    /// <summary>
    /// After auto captions every line is chosen: one change restyles them all (font, colour, size, style) as one step to
    /// undo, the boxes growing with their text; one line chosen alone changes alone.
    /// </summary>
    [Test]
    public static void Captions_come_chosen_so_one_change_restyles_them_all()
    {
        Kairos.App.Text.Language = "en";
        var maker = new FakeMaker(present: true, new Caption(1, 2, "push left"), new Caption(3, 4, "he is one shot"), new Caption(5, 6, "nice"));
        var vm = Editor(maker);
        Press(vm);
        List<TextItem> Lines() => [.. vm.Project.Items.OfType<TextItem>().OrderBy(i => i.Start)];
        var before = Lines();
        Assert.True(before.Count == 3 && before.All(i => i.Group != null), "three captions");
        Assert.True(vm.SelectedItems.Count == 3 && vm.PageTitle == "Captions" && vm.PageNote == "3 selected", "all chosen");
        Assert.Near(vm.Project.ToOutput(1), vm.PlayheadOutput, 1e-6, "the first line on screen");

        vm.TextColor = "#3DDC84";
        vm.Fonts.Single(f => f.Key == "lalezar").IsSelected = true;
        vm.TextSize = 0.09;
        vm.TextEffect = TextEffect.Outline;
        var after = Lines();
        Assert.True(after.All(i => i.ColorHex == "#3DDC84" && i.Font == "lalezar" && i.SizeRel == 0.09 && i.Effect == TextEffect.Outline),
            "every line restyled");
        Assert.True(after.Zip(before).All(p => p.First.Box.Width > p.Second.Box.Width && p.First.Text == p.Second.Text), "bigger boxes, same words");
        Assert.True(after.Zip(before).All(p => Math.Abs(p.First.Box.Bottom - p.Second.Box.Bottom) < 1e-9), "still standing on the same line");

        vm.Select(Lines()[1]);
        vm.TextColor = "#FF5A5A";
        Assert.Equal(1, Lines().Count(i => i.ColorHex == "#FF5A5A"), "one chosen: only that line");
    }

    /// <summary>Restyling all, only what changed applies: a new font keeps each line's own colour; undo shows the old one.</summary>
    [Test]
    public static void Restyling_many_changes_only_what_was_changed()
    {
        Kairos.App.Text.Language = "en";
        var vm = Editor(new FakeMaker(present: true, new Caption(1, 2, "push left"), new Caption(3, 4, "GG")));
        Press(vm);
        List<TextItem> Lines() => [.. vm.Project.Items.OfType<TextItem>().OrderBy(i => i.Start)];
        vm.Select(Lines()[1]);
        vm.TextColor = "#FF5A5A";
        vm.SelectRow(TimelineRow.Text);
        vm.Fonts.Single(f => f.Key == "lalezar").IsSelected = true;
        Assert.True(Lines().All(l => l.Font == "lalezar"), "every line takes the font");
        Assert.Equal("#FF5A5A", Lines()[1].ColorHex, "the red line stays red");
        vm.UndoCommand.Execute(null);
        Assert.Equal(TextFonts.DefaultFor("en"), vm.TextFont, "the settings show the font as it is after the undo");
        vm.TextColor = "#3DDC84";
        Assert.True(Lines().All(l => l.Font == TextFonts.DefaultFor("en") && l.ColorHex == "#3DDC84"), "the undone font does not come back");
    }

    /// <summary>Captions and texts you typed are all texts: one row, and its name chooses every one of them.</summary>
    [Test]
    public static void The_text_row_holds_captions_and_typed_texts_alike()
    {
        Kairos.App.Text.Language = "en";
        var vm = Editor(new FakeMaker(present: true));
        TextItem Made(string words, double y, Guid? group = null) =>
            new(Guid.NewGuid(), 1, 3, words, new Rect(0.1, y, 0.3, 0.08), "#FFFFFF", 0.06, TextEffect.Box, "segoe", group);
        var group = Guid.NewGuid();
        TextItem title = Made("Title", 0.1), line1 = Made("push left", 0.8, group), line2 = Made("nice", 0.8, group);
        vm.Apply(vm.Project.With(title).With(line1).With(line2));
        Assert.True(vm.Project.Items.All(i => EditorViewModel.RowOf(i) == TimelineRow.Text), "one row for all texts, captions and typed alike");
        vm.SelectRow(TimelineRow.Text);
        Assert.True(vm.SelectedItems.Count == 3 && vm.PageTitle == "Texts", "all three chosen");
        vm.Fonts.Single(f => f.Key == "rakkas").IsSelected = true;
        Assert.True(vm.Project.Items.OfType<TextItem>().All(t => t.Font == "rakkas"), "every text restyled");
        vm.Select(line1);
        Assert.Equal("", vm.PageHint, "one chosen: no hint (each layer is one text now; no control chooses every text at once)");
    }

    /// <summary>
    /// Captions made again are asked about first (a press by mistake must not throw edits away), and the new lines take
    /// the old ones' place instead of piling up; texts typed by hand stay.
    /// </summary>
    [Test]
    public static void Captions_again_asks_first_and_replaces_the_old_ones()
    {
        Kairos.App.Text.Language = "en";
        var maker = new FakeMaker(present: true, new Caption(1, 2, "push left"), new Caption(3, 4, "GG"));
        var vm = Editor(maker);
        var typed = new TextItem(Guid.NewGuid(), 5, 8, "Title", new Rect(0.1, 0.1, 0.3, 0.08), "#FFFFFF", 0.06, TextEffect.Box);
        vm.Apply(vm.Project.With(typed));
        Press(vm);
        Assert.True(!vm.AskingRecaption && maker.Listens == 1, "the first time: no question");
        vm.DismissCaptionsNote();
        vm.CaptionsCommand.Execute(null);
        vm.MakeAgainCommand.Execute(null);
        Assert.True(vm.AskingRecaption && maker.Listens == 1, "again: asked first, nothing heard yet");
        vm.KeepCaptionsCommand.Execute(null);
        Assert.True(!vm.AskingRecaption && maker.Listens == 1 && vm.Project.Items.Count == 3, "kept: nothing changed");
        vm.CaptionsCommand.Execute(null);
        vm.MakeAgainCommand.Execute(null);
        vm.RecaptionCommand.Execute(null);
        Assert.True(!vm.ShowingIntro, "no second question");
        Assert.Equal(2, maker.Listens, "made again when agreed");
        Assert.Equal(2, vm.Project.Items.OfType<TextItem>().Count(t => t.Group != null), "the new captions in the old ones' place, not four");
        Assert.True(vm.Project.Items.Any(i => i.Id == typed.Id), "the typed text stays");
        vm.UndoCommand.Execute(null);
        Assert.Equal(2, vm.Project.Items.OfType<TextItem>().Count(t => t.Group != null), "one undo brings the old captions back");
    }

    /// <summary>The Captions button shows how it went for a moment, then comes back.</summary>
    [Test]
    public static void The_captions_button_tells_how_it_went_then_comes_back()
    {
        Kairos.App.Text.Language = "en";
        var vm = Editor(new FakeMaker(present: true, new Caption(1, 2, "push left")));
        Assert.True(vm.ShowsCaptionsButton && !vm.HasCaptionsNote, "the button");
        Press(vm);
        Assert.True(vm.HasCaptionsNote && !vm.ShowsCaptionsButton, "how it went");
        vm.DismissCaptionsNote();
        Assert.True(vm.ShowsCaptionsButton, "the button again");
    }

    /// <summary>Over the picture: the usual arrow to choose and move, the pen to draw, the shapes pointer for shapes.</summary>
    [Test]
    public static void The_picture_shows_the_arrow_unless_drawing()
    {
        Assert.Equal(System.Windows.Input.Cursors.Arrow, EditCanvas.CursorFor(EditMode.None), "choosing: the arrow");
        Assert.True(EditCanvas.CursorFor(EditMode.Draw) == Kairos.Ui.ThemeCursors.Get(Kairos.Ui.ThemeCursors.Shape.Pen), "drawing: the pen");
        Assert.True(EditCanvas.CursorFor(EditMode.Shapes) == Kairos.Ui.ThemeCursors.Get(Kairos.Ui.ThemeCursors.Shape.ShapeTool), "shapes: their own");
    }

    [Test]
    public static void A_clip_without_a_mic_track_is_heard_from_the_mix()
    {
        var maker = new FakeMaker(present: true, new Caption(1, 2, "gg"));
        Press(Editor(maker, audioStreams: 2));
        Assert.Equal("0", maker.Streams, "the mix");
    }

    [Test]
    public static void Hearing_nothing_or_failing_says_so()
    {
        Kairos.App.Text.Language = "en";
        var silent = Editor(new FakeMaker(present: true, new Caption(0, 6, ".")));
        Press(silent);
        Assert.True(silent.Project.IsUnchanged, "nothing added");
        Assert.Equal(Kairos.App.Text.Get("editor.captions.none"), silent.CaptionsStatus, "says nothing was heard");

        var maker = new FakeMaker(present: true) { Fails = new CaptionException("The captions model could not be loaded.", CaptionException.Files) };
        var failing = Editor(maker);
        Press(failing);
        Assert.Equal(Kairos.App.Text.Get("editor.captions.errFiles"), failing.CaptionsStatus, "the line that mends it, not the English words");
        Assert.True(!failing.CaptionsBusy, "ready to try again");
    }

    /// <summary>Each failure reads as its own translated line with the fix; the exception's words never reach the window.</summary>
    [Test]
    public static void A_caption_failure_says_how_to_mend_it()
    {
        Kairos.App.Text.Language = "ar";
        string Shown(Exception e, bool downloading = false) => Kairos.App.Text.Get(EditorViewModel.FailureKey(e, downloading));
        Assert.Equal(Kairos.App.Text.Get("editor.captions.errDriver"), Shown(new CaptionException("Vulkan", CaptionException.Driver)), "a driver");
        Assert.Equal(Kairos.App.Text.Get("editor.captions.errDownload"), Shown(new IOException("cut"), downloading: true), "a broken download");
        Assert.Equal(Kairos.App.Text.Get("editor.captions.errDownload"), Shown(new System.Net.Http.HttpRequestException("offline"), downloading: true), "offline");
        Assert.Equal(Kairos.App.Text.Get("editor.captions.failed"), Shown(new IOException("disk")), "anything else");
        Assert.True(!Shown(new CaptionException("Listening failed (3).")).Contains("Listening"), "no English words");

        var maker = new FakeMaker(present: false) { DownloadFails = new IOException("The downloaded model is damaged.") };
        var vm = Editor(maker);
        Press(vm);
        Assert.Equal(Kairos.App.Text.Get("editor.captions.errDownload"), vm.CaptionsStatus, "the download step");
        Kairos.App.Text.Language = "en";
    }

    /// <summary>The language picked on the explainer is the one the captions listen for, and the next editor starts with it.</summary>
    [Test]
    public static void The_chosen_language_reaches_the_listener()
    {
        var maker = new FakeMaker(present: true, new Caption(1, 2, "nice shot"));
        var vm = Editor(maker);
        Assert.Equal(string.Join(",", CaptionLanguage.Codes.Prepend(CaptionLanguage.Auto)), string.Join(",", vm.CaptionLanguages.Select(o => o.Value)),
            "detected first, then Kairos's languages");
        vm.CaptionLanguage = "en";
        Press(vm);
        Assert.Equal("en", maker.Language, "heard in English");
        var next = Editor(maker);
        Assert.Equal("en", next.CaptionLanguage, "remembered");
        next.CaptionLanguage = CaptionLanguage.Auto;
        Press(next);
        Assert.Equal(CaptionLanguage.Auto, maker.Language, "detected");
    }

    /// <summary>The captions helper sends "error &lt;key&gt; &lt;message&gt;": the window gets the key back, and the words for the log.</summary>
    [Test]
    public static void The_helpers_error_comes_back_with_its_key()
    {
        var e = CaptionProcess.Failure("editor.captions.errDriver The captions runtime could not start.", 1);
        Assert.Equal(CaptionException.Driver, e.Key, "its key");
        Assert.Equal("The captions runtime could not start.", e.Message, "its words");
        Assert.Equal(CaptionException.Failed, CaptionProcess.Failure("usage: --captions", 2).Key, "a line without a key");
        var none = CaptionProcess.Failure(null, 5);
        Assert.True(none.Key == CaptionException.Failed && none.Message.Contains('5'), "no line at all");
        Assert.Equal(CaptionException.Clip, CaptionProcess.Failure("editor.captions.errClip", 1).Key, "a key alone");
    }

    [Test]
    public static void Pictures_and_silent_clips_have_no_auto_captions()
    {
        var maker = new FakeMaker(present: true);
        Assert.True(Editor(maker).CanCaption, "a clip with sound");
        Assert.True(!Editor(maker, audioStreams: 0).CanCaption, "no sound");
        Assert.True(!Editor(maker, audioStreams: 0, picture: true).CanCaption, "a picture");
        Assert.True(!new EditorViewModel(EditProject.For(@"C:\Clips\a.mp4", 30), false, EditorMode.Library, 16 / 9.0, 3).CanCaption,
            "no caption maker given");
    }

    [Test]
    public static void The_captions_model_can_be_removed_in_settings()
    {
        string? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                Kairos.App.Text.Language = "en";
                var model = new CaptionModel(Folder());
                var vm = new SettingsViewModel { CaptionModel = model, CaptionRuntime = new CaptionRuntime(Path.Combine(Folder(), "runtime"), "unused") };
                Assert.True(!vm.CaptionModelOnDisk, "not downloaded");
                Assert.Equal(Kairos.App.Text.Get("general.captionsNone"), vm.CaptionModelText, "says so");
                File.WriteAllBytes(model.Path, new byte[3 * 1024 * 1024]);
                vm.RefreshCaptionModel();
                Assert.True(vm.CaptionModelOnDisk && vm.CaptionModelText.Contains("3 MB"), vm.CaptionModelText);
                vm.RemoveCaptionModelCommand.Execute(null);
                Assert.True(!File.Exists(model.Path) && !vm.CaptionModelOnDisk, "removed");
                File.WriteAllBytes(model.PartPath, new byte[2 * 1024 * 1024]);
                vm.RefreshCaptionModel();
                Assert.True(vm.CaptionModelOnDisk && vm.CaptionModelText.Contains("2 MB"), "a download cut short counts: " + vm.CaptionModelText);
                vm.RemoveCaptionModelCommand.Execute(null);
                Assert.True(!File.Exists(model.PartPath) && !vm.CaptionModelOnDisk, "and is removed too");
            }
            catch (Exception e)
            {
                error = e.ToString();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.True(error == null, error ?? "");
    }

    /// <summary>The Arabic model is 2.3 GB: it has a row of its own in General, removed by itself.</summary>
    [Test]
    public static void The_arabic_model_has_its_own_storage_row()
    {
        string? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                Kairos.App.Text.Language = "en";
                string folder = Folder();
                CaptionModel whisper = new(folder), arabic = new(folder, CaptionModelFile.Arabic);
                var runtime = new CaptionRuntime(Path.Combine(folder, "runtime"), "unused");
                var vm = new SettingsViewModel { CaptionModel = whisper, ArabicCaptionModel = arabic, CaptionRuntime = runtime };
                Assert.True(!vm.ArabicCaptionModelOnDisk, "not downloaded");
                Assert.Equal(Kairos.App.Text.Get("general.captionsNone"), vm.ArabicCaptionModelText, "says so");
                File.WriteAllBytes(whisper.Path, new byte[3 * 1024 * 1024]);
                File.WriteAllBytes(arabic.Path, new byte[5 * 1024 * 1024]);
                Directory.CreateDirectory(runtime.Folder);
                File.WriteAllBytes(Path.Combine(runtime.Folder, CaptionRuntime.Files[0]), new byte[1024 * 1024]);
                vm.RefreshCaptionModel();
                Assert.True(vm.ArabicCaptionModelOnDisk && vm.ArabicCaptionModelText.Contains("5 MB"), vm.ArabicCaptionModelText);
                Assert.True(vm.CaptionModelText.Contains("4 MB"), "the first row counts the engine and Whisper, not the Arabic model: " + vm.CaptionModelText);
                vm.RemoveArabicCaptionModelCommand.Execute(null);
                Assert.True(!File.Exists(arabic.Path) && !vm.ArabicCaptionModelOnDisk, "removed");
                Assert.True(File.Exists(whisper.Path) && runtime.DiskBytes > 0, "the engine and the Whisper model stay");
                File.WriteAllBytes(arabic.PartPath, new byte[2 * 1024 * 1024]);
                vm.RefreshCaptionModel();
                Assert.True(vm.ArabicCaptionModelOnDisk && vm.ArabicCaptionModelText.Contains("2 MB"), "a download cut short counts: " + vm.ArabicCaptionModelText);
                File.WriteAllBytes(arabic.Path, new byte[5 * 1024 * 1024]);
                vm.RemoveCaptionModelCommand.Execute(null);
                Assert.True(!File.Exists(whisper.Path) && File.Exists(arabic.Path), "removing the first row leaves the Arabic model");
            }
            catch (Exception e)
            {
                error = e.ToString();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.True(error == null, error ?? "");
    }
}
