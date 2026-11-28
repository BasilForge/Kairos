using System.Text;

namespace Kairos.Engine.Filters;

/// <summary>How a game draws: through DXGI (Direct3D 10, 11, 12), Direct3D 9, OpenGL, or Vulkan alone (not supported yet).</summary>
public enum GraphicsApi { Dxgi, D3D9, OpenGL, Vulkan }

/// <summary>A game's program as the filters need it: 64-bit or 32-bit, and how it draws.</summary>
public readonly record struct GameBinary(bool Is64, GraphicsApi Api)
{
    /// <summary>The name the filters' DLL takes beside the game, so the game loads it: the one its graphics API loads.</summary>
    public string ProxyName => Api switch { GraphicsApi.D3D9 => "d3d9.dll", GraphicsApi.OpenGL => "opengl32.dll", _ => "dxgi.dll" };

    static readonly (string Name, GraphicsApi Api)[] ApiNames =
    [
        ("d3d12.dll", GraphicsApi.Dxgi), ("d3d11.dll", GraphicsApi.Dxgi), ("dxgi.dll", GraphicsApi.Dxgi), ("d3d10", GraphicsApi.Dxgi),
        ("d3d9.dll", GraphicsApi.D3D9), ("opengl32.dll", GraphicsApi.OpenGL), ("vulkan-1.dll", GraphicsApi.Vulkan),
    ];

    /// <summary>
    /// Reads <paramref name="exe"/>: its PE header for x64 or x86 (null for anything else, ARM or not a program), then
    /// how it draws: the graphics DLLs it imports (or delay-loads), which say it for sure; else the names its bytes carry
    /// (Unreal loads its renderer by name). DXGI before Direct3D 9 before OpenGL before Vulkan, as most games that carry
    /// several start with the first. None found: DXGI, most games' way. (Bayonetta imports d3d9.dll but carries "dxgi.dll".)
    /// </summary>
    public static GameBinary? Read(string exe)
    {
        using var file = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        var header = new byte[0x40];
        if (file.Read(header, 0, header.Length) < header.Length || header[0] != 'M' || header[1] != 'Z')
            return null;
        int peAt = BitConverter.ToInt32(header, 0x3C);
        var coff = new byte[24];
        if (peAt <= 0)
            return null; // a broken header: a negative place throws on the seek
        file.Position = peAt;
        if (file.Read(coff, 0, coff.Length) < coff.Length || coff[0] != 'P' || coff[1] != 'E' || coff[2] != 0 || coff[3] != 0)
            return null;
        bool is64;
        switch (BitConverter.ToUInt16(coff, 4))
        {
            case 0x8664: is64 = true; break;
            case 0x014C: is64 = false; break;
            default: return null;
        }
        var imported = Imports(file, peAt, BitConverter.ToUInt16(coff, 6), BitConverter.ToUInt16(coff, 20));
        GraphicsApi? api = Pick(ApiNames.Where(n => imported.Any(i => i.StartsWith(n.Name, StringComparison.Ordinal))).Select(n => n.Name));
        if (api == null)
        {
            file.Position = 0;
            api = Pick(Found(file));
        }
        // A Source engine game: its small hl2.exe carries no graphics name, bin\shaderapidx9.dll draws with Direct3D 9
        if (api == null && File.Exists(Path.Combine(Path.GetDirectoryName(exe) ?? "", "bin", "shaderapidx9.dll")))
            api = GraphicsApi.D3D9;
        return new GameBinary(is64, api ?? GraphicsApi.Dxgi);
    }

    static GraphicsApi? Pick(IEnumerable<string> names)
    {
        var set = names.ToHashSet();
        return ApiNames.Where(n => set.Contains(n.Name)).Select(n => (GraphicsApi?)n.Api).FirstOrDefault();
    }

    /// <summary>The DLL names (lower case) in the program's import and delay-load tables; none when they cannot be read.</summary>
    static List<string> Imports(FileStream file, int peAt, int sections, int optionalSize)
    {
        var names = new List<string>();
        try
        {
            var optional = new byte[optionalSize];
            file.Position = peAt + 24;
            if (optionalSize < 120 || file.Read(optional, 0, optionalSize) < optionalSize)
                return names;
            int directories = BitConverter.ToUInt16(optional, 0) == 0x20B ? 112 : 96; // PE32+ or PE32
            var table = new byte[sections * 40];
            if (file.Read(table, 0, table.Length) < table.Length)
                return names;
            long Offset(uint rva)
            {
                for (int s = 0; s < sections; s++)
                {
                    uint va = BitConverter.ToUInt32(table, s * 40 + 12), size = Math.Max(BitConverter.ToUInt32(table, s * 40 + 8), BitConverter.ToUInt32(table, s * 40 + 16));
                    if (rva >= va && rva < va + size)
                        return rva - va + BitConverter.ToUInt32(table, s * 40 + 20);
                }
                return -1;
            }
            string? Name(uint rva)
            {
                long at = Offset(rva);
                if (at < 0)
                    return null;
                var bytes = new byte[64];
                file.Position = at;
                int read = file.Read(bytes, 0, bytes.Length);
                int end = Array.IndexOf(bytes, (byte)0, 0, read);
                return Encoding.ASCII.GetString(bytes, 0, end < 0 ? read : end).ToLowerInvariant();
            }
            // Directory 1: imports (20-byte entries, the name's RVA at 12); 13: delay-loads (32-byte entries, at 4)
            foreach (var (index, entry, nameAt) in new[] { (1, 20, 12), (13, 32, 4) })
            {
                if (directories + index * 8 + 8 > optionalSize)
                    continue;
                long at = Offset(BitConverter.ToUInt32(optional, directories + index * 8));
                for (int i = 0; at >= 0 && i < 512; i++)
                {
                    var descriptor = new byte[entry];
                    file.Position = at + i * entry;
                    if (file.Read(descriptor, 0, entry) < entry || descriptor.All(b => b == 0))
                        break;
                    if (Name(BitConverter.ToUInt32(descriptor, nameAt)) is { Length: > 0 } dll)
                        names.Add(dll);
                }
            }
        }
        catch (Exception e) when (e is IOException or ArgumentException)
        {
        }
        return names;
    }

    /// <summary>Which of the API names appear in the stream (any case), read in 1 MB pieces that overlap by a name's length.</summary>
    static HashSet<string> Found(Stream stream)
    {
        var found = new HashSet<string>();
        byte[][] names = [.. ApiNames.Select(n => Encoding.ASCII.GetBytes(n.Name))];
        const int overlap = 16;
        var buffer = new byte[(1 << 20) + overlap];
        int kept = 0, read;
        while ((read = stream.Read(buffer, kept, buffer.Length - kept)) > 0)
        {
            int length = kept + read;
            for (int i = 0; i < length; i++)
                if (buffer[i] is >= (byte)'A' and <= (byte)'Z')
                    buffer[i] += 32;
            var span = buffer.AsSpan(0, length);
            for (int n = 0; n < names.Length; n++)
                if (span.IndexOf(names[n]) >= 0)
                    found.Add(ApiNames[n].Name);
            kept = Math.Min(overlap, length);
            Array.Copy(buffer, length - kept, buffer, 0, kept);
        }
        return found;
    }
}

