using System.IO.Compression;
using Kairos.App;
using Kairos.Engine.Share;
using Kairos.Engine.Updates;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>The security review's fixes (2026-10-21): what Kairos opens, sends and trusts.</summary>
public static class SecurityTests
{
    [Test]
    public static void A_post_address_opens_only_when_it_is_the_sites_own_https_page()
    {
        Assert.Equal("https://x.com/kairos/status/123", PublishRecipe.PostAddress(SharePlatform.X, "https://x.com/kairos/status/123"), "X's own post");
        Assert.Equal("https://mobile.twitter.com/a/status/1", PublishRecipe.PostAddress(SharePlatform.X, "https://mobile.twitter.com/a/status/1"), "its old name too");
        Assert.Equal("https://www.tiktok.com/@a/video/1", PublishRecipe.PostAddress(SharePlatform.TikTok, "https://www.tiktok.com/@a/video/1"), "TikTok's own");
        Assert.Equal("https://www.instagram.com/p/abc/", PublishRecipe.PostAddress(SharePlatform.Instagram, "https://www.instagram.com/p/abc/"), "Instagram's own");
        foreach (string? bad in new[]
                 {
                     null, "", "not a link", "http://x.com/a/status/1", "file:///C:/Windows/System32/calc.exe", @"\\server\share\run.exe",
                     "ms-settings:privacy", "javascript:alert(1)", "https://x.com.evil.example/a", "https://evil.example/x.com",
                     "https://user@x.com/a", "https://x.com:8443/a", "https://www.tiktok.com/@a/video/1",
                 })
            Assert.Equal(null, PublishRecipe.PostAddress(SharePlatform.X, bad), $"refused: {bad}");
    }

    /// <summary>
    /// The clip is given to an upload box only on the site's own page (PublishRunner.Attach asks PostAddress): each post's
    /// start page is one, a sign-in service it went on to is not.
    /// </summary>
    [Test]
    public static void The_clip_goes_only_to_the_sites_own_page()
    {
        foreach (var platform in new[] { SharePlatform.X, SharePlatform.TikTok, SharePlatform.Instagram, SharePlatform.Streamable, SharePlatform.YouTube })
            Assert.True(PublishRecipe.PostAddress(platform, PublishRecipe.For(platform, "a caption").StartUrl) != null, $"{platform}: its own start page");
        Assert.True(PublishRecipe.PostAddress(SharePlatform.YouTube, "https://studio.youtube.com/channel/a/videos/upload") != null, "YouTube Studio's upload box");
        Assert.Equal(null, PublishRecipe.PostAddress(SharePlatform.YouTube, SiteAccounts.SignInUrl(SharePlatform.YouTube)), "Google's sign-in page: never");
        Assert.Equal(null, PublishRecipe.PostAddress(SharePlatform.X, "about:blank"), "a page between loads: never");
    }

    [Test]
    public static void A_report_carries_no_user_folder_and_no_window_title()
    {
        string data = Folder(), desktop = Folder();
        const string profile = @"C:\Users\Alex";
        Directory.CreateDirectory(Path.Combine(data, "logs"));
        // A log from before logs were cleaned (1.0.1), with the user's folder in both slashes.
        File.WriteAllText(Path.Combine(data, "logs", "kairos-old.log"), @"output folder C:\Users\Alex\Videos\Kairos" + "\n" + "module c:/users/alex/x.dll\n");
        File.WriteAllText(Path.Combine(data, "settings.json"), """
            {"capture":{"window":"Secret DM - Discord:Chrome_WidgetWin_1:Discord.exe","apps":["Bank#3A login:Chrome_WidgetWin_1:chrome.exe"]},
             "audio":{"sources":[{"target":"Private chat:Qt5QWindowIcon:app.exe","label":"Chat"}]},
             "output":{"folder":"C:\\Users\\Alex\\Videos\\Kairos"},"hotkeys":{"save":"Alt+F8"}}
            """);
        string zip = Report.Save(data, desktop, new DateTime(2026, 10, 21, 9, 0, 0),
            """{"lastClip":"C:\\Users\\Alex\\Videos\\Kairos\\a.mp4","capturing":"Secret DM - Discord:Chrome_WidgetWin_1:Discord.exe"}""", profile);
        using var archive = ZipFile.OpenRead(zip);
        string all = string.Join("\n", archive.Entries.Select(e => new StreamReader(e.Open()).ReadToEnd()));
        Assert.True(!all.Contains("Alex", StringComparison.OrdinalIgnoreCase), "no user name: " + all);
        Assert.True(!all.Contains("Secret") && !all.Contains("Bank") && !all.Contains("Private chat"), "no window title: " + all);
        Assert.True(all.Contains(":Chrome_WidgetWin_1:Discord.exe") && all.Contains(":Qt5QWindowIcon:app.exe"), "the app is still known");
        Assert.True(all.Contains("%USERPROFILE%") && all.Contains("Alt+F8") && all.Contains("\"Chat\""), "the rest as it was");
    }

