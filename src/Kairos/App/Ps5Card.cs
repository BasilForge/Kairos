using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using Kairos.Engine.Trophies;

namespace Kairos.App;

/// <summary>
/// The PS5 trophy card as Steam Achievement Notifier's "ps5" preset draws it with the settings the theme came from
/// (scale 230 %, title 125 %, trophy 150 %, six seconds), from <see cref="TrophyTheme"/>'s files: the moving background,
/// the achievement's icon fading in, the tier's trophy before the name, "Achievement unlocked" under it; the platinum's
/// own icon and words. It slides in from the right and back out, 25 points from the screen's top and right edges.
/// Sizes are its page's, measured in a browser, in points.
/// </summary>
public sealed class Ps5Card : ToastFilm
{
    const float CardWidth = 690, CardHeight = 115, Radius = 25 / 4f * 2.3f, Edge = 25;
    /// <summary>The card comes from an eighth and a half of its width to the right; its words from 5 % of theirs.</summary>
    const float Slide = CardWidth / 8.5f, WordsSlide = 462.73f * 0.05f;
    const double Shown = 6, Move = 0.4, IconFade = 1.0;
    static readonly RectangleF IconBox = new(24.3f, 24.3f, 66.5f, 66.5f);
    /// <summary>The trophy's middle and height (it keeps its own shape).</summary>
    const float CupX = 121.23f, CupY = 33.0f, CupHeight = 32.74f;
    const float TitleSize = 31.1875f, WordsSize = 24.95f, LinePitch = 29.94f;
    const float TitleTop = 11.98f, WordsTop = 66.33f, WordsLeft = 115, TitleLeftAfterCup = 139.94f, TitleWidthAfterCup = 437.8f, WordsWidth = 462.73f;

    readonly TrophyTheme _theme;
    readonly float _s;
    readonly int _cardW, _cardH, _edge;
    readonly Bitmap _frame, _words, _back;
    readonly Bitmap? _icon;
    readonly bool _platinum;
    readonly GifClock _backClock;
    readonly GifClock? _iconClock;
    int _backShown = -1;
    /// <summary>What the last picture was drawn with: its place, the words', the frames shown and the icon's opacity.</summary>
    (int X, int WordsX, int Back, int Icon, int IconAlpha) _drawn = (int.MinValue, 0, 0, 0, 0);

    /// <param name="scale">The monitor's (1 at 96 dpi).</param>
    public Ps5Card(TrophyTheme theme, TrophyShown trophy, float scale)
    {
        _theme = theme;
        _s = scale;
        _platinum = trophy.Tier == TrophyTier.Platinum;
        _cardW = (int)Math.Round(CardWidth * scale);
        _cardH = (int)Math.Round(CardHeight * scale);
        _edge = (int)Math.Round(Edge * scale);
        // To the screen's right edge: what slides past it is cut there, as on the page
        _frame = new Bitmap(_cardW + _edge, _cardH, PixelFormat.Format32bppPArgb);
        _back = new Bitmap(_cardW, _cardH, PixelFormat.Format32bppPArgb);
        _backClock = new GifClock(theme.Background);
        if (_platinum && theme.PlatinumIcon != null)
            _iconClock = new GifClock(theme.PlatinumIcon);
        else if (!_platinum && trophy.Icon is { } icon)
            _icon = TrophyCard.Picture(icon);
        Image? cup = _platinum ? null : theme.Cups[Math.Clamp((int)trophy.Tier, 0, 2)];
        _words = PaintWords(_platinum ? theme.Names.Congrats : trophy.Name, _platinum ? theme.Names.AllUnlocked : theme.Names.Unlocked,
            cup, _icon == null && _iconClock == null ? cup : null);
    }

    public override double Seconds => Shown;

    public override Rectangle Place(Rectangle monitor) =>
        new(monitor.Right - _frame.Width, monitor.Top + _edge, _frame.Width, _frame.Height);

    /// <summary>How far right the card is (points) and how opaque (0..1), <paramref name="t"/> seconds in.</summary>
    public static (float Right, double Opacity) Motion(double t)
    {
        if (t < Move)
        {
            double k = Ease(t / Move);
            return ((float)(Slide * (1 - k)), k);
        }
        if (t < Shown - Move)
            return (0, 1);
        double leaving = Ease(Math.Min(1, (t - (Shown - Move)) / Move));
        return ((float)(Slide * leaving), 1 - leaving);
    }

