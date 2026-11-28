using System.Windows;
using Kairos.App;
using Kairos.Settings;

namespace Kairos.Ui;

/// <summary>The settings process (Kairos.exe --settings). Runs only while the window is open.</summary>
public static partial class SettingsApp
{
    const string InstanceMutex = AppInfo.SettingsMutex;
    const string ShowEventName = AppInfo.SettingsShowEvent;

    public static int Run()
    {
        using var instance = new SettingsInstance(InstanceMutex, ShowEventName);
        if (!instance.First)
        {
            SettingsInstance.BringForward(ShowEventName);
            return 0;
        }

        // Its own log beside the engine's: a window error is written down, not only shrugged off (and a settings file
        // brought back from its copy, read just below).
        Engine.ObsLog.Open(Path.Combine(SettingsStore.AppDataDir, "logs"), "settings");
        Text.Language = SettingsStore.Load(SettingsStore.DefaultPath).General.Language;
        var app = CreateApplication();
        var vm = new SettingsViewModel();
        Engine.ObsLog.ClipsFolder = vm.EffectiveFolder; // clips' paths in this window's log name no one either
        MainWindow? window = null;

        void Open()
        {
            var old = window;
            if (old != null && Theme != null)
                UiFonts.Apply(Theme); // another language: Arabic's larger letters on or off
            window = new MainWindow(vm);
            app.MainWindow = window; // another language's window too: the refresh driver keeps time on the window shown
            // A window that gave way to the same one in another language (it may close a while later) ends nothing.
            window.Closing += (sender, e) =>
            {
                if (e.Cancel || sender != window)
                    return;
                WindowMemory.Remember(window);
                WindowMemory.RememberLoading(window);
            };
            // Drawn: the engine's loading screen in its place goes (the window is over it by now).
            window.ContentRendered += (_, _) => LoadingPlace.SignalReady();
            window.Closed += (sender, _) =>
            {
                if (sender != window)
                    return;
                // Gone from the screen: a click on the icon from now on opens a new window while this process ends.
                instance.Release();
                vm.Stop();
                app.Shutdown();
            };
            if (old != null)
                WindowPlacement.Carry(old, window);
            else
                WindowMemory.Apply(window);
            window.Show();
            old?.CloseForSwap();
        }

        // The tray's "Share last clip" leaves the clip in a request file and then opens (or shows) this window.
        void TakeShareRequest()
        {
            if (window != null && ShareRequest.Take(ShareRequest.DefaultPath, DateTime.UtcNow) is { } clip && File.Exists(clip))
                window.ShowShare(clip);
        }

        vm.LanguageChanged += Open;
        instance.Listen(() => app.Dispatcher.BeginInvoke(() =>
        {
            if (window == null)
                return;
            if (!window.IsVisible)
                window.Show(); // closed while a post was going, still finishing it
            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;
            window.Activate();
            TakeShareRequest();
        }));

        // Asked first: the engine answers in a few milliseconds, while the window is built, so it opens on the true state.
        vm.Start();
        // The card's device and shaders for the Status page's live picture, made on a thread of their own while the window
        // is built (about 180 ms that held the window's first frame, measured 2026-11-10).
        GpuVideo.WarmUp();
        Open();
        TakeShareRequest();
        // What a save or a model download left when Kairos was ended in the middle of one (once, in the background).
        string clips = vm.EffectiveFolder;
        Task.Run(() =>
        {
            try
            {
                Edit.EditJobs.SweepLeftovers(clips);
                // Shared copies over three days old went only at the next share: one share, then none, kept them for good.
                Engine.Share.ShareFiles.Clean(Engine.Share.ShareFiles.DefaultFolder, DateTime.Now);
                Engine.TempFolder.ClearOld(Engine.TempFolder.Default, DateTime.UtcNow);
                Engine.CursorTrail.Tidy(clips);
                Engine.Captions.CaptionModel.Default.RemoveParts();
                Engine.Captions.CaptionModel.DefaultArabic.RemoveParts();
                Engine.Captions.CaptionRuntime.Default.RemoveParts();
                // Kept in the roaming data folder before 1.0: moved to the local one (the same drive: a rename).
                Engine.Captions.CaptionModel.Default.MoveFrom(Engine.Captions.CaptionModel.OldFolder);
                // 1.2.0-beta.71 downloaded Smart Save's words model here; the words are gone since (last: no model
                // folder at all ends this tidy with an IOException).
                foreach (string old in new[] { "ggml-base-q5_1.bin", "ggml-base-q5_1.bin.part" })
                    File.Delete(Path.Combine(Engine.Captions.CaptionFiles.Root, "model", old));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        });
        app.Run();
        // The window closed: a save still running stops and removes its part file before the process ends.
        window?.FinishEdits();
        return 0;
    }

    /// <summary>Where the window's start-up time goes (set by the measuring harness only).</summary>
    internal static Action<string>? StartupTrace;

    /// <summary>The app's Theme.xaml dictionary (the window font goes into it).</summary>
    static ResourceDictionary? Theme;

    static System.Windows.Application CreateApplication()
    {
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        StartupTrace?.Invoke("application");
        app.DispatcherUnhandledException += (_, e) =>
        {
            Engine.ObsLog.Error("settings ui: " + e.Exception);
            e.Handled = true;
        };
        // Fluent first, so Theme.xaml's styles are based on its; dark until the settings are read, then ThemeAccent.Apply keeps it
        // light or dark with the theme.
#pragma warning disable WPF0001
        app.ThemeMode = ThemeMode.Dark;
#pragma warning restore WPF0001
        Theme = new ResourceDictionary { Source = new Uri("pack://application:,,,/Kairos;component/Ui/Theme.xaml") };
        app.Resources.MergedDictionaries.Add(Theme);
        UiFonts.Apply(Theme);
        StartupTrace?.Invoke("theme");
        // Kairos's motions do not follow Windows' "Animation effects": it is off on many gaming PCs, and the owner wants
        // the card's open and the other motions there too (1.2.0-beta.6 followed it and they were gone).
        ThemeCursors.Install(); // Kairos's own mouse pointers on every window
        StartupTrace?.Invoke("cursors");
        return app;
    }
}
