using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace DualLockScreen.Ui;

/// <summary>
/// 极简按钮：实心深灰主按钮、细描边次按钮。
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
        TabStop = true;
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

    protected override void OnGotFocus(EventArgs e)
    {
        Invalidate();
        base.OnGotFocus(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        Invalidate();
        base.OnLostFocus(e);
    }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        Graphics g = pevent.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
        double scale = DeviceDpi / 96.0;
        int radius = Math.Max(2, (int)Math.Round(CornerRadius * scale));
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

        if (Focused && ShowFocusCues && Enabled)
        {
            int inset = Math.Max(3, (int)Math.Round(4 * scale));
            var focus = Rectangle.Inflate(bounds, -inset, -inset);
            ControlPaint.DrawFocusRectangle(g, focus, textColor, fill);
        }
    }
}

/// <summary>纯文字次要操作：没有按钮边框和底色，悬停时才出现浅灰圆角。</summary>
internal class TextAction : Control
{
    private bool _hover;

    public TextAction()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor
            | ControlStyles.Selectable, true);
        BackColor = Color.Transparent;
        Font = UiTheme.Link;
        ForeColor = UiTheme.Subtle;
        Cursor = Cursors.Hand;
        Size = new Size(92, 38);
        TabStop = true;
    }

    protected override bool IsInputKey(Keys keyData)
        => keyData is Keys.Space or Keys.Enter || base.IsInputKey(keyData);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (Enabled)
        {
            Focus();
        }
        base.OnMouseDown(e);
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

    protected override void OnGotFocus(EventArgs e)
    {
        Invalidate();
        base.OnGotFocus(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        Invalidate();
        base.OnLostFocus(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Enabled && (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space))
        {
            OnClick(EventArgs.Empty);
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        double scale = DeviceDpi / 96.0;

        if ((_hover || Focused) && Enabled)
        {
            var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            using GraphicsPath path = UiTheme.RoundedRect(bounds, Math.Max(3, (int)Math.Round(8 * scale)));
            using var brush = new SolidBrush(Color.FromArgb(243, 244, 246));
            e.Graphics.FillPath(brush, path);
        }

        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle,
            Enabled ? ForeColor : UiTheme.Idle,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

        if (Focused && ShowFocusCues && Enabled)
        {
            var focus = new Rectangle(2, 2, Math.Max(1, Width - 5), Math.Max(1, Height - 5));
            ControlPaint.DrawFocusRectangle(e.Graphics, focus, UiTheme.Text, Color.White);
        }
    }
}

/// <summary>纯文字链接：右对齐、无边框；Tab 可聚焦，Enter/空格触发。</summary>
internal class TextLink : Control
{
    private bool _hover;

    public TextLink()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor
            | ControlStyles.Selectable, true);
        BackColor = Color.Transparent;
        Font = UiTheme.Link;
        ForeColor = UiTheme.Text;
        Cursor = Cursors.Hand;
        Size = new Size(44, 26);
        TabStop = true;
    }

    protected override bool IsInputKey(Keys keyData)
        => keyData is Keys.Space or Keys.Enter || base.IsInputKey(keyData);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (Enabled)
        {
            Focus();
        }
        base.OnMouseDown(e);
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

    protected override void OnGotFocus(EventArgs e)
    {
        Invalidate();
        base.OnGotFocus(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        Invalidate();
        base.OnLostFocus(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Enabled && (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space))
        {
            OnClick(EventArgs.Empty);
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        double scale = DeviceDpi / 96.0;

        Size textSize = TextRenderer.MeasureText(Text, Font);
        var textRect = new Rectangle(0, 0, Width, Height);
        TextRenderer.DrawText(g, Text, Font, textRect,
            Enabled ? ForeColor : UiTheme.Idle,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

        if ((_hover || Focused) && Enabled)
        {
            int y = Math.Min(Height - 2, Height / 2 + textSize.Height / 2 - 1);
            int x = Math.Max(0, Width - textSize.Width);
            using var pen = new Pen(UiTheme.Text, Math.Max(1f, (float)scale));
            g.DrawLine(pen, x, y, Width - 1, y);
        }

        if (Focused && ShowFocusCues && Enabled)
        {
            var focus = new Rectangle(1, 1, Math.Max(1, Width - 3), Math.Max(1, Height - 3));
            ControlPaint.DrawFocusRectangle(g, focus, UiTheme.Text, Color.White);
        }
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
            | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor
            | ControlStyles.Selectable, true);
        BackColor = Color.Transparent;
        Font = UiTheme.Link;
        ForeColor = UiTheme.Text;
        Cursor = Cursors.Hand;
        Size = new Size(96, 38);
        TabStop = true;
    }

    /// <summary>true 时箭头朝上，表示可以收起。</summary>
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Expanded
    {
        get => _expanded;
        set { _expanded = value; Invalidate(); }
    }

    protected override bool IsInputKey(Keys keyData)
        => keyData is Keys.Space or Keys.Enter || base.IsInputKey(keyData);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (Enabled)
        {
            Focus();
        }
        base.OnMouseDown(e);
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

    protected override void OnGotFocus(EventArgs e)
    {
        Invalidate();
        base.OnGotFocus(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        Invalidate();
        base.OnLostFocus(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Enabled && (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space))
        {
            OnClick(EventArgs.Empty);
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        double scale = DeviceDpi / 96.0;

        if ((_hover || Focused) && Enabled)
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

        if (Focused && ShowFocusCues && Enabled)
        {
            var focus = new Rectangle(2, 2, Math.Max(1, Width - 5), Math.Max(1, Height - 5));
            ControlPaint.DrawFocusRectangle(g, focus, UiTheme.Text, Color.White);
        }
    }
}

/// <summary>
/// 两段式模式切换：文字 + 选中下划线。整块是一个 Tab 停点，
/// 左右键选择，Enter/空格切换；点击任一段直接选择。
/// </summary>
internal class ModeSwitch : Control
{
    private static readonly string[] Items = { "两屏同图", "分别设置" };
    private int _selectedIndex;
    private int _hoverIndex = -1;

    public ModeSwitch()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor
            | ControlStyles.Selectable, true);
        BackColor = Color.Transparent;
        Font = UiTheme.Link;
        ForeColor = UiTheme.Text;
        Cursor = Cursors.Hand;
        Size = new Size(160, 28);
        TabStop = true;
        Text = "两屏同图 / 分别设置";
        AccessibleName = "模式切换：两屏同图 / 分别设置";
    }

    public event EventHandler? SelectedIndexChanged;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            int index = Math.Clamp(value, 0, Items.Length - 1);
            if (_selectedIndex == index)
            {
                return;
            }
            _selectedIndex = index;
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override bool IsInputKey(Keys keyData)
        => keyData is Keys.Left or Keys.Right or Keys.Space or Keys.Enter
            || base.IsInputKey(keyData);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (Enabled)
        {
            Focus();
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int hover = HitTest(e.X, e.Y);
        if (hover != _hoverIndex)
        {
            _hoverIndex = hover;
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hoverIndex = -1;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (Enabled && e.Button == MouseButtons.Left)
        {
            int index = HitTest(e.X, e.Y);
            if (index >= 0)
            {
                SelectedIndex = index;
            }
        }
        base.OnMouseUp(e);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        Invalidate();
        base.OnGotFocus(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        Invalidate();
        base.OnLostFocus(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!Enabled)
        {
            base.OnKeyDown(e);
            return;
        }

        switch (e.KeyCode)
        {
            case Keys.Left:
                SelectedIndex = 0;
                e.Handled = true;
                break;
            case Keys.Right:
                SelectedIndex = 1;
                e.Handled = true;
                break;
            case Keys.Space:
            case Keys.Enter:
                SelectedIndex = _selectedIndex == 0 ? 1 : 0;
                e.Handled = true;
                e.SuppressKeyPress = true;
                break;
            default:
                base.OnKeyDown(e);
                break;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        double scale = DeviceDpi / 96.0;

        (int X, int Width)[] segments = Segments();
        for (int i = 0; i < Items.Length; i++)
        {
            bool selected = i == _selectedIndex;
            Color color = !Enabled
                ? UiTheme.Idle
                : selected || i == _hoverIndex ? UiTheme.Text : UiTheme.Muted;
            var rect = new Rectangle(segments[i].X, 0, segments[i].Width, Math.Max(1, Height - 4));
            TextRenderer.DrawText(g, Items[i], Font, rect, color,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

            if (selected && Enabled)
            {
                int underlineY = Height - 3;
                using var pen = new Pen(UiTheme.Text, Math.Max(1f, (float)(2 * scale)));
                g.DrawLine(pen, segments[i].X, underlineY, segments[i].X + segments[i].Width - 1, underlineY);
            }
        }

        if (Focused && ShowFocusCues && Enabled)
        {
            (int X, int Width) current = segments[_selectedIndex];
            var focus = new Rectangle(current.X, 2, Math.Max(1, current.Width - 1), Math.Max(1, Height - 5));
            ControlPaint.DrawFocusRectangle(g, focus, UiTheme.Text, Color.White);
        }
    }

    private (int X, int Width)[] Segments()
    {
        double scale = DeviceDpi / 96.0;
        int gap = Math.Max(12, (int)Math.Round(24 * scale));
        var result = new (int X, int Width)[Items.Length];
        int x = 0;
        for (int i = 0; i < Items.Length; i++)
        {
            int width = TextRenderer.MeasureText(Items[i], Font).Width;
            result[i] = (x, width + 2);
            x += width + gap;
        }
        return result;
    }

    private int HitTest(int x, int y)
    {
        if (x < 0 || y < 0 || x >= Width || y >= Height)
        {
            return -1;
        }

        (int X, int Width)[] segments = Segments();
        for (int i = 0; i < segments.Length; i++)
        {
            if (x >= segments[i].X && x < segments[i].X + segments[i].Width)
            {
                return i;
            }
        }
        return -1;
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
