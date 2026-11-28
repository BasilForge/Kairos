using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Kairos.Native;

namespace Kairos.Engine.Audio;

/// <summary>
/// The libobs source type <see cref="Id"/>: one process's own sound (<see cref="ProcessLoopback"/>), set by the "pid"
/// setting and moved to another process with obs_source_update. Registered once, after libobs starts.
/// </summary>
public static unsafe class ProcessAudioSource
{
    public const string Id = "kairos_process_audio";

    static IntPtr _id, _name;

    /// <summary>struct obs_source_audio (obs.h).</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct SourceAudio
    {
        public IntPtr Data0, Data1, Data2, Data3, Data4, Data5, Data6, Data7;
        public uint Frames;
        public int Speakers;
        public int Format;
        public uint SamplesPerSec;
        public ulong Timestamp;
    }

    public static void Register()
    {
        if (_id != IntPtr.Zero)
            return;
        _id = Marshal.StringToCoTaskMemUTF8(Id);      // libobs keeps the pointer: never freed
        _name = Marshal.StringToCoTaskMemUTF8("Process audio");
        var info = new ObsSourceInfo
        {
            Id = _id,
            Type = 0,                // OBS_SOURCE_TYPE_INPUT
            OutputFlags = 1u << 1,   // OBS_SOURCE_AUDIO
            GetName = &GetName,
            Create = &Create,
            Destroy = &Destroy,
            Update = &Update,
        };
        Obs.obs_register_source_s((IntPtr)(&info), (nuint)sizeof(ObsSourceInfo));
    }

    /// <summary>How long a capture that failed <paramref name="failures"/> times before waits to be tried again: 2, 4, 8 … 60 s.</summary>
    internal static TimeSpan RetryAfter(int failures) => TimeSpan.FromSeconds(Math.Min(60, 2 << Math.Min(failures, 5)));

    /// <summary>
    /// A process's sound cannot be captured: two of its captures in a row failed, and the one now does not run (it failed
    /// too, or is being tried again). One failure (a device switch) never counts. <paramref name="failedBefore"/>: the
    /// failed captures in a row before the one now.
    /// </summary>
    internal static bool FailingAfter(int failedBefore, bool started, bool failed) =>
        !(started && !failed) && failedBefore + (failed ? 1 : 0) >= 2;

    /// <summary>Each source's state by its libobs source (libobs may destroy a source on its own thread).</summary>
    static readonly ConcurrentDictionary<IntPtr, State> States = new();

    /// <summary>The source's process sound cannot be captured (<see cref="FailingAfter"/>); false for a source not of this type.</summary>
    public static bool Failing(IntPtr source) => States.TryGetValue(source, out var state) && state.Failing;

    /// <summary>Sound handed to the source as its capture would (the limiter's self-test: no process, no device).</summary>
    internal static void Push(IntPtr source, IntPtr data, uint frames, ulong timestamp) => States[source].Output(data, frames, timestamp);

    /// <summary>One source's state: its libobs source and the capture of its current process.</summary>
    sealed class State(IntPtr source)
    {
        public readonly IntPtr Source = source;
        public ProcessLoopback? Capture;
        public uint Pid;
        /// <summary>Every process's sound but <see cref="Pid"/>'s tree (<see cref="ProcessLoopback"/>).</summary>
        public bool Exclude;
        int _failures;
        /// <summary>The captures of this process that failed in a row before the one now.</summary>
        int _inARow;
        DateTime _retryAt;

        public bool Failing => Pid != 0 && FailingAfter(_inARow, Capture?.Started == true, Capture?.Error != null);

        /// <summary>
        /// Captures <paramref name="pid"/> (asked every 2 s). A capture that failed or stopped is tried again for the same
        /// process after 2, 4, 8 … up to 60 s, never on every ask (each try is a thread and a line in the log).
        /// </summary>
        public void Target(uint pid, bool exclude = false)
        {
            var now = DateTime.UtcNow;
            if (pid == Pid && exclude == Exclude)
            {
                if (Capture is { Started: true, Error: null })
                    _inARow = _failures = 0; // it runs: the failures before it are over (a later one is tried again in 2 s, not 60)
                if (Capture?.Error == null || now < _retryAt)
                    return; // the same process: its capture runs, or waits to be tried again
                _failures++;
                _inARow++;
            }
            else
            {
                _failures = 0;
                _inARow = 0;
            }
            _retryAt = now + RetryAfter(_failures);
            Capture?.Dispose();
            Capture = null;
            Pid = pid;
            Exclude = exclude;
            if (pid != 0)
                Capture = new ProcessLoopback(pid, Output, exclude);
        }


        internal void Output(IntPtr data, uint frames, ulong timestamp)
        {
            var audio = new SourceAudio
            {
                Data0 = data,
                Frames = frames,
                Speakers = ObsConst.SpeakersStereo,
                Format = 4, // AUDIO_FORMAT_FLOAT (interleaved)
                SamplesPerSec = ProcessLoopback.SampleRate,
                Timestamp = timestamp,
            };
            Obs.obs_source_output_audio(Source, (IntPtr)(&audio));
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static IntPtr GetName(IntPtr typeData) => _name;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static IntPtr Create(IntPtr settings, IntPtr source)
    {
        try
        {
            var state = new State(source);
            state.Target((uint)Obs.obs_data_get_int(settings, "pid"), Obs.obs_data_get_bool(settings, "exclude"));
            States[source] = state;
            return GCHandle.ToIntPtr(GCHandle.Alloc(state));
        }
        catch (Exception e)
        {
            ObsLog.Error($"process audio: {e}");
            return IntPtr.Zero; // libobs then does not create the source
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Destroy(IntPtr data)
    {
        try
        {
            var handle = GCHandle.FromIntPtr(data);
            var state = (State)handle.Target!;
            States.TryRemove(KeyValuePair.Create(state.Source, state));
            state.Target(0);
            handle.Free();
        }
        catch (Exception e)
        {
            ObsLog.Error($"process audio: {e}");
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Update(IntPtr data, IntPtr settings)
    {
        try
        {
            ((State)GCHandle.FromIntPtr(data).Target!).Target((uint)Obs.obs_data_get_int(settings, "pid"), Obs.obs_data_get_bool(settings, "exclude"));
        }
        catch (Exception e)
        {
            ObsLog.Error($"process audio: {e}");
        }
    }
}
