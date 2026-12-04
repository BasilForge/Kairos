using System.Diagnostics;
using System.Runtime.InteropServices;
using Kairos.Engine.Audio;
using Kairos.Native;
using Kairos.Settings;

namespace Kairos.Engine;

public static partial class SelfTest
{
    /// <summary>
    /// The tone the process-audio self-test listens for: 7 kHz at -85 dBFS, which can't be heard (a voice device such as
    /// NVIDIA Broadcast's speakers runs at 16 kHz and drops anything above 8 kHz, so the tone stays under that).
    /// </summary>
    const double ToneHz = 7000, ToneDbfs = -85;

    /// <summary>
    /// Kairos.exe --tone &lt;seconds&gt; [device id]: a hidden helper with no window that plays the self-test's tone on the
    /// default output device (or the one given), so its process can be captured by id.
    /// </summary>
    public static int Tone(string[] args)
    {
        double seconds = args.Length > 1 && double.TryParse(args[1], System.Globalization.CultureInfo.InvariantCulture, out double s) ? s : 6;
        int at = Array.IndexOf(args, "--hz");
        double hz = at > 0 && at + 1 < args.Length && double.TryParse(args[at + 1], System.Globalization.CultureInfo.InvariantCulture, out double h) ? h : ToneHz;
        PlayTone(seconds, args.Length > 2 && args[2] != "--hz" ? args[2] : null, hz);
        return 0;
    }

    /// <summary>The self-test's tone at <paramref name="hz"/> for <paramref name="seconds"/>, on the default output device or the one given.</summary>
    static unsafe void PlayTone(double seconds, string? deviceId, double hz)
    {
        const int rate = 48000;
        float amplitude = (float)Math.Pow(10, ToneDbfs / 20);
        // Its own audio session that Windows does not remember (a mixer setting saved for this exe can't mute it), as an
        // app plays sound (PlaySound would play as "System sounds", which people often mute).
        var enumerator = (CoreAudio.IMMDeviceEnumerator)new CoreAudio.MMDeviceEnumerator();
        CoreAudio.IMMDevice device;
        Marshal.ThrowExceptionForHR(deviceId != null
            ? enumerator.GetDevice(deviceId, out device)
            : enumerator.GetDefaultAudioEndpoint(CoreAudio.Render, CoreAudio.Console, out device)); // the one DefaultRenderId names
        Guid iid = typeof(CoreAudio.IAudioClient).GUID;
        Marshal.ThrowExceptionForHR(device.Activate(ref iid, CoreAudio.ClsctxAll, IntPtr.Zero, out object activated));
        var client = (CoreAudio.IAudioClient)activated;
        IntPtr format = Marshal.AllocHGlobal(18), session = Marshal.AllocHGlobal(16);
        Marshal.WriteInt16(format, 0, 3);
        Marshal.WriteInt16(format, 2, 2);
        Marshal.WriteInt32(format, 4, rate);
        Marshal.WriteInt32(format, 8, rate * 8);
        Marshal.WriteInt16(format, 12, 8);
        Marshal.WriteInt16(format, 14, 32);
        Marshal.WriteInt16(format, 16, 0);
        Marshal.StructureToPtr(Guid.NewGuid(), session, false);
        const uint flags = 0x00080000 /* NOPERSIST */ | 0x80000000 /* AUTOCONVERTPCM */ | 0x08000000 /* SRC_DEFAULT_QUALITY */;
        Marshal.ThrowExceptionForHR(client.Initialize(0, flags, 10_000_000 /* 1 s */, 0, format, session));
        Marshal.ThrowExceptionForHR(client.GetBufferSize(out uint bufferFrames));
        Marshal.ThrowExceptionForHR(client.GetService(typeof(CoreAudio.IAudioRenderClient).GUID, out object service));
        var render = (CoreAudio.IAudioRenderClient)service;
        long total = (long)(rate * seconds), written = 0;
        client.Start();
        while (written < total)
        {
            client.GetCurrentPadding(out uint padding);
            uint free = (uint)Math.Min(bufferFrames - padding, total - written);
            if (free > 0 && render.GetBuffer(free, out IntPtr data) == 0)
            {
                float* f = (float*)data;
                for (uint i = 0; i < free; i++)
                    f[2 * i] = f[2 * i + 1] = amplitude * (float)Math.Sin(2 * Math.PI * hz * (written + i) / rate);
                render.ReleaseBuffer(free, 0);
                written += free;
            }
            Thread.Sleep(50);
        }
        Thread.Sleep(300);
        client.Stop();
        Marshal.FreeHGlobal(format);
        Marshal.FreeHGlobal(session);
    }

