using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LibertyCore.GmTool;

/// <summary>
/// Ornate dark-obsidian Solisium card container with gold hairline border and section header.
/// </summary>
internal sealed class TlPanel : Panel
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SectionTitle { get; set; } = string.Empty;

    public TlPanel()
    {
        DoubleBuffered = true;
        BackColor = TlTheme.BgCard;
        Padding = new Padding(12, 30, 12, 10);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var outer = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = TlTheme.CreateChamferedPath(outer, 7);
        using var fill = new LinearGradientBrush(outer, TlTheme.BgCardElevated, TlTheme.BgCard, LinearGradientMode.Vertical);
        g.FillPath(fill, path);

        using var borderPen = new Pen(TlTheme.GoldDim, 1f);
        g.DrawPath(borderPen, path);

        if (!string.IsNullOrWhiteSpace(SectionTitle))
        {
            using Font titleFont = TlTheme.CreateHeaderFont(8.5f, FontStyle.Bold);
            using var goldBrush = new SolidBrush(TlTheme.GoldBright);
            g.DrawString(SectionTitle.ToUpperInvariant(), titleFont, goldBrush, 12, 8);

            using var divPen = new Pen(Color.FromArgb(110, TlTheme.GoldAntique), 1f);
            g.DrawLine(divPen, 12, 26, Width - 12, 26);

            // Center diamond ornament on divider
            int midX = Width / 2;
            using var diamondBrush = new SolidBrush(TlTheme.GoldBright);
            g.FillPolygon(diamondBrush,
            [
                new Point(midX, 23),
                new Point(midX + 3, 26),
                new Point(midX, 29),
                new Point(midX - 3, 26)
            ]);
        }
    }
}

