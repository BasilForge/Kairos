using System.Windows.Media;
using Kairos.Engine.Edit;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>Fonts for texts and captions in the languages other than Arabic: shipped, licensed, listed first, the default.</summary>
public static class LatinFontsTests
{
    static string Repo()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "THIRD-PARTY-NOTICES.md")))
                return dir.FullName;
        throw new InvalidOperationException("the repository was not found");
    }

    [Test]
    public static void The_latin_fonts_write_accents_and_cyrillic()
    {
        foreach (string file in new[] { "Montserrat-ExtraBold.ttf", "Oswald-Bold.ttf", "RussoOne-Regular.ttf" })
        {
            var face = new GlyphTypeface(new Uri(Path.Combine(AppContext.BaseDirectory, "fonts", file)));
            foreach (char c in "ñçäЖя")
                Assert.True(face.CharacterToGlyphMap.ContainsKey(c), $"{file} writes {c}");
        }
    }

    [Test]
    public static void The_font_list_starts_with_the_languages_own_fonts()
    {
        Assert.Equal("almarai", TextFonts.ForLanguage("ar")[1].Key, "Arabic: as it was");
        Assert.Equal("montserrat", TextFonts.ForLanguage("ru")[1].Key, "the others: the Latin fonts first");
        Assert.Equal("segoe", TextFonts.ForLanguage("de")[0].Key, "Segoe UI stays first");
        Assert.Equal(TextFonts.All.Count, TextFonts.ForLanguage("en").Count, "every font in every language");
    }

    [Test]
    public static void New_texts_start_in_the_languages_font()
    {
        foreach (var (language, font) in new[] { ("en", "montserrat"), ("ru", "montserrat"), ("ar", "segoe"), ("zh-Hans", "segoe") })
        {
            Kairos.App.Text.Language = language;
            var vm = new EditorViewModel(EditProject.For(@"C:\Clips\c.mp4", 10), false, EditorMode.Library, 16 / 9.0, 1);
            Assert.Equal(font, vm.TextFont, language);
        }
        Kairos.App.Text.Language = "en";
    }

    [Test]
    public static void Every_shipped_font_has_its_license()
    {
        string repo = Repo(), notices = File.ReadAllText(Path.Combine(repo, "THIRD-PARTY-NOTICES.md"));
        foreach (string font in Directory.GetFiles(Path.Combine(repo, "src", "Kairos", "Ui", "Assets", "Fonts"), "*.ttf"))
        {
            string name = Path.GetFileName(font), family = name.Split('-')[0];
            Assert.True(File.Exists(Path.Combine(repo, "licenses", family + "-OFL.txt")), $"{name}: licenses/{family}-OFL.txt");
            Assert.True(notices.Contains($"`{name}`", StringComparison.Ordinal), $"{name}: a row in the notices");
        }
    }
}
