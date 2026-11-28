using System.Collections.Concurrent;

namespace Kairos.Engine;

/// <summary>What an app in front is, as far as recording games goes (<see cref="GameDetect.Kind"/>).</summary>
public enum AppKind { Game, Unknown, Overlay, NotGame }

/// <summary>
/// Which apps are games, by positive signs: a game library's folder, a short list of games installed elsewhere, a game
/// engine's build (Unreal's and Unity's, Minecraft Java's window) or Windows' own list (<see cref="WindowsGames"/>) make a
/// sure game; a browser, a player, an editor, Windows' own and any app on a browser engine (Electron, CEF: known by its
/// files) are none: that list is asked first, before any sign of a game. Anything else is unknown: in full screen it still counts as playing, but the game capture tries it once, not
/// three times (<see cref="HookAttempts"/>). Nothing is looked up online.
/// </summary>
public static class GameDetect
{
    /// <summary>
    /// Apps that fill the screen without being games (OBS's own list for "any fullscreen", with today's browsers and
    /// players): in Games and screen the screen shows them; hooking them gives no picture and only retries.
    /// </summary>
    static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "kairos", "explorer", "steam", "steamwebhelper", "battle.net", "galaxyclient", "skype", "uplay", "origin", "devenv", "taskmgr",
        "systemsettings", "applicationframehost", "shellexperiencehost", "searchui", "searchhost", "lockapp", "textinputhost",
        "chrome", "msedge", "firefox", "brave", "opera", "opera_gx", "vivaldi", "arc", "discord", "obs64",
        "vlc", "mpc-hc64", "mpc-be64", "potplayermini64", "wmplayer", "microsoft.media.player", "mpv", "powerpnt",
        // Video apps (Netflix's app, Films & TV, web apps in a WebView), Windows' own screens and the screen-snipping tool
        // (its overlay fills the screen: a user's log had the layer hooking it).
        "wwahost", "msedgewebview2", "netflix", "video.ui", "plex", "kodi", "startmenuexperiencehost", "screenclippinghost",
        "snippingtool",
        // Desktop apps on a browser engine, full screen at times: the Claude app was hooked as a game every 4 s.
        "claude", "code", "cursor", "slack", "ms-teams", "teams", "whatsapp", "telegram", "spotify", "notion", "zoom",
        // Launchers inside the game libraries' folders (whatever else is there is a game): Epic's, Riot's and League's
        // clients, Rockstar's.
        "epicgameslauncher", "riotclientservices", "riotclientux", "riotclientuxrender", "leagueclient", "leagueclientux",
        "leagueclientuxrender", "launcher", "socialclubhelper", "bsglauncher", "rsi launcher", "ffxivboot", "ffxivboot64",
        "ffxivlauncher", "ffxivlauncher64", "minecraft", "minecraftlauncher",
        // Editors, 3D tools and remote screens that fill the screen: a hook into them gives nothing a game's would (the
        // Unreal and Unity editors are no games though what they build is). Game streaming clients are left unknown:
        // they are how some people play.
        "resolve", "adobe premiere pro", "afterfx", "photoshop", "illustrator", "blender", "unity", "unity hub", "unrealeditor",
        "ue4editor", "maya", "3dsmax", "acad", "sldworks", "krita", "clipstudiopaint", "capcut", "obs32", "streamlabs obs",
        "anydesk", "teamviewer", "vmware", "virtualboxvm", "mstsc", "figma",
        // Emulator frontends (a menu of games: the game is the emulator they start) and tools sold on Steam.
        "emulationstation", "retrobat", "es-de", "launchbox", "bigbox", "playnite.fullscreenapp", "playnite.desktopapp",
        "pegasus-fe", "wallpaper32", "wallpaper64", "wallpaperui",
    };

    /// <summary>Emulators (exe without ".exe"): sure games, their clips named after the game they run (its ROM).</summary>
    static readonly HashSet<string> Emulators = new(StringComparer.OrdinalIgnoreCase)
    {
        "retroarch", "Dolphin", "pcsx2-qt", "pcsx2-qtx64", "rpcs3", "Ryujinx", "Cemu", "PPSSPPWindows64", "eden", "duckstation",
        "duckstation-qt-x64-ReleaseLTCG", "xemu", "xenia", "xenia_canary", "azahar", "lime3ds", "citra-qt", "melonDS", "shadps4",
        "Vita3K", "yuzu", "sudachi", "citron", "flycast", "redream", "mame",
    };

    /// <summary>
    /// Overlays over a game: NVIDIA's (Alt+Z), AMD's (Alt+R), the Xbox Game Bar (Win+G), Overwolf. Never hooked, but one
    /// in front still means its game is: the replay goes on, an update waits.
    /// </summary>
    static readonly HashSet<string> OverlayHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "nvidia overlay", "nvidia share", "radeonsoftware", "gamebar", "gamebarftserver", "overwolf",
        "losslessscaling", // draws a game scaled over it
    };

    /// <summary>
    /// The folders game libraries install into, under any drive or library root. Not Battle.net's own folder: it holds
    /// only its launcher (Blizzard's games go beside it, <see cref="KnownGames"/>).
    /// </summary>
    static readonly string[] LibraryFolders =
    [
        @"\steamapps\common\", @"\Epic Games\", @"\GOG Galaxy\Games\", @"\GOG Games\", @"\EA Games\", @"\Origin Games\",
        @"\Ubisoft Game Launcher\games\", @"\XboxGames\", @"\Riot Games\", @"\Rockstar Games\", @"\HoYoPlay\games\",
        @"\Amazon Games\Library\", @"\itch\apps\", @"\Battlestate Games\", @"\Roberts Space Industries\",
        @"\Grinding Gear Games\", @"\SquareEnix\", @"\Nexon\Library\",
    ];

    /// <summary>
    /// Games often installed outside those folders (exe without ".exe"): Blizzard's, Roblox, Minecraft, HoYoverse's,
    /// emulators, and online games with a folder of their own (several guarded by an anti-cheat: known by name alone).
    /// </summary>
    static readonly HashSet<string> KnownGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Overwatch", "Wow", "Diablo IV", "cod", "RobloxPlayerBeta", "Minecraft.Windows", "osu!", "GenshinImpact", "StarRail",
        "ZenlessZoneZero", "WowClassic", "Hearthstone", "SC2_x64", "D2R", "Diablo III64", "EscapeFromTarkov", "StarCitizen", "aces", "WorldOfTanks",
        "PathOfExile", "PathOfExile_x64", "ffxiv_dx11", "BlackDesert64", "Gw2-64", "eso64",
    };

    /// <summary>How Unreal names a game's shipped program (its small starter beside the game's folder is not the game).</summary>
    static readonly string[] UnrealBuilds = ["-Win64-Shipping", "-WinGDK-Shipping"];

    /// <summary>Minecraft Java runs in Java's own program: told by its window (GLFW since 1.13, LWJGL before).</summary>
    static readonly HashSet<string> JavaGameWindows = new(StringComparer.Ordinal) { "GLFW30", "LWJGL" };

    /// <summary>
    /// Files beside an app on a browser engine: Electron's and Chromium's, CEF's, and Firefox's (beside every browser
    /// built on it: Zen, LibreWolf, Floorp, Waterfox).
    /// </summary>
    static readonly string[] BrowserEngineFiles = ["icudtl.dat", "chrome_100_percent.pak", @"resources\app.asar", "xul.dll"];

    /// <summary>
    /// A Chromium browser's folder: its engine's files are one folder down, in a folder named as its version
    /// ("130.0.6723.174": Thorium, Vivaldi and the next one nobody listed). A game's own CEF folder has another name.
    /// </summary>
    static bool ChromiumBeside(string folder)
    {
        try
        {
            return Directory.EnumerateDirectories(folder).Any(d =>
                Version.TryParse(Path.GetFileName(d), out var version) && version.Build >= 0 // three parts or four
                && File.Exists(Path.Combine(d, "chrome_100_percent.pak")));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false; // a folder that cannot be listed tells nothing
        }
    }

    static readonly string WindowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + @"\";

    /// <summary>What each program file was found to be: its folder is looked at once.</summary>
    static readonly ConcurrentDictionary<string, AppKind> ByPath = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Self-tests: test windows' apps (exe without ".exe") that count as sure games.</summary>
    internal static IReadOnlySet<string>? ForTest { get; set; }

    /// <param name="exe">The app's exe name without ".exe".</param>
    /// <param name="path">Its program file, or null when it cannot be read (a game its anti-cheat guards): then its name alone.</param>
    /// <param name="windowClass">Its window's class when a window is at hand (Minecraft Java is told by it alone).</param>
    public static AppKind Kind(string exe, string? path, string? windowClass = null)
    {
        if (ForTest?.Contains(exe) == true)
            return AppKind.Game;
        if (NotGames.Contains(exe) || exe.Equals(App.ProcessList.SelfName, StringComparison.OrdinalIgnoreCase))
            return AppKind.NotGame;
        if (OverlayHosts.Contains(exe))
            return AppKind.Overlay;
        // By name or window alone: no path is needed (an anti-cheat keeps it), and nothing of these is kept by path
        // (Java's program is every Java app's).
        if (UnrealBuilds.Any(b => exe.EndsWith(b, StringComparison.OrdinalIgnoreCase))
            || windowClass != null && JavaGameWindows.Contains(windowClass) && exe.ToLowerInvariant() is "javaw" or "java")
            return AppKind.Game;
        if (path == null)
            return KnownGames.Contains(exe) || Emulators.Contains(exe) ? AppKind.Game : AppKind.Unknown;
        if (!ByPath.TryGetValue(path, out var kind))
            ByPath[path] = kind = FromPath(exe, path);
        else if (kind == AppKind.Unknown && WindowsGames.Knows(path))
            ByPath[path] = kind = AppKind.Game; // played for the first time while Kairos ran: Windows has listed it since
        return kind;
    }

    static AppKind FromPath(string exe, string path)
    {
        if (path.StartsWith(WindowsFolder, StringComparison.OrdinalIgnoreCase))
            return AppKind.NotGame;
        string? folder = Path.GetDirectoryName(path);
        if (LibraryFolders.Any(f => path.Contains(f, StringComparison.OrdinalIgnoreCase)) || KnownGames.Contains(exe) || Emulators.Contains(exe))
            return AppKind.Game;
        // Before Windows' list: an app on a browser engine the user once marked as a game in the Game Bar is still none.
        if (folder != null && (BrowserEngineFiles.Any(f => File.Exists(Path.Combine(folder, f))) || ChromiumBeside(folder)))
            return AppKind.NotGame;
        return folder != null && File.Exists(Path.Combine(folder, "UnityPlayer.dll")) // a Unity build (its editor has none beside it)
               || WindowsGames.Knows(path) ? AppKind.Game : AppKind.Unknown;
    }

    /// <summary>
    /// The folder a game is installed in: the one right under a game library's folder (all of the game, wherever in it
    /// the program is), or else its program's own folder.
    /// </summary>
    public static string? InstallFolder(string exePath)
    {
        foreach (string library in LibraryFolders)
        {
            int at = exePath.IndexOf(library, StringComparison.OrdinalIgnoreCase);
            if (at >= 0 && exePath.IndexOf('\\', at + library.Length) is var end and > 0)
                return exePath[..end];
        }
        return Path.GetDirectoryName(exePath);
    }

    public static bool IsEmulator(string exe) => Emulators.Contains(exe);

    /// <summary>
    /// The app gets a clip folder of its own: a sure game, or a process Kairos cannot open (an anti-cheat guards it: games,
    /// nearly always) that is on no other list. Anything else (an unknown app in full screen too) saves to Desktop.
    /// </summary>
    public static bool NamesFolder(string exe, string? path, string? windowClass = null) =>
        Kind(exe, path, windowClass) is var kind && (kind == AppKind.Game || path == null && kind == AppKind.Unknown);

    /// <summary>The game capture may hook it: a game, or an unknown app (an overlay is its game's, never hooked itself).</summary>
    public static bool MayHook(AppKind kind) => kind is AppKind.Game or AppKind.Unknown;

    /// <summary>The tries a game capture has at it (<see cref="HookAttempts"/>): all of them for a sure game, one for an unknown app.</summary>
    internal static int HookTries(AppKind kind) => kind == AppKind.Game ? HookAttempts.MaxTries : 1;
}
