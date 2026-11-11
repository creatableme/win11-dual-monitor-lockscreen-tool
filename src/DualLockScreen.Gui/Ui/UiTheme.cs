using System.Drawing.Drawing2D;

namespace DualLockScreen.Ui;

internal static class UiTheme
{
    public static readonly Color Background = Color.FromArgb(243, 245, 248);
    public static readonly Color Surface = Color.White;
    public static readonly Color Border = Color.FromArgb(226, 232, 240);
    public static readonly Color Text = Color.FromArgb(17, 24, 39);
    public static readonly Color Muted = Color.FromArgb(107, 114, 128);
    public static readonly Color Accent = Color.FromArgb(37, 99, 235);
    public static readonly Color AccentHover = Color.FromArgb(29, 78, 216);
    public static readonly Color AccentSoft = Color.FromArgb(239, 246, 255);
    public static readonly Color Success = Color.FromArgb(22, 163, 74);
    public static readonly Color Warning = Color.FromArgb(217, 119, 6);
    public static readonly Color Idle = Color.FromArgb(148, 163, 184);
    public static readonly Color Bezel = Color.FromArgb(30, 41, 59);

    public static readonly Font Title = new("Microsoft YaHei UI", 15.5f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font Subtitle = new("Microsoft YaHei UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font Body = new("Microsoft YaHei UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font BodyStrong = new("Microsoft YaHei UI", 9.5f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font Small = new("Microsoft YaHei UI", 8.25f, FontStyle.Regular, GraphicsUnit.Point);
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