/// <summary>
/// Owner-drawn dark-metal button with burnished gold bevels, Astral teal hover glow, and active-gate indicator.
/// </summary>
internal sealed class TlButton : Control
{
    private bool _hovered;
    private bool _pressed;
    private bool _isActiveGate;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsActiveGate
    {
        get => _isActiveGate;
        set
        {
            if (_isActiveGate != value)
            {
                _isActiveGate = value;
                Invalidate();
            }
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color AccentColor { get; set; } = TlTheme.AstralTeal;

    public TlButton()
    {
        DoubleBuffered = true;
        Cursor = Cursors.Hand;
        Font = TlTheme.CreateUiFont(8.75f, FontStyle.Bold);
        ForeColor = TlTheme.TextPrimary;
        Height = 32;
    }

    protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hovered = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = TlTheme.CreateChamferedPath(rect, 5);

        Color topColor = _pressed
            ? ColorTranslator.FromHtml("#0E131D")
            : _hovered
                ? ColorTranslator.FromHtml("#243044")
                : ColorTranslator.FromHtml("#1D2534");
        Color botColor = _pressed
            ? ColorTranslator.FromHtml("#151C29")
            : ColorTranslator.FromHtml("#111622");

        using (var bg = new LinearGradientBrush(rect, topColor, botColor, LinearGradientMode.Vertical))
        {
            g.FillPath(bg, path);
        }

        Color borderColor = _isActiveGate
            ? AccentColor
            : _hovered
                ? TlTheme.GoldBright
                : TlTheme.GoldAntique;

        using (var pen = new Pen(borderColor, _isActiveGate ? 1.5f : 1f))
        {
            g.DrawPath(pen, path);
        }

        if (_hovered || _isActiveGate)
        {
            var inner = Rectangle.Inflate(rect, -2, -2);
            using var innerPath = TlTheme.CreateChamferedPath(inner, 4);
            using var glowPen = new Pen(Color.FromArgb(_isActiveGate ? 115 : 70, AccentColor), 1f);
            g.DrawPath(glowPen, innerPath);
        }

        if (_isActiveGate)
        {
            using var badgeBrush = new SolidBrush(AccentColor);
            int cy = Height / 2;
            g.FillPolygon(badgeBrush,
            [
                new Point(11, cy - 4),
                new Point(15, cy),
                new Point(11, cy + 4),
                new Point(7, cy)
            ]);
        }

        var textRect = _isActiveGate ? new Rectangle(18, 0, Width - 22, Height) : new Rectangle(6, 0, Width - 12, Height);
        TextRenderer.DrawText(
            g,
            Text,
            Font,
            textRect,
            _isActiveGate ? AccentColor : (_hovered ? Color.White : ForeColor),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>
/// Custom Throne and Liberty diamond-track toggle switch for GM flags.
/// </summary>
internal sealed class TlToggle : Control
{
    private bool _checked;
    private bool _hovered;

    public event EventHandler? CheckedChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked != value)
            {
                _checked = value;
                Invalidate();
            }
        }
    }

    public TlToggle()
    {
        DoubleBuffered = true;
        Cursor = Cursors.Hand;
        Font = TlTheme.CreateUiFont(8.75f, FontStyle.Regular);
        ForeColor = TlTheme.TextPrimary;
        Height = 28;
    }

    protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        CheckedChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var labelRect = new Rectangle(4, 0, Width - 62, Height);
        TextRenderer.DrawText(
            g,
            Text,
            Font,
            labelRect,
            _checked ? TlTheme.TextPrimary : TlTheme.TextSecondary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

        var track = new Rectangle(Width - 52, (Height - 18) / 2, 46, 18);
        using var trackPath = TlTheme.CreateChamferedPath(track, 5);
        using (var trackBrush = new SolidBrush(_checked ? Color.FromArgb(45, TlTheme.AstralTeal) : TlTheme.BgInput))
        {
            g.FillPath(trackBrush, trackPath);
        }

        using (var trackPen = new Pen(_checked ? TlTheme.AstralTeal : (_hovered ? TlTheme.GoldBright : TlTheme.GoldDim), 1f))
        {
            g.DrawPath(trackPen, trackPath);
        }

        int knobX = _checked ? track.Right - 16 : track.Left + 4;
        var knob = new Rectangle(knobX, track.Top + 3, 12, 12);
        using var knobBrush = new SolidBrush(_checked ? TlTheme.AstralCyan : TlTheme.GoldAntique);
        g.FillPolygon(knobBrush,
        [
            new Point(knob.Left + 6, knob.Top),
            new Point(knob.Right, knob.Top + 6),
            new Point(knob.Left + 6, knob.Bottom),
            new Point(knob.Left, knob.Top + 6)
        ]);
    }
}

/// <summary>
/// Custom beveled HUD HP/MP vital bar styled after Throne and Liberty's unit frame.
/// </summary>
internal sealed class TlVitalBar : Control
{
    private int _current;
    private int _maximum = 100;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Label { get; set; } = "HP";

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color FillDark { get; set; } = TlTheme.HpDark;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color FillBright { get; set; } = TlTheme.HpBright;

    public TlVitalBar()
    {
        DoubleBuffered = true;
        Height = 22;
        Font = TlTheme.CreateMonoFont(8.5f, FontStyle.Bold);
    }

    public void SetValues(int current, int maximum)
    {
        int clampedMax = Math.Max(1, maximum);
        int clampedCur = Math.Clamp(current, 0, clampedMax);
        if (_current != clampedCur || _maximum != clampedMax)
        {
            _current = clampedCur;
            _maximum = clampedMax;
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = TlTheme.CreateChamferedPath(rect, 4);
        using (var bg = new SolidBrush(TlTheme.BgInput))
        {
            g.FillPath(bg, path);
        }

        float ratio = _maximum > 0 ? Math.Clamp((float)_current / _maximum, 0f, 1f) : 0f;
        int fillWidth = (int)Math.Round((Width - 4) * ratio);
        if (fillWidth > 2)
        {
            var fillRect = new Rectangle(2, 2, fillWidth, Height - 4);
            using var fillBrush = new LinearGradientBrush(fillRect, FillDark, FillBright, LinearGradientMode.Horizontal);
            g.FillRectangle(fillBrush, fillRect);

            var glossRect = new Rectangle(2, 2, fillWidth, (Height - 4) / 2);
            using var glossBrush = new SolidBrush(Color.FromArgb(45, Color.White));
            g.FillRectangle(glossBrush, glossRect);
        }

        using (var border = new Pen(TlTheme.GoldAntique, 1f))
        {
            g.DrawPath(border, path);
        }

        string caption = $"{Label}  {_current} / {_maximum}";
        TextRenderer.DrawText(
            g,
            caption,
            Font,
            rect,
            Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}