    public override Bitmap Frame(double t, out byte alpha)
    {
        var (right, opacity) = Motion(t);
        alpha = (byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255);
        int x = (int)Math.Round(right * _s);
        double iconOpacity = Ease(Math.Min(1, t / IconFade));
        int wordsX = x + (int)Math.Round((t < Move ? WordsSlide * (1 - t / Move) : 0) * _s);
        // Held in place (most of its 6 s): the picture drawn last is this one, never drawn and sent over the game again
        var drawn = (x, wordsX, _backClock.Show(t), _iconClock?.Show(t) ?? 0, (int)Math.Round(iconOpacity * 255));
        Changed = drawn != _drawn;
        if (!Changed)
            return _frame;
        _drawn = drawn;
        using var g = Graphics.FromImage(_frame);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        // Layers drawn pixel for pixel (resampled, they would blur); only the icon is scaled
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;

        // The background, its frame for this moment, in the card's round corners
        DrawBackground(t);
        using (var card = GdiShapes.Rounded(new RectangleF(x, 0, _cardW, _cardH), Radius * _s))
        using (var brush = new TextureBrush(_back, WrapMode.Clamp))
        {
            brush.TranslateTransform(x, 0);
            g.FillPath(brush, card);
        }

        // The icon fades in over a second
        var box = new RectangleF(x + IconBox.X * _s, IconBox.Y * _s, IconBox.Width * _s, IconBox.Height * _s);
        Image? icon = _icon;
        if (_iconClock != null)
        {
            _iconClock.Show(t);
            icon = _theme.PlatinumIcon;
        }
        if (icon != null && iconOpacity > 0)
        {
            using var faded = new ImageAttributes();
            faded.SetColorMatrix(new ColorMatrix { Matrix33 = (float)iconOpacity });
            faded.SetWrapMode(WrapMode.TileFlipXY); // no dark seam at the scaled picture's edges
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(icon, Rectangle.Round(box), 0, 0, icon.Width, icon.Height, GraphicsUnit.Pixel, faded);
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
        }

        // The words come in a little way from the right, evenly, while the card slides
        g.SetClip(new Rectangle(x, 0, _cardW, _cardH));
        g.DrawImage(_words, wordsX, 0, _words.Width, _words.Height);
        return _frame;
    }

    /// <summary>The background's frame for <paramref name="t"/>, drawn as CSS "cover" does into the card.</summary>
    void DrawBackground(double t)
    {
        int index = _backClock.Show(t);
        if (index == _backShown)
            return;
        _backShown = index;
        var image = _theme.Background;
        float cover = Math.Max(_cardW / (float)image.Width, _cardH / (float)image.Height);
        float w = image.Width * cover, h = image.Height * cover;
        using var g = Graphics.FromImage(_back);
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingMode = CompositingMode.SourceCopy;
        g.DrawImage(image, new RectangleF((_cardW - w) / 2, (_cardH - h) / 2, w, h));
    }

    /// <summary>The words and the trophy before the name, once, on a clear layer the card's size.</summary>
    /// <param name="inIcon">A picture for the icon's place when there is no icon (the sample): the tier's trophy.</param>
    Bitmap PaintWords(string title, string words, Image? cup, Image? inIcon)
    {
        var layer = new Bitmap(_cardW, _cardH, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(layer);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        float s = _s;
        if (cup != null)
        {
            float h = CupHeight * s, w = h * cup.Width / cup.Height;
            g.DrawImage(cup, new RectangleF(CupX * s - w / 2, CupY * s - h / 2, w, h));
        }
        if (inIcon != null)
        {
            float h = IconBox.Height * 0.7f * s, w = h * inIcon.Width / inIcon.Height;
            g.DrawImage(inIcon, new RectangleF((IconBox.X + IconBox.Width / 2) * s - w / 2, (IconBox.Y + IconBox.Height / 2) * s - h / 2, w, h));
        }

        using var titleFont = FontFor(title, _theme.Title, TitleSize * s);
        using var wordsFont = FontFor(words, _theme.Text, WordsSize * s);
        float left = (cup != null ? TitleLeftAfterCup : WordsLeft) * s, width = (cup != null ? TitleWidthAfterCup : WordsWidth) * s;
        var lines = Lines(g, title, titleFont, width, 2);
        // Two lines of name: it grows up and the words under it down, as the page centres them
        float extra = (lines.Count - 1) * LinePitch * s;
        // The browser's letters stand fuller than GDI+'s: their outlines widened a little, drawn four times over and
        // brought down (GDI+ never draws a line under a pixel wide)
        const int Over = 4;
        using var big = new Bitmap(_cardW * Over, _cardH * Over, PixelFormat.Format32bppPArgb);
        using (var t = Graphics.FromImage(big))
        using (var shapes = new GraphicsPath())
        using (var white = new SolidBrush(Color.White))
        using (var edge = new Pen(Color.White, TextStroke * s) { LineJoin = LineJoin.Round })
        {
            t.SmoothingMode = SmoothingMode.AntiAlias;
            t.ScaleTransform(Over, Over);
            var format = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.EllipsisWord, FormatFlags = StringFormatFlags.NoWrap };
            void Write(string line, Font font, float x, float y, float w) =>
                shapes.AddString(line, font.FontFamily, (int)font.Style, font.Size, new RectangleF(x, y, w, font.GetHeight(t) * 1.2f), format);
            for (int i = 0; i < lines.Count; i++)
                Write(lines[i], titleFont, left, TitleTop * s - extra / 2 + i * LinePitch * s, width);
            Write(words, wordsFont, WordsLeft * s, WordsTop * s + extra / 2, WordsWidth * s);
            t.FillPath(white, shapes);
            t.DrawPath(edge, shapes);
        }
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(big, 0, 0, _cardW, _cardH);
        return layer;
    }

