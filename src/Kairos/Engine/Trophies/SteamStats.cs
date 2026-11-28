using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Kairos.Engine.Trophies;

/// <summary>What the trophy helper reads of one game's achievements (<see cref="SteamStats"/>; a fake in the tests).</summary>
public interface IAchievementSource
{
    ulong RequestUserStats(ulong steamId);
    ulong RequestGlobalPercentages();
    bool Done(ulong call);
    List<int> Callbacks();
    int Count { get; }
    string? Name(int index);
    bool? Achieved(string api, out uint unlockTime);
    string Attribute(string api, string key);
    float? Percent(string api);
    (int Width, int Height, byte[] Rgba)? Icon(string api);
}

/// <summary>What the achievement manager's helper also changes (<see cref="SteamStats"/>; a fake in the tests).</summary>
public interface IAchievementEditor : IAchievementSource
{
    bool Set(string api);
    bool Clear(string api);
    /// <summary>Sends every change made since to Steam.</summary>
    bool Store();
    /// <summary>A stat's value (null: Steam does not know it).</summary>
    double? Stat(string name, bool isFloat);
    bool SetStat(string name, bool isFloat, double value);
}

/// <summary>
/// Where each call sits in STEAMUSERSTATS_INTERFACE_VERSION013's table, as Steam Achievement Manager lays it out (MSVC
/// puts overloads in reverse: GetStat(float) before GetStat(int32)). ResetAllStats (20) is never called.
/// </summary>
internal static class StatsTable
{
    public const int GetStatFloat = 0, GetStatInt = 1, SetStatFloat = 2, SetStatInt = 3, SetAchievement = 6, ClearAchievement = 7,
        AndUnlockTime = 8, StoreStats = 9, Icon = 10, Attribute = 11, Count = 13, Name = 14, RequestUserStats = 15, RequestGlobal = 33, Percent = 36;
}

/// <summary>
/// One game's achievements as the installed Steam itself knows them: its own client library (steamclient64.dll) loaded
/// in this process and connected as the game (SteamAppId), the way Steam Achievement Manager does (its interface
/// layouts, zlib licence). Nothing is shipped or downloaded and the game is never touched. One app per process: the
/// helper that runs it (<see cref="TrophyHelper"/>) ends with the game.
/// </summary>
public sealed unsafe class SteamStats : IAchievementEditor, IDisposable
{
    /// <summary>What <see cref="Open"/> says when Steam is installed but not running, or nobody is signed in to it.</summary>
    public const string NotRunning = "Steam is not running", NoUser = "Steam has no signed-in user";

    readonly nint _client, _stats, _utils;
    readonly int _pipe, _user;
    readonly delegate* unmanaged<int, CallbackMessage*, int*, byte> _getCallback;
    readonly delegate* unmanaged<int, byte> _freeCallback;
    bool _closed;

    [StructLayout(LayoutKind.Sequential)]
    struct CallbackMessage
    {
        public int User, Id;
        public nint Param;
        public int Size;
    }

    SteamStats(nint client, int pipe, int user, nint utils, nint stats, nint getCallback, nint freeCallback)
    {
        (_client, _pipe, _user, _utils, _stats) = (client, pipe, user, utils, stats);
        _getCallback = (delegate* unmanaged<int, CallbackMessage*, int*, byte>)getCallback;
        _freeCallback = (delegate* unmanaged<int, byte>)freeCallback;
    }

    /// <summary>A method of a Steam interface: its <paramref name="index"/>-th entry in the object's table.</summary>
    static nint Method(nint self, int index) => (*(nint**)self)[index];

