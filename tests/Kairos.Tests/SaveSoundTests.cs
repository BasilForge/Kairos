using Kairos.App;
using Kairos.Engine.Audio;
using Kairos.Settings;

namespace Kairos.Tests;

public static class SaveSoundTests
{
    static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share");

    static string Temp() => Path.Combine(Path.GetTempPath(), "kairos-sound-" + Guid.NewGuid().ToString("N") + ".wav");

    [Test]
    public static void The_built_in_sound_keeps_its_mute()
    {
        Assert.Equal(650, SaveSound.MuteMs(null), "no sound of the user's");
    }

    [Test]
    public static void A_long_file_becomes_two_seconds_and_mutes_that_long()
    {
        TestFfmpeg.Load();
        string path = Temp();
        try
        {
            Assert.True(SaveSound.Import(Path.Combine(Fixtures, "clip-h264.mp4"), path), "a clip's sound is taken");
            byte[]? wav = SaveSound.ReadValid(path);
            Assert.True(wav != null, "a playable WAV");
            int ms = SaveSound.MuteMs(wav);
            Assert.True(ms is >= 1500 and <= 2100, $"mute {ms} ms");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public static void A_file_with_no_sound_leaves_the_old_one()
    {
        TestFfmpeg.Load();
        string path = Temp(), bad = Temp();
        try
        {
            File.WriteAllText(bad, "not sound");
            File.WriteAllText(path, "old");
            Assert.True(!SaveSound.Import(bad, path), "refused");
            Assert.Equal("old", File.ReadAllText(path), "the old one stays");
        }
        finally
        {
            File.Delete(path);
            File.Delete(bad);
        }
    }

    [Test]
    public static void A_damaged_or_missing_file_means_the_built_in_sound()
    {
        string path = Temp();
        Assert.True(SaveSound.ReadValid(path) == null, "missing");
        File.WriteAllText(path, new string('x', 100));
        Assert.True(SaveSound.ReadValid(path) == null, "damaged");
        File.Delete(path);
    }

    [Test]
    public static void All_pc_sound_leaves_kairos_out_only_where_it_records_the_same()
    {
        bool was = ProcessAudioSupport.ExcludeAvailable;
        try
        {
            ProcessAudioSupport.ExcludeAvailable = true;
            ProcessAudioSupport.ExcludeFailed = false;
            var a = new AudioSettings();
            int asked = 0;
            bool Off() { asked++; return false; }
            bool On() { asked++; return true; }
            Assert.True(ProcessAudioSupport.WithoutKairos(a, Off, Off), "the default device, nothing elsewhere");
            Assert.True(!ProcessAudioSupport.WithoutKairos(a, Off, On), "an app plays on another device");
            asked = 0;
            Assert.True(!ProcessAudioSupport.WithoutKairos(a, On, On), "spatial sound is on: Windows leaves a game's voices out, the device keeps them");
            Assert.Equal(1, asked, "the other devices are not asked then");
            asked = 0;
            Assert.True(!ProcessAudioSupport.WithoutKairos(new AudioSettings { SystemDevice = "{0.0.0.00000000}.{sam}" }, On, On), "a chosen device");
            Assert.True(!ProcessAudioSupport.WithoutKairos(new AudioSettings { Layout = AudioLayout.Separate }, On, On), "separate sources");
            Assert.True(!ProcessAudioSupport.WithoutKairos(new AudioSettings { System = false }, On, On), "no system sound");
            ProcessAudioSupport.ExcludeFailed = true;
            Assert.True(!ProcessAudioSupport.WithoutKairos(a, On, On), "failed this session");
            ProcessAudioSupport.ExcludeFailed = false;
            ProcessAudioSupport.ExcludeAvailable = false;
            Assert.True(!ProcessAudioSupport.WithoutKairos(a, On, On), "a Windows before build 20348");
            Assert.Equal(0, asked, "Windows is not asked when an earlier condition already says no");
        }
        finally
        {
            ProcessAudioSupport.ExcludeAvailable = was;
            ProcessAudioSupport.ExcludeFailed = false;
        }
    }
}
