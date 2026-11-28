using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Kairos.Engine.Filters;

/// <summary>Where a game's folder stands for the filters.</summary>
public enum FolderState
{
    /// <summary>Nothing of Kairos there, and nothing in the way.</summary>
    Off,
    /// <summary>Kairos's filters are there.</summary>
    On,
    /// <summary>Another ReShade or mod uses the file the filters need (or is a ReShade under another name): left alone until the user lets Kairos manage it.</summary>
    Taken,
    /// <summary>A normal user cannot write in the game's folder (Kairos never asks for admin).</summary>
    Protected,
}

/// <summary>
/// The filters' files beside a game's program: our ReShade copy under the name the game loads, its settings, the look,
/// Kairos.fx, and a list of what Kairos put there and moved aside (kairos-filters.json), so taking them off leaves the
/// folder exactly as it was. A file in the way goes aside as "name.kairos-backup" and comes back afterwards.
/// </summary>
public static class FilterFiles
{
    public const string Config = "KairosFilters.ini", Preset = "KairosFilters.preset.ini", Folder = "kairos-filters", Effect = "Kairos.fx",
        Manifest = "kairos-filters.json", Log = "KairosFilters.log", Backup = ".kairos-backup";

    /// <summary>The names a ReShade (ours or another) may have beside a game.</summary>
    static readonly string[] ProxyNames = ["dxgi.dll", "d3d9.dll", "d3d10.dll", "d3d11.dll", "d3d12.dll", "opengl32.dll", "dinput8.dll"];

    /// <summary>The other files Kairos may put beside a game (a list naming anything else is not trusted with it).</summary>
    static readonly string[] OwnNames = [Config, Preset, Path.Combine(Folder, Effect)];

    /// <summary>
    /// What is in kairos-filters.json: the files Kairos put (relative to the game's folder), those it moved aside, and
    /// the SHA-256 of the DLL it last wrote: a DLL that no longer has it is another mod's since, never written over or deleted.
    /// </summary>
    public sealed record Placed(List<string> Files, List<string> MovedAside)
    {
        public string? Wrote { get; set; }
    }

    /// <summary>The folder's state, and the files in the way when it is taken.</summary>
    public static (FolderState State, IReadOnlyList<string> InTheWay) Look(string exe, GameBinary binary)
    {
        string folder = Path.GetDirectoryName(exe)!;
        if (File.Exists(Path.Combine(folder, Manifest)))
            return (FolderState.On, []);
        var inTheWay = InTheWay(folder, binary);
        if (inTheWay.Count > 0)
            return (FolderState.Taken, inTheWay);
        return (Writable(folder) ? FolderState.Off : FolderState.Protected, []);
    }

    /// <summary>The file the filters need, when another program's, and any ReShade under another name (two would fight).</summary>
    static List<string> InTheWay(string folder, GameBinary binary) =>
        [.. ProxyNames.Where(name => File.Exists(Path.Combine(folder, name))
                                     && (name.Equals(binary.ProxyName, StringComparison.OrdinalIgnoreCase) || IsReShade(Path.Combine(folder, name))))];