    /// <summary>
    /// Connects to the running Steam as <paramref name="appId"/>; null with <paramref name="why"/> when Steam is not
    /// installed or not running, or would not take the app.
    /// </summary>
    public static SteamStats? Open(uint appId, out string why)
    {
        string? dll = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam\ActiveProcess", "SteamClientDll64", null) as string;
        if (string.IsNullOrEmpty(dll) && Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string steam)
            dll = Path.Combine(steam, "steamclient64.dll");
        if (string.IsNullOrEmpty(dll) || !File.Exists(dll))
        {
            why = "Steam is not installed";
            return null;
        }
        string folder = Path.GetDirectoryName(Path.GetFullPath(dll))!;
        Environment.SetEnvironmentVariable("SteamAppId", appId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        SetDllDirectory(folder + ";" + Path.Combine(folder, "bin"));
        nint module = LoadLibraryEx(dll, 0, 8 /* LOAD_WITH_ALTERED_SEARCH_PATH */);
        nint create = module != 0 ? GetProcAddress(module, "CreateInterface") : 0;
        nint getCallback = module != 0 ? GetProcAddress(module, "Steam_BGetCallback") : 0;
        nint freeCallback = module != 0 ? GetProcAddress(module, "Steam_FreeLastCallback") : 0;
        if (create == 0 || getCallback == 0 || freeCallback == 0)
        {
            why = "Steam's client library did not load";
            return null;
        }
        nint client;
        fixed (byte* version = "SteamClient018"u8)
            client = ((delegate* unmanaged<byte*, int*, nint>)create)(version, null);
        if (client == 0)
        {
            why = "Steam's client interface is missing";
            return null;
        }
        int pipe = ((delegate* unmanaged<nint, int>)Method(client, 0))(client);
        if (pipe == 0)
        {
            why = NotRunning;
            return null;
        }
        int user = ((delegate* unmanaged<nint, int, int>)Method(client, 2))(client, pipe);
        nint utils = 0, stats = 0;
        if (user != 0)
        {
            fixed (byte* version = "SteamUtils005"u8)
                utils = ((delegate* unmanaged<nint, int, byte*, nint>)Method(client, 9))(client, pipe, version);
            fixed (byte* version = "STEAMUSERSTATS_INTERFACE_VERSION013"u8)
                stats = ((delegate* unmanaged<nint, int, int, byte*, nint>)Method(client, 13))(client, user, pipe, version);
        }
        var opened = new SteamStats(client, pipe, user, utils, stats, getCallback, freeCallback);
        if (user == 0 || utils == 0 || stats == 0)
        {
            opened.Dispose();
            why = NoUser;
            return null;
        }
        uint running = ((delegate* unmanaged<nint, uint>)Method(utils, 9))(utils); // GetAppID
        if (running != appId)
        {
            opened.Dispose();
            why = $"Steam took this as app {running}, not {appId}";
            return null;
        }
        why = "";
        return opened;
    }

    /// <summary>The signed-in user's 64-bit Steam id, from Steam's own record of who is signed in (0: nobody).</summary>
    public static ulong SignedInUser() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam\ActiveProcess", "ActiveUser", 0) is int account && account != 0
            ? 76561197960265728UL + (uint)account : 0;

    /// <summary>Asks Steam for the user's stats of this app (answered by callback <see cref="StatsReceived"/>).</summary>
    public ulong RequestUserStats(ulong steamId) => ((delegate* unmanaged<nint, ulong, ulong>)Method(_stats, StatsTable.RequestUserStats))(_stats, steamId);

    /// <summary>Asks Steam for every achievement's share of players (answered as <see cref="Done"/> says).</summary>
    public ulong RequestGlobalPercentages() => ((delegate* unmanaged<nint, ulong>)Method(_stats, StatsTable.RequestGlobal))(_stats);

    public const int StatsReceived = 1101;

    /// <summary>A call Steam answers later is done (and did not fail).</summary>
    public bool Done(ulong call)
    {
        byte failed = 0;
        return ((delegate* unmanaged<nint, ulong, byte*, byte>)Method(_utils, 11))(_utils, call, &failed) != 0 && failed == 0;
    }

    /// <summary>The callbacks Steam has for this process, taken off its queue (it must be emptied now and then).</summary>
    public List<int> Callbacks()
    {
        var ids = new List<int>();
        CallbackMessage message;
        int call;
        while (ids.Count < 256 && _getCallback(_pipe, &message, &call) != 0)
        {
            ids.Add(message.Id);
            _freeCallback(_pipe);
        }
        return ids;
    }

    public int Count => (int)((delegate* unmanaged<nint, uint>)Method(_stats, StatsTable.Count))(_stats);

    /// <summary>The <paramref name="index"/>-th achievement's API name (the game's own key for it).</summary>
    public string? Name(int index) =>
        Marshal.PtrToStringUTF8(((delegate* unmanaged<nint, uint, nint>)Method(_stats, StatsTable.Name))(_stats, (uint)index));

    /// <summary>
    /// Whether the user has the achievement (null: Steam does not know it yet), and when it was unlocked (Unix seconds,
    /// 0 when Steam did not say).
    /// </summary>
    public bool? Achieved(string api, out uint unlockTime)
    {
        byte achieved = 0;
        uint time = 0;
        nint name = Marshal.StringToCoTaskMemUTF8(api);
        try
        {
            bool known = ((delegate* unmanaged<nint, nint, byte*, uint*, byte>)Method(_stats, StatsTable.AndUnlockTime))(_stats, name, &achieved, &time) != 0;
            unlockTime = known ? time : 0;
            return known ? achieved != 0 : null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(name);
        }
    }

    /// <summary>"name", "desc" or "hidden" of an achievement, in Steam's language.</summary>
    public string Attribute(string api, string key)
    {
        nint name = Marshal.StringToCoTaskMemUTF8(api), which = Marshal.StringToCoTaskMemUTF8(key);
        try
        {
            return Marshal.PtrToStringUTF8(((delegate* unmanaged<nint, nint, nint, nint>)Method(_stats, StatsTable.Attribute))(_stats, name, which)) ?? "";
        }
        finally
        {
            Marshal.FreeCoTaskMem(name);
            Marshal.FreeCoTaskMem(which);
        }
    }

    /// <summary>The share of players who have the achievement, 0..100 (null until the global shares came).</summary>
    public float? Percent(string api)
    {
        float percent = 0;
        nint name = Marshal.StringToCoTaskMemUTF8(api);
        try
        {
            return ((delegate* unmanaged<nint, nint, float*, byte>)Method(_stats, StatsTable.Percent))(_stats, name, &percent) != 0 ? percent : null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(name);
        }
    }

    /// <summary>The achievement's icon as RGBA pixels (null while Steam is still fetching it).</summary>
    public (int Width, int Height, byte[] Rgba)? Icon(string api)
    {
        nint name = Marshal.StringToCoTaskMemUTF8(api);
        int image;
        try
        {
            image = ((delegate* unmanaged<nint, nint, int>)Method(_stats, StatsTable.Icon))(_stats, name);
        }
        finally
        {
            Marshal.FreeCoTaskMem(name);
        }
        uint width = 0, height = 0;
        if (image == 0 || ((delegate* unmanaged<nint, int, uint*, uint*, byte>)Method(_utils, 5))(_utils, image, &width, &height) == 0
            || width is 0 or > 1024 || height is 0 or > 1024)
            return null;
        var rgba = new byte[width * height * 4];
        fixed (byte* pixels = rgba)
            if (((delegate* unmanaged<nint, int, byte*, int, byte>)Method(_utils, 6))(_utils, image, pixels, rgba.Length) == 0)
                return null;
        return ((int)width, (int)height, rgba);
    }

    public bool Set(string api) => Named(api, name => ((delegate* unmanaged<nint, nint, byte>)Method(_stats, StatsTable.SetAchievement))(_stats, name) != 0);

    public bool Clear(string api) => Named(api, name => ((delegate* unmanaged<nint, nint, byte>)Method(_stats, StatsTable.ClearAchievement))(_stats, name) != 0);

    public bool Store() => ((delegate* unmanaged<nint, byte>)Method(_stats, StatsTable.StoreStats))(_stats) != 0;

    public double? Stat(string stat, bool isFloat) => Named(stat, name =>
    {
        if (isFloat)
        {
            float value = 0;
            return ((delegate* unmanaged<nint, nint, float*, byte>)Method(_stats, StatsTable.GetStatFloat))(_stats, name, &value) != 0 ? value : (double?)null;
        }
        int whole = 0;
        return ((delegate* unmanaged<nint, nint, int*, byte>)Method(_stats, StatsTable.GetStatInt))(_stats, name, &whole) != 0 ? whole : (double?)null;
    });

    public bool SetStat(string stat, bool isFloat, double value) => Named(stat, name => isFloat
        ? ((delegate* unmanaged<nint, nint, float, byte>)Method(_stats, StatsTable.SetStatFloat))(_stats, name, (float)value) != 0
        : ((delegate* unmanaged<nint, nint, int, byte>)Method(_stats, StatsTable.SetStatInt))(_stats, name, (int)Math.Round(value)) != 0);

    /// <summary>Calls Steam with <paramref name="text"/> as a UTF-8 string of its own, freed after.</summary>
    static T Named<T>(string text, Func<nint, T> call)
    {
        nint name = Marshal.StringToCoTaskMemUTF8(text);
        try
        {
            return call(name);
        }
        finally
        {
            Marshal.FreeCoTaskMem(name);
        }
    }

    public void Dispose()
    {
        if (_closed)
            return;
        _closed = true;
        if (_user != 0)
            ((delegate* unmanaged<nint, int, int, void>)Method(_client, 4))(_client, _pipe, _user); // ReleaseUser
        ((delegate* unmanaged<nint, int, byte>)Method(_client, 1))(_client, _pipe); // ReleaseSteamPipe
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern nint LoadLibraryEx(string path, nint file, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, BestFitMapping = false)] static extern nint GetProcAddress(nint module, string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool SetDllDirectory(string path);
}
