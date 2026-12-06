using System.Drawing;
using System.Drawing.Drawing2D;

namespace LibertyCore.GmTool;

/// <summary>
/// Bespoke Throne and Liberty / Solisium visual theme palette and typography.
/// </summary>
internal static class TlTheme
{
    public static readonly Color BgObsidian = ColorTranslator.FromHtml("#0D1017");
    public static readonly Color BgCard = ColorTranslator.FromHtml("#141923");
    public static readonly Color BgCardElevated = ColorTranslator.FromHtml("#1B2230");
    public static readonly Color BgInput = ColorTranslator.FromHtml("#0A0D13");

    public static readonly Color GoldBright = ColorTranslator.FromHtml("#C8A45D");
    public static readonly Color GoldAntique = ColorTranslator.FromHtml("#8C6D32");
    public static readonly Color GoldDim = ColorTranslator.FromHtml("#4A3B1E");

    public static readonly Color AstralCyan = ColorTranslator.FromHtml("#38BDF8");
    public static readonly Color AstralTeal = ColorTranslator.FromHtml("#2DD4BF");

    public static readonly Color HpDark = ColorTranslator.FromHtml("#B91C1C");
    public static readonly Color HpBright = ColorTranslator.FromHtml("#EF4444");
    public static readonly Color MpDark = ColorTranslator.FromHtml("#1D4ED8");
    public static readonly Color MpBright = ColorTranslator.FromHtml("#3B82F6");

    public static readonly Color TextPrimary = ColorTranslator.FromHtml("#F1ECE1");
    public static readonly Color TextSecondary = ColorTranslator.FromHtml("#9AA4B6");
    public static readonly Color TextMuted = ColorTranslator.FromHtml("#647084");

    public static Font CreateHeaderFont(float size, FontStyle style = FontStyle.Bold)
    {
        try
        {
            using var probe = new FontFamily("Cinzel");
            return new Font(probe, size, style, GraphicsUnit.Point);
        }
        catch
        {
            return new Font("Georgia", size, style, GraphicsUnit.Point);
        }
    }

    public static Font CreateUiFont(float size, FontStyle style = FontStyle.Regular) =>
        new("Segoe UI", size, style, GraphicsUnit.Point);

    public static Font CreateMonoFont(float size, FontStyle style = FontStyle.Regular) =>
        new("Consolas", size, style, GraphicsUnit.Point);

    public static GraphicsPath CreateChamferedPath(Rectangle rect, int chamfer)
    {
        var path = new GraphicsPath();
        int c = Math.Min(chamfer, Math.Min(rect.Width / 2, rect.Height / 2));
        path.AddPolygon(
        [
            new Point(rect.Left + c, rect.Top),
            new Point(rect.Right - c, rect.Top),
            new Point(rect.Right, rect.Top + c),
            new Point(rect.Right, rect.Bottom - c),
            new Point(rect.Right - c, rect.Bottom),
            new Point(rect.Left + c, rect.Bottom),
            new Point(rect.Left, rect.Bottom - c),
            new Point(rect.Left, rect.Top + c)
        ]);
        path.CloseFigure();
        return path;
    }

    public static void DrawCornerDiamonds(Graphics g, Rectangle rect, Color color, int size = 4)
    {
        using var brush = new SolidBrush(color);
        Point[] centers =
        [
            new(rect.Left + size + 2, rect.Top + size + 2),
            new(rect.Right - size - 2, rect.Top + size + 2),
            new(rect.Left + size + 2, rect.Bottom - size - 2),
            new(rect.Right - size - 2, rect.Bottom - size - 2)
        ];

        foreach (Point c in centers)
        {
            g.FillPolygon(brush,
            [
                new Point(c.X, c.Y - size),
                new Point(c.X + size, c.Y),
                new Point(c.X, c.Y + size),
                new Point(c.X - size, c.Y)
            ]);
        }
    }
}
