using System.Text.RegularExpressions;

namespace Kairos.Tests;

/// <summary>
/// No colour in the UI quietly assumes a dark app: every literal colour (a hex, White, Black, FromRgb, FromArgb) either is a
/// theme key or sits in the list below with its reason (on video, the picker's own marks, a picture's content, dev output...).
/// </summary>
public static class ThemeLeftoverTests
{
    /// <summary>A file, a snippet of the line (empty: every line of the file) and why that colour stays a literal.</summary>
    sealed record Allowed(string File, string Snippet, string Reason, int Lines = 1);

    const string OnVideo = "on video";
    const string Picker = "picker marks";
    const string Picture = "picture content";
    const string Mask = "opacity mask: only its alpha counts";
    const string Conversion = "converts a stored colour, paints nothing";
    const string Bar = "on a timeline bar: bars mix into Hero, dark in every theme";
    const string Kind = "kind palette: fixed in every theme, mixed into the dark Hero";

    static readonly Allowed[] List =
    [
        // XAML
        // Whole-file entries (empty snippet) only where the whole file is one kind of thing; a file that mixes theme UI with
        // on-video bits has one entry per snippet, so a new dark literal there fails.
        new("Edit/ColourPicker.xaml", "", "picker marks: the whole file is the colour picker's field, hue strip and marks"),
        new("Edit/ColourRow.xaml", "GradientStop Color=\"#", Picker + ": the spectrum swatch", 5),
        new("Edit/EditorSections.xaml", "#E0141010", OnVideo + ": the Box and Pill samples on SampleStage, an on-video area", 2),
        new("Edit/EditorSections.xaml", "Color=\"Black\" ShadowDepth", OnVideo + ": the Shadow sample on SampleStage"),
        new("Edit/EditorSections.xaml", "Foreground=\"Black\"", OnVideo + ": the Outline sample on SampleStage, four offset copies", 4),
        new("Edit/EditorSections.xaml", "Color=\"White\" ShadowDepth", OnVideo + ": the Glow sample on SampleStage"),
        new("Edit/EditorSections.xaml", "#FFD5E0", OnVideo + ": the Neon sample on SampleStage"),
        new("Edit/EditorSections.xaml", "Color=\"#F48BA4\"", OnVideo + ": the Neon sample's glow on SampleStage"),
        new("Edit/VideoViewer.xaml", "Fill=\"Black\"", OnVideo + ": the viewer's backdrop dim"),
        new("Edit/VideoViewer.xaml", "Background=\"Black\"", OnVideo + ": the viewer's picture"),
        new("Edit/VideoViewer.xaml", "#99000000", OnVideo + ": the viewer's play mark"),
        new("Edit/VideoViewer.xaml", "Foreground=\"White\"", OnVideo + ": the viewer's play icon"),
        new("MainWindow.xaml", "TargetName=\"Glyph\"", "the close button's white glyph on Windows' red"),
        new("MainWindow.xaml", "#E81123", "Windows' close red"),
        new("MainWindow.xaml", "#B5101C", "Windows' close red, pressed"),
        new("MainWindow.xaml", "ShadowDepth=\"6\"", "a black shadow reads on any page"),
        new("Pages/ClipsPage.xaml", "BorderBrush=\"#66FFFFFF\"", OnVideo + ": a button on a clip's thumbnail"),
        new("Pages/ClipsPage.xaml", "Property=\"BorderBrush\" Value=\"White\"", OnVideo + ": its focus ring, on the thumbnail"),
        new("Pages/ClipsPage.xaml", "Kind=\"pencil-simple\"", OnVideo + ": an icon on the thumbnail"),
        new("Pages/ClipsPage.xaml", "Kind=\"share-fat\"", OnVideo + ": an icon on the thumbnail"),
        new("Pages/ClipsPage.xaml", "Color=\"Black\" Offset=\"1\"", Mask),
        new("Pages/ClipsPage.xaml", "PreparePercent", OnVideo + ": inside the ring's on-video area"),
        new("Pages/LooksPage.xaml", "#99000000", OnVideo + ": chips over the before and after picture", 3),
        new("Pages/LooksPage.xaml", "Foreground=\"White\"", OnVideo + ": the words and icon of those chips", 3),
        new("Pages/LooksPage.xaml", "#1686F5", Picture + ": the ribbons of the Steam achievements badge"),
        new("Pages/LooksPage.xaml", "#4DB8FF", Picture + ": the badge's light blue"),
        new("Pages/LooksPage.xaml", "#137CF0", Picture + ": the badge's deep blue"),
        new("Pages/StatusPage.xaml", "Color=\"Black\" Offset=\"0.62\"", Mask),
        new("Pages/StatusPage.xaml", "#0D000000", Mask),
        new("ShareOverlay.xaml", "#B4000000", OnVideo + ": the preview's side bars", 4),
        new("ShareOverlay.xaml", "ClipToBounds=\"True\" Background=\"Black\"", OnVideo + ": the preview's picture"),
        new("ShareOverlay.xaml", "Text=\"9:16\"", OnVideo + ": the preview's label", 2),
        new("ShareOverlay.xaml", "#B0141010", OnVideo + ": a button on the preview"),
        new("ShareOverlay.xaml", "viewer.edit", OnVideo + ": a button on the preview"),
        new("ShareOverlay.xaml", "Kind=\"pencil-simple\"", OnVideo + ": a button on the preview"),
        new("ShareOverlay.xaml", "Width=\"60\" Height=\"60\"", OnVideo + ": the preview's play mark"),
        new("ShareOverlay.xaml", "Data=\"M 0,0 L 18,11", OnVideo + ": the preview's play mark"),
        new("ShareOverlay.xaml", "#A6000000", OnVideo + ": the preview's volume pill"),
        new("ShareOverlay.xaml", "<l:PhIcon Width=\"20\" Foreground=\"White\">", OnVideo + ": the preview's volume pill"),
        new("ShareOverlay.xaml", "Property=\"Foreground\" Value=\"White\"", "the check on the Success disc, which reads white in every theme"),
        new("ShareOverlay.xaml", "#5865F2", "Discord's own brand colour"),
        new("ShareOverlay.xaml", "BlurRadius=\"18\"", "a black shadow reads on any page"),
        new("PhoneCard.xaml", "Background=\"White\" CornerRadius=\"10\"", "the phone code's QR needs black on white to scan"),
        new("ThemeSquare.xaml", "GradientStop Color=\"#", Picker + ": every colour on the square while none is picked", 5),
        new("ThemeSquare.xaml", "Background=\"White\"", "the plus's white disc on every colour"),
        new("ThemeSquare.xaml", "Foreground=\"Black\"", "the plus on its white disc"),
        new("ThemeSquare.xaml", "Foreground=\"White\"", "the pencil on its dark disc, over any picked colour", 2),
        new("TrimBar.xaml", "Value=\"White\"", OnVideo + ": a handle's focus outline on the strip of frames"),
        new("TrimBar.xaml", "Fill=\"White\"", OnVideo + ": the playhead on the strip of frames"),
        new("TrimBar.xaml", "Color=\"Black\"", OnVideo + ": the playhead's shadow"),
        new("Theme.xaml", "Background=\"#99000000\" BorderBrush=\"#CCFFFFFF\"", OnVideo + ": a check on a clip's thumbnail"),
        new("Theme.xaml", "Property=\"BorderBrush\" Value=\"White\"", OnVideo + ": the clip check's hover ring on the thumbnail, never a theme's focus ring"),
        new("Theme.xaml", "CornerRadius=\"6\" Background=\"Black\"", Mask),
        new("Theme.xaml", "CornerRadius=\"5\" Background=\"Black\"", Mask),

        // Code
        new("CompareImage.cs", "", OnVideo + ": the whole file draws one before and after picture, its divider and knob"),
        new("Edit/ColourRow.xaml.cs", "PropertyMetadata(Brushes.White)", Picker + ": the swatch before a colour is set"),
        new("Edit/EditCanvas.cs", "BlurEdge", OnVideo + ": the blur's edge over the picture"),
        new("Edit/EditCanvas.cs", "Brush Dim", OnVideo + ": the dim outside the crop"),
        new("Edit/EditCanvas.cs", "_handleFill = Brushes.White", OnVideo + ": handles on the picture"),
        new("Edit/EditCanvas.cs", "Color.FromArgb(0xB8", Picture + ": the text box's backing, burned into the video"),
        new("Edit/EditCanvas.cs", "CaretBrush", OnVideo + ": the caret on the picture"),
        new("Edit/EditorView.xaml.cs", "KindTile.Background", "a kind's own colour at 34%, readable on any page"),
        new("Edit/EditTimeline.cs", "argb >> 24", Conversion),
        new("Edit/EditTimeline.cs", "Color.FromArgb(0x26, accent", "the theme's accent at an alpha"),
        new("Edit/EditTimeline.cs", "Color.FromArgb(0x70, bg", "the theme's Bg at an alpha"),
        new("Edit/EditTimeline.cs", "Brushes.Black, _chosen", OnVideo + ": a transition's slot between the picture parts"),
        new("Edit/EditTimeline.cs", "Wave =", Bar),
        new("Edit/EditTimeline.cs", "BadgeFill", Bar),
        new("Edit/EditTimeline.cs", "Brushes.White", Bar, 5),
        new("Edit/EditTimeline.cs", "0xF4, 0x8B, 0xA4", Kind),
        new("Edit/EditTimeline.cs", "0x6F, 0xD3, 0xC1", Kind),
        new("Edit/EditTimeline.cs", "VideoColour =", Kind),
        new("Edit/EditTimeline.cs", "VioletColour =", Kind),
        new("Edit/EditTimeline.cs", "Color.FromArgb(0x8C, k.R", Kind),
        new("Edit/EditTimeline.cs", "Color.FromRgb(Mix(hero.R", Kind),
        new("Edit/EditTimeline.Fades.cs", "FadeShade", Bar),
        new("Edit/EditTimeline.Fades.cs", "FadeEdge", Bar),
        new("Edit/EditTimeline.Fades.cs", "Brushes.White", Bar),
        new("Edit/EditTimeline.Keys.cs", "Brushes.White", Bar, 2),
        new("Edit/ItemRenderer.cs", "", Picture + ": the whole file draws items (text, effects, drawings) onto the video frame"),
        new("Edit/LibraryPanes.cs", "?? Brushes.Black", "only if the page has no Bg yet"),
        new("Edit/ScreenDropper.cs", "", "picker marks: the whole file is the eyedropper's loupe, on whatever the screen shows"),
        new("Edit/VideoViewer.xaml.cs", "Brushes.Black", OnVideo + ": the full-screen player's black"),
        new("FullScreenMotion.cs", "Brushes.Black", OnVideo + ": the black behind the full-screen player", 2),
        new("Icons/Phosphor.Drawn.cs", "Brushes.Black", "a pen only measures an icon's outline, never painted"),
        new("LevelBar.cs", "GradientStop", "the meter's own signal colours: green, amber, red", 4),
        new("LevelBar.cs", "_marker = Brushes.White", "a placeholder ReadTheme replaces before the first draw"),
        new("RefreshDriver.cs", "Brushes.Black", "a 1 px nearly clear pixel that keeps the window drawing"),
        new("RoundCorners.cs", "Brushes.Black", Mask),
        new("SettingsApp.Render.cs", "", "dev output: the whole file is the render harness, never shown to a user"),
        new("ThemeAccent.cs", "argb >> 24", Conversion),
        new("ThemeAccent.cs", "rgb >> 16", Conversion),
        new("ThemeCursors.cs", "", "cursor artwork: the whole file draws cursors, with their own dark edge and white fill"),
    ];

