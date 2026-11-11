using System.Text.Json.Nodes;

namespace DualLockScreen.Core;

/// <summary>
/// Microzello（LockScreenWallpaper）配置：%APPDATA%\LockScreenWallpaper\settings.json
/// 结构：{ "DefaultImagePath": "...", "PerMonitorImages": { "\\.\DISPLAY2": "..." }, "RunAtStartup": true }
/// 这里写入的是「原图」，由该程序自己居中裁切铺满副屏。
/// </summary>
internal static class MicrozelloConfig
{
    public const string ComponentName = "Microzello 时钟画面";

    /// <summary>该程序的配置键是 Screen.DeviceName，例如 \\.\DISPLAY2。</summary>
    public static string Compose(string raw, DisplayInfo secondary, string originalImagePath)
    {
        JsonObject node = JsonConfigDocument.Parse(raw, "Microzello settings.json");

        node["DefaultImagePath"] = originalImagePath;

        if (node["PerMonitorImages"] is not JsonObject perMonitor)
        {
            perMonitor = new JsonObject();
            node["PerMonitorImages"] = perMonitor;
        }
        perMonitor[secondary.ConfigKey] = originalImagePath;

        // 该字段由上游程序管理；文件里缺失时补默认值，已有值原样保留。
        node["RunAtStartup"] ??= false;

        return JsonConfigDocument.Serialize(node);
    }

    public static bool Verify(string path, DisplayInfo secondary, string originalImagePath, out string detail)
    {
        try
        {
            string raw = JsonConfigDocument.ReadRaw(path) ?? string.Empty;
            JsonObject node = JsonConfigDocument.Parse(raw, path);

            string? defaultImage = node["DefaultImagePath"]?.GetValue<string>();
            string? perMonitorImage = (node["PerMonitorImages"] as JsonObject)?[secondary.ConfigKey]?.GetValue<string>();

            bool defaultOk = string.Equals(defaultImage, originalImagePath, StringComparison.OrdinalIgnoreCase);
            bool perMonitorOk = string.Equals(perMonitorImage, originalImagePath, StringComparison.OrdinalIgnoreCase);

            detail = $"DefaultImagePath={(defaultOk ? "已写入" : "不一致")}，PerMonitorImages[{secondary.ConfigKey}]={(perMonitorOk ? "已写入" : "不一致")}";
            return defaultOk && perMonitorOk;
        }
        catch (Exception ex)
        {
            detail = "读回校验失败：" + ex.Message;
            return false;
        }
    }
}

/// <summary>
/// VoidVolker（LockScreen）配置：%ProgramData%\VoidVolker\LockScreen\settings.json
/// 结构：{ "wallpaper": "...", "wallpaperMode": "one|multiple", "screens": [ { id, name, wallpaper } ] }
/// 该程序在 password 界面用 ImageLayout.Zoom 画图，等比缩放会留黑边，所以这里必须写「已裁成副屏比例的副本」。
/// wallpaperMode = "one" 时 wallpaper 只应用到非主屏（见上游 Wallpaper/Program.cs），主屏仍由 Windows 绘制。
/// </summary>
internal static class VoidVolkerConfig
{
    public const string ComponentName = "VoidVolker 密码界面";

    public static string Compose(string raw, string fittedImagePath)
    {
        JsonObject node = JsonConfigDocument.Parse(raw, "VoidVolker settings.json");

        node["wallpaper"] = fittedImagePath;
        node["wallpaperMode"] = "one";

        // 保留原有的 screens 数组（可能记录了断开过的显示器），不删除、不改写。
        node["screens"] ??= new JsonArray();

        return JsonConfigDocument.Serialize(node);
    }

    public static bool Verify(string path, string fittedImagePath, out string detail)
    {
        try
        {
            string raw = JsonConfigDocument.ReadRaw(path) ?? string.Empty;
            JsonObject node = JsonConfigDocument.Parse(raw, path);

            string? wallpaper = node["wallpaper"]?.GetValue<string>();
            string? mode = node["wallpaperMode"]?.GetValue<string>();

            bool wallpaperOk = string.Equals(wallpaper, fittedImagePath, StringComparison.OrdinalIgnoreCase);
            bool modeOk = string.Equals(mode, "one", StringComparison.OrdinalIgnoreCase);

            detail = $"wallpaper={(wallpaperOk ? "已写入" : "不一致")}，wallpaperMode={(modeOk ? "one" : mode ?? "缺失")}";
            return wallpaperOk && modeOk;
        }
        catch (Exception ex)
        {
            detail = "读回校验失败：" + ex.Message;
            return false;
        }
    }
}
