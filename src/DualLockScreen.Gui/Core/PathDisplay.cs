namespace DualLockScreen.Core;

/// <summary>
/// 界面上展示的路径。
/// --demo-paths 时把本机用户目录与临时配置目录替换成虚构路径，仅用于对外截图；
/// 它只影响显示文本，不改变任何实际写入目标。
/// </summary>
public sealed class PathDisplay
{
    private const string DemoUserRoot = @"C:\Users\demo";
    private const string DemoConfigRoot = @"C:\Demo\DualLockScreen";

    private readonly bool _enabled;
    private readonly string _userProfile;
    private readonly string? _configRoot;

    public PathDisplay(bool enabled, string? configRoot)
    {
        _enabled = enabled;
        _userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
        _configRoot = string.IsNullOrWhiteSpace(configRoot) ? null : Path.GetFullPath(configRoot).TrimEnd('\\');
    }

    public string Format(string path)
    {
        if (!_enabled || string.IsNullOrEmpty(path))
        {
            return path;
        }

        string result = path;
        if (_configRoot is not null && result.StartsWith(_configRoot, StringComparison.OrdinalIgnoreCase))
        {
            result = DemoConfigRoot + result[_configRoot.Length..];
        }

        if (_userProfile.Length > 0 && result.StartsWith(_userProfile, StringComparison.OrdinalIgnoreCase))
        {
            result = DemoUserRoot + result[_userProfile.Length..];
        }

        return result;
    }
}
