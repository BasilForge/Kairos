using System.Collections.Concurrent;
using System.Windows.Media;

namespace Kairos.Ui;

/// <summary>
/// The app's Phosphor icons (MIT, see THIRD-PARTY-NOTICES.md) as geometry in a 256 square, each parsed once and frozen.
/// The path data comes from tools/phosphor-icons.ps1 (PhosphorData.g.cs).
/// </summary>
internal static partial class Phosphor
{
    static readonly ConcurrentDictionary<string, Geometry> Regulars = new(), Backs = new();

    public static IEnumerable<string> Names => Data.Keys.Concat(Drawn.Keys);

    public static Geometry Regular(string name) => Regulars.GetOrAdd(name, n => Drawn.TryGetValue(n, out var draw) ? Widen(draw()) : Parse(Paths(n).Regular));

    /// <summary>The duotone icon's 20 % layer, or null when it has none (duotone then draws the regular icon alone; a drawn icon has none).</summary>
    public static Geometry? Back(string name) => Drawn.ContainsKey(name) || Paths(name).Back.Length == 0 ? null : Backs.GetOrAdd(name, n => Parse(Paths(n).Back));

    static (string Regular, string Back) Paths(string name) => Data.TryGetValue(name, out var paths) ? paths
        : throw new KeyNotFoundException($"No Phosphor icon \"{name}\": add it to Ui/Icons/phosphor-icons.txt and run tools/phosphor-icons.ps1");

    static Geometry Parse(string path)
    {
        // F1: SVG fills by the nonzero rule; WPF's path markup would fill even-odd.
        var geometry = Geometry.Parse("F1 " + path);
        geometry.Freeze();
        return geometry;
    }
}
