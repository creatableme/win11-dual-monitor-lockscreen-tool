using System.ComponentModel;
using System.Drawing.Drawing2D;
using DualLockScreen.Core;

namespace DualLockScreen.Ui;

/// <summary>
/// 单台显示器的预览：按显示器真实比例画一张无边框圆角壁纸，四周留白由布局负责。
/// 副屏绘制内存中生成的裁切副本，因此预览画面与应用后写入的 PNG 是同一套像素。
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
        // 自绘文字用控件自身的 Font：它会随窗口一起被 DPI 缩放。
        Font = UiTheme.Body;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public DisplayInfo? Display
    {
        get => _display;
        set { _display = value; Invalidate(); }
    }

    [DefaultValue("未选择壁纸")]
    public string EmptyText { get; set; } = "未选择壁纸";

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
        if (area.Width < 40 || area.Height < 30)
        {
            return;
        }

        // 与屏幕等比的最大矩形；列宽已按比例分配时正好铺满单元格。
        int width = area.Width;
        int height = (int)Math.Round(width / aspect);
        if (height > area.Height)
        {
            height = area.Height;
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

        double scale = DeviceDpi / 96.0;
        int radius = Math.Max(4, (int)Math.Round(10 * scale));

        using GraphicsPath path = UiTheme.RoundedRect(screen, radius);
        GraphicsState state = g.Save();
        g.SetClip(path);

        if (_source is null && _fitted is null)
        {
            using var emptyBrush = new SolidBrush(UiTheme.Placeholder);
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

        // 细发丝线只用来界定浅色图片的边缘，不是边框装饰。
        using (var borderPen = new Pen(Color.FromArgb(18, 0, 0, 0)))
        {
            g.DrawPath(borderPen, path);
        }
    }
}
