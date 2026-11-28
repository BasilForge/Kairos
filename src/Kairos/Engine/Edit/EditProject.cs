using System.Windows;

namespace Kairos.Engine.Edit;

/// <summary>A kept part of the source clip, in seconds, with its own speed and sound.</summary>
/// <param name="Speed">How fast it plays (0.25..4; 1 is normal).</param>
/// <param name="Look">Its own colour look (null: the clip's), at <paramref name="LookStrength"/>.</param>
public sealed record ClipSpan(double Start, double End, double Speed = 1, ColourLook? Look = null, double LookStrength = 1)
{
    public const double MinSpeed = 0.25, MaxSpeed = 4, MaxLevel = 2;

    /// <summary>Its own sound tracks as shares of the clip's levels, 0..2 (a one-track clip: its whole sound in the first).</summary>
    public TrackLevels Levels { get; init; }

    /// <summary>The area of the picture it zooms into (0..1 of the frame, the video's shape); null: the whole picture.</summary>
    public Rect? Zoom { get; init; }

    /// <summary>Plays backwards, without sound.</summary>
    public bool Reversed { get; init; }

    /// <summary>Seconds it stands still as one picture, without sound; 0: it plays.</summary>
    public double Hold { get; init; }

    /// <summary>How it goes over to the next part.</summary>
    public TransitionKind Transition { get; init; }

    /// <summary>How long that takes, half in this part and half in the next.</summary>
    public double TransitionSeconds { get; init; } = DefaultTransition;

    public const double DefaultTransition = 0.6, MinHold = 0.2, MaxHold = 30;

    /// <summary>Its speed eases from the part before and to the part after (<see cref="SpeedRamp.For"/>).</summary>
    public bool Ramp { get; init; }

    /// <summary>Plays as it was recorded.</summary>
    public bool IsPlain => Speed == 1 && Levels.IsPlain && Look == null && Zoom == null && !Reversed && Hold == 0 && Transition == TransitionKind.None && !Ramp;

    public double Length => End - Start;

    /// <summary>Its zoom follows the pointer (the clip's <see cref="EditProject.Pointer"/>), at the zoom's size.</summary>
    public bool FollowsPointer { get; init; }
}

/// <summary>
/// The levels (0..2) of a clip's own sound tracks, the ones after the mix, in their order (a 1.0.1 clip: the game,
/// then the mic; a one-track clip: its whole sound in the first), and which are muted. Default: all as recorded.
/// </summary>
public readonly record struct TrackLevels
{
    /// <summary>Kairos records at most six tracks: the mix and five of its own.</summary>
    public const int Count = 5;

    // A level is kept only while it is not 1 (its bit in _set), so the same levels are always the same value.
    readonly double _l0, _l1, _l2, _l3, _l4;
    readonly int _set, _muted;

    TrackLevels(double l0, double l1, double l2, double l3, double l4, int set, int muted) =>
        (_l0, _l1, _l2, _l3, _l4, _set, _muted) = (l0, l1, l2, l3, l4, set, muted);

    public double this[int track] => (uint)track >= Count || (_set & (1 << track)) == 0 ? 1
        : track switch { 0 => _l0, 1 => _l1, 2 => _l2, 3 => _l3, _ => _l4 };

    public bool Muted(int track) => (uint)track < Count && (_muted & (1 << track)) != 0;

    /// <summary>How loud the track is heard: its level, or 0 while muted.</summary>
    public double Heard(int track) => Muted(track) ? 0 : this[track];

    public bool IsPlain => _set == 0 && _muted == 0;

    public TrackLevels With(int track, double level)
    {
        if ((uint)track >= Count)
            return this;
        Span<double> l = [_l0, _l1, _l2, _l3, _l4];
        bool plain = level == 1;
        l[track] = plain ? 0 : level;
        return new(l[0], l[1], l[2], l[3], l[4], plain ? _set & ~(1 << track) : _set | (1 << track), _muted);
    }

    public TrackLevels WithMuted(int track, bool muted) => (uint)track >= Count ? this
        : new(_l0, _l1, _l2, _l3, _l4, _set, muted ? _muted | (1 << track) : _muted & ~(1 << track));

    /// <summary>Every level within 0..<paramref name="max"/>.</summary>
    public TrackLevels Limited(double max)
    {
        var limited = this;
        for (int i = 0; i < Count; i++)
            limited = limited.With(i, Math.Clamp(this[i], 0, max));
        return limited;
    }
}

/// <summary>How much of a sound's steady noise (hiss, a fan) is taken out.</summary>
public enum SoundClean { Off, Light, Strong }

/// <summary>
/// The <see cref="SoundClean"/> of each of a clip's own sound tracks, in <see cref="TrackLevels"/>' order (a one-track clip:
/// its one sound in the first). Default: none.
/// </summary>
public readonly record struct TrackCleans
{
    /// <summary>Two bits a track (what a draft keeps).</summary>
    public int Bits { get; init; }

    public SoundClean this[int track] => (uint)track >= TrackLevels.Count ? SoundClean.Off : (SoundClean)(Bits >> track * 2 & 3);

    public bool IsPlain => Bits == 0;

    public TrackCleans With(int track, SoundClean clean) => (uint)track >= TrackLevels.Count ? this
        : new() { Bits = Bits & ~(3 << track * 2) | ((int)clean & 3) << track * 2 };
}

/// <summary>
/// The cleaning filters as FFmpeg text: the saved clip's sound graph and the preview's readers run the same ones, on the
/// whole track at 48 kHz before anything is cut out of it or levelled (so a plain split in a cleaned track is not heard).
/// </summary>
public static class SoundCleaning
{
    /// <summary>Less steady noise: how many dB of it go, and where the noise is taken to lie; null: none.</summary>
    public static string? Filter(SoundClean clean) => clean switch
    {
        SoundClean.Light => "afftdn=nr=12:nf=-40",
        SoundClean.Strong => "afftdn=nr=24:nf=-35",
        _ => null,
    };

    /// <summary>
    /// An even loudness: quiet stretches brought up towards the loud ones, slowly (pieces of 250 ms, 15 of them weighed, so
    /// about three seconds each way), at its level from the first sample on (b=1: it does not ease in from "as recorded").
    /// </summary>
    public const string Even = "dynaudnorm=f=250:g=15:p=0.89:b=1";

    /// <summary>
    /// Seconds a cleaned sound comes out late: the noise filter gives every sample 1200 samples after it went in at 48 kHz
    /// (measured on the FFmpeg that ships; its timestamps do not say so). Whoever cuts the sound takes it from that much later.
    /// </summary>
    public static double Delay(string? chain) => chain != null && chain.StartsWith("afftdn", StringComparison.Ordinal) ? 0.025 : 0;