    /// <summary>
    /// Kairos.exe --selftest-process-audio: the own process-audio source (by process id, no window) must hear a hidden
    /// helper's tone, at the rate and level it plays, then open other running apps' sound (an app in the tray too)
    /// and say what six such captures cost. Nothing shows; the tone can't be heard.
    /// </summary>
    public static int ProcessAudio(TextWriter output)
    {
        ObsHost.Start(AppContext.BaseDirectory, SettingsStore.AppDataDir, LogDir, new VideoConfig(1920, 1080, 1920, 1080, 30));
        ProcessAudioSource.Register();
        var sources = new List<(IntPtr Source, ObsAudioCaptureCallback Callback)>();
        Process? helper = null;
        string? toneExe = null;
        try
        {
            // Windows' lists only (no names, no microphone opened): the interop the microphone's Default choice reads.
            var mics = CoreAudio.Mics();
            output.WriteLine(mics == null ? "microphones: Windows could not be asked"
                : $"microphones: {mics.Real.Count} real, {mics.HandsFree.Count} Bluetooth hands-free; default hands-free: " +
                  (mics.CommsDefault != null && mics.HandsFree.Contains(mics.CommsDefault) ? "yes" : "no"));
            (helper, toneExe) = StartTone(7);
            var tone = new ToneMeter(ToneHz);
            sources.Add(Listen(helper.Id, "tone", 10, tone));
            Thread.Sleep(5000);
            var (rate, level, other, blocks) = tone.Result();
            output.WriteLine(FormattableString.Invariant(
                $"tone: {rate:F0} frames/s in {blocks} blocks, {ToneHz / 1000:F0} kHz at {level:F1} dBFS (played at {ToneDbfs}), off-tone {other:F1} dBFS"));

            // A process's tree: a child started after its parent's capture began (a game's voice helper that starts with
            // a match) is heard in the parent's capture, or Windows fixed the tree when the capture started.
            StopTone(helper, toneExe);
            helper = null;
            var tree = new ToneMeter(ToneHz);
            sources.Add(Listen(Environment.ProcessId, "tree", 11, tree));
            Thread.Sleep(1500);
            (helper, toneExe) = StartTone(5);
            Thread.Sleep(3500);
            double late = tree.Result().Tone;
            output.WriteLine(FormattableString.Invariant($"tree: a child started after the capture: {late:F1} dBFS ({(late > ToneDbfs - 10 ? "heard" : "NOT heard")})"));

            // A process playing on a playback device that is not the default one (a game's voice chat on a headset).
            if (OtherRenderDevice() is { } elsewhere)
            {
                StopTone(helper, toneExe);
                (helper, toneExe) = StartTone(5, elsewhere);
                var away = new ToneMeter(ToneHz);
                sources.Add(Listen(helper.Id, "elsewhere", 12, away));
                Thread.Sleep(3500);
                double heard = away.Result().Tone;
                output.WriteLine(FormattableString.Invariant($"another device: {heard:F1} dBFS ({(heard > ToneDbfs - 10 ? "heard" : "NOT heard")})"));
            }
            else
                output.WriteLine("another device: none to try");

            // Other apps, from their process id: one in the tray needs no window.
            uint channel = 10 + (uint)sources.Count;
            var cpu0 = Process.GetCurrentProcess().TotalProcessorTime;
            var clock = Stopwatch.StartNew();
            foreach (string name in new[] { "Discord", "brave", "explorer", "Spotify", "steam" })
            {
                if (Process.GetProcessesByName(name).FirstOrDefault() is not { } p)
                    continue;
                sources.Add(Listen(p.Id, name, channel++, new ToneMeter(1000)));
                output.WriteLine($"opened {name} ({p.Id})");
                p.Dispose();
            }
            Thread.Sleep(10000);
            double cpu = (Process.GetCurrentProcess().TotalProcessorTime - cpu0).TotalMilliseconds / clock.Elapsed.TotalMilliseconds * 100;
            output.WriteLine(FormattableString.Invariant($"cpu with {sources.Count} process captures: {cpu:F1}% of one core"));
            bool ok = rate > 46000 && rate < 50000 && level > ToneDbfs - 10 && level < ToneDbfs + 6 && level > other + 20 && late > ToneDbfs - 10;
            output.WriteLine(ok ? "process audio ok" : "process audio: FAIL");
            return ok ? 0 : 1;
        }
        catch (Exception e)
        {
            output.WriteLine($"FAIL {e.GetType().Name}: {e.Message}");
            return 4;
        }
        finally
        {
            for (uint c = 10; c < 10 + (uint)sources.Count; c++)
                Obs.obs_set_output_source(c, IntPtr.Zero);
            foreach (var (source, callback) in sources)
            {
                Obs.obs_source_remove_audio_capture_callback(source, callback, IntPtr.Zero);
                Obs.obs_source_remove(source);
                Obs.obs_source_release(source);
            }
            ObsHost.DrainDestroyQueue();
            var leaked = ObsHost.AliveSources();
            output.WriteLine($"leaked sources after teardown: {(leaked.Count == 0 ? "none" : string.Join(", ", leaked))}");
            ObsHost.Shutdown();
            StopTone(helper, toneExe);
        }
    }

