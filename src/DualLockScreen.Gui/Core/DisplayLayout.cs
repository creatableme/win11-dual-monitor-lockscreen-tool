using System.Runtime.InteropServices;

namespace DualLockScreen.Core;

/// <summary>一台显示器的物理信息（分辨率取自 PerMonitorV2 下的屏幕边界，等于物理像素）。</summary>
public sealed class DisplayInfo
{
    public required string DeviceName { get; init; }
    public required string FriendlyName { get; init; }
    public required bool IsPrimary { get; init; }
    public required Rectangle Bounds { get; init; }
    public required int Index { get; init; }

    public int Width => Bounds.Width;
    public int Height => Bounds.Height;

    public string Resolution => $"{Width} × {Height}";

    public string AspectRatio => AspectText.Format(Width, Height);

    public string Role => IsPrimary ? "主屏" : "副屏";

    public string Title => string.IsNullOrWhiteSpace(FriendlyName) ? DeviceName : FriendlyName;

    /// <summary>形如 "2560 × 1600 · 16:10" ，界面与配置说明共用。</summary>
    public string Summary => $"{Resolution} · {AspectRatio}";

    /// <summary>配置键，与两个上游程序使用的 Screen.DeviceName 一致，例如 \\.\DISPLAY2。</summary>
    public string ConfigKey => DeviceName;
}

public static class DisplayLayout
{
    private const uint EddGetDeviceInterfaceName = 0x00000001;

    public static IReadOnlyList<DisplayInfo> Load()
    {
        var screens = Screen.AllScreens
            .OrderByDescending(s => s.Primary)
            .ThenBy(s => s.Bounds.X)
            .ThenBy(s => s.Bounds.Y)
            .ToList();

        var list = new List<DisplayInfo>(screens.Count);
        for (int i = 0; i < screens.Count; i++)
        {
            var screen = screens[i];
            list.Add(new DisplayInfo
            {
                DeviceName = screen.DeviceName,
                FriendlyName = GetMonitorName(screen.DeviceName),
                IsPrimary = screen.Primary,
                Bounds = screen.Bounds,
                Index = i,
            });
        }
        return list;
    }

    /// <summary>读取显示器友好名称（例如 DELL U2720Q）。只读，失败时返回空字符串。</summary>
    public static string GetMonitorName(string gdiDeviceName)
    {
        try
        {
            var device = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevices(gdiDeviceName, 0, ref device, EddGetDeviceInterfaceName))
            {
                return string.Empty;
            }
            return (device.DeviceString ?? string.Empty).Trim();
        }
        catch
        {
            return string.Empty;
        }
    }

    public static (DisplayInfo? Primary, DisplayInfo? Secondary, IReadOnlyList<DisplayInfo> SecondaryCandidates) Split(IReadOnlyList<DisplayInfo> displays)
    {
        var primary = displays.FirstOrDefault(d => d.IsPrimary);
        var secondaries = displays.Where(d => !d.IsPrimary).ToList();
        return (primary, secondaries.FirstOrDefault(), secondaries);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int cb;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;

        public int StateFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DisplayDevice lpDisplayDevice, uint dwFlags);
}