    /// <summary>How much wider the letters' outlines are drawn (points), to stand as full as the browser's (side by side with its pictures).</summary>
    const float TextStroke = 0.5f;

    /// <summary>
    /// The text broken at spaces into lines no wider than <paramref name="width"/>, at most <paramref name="max"/> (the last
    /// holds the rest, cut with "…" when drawn).
    /// </summary>
    internal static List<string> Lines(Graphics g, string text, Font font, float width, int max)
    {
        var lines = new List<string>();
        string line = "";
        foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string longer = line.Length == 0 ? word : line + " " + word;
            if (line.Length == 0 || g.MeasureString(longer, font, PointF.Empty, StringFormat.GenericTypographic).Width <= width)
                line = longer;
            else
            {
                lines.Add(line);
                line = word;
            }
        }
        lines.Add(line);
        if (lines.Count > max)
            lines = [.. lines.Take(max - 1), string.Join(' ', lines.Skip(max - 1))];
        return lines;
    }

    /// <summary>
    /// The theme's font at <paramref name="pixels"/>, or the window's card font for a script it does not write (a name in
    /// Arabic or Chinese: its letters are Latin, Greek and Cyrillic).
    /// </summary>
    static Font FontFor(string text, FontFamily family, float pixels)
    {
        if (text.All(c => c < 0x0530 || c is (>= 'Ḁ' and <= 'ỿ') or (>= ' ' and <= '⋿')))
            return new Font(family, pixels, FontStyle.Regular, GraphicsUnit.Pixel);
        using var other = AppFonts.Card(text, 10, strong: false);
        return new Font(other.FontFamily, pixels, FontStyle.Regular, GraphicsUnit.Pixel);
    }

    /// <summary>CSS's "ease" (cubic-bezier(0.25, 0.1, 0.25, 1)) at <paramref name="x"/> 0..1.</summary>
    public static double Ease(double x)
    {
        if (x <= 0)
            return 0;
        if (x >= 1)
            return 1;
        static double Curve(double t, double p1, double p2) => 3 * (1 - t) * (1 - t) * t * p1 + 3 * (1 - t) * t * t * p2 + t * t * t;
        double lo = 0, hi = 1;
        for (int i = 0; i < 30; i++)
        {
            double mid = (lo + hi) / 2;
            if (Curve(mid, 0.25, 0.25) < x)
                lo = mid;
            else
                hi = mid;
        }
        return Curve((lo + hi) / 2, 0.1, 1);
    }

    public override void Dispose()
    {
        _frame.Dispose();
        _back.Dispose();
        _words.Dispose();
        _icon?.Dispose();
    }

    /// <summary>An animated GIF's frame for a moment, from its own frame times (as a browser plays it, looping).</summary>
    sealed class GifClock
    {
        readonly Image _image;
        readonly int[] _ends;
        int _shown = -1;

        public GifClock(Image image)
        {
            _image = image;
            int count = image.FrameDimensionsList.Contains(FrameDimension.Time.Guid) ? image.GetFrameCount(FrameDimension.Time) : 1;
            _ends = new int[count];
            byte[]? delays = image.PropertyIdList.Contains(0x5100) ? image.GetPropertyItem(0x5100)?.Value : null;
            int end = 0;
            for (int i = 0; i < count; i++)
            {
                int centis = delays != null && delays.Length >= (i + 1) * 4 ? BitConverter.ToInt32(delays, i * 4) : 10;
                end += centis <= 1 ? 100 : centis * 10; // browsers play 0 and 10 ms frames at 100 ms
                _ends[i] = end;
            }
        }

        /// <summary>Makes the frame at <paramref name="t"/> seconds the image's own; its number.</summary>
        public int Show(double t)
        {
            int ms = (int)(t * 1000) % _ends[^1];
            int index = Array.BinarySearch(_ends, ms + 1);
            index = index < 0 ? ~index : index;
            index = Math.Min(index, _ends.Length - 1);
            if (index != _shown && _ends.Length > 1)
                _image.SelectActiveFrame(FrameDimension.Time, index);
            _shown = index;
            return index;
        }
    }
}
