using System.Text.RegularExpressions;
using Kairos.App;
using Kairos.Engine.Share;
using Kairos.Settings;

namespace Kairos.Tests;

/// <summary>The README in every language says what Kairos really does: its keys and Copy's sizes come from the code.</summary>
public static class ReadmeTests
{
    /// <summary>One README per app language: README.md for English, docs/README.&lt;code&gt;.md for the others.</summary>
    static List<(string Name, string Text)> Readmes()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Kairos.sln")))
            root = root.Parent;
        return [.. Text.Languages.Select(l => l.Code == "en" ? "README.md" : Path.Combine("docs", $"README.{l.Code}.md"))
            .Where(name => File.Exists(Path.Combine(root!.FullName, name)))
            .Select(name => (name, File.ReadAllText(Path.Combine(root!.FullName, name))))];
    }

    [Test]
    public static void Every_language_has_a_readme() =>
        Assert.Equal(Text.Languages.Count, Readmes().Count, "a README for each app language");

    [Test]
    public static void Every_readme_names_the_save_key_new_installs_get()
    {
        var keys = new HotkeySettings();
        string[] known = [.. keys.ByAction().Select(k => k.Key).Where(k => k.Length > 0)];
        foreach (var (name, text) in Readmes())
        {
            Assert.True(Regex.Matches(text, "`" + Regex.Escape(keys.Save) + "`").Count >= 2, $"{name}: the save key in the features and the download steps");
            foreach (Match m in Regex.Matches(text, @"`((?:Ctrl|Alt|Shift|Win)\+[^`]+)`"))
                Assert.True(known.Contains(m.Groups[1].Value), $"{name}: {m.Value} is not a key Kairos sets for new installs");
        }
    }

    [Test]
    public static void Every_readme_names_the_copy_sizes_kairos_offers()
    {
        int[] sizes = [.. SharePlanner.CopyTiers.Where(t => t.Mb > 0).Select(t => t.Mb)];
        var line = new Regex(string.Join(@"\D{1,12}", sizes.Select(s => $@"(?<!\d){s}(?!\d)")));
        foreach (var (name, text) in Readmes())
            Assert.True(line.IsMatch(text), $"{name}: Copy's sizes {string.Join(", ", sizes)}");
    }
}
