using Microsoft.Win32;

namespace Kairos.Engine;

/// <summary>
/// The games Windows itself recognised on this PC (what Game Bar and Game Mode go by): each child of
/// HKCU\System\GameConfigStore\Children with a MatchedExeFullPath names a game's program file. Only that exact file
/// counts: the children that name a folder alone ("Thunder", "GRID": Windows' built-in list) would make a game of any
/// app in a folder of that name. Read again at most once a minute (a game played for the first time since).
/// </summary>
public static class WindowsGames
{
    static readonly object Gate = new();
    static HashSet<string> _known = new(StringComparer.OrdinalIgnoreCase);
    static long _readAt = long.MinValue;
    static Func<IEnumerable<string>> _read = FromRegistry;

    /// <summary>Tests: the program files Windows lists.</summary>
    internal static Func<IEnumerable<string>> Read
    {
        get => _read;
        set
        {
            lock (Gate)
                (_read, _readAt) = (value, long.MinValue);
        }
    }

    /// <summary>Windows lists <paramref name="exePath"/> as a game. A registry that cannot be read knows none.</summary>
    public static bool Knows(string exePath)
    {
        lock (Gate)
        {
            long now = Environment.TickCount64;
            if (_readAt == long.MinValue || now - _readAt >= 60_000)
            {
                _readAt = now;
                try
                {
                    _known = new HashSet<string>(_read(), StringComparer.OrdinalIgnoreCase);
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    _known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }
            }
            return _known.Contains(exePath);
        }
    }

    static IEnumerable<string> FromRegistry()
    {
        using var children = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children");
        if (children == null)
            return [];
        var found = new List<string>();
        foreach (string name in children.GetSubKeyNames())
        {
            using var child = children.OpenSubKey(name);
            if (child?.GetValue("MatchedExeFullPath") is string path && path.Length > 0)
                found.Add(path);
        }
        return found;
    }
}
