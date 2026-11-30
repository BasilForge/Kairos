using System.Text;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kairos.App;
using Kairos.Engine.Filters;
using Kairos.Settings;
using Kairos.Ui;

namespace Kairos.Tests;

/// <summary>The game filters: looks and presets, reading a game's program, the anti-cheat guard, the files beside a game and the card.</summary>
public static class GameFiltersTests
{
    static string Temp(string name) => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "kairos-tests", name + "-" + Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>A program as far as the filters read one: an MZ header, the PE signature with its machine, then bytes carrying <paramref name="text"/>.</summary>
    static string FakeExe(string folder, string name, bool is64, string text)
    {
        var bytes = new byte[0x40 + 6];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BitConverter.GetBytes(0x40).CopyTo(bytes, 0x3C);
        "PE\0\0"u8.ToArray().CopyTo(bytes, 0x40);
        BitConverter.GetBytes((ushort)(is64 ? 0x8664 : 0x014C)).CopyTo(bytes, 0x44);
        string path = Path.Combine(folder, name);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(path, [.. bytes, .. new byte[3000], .. Encoding.ASCII.GetBytes(text), .. new byte[100]]);
        return path;
    }

    /// <summary>Kairos's filters folder as the tests make it: two small DLLs and an effect file.</summary>
    static string FakeAssets()
    {
        string assets = Temp("assets");
        File.WriteAllText(Path.Combine(assets, "KairosFilters64.dll"), "our 64-bit copy");
        File.WriteAllText(Path.Combine(assets, "KairosFilters32.dll"), "our 32-bit copy");
        File.WriteAllText(Path.Combine(assets, "Kairos.fx"), "technique Kairos {}");
        return assets;
    }