    /// <summary>A sound's cleaning in its order, the noise out first and then the loudness evened; null: none.</summary>
    public static string? Chain(SoundClean clean, bool even) => (Filter(clean), even) switch
    {
        ({ } noise, true) => noise + "," + Even,
        (null, true) => Even,
        (var noise, false) => noise,
    };
}

public enum ShapeKind { Arrow, Ellipse, Rectangle }

public enum TransitionKind { None, Fade, FadeBlack, Wipe, Slide }

/// <summary>How a text comes in or goes out.</summary>
public enum TextMotion { None, Fade, Rise, Side, Pop, Type, Bounce }

/// <summary>The clip's colours moved by hand, each -1..1 (0: as recorded).</summary>
public readonly record struct ColourAdjust(double Brightness = 0, double Contrast = 0, double Saturation = 0, double Temperature = 0, double Tint = 0,
    double Highlights = 0, double Shadows = 0, double Sharpness = 0)
{
    public bool IsPlain => this == default;
}

public enum ColourLook { None, Vivid, Cinematic, Warm, Cool, Sharp, Mono, Teal, Retro, Golden, Night, Pop, Grain }

/// <summary>
/// Something drawn on the picture for a while. Times are source seconds (it stays on the content when parts are cut),
/// except an added sound's (<see cref="SoundItem"/>: edit seconds, music on the timeline); geometry is 0..1 of the
/// picture, so it does not depend on the size it is shown or saved at.
/// </summary>
public abstract record EditItem(Guid Id, double Start, double End)
{
    /// <summary>The track it is on (<see cref="EditTrack.Id"/>); none in an edit without tracks.</summary>
    public Guid Track { get; init; }

    /// <summary>Its size about its middle (1: as drawn), where no key sets it.</summary>
    public double Scale { get; init; } = 1;

    /// <summary>Degrees it is turned clockwise about its middle, where no key sets it.</summary>
    public double Rotation { get; init; }

    /// <summary>How much of it shows (0..1), where no key sets it.</summary>
    public double Opacity { get; init; } = 1;

    /// <summary>Its keys, in time order (<see cref="WithKey"/>).</summary>
    public IReadOnlyList<PoseKey> Keys { get; init; } = [];

    /// <summary>How it mixes with the picture under it (<see cref="Blending.Mix"/>).</summary>
    public Blend Blend { get; init; }

    /// <summary>It changes as it plays: it has keys (a text also by coming in or going out).</summary>
    public virtual bool Moves => Keys.Count > 0;

    /// <summary>How it shows at a source moment (a text: with its coming in and going out).</summary>
    public virtual Pose PoseAt(double source) => OwnPoseAt(source);

    /// <summary>Its pose at a source moment by its own values and keys alone: each property from its keys, else the item's own value.</summary>
    public Pose OwnPoseAt(double source)
    {
        if (Keys.Count == 0)
            return new Pose(0, 0, Scale, Rotation, Opacity);
        double at = source - Start;
        var (dx, dy) = Keyed(KeyProp.Position, at) ?? (0, 0);
        return new Pose(dx, dy, Keyed(KeyProp.Scale, at)?.A ?? Scale, Keyed(KeyProp.Rotation, at)?.A ?? Rotation, Keyed(KeyProp.Opacity, at)?.A ?? Opacity);
    }

    /// <summary>The property's value by its keys at <paramref name="at"/> seconds after the start; null without a key of it.</summary>
    (double A, double B)? Keyed(KeyProp prop, double at)
    {
        PoseKey? before = null;
        foreach (var key in Keys)
        {
            if (key.Prop != prop)
                continue;
            if (key.At > at)
            {
                if (before == null)
                    return (key.A, key.B);
                double along = Eases.At(before.Ease, (at - before.At) / (key.At - before.At));
                return (before.A + (key.A - before.A) * along, before.B + (key.B - before.B) * along);
            }
            before = key;
        }
        return before == null ? null : (before.A, before.B);
    }

    /// <summary>With the key, in place of one of its property at the same moment (<see cref="PoseKey.Near"/>).</summary>
    public EditItem WithKey(PoseKey key) =>
        this with { Keys = [.. Keys.Where(k => k.Prop != key.Prop || Math.Abs(k.At - key.At) > PoseKey.Near).Append(key).OrderBy(k => k.At)] };

    /// <summary>Without the property's key at that moment (the same item when there is none).</summary>
    public EditItem WithoutKey(KeyProp prop, double at) =>
        KeyNear(prop, at) is { } key ? this with { Keys = [.. Keys.Where(k => !ReferenceEquals(k, key))] } : this;

    public PoseKey? KeyNear(KeyProp prop, double at) => Keys.FirstOrDefault(k => k.Prop == prop && Math.Abs(k.At - at) <= PoseKey.Near);

    /// <summary>The property's key at or before the moment: the one whose ease the value is following.</summary>
    public PoseKey? KeyBefore(KeyProp prop, double at) => Keys.LastOrDefault(k => k.Prop == prop && k.At <= at + PoseKey.Near);
}

/// <summary>How something drawn on the picture mixes with what is under it; Normal: it covers it.</summary>
public enum Blend { Normal, Screen, Multiply, Add, Overlay }

/// <summary>
/// The blends' formulas on a colour's 8 bits, as FFmpeg's <c>blend</c> filter works them out (the saved clip) and the
/// card's Layer step does (the preview): keep the three alike. Where the layer is see-through the picture shows through
/// by that much: <c>under + (Mix - under) * alpha</c>.
/// </summary>
public static class Blending
{
    /// <summary>
    /// How many items the card draws into the preview at one time (a pass each): the blended ones and what lies under them.
    /// A blended item with more than that up to it shows as Normal there.
    /// </summary>
    public const int MostOnCard = 4;

    public static byte Mix(Blend blend, byte under, byte over) => (byte)(blend switch
    {
        Blend.Screen => 255 - (255 - under) * (255 - over) / 255,
        Blend.Multiply => under * over / 255,
        Blend.Add => Math.Min(255, under + over),
        Blend.Overlay => under < 128 ? 2 * (under * over / 255) : 255 - 2 * ((255 - under) * (255 - over) / 255),
        _ => over,
    });

    /// <summary>The blend's name in FFmpeg's <c>blend</c> filter.</summary>
    public static string FilterMode(Blend blend) => blend == Blend.Add ? "addition" : blend.ToString().ToLowerInvariant();
}

