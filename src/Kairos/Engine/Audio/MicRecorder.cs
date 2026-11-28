using System.Runtime.InteropServices;
using static Kairos.Engine.Audio.CoreAudio;

namespace Kairos.Engine.Audio;

/// <summary>What records a voice-over into a file (the editor's tests stand in for it: they open no microphone).</summary>
public interface IMicRecorder
{
    /// <summary>
    /// Records into <paramref name="file"/> from now on; a <see cref="MicException"/> when no microphone opens. It waits for
    /// the device (seconds, for a Bluetooth one): never called on the window's thread.
    /// </summary>
    void Start(string file);

    /// <summary>How much is recorded so far, and after <see cref="Stop"/> how long the take is.</summary>
    double Seconds { get; }

    /// <summary>How loud the microphone is now, 0..1.</summary>
    float Level { get; }

    /// <summary>The recording ended by itself (the microphone went away): <see cref="Stop"/> gives what it has.</summary>
    bool Ended { get; }

    /// <summary>Ends the recording: the file, or null when nothing was recorded.</summary>
    string? Stop();
}

/// <summary>No microphone opened: there is none, or (<see cref="Blocked"/>) Windows does not let apps use it.</summary>
public sealed class MicException(bool blocked, string message) : Exception(message)
{
    public bool Blocked { get; } = blocked;
}

/// <summary>A 16-bit PCM WAV written as it comes: its header first, the two lengths in it set right when it is closed.</summary>
sealed class WavWriter : IDisposable
{
    readonly FileStream _file;
    readonly int _frameBytes;
    long _bytes;

    public WavWriter(string path, int rate, int channels)
    {
        _frameBytes = channels * 2;
        _file = File.Create(path);
        using var w = new BinaryWriter(_file, System.Text.Encoding.ASCII, leaveOpen: true);
        w.Write("RIFF"u8);
        w.Write(36);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1); // PCM
        w.Write((short)channels);
        w.Write(rate);
        w.Write(rate * _frameBytes);
        w.Write((short)_frameBytes);
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(0);
    }

    public long Frames => _bytes / _frameBytes;

    public void Write(ReadOnlySpan<byte> pcm)
    {
        _file.Write(pcm);
        _bytes += pcm.Length;
    }

    public void Dispose()
    {
        Span<byte> length = stackalloc byte[4];
        BitConverter.TryWriteBytes(length, (uint)(36 + _bytes));
        _file.Position = 4;
        _file.Write(length);
        BitConverter.TryWriteBytes(length, (uint)_bytes);
        _file.Position = 40;
        _file.Write(length);
        _file.Dispose();
    }
}

/// <summary>
/// The microphone into a 48 kHz 16-bit one-channel WAV, through Windows's shared mode (Windows turns the device's own
/// format into this one) on a thread of its own. It opens the device <paramref name="device"/> names (the one Kairos's
/// Audio page has: <see cref="MicChoice.Heard"/>); none named, or that one gone: the one Windows gives for talking, as the
/// recorder's Default does. It changes nothing in Windows.
/// </summary>
public sealed class MicRecorder(Func<string?> device) : IMicRecorder
{
    public const int SampleRate = 48000;

    Thread? _thread;
    ManualResetEventSlim? _stop;
    volatile MicException? _failed;
    string _file = "";
    long _frames;
    volatile float _level;

    public double Seconds => Interlocked.Read(ref _frames) / (double)SampleRate;

    public float Level => _level;

    public bool Ended => _thread is { IsAlive: false };

    public void Start(string file)
    {
        if (_thread != null)
            return; // recording already
        (_file, _failed, _level) = (file, null, 0);
        Interlocked.Exchange(ref _frames, 0);
        string? id = device();
        var stop = _stop = new ManualResetEventSlim();
        using var opened = new ManualResetEventSlim();
        var thread = new Thread(() => Run(file, id, stop, opened)) { IsBackground = true, Name = "Voice-over", Priority = ThreadPriority.AboveNormal };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        // Opening a device takes Windows a moment (a Bluetooth one, seconds); one that never answers is no microphone.
        if (!opened.Wait(TimeSpan.FromSeconds(5)))
            _failed = new MicException(false, "the microphone did not open");
        if (_failed is not { } failed)
        {
            _thread = thread;
            return;
        }
        stop.Set();
        if (thread.Join(2000))
            stop.Dispose();
        TryDelete(file);
        throw failed;
    }

    public string? Stop()
    {
        if (_thread is not { } thread)
            return null;
        _thread = null;
        _stop!.Set();
        // A thread still in a call to Windows keeps its stop signal (it ends on its own; disposing it under it would throw).
        if (thread.Join(2000))
            _stop.Dispose();
        _level = 0;
        if (Interlocked.Read(ref _frames) > 0)
            return _file;
        TryDelete(_file);
        return null;
    }

