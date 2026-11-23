using System.Drawing.Drawing2D;

namespace DualLockScreen.Ui;

internal static class UiTheme
{
    // 极简主界面：纯白底、黑灰文字，唯一强调色是深灰主按钮。
    public static readonly Color Background = Color.White;
    public static readonly Color Surface = Color.White;
    public static readonly Color Border = Color.FromArgb(229, 231, 235);
    public static readonly Color Divider = Color.FromArgb(229, 231, 235);
    public static readonly Color Text = Color.FromArgb(17, 24, 39);
    public static readonly Color Muted = Color.FromArgb(107, 114, 128);
    public static readonly Color Subtle = Color.FromArgb(75, 85, 99);
    public static readonly Color Accent = Color.FromArgb(31, 41, 55);
    public static readonly Color AccentHover = Color.FromArgb(17, 24, 39);
    public static readonly Color AccentSoft = Color.FromArgb(249, 250, 251);
    public static readonly Color Success = Color.FromArgb(22, 163, 74);
    public static readonly Color Warning = Color.FromArgb(180, 83, 9);
    public static readonly Color Idle = Color.FromArgb(156, 163, 175);
    public static readonly Color Placeholder = Color.FromArgb(243, 244, 246);

    public static readonly Font Caption = new("Microsoft YaHei UI", 10.5f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font Section = new("Microsoft YaHei UI", 9f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font Body = new("Microsoft YaHei UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font BodyStrong = new("Microsoft YaHei UI", 9.5f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font Small = new("Microsoft YaHei UI", 8.25f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font Link = new("Microsoft YaHei UI", 9.5f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font CardHeader = new("Microsoft YaHei UI", 10.5f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font ButtonFont = new("Microsoft YaHei UI", 9f, FontStyle.Bold, GraphicsUnit.Point);

    public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        if (radius <= 0)
        {
            path.AddRectangle(bounds);
            return path;
        }

        int diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        var arc = new Rectangle(bounds.X, bounds.Y, diameter, diameter);
        path.AddArc(arc, 180, 90);
        arc.X = bounds.Right - diameter;
        path.AddArc(arc, 270, 90);
        arc.Y = bounds.Bottom - diameter;
        path.AddArc(arc, 0, 90);
        arc.X = bounds.X;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static Color ToneColor(Core.StatusTone tone) => tone switch
    {
        Core.StatusTone.Ok => Success,
        Core.StatusTone.Warning => Warning,
        _ => Idle,
    };
}