    /// <summary>
    /// Kairos.exe --selftest-limiter: a process-audio source with no process, limited as the pipeline limits it and at
    /// 200 %, handed a 1 kHz sine that peaks at +9.9 dBFS (a 7.1 game folded to stereo reached that) for 3 s: the mix must
    /// stay near -1 dBFS (0.80..0.90), never at the clip. The sound goes straight into libobs: no device plays it.
    /// </summary>
    public static unsafe int Limiter(TextWriter output)
    {
        ObsHost.Start(AppContext.BaseDirectory, SettingsStore.AppDataDir, LogDir, new VideoConfig(1920, 1080, 1920, 1080, 30));
        IntPtr audio = Obs.obs_get_audio(), source = IntPtr.Zero;
        var gate = new object();
        float peak = 0;
        AudioOutputCallback mix = (_, _, data) =>
        {
            var d = (ObsAudioData*)data;
            float* left = (float*)d->Data0, right = (float*)d->Data1; // the mix is stereo
            float loudest = 0;
            for (int i = 0; left != null && right != null && i < d->Frames; i++)
                loudest = Math.Max(loudest, Math.Max(Math.Abs(left[i]), Math.Abs(right[i])));
            lock (gate)
                peak = Math.Max(peak, loudest);
        };
        try
        {
            using (var d = new ObsData().Set("pid", 0L))
                source = Obs.obs_source_create(ProcessAudioSource.Id, "Limiter test", d.Handle, IntPtr.Zero);
            CapturePipeline.Limit(source);
            CapturePipeline.SetVolume(source, 2.0);
            Obs.obs_source_set_audio_mixers(source, 1);
            Obs.obs_set_output_source(10, source);
            Obs.audio_output_connect(audio, 0, IntPtr.Zero, mix, IntPtr.Zero);
            PushSine(source, 3, 1000, (float)Math.Pow(10, 9.9 / 20));
            Thread.Sleep(500); // the mix runs a moment behind
            float heard;
            lock (gate)
                heard = peak;
            bool ok = heard is >= 0.80f and <= 0.90f;
            output.WriteLine(FormattableString.Invariant($"limiter: +9.9 dBFS at 200 % gave a mix peak of {heard:F3} ({20 * Math.Log10(Math.Max(heard, 1e-9)):F1} dBFS)"));
            output.WriteLine(ok ? "limiter ok" : "limiter: FAIL");
            return ok ? 0 : 1;
        }
        catch (Exception e)
        {
            output.WriteLine($"FAIL {e.GetType().Name}: {e.Message}");
            return 4;
        }
        finally
        {
            Obs.audio_output_disconnect(audio, 0, mix, IntPtr.Zero);
            Obs.obs_set_output_source(10, IntPtr.Zero);
            if (source != IntPtr.Zero)
            {
                Obs.obs_source_remove(source);
                Obs.obs_source_release(source);
            }
            ObsHost.DrainDestroyQueue();
            ObsHost.Shutdown();
        }
    }