/// <summary>Whether a game may get filters: free, behind its own anti-cheat (warned, the user decides), or a known online game (never).</summary>
public enum GameGuard { Free, AntiCheat, Online }

public static class FilterGuard
{
    /// <summary>
    /// Online games guarded by an anti-cheat that bans for changed graphics files (exe or install folder name, any case):
    /// never offered. shortcut: a hand list; grow it when a user names one it misses.
    /// </summary>
    static readonly HashSet<string> OnlineGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "r5apex", "r5apex_dx12", "Apex Legends", "VALORANT", "VALORANT-Win64-Shipping", "FortniteClient-Win64-Shipping", "Fortnite",
        "cs2", "Counter-Strike Global Offensive", "csgo", "cod", "Call of Duty", "ModernWarfare", "BlackOps6", "FallGuys_client",
        "FallGuys", "Fall Guys", "RainbowSix", "RainbowSix_BE", "Tom Clancy's Rainbow Six Siege", "RocketLeague", "rocketleague",
        "TslGame", "PUBG", "Overwatch", "League of Legends", "LeagueClient", "dota2", "dota 2 beta", "DeadByDaylight-Win64-Shipping",
        "Dead by Daylight", "EscapeFromTarkov", "RustClient", "Rust", "destiny2", "Destiny 2", "Warframe.x64", "Warframe",
        "Discovery", "THE FINALS", "Marvel-Win64-Shipping", "MarvelRivals", "Marvel Rivals", "TheDivision2",
        "GTA5", "GTA5_Enhanced", "Grand Theft Auto V", "Grand Theft Auto V Enhanced", "naraka", "NARAKA BLADEPOINT", "XDefiant",
        "bf2042", "Battlefield 2042", "bf6", "Battlefield 6", "HuntGame", "Hunt Showdown", "Hunt Showdown 1896", "SquadGame",
        "ArenaBreakoutInfinite", "DeltaForceClient-Win64-Shipping", "Delta Force", "FragPunk",
    };

    /// <summary>
    /// What an anti-cheat leaves in a game's folders, by name in any case: any with "anticheat" in it (EasyAntiCheat, EA's
    /// EAAntiCheat, AntiCheatExpert and the ones not named here), BattlEye and its service, nProtect, XIGNCODE, EAC's launcher.
    /// </summary>
    static readonly string[] AntiCheatNames =
        ["*anticheat*", "*anti_cheat*", "*anti-cheat*", "*anti cheat*", "BattlEye", "BEService*", "nProtect", "XIGNCODE*", "start_protected_game.exe"];

    /// <summary>Something of an anti-cheat in <paramref name="place"/> itself (not below it).</summary>
    static bool HoldsAntiCheat(string place)
    {
        try
        {
            return AntiCheatNames.Any(name => Directory.EnumerateFileSystemEntries(place, name).Any());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <param name="exe">The game's program.</param>
    /// <param name="installFolder">Its install folder (the one under the library's folder), or null for the exe's own.</param>
    public static GameGuard Check(string exe, string? installFolder = null)
    {
        string folder = installFolder ?? Path.GetDirectoryName(exe) ?? "";
        if (IsOnline(exe, folder))
            return GameGuard.Online;
        if (Places(exe, folder).Any(HoldsAntiCheat))
            return GameGuard.AntiCheat;
        try
        {
            // One level down in the game's own folder too (ELDEN RING keeps it in Game\EasyAntiCheat), never in the
            // folders above it: those hold other games
            if (Directory.EnumerateDirectories(folder).Any(HoldsAntiCheat))
                return GameGuard.AntiCheat;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return GameGuard.Free;
    }

    /// <summary>A known online game, by its program's or install folder's name alone (no look in its folders).</summary>
    public static bool IsOnline(string exe, string? installFolder = null)
    {
        string folder = installFolder ?? Path.GetDirectoryName(exe) ?? "";
        return OnlineGames.Contains(Path.GetFileNameWithoutExtension(exe)) || OnlineGames.Contains(Path.GetFileName(folder.TrimEnd('\\')));
    }

    /// <summary>
    /// Where an anti-cheat may sit: the install folder, the program's folder and up to three folders above it (Unreal
    /// keeps the program in &lt;game&gt;\&lt;project&gt;\Binaries\Win64), never past a library's "common" folder.
    /// </summary>
    static IEnumerable<string> Places(string exe, string folder)
    {
        var places = new List<string> { folder };
        string? place = Path.GetDirectoryName(exe);
        for (int up = 0; place != null && up < 4 && !Path.GetFileName(place).Equals("common", StringComparison.OrdinalIgnoreCase); up++, place = Path.GetDirectoryName(place))
            if (Path.GetPathRoot(place) != place)
                places.Add(place);
        return places.Distinct(StringComparer.OrdinalIgnoreCase);
    }
}
