using System.Runtime.InteropServices;
using Kairos.Engine.Share;

namespace Kairos.Ui.Edit;

/// <summary>
/// The edit's added sounds heard while the preview plays: on the edit's time (on through cuts, speeds, stills and backwards
/// parts, at their own pace, as the export mixes them), on a sound output of their own beside the playing part's. A
/// below-normal thread keeps a quarter of a second mixed ahead in 50 ms pieces; the preview makes one when it starts playing
/// an edit that has added sounds, and drops it when it stops.
/// </summary>
sealed class AddedSoundPlayer : IDisposable
{
    const double Ahead = 0.25;
    const int PieceFrames = ClipPlayback.SampleRate / 20;

    readonly AutoResetEvent _wake = new(false);
    /// <summary>Silence instead (the measuring harness and tests), as it was when this was made.</summary>
    readonly bool _mute = PlayerSession.Muted;
    volatile IReadOnlyList<PlacedSound> _sounds;
    volatile bool _stop, _go, _started;
    volatile SoundOut? _out;

    /// <param name="from">The edit time it starts at: mixed ahead from there at once, heard from <see cref="Go"/>.</param>
    public AddedSoundPlayer(IReadOnlyList<PlacedSound> sounds, double from)
    {
        _sounds = sounds;
        From = from;
        new Thread(Run) { IsBackground = true, Name = "Kairos added sounds", Priority = ThreadPriority.BelowNormal }.Start();
    }

    /// <summary>Where it starts on the edit's time.</summary>
    public double From { get; }

    /// <summary>The sounds as they are now (a level or a place changed while playing): heard from the next piece on.</summary>
    public IReadOnlyList<PlacedSound> Sounds { get => _sounds; set => _sounds = value; }

    /// <summary>It was told to be heard.</summary>
    public bool Going => _go;

    /// <summary>Its sound output is running (<see cref="Heard"/> moves).</summary>
    public bool Started => _started;

    /// <summary>The edit time being heard now.</summary>
    public double Heard => From + (_started && _out is { } output ? output.PlayedSeconds : 0);

    /// <summary>The sound is heard from now on (as soon as a little is mixed).</summary>
    public void Go()
    {
        _go = true;
        Wake();
    }

    void Wake()
    {
        try
        {
            _wake.Set();
        }
        catch (ObjectDisposedException)
        {
            // Its thread has ended (no sound output).
        }
    }

    void Run()
    {
        try
        {
            using var output = new SoundOut(ClipPlayback.SampleRate, 2, _mute);
            using var mixer = new PlacedSoundMixer();
            _out = output;
            var sum = new float[PieceFrames * 2];
            var pcm = new byte[PieceFrames * ClipPlayback.BytesPerFrame];
            double mixed = From;
            float limit = 1;
            while (!_stop)
            {
                if (output.WrittenSeconds - (_started ? output.PlayedSeconds : 0) < Ahead)
                {
                    Array.Clear(sum);
                    mixer.Add(_sounds, mixed, sum);
                    SoundRamps.Limit(sum, ref limit); // loud sounds together are turned down, not clipped
                    var samples = MemoryMarshal.Cast<byte, short>(pcm.AsSpan());
                    for (int i = 0; i < sum.Length; i++)
                        samples[i] = (short)Math.Clamp(MathF.Round(sum[i]), short.MinValue, short.MaxValue);
                    output.Write(pcm);
                    mixed += PieceFrames / (double)ClipPlayback.SampleRate;
                }
                else if (_go && !_started)
                {
                    output.Start();
                    _started = true;
                }
                else
                    _wake.WaitOne(20);
            }
        }
        catch (Exception e) when (e is ShareException or IOException or InvalidOperationException)
        {
            // No sound output, or a file that cannot be read: the clip plays on without its added sounds.
            Engine.ObsLog.Warn("editor: added sounds not heard: " + e.GetType().Name);
        }
        finally
        {
            _out = null;
            _wake.Dispose();
        }
    }

    /// <summary>Stops it; its thread lets go of the sound output and the files (within a piece).</summary>
    public void Dispose()
    {
        _stop = true;
        Wake();
    }
}