/// <summary>How a text stands out from the picture.</summary>
public enum TextEffect { Plain, Box, Shadow, Outline, Glow, Neon, Pill, Words }

/// <param name="SizeRel">Text height as a share of the picture height.</param>
/// <param name="Effect">Box: a dark box behind it; Shadow: a shadow below and to the right; Outline: an edge round the letters.</param>
/// <param name="Font">The font's key (the editor's font list); an unknown key draws in the default font.</param>
/// <param name="Group">Lines made together by auto captions share one: their style changes together.</param>
public sealed record TextItem(Guid Id, double Start, double End, string Text, Rect Box, string ColorHex, double SizeRel, TextEffect Effect,
    string Font = "segoe", Guid? Group = null) : EditItem(Id, Start, End)
{
    public TextMotion In { get; init; }
    public TextMotion Out { get; init; }

    /// <summary>Source seconds a coming in or going out takes.</summary>
    public const double MotionSeconds = 0.4;

    /// <summary>How far it travels, as a share of the picture's side.</summary>
    public const double MotionTravel = 0.06;

    /// <summary>The size a Pop starts from and ends at.</summary>
    public const double PopFrom = 0.6;

    /// <summary>Source seconds a letter takes to be typed.</summary>
    public const double LetterSeconds = 0.04;

    /// <summary>How it shows at a source moment: its opacity, and how far it is from its place (shares of the picture).</summary>
    public (double Opacity, double Dx, double Dy) MotionAt(double source)
    {
        var (opacity, dx, dy, _) = Motion(source);
        return (opacity, dx, dy);
    }

    /// <summary>How far in it has come and how far out it has gone at a source moment (each 0..1; 1 and 0 without that motion).</summary>
    (double Coming, double Going) Along(double source)
    {
        double coming = 1, going = 0;
        if (In != TextMotion.None && Span(this, In) is > 0 and var arrive)
            coming = Math.Clamp((source - Start) / arrive, 0, 1);
        if (Out != TextMotion.None && Span(this, Out) is > 0 and var leave)
            going = Math.Clamp((source - (End - leave)) / leave, 0, 1);
        return (coming, going);
    }

    /// <summary>Source seconds a coming in or going out of that kind takes: never more than half of the text's time.</summary>
    static double Span(TextItem text, TextMotion kind) =>
        Math.Min(kind == TextMotion.Type ? Math.Max(MotionSeconds, Letters(text.Text) * LetterSeconds) : MotionSeconds, (text.End - text.Start) / 2);

    /// <summary>Source seconds its letters take to be typed.</summary>
    public static double TypeSeconds(TextItem text) => Span(text, TextMotion.Type);

    /// <summary>Source seconds its coming in or going out of that kind takes.</summary>
    public double MotionSpan(TextMotion kind) => Span(this, kind);

    static int Letters(string text) => new System.Globalization.StringInfo(text).LengthInTextElements;

    /// <summary>What its coming in and going out make of it at a source moment: opacity, offset and size, each to multiply or add to its own.</summary>
    (double Opacity, double Dx, double Dy, double Scale) Motion(double source)
    {
        double opacity = 1, dx = 0, dy = 0, scale = 1;
        var (coming, going) = Along(source);
        switch (In)
        {
            case TextMotion.None or TextMotion.Type:
                break;
            case TextMotion.Bounce:
                // Drops from above, touches its place at a fifth and three fifths of the way, lands at the end.
                opacity *= Math.Min(1, 3 * coming);
                dy -= MotionTravel * (1 - coming) * Math.Abs(Math.Cos(2.5 * Math.PI * coming));
                break;
            default:
                opacity *= coming;
                if (In == TextMotion.Rise)
                    dy += MotionTravel * (1 - coming);
                if (In == TextMotion.Side)
                    dx += MotionTravel * (1 - coming);
                if (In == TextMotion.Pop)
                    scale *= PopFrom + (1 - PopFrom) * coming;
                break;
        }
        switch (Out)
        {
            case TextMotion.None or TextMotion.Type:
                break;
            default:
                opacity *= 1 - going;
                if (Out == TextMotion.Rise)
                    dy -= MotionTravel * going;
                if (Out == TextMotion.Side)
                    dx -= MotionTravel * going;
                if (Out == TextMotion.Pop)
                    scale *= 1 - (1 - PopFrom) * going;
                if (Out == TextMotion.Bounce)
                    dy += MotionTravel * going * going;
                break;
        }
        return (opacity, dx, dy, scale);
    }

    public override bool Moves => base.Moves || In != TextMotion.None || Out != TextMotion.None;

    /// <summary>Its keys' pose with its coming in and going out on top: opacity and size multiplied, the offset added.</summary>
    public override Pose PoseAt(double source)
    {
        var pose = OwnPoseAt(source);
        if (In == TextMotion.None && Out == TextMotion.None)
            return pose;
        var (opacity, dx, dy, scale) = Motion(source);
        return new Pose(pose.Dx + dx, pose.Dy + dy, pose.Scale * scale, pose.Rotation, pose.Opacity * opacity);
    }

    /// <summary>The source moments at which the number of its letters shown changes (a Type coming in or going out), in order.</summary>
    public IEnumerable<double> LetterMoments()
    {
        int all = Letters(Text);
        if (In == TextMotion.Type && Span(this, In) is > 0 and var arrive)
            for (int k = 1; k <= all; k++)
                yield return Start + arrive * k / all;
        if (Out == TextMotion.Type && Span(this, Out) is > 0 and var leave)
            for (int k = 1; k <= all; k++)
                yield return End - leave + leave * k / all;
    }

    /// <summary>How many of its letters show at a source moment: all, but as a Type comes in (one more at a time) or goes out (one fewer).</summary>
    public int LettersAt(double source)
    {
        int all = Letters(Text);
        var (coming, going) = Along(source);
        int shown = In == TextMotion.Type ? (int)Math.Floor(all * coming + 1e-9) : all;
        return Out == TextMotion.Type ? Math.Min(shown, (int)Math.Ceiling(all * (1 - going) - 1e-9)) : shown;
    }

    /// <summary>When each of its words is said, in seconds after <see cref="EditItem.Start"/> (captions; null: shared by length, <see cref="TextWords"/>).</summary>
    public IReadOnlyList<double>? WordStarts { get; init; }

    /// <summary>The sound track a caption was heard in (<see cref="Captions.CaptionSource.Key"/>); null: a typed text, or a caption made before tracks were heard apart.</summary>
    public string? Source { get; init; }
}

