using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kairos.App;
using Kairos.Engine.Edit;
using Kairos.Engine.Share;
using Kairos.Ui.Edit;

namespace Kairos.Tests;

/// <summary>
/// Stickers: Kairos's own set (a folder of pictures and their names.json beside the program, absent until it is fetched), the
/// library's Stickers pane, and a sticker kept in an edit by its name. The tests make a small set of their own; what they
/// say of the shipped one is skipped, with a note, while it is not there.
/// </summary>
public static class StickerTests
{
    static readonly string Clip = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Share", "clip-h264.mp4");
    static readonly string[] Codes = ["en", "ar", "de", "es", "fr", "pt-BR", "ru", "zh-Hans", "it"];
    static readonly string[] Groups = ["faces", "hands", "nature", "food", "things", "symbols"];

    /// <summary>Three stickers with a picture, one without, and one whose name is a path out of the folder.</summary>
    const string Names = """
        [
          {"name":"smile","group":"faces","words":{"en":"Smile, happy","ar":"ابتسامة, سعيد","de":"Lächeln, froh","es":"Sonrisa, feliz","fr":"Sourire, content","pt-BR":"Sorriso, feliz","ru":"Улыбка, радость","zh-Hans":"微笑, 开心"}},
          {"name":"cat","group":"nature","words":{"en":"Cat, kitten","ar":"قطة, هرة","de":"Katze, Kätzchen","es":"Gato, gatito","fr":"Chat, chaton","pt-BR":"Gato, gatinho","ru":"Кошка, котёнок","zh-Hans":"猫, 小猫"}},
          {"name":"heart","group":"symbols","words":{"en":"Heart, love","ar":"قلب, حب","de":"Herz, Liebe","es":"Corazón, amor","fr":"Cœur, amour","pt-BR":"Coração, amor","ru":"Сердце, любовь","zh-Hans":"心, 爱"}},
          {"name":"ghost","group":"faces","words":{"en":"Ghost"}},
          {"name":"..\\outside","group":"faces","words":{"en":"Outside"}}
        ]
        """;

