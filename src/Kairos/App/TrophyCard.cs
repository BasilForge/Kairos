using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Kairos.Engine.Trophies;

namespace Kairos.App;

/// <summary>
/// The trophy card (Kairos's own drawing, in the spirit of a console's trophy pop-up): the achievement's icon, a cup in
/// the tier's colour beside "You earned a trophy", the achievement's name under it. The platinum card says so and
/// names the game. Drawn for <see cref="SaveToast.ShowCard"/> and for --render-trophy.
/// </summary>
public static class TrophyCard
{
    const float Width = 400, Height = 84, Pad = 14, IconSize = 56, Gap = 14, Cup = 15;

    /// <summary>A tier's colour: bronze, silver, gold, platinum (a cool white-blue).</summary>
    public static Color TierColor(TrophyTier tier) => tier switch
    {
        TrophyTier.Silver => Color.FromArgb(205, 212, 222),
        TrophyTier.Gold => Color.FromArgb(232, 190, 74),
        TrophyTier.Platinum => Color.FromArgb(178, 206, 236),
        _ => Color.FromArgb(205, 135, 84),
    };

    /// <param name="title">"You earned a trophy" (or the platinum's line).</param>
    /// <param name="name">The achievement's name (or the game's, for the platinum).</param>
    /// <param name="icon">The achievement's icon as RGBA (null: a cup in its place).</param>
    public static Bitmap Paint(string title, string name, TrophyTier tier, (int Width, int Height, byte[] Rgba)? icon, bool rtl, float scale)
    {
        int w = (int)(Width * scale), h = (int)(Height * scale);
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.Transparent);

        using (var card = GdiShapes.Rounded(new RectangleF(0.5f, 0.5f, w - 1, h - 1), 12 * scale))
        using (var back = new LinearGradientBrush(new RectangleF(0, 0, w, h), Color.FromArgb(246, 30, 31, 36), Color.FromArgb(246, 18, 18, 22), LinearGradientMode.Vertical))
        using (var edge = new Pen(Color.FromArgb(90, TierColor(tier)), 1.2f * scale))
        {
            g.FillPath(back, card);
            g.DrawPath(edge, card);
        }

        float pad = Pad * scale, size = IconSize * scale;
        var iconBox = new RectangleF(rtl ? w - pad - size : pad, (h - size) / 2, size, size);
        using (var round = GdiShapes.Rounded(iconBox, 7 * scale))
        {
            if (icon is { } i && Picture(i) is { } picture)
                using (picture)
                {
                    g.SetClip(round);
                    g.DrawImage(picture, iconBox);
                    g.ResetClip();
                }
            else
            {
                using var empty = new SolidBrush(Color.FromArgb(255, 44, 44, 50));
                g.FillPath(empty, round);
                DrawCup(g, tier, new RectangleF(iconBox.X + size * 0.25f, iconBox.Y + size * 0.22f, size * 0.5f, size * 0.56f));
            }
        }