    [Test]
    public static void Updates_come_only_from_a_folder_on_this_PC()
    {
        Assert.True(UpdateRules.IsLocalFolder(@"C:\feeds\kairos"), "a folder on a drive");
        foreach (string bad in new[] { @"\\server\share\feed", @"//server/share/feed", @"\\?\UNC\server\share", @"\\.\pipe\x", "feeds", @"C:feeds", "" })
            Assert.True(!UpdateRules.IsLocalFolder(bad), $"refused: {bad}");
        string file = Path.Combine(Folder(), "update-source.txt");
        File.WriteAllText(file, @"\\server\share\feed");
        Assert.Equal(null, UpdateRules.LocalSource(file), "a network folder is never asked for (no connection is made)");
    }

    [Test]
    public static void Winget_runs_from_its_own_folder_never_one_found_on_the_search_path()
    {
        Assert.True(Path.IsPathFullyQualified(ShellPaths.Winget), "a full path");
        Assert.True(ShellPaths.Winget.EndsWith(@"\Microsoft\WindowsApps\winget.exe", StringComparison.OrdinalIgnoreCase), ShellPaths.Winget);
    }

    [Test]
    public static void Each_Windows_session_has_its_own_pipe()
    {
        Assert.True(AppInfo.PipeFor(1) != AppInfo.PipeFor(2), "two people signed in at once each reach their own Kairos");
        Assert.Equal(AppInfo.PipeFor(System.Diagnostics.Process.GetCurrentProcess().SessionId), AppInfo.PipeName, "this session's");
    }

    [Test]
    public static void Signing_out_of_a_site_also_forgets_the_sign_in_service_used_for_it()
    {
        Assert.True(SiteAccounts.SignOutRemoves(SharePlatform.X, ".x.com"), "the site's own");
        foreach (string service in new[] { ".google.com", "accounts.google.com", "appleid.apple.com", ".facebook.com", "access.line.me", ".kakao.com" })
            Assert.True(SiteAccounts.SignOutRemoves(SharePlatform.X, service), $"{service}: signing in again asks again");
        Assert.True(!SiteAccounts.SignOutRemoves(SharePlatform.X, ".tiktok.com") && !SiteAccounts.SignOutRemoves(SharePlatform.X, ".instagram.com"),
            "the other sites stay signed in");
        Assert.True(!SiteAccounts.SignOutRemoves(SharePlatform.TikTok, ".x.com"), "X stays when TikTok goes");
        Assert.True(!SiteAccounts.SignOutRemoves(SharePlatform.X, "notgoogle.com"), "a lookalike is neither");
        Assert.True(!SiteAccounts.SignOutRemoves(SharePlatform.X, ".youtube.com") && SiteAccounts.SignOutRemoves(SharePlatform.YouTube, ".youtube.com")
            && SiteAccounts.SignOutRemoves(SharePlatform.YouTube, ".google.com"), "youtube.com is YouTube's own sign-in: it goes with YouTube, with Google's");
        Assert.True(SiteAccounts.Forgets(".youtube.com", [SharePlatform.X]) && !SiteAccounts.Forgets(".youtube.com", [SharePlatform.YouTube])
            && SiteAccounts.Forgets(".google.com", [SharePlatform.YouTube]) && !SiteAccounts.Forgets(".x.com", []),
            "after a sign-in, Google's cookies go; youtube.com's stay only while YouTube is signed in (never kept from another site's Continue with Google)");
    }

    [Test]
    public static void Ffmpeg_reads_only_files_on_this_PC()
    {
        TestFfmpeg.Load();
        string clip = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", "clip-h264.mp4");
        // FFmpeg's own rule for a file opened by its path (checked on 8.1.2): whatever it opens from inside the file is
        // limited to these, so a file in the clips folder can never make it go online. A newer FFmpeg must keep it.
        using (var input = new ClipTranscoder.Input(clip))
            Assert.True(WhitelistOf(input)?.Split(',').All(p => p is "file" or "crypto" or "data") == true, "local protocols only: " + WhitelistOf(input));
        // Text named like a clip can be a stream description (SDP): FFmpeg picks it by its content, whatever the name,
        // and would open network ports and send to the address it names. It is refused at once, offline.
        string fake = Path.Combine(Folder(), "clip.mp4");
        File.WriteAllText(fake, "v=0\r\no=- 0 0 IN IP4 127.0.0.1\r\ns=x\r\nc=IN IP4 127.0.0.1\r\nt=0 0\r\nm=video 5004 RTP/AVP 96\r\na=rtpmap:96 H264/90000\r\n");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        bool opened = true;
        try { ClipTranscoder.Probe(fake); } catch (ShareException) { opened = false; }
        Assert.True(!opened && clock.Elapsed < TimeSpan.FromSeconds(3), $"refused without going online ({clock.ElapsedMilliseconds} ms)");
    }

