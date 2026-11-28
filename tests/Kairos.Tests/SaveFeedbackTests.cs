using System.Drawing;
using Kairos.App;
using Kairos.Settings;

namespace Kairos.Tests;

public static class SaveFeedbackTests
{
    [Test]
    public static void Sound_and_notification_are_on_by_default()
    {
        var g = new GeneralSettings();
        Assert.Equal(true, g.SoundOnSave, "sound");
        Assert.Equal(true, g.ToastOnSave, "notification");
    }

    [Test]
    public static void Chime_is_a_short_48khz_mono_wav()
    {
        byte[] wav = Chime.Wav();
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4), "riff");
        Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(wav, 8, 4), "wave");
        Assert.Equal(48000, BitConverter.ToInt32(wav, 24), "sample rate");
        Assert.Equal((short)1, BitConverter.ToInt16(wav, 22), "mono");
        int dataBytes = BitConverter.ToInt32(wav, 40);
        Assert.Equal(wav.Length - 44, dataBytes, "data size");
        double seconds = dataBytes / 2.0 / 48000;
        Assert.True(seconds is > 0.25 and < 0.6, $"length {seconds:F2}s");
    }

    [Test]
    public static void Chime_is_gentle_and_click_free()
    {
        byte[] wav = Chime.Wav();
        int samples = (wav.Length - 44) / 2;
        short Sample(int i) => BitConverter.ToInt16(wav, 44 + i * 2);
        int peak = 0;
        for (int i = 0; i < samples; i++)
            peak = Math.Max(peak, Math.Abs((int)Sample(i)));
        Assert.True(peak < 32767 * 0.45, $"peak {peak} should stay under -7 dBFS");
        Assert.True(Math.Abs((int)Sample(0)) < 200 && Math.Abs((int)Sample(samples - 1)) < 200, "starts and ends at silence");
    }

    [Test]
    public static void Chime_is_a_low_soft_bubble()
    {
        byte[] wav = Chime.Wav();
        int samples = (wav.Length - 44) / 2;
        short Sample(int i) => BitConverter.ToInt16(wav, 44 + i * 2);
        int window = 48000 * 120 / 1000, crossings = 0, peak = 0;
        for (int i = 1; i < window; i++)
            if ((Sample(i - 1) < 0) != (Sample(i) < 0))
                crossings++;
        for (int i = 0; i < samples; i++)
            peak = Math.Max(peak, Math.Abs((int)Sample(i)));
        double hz = crossings / 2.0 / 0.12;
        Assert.True(hz < 700, $"pitch {hz:F0} Hz should stay low");
        Assert.True(peak < 32767 * 0.32, $"peak {peak} should be quieter than the old chime");
    }

    [Test]
    public static void Toast_sits_in_the_top_right_of_the_work_area()
    {
        var p = SaveToast.Place(new Rectangle(0, 0, 2560, 1400), new Size(320, 72), margin: 16);
        Assert.Equal(new Point(2560 - 320 - 16, 16), p, "position");
        var second = SaveToast.Place(new Rectangle(-2560, 0, 2560, 1400), new Size(320, 72), margin: 16);
        Assert.Equal(new Point(-320 - 16, 16), second, "left monitor");
    }

    [Test]
    public static void Toast_fades_in_holds_and_fades_out()
    {
        Assert.Near(0, SaveToast.Opacity(0), 0.001, "start");
        Assert.True(SaveToast.Opacity(SaveToast.FadeIn / 2) is > 0 and < 1, "fading in");
        Assert.Near(1, SaveToast.Opacity(SaveToast.FadeIn + 0.5), 0.001, "held");
        Assert.True(SaveToast.Opacity(SaveToast.Total - SaveToast.FadeOut / 2) is > 0 and < 1, "fading out");
        Assert.Near(0, SaveToast.Opacity(SaveToast.Total), 0.001, "gone");
    }

    /// <summary>A tip over a game must not startle: it comes in slower and from further, and stays long enough to read.</summary>
    [Test]
    public static void A_tip_arrives_calmly_and_stays_to_be_read()
    {
        var calm = ToastTiming.Calm;
        Assert.True(calm.FadeIn >= ToastTiming.Usual.FadeIn * 2 && calm.SlidePx > ToastTiming.Usual.SlidePx, "slower and from further than a save");
        Assert.True(calm.Hold >= 6, $"held {calm.Hold} s: two lines read at ease");
        Assert.True(SaveToast.Opacity(calm.FadeIn / 2, calm) is > 0 and < 1, "fading in");
        Assert.Near(1, SaveToast.Opacity(calm.FadeIn + 1, calm), 0.001, "held");
        Assert.Near(0, SaveToast.Opacity(calm.Total, calm), 0.001, "gone");
        Assert.Near(SaveToast.Opacity(0.1), SaveToast.Opacity(0.1, ToastTiming.Usual), 0.0001, "a save as before");
    }

    [Test]
    public static void A_tip_shows_the_soft_rose_mark()
    {
        using var tip = SaveToast.Paint("A tip", "Set the game to Borderless", rtl: false, scale: 1f, ToastIcon.Tip);
        var c = tip.GetPixel(22, 32);
        Assert.True(c.R > 220 && c.G is > 110 and < 160 && c.B is > 140 and < 190, $"a tip: Kairos's rose ({c})");
    }

    [Test]
    public static void The_tip_sound_is_soft_and_not_the_save_sound()
    {
        byte[] wav = Chime.TipWav();
        int samples = (wav.Length - 44) / 2;
        short Sample(int i) => BitConverter.ToInt16(wav, 44 + i * 2);
        int peak = 0;
        for (int i = 0; i < samples; i++)
            peak = Math.Max(peak, Math.Abs((int)Sample(i)));
        Assert.True(peak < 32767 * 0.25, $"peak {peak}: softer than the save sound");
        Assert.True(Math.Abs((int)Sample(0)) < 200 && Math.Abs((int)Sample(samples - 1)) < 200, "starts and ends at silence");
        Assert.True(samples / 48000.0 is > 0.3 and < 1.2, "a short chime");
        Assert.True(!wav.AsSpan().SequenceEqual(Chime.Wav()), "not the save sound");
    }

    [Test]
    public static void A_problem_shows_an_amber_mark_not_the_green_check()
    {
        // The icon sits 16 px in, 30 px wide, centred in the 64 px height; this point is on its disc, off the mark.
        using (var ok = SaveToast.Paint("Saved", "Game", rtl: false, scale: 1f))
        {
            var c = ok.GetPixel(22, 32);
            Assert.True(c.G > 190 && c.R < 100, $"a save: green ({c})");
        }
        using (var problem = SaveToast.Paint("Alt+F10 doesn't work", "Another app is using it", rtl: false, scale: 1f, ToastIcon.Warning))
        {
            var c = problem.GetPixel(22, 32);
            Assert.True(c.R > 230 && c.G is > 140 and < 200 && c.B < 80, $"a problem: amber ({c})");
        }
    }

    /// <summary>The pipe's "renamed" moves the tray's delete-last only for a Library rename: same folder, same kind of file.</summary>
    [Test]
    public static void Delete_last_follows_only_a_rename_in_place()
    {
        Assert.True(EngineApp.RenamedInPlace(@"D:\C\V\A 1.mp4", @"D:\C\V\Ace 1.mp4"), "the Library's rename: followed");
        Assert.True(!EngineApp.RenamedInPlace(@"D:\C\A.mp4", @"C:\Users\x\tax.pdf"), "a file elsewhere: never");
        Assert.True(!EngineApp.RenamedInPlace(@"D:\C\A.mp4", @"D:\C\A.pdf"), "another kind of file: never");
        Assert.True(!EngineApp.RenamedInPlace(@"D:\C\A.mp4", @"D:\C\..\W\A.mp4"), "climbing out: never");
        Assert.True(!EngineApp.RenamedInPlace("A.mp4", "B.mp4"), "not a full path: never");
    }

    [Test]
    public static void A_replay_that_could_not_start_says_so_with_the_hint()
    {
        Text.Language = "en";
        Assert.Equal((Text.Get("toast.notSaved.failed"), Text.Get("fix.closeRecorders")), EngineApp.NotSavedToast("toast.notSaved.failed"), "failed: what happened, then what to do");
        Assert.Equal((Text.Get("toast.notSaved"), Text.Get("toast.notSaved.paused")), EngineApp.NotSavedToast("toast.notSaved.paused"), "the other reasons as before");
    }

    [Test]
    public static void Every_toast_shows_whole_in_every_language()
    {
        // Every card Kairos shows, with sample values in its blanks: the title on one line, the line under it on up to two.
        static IEnumerable<(string Title, string Detail)> Cards()
        {
            yield return (Text.Get("toast.saved"), "Apex Legends • 0:30");
            yield return (Text.Get("toast.shot"), "Apex Legends • " + Text.Get("toast.byVoice"));
            yield return (Text.Get("toast.shotFailed"), "");
            yield return (Text.Get("toast.recordStarted"), Text.Format("toast.recordHint", "Alt+Shift+F9"));
            yield return (Text.Get("toast.recordPaused"), "12:34 • 1.2 GB");
            yield return (Text.Get("toast.recordResumed"), "12:34 • 1.2 GB");
            yield return (Text.Get("toast.recordSaved"), "Apex Legends • 12:34 • 1.2 GB");
            yield return EngineApp.RecordFailedToast();
            foreach (string reason in new[] { "off", "paused", "waiting", "starting", "write", "behind", "disk", "failed" })
                yield return EngineApp.NotSavedToast("toast.notSaved." + reason);
            yield return EngineApp.NotSavedToast("toast.notSaved.paused", new HotkeySettings { ToggleBuffer = "Alt+F6" });
            yield return EngineApp.NotSavedToast("toast.notSaved.protected", new HotkeySettings { Save = "Alt+F8" });
            yield return EngineApp.NotSavedToast("toast.notSaved.protected", new HotkeySettings { Save = "" });
            yield return (Text.Get("toast.lowDisk"), Text.Format("toast.lowDiskBody", "8.2 GB", "C:"));
            yield return (Text.Format("toast.update", "1.1.0"), Text.Get("toast.updateDetail"));
            yield return EngineApp.BorderlessToast("Wuthering Waves");
            yield return EngineApp.BorderlessToast("Arknights: Endfield");
            yield return EngineApp.LowDiskToast(8_800_000_000, "C:", 147_000_000_000);
            yield return (Text.Get("toast.recovered"), EngineApp.RecoveredDetail("Call of Duty: Black Ops 6", 1199));
            yield return EngineApp.OtherRecorderToast("SteelSeries Moments");
            yield return EngineApp.OtherRecorderToast("Xbox Game Bar");
            yield return EngineApp.DesktopOffer();
            yield return EngineApp.LeavingToast(restart: false);
            yield return EngineApp.LeavingToast(restart: true);
        }
        var cut = new List<string>();
        foreach (var language in Text.Languages)
            LanguageTests.WithLanguage(language.Code, () =>
            {
                foreach (var (title, detail) in Cards())
                    foreach (float scale in new[] { 1f, 1.25f, 1.5f })
                        if (!SaveToast.Fits(title, detail, scale))
                            cut.Add($"{language.Code} at {scale:P0}: {title} / {detail}");
            });
        Assert.True(cut.Count == 0, "cut short: " + string.Join("; ", cut));
    }

    [Test]
    public static void A_long_line_widens_the_card_then_wraps_never_cuts() => LanguageTests.WithLanguage("en", () =>
    {
        using var shortCard = SaveToast.Paint("Clip not saved", "The disk is full", rtl: false, scale: 1f, ToastIcon.Warning);
        using var wider = SaveToast.Paint("Clip not saved", "Instant replay is starting: try again in a moment", rtl: false, scale: 1f, ToastIcon.Warning);
        using var longCard = SaveToast.Paint("Clip not saved", "Instant replay is starting, try again in a moment, the encoder is warming up", rtl: false, scale: 1f, ToastIcon.Warning);
        Assert.True(shortCard.Width == SaveToast.BaseWidth && shortCard.Height == 64, $"a short line: the usual card ({shortCard.Width}x{shortCard.Height})");
        Assert.True(wider.Width > SaveToast.BaseWidth && wider.Width <= SaveToast.MaxWidth && wider.Height == 64,
            $"too long for 300, not for 360: wider, one line ({wider.Width}x{wider.Height})");
        Assert.True(longCard.Width == SaveToast.MaxWidth && longCard.Height > 64, $"longer: the widest card on two lines ({longCard.Width}x{longCard.Height})");
        Assert.True(SaveToast.Fits("Clip not saved", "Instant replay is starting, try again in a moment, the encoder is warming up"), "and it shows whole");
    });

    /// <summary>
    /// Exit waits for the clip being written (a disk save a game starves can take minutes): said at once, so the tray's
    /// Exit does not look dead and Kairos is not killed from Task Manager, which loses that clip.
    /// </summary>
    [Test]
    public static void An_exit_that_waits_for_a_clip_says_so()
    {
        foreach (var language in Text.Languages)
            LanguageTests.WithLanguage(language.Code, () =>
            {
                var (title, close) = EngineApp.LeavingToast(restart: false);
                var (_, restart) = EngineApp.LeavingToast(restart: true);
                Assert.True(title != "toast.leaving" && close != "toast.leaving.close" && restart != "toast.leaving.restart", $"{language.Code}: written");
                Assert.True(close != restart, $"{language.Code}: closing and restarting each say which");
            });
    }

    [Test]
    public static void Saving_while_waiting_for_a_game_offers_the_desktop()
    {
        string waiting = Kairos.Engine.SaveWatch.OffReason(enabled: true, paused: false, waiting: true);
        Assert.True(EngineApp.OffersDesktop(waiting, canAct: true), "waiting for a game, on the desktop: the offer");
        Assert.True(!EngineApp.OffersDesktop(waiting, canAct: false), "a card that cannot take a click never says click");
        Assert.True(!EngineApp.OffersDesktop(Kairos.Engine.SaveWatch.OffReason(enabled: true, paused: true, waiting: true), canAct: true), "paused by the user: the pause");
        Assert.True(!EngineApp.OffersDesktop(Kairos.Engine.SaveWatch.OffReason(enabled: false, paused: false, waiting: true), canAct: true), "replay off: off");
        var apps = new AppSettings();
        apps.Capture.Mode = CaptureMode.Window;
        apps.General.OnlyWhenGaming = true;
        Assert.True(!Kairos.Engine.SceneRules.PausesWithoutGame(apps), "Apps never waits for a game, so never offers");
        LanguageTests.WithLanguage("en", () =>
            Assert.True(EngineApp.DesktopOffer().Detail.Contains("Click", StringComparison.Ordinal), "its line says what the click does"));
    }

    [Test]
    public static void A_toast_is_click_through_unless_it_takes_the_pointer()
    {
        const int Transparent = 0x20, NoActivate = 0x08000000, Layered = 0x80000, TopMost = 0x8;
        int plain = SaveToast.ExStyle(interactive: false), acting = SaveToast.ExStyle(interactive: true);
        Assert.True((plain & Transparent) != 0, "a plain card: the mouse goes through it");
        Assert.True((acting & Transparent) == 0, "a card with a click or a drag takes the pointer");
        foreach (int style in new[] { plain, acting })
            Assert.True((style & NoActivate) != 0 && (style & Layered) != 0 && (style & TopMost) != 0, "never the focus, always layered and on top");
    }

    [Test]
    public static void A_toast_over_a_game_never_takes_the_pointer()
    {
        Assert.True(SaveToast.CanAct(fullScreenBusy: false, gameInFront: false), "on the desktop: it may");
        Assert.True(!SaveToast.CanAct(fullScreenBusy: false, gameInFront: true), "a game in front (borderless): its click is the game's");
        Assert.True(!SaveToast.CanAct(fullScreenBusy: true, gameInFront: false), "full screen or a presentation: never");
    }

    [Test]
    public static void The_card_holds_while_the_pointer_moves_and_fades_after()
    {
        var timing = ToastTiming.Usual;
        Assert.Equal(0.05, SaveToast.Held(0.05, timing), "still fading in: it goes on");
        foreach (double t in new[] { 1.0, timing.FadeIn + timing.Hold + timing.FadeOut / 2 })
        {
            double held = SaveToast.Held(t, timing);
            Assert.Equal(1.0, SaveToast.Opacity(held, timing), $"the pointer on it at {t} s: fully seen");
            Assert.Equal(1.0, SaveToast.Opacity(held + timing.Hold - 0.01, timing), "for a whole hold after");
            Assert.True(SaveToast.Opacity(held + timing.Hold + timing.FadeOut / 2, timing) < 1, "then it fades");
        }
    }

    [Test]
    public static void A_drag_starts_past_the_windows_drag_distance()
    {
        var size = new Size(4, 4);
        Assert.True(!SaveToast.DragStarted(new Point(10, 10), new Point(12, 12), size), "a shaking click stays a click");
        Assert.True(SaveToast.DragStarted(new Point(10, 10), new Point(13, 10), size), "further: a drag");
        Assert.True(SaveToast.DragStarted(new Point(10, 10), new Point(10, 7), size), "up too");
    }

    [Test]
    public static void The_card_and_the_menu_write_in_the_window_fonts()
    {
        LanguageTests.WithLanguage("en", () =>
        {
            Assert.Equal("Inter SemiBold", AppFonts.CardFamily("Clip saved", strong: true), "an English title");
            Assert.Equal("Inter", AppFonts.CardFamily("Apex Legends • 0:30", strong: false), "an English line");
            Assert.Equal("Inter", AppFonts.CardFamily("Мир танков • 0:30", strong: false), "Cyrillic in Inter");
            Assert.Equal("Segoe UI", AppFonts.CardFamily("原神 • 0:30", strong: false), "a name Inter cannot write: Segoe UI");
            Assert.Equal("Inter Medium", AppFonts.Menu("en", strong: false).FontFamily.Name, "the menu (Medium: GDI draws Regular too thin there)");
        });
        LanguageTests.WithLanguage("ar", () =>
        {
            Assert.Equal("IBM Plex Sans Arabic", AppFonts.CardFamily("Valorant • 0:30", strong: false), "Latin in an Arabic card stays Plex");
            Assert.Equal("IBM Plex Sans Arabic SemiBold", AppFonts.CardFamily("تم حفظ المقطع", strong: true), "an Arabic title");
            using var font = AppFonts.Card("تم حفظ المقطع", 10, strong: false);
            Assert.True(Math.Abs(font.SizeInPoints - 11) < 0.01, $"Arabic a tenth larger ({font.SizeInPoints} pt)");
            Assert.Equal("IBM Plex Sans Arabic SemiBold", AppFonts.Menu("ar", strong: true).FontFamily.Name, "the menu's update item");
        });
        LanguageTests.WithLanguage("zh-Hans", () =>
            Assert.Equal("Segoe UI", AppFonts.CardFamily("已保存片段", strong: false), "Chinese keeps Segoe UI"));
    }

    [Test]
    public static void A_recording_that_cannot_start_gives_a_hint_in_the_users_language()
    {
        Text.Language = "ar";
        try
        {
            var (title, detail) = EngineApp.RecordFailedToast();
            Assert.Equal(Text.Get("toast.recordFailed"), title, "title");
            Assert.Equal(Text.Get("fix.closeRecorders"), detail, "the hint, not OBS's English");
            Assert.True(detail != title && detail != "fix.closeRecorders" && !detail.Contains("Recording could not start"), "no repeated, missing or English line");
        }
        finally
        {
            Text.Language = "en";
        }
    }

    /// <summary>A Recycle Bin of 1 GB or more on the full drive is named: emptying it is what frees the space (the folder limit only recycles).</summary>
    [Test]
    public static void The_low_disk_card_names_a_full_recycle_bin()
    {
        LanguageTests.WithLanguage("en", () =>
        {
            Assert.Equal(Text.Get("toast.lowDisk"), EngineApp.LowDiskToast(8_800_000_000, "C:", 1L << 30).Title, "the same title");
            Assert.True(EngineApp.LowDiskToast(8_800_000_000, "C:", 1L << 30).Detail.Contains("Recycle"), "1 GB in the bin: said");
            Assert.True(!EngineApp.LowDiskToast(8_800_000_000, "C:", (1L << 30) - 1).Detail.Contains("Recycle"), "less: the free space only");
            Assert.Equal(Text.Format("toast.lowDiskBody", Ui.SettingsViewModel.FormatSize(8_800_000_000), "C:"),
                EngineApp.LowDiskToast(8_800_000_000, "C:", -1).Detail, "the bin not known: as before");
        });
    }

    /// <summary>A clip a security app kept out of its folder: the replay still holds it, and the card names the key that saves it elsewhere.</summary>
    [Test]
    public static void A_folder_a_security_app_guards_says_which_key_saves_elsewhere() => LanguageTests.WithLanguage("en", () =>
    {
        var (title, detail) = EngineApp.NotSavedToast("toast.notSaved.protected", new HotkeySettings { Save = "Alt+F8" });
        Assert.Equal("Clip not saved", title, "title");
        Assert.Equal("Blocked by a security app. Press Alt+F8 again to save elsewhere", detail, "the key");
        Assert.Equal("Blocked by a security app. Save again to put it elsewhere",
            EngineApp.NotSavedToast("toast.notSaved.protected", new HotkeySettings { Save = "" }).Detail, "no key: the tray or the window saves");
    });

    /// <summary>A save while the replay is paused: the card says the key that resumes it, or the tray icon without one.</summary>
    [Test]
    public static void A_paused_replay_says_which_key_resumes_it() => LanguageTests.WithLanguage("en", () =>
    {
        var (title, detail) = EngineApp.NotSavedToast("toast.notSaved.paused", new HotkeySettings { ToggleBuffer = "Alt+F6" });
        Assert.Equal("Clip not saved", title, "title");
        Assert.Equal("Instant replay is paused: press Alt+F6 to resume it", detail, "the key");
        Assert.Equal("Instant replay is paused: resume it from the Kairos icon by the clock",
            EngineApp.NotSavedToast("toast.notSaved.paused", new HotkeySettings { ToggleBuffer = "" }).Detail, "no key: the tray icon");
        Assert.Equal(Text.Get("toast.notSaved.paused"), EngineApp.NotSavedToast("toast.notSaved.paused").Detail, "no keys given: the tray icon");
    });
}