/// <summary>A pen drawing: the strokes drawn while the Pen tool stayed chosen, one item with one time.</summary>
/// <param name="Strokes">Each stroke's points (the pen lifted between strokes).</param>
/// <param name="ThicknessRel">Line width as a share of the picture height.</param>
public sealed record StrokeItem(Guid Id, double Start, double End, IReadOnlyList<IReadOnlyList<Point>> Strokes, string ColorHex,
    double ThicknessRel) : EditItem(Id, Start, End)
{
    public IEnumerable<Point> AllPoints => Strokes.SelectMany(s => s);
}

public sealed record ShapeItem(Guid Id, double Start, double End, ShapeKind Kind, Point From, Point To, string ColorHex, double ThicknessRel)
    : EditItem(Id, Start, End);

/// <summary>A box whose content is blurred (names, chat...).</summary>
public sealed record BlurItem(Guid Id, double Start, double End, Rect Box) : EditItem(Id, Start, End);

/// <summary>
/// One colour of a picture or a video over the picture made see-through (a green screen). <paramref name="Tolerance"/>
/// (0..1) is how far from the colour still goes, <paramref name="Softness"/> (0..1) how wide the edge between gone and whole is.
/// </summary>
public sealed record ColourKey(string ColorHex, double Tolerance = 0.3, double Softness = 0.1);

/// <summary>The shape a picture or a video over the picture is cut to, inside its box.</summary>
public enum MaskKind { None, Rounded, Circle }

/// <summary>What a picture and a video over the picture share: a colour removed, and a mask with its feather (0..1, how soft its edge is).</summary>
public static class LayerLook
{
    public static (ColourKey? Key, MaskKind Mask, double Feather) Of(EditItem item) => item switch
    {
        ImageItem i => (i.Key, i.Mask, i.MaskFeather),
        VideoItem v => (v.Key, v.Mask, v.MaskFeather),
        _ => default,
    };

    public static EditItem With(EditItem item, ColourKey? key, MaskKind mask, double feather) => item switch
    {
        ImageItem i => i with { Key = key, Mask = mask, MaskFeather = Math.Clamp(feather, 0, 1) },
        VideoItem v => v with { Key = key, Mask = mask, MaskFeather = Math.Clamp(feather, 0, 1) },
        _ => item,
    };
}

/// <summary>A picture or logo over the video (PNG, JPG, BMP, an animated GIF that plays), drawn in its own shape inside its box.</summary>
public sealed record ImageItem(Guid Id, double Start, double End, string File, Rect Box) : EditItem(Id, Start, End)
{
    /// <summary>The colour removed from it (null: none).</summary>
    public ColourKey? Key { get; init; }

    public MaskKind Mask { get; init; }

    /// <summary>How soft the mask's edge is, 0..1 (<see cref="Masks.Alpha"/>).</summary>
    public double MaskFeather { get; init; }
}

/// <summary>
/// A video over the picture, from <paramref name="From"/> seconds into its file, in its own shape inside its box. On the
/// source's time like everything drawn: it follows the footage under it (cut where that is cut, faster, slower, backwards or
/// still with it) and has no speed of its own. Its sound is one more track of the clip, silent where the clip's own is.
/// </summary>
public sealed record VideoItem(Guid Id, double Start, double End, string File, double From, Rect Box) : EditItem(Id, Start, End)
{
    /// <summary>How many show at one time: each is a decoder of its own, in the preview and in the save.</summary>
    public const int Max = 4;

    /// <summary>Its sound's level, 0..<see cref="ClipSpan.MaxLevel"/>.</summary>
    public double Level { get; init; } = 1;

    public bool Muted { get; init; }

    /// <summary>Seconds its sound rises over from silence at its start, and falls over at its end (0: only the 5 ms every sound has).</summary>
    public double FadeIn { get; init; }

    public double FadeOut { get; init; }

    /// <summary>How long its file is (0: not known, no limit): its end is not dragged past the file's.</summary>
    public double FileSeconds { get; init; }

    /// <summary>Its file has sound (read when it is added); without, nothing of it is mixed and the save asks the file for none.</summary>
    public bool HasSound { get; init; }

    /// <summary>Its sound is in the mix.</summary>
    public bool Heard => HasSound && !Muted && Level > 0;

    /// <inheritdoc cref="ImageItem.Key"/>
    public ColourKey? Key { get; init; }

    public MaskKind Mask { get; init; }

    /// <inheritdoc cref="ImageItem.MaskFeather"/>
    public double MaskFeather { get; init; }

    /// <inheritdoc cref="SoundItem.Faded"/>
    public VideoItem Faded(double fadeIn, double fadeOut)
    {
        var (rise, fall) = SoundFade.Within(End - Start, fadeIn, fadeOut);
        return this with { FadeIn = rise, FadeOut = fall };
    }

    /// <summary>Its start moved: its footage stays where it was in time (what is trimmed off is skipped), no earlier than the file's own start.</summary>
    public VideoItem StartingAt(double start)
    {
        start = Math.Max(start, Start - From);
        return this with { Start = start, From = From + start - Start };
    }
}

/// <summary>
/// An effect on the clip's picture while it lasts: the video with its blurred boxes, its look and its zoom. What is drawn
/// over the picture (texts, drawings, pictures) stays steady on top of it. On the source's time, like everything drawn.
/// </summary>
/// <param name="Strength">How much of it, 0..<see cref="Effects.MaxStrength"/> (1: as made).</param>
public sealed record EffectItem(Guid Id, double Start, double End, EffectKind Kind, double Strength = 1) : EditItem(Id, Start, End)
{
    /// <summary>How fast what moves in it moves (a shake, a glitch): 1 as made.</summary>
    public double Speed { get; init; } = 1;
}

/// <summary>
/// The whole clip's sound levels (0..2): each of its own tracks (a 1.0.1 clip: game and mic), or <paramref name="All"/>,
/// a one-track clip's.
/// </summary>
public sealed record SoundLevels(double All = 1)
{
    /// <summary>The clip's own tracks after the mix: their levels and mutes.</summary>
    public TrackLevels Tracks { get; init; }

    /// <summary>Noise taken out of each of them (a one-track clip: of its one sound), before it is cut and levelled.</summary>
    public TrackCleans Clean { get; init; }
}

