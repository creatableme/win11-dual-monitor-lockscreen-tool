using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace DualLockScreen.Ui;

/// <summary>
/// 白色圆角卡片。标题与说明用真实 Label 排布（随 DPI 自动缩放、不会互相压住），
/// 内容通过 <see cref="AddRow"/> 逐行加入，卡片高度由内容决定。
/// </summary>
internal class CardPanel : TableLayoutPanel
{
    private readonly Label _titleLabel = new();
    private readonly Label _hintLabel = new();
    private readonly TableLayoutPanel _headerPanel;

    public CardPanel()
    {
        ColumnCount = 1;
        RowCount = 2;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));

        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = UiTheme.Background;
        Padding = new Padding(18, 14, 18, 16);
        Margin = new Padding(0);

        _titleLabel.AutoSize = true;
        _titleLabel.Font = UiTheme.CardHeader;
        _titleLabel.ForeColor = UiTheme.Text;
        _titleLabel.Margin = new Padding(0, 0, 0, 2);

        _hintLabel.AutoSize = true;
        _hintLabel.Font = UiTheme.Small;
        _hintLabel.ForeColor = UiTheme.Muted;
        _hintLabel.Margin = new Padding(0, 0, 0, 10);

        var header = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 2,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0),
        };
        _headerPanel = header;
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        header.Controls.Add(_titleLabel, 0, 0);
        header.Controls.Add(_hintLabel, 0, 1);

        Body = new TableLayoutPanel
        {
            ColumnCount = 1,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0),
        };
        Body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        Controls.Add(header, 0, 0);
        Controls.Add(Body, 0, 1);
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public TableLayoutPanel Body { get; }

    [DefaultValue("")]
    public string Header
    {
        get => _titleLabel.Text;
        set => _titleLabel.Text = value;
    }

    [DefaultValue("")]
    public string HeaderHint
    {
        get => _hintLabel.Text;
        set
        {
            _hintLabel.Text = value;
            _hintLabel.Visible = !string.IsNullOrWhiteSpace(value);
        }
    }

    /// <summary>同时设置提示文字与颜色，用于「当前壁纸 / 待应用 / 无法确认」状态。</summary>
    public void SetHeaderHint(string text, Color color)
    {
        HeaderHint = text;
        _hintLabel.ForeColor = color;
    }

    /// <summary>隐藏标题区（用于只需要内容、不需要卡头的操作卡）。</summary>
    public void SetHeaderVisible(bool visible)
    {
        _headerPanel.Visible = visible;
    }

    /// <summary>往卡片内容区追加一行，行高由控件自身决定。</summary>
    public void AddRow(Control control)
    {
        control.Dock = DockStyle.Top;
        int row = Body.RowStyles.Count;
        Body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Body.Controls.Add(control, 0, row);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        using var background = new SolidBrush(UiTheme.Background);
        g.FillRectangle(background, ClientRectangle);

        var card = new Rectangle(0, 0, Width - 1, Height - 1);
        using GraphicsPath path = UiTheme.RoundedRect(card, 12);
        using var fill = new SolidBrush(UiTheme.Surface);
        g.FillPath(fill, path);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var card = new Rectangle(0, 0, Width - 1, Height - 1);
        using GraphicsPath path = UiTheme.RoundedRect(card, 12);
        using var pen = new Pen(UiTheme.Border);
        e.Graphics.DrawPath(pen, path);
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