    static Dictionary<string, string> Snapshot(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(folder, f), f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))));

    [Test]
    public static void Looks_scale_with_the_strength_and_the_preset_holds_them_for_the_effect()
    {
        var vivid = FilterValues.Of(FilterLook.Vivid);
        Assert.Equal(new FilterValues(40, 45, 20, 15, 0), vivid, "Vivid as made at the middle of the bar");
        Assert.Equal(new FilterValues(80, 90, 40, 30, 0), FilterValues.Of(FilterLook.Vivid, 100), "the bar's end: twice as much");
        Assert.Equal(new FilterValues(0, 0, 0, 0, 0), FilterValues.Of(FilterLook.Retro, 0), "the bar's start: nothing");
        Assert.Equal(100, FilterValues.Of(FilterLook.Sharp, 100).Sharpness, "never past a value's range");
        Assert.True(FilterValues.Of(FilterLook.Warm).Warmth > 0 && FilterValues.Of(FilterLook.Cool).Warmth < 0, "warm and cool tint opposite ways");
        Assert.True(FilterValues.Of(FilterLook.Bright).Brightness > 0, "Bright opens a dark game up");
        Assert.True(FilterValues.Of(FilterLook.Retro, edges: true).Edges, "smooth edges is no part of a look");
        Assert.Equal(FilterLook.Vivid, FilterValues.Start, "a new game starts on Vivid (the owner's choice)");
        string preset = FilterValues.Of(FilterLook.Retro).PresetText();
        Assert.True(preset.Contains("Techniques=Kairos@Kairos.fx\r\n"), "edges off: the look alone");
        Assert.True(preset.Contains("Sharpness=0.15") && preset.Contains("Vibrance=-0.35") && preset.Contains("Warmth=0.30") && preset.Contains("Fade=0.40")
                    && preset.Contains("Vignette=0.40"), "each percent / 100, with a dot");
        Assert.True(vivid with { Edges = true } is var e && e.PresetText().Contains("Techniques=KairosEdges@Kairos.fx,Kairos@Kairos.fx"), "edges first, then the look");
        Assert.Equal(new FilterValues(100, -100, 0, 100, -100, false, 100, 0, 100, 100, 0, 100, -100, 100),
            new FilterValues(150, -300, -5, 101, -101, false, 120, -3, 140, 130, -2, 101, -150, 200).Clamped(), "each value in its range");
        Assert.Equal(75, FilterValues.StrengthFromScreen(75), "the screen's 75 % is Vivid at 75");
        Assert.Equal(FilterValues.Middle, FilterValues.StrengthFromScreen(50), "the screen's own colours: Vivid as made");
    }

    [Test]
    public static void The_new_looks_are_made_as_approved()
    {
        Assert.Equal(new FilterValues(35, 25, 35, 0, 5, false, 0, 0, 0, 50, 15, 30, 0, 0), FilterValues.Of(FilterLook.Hdr), "HDR as on the owner's sheets");
        Assert.Equal(new FilterValues(0, 0, 0, 0, 0), FilterValues.Of(FilterLook.Night, 0), "the bar's start: nothing");
        Assert.Equal(100, FilterValues.Of(FilterLook.Dreamy, 100).Glow, "never past a value's range");
    }

    [Test]
    public static void Each_look_is_in_one_group()
    {
        var groups = Enum.GetValues<LookGroup>();
        foreach (FilterLook? look in Enum.GetValues<FilterLook>().Select(l => (FilterLook?)l).Prepend(null))
            Assert.Equal(1, groups.Count(g => LookGroups.In(g).Contains(look)), $"{look?.ToString() ?? "Original"} is in one group");
        Assert.Equal(8, LookGroups.In(LookGroup.Kairos).Count, "the Kairos group: Original and the 7 looks of before");
        Assert.Equal(null, LookGroups.In(LookGroup.Kairos)[0], "Original first");
        Assert.True(groups.All(g => LookGroups.In(g).Count <= 8), "each group fits beside the picture");
        Assert.Equal(LookGroup.Cinematic, LookGroups.Of(FilterLook.Film), "Film is cinematic");
        Assert.Equal(LookGroup.Kairos, LookGroups.Of(null), "Original is in the Kairos group");
    }

    [Test]
    public static void The_preset_carries_the_new_values()
    {
        string preset = FilterValues.Of(FilterLook.Film).PresetText();
        Assert.True(preset.Contains("Filmic=0.45\r\n") && preset.Contains("Grain=0.25\r\n") && preset.Contains("Tone=0.25\r\n"), preset);
    }

    /// <summary>A picture of three flat stripes (grey, a dull red, a dark blue) with a sharp bright line, BGRA.</summary>
    static byte[] Stripes(int width, int height)
    {
        var bgra = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                (byte r, byte g, byte b) = x == width / 2 ? ((byte)230, (byte)230, (byte)230) : y < height / 3 ? ((byte)128, (byte)128, (byte)128)
                    : y < 2 * height / 3 ? ((byte)150, (byte)90, (byte)80) : ((byte)30, (byte)40, (byte)70);
                int i = (y * width + x) * 4;
                (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]) = (b, g, r, 255);
            }
        return bgra;
    }

    static (double R, double G, double B) Mean(byte[] bgra, int width, int x0, int y0, int x1, int y1)
    {
        double r = 0, g = 0, b = 0;
        int n = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++, n++)
            {
                int i = (y * width + x) * 4;
                (b, g, r) = (b + bgra[i], g + bgra[i + 1], r + bgra[i + 2]);
            }
        return (r / n, g / n, b / n);
    }

    [Test]
    public static void The_preview_draws_each_look_as_the_effect_does()
    {
        const int w = 64, h = 48;
        var picture = Stripes(w, h);
        Assert.True(FilterPreview.Apply(picture, w, h, default).SequenceEqual(picture), "all 0: the picture as it was");
        var red = Mean(picture, w, 4, 20, 20, 28);
        var vivid = Mean(FilterPreview.Apply(picture, w, h, FilterValues.Of(FilterLook.Vivid)), w, 4, 20, 20, 28);
        Assert.True(vivid.R - vivid.B > red.R - red.B + 5, $"Vivid livens the dull red ({red} to {vivid})");
        var grey = Mean(picture, w, 4, 4, 20, 12);
        var warm = Mean(FilterPreview.Apply(picture, w, h, FilterValues.Of(FilterLook.Warm)), w, 4, 4, 20, 12);
        var cool = Mean(FilterPreview.Apply(picture, w, h, FilterValues.Of(FilterLook.Cool)), w, 4, 4, 20, 12);
        Assert.True(warm.R > warm.B + 10 && cool.B > cool.R + 10 && Math.Abs(grey.R - grey.B) < 1, $"warm towards amber, cool towards blue ({warm}, {cool})");
        var dark = Mean(picture, w, 4, 38, 20, 46);
        var bright = Mean(FilterPreview.Apply(picture, w, h, FilterValues.Of(FilterLook.Bright)), w, 4, 38, 20, 46);
        Assert.True(bright.B > dark.B + 5, $"Bright lifts the dark blue ({dark} to {bright})");
        var vignetted = FilterPreview.Apply(picture, w, h, new FilterValues(0, 0, 0, 0, 0, Vignette: 100));
        Assert.True(Mean(vignetted, w, 0, 0, 3, 3).R < Mean(picture, w, 0, 0, 3, 3).R - 20 && Math.Abs(Mean(vignetted, w, 26, 20, 30, 24).R - Mean(picture, w, 26, 20, 30, 24).R) < 1,
            "a vignette darkens the corners only");
        var sharp = FilterPreview.Apply(picture, w, h, FilterValues.Of(FilterLook.Sharp, 100));
        Assert.True(sharp[(10 * w + w / 2 - 1) * 4] < picture[(10 * w + w / 2 - 1) * 4], "sharpening darkens beside the bright line");
        var sample = FilterPreview.Sample(320, 180);
        Assert.True(sample.Length == 320 * 180 * 4 && sample.Where((_, i) => i % 4 == 2).Distinct().Count() > 40, "the made-up scene has many shades");
    }

    /// <summary>A picture drawn pixel by pixel, BGRA.</summary>
    static byte[] Picture(int width, int height, Func<int, int, (byte R, byte G, byte B)> at)
    {
        var bgra = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                var (r, g, b) = at(x, y);
                int i = (y * width + x) * 4;
                (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]) = (b, g, r, 255);
            }
        return bgra;
    }

    [Test]
    public static void Each_new_step_does_its_own_thing()
    {
        const int w = 128, h = 96;
        static (byte, byte, byte) Grey(byte v) => (v, v, v);
        static byte[] Through(byte[] picture, FilterValues values) => FilterPreview.Apply(picture, w, h, values);
        var none = new FilterValues(0, 0, 0, 0, 0);

        Assert.True(Through(Picture(w, h, (_, _) => Grey(13)), none with { Filmic = 100 })[1] <= 12, "filmic deepens a near black");
        byte nearWhite = Through(Picture(w, h, (_, _) => Grey(242)), none with { Filmic = 100 })[1];
        Assert.True(nearWhite >= 240 && nearWhite <= 255, $"filmic keeps a near white below clipping ({nearWhite})");

        var block = Picture(w, h, (x, y) => x is >= 56 and < 72 && y is >= 40 and < 56 ? Grey(255) : Grey(0));
        var glowing = Through(block, none with { Glow = 100 });
        Assert.True(glowing[(48 * w + 74) * 4 + 1] > 0 && glowing[1] == 0, "glow lights beside the bright block and not the far corner");

        var stripes = Picture(w, h, (_, y) => Grey(y / 4 % 2 == 0 ? (byte)115 : (byte)140));
        double Spread(byte[] p) => Mean(p, w, 40, 52, 80, 53).G - Mean(p, w, 40, 50, 80, 51).G; // a light stripe's row and a dark one's
        Assert.True(Spread(Through(stripes, none with { Dehaze = 100 })) > Spread(stripes) + 3, "dehaze widens a flat picture's spread");

        var ramp = Through(Picture(w, h, (x, _) => Grey((byte)(x * 2))), none with { Tone = 100 });
        var light = Mean(ramp, w, 110, 40, 120, 50);
        var dark = Mean(ramp, w, 8, 40, 18, 50);
        Assert.True(light.R > light.B + 3 && dark.R < dark.B - 3, $"tone warms the light and cools the shade ({light}, {dark})");
        foreach (int tone in new[] { 100, -100 })
            Assert.True(Through(Picture(w, h, (_, _) => Grey(0)), none with { Tone = tone }).Take(3).All(c => c == 0)
                        && Through(Picture(w, h, (_, _) => Grey(255)), none with { Tone = tone }).Take(3).All(c => c == 255), $"tone {tone} leaves black and white untinted");

        var grain = Through(Picture(w, h, (_, _) => Grey(128)), none with { Grain = 100 });
        var mean = Mean(grain, w, 0, 0, w, h);
        Assert.True(Math.Abs(mean.G - 128) <= 1 && grain.Where((_, i) => i % 4 == 1).Distinct().Count() > 5, $"grain keeps the mean ({mean.G})");
    }

    [Test]
    public static void Every_preset_value_is_a_uniform_of_the_effect()
    {
        string effect = File.ReadAllText(EditorLayoutTests.SourceFile("Assets", "GameFilters", "Kairos.fx"));
        foreach (string line in new FilterValues(0, 0, 0, 0, 0).PresetText().Split("\r\n").SkipWhile(l => l != "[Kairos.fx]").Skip(1).Where(l => l.Contains('=')))
        {
            string name = line[..line.IndexOf('=')];
            Assert.True(effect.Contains($"uniform float {name}"), $"{name} is a uniform of Kairos.fx");
        }
    }

    /// <summary>A wide grey ramp, one level per two columns from <paramref name="from"/>, through a look with its vignette off (it shades the ends by design): the middle row's levels.</summary>
    static byte[] RampThrough(int from, FilterValues values)
    {
        const int w = 104, h = 32;
        var ramp = Picture(w, h, (x, _) => ((byte)(from + x / 2), (byte)(from + x / 2), (byte)(from + x / 2)));
        var shown = FilterPreview.Apply(ramp, w, h, values with { Vignette = 0 });
        return [.. Enumerable.Range(0, w / 2).Select(x => shown[(h / 2 * w + x * 2) * 4 + 1])];
    }

    [Test]
    public static void Glow_never_burns_past_white()
    {
        foreach (var look in new[] { FilterLook.Epic, FilterLook.Dreamy, FilterLook.Blockbuster })
        {
            var levels = RampThrough(200, FilterValues.Of(look, 100)); // 200..251
            int top = levels.Skip(32).Distinct().Count();
            Assert.True(top >= 3, $"{look} at 100 keeps {top} shades in a big bright area's top 20 levels ({string.Join(" ", levels)})");
        }
    }

    [Test]
    public static void Dark_detail_survives_the_strongest_dark_looks()
    {
        foreach (var (name, values) in new[] { ("Filmic", new FilterValues(0, 0, 0, 0, 0, Filmic: 100)), ("Deep", FilterValues.Of(FilterLook.Deep, 100)),
                     ("Night", FilterValues.Of(FilterLook.Night, 100)), ("Gloomy", FilterValues.Of(FilterLook.Gloomy, 100)) })
        {
            var levels = RampThrough(8, values); // 8..59
            Assert.True(levels[0] >= 1 && levels.Take(12).Distinct().Count() >= 3 && levels.Distinct().Count() >= 12,
                $"{name} at 100 keeps the darkest grey above black and its shades apart ({string.Join(" ", levels)})");
        }
    }

    [Test]
    public static void Dehaze_keeps_a_shadow_in_a_bright_place()
    {
        const int w = 128, h = 96;
        var spot = Picture(w, h, (x, y) => x is >= 60 and < 68 && y is >= 44 and < 52 ? ((byte)25, (byte)25, (byte)25) : ((byte)153, (byte)153, (byte)153));
        foreach (int dehaze in new[] { 50, 100 })
        {
            byte shadow = FilterPreview.Apply(spot, w, h, new FilterValues(0, 0, 0, 0, 0, Dehaze: dehaze))[(48 * w + 64) * 4 + 1];
            Assert.True(shadow >= 6, $"dehaze {dehaze}: a dark spot (25) in a bright place keeps {shadow}, not black");
        }
    }

    [Test]
    public static void Every_look_draws_on_a_tiny_picture()
    {
        foreach (var look in Enum.GetValues<FilterLook>())
            foreach (var (w, h) in new[] { (112, 64), (1, 1) })
                Assert.Equal(w * h * 4, FilterPreview.Apply(FilterPreview.Sample(w, h), w, h, FilterValues.Of(look, 100)).Length, $"{look} at {w}x{h}");
    }

    [Test]
    public static void A_picture_of_the_game_is_found_on_the_pc_from_before_its_filters()
    {
        string root = Temp("picture");
        string clips = Path.Combine(root, "Clips");
        string steam = Path.Combine(root, "Steam");
        string game = Path.Combine(root, "Library", "steamapps", "common", "Hollow Knight");
        string exe = FakeExe(game, "hollow_knight.exe", true, "d3d11.dll");
        File.WriteAllText(Path.Combine(root, "Library", "steamapps", "appmanifest_367520.acf"),
            "\"AppState\"\n{\n\t\"appid\"\t\t\"367520\"\n\t\"name\"\t\t\"Hollow Knight\"\n\t\"installdir\"\t\t\"Hollow Knight\"\n}");
        Assert.Equal("367520", GamePicture.SteamId(exe), "the Steam id from the library's manifest");
        Assert.Equal((null, PictureFrom.None), GamePicture.Find(exe, "Hollow Knight", clips, steam, null, null), "nothing on the PC");

        string cache = Directory.CreateDirectory(Path.Combine(steam, "appcache", "librarycache", "367520", "abc")).FullName;
        File.WriteAllText(Path.Combine(cache, "library_hero.jpg"), "art");
        Assert.Equal(PictureFrom.Art, GamePicture.Find(exe, "Hollow Knight", clips, steam, null, null).From, "the game's art in Steam's library");

        string shots = Directory.CreateDirectory(Path.Combine(steam, "userdata", "123", "760", "remote", "367520", "screenshots")).FullName;
        File.WriteAllText(Path.Combine(shots, "1.jpg"), "shot");
        Assert.Equal((Path.Combine(shots, "1.jpg"), PictureFrom.Steam), GamePicture.Find(exe, "Hollow Knight", clips, steam, null, null), "the user's Steam screenshot over the art");

        string folder = Directory.CreateDirectory(Path.Combine(clips, "Hollow Knight")).FullName;
        string older = Path.Combine(folder, "older.mp4"), newer = Path.Combine(folder, "newer.mp4"), shot = Path.Combine(folder, "shot.png");
        File.WriteAllText(older, "clip");
        File.WriteAllText(newer, "clip");
        File.SetLastWriteTimeUtc(older, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(newer, new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal((newer, PictureFrom.Clip), GamePicture.Find(exe, "Hollow Knight", clips, steam, null, null), "the newest clip Kairos saved of the game");
        Assert.Equal((older, PictureFrom.Clip), GamePicture.Find(exe, "Hollow Knight", clips, steam, new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), null),
            "only from before the filters went in: later ones carry a look");
        File.WriteAllText(shot, "picture");
        File.SetLastWriteTimeUtc(shot, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal((shot, PictureFrom.Clip), GamePicture.Find(exe, "Hollow Knight", clips, steam, null, null), "a screenshot over a clip's frame");
    }

    /// <summary>No picture Kairos saved of the game: the Steam store's own shot from inside it, over the user's Steam screenshot and the art.</summary>
    [Test]
    public static void Without_a_kairos_picture_the_steam_stores_in_game_shot_is_used()
    {
        string root = Temp("store-picture");
        string clips = Path.Combine(root, "Clips");
        string steam = Path.Combine(root, "Steam");
        string exe = FakeExe(Path.Combine(root, "Library", "steamapps", "common", "Hollow Knight"), "hollow_knight.exe", true, "d3d11.dll");
        File.WriteAllText(Path.Combine(root, "Library", "steamapps", "appmanifest_367520.acf"),
            "\"AppState\"\n{\n\t\"appid\"\t\t\"367520\"\n\t\"name\"\t\t\"Hollow Knight\"\n\t\"installdir\"\t\t\"Hollow Knight\"\n}");
        string shots = Directory.CreateDirectory(Path.Combine(steam, "userdata", "123", "760", "remote", "367520", "screenshots")).FullName;
        File.WriteAllText(Path.Combine(shots, "1.jpg"), "shot");
        string store = Path.Combine(root, "store.jpg");
        var asked = new List<string>();
        string? Store(string id)
        {
            asked.Add(id);
            return store;
        }

        Assert.Equal((store, PictureFrom.Store), GamePicture.Find(exe, "Hollow Knight", clips, steam, null, null, Store), "the store's shot, over the user's Steam screenshot");
        Assert.Equal("367520", string.Join(",", asked), "asked for this game's");
        Assert.Equal((Path.Combine(shots, "1.jpg"), PictureFrom.Steam), GamePicture.Find(exe, "Hollow Knight", clips, steam, null, null, _ => null),
            "none from the store (offline): the user's Steam screenshot");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(clips, "Hollow Knight")).FullName, "clip.mp4"), "clip");
        asked.Clear();
        Assert.Equal(PictureFrom.Clip, GamePicture.Find(exe, "Hollow Knight", clips, steam, null, null, Store).From, "a clip Kairos saved of the game first");
        Assert.True(asked.Count == 0, "and the store not asked");
    }

    /// <summary>The store's first shot from inside the game: fetched once (its details, then the picture) and kept; only from Steam.</summary>
    [Test]
    public static void The_stores_first_in_game_shot_is_fetched_once_and_kept()
    {
        string folder = Temp("store-shots");
        var asked = new List<string>();
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
        byte[]? Get(string url)
        {
            asked.Add(url);
            if (url == "https://store.steampowered.com/api/appdetails?appids=367520&filters=screenshots")
                return System.Text.Encoding.UTF8.GetBytes("""
                    {"367520":{"success":true,"data":{"screenshots":[
                      {"id":0,"path_thumbnail":"https://shared.akamai.steamstatic.com/a/ss_1.600x338.jpg","path_full":"https://shared.akamai.steamstatic.com/a/ss_1.1920x1080.jpg"},
                      {"id":1,"path_full":"https://shared.akamai.steamstatic.com/a/ss_2.1920x1080.jpg"}]}}}
                    """);
            return url == "https://shared.akamai.steamstatic.com/a/ss_1.1920x1080.jpg" ? jpeg : null;
        }

        string? path = SteamStore.Shot("367520", folder, Get);
        Assert.True(path != null && File.ReadAllBytes(path).SequenceEqual(jpeg), "the first shot kept");
        Assert.Equal(2, asked.Count, "the game's store details, then its picture");
        Assert.Equal(path, SteamStore.Shot("367520", folder, Get), "asked again: the kept one");
        Assert.Equal(2, asked.Count, "nothing fetched again");

        Assert.True(SteamStore.ScreenshotUrl("""{"5":{"success":true,"data":{"screenshots":[{"path_full":"https://evil.example/ss.jpg"}]}}}""", "5") == null,
            "a picture anywhere but Steam's own servers is never fetched");
        Assert.True(SteamStore.ScreenshotUrl("""{"5":{"success":false}}""", "5") == null, "a game the store has not");
        Assert.True(SteamStore.Shot("6", folder, _ => null) == null && Directory.GetFiles(folder).Length == 1, "offline: none, nothing kept");
        Assert.True(SteamStore.Shot("7", folder, url => url.Contains("appdetails", StringComparison.Ordinal)
                ? System.Text.Encoding.UTF8.GetBytes("""{"7":{"success":true,"data":{"screenshots":[{"path_full":"https://shared.akamai.steamstatic.com/b.jpg"}]}}}""")
                : System.Text.Encoding.UTF8.GetBytes("<html>busy</html>")) == null,
            "a page in place of the picture: not kept as one");
    }

    [Test]
    public static void A_program_is_read_for_its_bitness_and_how_it_draws()
    {
        string dir = Temp("binary");
        Assert.Equal(new GameBinary(true, GraphicsApi.Dxgi), GameBinary.Read(FakeExe(dir, "a.exe", true, "kernel32.dll d3d11.dll D3D9.DLL")), "DXGI before Direct3D 9");
        Assert.Equal(new GameBinary(false, GraphicsApi.D3D9), GameBinary.Read(FakeExe(dir, "b.exe", false, "D3D9.DLL")), "a 32-bit Direct3D 9 game, any case");
        Assert.Equal(new GameBinary(true, GraphicsApi.OpenGL), GameBinary.Read(FakeExe(dir, "c.exe", true, "OPENGL32.dll")), "OpenGL");
        Assert.Equal(new GameBinary(true, GraphicsApi.Vulkan), GameBinary.Read(FakeExe(dir, "d.exe", true, "vulkan-1.dll")), "Vulkan alone: not supported yet");
        Assert.Equal(new GameBinary(true, GraphicsApi.Dxgi), GameBinary.Read(FakeExe(dir, "e.exe", true, "nothing known")), "none found: DXGI, most games' way");
        Assert.Equal("d3d9.dll", new GameBinary(false, GraphicsApi.D3D9).ProxyName, "the name a Direct3D 9 game loads");
        Assert.Equal("opengl32.dll", new GameBinary(true, GraphicsApi.OpenGL).ProxyName, "the name an OpenGL game loads");
        File.WriteAllText(Path.Combine(dir, "text.exe"), "not a program");
        Assert.Equal<GameBinary?>(null, GameBinary.Read(Path.Combine(dir, "text.exe")), "no MZ: not a program");
        Assert.Equal(new GameBinary(false, GraphicsApi.D3D9), GameBinary.Read(ImportingExe(dir, "bayo.exe", "d3d9.dll", "dxgi.dll")),
            "what it imports wins over a name its bytes carry (Bayonetta imports d3d9.dll and carries dxgi.dll)");
    }

    /// <summary>
    /// A 32-bit program with a real import table: one section at RVA 0x1000 (file 0x200) holding one import descriptor
    /// whose DLL is <paramref name="imported"/>, and <paramref name="carried"/> written elsewhere in its bytes.
    /// </summary>
    static string ImportingExe(string folder, string name, string imported, string carried)
    {
        var b = new byte[0x600];
        b[0] = (byte)'M';
        b[1] = (byte)'Z';
        BitConverter.GetBytes(0x40).CopyTo(b, 0x3C);
        "PE\0\0"u8.ToArray().CopyTo(b, 0x40);
        BitConverter.GetBytes((ushort)0x014C).CopyTo(b, 0x44); // x86
        BitConverter.GetBytes((ushort)1).CopyTo(b, 0x46); // one section
        BitConverter.GetBytes((ushort)0xE0).CopyTo(b, 0x54); // PE32's optional header size
        const int optional = 0x58;
        BitConverter.GetBytes((ushort)0x10B).CopyTo(b, optional);
        BitConverter.GetBytes(0x1000u).CopyTo(b, optional + 96 + 8); // directory 1: imports at RVA 0x1000
        const int section = optional + 0xE0;
        BitConverter.GetBytes(0x200u).CopyTo(b, section + 8); // virtual size
        BitConverter.GetBytes(0x1000u).CopyTo(b, section + 12); // RVA
        BitConverter.GetBytes(0x200u).CopyTo(b, section + 16); // raw size
        BitConverter.GetBytes(0x200u).CopyTo(b, section + 20); // file offset
        BitConverter.GetBytes(0x1100u).CopyTo(b, 0x200 + 12); // the descriptor's name: RVA 0x1100 = file 0x300
        Encoding.ASCII.GetBytes(imported.ToUpperInvariant()).CopyTo(b, 0x300);
        Encoding.ASCII.GetBytes(carried).CopyTo(b, 0x500);
        string path = Path.Combine(folder, name);
        File.WriteAllBytes(path, b);
        return path;
    }

    [Test]
    public static void Online_games_are_never_offered_and_an_anti_cheat_anywhere_up_the_game_warns()
    {
        string root = Temp("guard");
        Assert.Equal(GameGuard.Online, FilterGuard.Check(FakeExe(Path.Combine(root, "Apex"), "r5apex.exe", true, "")), "Apex by its program");
        Assert.True(FilterGuard.IsOnline(@"C:\Games\Fall Guys\Game.exe") && !FilterGuard.IsOnline(@"C:\Games\Hades\Hades.exe"),
            "the name alone tells it, for the Add a game menu");
        Assert.Equal(GameGuard.Online, FilterGuard.Check(FakeExe(Path.Combine(root, "Fall Guys"), "Game.exe", true, ""), Path.Combine(root, "Fall Guys")), "or by its folder");
        string elden = Path.Combine(root, "ELDEN RING");
        Directory.CreateDirectory(Path.Combine(elden, "Game", "EasyAntiCheat"));
        Assert.Equal(GameGuard.AntiCheat, FilterGuard.Check(FakeExe(Path.Combine(elden, "Game"), "eldenring.exe", true, "")), "an anti-cheat folder beside it: warned");
        string unreal = Path.Combine(root, "Some Game");
        Directory.CreateDirectory(Path.Combine(unreal, "EasyAntiCheat"));
        Assert.Equal(GameGuard.AntiCheat, FilterGuard.Check(FakeExe(Path.Combine(unreal, "Project", "Binaries", "Win64"), "Project-Win64-Shipping.exe", true, "")),
            "Unreal's program three folders down from the anti-cheat");
        Assert.Equal(GameGuard.Free, FilterGuard.Check(FakeExe(Path.Combine(root, "Hollow"), "hollow.exe", true, "")), "nothing: free");

        // Any anti-cheat by its name, not only the ones listed: EA's beside the program (Apex's, in a game not on the list),
        // another's in a folder one down, BattlEye's service.
        string ea = Path.Combine(root, "An EA Game");
        string eaExe = FakeExe(ea, "game.exe", true, "");
        File.WriteAllText(Path.Combine(ea, "EAAntiCheat.GameServiceLauncher.exe"), "");
        Assert.Equal(GameGuard.AntiCheat, FilterGuard.Check(eaExe), "EA's anti-cheat beside it");
        string other = Path.Combine(root, "Other");
        Directory.CreateDirectory(Path.Combine(other, "Tools", "Some Anti-Cheat"));
        Assert.Equal(GameGuard.AntiCheat, FilterGuard.Check(FakeExe(other, "other.exe", true, "")), "an anti-cheat by its name one folder down");
        string be = Path.Combine(root, "BE");
        string beExe = FakeExe(be, "be.exe", true, "");
        File.WriteAllText(Path.Combine(be, "BEService_x64.exe"), "");
        Assert.Equal(GameGuard.AntiCheat, FilterGuard.Check(beExe), "BattlEye's service");
    }

    [Test]
    public static void The_files_go_in_and_come_out_leaving_the_folder_exactly_as_it_was()
    {
        string game = Temp("game");
        string exe = FakeExe(game, "Game.exe", true, "d3d11.dll");
        File.WriteAllText(Path.Combine(game, "save.dat"), "the game's own");
        var before = Snapshot(game);
        string assets = FakeAssets();
        var binary = GameBinary.Read(exe)!.Value;

        Assert.Equal((FolderState.Off, 0), (FilterFiles.Look(exe, binary).State, FilterFiles.Look(exe, binary).InTheWay.Count), "nothing there yet");
        Assert.True(FilterFiles.Put(exe, binary, assets, @"C:\Kairos\Kairos.exe", FilterValues.Of(FilterLook.Vivid), 0x91, takeOver: false), "put in");
        Assert.Equal("our 64-bit copy", File.ReadAllText(Path.Combine(game, "dxgi.dll")), "our copy under the name the game loads");
        string config = File.ReadAllText(Path.Combine(game, FilterFiles.Config));
        Assert.True(config.Contains("KeyEffects=145,0,0,0") && config.Contains(@"App=C:\Kairos\Kairos.exe") && config.Contains("KeyScreenshot=0,0,0,0"),
            "Scroll Lock compares, no screenshot key, and the program whose absence turns the effects off");
        Assert.True(File.Exists(Path.Combine(game, "kairos-filters", "Kairos.fx")), "the effect in its folder");
        Assert.Equal(FolderState.On, FilterFiles.Look(exe, binary).State, "on");

        File.WriteAllText(Path.Combine(assets, "Kairos.fx"), "technique Kairos { a newer one }");
        FilterFiles.WriteLook(exe, FilterValues.Of(FilterLook.Sharp), assets);
        Assert.True(File.ReadAllText(Path.Combine(game, FilterFiles.Preset)).Contains("Sharpness=0.70"), "a new look written for the game to read again");
        Assert.Equal("technique Kairos { a newer one }", File.ReadAllText(Path.Combine(game, "kairos-filters", "Kairos.fx")),
            "a newer effect (Kairos updated while the game ran) goes in with the look");
        File.WriteAllText(Path.Combine(game, FilterFiles.Log), "the copy's log");
        File.Delete(Path.Combine(game, "dxgi.dll"));
        Assert.True(FilterFiles.Put(exe, binary, assets, @"C:\Kairos\Kairos.exe", FilterValues.Of(FilterLook.Vivid), 0x91, takeOver: false), "brought up to date");
        Assert.True(File.Exists(Path.Combine(game, "dxgi.dll")), "a missing DLL put back");
        Assert.True(FilterFiles.Put(exe, binary with { Api = GraphicsApi.D3D9 }, assets, @"C:\Kairos\Kairos.exe", FilterValues.Of(FilterLook.Vivid), 0x91, takeOver: false)
                    && File.Exists(Path.Combine(game, "dxgi.dll")) && !File.Exists(Path.Combine(game, "d3d9.dll")), "the name chosen once stays, whatever a later read says");
        Assert.True(File.ReadAllText(Path.Combine(game, FilterFiles.Preset)).Contains("Sharpness=0.70"), "the user's look kept");

        Assert.True(FilterFiles.Remove(exe), "taken off");
        Assert.Equal(string.Join(",", before.OrderBy(p => p.Key)), string.Join(",", Snapshot(game).OrderBy(p => p.Key)), "the folder exactly as before, the log gone too");
        Assert.True(!Directory.Exists(Path.Combine(game, "kairos-filters")), "the effects folder gone");
    }

    [Test]
    public static void Another_reshade_is_left_alone_until_kairos_may_manage_it_and_comes_back_after()
    {
        string game = Temp("taken");
        string exe = FakeExe(game, "Game.exe", true, "d3d11.dll");
        File.WriteAllText(Path.Combine(game, "dxgi.dll"), "someone else's mod");
        var before = Snapshot(game);
        string assets = FakeAssets();
        var binary = GameBinary.Read(exe)!.Value;

        var look = FilterFiles.Look(exe, binary);
        Assert.Equal(FolderState.Taken, look.State, "the name the filters need is taken");
        Assert.Equal("dxgi.dll", string.Join(",", look.InTheWay), "by dxgi.dll");
        Assert.True(!FilterFiles.Put(exe, binary, assets, "k.exe", FilterValues.Of(FilterLook.Vivid), 0x91, takeOver: false), "not without the user's yes");
        Assert.Equal(string.Join(",", before.OrderBy(p => p.Key)), string.Join(",", Snapshot(game).OrderBy(p => p.Key)), "nothing touched");

        Assert.True(FilterFiles.Put(exe, binary, assets, "k.exe", FilterValues.Of(FilterLook.Vivid), 0x91, takeOver: true), "let Kairos manage it");
        Assert.Equal("someone else's mod", File.ReadAllText(Path.Combine(game, "dxgi.dll" + FilterFiles.Backup)), "the mod moved aside");
        Assert.Equal("our 64-bit copy", File.ReadAllText(Path.Combine(game, "dxgi.dll")), "ours in its place");
        Assert.True(FilterFiles.Remove(exe), "taken off");
        Assert.Equal(string.Join(",", before.OrderBy(p => p.Key)), string.Join(",", Snapshot(game).OrderBy(p => p.Key)), "the mod back where it was");
    }

    /// <summary>A program whose header points before its start (broken, or not one): not read, and no throw that stops the other games' repair.</summary>
    [Test]
    public static void A_program_with_a_broken_header_is_not_read()
    {
        string exe = Path.Combine(Temp("broken"), "Game.exe");
        var bytes = new byte[0x80];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BitConverter.GetBytes(-5).CopyTo(bytes, 0x3C);
        File.WriteAllBytes(exe, bytes);
        Assert.Equal(null, GameBinary.Read(exe), "not read");
    }

    /// <summary>
    /// A mod put in after the filters under the DLL's name (a ReShade, an upscaler, the game's update): Kairos never
    /// writes over it, and taking the filters off leaves it in place. A list naming files outside the game's folder is
    /// not trusted with them.
    /// </summary>
    [Test]
    public static void A_mod_that_takes_the_dlls_name_later_is_never_written_over_or_deleted()
    {
        string game = Temp("mod-later");
        string exe = FakeExe(game, "Game.exe", true, "d3d11.dll");
        string assets = FakeAssets();
        var binary = GameBinary.Read(exe)!.Value;
        Assert.True(FilterFiles.Put(exe, binary, assets, "k.exe", FilterValues.Of(FilterLook.Vivid), 0x91, takeOver: false), "put in");
        string dll = Path.Combine(game, "dxgi.dll");
        File.WriteAllText(dll, "a mod installed since");
        Assert.True(!FilterFiles.Put(exe, binary, assets, "k.exe", FilterValues.Of(FilterLook.Vivid), 0x91, takeOver: false), "not brought up to date over it");
        Assert.Equal("a mod installed since", File.ReadAllText(dll), "the mod not written over");
        Assert.True(FilterFiles.Remove(exe), "taken off");
        Assert.Equal("a mod installed since", File.ReadAllText(dll), "the mod left in place");

        string outside = Path.Combine(Temp("outside"), "keep.txt");
        File.WriteAllText(outside, "not the game's");
        File.WriteAllText(Path.Combine(game, FilterFiles.Manifest),
            System.Text.Json.JsonSerializer.Serialize(new FilterFiles.Placed([outside, Path.Combine("..", "outside", "keep.txt")], [])));
        FilterFiles.Remove(exe);
        Assert.True(File.Exists(outside), "a file outside the game's folder is never deleted");
    }

    /// <summary>Our copy keeps no compiled effects in %TEMP%\ReShade (never cleaned, and another ReShade's too): none at all, in our folder.</summary>
    [Test]
    public static void Our_copy_leaves_no_shader_cache_behind()
    {
        string config = FilterFiles.ConfigText(@"C:\K\Kairos.exe", 145);
        Assert.True(config.Contains("\r\nNoEffectCache=1\r\n", StringComparison.Ordinal), "no cache written");
        Assert.True(config.Contains("\r\nIntermediateCachePath=.\\kairos-filters\r\n", StringComparison.Ordinal), "and none made in %TEMP% (a folder that exists)");
    }

    /// <summary>A list from before beta 71 keeps no hash: its DLL is ours only when it is the one build those versions placed.</summary>
    [Test]
    public static void A_list_without_a_hash_knows_our_dll_by_its_bytes()
    {
        string game = Temp("old-list");
        string exe = FakeExe(game, "Game.exe", true, "d3d11.dll");
        var binary = GameBinary.Read(exe)!.Value;
        string dll = Path.Combine(game, "dxgi.dll"), manifest = Path.Combine(game, FilterFiles.Manifest);
        void OldList() => File.WriteAllText(manifest, System.Text.Json.JsonSerializer.Serialize(new FilterFiles.Placed(["dxgi.dll", FilterFiles.Config], [])));

        OldList();
        File.WriteAllText(dll, "a mod installed since");
        Assert.True(!FilterFiles.Put(exe, binary, FakeAssets(), "k.exe", FilterValues.Of(FilterLook.Vivid), 0x91, takeOver: false), "not brought up to date over it");
        Assert.Equal("a mod installed since", File.ReadAllText(dll), "the mod not written over");
        Assert.True(FilterFiles.Remove(exe) && File.ReadAllText(dll) == "a mod installed since", "taken off: the mod left in place");

        OldList();
        // The 64-bit build beta 52 to 70 shipped (the same file as in Assets\GameFilters's history)
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Filters", "KairosFilters64-beta52.dll"), dll, overwrite: true);
        Assert.True(FilterFiles.Remove(exe) && !File.Exists(dll), "the build those versions placed: ours, taken off");
    }

    [Test]
    public static void A_running_game_keeps_its_dll_until_the_next_try_and_the_rest_goes_at_once()
    {
        string game = Temp("held");
        string exe = FakeExe(game, "Game.exe", false, "d3d9.dll");
        var binary = GameBinary.Read(exe)!.Value;
        Assert.True(FilterFiles.Put(exe, binary, FakeAssets(), "k.exe", FilterValues.Of(FilterLook.Vivid), 0x91, takeOver: false), "put in");
        Assert.Equal("our 32-bit copy", File.ReadAllText(Path.Combine(game, "d3d9.dll")), "the 32-bit copy as d3d9.dll");
        using (new FileStream(Path.Combine(game, "d3d9.dll"), FileMode.Open, FileAccess.Read, FileShare.Read)) // the game holds it
        {
            Assert.True(!FilterFiles.Remove(exe), "not all of it while the game runs");
            Assert.True(!File.Exists(Path.Combine(game, FilterFiles.Config)) && File.Exists(Path.Combine(game, FilterFiles.Manifest)), "the rest gone, the list kept");
        }
        Assert.True(FilterFiles.Remove(exe), "the next try, the game closed");
        Assert.Equal("Game.exe", string.Join(",", Directory.EnumerateFileSystemEntries(game).Select(Path.GetFileName)), "only the game left");
    }

    /// <summary>
    /// The owner, 2026-11-25: the filters switched off (or Original, or the row's X) while the game ran stayed on its
    /// screen. The look was deleted, and the running copy reads it again only when its write time changes: a file gone
    /// has none, so it kept the look it had. The look is written with no effect instead, and stays until the game closes.
    /// </summary>
    [Test]
    public static void Filters_taken_off_while_the_game_runs_go_off_in_it_at_once()
    {
        string game = Temp("off-live");
        string exe = FakeExe(game, "Game.exe", true, "d3d11.dll");
        var binary = GameBinary.Read(exe)!.Value;
        string assets = FakeAssets(), preset = Path.Combine(game, FilterFiles.Preset);
        Assert.True(FilterFiles.Put(exe, binary, assets, "k.exe", FilterValues.Of(FilterLook.Sharp), 0x91, takeOver: false), "put in");
        using (new FileStream(Path.Combine(game, "dxgi.dll"), FileMode.Open, FileAccess.Read, FileShare.Read)) // the game runs
        {
            DateTime before = File.GetLastWriteTimeUtc(preset);
            Assert.True(!FilterFiles.Remove(exe), "its DLL waits for the game to close");
            Assert.True(File.Exists(preset) && File.GetLastWriteTimeUtc(preset) >= before, "the look still there, written again: the game reads it again");
            string text = File.ReadAllText(preset);
            Assert.True(!text.Contains("Kairos@Kairos.fx", StringComparison.Ordinal) && text.Contains("Techniques=", StringComparison.Ordinal),
                "with no effect in it: the game's own picture at once");

            Assert.True(FilterFiles.Put(exe, binary, assets, "k.exe", FilterValues.Of(FilterLook.Sharp), 0x91, takeOver: false), "on again, the game still running");
            Assert.True(File.ReadAllText(preset).Contains("Kairos@Kairos.fx", StringComparison.Ordinal) && File.ReadAllText(preset).Contains("Sharpness=0.70"),
                "the look back in it (the empty one is never kept as the user's)");
        }
        Assert.True(FilterFiles.Remove(exe), "the game closed");
        Assert.Equal("Game.exe", string.Join(",", Directory.EnumerateFileSystemEntries(game).Select(Path.GetFileName)), "only the game left");
    }

    /// <summary>
    /// A game taken off the list (X) while it ran kept its DLL beside it for good: the files are put right at Kairos's
    /// start for the listed games only. It is kept as one left to take off, until that is done.
    /// </summary>
    [Test]
    public static void A_game_taken_off_the_list_while_it_runs_is_cleaned_at_the_next_start()
    {
        Text.Language = "en";
        string game = Temp("x-live");
        string exe = FakeExe(game, "SamQuest.exe", true, "d3d11.dll");
        var s = new AppSettings();
        s.Filters.Games.Add(new FilteredGame { Exe = exe, Label = "Sam Quest", Confirmed = true });
        s.Normalize();
        var vm = new SettingsViewModel();
        vm.SeedSettings(s);
        var row = vm.FilterGames.Single();
        row.IsOn = true;
        Assert.True(File.Exists(Path.Combine(game, "dxgi.dll")), "on");
        using (new FileStream(Path.Combine(game, "dxgi.dll"), FileMode.Open, FileAccess.Read, FileShare.Read)) // the game runs
        {
            vm.RemoveFilterGameCommand.Execute(row);
            Assert.True(vm.FilterGames.Count == 0 && s.Filters.Games.Count == 0, "off the list");
            Assert.Equal(exe, string.Join(",", s.Filters.Leftovers), "kept as one left to take off");
            Assert.True(!File.ReadAllText(Path.Combine(game, FilterFiles.Preset)).Contains("Kairos@Kairos.fx", StringComparison.Ordinal), "and off in the game at once");
        }
        GameFilters.Repair(SettingsStore.Copy(s).Filters); // Kairos's next start, the game closed
        Assert.Equal("SamQuest.exe", string.Join(",", Directory.EnumerateFileSystemEntries(game).Select(Path.GetFileName)), "the folder as it was");

        vm.AddFilterGame(exe, "Sam Quest", null);
        Assert.True(s.Filters.Leftovers.Count == 0, "listed again: nothing left to take off (its files are the row's again)");
    }

    [Test]
    public static void Steam_libraries_and_manifests_are_read_from_its_own_files()
    {
        const string vdf = "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"C:\\\\Program Files (x86)\\\\Steam\"\n\t}\n\t\"1\"\n\t{\n\t\t\"path\"\t\t\"D:\\\\SteamLibrary\"\n\t}\n}";
        Assert.Equal(@"C:\Program Files (x86)\Steam|D:\SteamLibrary", string.Join("|", GameLibrary.VdfPaths(vdf)), "each library, backslashes as one");
        const string acf = "\"AppState\"\n{\n\t\"appid\"\t\t\"367520\"\n\t\"name\"\t\t\"Hollow Knight\"\n\t\"installdir\"\t\t\"Hollow Knight\"\n}";
        Assert.Equal(("367520", "Hollow Knight", "Hollow Knight"), GameLibrary.Acf(acf), "id, name and folder");
        string game = Temp("library");
        FakeExe(game, "UnityCrashHandler64.exe", true, new string('x', 5000));
        FakeExe(game, "Hollow Knight.exe", true, "d3d11.dll");
        Assert.Equal("Hollow Knight.exe", Path.GetFileName(GameLibrary.Program(game)), "the biggest program that is no helper");
        string skyrim = Temp("skyrim");
        FakeExe(skyrim, "SkyrimSE.exe", true, "d3d11.dll");
        FakeExe(Path.Combine(skyrim, "Tools"), "Pandora Behaviour Engine+.exe", true, new string('x', 9000));
        Assert.Equal("SkyrimSE.exe", Path.GetFileName(GameLibrary.Program(skyrim, "Skyrim Special Edition")), "named like the game beats a bigger mod tool");
        string stardew = Temp("stardew");
        FakeExe(stardew, "Stardew Valley.exe", true, "d3d11.dll");
        FakeExe(stardew, "StardewModdingAPI.exe", true, new string('x', 9000));
        Assert.Equal("Stardew Valley.exe", Path.GetFileName(GameLibrary.Program(stardew, "Stardew Valley")), "the game's own name beats a bigger tool that only starts alike");
        string rpg = Temp("rpg");
        FakeExe(rpg, "Game.exe", true, "");
        FakeExe(Path.Combine(rpg, "www", "languages", "tool"), "Translator.exe", true, new string('x', 9000));
        Assert.Equal("Game.exe", Path.GetFileName(GameLibrary.Program(rpg, "Some Story")), "a program at the game's top beats a bigger one deep inside");
        FakeExe(Path.Combine(game, "Proj", "Binaries", "Win64"), "Proj-Win64-Shipping.exe", true, "");
        Assert.Equal("Proj-Win64-Shipping.exe", Path.GetFileName(GameLibrary.Program(game)), "an Unreal game's shipped program first");
    }

    [Test]
    public static void A_program_in_a_Steam_game_finds_its_picture()
    {
        string steam = Temp("steam-picture");
        string apps = Path.Combine(steam, "steamapps");
        Directory.CreateDirectory(Path.Combine(apps, "common", "Apex Legends", "bin"));
        File.WriteAllText(Path.Combine(apps, "common", "Apex Legends", "r5apex_dx12.exe"), "");
        File.WriteAllText(Path.Combine(apps, "common", "Apex Legends", "bin", "tool.exe"), "");
        File.WriteAllText(Path.Combine(apps, "appmanifest_1172470.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"1172470\"\n\t\"name\"\t\t\"Apex Legends\"\n\t\"installdir\"\t\t\"Apex Legends\"\n}");
        string cache = Path.Combine(steam, "appcache", "librarycache");
        Directory.CreateDirectory(cache);
        File.WriteAllText(Path.Combine(cache, "1172470_header.jpg"), "");
        Assert.Equal(Path.Combine(cache, "1172470_header.jpg"), GameLibrary.SteamPictureFor("r5apex_dx12", steam) ?? "", "its game's header");
        Assert.Equal(Path.Combine(cache, "1172470_header.jpg"), GameLibrary.SteamPictureFor("tool", steam) ?? "", "a program a folder down: the same game");
        Assert.True(GameLibrary.SteamPictureFor("r5apex", steam) == null, "a name that only starts alike is not it");
        Assert.True(GameLibrary.SteamPictureFor("VALORANT-Win64-Shipping", steam) == null, "a game outside Steam: none");
    }

    [Test]
    public static void The_filters_are_kept_in_the_settings_and_set_live()
    {
        var s = new AppSettings();
        s.Filters.Games.Add(new FilteredGame { Exe = @"D:\Games\A\a.exe", Label = "A", Confirmed = true, On = true, Look = FilterLook.Retro, Strength = 140, Edges = true });
        s.Filters.ToggleKey = 0x79; // F10: a key OBS users often bind
        s.Normalize();
        Assert.Equal(FilterSettings.ScrollLock, s.Filters.ToggleKey, "never F9-F11");
        Assert.Equal(100, s.Filters.Games[0].Strength, "the strength in its range");
        var back = SettingsStore.Copy(s);
        Assert.Equal((FilterLook.Retro, 100, true), (back.Filters.Games[0].Look, back.Filters.Games[0].Strength, back.Filters.Games[0].Edges), "the look round trips");
        Assert.Equal(FilterValues.Of(FilterLook.Retro, 100, true), back.Filters.Games[0].Values(), "and gives the effect its values");
        Assert.True(back.Filters.Games[0].On && back.Filters.Games[0].Confirmed, "on and confirmed kept");
        var after = SettingsStore.Copy(s);
        after.Filters.Games[0].Strength = 30;
        Assert.True(!SettingsDiff.NeedsRebuild(s, after), "the strength bar is no rebuild");
        Assert.True(new AppSettings().Filters.Games.Count == 0, "a new install has none: nothing in any game folder");
    }

    [Test]
    public static void The_card_warns_once_moves_the_screen_vibrance_in_and_takes_it_all_off_again()
    {
        Text.Language = "en";
        string game = Temp("card");
        string exe = FakeExe(game, "Game.exe", true, "d3d11.dll");
        var before = Snapshot(game);
        var s = new AppSettings();
        s.Colours.Games.Add(new GameColour { Exe = "Game", Label = "Game", Level = 90 });
        s.Normalize();
        var vm = new SettingsViewModel();
        vm.SeedSettings(s);
        vm.SeedInstalledGames([new InstalledGame("The Game", game, exe, null), new InstalledGame("Apex Legends", game, Path.Combine(game, "r5apex.exe"), null)]);

        Assert.Equal(2, vm.AddFilterGames().Count, "the installed games offered");
        vm.AddFilterGame(Path.Combine(game, "r5apex.exe"), "Apex Legends", null);
        Assert.True(vm.FilterGames.Count == 0, "a known online game is never added");
        vm.AddFilterGame(exe, "The Game", null);
        var row = vm.FilterGames.Single();
        Assert.Equal(FilterRowState.Confirm, row.State, "the warning first");
        Assert.True(row.Confirming && !row.ShowsGallery && !row.CanSwitch, "only Turn on under the warning");
        Assert.Equal(string.Join(",", before.OrderBy(p => p.Key)), string.Join(",", Snapshot(game).OrderBy(p => p.Key)), "nothing written before the yes");

        FilterGameRow.ForRenderPicture = (Stripes(64, 36), 64, 36, PictureFrom.Clip);
        try
        {
            row.ConfirmCommand.Execute(null);
            Assert.True(row.State is FilterRowState.On, "on");
            Assert.True(File.Exists(Path.Combine(game, "dxgi.dll")), "the files in place");
            Assert.Equal((FilterLook.Vivid, 90), (s.Filters.Games[0].Look, (int)row.Strength), "the screen's 90 % moved in as Vivid at 90");
            Assert.True(vm.ColourGames.Count == 0, "and the screen's own colours for it are off");
            Assert.True(row.ShowsGallery && row.HasPicture && row.Tiles.All(t => t.Thumb != null), "the looks show, each on the game's picture");
            Assert.Equal(1 + Enum.GetValues<FilterLook>().Length, row.Tiles.Count, "the game as it draws, then every look");
            Assert.Equal("Original,Vivid,Sharp,Cinema,Warm,Cool,Bright,Retro", string.Join(",", row.ShownTiles.Select(t => t.Label)), "the Kairos tab open");
            Assert.Equal("Vivid", row.Tiles.Single(t => t.IsChecked).Label, "the picked look's tile");
            Assert.True(row.After != row.Before, "the big picture through the look");
            Assert.Equal((16, 64), (((BitmapSource)row.Tiles.Single(t => t.Look == FilterLook.Warm).Thumb!).PixelWidth, ((BitmapSource)row.After!).PixelWidth),
                "the tiles drawn a quarter as wide (a sixteenth of the work), the big picture whole");

            row.Tiles.Single(t => t.Look == FilterLook.Retro).IsChecked = true;
            Assert.Equal(64, ((BitmapSource)row.After!).PixelWidth, "a look picked: drawn whole for the big picture");
            Assert.True(File.ReadAllText(Path.Combine(game, FilterFiles.Preset)).Contains("Fade="), "a tile picked: its look written for the game");
            Assert.Equal("Retro", row.Tiles.Single(t => t.IsChecked).Label, "one tile picked at a time");
            row.Tiles[0].IsChecked = true;
            Assert.True(!File.Exists(Path.Combine(game, "dxgi.dll")) && row.State == FilterRowState.Off && row.After == row.Before, "Original: the filters off, the files gone");
            Assert.True(row.ShowsGallery, "the looks still show, to pick one again");
            row.Tiles.Single(t => t.Look == FilterLook.Warm).IsChecked = true;
            Assert.True(File.Exists(Path.Combine(game, "dxgi.dll")) && row.State == FilterRowState.On && s.Filters.Games[0].Look == FilterLook.Warm,
                "a look picked while off: on again with it, without a second warning");
        }
        finally
        {
            FilterGameRow.ForRenderPicture = null;
        }
        row.IsOn = false;
        Assert.True(!File.Exists(Path.Combine(game, "dxgi.dll")) && row.State == FilterRowState.Off, "the switch off: the files gone");
        row.IsOn = true;
        Assert.True(File.Exists(Path.Combine(game, "dxgi.dll")) && row.State == FilterRowState.On, "on again");
        vm.RemoveFilterGameCommand.Execute(row);
        Assert.True(vm.FilterGames.Count == 0, "removed");
        Assert.Equal(string.Join(",", before.OrderBy(p => p.Key)), string.Join(",", Snapshot(game).OrderBy(p => p.Key)), "the game's folder exactly as before");
    }

    [Test]
    public static void Every_look_has_its_own_name_in_every_language()
    {
        string was = Text.Language;
        var s = new AppSettings();
        s.Filters.Games.Add(new FilteredGame { Exe = FakeExe(Temp("names"), "Names.exe", true, "d3d11.dll"), Label = "Names", Confirmed = true });
        s.Normalize();
        var vm = new SettingsViewModel();
        vm.SeedSettings(s);
        var row = vm.FilterGames.Single();
        try
        {
            foreach (string code in new[] { "en", "ar", "de", "es", "fr", "pt-BR", "ru", "zh-Hans", "it" })
            {
                Text.Language = code;
                var labels = row.Tiles.Select(t => t.Label).Concat(row.Groups.Select(g => g.Name)).ToList();
                Assert.True(labels.All(l => l.Length > 0 && !l.StartsWith("filters.")), $"{code}: every look and tab has a name ({string.Join(", ", labels)})");
                Assert.Equal(labels.Count, labels.Distinct().Count(), $"{code}: no two alike ({string.Join(", ", labels)})");
            }
        }
        finally
        {
            Text.Language = was;
        }
    }

    [Test]
    public static void The_page_opens_on_the_picked_looks_group()
    {
        Text.Language = "en";
        var s = new AppSettings();
        s.Filters.Games.Add(new FilteredGame { Exe = FakeExe(Temp("film"), "Film.exe", true, "d3d11.dll"), Label = "Film", Confirmed = true, On = true, Look = FilterLook.Film });
        s.Filters.Games.Add(new FilteredGame { Exe = FakeExe(Temp("vivid"), "Vivid.exe", true, "d3d11.dll"), Label = "Vivid", Confirmed = true, On = true, Look = FilterLook.Vivid });
        s.Normalize();
        FilterGameRow.ForRenderPicture = (Stripes(64, 36), 64, 36, PictureFrom.Clip);
        try
        {
            var vm = new SettingsViewModel();
            vm.SeedSettings(s);
            var film = vm.FilterGames.Single(r => r.Name == "Film");
            Assert.Equal(LookGroup.Cinematic, film.Group, "a game saved on Film opens on the Cinematic tab");
            Assert.Equal(FilterLook.Film, film.ShownTiles[0].Look, "its looks shown");
            Assert.Equal(LookGroup.Kairos, vm.FilterGames.Single(r => r.Name == "Vivid").Group, "a game on Vivid opens on Kairos");
            Assert.Equal("Kairos,Realism,Cinematic,Atmosphere", string.Join(",", film.Groups.Select(g => g.Group)), "the four tabs");

            film.Groups.Single(g => g.Group == LookGroup.Atmosphere).IsOpen = true;
            Assert.Equal(6, film.ShownTiles.Count, "the Atmosphere tab's looks");
            Assert.Equal(LookGroup.Atmosphere, film.Groups.Single(g => g.IsOpen).Group, "one tab open");
            Assert.Equal(LookGroup.Cinematic, film.Groups.Single(g => g.HasPicked).Group, "the dot stays on the picked look's tab");
            var shown = film.ShownTiles;
            film.ShownTiles.Single(t => t.Look == FilterLook.Dreamy).IsChecked = true;
            Assert.Equal(LookGroup.Atmosphere, film.Groups.Single(g => g.HasPicked).Group, "and moves with a new pick");
            Assert.True(ReferenceEquals(shown, film.ShownTiles), "the tab's list stays the same list (its rows and the keyboard's place kept)");
            Assert.True(film.Tiles.All(t => t.Thumb != null), "every look drawn");
        }
        finally
        {
            FilterGameRow.ForRenderPicture = null;
        }
    }

    [Test]
    public static void A_click_on_a_tab_opens_it() => TestKit.OnSta(() =>
    {
        var s = new AppSettings();
        s.Filters.Games.Add(new FilteredGame { Exe = FakeExe(Temp("tabs"), "Tabs.exe", true, "d3d11.dll"), Label = "Tabs", Confirmed = true, On = true, Look = FilterLook.Film });
        s.Normalize();
        var vm = new SettingsViewModel();
        vm.SeedSettings(s);
        var row = vm.FilterGames.Single();
        // The page's tab bar: four radio buttons in one panel (so WPF unchecks the others itself), each bound to its tab
        var bar = new StackPanel { DataContext = row };
        var tabs = Enumerable.Range(0, 4).Select(i =>
        {
            var tab = new RadioButton();
            BindingOperations.SetBinding(tab, ToggleButton.IsCheckedProperty, new Binding($"Groups[{i}].IsOpen"));
            bar.Children.Add(tab);
            return tab;
        }).ToArray();
        void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        Pump();
        Assert.Equal("False,False,True,False", string.Join(",", tabs.Select(t => t.IsChecked)), "Cinematic open at first");
        tabs[3].SetCurrentValue(ToggleButton.IsCheckedProperty, true); // what a click does
        Pump();
        Assert.Equal(LookGroup.Atmosphere, row.Group, "the clicked tab opens");
        Assert.Equal("False,False,False,True", string.Join(",", tabs.Select(t => t.IsChecked)), "and is the one checked");
    });
}