    static bool IsReShade(string dll)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(dll);
            return (info.ProductName ?? "").Contains("ReShade", StringComparison.OrdinalIgnoreCase)
                   || (info.FileDescription ?? "").Contains("ReShade", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Whether a normal user may create files there: a file made and gone at once.</summary>
    public static bool Writable(string folder)
    {
        try
        {
            using var _ = new FileStream(Path.Combine(folder, ".kairos-write-check"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Puts the filters beside <paramref name="exe"/>, or brings them up to date (a missing file put back, an older copy
    /// of the DLL replaced). <paramref name="takeOver"/>: files in the way go aside (the user chose "Let Kairos manage
    /// it"); without it a taken folder is left alone and false comes back, as it does for a protected one. A held DLL
    /// (the game runs) is left as it is: the next start brings it up to date.
    /// </summary>
    /// <param name="assets">Kairos's folder holding KairosFilters64.dll, KairosFilters32.dll and Kairos.fx.</param>
    /// <param name="kairosExe">Kairos's program: our copy loads no effects once that file is gone (Kairos taken off).</param>
    public static bool Put(string exe, GameBinary binary, string assets, string kairosExe, FilterValues values, int toggleKey, bool takeOver)
    {
        string folder = Path.GetDirectoryName(exe)!;
        string manifestPath = Path.Combine(folder, Manifest);
        var placed = ReadManifest(manifestPath) ?? new Placed([], []);
        try
        {
            // The name chosen once stays (the program read again later must not swap it); a ReShade that was there says
            // how the game draws (its user or its installer chose that name knowingly)
            string? dll = placed.Files.FirstOrDefault(f => ProxyNames.Contains(f, StringComparer.OrdinalIgnoreCase));
            if (placed.Files.Count == 0)
            {
                var inTheWay = InTheWay(folder, binary);
                if (inTheWay.Count > 0 && !takeOver)
                    return false;
                dll = inTheWay.Where(name => IsReShade(Path.Combine(folder, name))).Select(Supported).FirstOrDefault(name => name != null);
                // Never over an older backup (the user's original, left when its name was taken since): left as taken
                if (inTheWay.Any(name => File.Exists(Path.Combine(folder, name + Backup))))
                    return false;
                // Listed before they move, so a failure halfway still brings them back
                placed.MovedAside.AddRange(inTheWay);
                WriteManifest(manifestPath, placed);
                foreach (string name in inTheWay)
                    File.Move(Path.Combine(folder, name), Path.Combine(folder, name + Backup));
            }
            dll ??= binary.ProxyName;
            // The list first, so a failure halfway leaves nothing Kairos cannot find again
            string effect = Path.Combine(Folder, Effect);
            foreach (string name in new[] { dll, Config, Preset, effect })
                if (!placed.Files.Contains(name, StringComparer.OrdinalIgnoreCase))
                    placed.Files.Add(name);
            WriteManifest(manifestPath, placed);

            // The DLL of the other API (the game changed, or Kairos read it differently before) goes
            foreach (string old in placed.Files.Where(f => ProxyNames.Contains(f, StringComparer.OrdinalIgnoreCase) && !f.Equals(dll, StringComparison.OrdinalIgnoreCase)).ToList())
                if (!Ours(Path.Combine(folder, old), placed) || TryDelete(Path.Combine(folder, old)))
                    placed.Files.Remove(old);

            string dllPath = Path.Combine(folder, dll);
            if (!Ours(dllPath, placed))
            {
                WriteManifest(manifestPath, placed);
                return false; // another mod took the DLL's name since (a ReShade, an upscaler, the game's update): theirs now
            }
            CopyIfChanged(Path.Combine(assets, binary.Is64 ? "KairosFilters64.dll" : "KairosFilters32.dll"), dllPath);
            placed.Wrote = Convert.ToHexString(Hash(dllPath));
            WriteManifest(manifestPath, placed); // at once: a failure below must not leave our DLL looking like another mod's
            Directory.CreateDirectory(Path.Combine(folder, Folder));
            CopyIfChanged(Path.Combine(assets, Effect), Path.Combine(folder, effect));
            WriteAtomic(Path.Combine(folder, Config), ConfigText(kairosExe, toggleKey));
            // The user's look is kept; the one with no effect (taken off while the game ran) is never theirs
            string preset = Path.Combine(folder, Preset);
            if (!File.Exists(preset) || File.ReadAllText(preset) == NoEffect)
                WriteAtomic(preset, values.PresetText());
            WriteManifest(manifestPath, placed);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The name our copy takes for another ReShade's: Direct3D 10-12 all go through dxgi.dll; dinput8 says nothing of the API.</summary>
    static string? Supported(string name) => name.ToLowerInvariant() switch
    {
        "d3d9.dll" => "d3d9.dll",
        "opengl32.dll" => "opengl32.dll",
        "dxgi.dll" or "d3d10.dll" or "d3d11.dll" or "d3d12.dll" => "dxgi.dll",
        _ => null,
    };

    /// <summary>
    /// The look written for the running game to read again (at once: it looks ten times a second), with Kairos.fx brought
    /// up to date first (Kairos updated while the game ran: a new look may use what only the newer effect has).
    /// </summary>
    public static void WriteLook(string exe, FilterValues values, string assets)
    {
        string folder = Path.GetDirectoryName(exe)!;
        if (!File.Exists(Path.Combine(folder, Manifest)))
            return;
        Directory.CreateDirectory(Path.Combine(folder, Folder));
        CopyIfChanged(Path.Combine(assets, Effect), Path.Combine(folder, Folder, Effect));
        WriteAtomic(Path.Combine(folder, Preset), values.PresetText());
    }

    /// <summary>Scroll Lock or the key the user chose, written into the settings the copy reads at the game's start.</summary>
    public static void WriteKey(string exe, string kairosExe, int toggleKey)
    {
        string folder = Path.GetDirectoryName(exe)!;
        if (File.Exists(Path.Combine(folder, Manifest)))
            WriteAtomic(Path.Combine(folder, Config), ConfigText(kairosExe, toggleKey));
    }

    /// <summary>
    /// The look with no effect in it. The running game reads the look again only when its write time changes, so a look
    /// deleted under it stays on its screen (the owner, 2026-11-25): this one, written instead, turns it off at once.
    /// </summary>
    internal const string NoEffect = "Techniques=\r\n";

    /// <summary>
    /// Takes everything Kairos put beside <paramref name="exe"/> away and puts back what it moved aside. False when the
    /// DLL is held (the game runs): the look is written with no effect, so the game's own picture shows at once, and it
    /// stays with the DLL and the list for the next try; the rest is gone.
    /// </summary>
    public static bool Remove(string exe)
    {
        string folder = Path.GetDirectoryName(exe)!;
        string manifestPath = Path.Combine(folder, Manifest);
        if (ReadManifest(manifestPath) is not { } placed)
            return true;
        foreach (string theirs in placed.Files.Where(f => ProxyNames.Contains(f, StringComparer.OrdinalIgnoreCase) && !Ours(Path.Combine(folder, f), placed)).ToList())
            placed.Files.Remove(theirs); // another mod's DLL under our name since: left where it is
        bool held = placed.Files.Any(f => ProxyNames.Contains(f, StringComparer.OrdinalIgnoreCase) && !TryDelete(Path.Combine(folder, f)));
        if (held && placed.Files.Contains(Preset, StringComparer.OrdinalIgnoreCase))
            WriteAtomic(Path.Combine(folder, Preset), NoEffect);
        bool all = !held;
        foreach (string name in placed.Files.Concat(Logs(folder)).ToList())
            if (held && name.Equals(Preset, StringComparison.OrdinalIgnoreCase))
                continue; // the running game reads it
            else if (TryDelete(Path.Combine(folder, name)))
                placed.Files.Remove(name);
            else
                all = false;
        try
        {
            string effects = Path.Combine(folder, Folder);
            if (Directory.Exists(effects) && !Directory.EnumerateFileSystemEntries(effects).Any())
                Directory.Delete(effects);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        if (!all)
        {
            WriteManifest(manifestPath, placed);
            return false;
        }
        foreach (string name in placed.MovedAside)
        {
            string aside = Path.Combine(folder, name + Backup);
            if (File.Exists(aside) && !File.Exists(Path.Combine(folder, name)))
                File.Move(aside, Path.Combine(folder, name));
        }
        File.Delete(manifestPath);
        return true;
    }

    /// <summary>The copy's log files (it numbers a new one when the last is held).</summary>
    static IEnumerable<string> Logs(string folder) =>
        Directory.EnumerateFiles(folder, Log + "*").Select(Path.GetFileName).OfType<string>();

    internal static string ConfigText(string kairosExe, int toggleKey) =>
        "[GENERAL]\r\nEffectSearchPaths=.\\" + Folder + "\r\nTextureSearchPaths=.\\" + Folder + "\r\nPresetPath=.\\" + Preset +
        // No compiled effects kept: ReShade's %TEMP%\ReShade is never cleaned (and shared with another ReShade); the cache
        // path one that exists, so that folder is not even made. Kairos.fx compiles at each game start instead (in the background).
        "\r\nPerformanceMode=0\r\nSkipLoadingDisabledEffects=0\r\nNoEffectCache=1\r\nIntermediateCachePath=.\\" + Folder +
        "\r\n\r\n[INPUT]\r\nKeyEffects=" + toggleKey +
        ",0,0,0\r\nKeyScreenshot=0,0,0,0\r\nKeyReload=0,0,0,0\r\nKeyNextPreset=0,0,0,0\r\nKeyPreviousPreset=0,0,0,0\r\n\r\n[KAIROS]\r\nApp=" + kairosExe + "\r\n";

    /// <summary>
    /// The list in the game's folder, with only the names Kairos writes: a list that names a file elsewhere (an absolute
    /// path, "..") never has it deleted or moved.
    /// </summary>
    static Placed? ReadManifest(string path)
    {
        try
        {
            if (!File.Exists(path) || JsonSerializer.Deserialize<Placed>(File.ReadAllText(path)) is not { Files: not null, MovedAside: not null } read)
                return null;
            bool Proxy(string name) => ProxyNames.Contains(name, StringComparer.OrdinalIgnoreCase);
            return new Placed([.. read.Files.Where(f => Proxy(f) || OwnNames.Contains(f, StringComparer.OrdinalIgnoreCase))],
                [.. read.MovedAside.Where(Proxy)]) { Wrote = read.Wrote };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The DLLs Kairos placed before its list kept the hash (beta 52 to 70): one build of each, unchanged until beta 86
    /// (the git history of Assets\GameFilters). Fixed for good: later builds are always in a list with its hash.
    /// </summary>
    static readonly string[] PlacedBeforeHashes =
    [
        "818CF3BC5EF000E2D32A1591B410ADFB4AA2EC8438FC03E27A42D3F0B795AFED", // KairosFilters64.dll
        "3022E7572136C2E8B1B12661FE1D0C33621D8E6B79B51EA95A79F89A286A85E6", // KairosFilters32.dll
    ];

    /// <summary>The DLL at <paramref name="path"/> is still the one Kairos wrote (or is not there).</summary>
    static bool Ours(string path, Placed placed)
    {
        if (!File.Exists(path))
            return true;
        string hash = Convert.ToHexString(Hash(path));
        return placed.Wrote is { } wrote ? hash == wrote : PlacedBeforeHashes.Contains(hash);
    }

    static void WriteManifest(string path, Placed placed) => WriteAtomic(path, JsonSerializer.Serialize(placed, new JsonSerializerOptions { WriteIndented = true }));

    /// <summary>
    /// A new file put in place whole, so the running game never reads half of it (tried again while it reads the old one);
    /// on the disk before the swap, so a power cut never leaves a list of zeros that loses track of what Kairos put there.
    /// </summary>
    static void WriteAtomic(string path, string text)
    {
        string temp = path + ".new";
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        using (var writer = new StreamWriter(file))
            writer.Write(text);
        HeldFile.Retry(() =>
        {
            File.Move(temp, path, overwrite: true);
            return true;
        });
    }

    static void CopyIfChanged(string from, string to)
    {
        if (File.Exists(to) && new FileInfo(to).Length == new FileInfo(from).Length && Hash(to).SequenceEqual(Hash(from)))
            return;
        try
        {
            File.Copy(from, to, overwrite: true);
        }
        catch (IOException e) when (HeldFile.IsHeld(e) && File.Exists(to))
        {
            // The game runs with the older copy loaded: it is replaced at the next start, when the game is closed
        }
    }

    static byte[] Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return SHA256.HashData(stream);
    }

    static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true; // its folder is gone (the user deleted kairos-filters): so is the file, never a try forever
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