/// <summary>
/// A sound added on a layer of its own, from <paramref name="From"/> seconds into its file (a video gives its first sound
/// track). Its Start and End are edit seconds: it plays on through cuts, speeds, stills and backwards parts at its own pace,
/// and stays where it is on the timeline when parts before it change.
/// </summary>
public sealed record SoundItem(Guid Id, double Start, double End, string File, double From = 0, double Level = 1) : EditItem(Id, Start, End)
{
    /// <summary>How long its file is (0: not known, no limit): its end is not dragged past the file's.</summary>
    public double FileSeconds { get; init; }

    /// <summary>Seconds it rises over from silence at its start (0: only the 5 ms every sound has).</summary>
    public double FadeIn { get; init; }

    /// <summary>Seconds it falls over to silence at its end (0: only the 5 ms every sound has).</summary>
    public double FadeOut { get; init; }

    /// <summary>Noise taken out of it, before it is cut and levelled.</summary>
    public SoundClean Clean { get; init; }

    /// <summary>Where it comes from; one of Kairos's own keeps its name in <see cref="File"/>, not a path (<see cref="KairosSounds"/>).</summary>
    public SoundKind Kind { get; init; }

    /// <summary>Its fades set: neither under nothing, together never longer than the sound (the fade out takes what the fade in leaves).</summary>
    public SoundItem Faded(double fadeIn, double fadeOut)
    {
        var (rise, fall) = SoundFade.Within(End - Start, fadeIn, fadeOut);
        return this with { FadeIn = rise, FadeOut = fall };
    }

    /// <summary>Its start moved: the sound stays where it was in time (what is trimmed off is skipped), no earlier than the file's own start.</summary>
    public SoundItem StartingAt(double start)
    {
        start = Math.Max(start, Start - From);
        return this with { Start = start, From = From + start - Start };
    }
}

/// <param name="Part">The kept part before the cut.</param>
/// <param name="At">Where the cut falls in the edit.</param>
/// <param name="Seconds">How long the parts take to meet (0: a plain cut), around <paramref name="At"/>.</param>
public sealed record PartMeeting(int Part, double At, TransitionKind Kind, double Seconds);

/// <summary>A piece of one sound track at its own level (0: muted there), in source seconds.</summary>
public sealed record TrackCut(int Track, double Start, double End, double Level);

