using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace DualLockScreen.Ui;

/// <summary>白色圆角卡片，左上角带标题与右侧说明。</summary>
internal class CardPanel : Panel
{
    private string _header = string.Empty;
    private string _headerHint = string.Empty;

    public CardPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Background;
        Padding = new Padding(16, 42, 16, 10);
    }

    [DefaultValue("")]
    public string Header
    {
        get => _header;
        set { _header = value; Invalidate(); }
    }

    [DefaultValue("")]
    public string HeaderHint
    {
        get => _headerHint;
        set { _headerHint = value; Invalidate(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var card = new Rectangle(0, 0, Width - 1, Height - 1);
        using (GraphicsPath path = UiTheme.RoundedRect(card, 12))
        {
            using var fill = new SolidBrush(UiTheme.Surface);
            g.FillPath(fill, path);
            using var pen = new Pen(UiTheme.Border);
            g.DrawPath(pen, path);
        }

        int left = Padding.Left;
        int top = 8;
        TextRenderer.DrawText(g, Header, UiTheme.CardHeader, new Point(left, top), UiTheme.Text, TextFormatFlags.NoPadding);

        if (!string.IsNullOrEmpty(HeaderHint))
        {
            TextRenderer.DrawText(g, HeaderHint, UiTheme.Small,
                new Point(left, top + 18), UiTheme.Muted, TextFormatFlags.NoPadding);
        }
    }
}

/// <summary>圆角按钮：主按钮为实心强调色，次按钮为描边样式。</summary>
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
        using GraphicsPath path = UiTheme.RoundedRect(bounds, CornerRadius);

        Color fill = _filled
            ? (_hover ? UiTheme.AccentHover : UiTheme.Accent)
            : (_hover ? Color.FromArgb(248, 250, 252) : UiTheme.Surface);
        Color textColor = _filled ? Color.White : UiTheme.Text;

        if (!Enabled)
        {
            fill = _filled ? Color.FromArgb(191, 203, 219) : UiTheme.Surface;
            textColor = _filled ? Color.White : UiTheme.Idle;
        }

        using (var brush = new SolidBrush(fill))
        {
            g.FillPath(brush, path);
        }

        if (!_filled)
        {
            using var pen = new Pen(Enabled ? UiTheme.Border : Color.FromArgb(235, 238, 243));
            g.DrawPath(pen, path);
        }

        TextRenderer.DrawText(g, Text, Font, bounds, textColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }
}

/// <summary>状态圆点。</summary>
internal class StatusDot : Control
{
    private Core.StatusTone _tone = Core.StatusTone.Idle;

    public StatusDot()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Size = new Size(14, 14);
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
        var color = UiTheme.ToneColor(_tone);
        using var halo = new SolidBrush(Color.FromArgb(40, color));
        e.Graphics.FillEllipse(halo, 0, 0, Width - 1, Height - 1);
        using var core = new SolidBrush(color);
        e.Graphics.FillEllipse(core, 3, 3, Width - 7, Height - 7);
    }
}
