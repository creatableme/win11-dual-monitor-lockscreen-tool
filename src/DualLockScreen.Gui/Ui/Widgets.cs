using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace DualLockScreen.Ui;

/// <summary>
/// 极简按钮：实心深灰主按钮、细描边次按钮、无边框文字按钮。
/// 主界面只保留一个实心按钮（应用），其余操作都用文字样式。
/// </summary>
internal class RoundedButton : Button
{
    private bool _hover;
    private bool _filled = true;

    public RoundedButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        BackColor = UiTheme.Surface;
        Font = UiTheme.ButtonFont;
        Cursor = Cursors.Hand;
        Height = 38;
        UseVisualStyleBackColor = false;
    }

    [DefaultValue(true)]
    public bool Filled
    {
        get => _filled;
        set { _filled = value; Invalidate(); }
    }

    [DefaultValue(8)]
    public int CornerRadius { get; set; } = 8;

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        Graphics g = pevent.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
        int radius = Math.Max(2, (int)Math.Round(CornerRadius * DeviceDpi / 96.0));
        using GraphicsPath path = UiTheme.RoundedRect(bounds, radius);

        Color fill;
        Color textColor;
        Color? border = null;

        if (_filled)
        {
            fill = Enabled
                ? (_hover ? UiTheme.AccentHover : UiTheme.Accent)
                : Color.FromArgb(229, 231, 235);
            textColor = Enabled ? Color.White : UiTheme.Idle;
        }
        else
        {
            fill = Enabled && _hover ? UiTheme.AccentSoft : UiTheme.Surface;
            textColor = Enabled ? UiTheme.Text : UiTheme.Idle;
            border = Enabled ? UiTheme.Border : Color.FromArgb(235, 238, 243);
        }

        using (var brush = new SolidBrush(fill))
        {
            g.FillPath(brush, path);
        }

        if (border is Color borderColor)
        {
            using var pen = new Pen(borderColor);
            g.DrawPath(pen, path);
        }

        TextRenderer.DrawText(g, Text, Font, bounds, textColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }
}

/// <summary>纯文字次要操作：没有按钮边框和底色，悬停时才出现浅灰圆角。</summary>
internal class TextAction : Control
{
    private bool _hover;

    public TextAction()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Font = UiTheme.Link;
        ForeColor = UiTheme.Subtle;
        Cursor = Cursors.Hand;
        Size = new Size(92, 38);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

        if (_hover && Enabled)
        {
            double scale = DeviceDpi / 96.0;
            var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            using GraphicsPath path = UiTheme.RoundedRect(bounds, Math.Max(3, (int)Math.Round(8 * scale)));
            using var brush = new SolidBrush(Color.FromArgb(243, 244, 246));
            e.Graphics.FillPath(brush, path);
        }

        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle,
            Enabled ? ForeColor : UiTheme.Idle,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }
}

/// <summary>折叠入口：文字 + 自绘细箭头，整块区域都可点击，跨 DPI 不会像 LinkLabel 那样错位。</summary>
internal class DisclosureAction : Control
{
    private bool _hover;
    private bool _expanded;

    public DisclosureAction()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Font = UiTheme.Link;
        ForeColor = UiTheme.Text;
        Cursor = Cursors.Hand;
        Size = new Size(96, 38);
    }

    /// <summary>true 时箭头朝上，表示可以收起。</summary>
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Expanded
    {
        get => _expanded;
        set { _expanded = value; Invalidate(); }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        double scale = DeviceDpi / 96.0;

        if (_hover && Enabled)
        {
            var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            using GraphicsPath path = UiTheme.RoundedRect(bounds, Math.Max(3, (int)Math.Round(8 * scale)));
            using var brush = new SolidBrush(Color.FromArgb(243, 244, 246));
            g.FillPath(brush, path);
        }

        Size textSize = TextRenderer.MeasureText(Text, Font);
        const int textLeft = 2;
        var textRect = new Rectangle(textLeft, 0, Math.Max(1, textSize.Width + 2), Height);
        TextRenderer.DrawText(g, Text, Font, textRect,
            Enabled ? ForeColor : UiTheme.Idle,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

        int chevronWidth = Math.Max(6, (int)Math.Round(8 * scale));
        int chevronHeight = Math.Max(3, (int)Math.Round(4 * scale));
        int x = textLeft + textSize.Width + (int)Math.Round(6 * scale);
        int centerY = Height / 2;
        using var pen = new Pen(Enabled ? ForeColor : UiTheme.Idle, Math.Max(1f, (float)(1.4 * scale)));
        if (_expanded)
        {
            g.DrawLines(pen, new[]
            {
                new Point(x, centerY + chevronHeight / 2),
                new Point(x + chevronWidth / 2, centerY - chevronHeight / 2),
                new Point(x + chevronWidth, centerY + chevronHeight / 2),
            });
        }
        else
        {
            g.DrawLines(pen, new[]
            {
                new Point(x, centerY - chevronHeight / 2),
                new Point(x + chevronWidth / 2, centerY + chevronHeight / 2),
                new Point(x + chevronWidth, centerY - chevronHeight / 2),
            });
        }
    }
}

/// <summary>状态圆点：小实心点，不带外圈，配合顶部状态文字使用。</summary>
internal class StatusDot : Control
{
    private Core.StatusTone _tone = Core.StatusTone.Idle;

    public StatusDot()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Size = new Size(10, 10);
    }

    [DefaultValue(Core.StatusTone.Idle)]
    public Core.StatusTone Tone
    {
        get => _tone;
        set { _tone = value; Invalidate(); }
    }

    public void SetTone(Core.StatusTone tone)
    {
        Tone = tone;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(UiTheme.ToneColor(_tone));
        e.Graphics.FillEllipse(brush, 0, 0, Width - 1, Height - 1);
    }
}