    /// <summary>A stereo sine handed to <paramref name="source"/> in real time, 10 ms at a time, timed on libobs's clock.</summary>
    static unsafe void PushSine(IntPtr source, double seconds, double hz, float amplitude)
    {
        const int rate = 48000, block = 480;
        float* data = stackalloc float[block * 2];
        ulong start = Obs.os_gettime_ns();
        var clock = Stopwatch.StartNew();
        for (long sent = 0; sent < rate * seconds; sent += block)
        {
            while (clock.Elapsed.TotalSeconds * rate < sent)
                Thread.Sleep(2);
            for (int i = 0; i < block; i++)
                data[2 * i] = data[2 * i + 1] = amplitude * (float)Math.Sin(2 * Math.PI * hz * (sent + i) / rate);
            ProcessAudioSource.Push(source, (IntPtr)data, block, start + (ulong)(sent * 1_000_000_000L / rate));
        }
    }

    /// <summary>
    /// The tone helper, hidden, under its own name (a mixer rule for "Kairos", such as a Stream Deck dial, can't mute it),
    /// playing for <paramref name="seconds"/>; give it a moment to start.
    /// </summary>
    static (Process Helper, string Exe) StartTone(double seconds, string? device = null, double hz = ToneHz, string name = "KairosTone")
    {
        string exe = Path.Combine(AppContext.BaseDirectory, name + ".exe");
        File.Copy(Environment.ProcessPath!, exe, overwrite: true);
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        foreach (string arg in new[] { "--tone", seconds.ToString(invariant), device ?? "", "--hz", hz.ToString(invariant) }.Where(a => a.Length > 0))
            start.ArgumentList.Add(arg);
        var helper = Process.Start(start)!;
        helper.PriorityClass = ProcessPriorityClass.BelowNormal;
        Thread.Sleep(700);
        return (helper, exe);
    }