/// <summary>
/// Everything an edit changes, as one immutable value: the kept parts (each with its speed and sound), what is drawn
/// and when, the clip's sound and colours and (pictures) the crop. The preview and the export both read it; each change
/// makes a new one (undo keeps the old).
/// </summary>
public sealed record EditProject(string Source, double Duration, IReadOnlyList<ClipSpan> Kept, IReadOnlyList<EditItem> Items,
    SoundLevels Sound, ColourLook Look, double LookStrength, Rect? Crop)
{
    /// <summary>How it is written, when the export page asked (set only for the save).</summary>
    public ExportChoice? Export { get; init; }

    /// <summary>The tracks its items are on, the top one first (<see cref="Edit.Tracks"/>); none in an edit that is not <see cref="Tracked"/>.</summary>
    public IReadOnlyList<EditTrack> Tracks { get; init; } = [];

    /// <summary>Its items are on tracks and a new one is placed on one (the editor's edits; one made as before draws its items in their own order).</summary>
    public bool Tracked { get; init; }

    /// <summary>The clip's colours moved by hand.</summary>
    public ColourAdjust Adjust { get; init; }

    /// <summary>Seconds the whole edit's sound (every track, the added sounds too) rises over from silence at its start; 0: none.</summary>
    public double FadeIn { get; init; }

    /// <summary>Seconds the whole edit's sound falls over to silence at its end; 0: none.</summary>
    public double FadeOut { get; init; }

    /// <summary>
    /// The clip's own sound at an even loudness (<see cref="SoundCleaning.Even"/>): each of its tracks by itself, as
    /// recorded, before it is cut and levelled (a level still turns it up or down). Added sounds stay as they are.
    /// </summary>
    public bool EvenLoudness { get; init; }

    /// <summary>
    /// Moments to come back to, in order, on the source's time (they stay on the content): flags on the timeline's ruler that
    /// dragged bars snap to. Never in the saved clip.
    /// </summary>
    public IReadOnlyList<double> Markers { get; init; } = [];

    /// <summary>
    /// Captions whose sound track is turned off in the captions panel: kept as they were (their words, style and changes)
    /// to come back when it is turned on. Never drawn, never in the saved clip.
    /// </summary>
    public IReadOnlyList<TextItem> OffCaptions { get; init; } = [];

    /// <summary>The sound tracks auto captions listened to (<see cref="Captions.CaptionSource.Key"/>), also one where nobody talked.</summary>
    public IReadOnlyList<string> HeardSources { get; init; } = [];

    /// <summary>A marker shows while its moment is in a kept part; cut away, it waits and comes back with the part.</summary>
    public bool Shows(double marker) => IndexAt(marker) >= 0;

    /// <summary>The recorder's marks of the clip (<c>ClipMarks</c>) as its markers: those inside it, in order.</summary>
    public EditProject WithMarks(IReadOnlyList<double> marks) =>
        marks.Count == 0 ? this : this with { Markers = [.. marks.Where(m => m >= 0 && m <= Duration).Distinct().Order()] };

    /// <summary>The clip's picture mirrored left to right, as it is stored (before any turn).</summary>
    public bool FlipH { get; init; }

    /// <summary>The clip's picture mirrored top to bottom, as it is stored (before any turn).</summary>
    public bool FlipV { get; init; }

    /// <summary>Degrees the clip's picture is turned clockwise after its flips: 0, 90, 180 or 270.</summary>
    public int Turn { get; init; }

    /// <summary>The flips and the turn as one: everything else of the edit (frame, zoom, looks, items) is on the picture they give.</summary>
    public ClipTurn Turned => new(FlipH, FlipV, Turn);

    /// <summary>The size of the picture the edit is made on, for a clip of <paramref name="w"/> by <paramref name="h"/>: a quarter turn swaps them.</summary>
    public (int W, int H) OutputSize(int w, int h) => Turned.Size(w, h);

    /// <summary>The filter for the picture at a source moment: the hand-moved colours, then the look; null: none.</summary>
    public string? ColourAt(double source)
    {
        var (look, strength) = LookAt(source);
        return (ColourLooks.Filter(Adjust), ColourLooks.Filter(look, strength)) switch
        {
            ({ } a, { } b) => a + "," + b,
            ({ } a, null) => a,
            (null, var b) => b,
        };
    }

    /// <summary>Where a sound track alone is cut (track, source second): only that track's pieces meet there.</summary>
    public IReadOnlyList<(int Track, double At)> TrackSplits { get; init; } = [];

    /// <summary>The pieces of sound tracks not at full level.</summary>
    public IReadOnlyList<TrackCut> TrackCuts { get; init; } = [];

    /// <summary>The piece of a track around a source second.</summary>
    public (double Start, double End) TrackPiece(int track, double at)
    {
        double start = 0, end = Duration;
        foreach (var (t, split) in TrackSplits)
            if (t == track)
            {
                if (split <= at && split > start)
                    start = split;
                if (split > at && split < end)
                    end = split;
            }
        return (start, end);
    }

    /// <summary>A track cut at a source second (ignored within a frame of a cut, or at its ends).</summary>
    public EditProject SplitTrack(int track, double at)
    {
        var (start, end) = TrackPiece(track, at);
        if (at - start < MinPiece || end - at < MinPiece)
            return this;
        // A level on the piece stays on both halves.
        var cuts = TrackCuts.SelectMany(c => c.Track == track && c.Start == start && c.End == end
            ? new[] { c with { End = at }, c with { Start = at } } : [c]).ToList();
        return this with { TrackSplits = [.. TrackSplits, (track, at)], TrackCuts = cuts };
    }

    /// <summary>A piece of a track set to a level (1 removes it from the list).</summary>
    public EditProject WithTrackPieceLevel(int track, double start, double end, double level)
    {
        var cuts = TrackCuts.Where(c => !(c.Track == track && c.Start == start && c.End == end)).ToList();
        if (Math.Abs(level - 1) > 1e-9)
            cuts.Add(new TrackCut(track, start, end, level));
        return this with { TrackCuts = cuts };
    }

    /// <summary>A track's own level at a source second (its pieces', 1 elsewhere).</summary>
    public double TrackLevelAt(int track, double at) =>
        TrackCuts.FirstOrDefault(c => c.Track == track && at >= c.Start && at < c.End)?.Level ?? 1;

    /// <summary>A cut nearer than this to another (or to an end) is ignored: less than a frame at 60 fps.</summary>
    public const double MinPiece = 1 / 60.0;

    public static EditProject For(string source, double duration) =>
        new(source, duration, [new ClipSpan(0, duration)], [], new SoundLevels(), ColourLook.None, 1, null);

    public bool IsUnchanged => PlainTrim is { Start: <= 0 } k && k.End >= Duration;

    /// <summary>The one kept part when a trim is all that changed (the file can then be copied, not encoded); else null.</summary>
    public ClipSpan? PlainTrim =>
        Kept.Count == 1 && Kept[0].IsPlain && Items.Count == 0 && Sound == new SoundLevels() && Look == ColourLook.None && Crop == null && Adjust.IsPlain && TrackCuts.Count == 0
            && Frame == null && FadeIn == 0 && FadeOut == 0 && !EvenLoudness && Turned.IsPlain ? Kept[0] : null;

    /// <summary>
    /// The kept parts with their speeds, in play order (a ramped part: its mean speed, so it lasts as long as it plays).
    /// </summary>
    public IReadOnlyList<(ClipSpan Span, double Factor)> Pieces() =>
        Kept.Select((k, i) => (k, k.Hold > 0 ? k.Length / k.Hold : RampAt(i) is { } ramp ? k.Length / ramp.OutputLength : k.Speed)).ToList();

    /// <summary>Part <paramref name="i"/>'s speed ramp, or null when it plays at one speed.</summary>
    public SpeedRamp? RampAt(int i) =>
        i < 0 || i >= Kept.Count || !Kept[i].Ramp ? null : SpeedRamp.For(Kept[i], i > 0 ? Kept[i - 1] : null, i + 1 < Kept.Count ? Kept[i + 1] : null);

    public double OutputDuration => Pieces().Sum(p => p.Span.Length / p.Factor);

    /// <summary>When a source moment plays in the edit (a cut-out moment: where the next kept part starts).</summary>
    public double ToOutput(double source)
    {
        double output = 0;
        var pieces = Pieces();
        for (int i = 0; i < pieces.Count; i++)
        {
            var (span, factor) = pieces[i];
            if (source < span.Start)
                return output;
            if (source <= span.End)
                return output + (RampAt(i) is { } ramp ? ramp.OutputAt(source - span.Start) : (span.Reversed ? span.End - source : source - span.Start) / factor);
            output += span.Length / factor;
        }
        return output;
    }

    /// <summary>The source moment that plays at an edit time, or null outside the edit.</summary>
    public double? ToSource(double output)
    {
        if (output < 0)
            return null;
        double at = 0;
        var pieces = Pieces();
        for (int i = 0; i < pieces.Count; i++)
        {
            var (span, factor) = pieces[i];
            double length = span.Length / factor;
            bool last = i == pieces.Count - 1;
            if (output < at + length || (last && output <= at + length + 1e-9))
                return RampAt(i) is { } ramp ? Math.Clamp(span.Start + ramp.SourceAt(output - at), span.Start, span.End)
                    : span.Reversed ? Math.Max(span.Start, span.End - (output - at) * factor) : Math.Min(span.End, span.Start + (output - at) * factor);
            at += length;
        }
        return null;
    }

    /// <summary>Cuts the kept part playing at <paramref name="output"/> in two (ignored within a frame of a cut).</summary>
    public EditProject SplitAt(double output)
    {
        return ToSource(output) is { } s ? SplitAtSource(s) : this;
    }

    /// <summary>Cuts the kept part holding source moment <paramref name="s"/> in two; both halves keep its speed and sound.</summary>
    EditProject SplitAtSource(double s)
    {
        int i = IndexAt(s);
        if (i < 0)
            return this;
        var span = Kept[i];
        // A still is one picture and a backwards part plays against the order of the parts: each stays whole (cut first, then reverse).
        if (span.Hold > 0 || span.Reversed || s - span.Start < MinPiece || span.End - s < MinPiece)
            return this;
        var kept = Kept.ToList();
        // The way to the next part stays on the half that reaches it.
        kept[i] = span with { End = s, Transition = TransitionKind.None };
        kept.Insert(i + 1, span with { Start = s });
        return this with { Kept = kept };
    }

    /// <summary>
    /// A still picture of the playhead's moment for <paramref name="seconds"/>, the clip going on after it. One short piece of
    /// the clip becomes the still (<paramref name="piece"/>: at least two frames, so it always holds a picture).
    /// </summary>
    public EditProject FreezeAt(double output, double seconds, double piece)
    {
        if (ToSource(output) is not { } s || IndexAt(s) is var i && i < 0 || Kept[i].Hold > 0 || Kept[i].Reversed)
            return this;
        var span = Kept[i];
        double end = Math.Min(span.End, s + piece), start = end - piece < span.Start ? span.Start : Math.Min(s, end - piece);
        if (end - start < piece / 2)
            return this;
        var kept = Kept.ToList();
        kept.RemoveAt(i);
        int at = i;
        if (start - span.Start >= MinPiece)
            kept.Insert(at++, span with { End = start, Transition = TransitionKind.None });
        kept.Insert(at++, new ClipSpan(start, end) { Hold = Math.Clamp(seconds, ClipSpan.MinHold, ClipSpan.MaxHold) });
        if (span.End - end >= MinPiece)
            kept.Insert(at, span with { Start = end });
        return this with { Kept = kept };
    }

    /// <summary>The cuts between parts: for each, where it falls in the edit and how the parts meet there.</summary>
    public IReadOnlyList<PartMeeting> Meetings()
    {
        var pieces = Pieces();
        var meetings = new List<PartMeeting>();
        double at = 0;
        for (int i = 0; i + 1 < pieces.Count; i++)
        {
            double length = pieces[i].Span.Length / pieces[i].Factor, next = pieces[i + 1].Span.Length / pieces[i + 1].Factor;
            at += length;
            var kind = pieces[i].Span.Transition;
            double seconds = kind == TransitionKind.None ? 0 : Math.Min(pieces[i].Span.TransitionSeconds, 0.8 * Math.Min(length, next));
            meetings.Add(new PartMeeting(i, at, kind, seconds));
        }
        return meetings;
    }

    /// <summary>Whichever way the part goes over to the next, on one cut (all, when <paramref name="cut"/> is null).</summary>
    public EditProject WithTransition(int? cut, TransitionKind kind)
    {
        var kept = Kept.ToList();
        for (int i = 0; i + 1 < kept.Count; i++)
            if (cut == null || cut == i)
                kept[i] = kept[i] with { Transition = kind };
        return this with { Kept = kept };
    }

    /// <summary>The area the picture shows changes somewhere: a part zooms in, or an effect moves it (a shake, a zoom punch).</summary>
    public bool HasZoom => Kept.Any(k => k.Zoom != null) || Items.Any(i => i is EffectItem effect && Effects.Moves(effect.Kind) && Edit.Tracks.Shown(this, i));

    /// <summary>
    /// The area shown at a source moment (0..1 of the frame): a zoomed part's own, eased from the part before (the
    /// whole picture when it has no zoom) over its first <see cref="VideoZoom.EaseSeconds"/> as seen, and back to the
    /// whole picture over its last ones when the part after has no zoom; the whole picture elsewhere. A still's few frames
    /// stand for its whole time and a backwards part starts at its end, so the ease follows the edit's time.
    /// Inside that area, what the effects on then show of it (<see cref="Effects.ZoomAt"/>), bottom track first.
    /// </summary>
    public Rect ZoomAt(double source)
    {
        var area = PartZoomAt(source);
        foreach (var effect in Effects.At(this, source))
            area = VideoZoom.Within(area, Effects.ZoomAt(effect, source));
        return area;
    }

    Rect PartZoomAt(double source)
    {
        int i = IndexAt(source);
        if (i < 0 && NearestPart(source) is >= 0 and var nearest)
            (i, source) = (nearest, Math.Clamp(source, Kept[nearest].Start, Kept[nearest].End)); // footage a crossing borrows: as the nearest edge
        if (i < 0 || Kept[i].Zoom is null)
            return VideoZoom.Full;
        var span = Kept[i];
        var zoom = Area(span, source);
        Rect before = i > 0 && Kept[i - 1].Zoom != null ? Area(Kept[i - 1], Math.Clamp(source, Kept[i - 1].Start, Kept[i - 1].End)) : VideoZoom.Full;
        bool outToFull = i == Kept.Count - 1 || Kept[i + 1].Zoom == null;
        double factor = span.Hold > 0 ? span.Length / span.Hold : span.Speed; // edit seconds = source seconds / factor
        double fromStart = (source - span.Start) / factor, toEnd = (span.End - source) / factor;
        if (RampAt(i) is { } ramp)
            (fromStart, toEnd) = (ramp.OutputAt(source - span.Start), ramp.OutputLength - ramp.OutputAt(source - span.Start));
        if (span.Reversed)
            (fromStart, toEnd) = (toEnd, fromStart); // it plays from its end
        Rect shown = before == zoom ? zoom : VideoZoom.Lerp(before, zoom, VideoZoom.Ease(fromStart));
        return outToFull ? VideoZoom.Lerp(VideoZoom.Full, shown, VideoZoom.Ease(toEnd)) : shown;
    }

    /// <summary>The colour look at a source moment: its part's own, or the clip's.</summary>
    public (ColourLook Look, double Strength) LookAt(double source)
    {
        int i = IndexAt(source);
        return i >= 0 && Kept[i].Look is { } own ? (own, Kept[i].LookStrength) : (Look, LookStrength);
    }

    /// <summary>One look for the whole clip: every part takes it (their own looks go).</summary>
    public EditProject WithLook(ColourLook look) =>
        this with { Look = look, LookStrength = 1, Kept = Kept.Select(k => k with { Look = null, LookStrength = 1 }).ToList() };

    /// <summary>
    /// Q (<paramref name="start"/>): the part playing at <paramref name="output"/> loses what is before it; W: what is after
    /// it. Nothing within a frame of the part's ends.
    /// </summary>
    public EditProject TrimPartAt(double output, bool start)
    {
        if (ToSource(output) is not { } s)
            return this;
        int i = PartAt(output);
        if (i < 0)
            return this;
        var part = Kept[i];
        if (part.Hold > 0 || s - part.Start < MinPiece || part.End - s < MinPiece)
            return this;
        var kept = Kept.ToList();
        // What plays before the playhead (start) goes; backwards, that is the part's later side.
        kept[i] = start != part.Reversed ? part with { Start = s } : part with { End = s };
        return this with { Kept = kept };
    }

    /// <summary>The kept part playing at <paramref name="output"/> (its index), or -1 outside the edit.</summary>
    public int PartAt(double output)
    {
        if (output < 0)
            return -1;
        var pieces = Pieces();
        double at = 0;
        for (int i = 0; i < pieces.Count; i++)
        {
            at += pieces[i].Span.Length / pieces[i].Factor;
            if (output < at || (i == pieces.Count - 1 && output <= at + 1e-9))
                return i;
        }
        return -1;
    }

    /// <summary>The parts at <paramref name="indices"/> changed (speed and levels kept in their ranges).</summary>
    public EditProject WithParts(IEnumerable<int> indices, Func<ClipSpan, ClipSpan> change)
    {
        var kept = Kept.ToList();
        bool changed = false;
        foreach (int i in indices.Distinct())
        {
            if (i < 0 || i >= kept.Count)
                continue;
            var next = Limit(change(kept[i]));
            if (next == kept[i])
                continue;
            kept[i] = next;
            changed = true;
        }
        return changed ? this with { Kept = kept } : this;
    }

    static ClipSpan Limit(ClipSpan k) => k with
    {
        Speed = Math.Clamp(k.Speed, ClipSpan.MinSpeed, ClipSpan.MaxSpeed),
        Levels = k.Levels.Limited(ClipSpan.MaxLevel),
    };

    /// <summary>Removes the parts at <paramref name="indices"/>; nothing when that would leave no part.</summary>
    public EditProject WithoutParts(IEnumerable<int> indices)
    {
        var gone = indices.Where(i => i >= 0 && i < Kept.Count).ToHashSet();
        if (gone.Count == 0 || gone.Count >= Kept.Count)
            return this;
        return this with { Kept = Kept.Where((_, i) => !gone.Contains(i)).ToList() };
    }

    int IndexAt(double source)
    {
        for (int i = 0; i < Kept.Count; i++)
            if (source >= Kept[i].Start && (source < Kept[i].End || (i == Kept.Count - 1 && source <= Kept[i].End)))
                return i;
        return -1;
    }

    /// <summary>The kept part nearest a source moment (one cut out of the edit belongs to the part on its nearer side).</summary>
    int NearestPart(double source)
    {
        int best = -1;
        double distance = double.PositiveInfinity;
        for (int i = 0; i < Kept.Count; i++)
        {
            double d = source < Kept[i].Start ? Kept[i].Start - source : Math.Max(0, source - Kept[i].End);
            if (d < distance)
                (best, distance) = (i, d);
        }
        return best;
    }

    /// <summary>
    /// The source seconds part <paramref name="i"/> shows past its cuts while it crosses into the parts beside it: half of
    /// each meeting at its speed, before its start and after its end, no further than the file. None for a still or a
    /// backwards part, nor for a part with a speed ramp (it stands still past its ends instead).
    /// </summary>
    public (double Before, double After) Borrowed(int i)
    {
        var span = Kept[i];
        if (span.Hold > 0 || span.Reversed || RampAt(i) != null)
            return (0, 0);
        var meetings = Meetings();
        double before = i > 0 ? meetings[i - 1].Seconds / 2 * span.Speed : 0, after = i < meetings.Count ? meetings[i].Seconds / 2 * span.Speed : 0;
        return (Math.Min(before, span.Start), Math.Min(after, Math.Max(0, Duration - span.End)));
    }

    /// <summary>Adds the item (on a track, in an edit with tracks), or replaces the one with its id (on the track that one was on).</summary>
    public EditProject With(EditItem item)
    {
        var items = Items.ToList();
        int i = items.FindIndex(x => x.Id == item.Id);
        if (i < 0)
            return Tracked ? Edit.Tracks.Place(this, item, item.Track == default ? null : item.Track) : this with { Items = [.. items, item] };
        items[i] = item.Track == default ? item with { Track = items[i].Track } : item;
        return this with { Items = items };
    }

    public EditProject Without(Guid id)
    {
        var without = this with { Items = Items.Where(x => x.Id != id).ToList() };
        return Tracked ? Edit.Tracks.Tidy(without) : without;
    }

    /// <summary>The parts of an item's time that are kept, in source seconds (none when it is all cut out).</summary>
    public IEnumerable<ClipSpan> Visible(EditItem item)
    {
        foreach (var kept in Kept)
        {
            double a = Math.Max(kept.Start, item.Start), b = Math.Min(kept.End, item.End);
            if (b - a > 1e-9)
                yield return new ClipSpan(a, b);
        }
    }

    /// <summary>
    /// Another video may go over the picture from <paramref name="start"/> to <paramref name="end"/> (source seconds): fewer
    /// than <see cref="VideoItem.Max"/> show at any moment of it.
    /// </summary>
    public bool CanAddVideoAt(double start, double end)
    {
        var there = Items.OfType<VideoItem>().Where(v => v.Start < end - 1e-9 && start < v.End - 1e-9).ToList();
        // The most at one moment is where one of them starts (or where the new one does).
        return there.Select(v => Math.Max(v.Start, start)).All(at => there.Count(v => v.Start <= at + 1e-9 && at < v.End - 1e-9) < VideoItem.Max);
    }

    /// <summary>
    /// Only the edit's last <paramref name="seconds"/> (a GIF, a size that takes no more): the part playing there is cut and
    /// the ones before it go; a still or a backwards part there stays whole. Added sounds keep their place in what is left.
    /// </summary>
    public EditProject KeepLast(double seconds)
    {
        double cut = OutputDuration - seconds;
        if (seconds <= 0 || cut <= 1e-9)
            return this;
        var split = SplitAt(cut);
        var pieces = split.Pieces();
        int first = 0;
        double shift = 0;
        while (first < pieces.Count - 1 && shift + pieces[first].Span.Length / pieces[first].Factor <= cut + 1e-6)
            shift += pieces[first].Span.Length / pieces[first++].Factor;
        if (first == 0)
            return split;
        var items = new List<EditItem>();
        foreach (var item in split.Items)
        {
            if (item is not SoundItem sound)
                items.Add(item); // on source time: it stays where its pictures are
            else if (sound.End > shift)
            {
                var moved = sound.Start < shift ? sound.StartingAt(shift) : sound;
                items.Add(moved with { Start = moved.Start - shift, End = moved.End - shift });
            }
        }
        return split with { Kept = split.Kept.Skip(first).ToList(), Items = items };
    }

    /// <summary>Where the pointer was while the clip was recorded (null: not known); a part's zoom can follow it.</summary>
    public PointerTrail? Pointer { get; init; }

    /// <summary>A zoomed part's area at a source moment: its own, or one of its size following the pointer.</summary>
    Rect Area(ClipSpan part, double source) =>
        part.FollowsPointer && Pointer != null ? Pointer.Follow(part.Zoom!.Value, source, Frame, Turned) : part.Zoom!.Value;

    /// <summary>The 9:16 frame the edit is written as; null: the clip's own shape.</summary>
    public FrameLayout? Frame { get; init; }
}
