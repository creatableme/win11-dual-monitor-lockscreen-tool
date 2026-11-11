using System.ComponentModel;
using System.Drawing.Drawing2D;
using DualLockScreen.Core;

namespace DualLockScreen.Ui;

/// <summary>
/// 单台显示器的预览：按显示器真实比例画外框，再把壁纸按「居中裁切」铺进去。
/// 副屏直接绘制内存中生成的裁切副本，因此预览画面与应用后写入的 PNG 是同一套像素。
/// </summary>
internal sealed class ScreenPreview : Control
{
    private DisplayInfo? _display;
    private Image? _source;
    private Image? _fitted;

    public ScreenPreview()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Surface;
        // 自绘文字用控件自身的 Font：它会随窗口一起被 DPI 缩放，
        // 直接拿静态 Font 画在高 DPI 上会显得过小。
        Font = UiTheme.Small;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public DisplayInfo? Display
    {
        get => _display;
        set { _display = value; Invalidate(); }
    }

    [DefaultValue("未选择壁纸")]
    public string EmptyText { get; set; } = "未选择壁纸";

    [DefaultValue("")]
    public string Badge { get; set; } = string.Empty;

    /// <summary>没有检测到显示器时显示的文案（区分主屏 / 副屏）。</summary>
    [DefaultValue("未检测到显示器")]
    public string MissingText { get; set; } = "未检测到显示器";

    public void SetContent(Image? source, Image? fitted)
    {
        _source = source;
        _fitted = fitted;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using (var background = new SolidBrush(BackColor))
        {
            g.FillRectangle(background, ClientRectangle);
        }

        double aspect = _display is null ? 16.0 / 9.0 : (double)_display.Width / _display.Height;
        Rectangle area = ClientRectangle;
        area.Inflate(-4, -4);
        if (area.Width < 40 || area.Height < 30)
        {
            return;
        }

        // 先算出与显示器等比的最大矩形，再加外框：预览比例失真会让"铺满"的判断失效。
        const int bezel = 7;
        int availableWidth = area.Width - bezel * 2;
        int availableHeight = area.Height - bezel * 2;
        int width = availableWidth;
        int height = (int)Math.Round(width / aspect);
        if (height > availableHeight)
        {
            height = availableHeight;
            width = (int)Math.Round(height * aspect);
        }
        if (width <= 8 || height <= 8)
        {
            return;
        }

        var screen = new Rectangle(
            area.X + (area.Width - width) / 2,
            area.Y + (area.Height - height) / 2,
            width,
            height);
        var frame = Rectangle.Inflate(screen, bezel, bezel);

        using (GraphicsPath framePath = UiTheme.RoundedRect(frame, 10))
        {
            using var frameBrush = new SolidBrush(UiTheme.Bezel);
            g.FillPath(frameBrush, framePath);
        }

        GraphicsState state = g.Save();
        g.SetClip(screen);

        if (_source is null && _fitted is null)
        {
            using var emptyBrush = new SolidBrush(Color.FromArgb(243, 244, 246));
            g.FillRectangle(emptyBrush, screen);
            string placeholder = _display is null ? MissingText : EmptyText;
            TextRenderer.DrawText(g, placeholder, Font, screen, UiTheme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
        }
        else if (_fitted is not null)
        {
            // 裁切副本的比例与显示器一致，直接铺满即等价于输出效果。
            g.DrawImage(_fitted, screen);
        }
        else if (_source is not null)
        {
            Rectangle cover = WallpaperFit.ComputeCoverRect(_source.Width, _source.Height, screen.Width, screen.Height);
            g.TranslateTransform(screen.X, screen.Y);
            g.DrawImage(_source, cover);
            g.TranslateTransform(-screen.X, -screen.Y);
        }

        g.Restore(state);

        using (var borderPen = new Pen(Color.FromArgb(60, 0, 0, 0)))
        {
            g.DrawRectangle(borderPen, screen);
        }

        DrawBadge(g, screen);
    }

    private void DrawBadge(Graphics g, Rectangle screen)
    {
        if (string.IsNullOrEmpty(Badge))
        {
            return;
        }

        Size textSize = TextRenderer.MeasureText(Badge, Font);
        int padding = 8;
        var badge = new Rectangle(
            screen.X + 10,
            screen.Bottom - textSize.Height - 10 - padding / 2,
            textSize.Width + padding * 2,
            textSize.Height + padding);

        using GraphicsPath path = UiTheme.RoundedRect(badge, 5);
        using var brush = new SolidBrush(Color.FromArgb(170, 15, 23, 42));
        g.FillPath(brush, path);
        TextRenderer.DrawText(g, Badge, Font,
            new Rectangle(badge.X, badge.Y + padding / 2, badge.Width, textSize.Height),
            Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}