    /// <summary>
    /// Kairos.exe --selftest-exclude-audio: Windows's "every process but one tree" capture (process loopback's exclude
    /// mode), which records All PC sound without Kairos. Hidden helpers play inaudible tones: A (7 kHz) and B (5 kHz) on
    /// the default device, C (6 kHz) on another device when there is one; X excludes A's process and must hear B but
    /// not A; Y excludes this process while it plays 4 kHz itself and must hear neither that nor its child helpers.
    /// Then what one look at where apps play costs (<see cref="CoreAudio.OthersPlayOffDefault"/>, on the 5 s tick).
    /// </summary>
    public static int ExcludeAudio(TextWriter output)
    {
        ObsHost.Start(AppContext.BaseDirectory, SettingsStore.AppDataDir, LogDir, new VideoConfig(1920, 1080, 1920, 1080, 30));
        ProcessAudioSource.Register();
        var sources = new List<(IntPtr Source, ObsAudioCaptureCallback Callback)>();
        var helpers = new List<(Process Helper, string Exe)>();
        try
        {
            output.WriteLine($"windows build {Environment.OSVersion.Version.Build} (exclude mode documented from {ProcessAudioSupport.ExcludeFirstBuild})");
            string? other = OtherRenderDevice();
            helpers.Add(StartTone(9, null, 7000, "KairosToneA"));
            helpers.Add(StartTone(9, null, 5000, "KairosToneB"));
            if (other != null)
                helpers.Add(StartTone(9, other, 6000, "KairosToneC"));
            ToneMeter xa = new(7000), xb = new(5000), xc = new(6000), y4 = new(4000), ya = new(7000), yb = new(5000);
            sources.Add(Listen(helpers[0].Helper.Id, "exclude A", 10, true, xa, xb, xc));
            sources.Add(Listen(Environment.ProcessId, "exclude self", 11, true, y4, ya, yb));
            var own = Task.Run(() => PlayTone(6, null, 4000));
            Thread.Sleep(6000);
            own.Wait();
            double Level(ToneMeter m) => m.Result().Tone;
            bool Heard(ToneMeter m) => Level(m) > ToneDbfs - 6 && Level(m) < ToneDbfs + 6;
            bool Silent(ToneMeter m) => Level(m) <= -110;
            output.WriteLine(FormattableString.Invariant(
                $"X (all but A): A {Level(xa):F1}, B {Level(xb):F1}, C {(other == null ? "-" : Level(xc).ToString("F1"))} dBFS"));
            output.WriteLine(FormattableString.Invariant(
                $"Y (all but Kairos): own tone {Level(y4):F1}, child A {Level(ya):F1}, child B {Level(yb):F1} dBFS"));
            output.WriteLine($"exclude spans other devices: {(other == null ? "no second device" : Level(xc) > ToneDbfs - 10 ? "yes" : "no")}");
            CoreAudio.OthersPlayOffDefault(); // the first look starts COM
            var clock = Stopwatch.StartNew();
            bool off = false;
            for (int i = 0; i < 20; i++)
                off = CoreAudio.OthersPlayOffDefault();
            output.WriteLine(FormattableString.Invariant(
                $"a look at where apps play: {clock.Elapsed.TotalMilliseconds / 20:F2} ms ({clock.Elapsed.TotalMilliseconds / 20 / 5000 * 100:F3}% of a core at one look per 5 s); an app plays on another device now: {(off ? "yes" : "no")}"));
            bool ok = Heard(xb) && Silent(xa) && Silent(y4) && Silent(ya) && Silent(yb);
            output.WriteLine(ok ? "exclude audio ok" : "exclude audio: FAIL");
            return ok ? 0 : 1;
        }
        catch (Exception e)
        {
            output.WriteLine($"FAIL {e.GetType().Name}: {e.Message}");
            return 4;
        }
        finally
        {
            for (uint c = 10; c < 10 + (uint)sources.Count; c++)
                Obs.obs_set_output_source(c, IntPtr.Zero);
            foreach (var (source, callback) in sources)
            {
                Obs.obs_source_remove_audio_capture_callback(source, callback, IntPtr.Zero);
                Obs.obs_source_remove(source);
                Obs.obs_source_release(source);
            }
            ObsHost.DrainDestroyQueue();
            ObsHost.Shutdown();
            foreach (var (helper, exe) in helpers)
                StopTone(helper, exe);
        }
    }

    /// <summary>An active playback device other than the default one, or null.</summary>
    static string? OtherRenderDevice()
    {
        var enumerator = (CoreAudio.IMMDeviceEnumerator)new CoreAudio.MMDeviceEnumerator();
        if (enumerator.EnumAudioEndpoints(CoreAudio.Render, CoreAudio.Active, out var devices) != 0)
            return null;
        string? main = CoreAudio.DefaultRenderId();
        devices.GetCount(out uint count);
        for (uint i = 0; i < count; i++)
            if (devices.Item(i, out var device) == 0 && device.GetId(out string id) == 0 && id != main)
                return id;
        return null;
    }