    [Test]
    public static void An_installed_Kairos_loads_FFmpeg_and_the_captions_engine_only_from_its_own_folders()
    {
        string installed = Folder(), build = Folder(), elsewhere = Folder();
        File.WriteAllText(Path.Combine(installed, "avformat-62.dll"), "");
        Assert.Equal(installed, ClipTranscoder.FfmpegFolder(installed, elsewhere), "installed: a folder named by KAIROS_FFMPEG or --captions is ignored");
        Assert.Equal(null, Kairos.Engine.Captions.CaptionProcess.RuntimeFolder(installed, elsewhere), "installed: the downloaded engine, never one named");
        Assert.Equal(elsewhere, ClipTranscoder.FfmpegFolder(build, elsewhere), "a development build (no FFmpeg of its own) may be pointed elsewhere");
        Assert.Equal(elsewhere, Kairos.Engine.Captions.CaptionProcess.RuntimeFolder(build, elsewhere), "and so may its captions engine (tests)");
        Assert.Equal(build, ClipTranscoder.FfmpegFolder(build, null), "nothing named: its own folder");
    }

    /// <summary>Sound and camera devices are named after their owner: a report shows a tag of each name, the same everywhere.</summary>
    [Test]
    public static void A_report_names_no_device()
    {
        string data = Folder(), desktop = Folder();
        Directory.CreateDirectory(Path.Combine(data, "logs"));
        File.WriteAllText(Path.Combine(data, "logs", "kairos-2026-11-10 09-00-00.log"), string.Join("\n",
            "09:00:00.001 [info] WASAPI: Device 'Sam's AirPods' [48000 Hz] initialized (source: Kairos mic)",
            "09:00:00.002 [info] [WASAPISource::TryInitialize]:[Sam's AirPods] Failed to initialize: 0x88890004",
            "09:00:00.003 [info] [DShow Device: 'Kairos camera'] settings updated: \n\tvideo device: iPhone von Alex\n\tvideo path: \\\\?\\usb#vid_05ac&pid_12a8#alex\n\tresolution: 1280x720",
            "09:00:00.004 [info] Audio monitoring device:\n\tname: Headphones (Sam's Arctis)\n\tid: default",
            @"09:00:00.005 [info] camera: iPhone von Alex:\\?\usb#vid_05ac&pid_12a8#alex (Corner, Square)",
            "09:00:00.006 [info] camera: asked for 1280x720", ""));
        File.WriteAllText(Path.Combine(data, "settings.json"), """
            {"audio":{"sources":[{"id":"input:1","kind":"Input","target":"{0.0.1.00000000}.{a}","label":"Sam's AirPods"},
                                 {"id":"app:1","kind":"App","target":"game.exe","label":"Game"}]},
             "camera":{"device":"iPhone von Alex:\\\\?\\usb#vid_05ac&pid_12a8#alex"}}
            """);
        string zip = Report.Save(data, desktop, new DateTime(2026, 11, 10, 9, 0, 0),
            """{"status":{"engine":{"audioDeviceTrouble":"Sam's AirPods"}},"caps":{"mics":[{"name":"Sam's AirPods","value":"{0.0.1.00000000}.{a}"}],"speakers":[{"name":"Headphones (Sam's Arctis)","value":"default"}]}}""",
            @"C:\Users\Nobody");
        using var archive = ZipFile.OpenRead(zip);
        string Entry(string name) => new StreamReader(archive.GetEntry(name)!.Open()).ReadToEnd();
        string log = Entry("logs/kairos-2026-11-10 09-00-00.log"), all = string.Join("\n", archive.Entries.Select(e => new StreamReader(e.Open()).ReadToEnd()));
        Assert.True(!all.Contains("Sam") && !all.Contains("Alex"), "no one's name: " + all);
        string airpods = Kairos.Engine.ObsLog.Hidden("Sam's AirPods");
        Assert.True(log.Contains($"Device '{airpods}' [48000 Hz]") && log.Contains($"[WASAPISource::TryInitialize]:[{airpods}]"), "the same tag in each line: " + log);
        Assert.True(Entry("settings.json").Contains(airpods) && Entry("status.json").Contains(airpods), "and in the JSON");
        Assert.True(log.Contains("(source: Kairos mic)") && log.Contains("resolution: 1280x720") && log.Contains("camera: asked for 1280x720")
                    && log.Contains("(Corner, Square)") && log.Contains("id: default"), "the rest as it was: " + log);
        Assert.True(Entry("settings.json").Contains("\"Game\"") && Entry("status.json").Contains("{0.0.1.00000000}.{a}"), "an app's row and the ids stay");
    }