        // A name in a left-to-right script (Steam's in English) keeps its order on an Arabic card: "ELDEN RING™", not "™ELDEN RING"
        if (rtl && StartsLeftToRight(name))
            name = "‎" + name + "‎";
        float textLeft = rtl ? pad : pad + size + Gap * scale, textWidth = w - pad * 2 - size - Gap * scale;
        float cup = Cup * scale;
        using var titleFont = AppFonts.Card(title, 9.5f * scale, strong: false);
        using var nameFont = AppFonts.Card(name, 11.5f * scale, strong: true);
        var format = new StringFormat(rtl ? StringFormatFlags.DirectionRightToLeft : 0)
        {
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = (rtl ? StringFormatFlags.DirectionRightToLeft : 0) | StringFormatFlags.NoWrap,
        };
        // The cup, then the title beside it on the reading side
        float titleY = h / 2f - 22 * scale;
        DrawCup(g, tier, new RectangleF(rtl ? textLeft + textWidth - cup : textLeft, titleY + 3 * scale, cup, cup));
        using (var grey = new SolidBrush(Color.FromArgb(255, 200, 196, 196)))
            g.DrawString(title, titleFont, grey, new RectangleF(rtl ? textLeft : textLeft + cup + 6 * scale, titleY, textWidth - cup - 6 * scale, 22 * scale), format);
        using (var white = new SolidBrush(Color.FromArgb(255, 248, 246, 246)))
            g.DrawString(name, nameFont, white, new RectangleF(textLeft, h / 2f + 1 * scale, textWidth, 26 * scale), format);
        return bmp;
    }

    /// <summary>The first letter is of a left-to-right script (none of Hebrew's or Arabic's).</summary>
    internal static bool StartsLeftToRight(string text)
    {
        foreach (char c in text)
            if (char.IsLetter(c))
                return c is not ((>= '֐' and <= 'ࣿ') or (>= 'יִ' and <= '﷿') or (>= 'ﹰ' and <= '﻿'));
        return false;
    }

    /// <summary>A trophy cup in the tier's colour inside <paramref name="box"/>: a bowl, two handles, a stem and a base.</summary>
    static void DrawCup(Graphics g, TrophyTier tier, RectangleF box)
    {
        Color color = TierColor(tier);
        float x = box.X, y = box.Y, w = box.Width, hh = box.Height;
        static Color Mix(Color a, Color b, float k) => Color.FromArgb((int)(a.R + (b.R - a.R) * k), (int)(a.G + (b.G - a.G) * k), (int)(a.B + (b.B - a.B) * k));
        using var fill = new LinearGradientBrush(box, Mix(color, Color.White, 0.35f), Mix(color, Color.Black, 0.2f), LinearGradientMode.Vertical);
        using var bowl = new GraphicsPath();
        bowl.AddLine(x + w * 0.18f, y, x + w * 0.82f, y);
        bowl.AddBezier(x + w * 0.82f, y, x + w * 0.82f, y + hh * 0.45f, x + w * 0.66f, y + hh * 0.58f, x + w * 0.5f, y + hh * 0.58f);
        bowl.AddBezier(x + w * 0.5f, y + hh * 0.58f, x + w * 0.34f, y + hh * 0.58f, x + w * 0.18f, y + hh * 0.45f, x + w * 0.18f, y);
        bowl.CloseFigure();
        g.FillPath(fill, bowl);
        using (var handle = new Pen(color, Math.Max(1f, w * 0.08f)))
        {
            g.DrawArc(handle, x, y + hh * 0.06f, w * 0.3f, hh * 0.3f, 90, 180);
            g.DrawArc(handle, x + w * 0.7f, y + hh * 0.06f, w * 0.3f, hh * 0.3f, 270, 180);
        }
        g.FillRectangle(fill, x + w * 0.44f, y + hh * 0.56f, w * 0.12f, hh * 0.22f);
        using var foot = GdiShapes.Rounded(new RectangleF(x + w * 0.26f, y + hh * 0.78f, w * 0.48f, hh * 0.2f), hh * 0.05f);
        g.FillPath(fill, foot);
    }

    /// <summary>Steam's RGBA icon as a bitmap (GDI+ wants BGRA).</summary>
    internal static Bitmap? Picture((int Width, int Height, byte[] Rgba) icon)
    {
        var (w, h, rgba) = icon;
        if (w <= 0 || h <= 0 || rgba.Length < w * h * 4)
            return null;
        var bgra = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
            (bgra[i * 4], bgra[i * 4 + 1], bgra[i * 4 + 2], bgra[i * 4 + 3]) = (rgba[i * 4 + 2], rgba[i * 4 + 1], rgba[i * 4], rgba[i * 4 + 3]);
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        for (int row = 0; row < h; row++)
            Marshal.Copy(bgra, row * w * 4, data.Scan0 + row * data.Stride, w * 4);
        bmp.UnlockBits(data);
        return bmp;
    }

    /// <summary>An unlock's icon from the helper's line, when it came with one.</summary>
    public static (int Width, int Height, byte[] Rgba)? IconOf(TrophyLine line)
    {
        if (line.Icon == null || line.IconWidth <= 0 || line.IconHeight <= 0)
            return null;
        try
        {
            return (line.IconWidth, line.IconHeight, Convert.FromBase64String(line.Icon));
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