    static void StopTone(Process? helper, string? exe)
    {
        if (helper is { HasExited: false })
            helper.Kill();
        helper?.Dispose();
        if (exe == null)
            return;
        Thread.Sleep(300);
        try
        {
            File.Delete(exe);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// --selftest ... --audio separate: the tone must reach "Mix" and "Other sounds" and no other track (read from each
    /// libobs mix before encoding), and the saved clip must carry the track names. With playback devices as rows
    /// (--output-row: the default one, --output-device: any), the tone (on the default device, or --tone-device) must
    /// reach the row of the device it plays on and no other track, and that row's live level and mute must act on it.
    /// </summary>
    static string? SeparateAudio(CapturePipeline pipeline, AppSettings s, TextWriter output)
    {
        var (helper, exe) = StartTone(16, ToneDevice);
        IntPtr audio = Obs.obs_get_audio();
        try
        {
            string playsOn = ToneDevice ?? CoreAudio.DefaultRenderId() ?? "";
            bool anyOutput = s.Audio.Sources.Any(r => r.Kind == AudioSourceKind.Output);
            var toneRow = s.Audio.Sources.FirstOrDefault(r => r.Kind == AudioSourceKind.Output && r.Target == playsOn);
            var (withSound, onRows, _) = CoreAudio.Sound(s.Audio.Sources);
            var onOutputs = new DeviceRowPlayers().Update(onRows?.Playing, onRows?.Idle, onRows?.PlayingElsewhere, onRows?.PlayingOnMain);
            var assignment = AudioPartition.Assign(App.ProcessList.All(), withSound, new PartitionInput(0, s.Audio.Sources, App.ProcessList.SelfName, onOutputs));
            // A row's live mute and volume reach a source made after them (Other sounds gains processes any time).
            pipeline.ApplyLive(new LiveAudio(1, 1, [new("other", 0.3, true)]));
            pipeline.UpdateAudioTargets(assignment);
            var states = pipeline.OtherSourceStates();
            // (With the default playback device as a row, every app may play there: Other sounds can be empty.)
            if ((states.Count == 0 && !anyOutput) || states.Any(st => !st.Muted || Math.Abs(st.Volume - 0.3) > 0.01))
                return $"a new Other sounds source did not take the live mute/volume: {string.Join(",", states)}";
            pipeline.ApplyLive(LiveAudio.Of(s.Audio));
            output.WriteLine($"rows capturing: {string.Join(", ", pipeline.CapturingRows)}; other sounds: {string.Join(",", assignment.GetValueOrDefault("other", []))}");
            string wantedTrack = toneRow?.Label ?? TrackLayout.FileName(TrackRole.Other);
            string? why = null;
            foreach (var (name, level) in TrackTones(pipeline, audio, 4000))
            {
                output.WriteLine(FormattableString.Invariant($"track {name}: tone {level:F1} dBFS"));
                bool wanted = name == TrackLayout.FileName(TrackRole.Mix) || name == wantedTrack;
                if (wanted && level < ToneDbfs - 12)
                    why ??= $"the tone is missing from {name}";
                if (!wanted && name != TrackLayout.FileName(TrackRole.Microphone) && level > ToneDbfs - 20)
                    why ??= $"the tone leaked into {name}";
            }
            if (why != null || toneRow == null)
                return why;
            // The device row's own level and mute, live: half the volume is 6 dB down, muted is nothing.
            var live = LiveAudio.Of(s.Audio);
            LiveAudio With(double volume, bool muted) => live with { Rows = [.. live.Rows.Select(r => r.Id == toneRow.Id ? r with { Volume = volume, Muted = muted } : r)] };
            pipeline.ApplyLive(With(0.5, false));
            Thread.Sleep(600); // the mix runs a moment behind: the change heard first
            double half = TrackTones(pipeline, audio, 2500)[toneRow.Label];
            pipeline.ApplyLive(With(1, true));
            Thread.Sleep(600);
            double muted = TrackTones(pipeline, audio, 2500)[toneRow.Label];
            pipeline.ApplyLive(live);
            output.WriteLine(FormattableString.Invariant($"track {toneRow.Label}: at half volume {half:F1} dBFS, muted {muted:F1} dBFS"));
            if (Math.Abs(half - (ToneDbfs - 6)) > 2)
                return $"half volume on {toneRow.Label} gave {half:F1} dBFS, not about {ToneDbfs - 6} dBFS";
            return muted > ToneDbfs - 40 ? $"muting {toneRow.Label} left {muted:F1} dBFS" : null;
        }
        finally
        {
            StopTone(helper, exe);
        }
    }

    /// <summary>The tone's level on each track (read from each libobs mix before encoding) over <paramref name="ms"/>.</summary>
    static Dictionary<string, double> TrackTones(CapturePipeline pipeline, IntPtr audio, int ms)
    {
        var meters = new List<(int Mixer, string Name, ToneMeter Meter, AudioOutputCallback Callback)>();
        try
        {
            foreach (var track in pipeline.TrackNames.Select((name, i) => (name, i)))
            {
                var meter = new ToneMeter(ToneHz);
                AudioOutputCallback callback = (_, _, data) => meter.Add(data);
                Obs.audio_output_connect(audio, (nuint)track.i, IntPtr.Zero, callback, IntPtr.Zero);
                meters.Add((track.i, track.name, meter, callback));
            }
            Thread.Sleep(ms);
            return meters.ToDictionary(m => m.Name, m => m.Meter.Result().Tone);
        }
        finally
        {
            foreach (var (mixer, _, _, callback) in meters)
                Obs.audio_output_disconnect(audio, (nuint)mixer, callback, IntPtr.Zero);
        }
    }

    /// <summary>The device the separate-sources tone plays on (--tone-device), or null: the default one.</summary>
    static string? ToneDevice;

    /// <summary>A playback device as a row of its own track, named "Output 1", "Output 2"...</summary>
    static void AddOutputRow(AppSettings s, string device)
    {
        int n = s.Audio.Sources.Count(r => r.Kind == AudioSourceKind.Output) + 1;
        s.Audio.Sources.Add(new AudioSource { Id = $"output:test{n}", Kind = AudioSourceKind.Output, Target = device, Label = $"Output {n}" });
    }

    static (IntPtr, ObsAudioCaptureCallback) Listen(int pid, string name, uint channel, ToneMeter meter) => Listen(pid, name, channel, false, meter);

    /// <param name="exclude">Every process's sound but <paramref name="pid"/>'s tree.</param>
    static (IntPtr, ObsAudioCaptureCallback) Listen(int pid, string name, uint channel, bool exclude, params ToneMeter[] meters)
    {
        using var d = new ObsData().Set("pid", (long)pid).Set("exclude", exclude);
        IntPtr source = Obs.obs_source_create(ProcessAudioSource.Id, name, d.Handle, IntPtr.Zero);
        if (source == IntPtr.Zero)
            throw new InvalidOperationException($"could not create the process audio source for {name}");
        ObsAudioCaptureCallback callback = (_, _, audio, _) =>
        {
            foreach (var meter in meters)
                meter.Add(audio);
        };
        Obs.obs_source_add_audio_capture_callback(source, callback, IntPtr.Zero);
        Obs.obs_set_output_source(channel, source);
        return (source, callback);
    }

    /// <summary>Counts the frames libobs hands over and measures one frequency (Goertzel) on the left channel.</summary>
    sealed class ToneMeter(double hz)
    {
        readonly object _gate = new();
        readonly Stopwatch _clock = new();
        long _frames;
        int _blocks;
        double _tone, _all;

        public unsafe void Add(IntPtr audioData)
        {
            var data = (ObsAudioData*)audioData;
            int n = (int)data->Frames;
            float* left = (float*)data->Data0;
            if (n == 0 || left == null)
                return;
            double k = 2 * Math.Cos(2 * Math.PI * hz / 48000), s1 = 0, s2 = 0, energy = 0;
            for (int i = 0; i < n; i++)
            {
                double s = left[i] + k * s1 - s2;
                s2 = s1;
                s1 = s;
                energy += left[i] * (double)left[i];
            }
            double power = s1 * s1 + s2 * s2 - k * s1 * s2; // |X|^2
            lock (_gate)
            {
                if (_blocks++ == 0)
                    _clock.Start();
                _frames += n;
                _tone += 4 * power / ((double)n * n) / 2; // the tone's mean square (amplitude^2 / 2)
                _all += energy / n;
            }
        }

        /// <summary>Frames per second, the tone's level and everything else's level (dBFS of a sine's peak), and the blocks.</summary>
        public (double Rate, double Tone, double Other, int Blocks) Result()
        {
            lock (_gate)
            {
                if (_blocks < 2)
                    return (0, -200, -200, _blocks);
                double tone = _tone / _blocks, all = _all / _blocks;
                static double Db(double meanSquare) => meanSquare <= 0 ? -200 : 10 * Math.Log10(meanSquare * 2);
                return (_frames / _clock.Elapsed.TotalSeconds, Db(tone), Db(Math.Max(0, all - tone)), _blocks);
            }
        }
    }
}