    static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    unsafe void Run(string file, string? id, ManualResetEventSlim stop, ManualResetEventSlim opened)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? mic = null;
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        bool recording = false;
        using var ready = new AutoResetEvent(false);
        void Opened()
        {
            try
            {
                opened.Set();
            }
            catch (ObjectDisposedException)
            {
                // Start gave up waiting.
            }
        }
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (id is null or "" or "default" || enumerator.GetDevice(id, out mic) != 0)
                Check(enumerator.GetDefaultAudioEndpoint(Capture, Communications, out mic), "no microphone");
            Guid iid = typeof(IAudioClient).GUID;
            Check(mic!.Activate(ref iid, ClsctxAll, IntPtr.Zero, out object activated), "Activate");
            client = (IAudioClient)activated;
            IntPtr format = Marshal.AllocHGlobal(18); // WAVEFORMATEX
            try
            {
                Marshal.WriteInt16(format, 0, 1);              // PCM
                Marshal.WriteInt16(format, 2, 1);              // one channel
                Marshal.WriteInt32(format, 4, SampleRate);
                Marshal.WriteInt32(format, 8, SampleRate * 2); // bytes per second
                Marshal.WriteInt16(format, 12, 2);             // block align
                Marshal.WriteInt16(format, 14, 16);
                Marshal.WriteInt16(format, 16, 0);
                const uint flags = 0x00040000 /* EVENTCALLBACK */ | 0x80000000 /* AUTOCONVERTPCM */ | 0x08000000 /* SRC_DEFAULT_QUALITY */;
                Check(client.Initialize(0 /* shared */, flags, 1_000_000 /* 100 ms */, 0, format, IntPtr.Zero), "Initialize");
            }
            finally
            {
                Marshal.FreeHGlobal(format);
            }
            Check(client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()), "SetEventHandle");
            Check(client.GetService(typeof(IAudioCaptureClient).GUID, out object service), "GetService");
            capture = (IAudioCaptureClient)service;
            if (stop.IsSet)
                return; // Start gave up waiting: no take, no file
            using var wav = new WavWriter(file, SampleRate, 1);
            Check(client.Start(), "Start");
            recording = true;
            Opened();

            byte[] silence = [];
            var waits = new WaitHandle[] { stop.WaitHandle, ready };
            while (WaitHandle.WaitAny(waits, 200) != 0)
            {
                int hr;
                while ((hr = capture.GetNextPacketSize(out uint next)) == 0 && next > 0)
                {
                    if ((hr = capture.GetBuffer(out IntPtr data, out uint frames, out uint bufferFlags, out _, out _)) != 0)
                        break;
                    int bytes = (int)frames * 2;
                    if ((bufferFlags & 0x2 /* SILENT */) != 0)
                    {
                        if (silence.Length < bytes)
                            silence = new byte[bytes];
                        wav.Write(silence.AsSpan(0, bytes));
                        _level *= 0.8f;
                    }
                    else
                    {
                        wav.Write(new ReadOnlySpan<byte>((void*)data, bytes));
                        int peak = 0;
                        foreach (short sample in new ReadOnlySpan<short>((void*)data, (int)frames))
                            peak = Math.Max(peak, Math.Abs((int)sample));
                        _level = Math.Max(peak / 32768f, _level * 0.8f); // falls back over a few packets: a meter, not a flicker
                    }
                    capture.ReleaseBuffer(frames);
                    Interlocked.Add(ref _frames, frames);
                }
                Check(hr, "GetNextPacketSize"); // the device went away: the take ends with what it has
            }
            client.Stop();
        }
        catch (Exception e) when (e is MicException or COMException or InvalidCastException or IOException or UnauthorizedAccessException)
        {
            // Whatever goes wrong ends this take (said by Start when nothing was recording yet): never Kairos.
            if (!recording)
                _failed = e as MicException ?? new MicException(e is COMException { HResult: AccessDenied }, e.Message);
            ObsLog.Warn($"voice-over: {e.GetType().Name}: {e.Message}");
        }
        finally
        {
            foreach (object? com in new object?[] { capture, client, mic, enumerator })
                if (com != null)
                    Marshal.ReleaseComObject(com);
            Opened(); // a failure too: Start reads why
        }
    }

    /// <summary>E_ACCESSDENIED is Windows's microphone privacy switch (off for desktop apps): told apart from "no microphone".</summary>
    static void Check(int hr, string what)
    {
        if (hr < 0)
            throw new MicException(hr == AccessDenied, $"{what} failed (0x{hr:X8})");
    }

    const int AccessDenied = unchecked((int)0x80070005);
}