    static readonly Regex Xaml = new(
        "\\b(?:Fill|Foreground|Background|BorderBrush|Color|Stroke)=\"(?:#[0-9A-Fa-f]{3,8}|White|Black)\""
        + "|Property=\"(?:Fill|Foreground|Background|BorderBrush|Stroke)\"\\s+Value=\"(?:#[0-9A-Fa-f]{3,8}|White|Black)\"");

    static readonly Regex Code = new(@"\b(?:FromRgb|FromArgb)\(|\bBrushes\.(?:White|Black)\b");

    static string Ui()
    {
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo != null && !Directory.Exists(Path.Combine(repo.FullName, "src", "Kairos")))
            repo = repo.Parent;
        Assert.True(repo != null, "the repository");
        return Path.Combine(repo!.FullName, "src", "Kairos", "Ui");
    }

    /// <summary>Every line of the UI's sources that holds a literal colour, as (file under Ui, the line's text).</summary>
    static List<(string File, string Line)> Hits()
    {
        string ui = Ui();
        var hits = new List<(string, string)>();
        foreach (string path in Directory.EnumerateFiles(ui, "*.*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(ui, path).Replace('\\', '/');
            if (rel.StartsWith("obj/") || rel.StartsWith("bin/"))
                continue;
            bool xaml = path.EndsWith(".xaml"), code = path.EndsWith(".cs");
            if (!xaml && !code)
                continue;
            foreach (string raw in File.ReadLines(path))
            {
                string line = raw.Trim();
                if (xaml)
                {
                    // Theme.xaml's own key definitions are the colours themselves.
                    bool key = line.Contains("x:Key=") && (line.StartsWith("<SolidColorBrush") || line.StartsWith("<Color "));
                    if (!key && Xaml.IsMatch(line))
                        hits.Add((rel, line));
                }
                else if (!line.StartsWith("//") && Code.IsMatch(line))
                    hits.Add((rel, line));
            }
        }
        return hits;
    }

    [Test]
    public static void Every_literal_colour_has_a_reason()
    {
        var counts = new int[List.Length];
        var loose = new List<string>();
        foreach (var (file, line) in Hits())
        {
            // A line belongs to the first entry that fits it, so no two entries can share a line and hide a new one.
            int at = Array.FindIndex(List, a => a.File == file && line.Contains(a.Snippet));
            if (at < 0)
                loose.Add($"{file}: {line}");
            else
                counts[at]++;
        }
        Assert.True(loose.Count == 0, $"{loose.Count} literal colours with no theme key and no reason:\n  " + string.Join("\n  ", loose));
        // Each entry covers exactly the lines it was written for (a whole-file entry, an empty snippet, any number but at least one).
        var off = List.Select((a, i) => (a, n: counts[i]))
            .Where(x => x.a.Snippet.Length == 0 ? x.n == 0 : x.n != x.a.Lines)
            .Select(x => $"{x.a.File}: {x.a.Snippet} covers {x.n} line(s), expected {(x.a.Snippet.Length == 0 ? "at least 1" : x.a.Lines.ToString())}").ToList();
        Assert.True(off.Count == 0, "allow-list entries that match more or fewer lines than they were written for:\n  " + string.Join("\n  ", off));
    }

    [Test]
    public static void Every_reason_says_something_specific()
    {
        foreach (var a in List)
            Assert.True(a.Reason.Length >= 8 && !a.Reason.Contains("legacy", StringComparison.OrdinalIgnoreCase), $"{a.File} {a.Snippet}: {a.Reason}");
    }
}