    static void Png(string path, int w, int h, Color colour)
    {
        var pixels = new byte[w * h * 4];
        for (int i = 0; i < pixels.Length; i += 4)
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (colour.B, colour.G, colour.R, 255);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4)));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    /// <summary>
    /// Runs with Kairos's stickers read from a folder made here (three pictures drawn in code and their names.json; or nothing
    /// in it), then gives the shipped folder back.
    /// </summary>
    static void WithSet(Action<string> test, bool empty = false)
    {
        string root = Path.Combine(Path.GetTempPath(), "kairos-sticker-tests", Guid.NewGuid().ToString("N")), set = Path.Combine(root, "set");
        Directory.CreateDirectory(set);
        if (!empty)
        {
            foreach (var (name, colour) in new[] { ("smile", Colors.Yellow), ("cat", Colors.Orange), ("heart", Colors.Red) })
                Png(Path.Combine(set, name + ".png"), 160, 160, colour);
            Png(Path.Combine(root, "outside.png"), 160, 160, Colors.Blue);
            File.WriteAllText(Path.Combine(set, "names.json"), Names);
        }
        string shipped = Stickers.Folder;
        Stickers.Folder = set;
        try
        {
            test(set);
        }
        finally
        {
            Stickers.Folder = shipped;
            ImageCache.Clear();
            Directory.Delete(root, true);
        }
    }

    /// <summary>The list the fetch script reads: a line a sticker, <c>code|name|group|</c> then its words in the nine languages.</summary>
    static List<string[]> List() =>
        [.. File.ReadAllLines(EditorLayoutTests.SourceFile("..", "..", "tools", "sticker-list.txt")).Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split('|'))];

    static LibraryPane Pane(EditorViewModel vm)
    {
        var pane = LibraryPanes.For(vm, LibraryTab.Stickers);
        EditorUiTests.Shot(pane, 400, 700);
        return pane;
    }

    static string Tiles(LibraryPane pane) => string.Join(",", pane.Tiles.Select(AutomationProperties.GetName));

    [Test]
    public static void Every_sticker_has_its_picture_and_its_words() => TestKit.OnSta(() =>
    {
        WithSet(set =>
        {
            Assert.Equal("smile,cat,heart", string.Join(",", Stickers.All.Select(s => s.Name)), "the three that have a picture, in the file's order; a name that is a path is no sticker");
            foreach (var sticker in Stickers.All)
            {
                string file = Stickers.File(sticker.Name);
                Assert.Equal("kairos:sticker/" + sticker.Name, file, "what an edit keeps");
                Assert.Equal(Path.Combine(set, sticker.Name + ".png"), Stickers.Resolve(file), $"{sticker.Name}: its name in an edit leads to its picture");
                Assert.Equal(new Size(160, 160), ImageCache.PixelSize(file) ?? default, $"{sticker.Name}: the picture reads by that name");
                Assert.Equal(sticker, Stickers.Of(file), $"{sticker.Name}: found by what an edit keeps");
                foreach (string code in Codes)
                    Assert.True(sticker.NameIn(code) is { Length: > 0 } name && !name.Contains(',') && sticker.WordsIn(code).StartsWith(name, StringComparison.Ordinal),
                        $"{sticker.Name}: its first word in {code} is its name");
            }
            var cat = Stickers.All[1];
            Assert.True(cat is { Group: "nature" } && cat.NameIn("en") == "Cat" && cat.NameIn("ar") == "قطة" && cat.NameIn("zh-Hans") == "猫", $"the cat's group and names: {cat.Group}, {cat.NameIn("en")}");
            Assert.Equal("Cat", cat.NameIn("xx"), "a language it has no words in: the English ones");
            foreach (string other in new[] { @"kairos:sticker/..\..\secret", "kairos:sticker/ghost", @"kairos:sticker/..\outside", "kairos:sticker/", "kairos:sticker/CAT", @"C:\Pictures\logo.png" })
            {
                Assert.Equal(other, Stickers.Resolve(other), "only a sticker's own name becomes a path");
                Assert.True(Stickers.Of(other) == null, other + " is no sticker");
            }
            Assert.True(ImageCache.PixelSize(@"kairos:sticker/..\outside") == null, "and a name that is not one opens no file");
        });
        WithSet(set =>
        {
            Assert.Equal(0, Stickers.All.Count, "nothing in the folder: no stickers");
            File.WriteAllText(Path.Combine(set, "names.json"), "{ not a list");
            Stickers.Folder = set;
            Assert.Equal(0, Stickers.All.Count, "a names.json that cannot be read: no stickers");
            Stickers.Folder = Path.Combine(set, "not-there");
            Assert.Equal(0, Stickers.All.Count, "no folder at all: no stickers");
        }, empty: true);

        // The list the fetch script reads: what the shipped names.json will say.
        var list = List();
        Assert.True(list.Count is >= 180 and <= 220, $"about two hundred chosen: {list.Count}");
        foreach (var line in list)
        {
            string name = line.Length > 1 ? line[1] : string.Join("|", line);
            Assert.Equal(12, line.Length, $"{name}: code, name, group and the words in nine languages");
            Assert.True(line[0].Length is 4 or 5 && line[0].All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'), $"{name}: one code point in small hex ({line[0]})");
            Assert.True(name.Length > 0 && name.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-'), $"{name}: small letters, digits and dashes only");
            Assert.True(Groups.Contains(line[2]), $"{name}: its group is one of the six ({line[2]})");
            for (int i = 0; i < Codes.Length; i++)
                Assert.True(line[3 + i].Split(',')[0].Trim() is { Length: > 0 and <= 24 }, $"{name}: a short name in {Codes[i]} ({line[3 + i]})");
        }
        Assert.True(list.Select(l => l[1]).Distinct().Count() == list.Count && list.Select(l => l[0]).Distinct().Count() == list.Count, "no name and no picture twice");
        foreach (string code in Codes)
            LanguageTests.WithLanguage(code, () =>
            {
                var words = Groups.Select(g => Text.Get("editor.sticker." + g)).ToList();
                Assert.True(words.All(w => w.Length is > 0 and <= 12 && !w.StartsWith("editor.", StringComparison.Ordinal)) && words.Distinct().Count() == 6,
                    code + ": six short group names, each its own: " + string.Join(" | ", words));
            });

        // The shipped set, once it is fetched: the list's stickers, each with its picture and its words.
        Assert.Equal(string.Join(",", list.Select(l => l[1])), string.Join(",", Stickers.All.Select(s => s.Name)), "the shipped set is the list's");
        foreach (var (sticker, line) in Stickers.All.Zip(list))
        {
            Assert.True(ImageCache.PixelSize(Stickers.File(sticker.Name)) is { } px && Math.Max(px.Width, px.Height) == 160, $"{sticker.Name}: a picture 160 px at its longer side");
            Assert.Equal(line[2], sticker.Group, $"{sticker.Name}: its group");
            for (int i = 0; i < Codes.Length; i++)
                Assert.Equal(line[3 + i], sticker.WordsIn(Codes[i]), $"{sticker.Name}: its words in {Codes[i]}");
        }
        ImageCache.Clear();
    });

    [Test]
    public static void Search_finds_a_sticker_by_a_word_in_the_users_language() => TestKit.OnSta(() =>
    {
        SectionStackTests.Theme();
        string Found(string words, string code) => string.Join(",", Stickers.Find(words, code).Select(s => s.Name));
        WithSet(_ =>
        {
            Assert.Equal("cat", Found("kitten", "en"), "by a word that is not its name");
            Assert.Equal("cat", Found("  KATZ ", "de"), "by a part of a word, in any case, spaces around it aside");
            Assert.Equal("cat", Found("هرة", "ar"), "in Arabic");
            Assert.Equal("heart", Found("爱", "zh-Hans"), "in Chinese");
            Assert.Equal("heart", Found("любовь", "ru"), "in Russian");
            Assert.Equal("", Found("kitten", "de"), "in the user's language only");
            Assert.Equal("smile,cat,heart", Found("", "fr"), "nothing typed: every sticker");
            Assert.Equal("cat", Found("kitten", "xx"), "a language Kairos has no words in: the English ones");

            // The pane's own field finds the same.
            foreach (var (code, typed) in new[] { ("en", "love"), ("ar", "حب"), ("de", "kätz") })
                LanguageTests.WithLanguage(code, () =>
                {
                    var pane = Pane(Video());
                    var box = SectionStackTests.Under<TextBox>(pane).Single();
                    box.Text = typed;
                    Assert.Equal(string.Join(",", Stickers.Find(typed, code).Select(s => s.NameIn(code))), Tiles(pane), $"{code}: '{typed}' in the pane's field");
                    Assert.Equal(1, pane.Tiles.Count, $"{code}: one sticker has that word");
                    var none = SectionStackTests.Under<TextBlock>(pane).Single(t => t.Text == Text.Get("editor.lib.none"));
                    Assert.True(none.Visibility == Visibility.Collapsed, $"{code}: nothing said while a sticker is found");
                    box.Text = "zzzz";
                    Assert.True(pane.Tiles.Count == 0 && none.Visibility == Visibility.Visible, $"{code}: a word no sticker has, and it says so");
                });
        });

        Assert.True(Found("fire", "en").Split(',').Contains("fire"), "the shipped set: fire by its English name");
        foreach (string code in Codes)
            foreach (var sticker in Stickers.All)
                Assert.True(Stickers.Find(sticker.NameIn(code), code).Contains(sticker), $"{code}: {sticker.Name} is found by its name");
    });

    [Test]
    public static void A_sticker_tile_puts_it_on_the_picture_at_the_playhead() => TestKit.OnSta(() => LanguageTests.WithLanguage("en", () =>
    {
        SectionStackTests.Theme();
        WithSet(_ =>
        {
            var vm = Video();
            var open = vm.LibraryTab;
            try
            {
                vm.LibraryTab = LibraryTab.Media;
                var pane = Pane(vm);
                Assert.Equal("This PC,Smile,Cat,Heart", Tiles(pane), "From this PC first, then a tile a sticker");
                Assert.Equal(string.Join(",", new[] { "editor.lib.all", "editor.sticker.faces", "editor.sticker.nature", "editor.sticker.symbols" }.Select(Text.Get)),
                    string.Join(",", SectionStackTests.Under<RadioButton>(pane).Select(c => c.Content)), "All, then the set's groups in its order");
                Assert.True(pane.Tiles.All(t => t.Background is not ImageBrush), "no picture is read while another tab is open");
                vm.LibraryTab = LibraryTab.Stickers;
                Assert.Equal("This PC,Smile,Cat,Heart", Tiles(pane), "the same tiles once it opens");
                Assert.True(pane.Tiles.Skip(1).All(t => t.Background is ImageBrush) && pane.Tiles[0].Background is not ImageBrush, "each sticker's tile shows its picture then");
                SectionStackTests.Under<RadioButton>(pane).ElementAt(2).IsChecked = true;
                Assert.Equal("This PC,Cat", Tiles(pane), "a group's chip: its stickers, and From this PC still");

                vm.PlayheadOutput = 4;
                var tile = pane.Tiles.Single(t => AutomationProperties.GetName(t) == "Cat");
                tile.Command.Execute(tile.CommandParameter);
                var cat = (ImageItem)vm.Project.Items.Single();
                Assert.True(cat is { File: "kairos:sticker/cat", Start: 4 }, $"the cat by its name, from the playhead: {cat}");
                Assert.Near(0.15, cat.Box.Width, 1e-9, "15 % of the frame wide");
                Assert.Near(0.15 * 16 / 9.0, cat.Box.Height, 1e-9, "in its own square shape");
                Assert.True(Math.Abs(cat.Box.X + cat.Box.Width / 2 - 0.5) < 1e-9 && Math.Abs(cat.Box.Y + cat.Box.Height / 2 - 0.5) < 1e-9, "in the middle of the picture");
                Assert.True(vm.SelectedItem == cat && vm.IsImagePage, "chosen, ready to move: a picture's page");
                Assert.Equal(TrackFamily.Over, vm.Rows.Single(r => r.Items.Contains(cat.Id)).Family, "on a track over the video");
                Assert.Equal("Cat", Layers.NameOf(cat), "its bar and its page by the sticker's name");
                LanguageTests.WithLanguage("ar", () => Assert.Equal("قطة", Layers.NameOf(cat), "in the user's language"));

                tile = pane.Tiles.Single(t => AutomationProperties.GetName(t) == "Cat");
                tile.Command.Execute(tile.CommandParameter);
                Assert.Equal(2, vm.Project.Items.Count, "pressed again: another one");
                vm.UndoCommand.Execute(null);
                Assert.Equal(cat.Id, vm.Project.Items.Single().Id, "one press, one step to undo");
            }
            finally
            {
                vm.LibraryTab = open;
            }
        });
    }));

    [Test]
    public static void A_sticker_draws_and_exports_from_its_name()
    {
        TestFfmpeg.Load();
        TestKit.OnSta(() => WithSet(set =>
        {
            var info = ClipTranscoder.Probe(Clip);
            var heart = new ImageItem(Guid.NewGuid(), 0, info.Duration, Stickers.File("heart"), new Rect(0.02, 0.05, 0.2, 0.3));
            var p = EditProject.For(Clip, info.Duration).With(heart);

            // The preview's drawing of it.
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
                ItemRenderer.Draw(dc, heart, new Size(320, 180));
            var shown = new RenderTargetBitmap(320, 180, 96, 96, PixelFormats.Pbgra32);
            shown.Render(visual);
            byte[] px = EditorUiTests.Pixels(shown);
            int at = ((int)(0.2 * 180) * 320 + (int)(0.12 * 320)) * 4;
            Assert.True(px[at + 2] > 200 && px[at + 1] < 60 && px[at] < 60 && px[at + 3] == 255, $"the preview draws the red sticker in its box: {px[at + 2]},{px[at + 1]},{px[at]}");
            Assert.Equal((byte)0, px[(170 * 320 + 300) * 4 + 3], "and nothing outside it");

            // The saved clip: the same picture, laid by FFmpeg.
            var png = ItemRenderer.RenderPng(heart, info.Width, info.Height, set);
            string saved = EditExportTests.Export(Clip, p, Path.Combine(set, "heart.mp4"), new Dictionary<Guid, Overlay> { [heart.Id] = png }).Path;
            using (var grabber = new FrameGrabber(saved))
            {
                var f = grabber.Grab(1, 320, exact: true)!;
                int i = ((int)(0.2 * f.Height) * f.Width + (int)(0.12 * f.Width)) * 4;
                Assert.True(f.Bgra[i + 2] > 200 && f.Bgra[i + 1] < 60 && f.Bgra[i] < 60, $"the saved clip has it there too: {f.Bgra[i + 2]},{f.Bgra[i + 1]},{f.Bgra[i]}");
            }

            // A draft keeps the name: the program's folder may be another one next time.
            string draft = JsonSerializer.Serialize(p, EditDraft.Options);
            Assert.True(draft.Contains("kairos:sticker/heart", StringComparison.Ordinal) && !draft.Contains(".png", StringComparison.OrdinalIgnoreCase)
                && !draft.Contains("kairos-sticker-tests", StringComparison.OrdinalIgnoreCase), "the draft holds kairos:sticker/heart, not a path");
            var back = (ImageItem)JsonSerializer.Deserialize<EditProject>(draft, EditDraft.Options)!.Items.Single();
            Assert.Equal("kairos:sticker/heart", back.File, "and comes back so");

            // A name a draft made up is no picture: nothing is added, nothing opened.
            var vm = Video();
            vm.AddImages([@"kairos:sticker/..\outside", "kairos:sticker/ghost"]);
            Assert.Equal(0, vm.Project.Items.Count, "a name that is not a sticker's adds nothing");
        }));
    }

    [Test]
    public static void From_this_pc_takes_images_and_gifs() => TestKit.OnSta(() =>
    {
        SectionStackTests.Theme();
        // As Kairos ships until its set is fetched: no stickers of its own.
        WithSet(set =>
        {
            foreach (string code in new[] { "en", "ar" })
                LanguageTests.WithLanguage(code, () =>
                {
                    var vm = Video();
                    var pane = Pane(vm);
                    var pick = pane.Tiles.Single();
                    Assert.True(AutomationProperties.GetName(pick) == Text.Get("picker.thisPc") && pick.Command == vm.PickCommand && Equals(pick.CommandParameter, PickKind.Image),
                        $"{code}: one tile, From this PC, opens the picker for a picture");
                    Assert.True(!SectionStackTests.Under<RadioButton>(pane).Any() && !SectionStackTests.Under<TextBox>(pane).Any(), $"{code}: no chips and no search over one tile");
                    Assert.Equal(string.Join("|", Text.Get("editor.lib.stickers"), Text.Get("editor.lib.stickers.hint"), Text.Get("picker.thisPc")),
                        string.Join("|", SectionStackTests.Under<TextBlock>(pane).Where(t => t.Visibility == Visibility.Visible).Select(t => t.Text).Where(t => t.Length > 0)),
                        $"{code}: its title, its line and the tile's name are all it says");
                });

            Assert.True(PickerRules.Offers("a.png", PickKind.Image) && PickerRules.Offers("b.JPG", PickKind.Image) && PickerRules.Offers("c.gif", PickKind.Image)
                && !PickerRules.Offers("d.mp4", PickKind.Image), "the picker offers pictures and GIFs there");
            string logo = Path.Combine(set, "logo.png"), spin = Path.Combine(set, "spin.gif");
            Png(logo, 200, 100, Colors.Red);
            var gif = new GifBitmapEncoder();
            foreach (var colour in new[] { Colors.Red, Colors.Blue })
            {
                var pixels = new byte[40 * 40 * 4];
                for (int i = 0; i < pixels.Length; i += 4)
                    (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (colour.B, colour.G, colour.R, 255);
                gif.Frames.Add(BitmapFrame.Create(BitmapSource.Create(40, 40, 96, 96, PixelFormats.Bgra32, null, pixels, 160)));
            }
            using (var file = File.Create(spin))
                gif.Save(file);

            var model = Video();
            model.PlayheadOutput = 4;
            model.AddImages([logo, spin]); // what the picker hands the editor
            var added = model.Project.Items.OfType<ImageItem>().ToList();
            Assert.True(added.Count == 2 && added[0].File == logo && added[1].File == spin && added.All(i => i.Start == 4), "both are on the picture from the playhead, kept by their paths");
            Assert.Near(0.3, added[0].Box.Width, 1e-9, "a picture of the user's at 30 % of the frame, as before");
            Assert.True(!ImageCache.IsAnimated(logo) && ImageCache.IsAnimated(spin), "the GIF moves, the picture does not");
        }, empty: true);
    });
}