    static unsafe string? WhitelistOf(ClipTranscoder.Input input) =>
        System.Runtime.InteropServices.Marshal.PtrToStringUTF8((IntPtr)input.Format->protocol_whitelist);

    /// <summary>The report's crash list: Windows's own record of Kairos's crashes, read as a standard user, naming no one.</summary>
    [Test]
    public static void A_reports_crash_list_reads_the_windows_log_and_names_no_one()
    {
        var now = DateTime.UtcNow;
        var query = new System.Diagnostics.Eventing.Reader.EventLogQuery("Application", System.Diagnostics.Eventing.Reader.PathType.LogName,
            Report.CrashQuery(now.AddDays(-14), now));
        using (var reader = new System.Diagnostics.Eventing.Reader.EventLogReader(query))
            reader.ReadEvent()?.Dispose(); // Windows takes the query: a wrong one throws here
        string? events = Report.CrashEvents(now, @"C:\Users\Alex");
        Assert.True(events == null || !events.Contains(Kairos.Engine.ObsLog.Profile, StringComparison.OrdinalIgnoreCase), "no user folder in the crash list");
        // The cleaning itself, on a PC whose log holds no crash of Kairos: a made-up event and this PC's own folder
        string made = $"Faulting application path: C:\\Users\\Alex\\AppData\\Local\\Kairos\\current\\Kairos.exe\r\nReport: {Kairos.Engine.ObsLog.Profile}\\AppData\\Local\\CrashDumps";
        string clean = Report.Clean(made, @"C:\Users\Alex");
        Assert.True(!clean.Contains(@"C:\Users\Alex", StringComparison.OrdinalIgnoreCase) && !clean.Contains(Kairos.Engine.ObsLog.Profile, StringComparison.OrdinalIgnoreCase)
                    && clean.Contains(@"\AppData\Local\Kairos\current\Kairos.exe", StringComparison.Ordinal), $"each user folder hidden, the rest kept: {clean}");
    }

    /// <summary>
    /// FFmpeg takes any of its formats by a file's content, whatever its name: the clips folder (Windows' Videos, with
    /// downloads in it) can hold a text named like a clip. Kairos's readers open only the kinds it reads.
    /// </summary>
    [Test]
    public static void FFmpeg_opens_only_the_formats_kairos_reads()
    {
        TestFfmpeg.Load();
        string dir = Folder(), fake = Path.Combine(dir, "x.mp4");
        File.WriteAllText(fake, "1\r\n00:00:01,000 --> 00:00:02,000\r\nHello\r\n\r\n2\r\n00:00:03,000 --> 00:00:04,000\r\nThere\r\n\r\n");
        Assert.True(Opens(fake, kairos: false), "FFmpeg alone reads the subtitles named like a clip");
        Assert.True(!Opens(fake, kairos: true), "Kairos's readers refuse them");
        bool probed = true;
        try { ClipTranscoder.Probe(fake); } catch (ShareException) { probed = false; }
        Assert.True(!probed, "a clip that is not one is a clip that cannot be opened");

        string share = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share"), voice = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Voice");
        string png = Kairos.Engine.ScreenshotWriter.Write(Path.Combine(dir, "Game 2026-11-09 10-00-00.png"), new Kairos.Engine.ScreenshotFrame(new byte[8 * 4 * 4], 8, 4));
        foreach (string file in new[] { Path.Combine(share, "clip-h264.mp4"), Path.Combine(share, "clip-av1-2tracks.mp4"), Path.Combine(voice, "chat_v1_1.wav"), png })
            Assert.True(Opens(file, kairos: true), $"{Path.GetFileName(file)} still opens");
    }

    static unsafe bool Opens(string path, bool kairos)
    {
        FFmpeg.AutoGen.AVFormatContext* format = null;
        int result = kairos ? ClipTranscoder.OpenInput(&format, path) : FFmpeg.AutoGen.ffmpeg.avformat_open_input(&format, path, null, null);
        if (format != null)
            FFmpeg.AutoGen.ffmpeg.avformat_close_input(&format);
        return result >= 0;
    }
}
