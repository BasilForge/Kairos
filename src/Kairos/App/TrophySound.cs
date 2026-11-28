using System.IO;
using System.Media;
using Kairos.Engine.Trophies;

namespace Kairos.App;

/// <summary>
/// A trophy's sound: the tier's own from the trophy theme (taken from another trophy notifier, see
/// <see cref="TrophyTheme"/>), else Kairos's own bell chimes (no sound files shipped).
/// </summary>
public static class TrophySound
{
    static readonly Lazy<byte[]> BuiltIn = new(BuildTrophy), BuiltInPlatinum = new(BuildPlatinum);
    static SoundPlayer? _player;

    /// <summary>The tier's sound: the theme's, else the built-in bells (its length is the capture's mute, <see cref="SaveSound.MuteMs"/>).</summary>
    public static byte[] Of(TrophyTier tier) => SaveSound.ReadValid(TrophyTheme.SoundPath(tier)) ?? Own(tier);

    static byte[] Own(TrophyTier tier) => tier == TrophyTier.Platinum ? BuiltInPlatinum.Value : BuiltIn.Value;

    /// <summary>Plays <paramref name="wav"/> (<see cref="Of"/>) asynchronously, cutting off one still playing.</summary>
    public static void Play(TrophyTier tier, byte[] wav)
    {
        _player?.Dispose();
        _player = new SoundPlayer(new MemoryStream(wav));
        try
        {
            _player.Play();
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException)
        {
            // Its body is damaged: the built-in one
            _player.Dispose();
            _player = new SoundPlayer(new MemoryStream(Own(tier)));
            _player.Play();
        }
    }

    /// <summary>Two bright bell notes a fifth apart, rising.</summary>
    static byte[] BuildTrophy()
    {
        var mix = new double[(int)(48000 * 1.1)];
        Chime.AddBell(mix, 1046.50, 1.0, 0.00, decay: 0.32); // C6
        Chime.AddBell(mix, 1567.98, 0.9, 0.09, decay: 0.36); // G6
        return Chime.ToWav(mix, 48000, 0.32);
    }

    /// <summary>A four-note rising arpeggio that rings longer.</summary>
    static byte[] BuildPlatinum()
    {
        var mix = new double[(int)(48000 * 1.8)];
        Chime.AddBell(mix, 1046.50, 1.0, 0.00, decay: 0.45); // C6
        Chime.AddBell(mix, 1318.51, 0.9, 0.11, decay: 0.45); // E6
        Chime.AddBell(mix, 1567.98, 0.9, 0.22, decay: 0.5);  // G6
        Chime.AddBell(mix, 2093.00, 0.8, 0.33, decay: 0.6);  // C7
        return Chime.ToWav(mix, 48000, 0.32);
    }
}
