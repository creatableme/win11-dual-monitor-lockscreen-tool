using System.Text.Json.Nodes;

namespace DualLockScreen.Core;

/// <summary>某个阶段的当前配置。Path 为空表示没有配置，Error 表示读不到或无法解析。</summary>
public sealed class CurrentStageConfig
{
    public string? ImagePath { get; init; }
    public string? Source { get; init; }
    public string? Error { get; init; }

    public bool HasImage => !string.IsNullOrWhiteSpace(ImagePath);
}

/// <summary>
/// 启动时只读读取的当前配置快照：
/// 主屏来自 Windows 当前锁屏图，副屏时钟来自 Microzello，副屏密码框来自 VoidVolker。
/// 这里只读文件与系统接口，不写配置、不生成裁切图、不触发提权。
/// </summary>
public sealed class CurrentConfigSnapshot
{
    public required CurrentStageConfig Primary { get; init; }
    public required CurrentStageConfig Clock { get; init; }
    public required CurrentStageConfig Password { get; init; }
    public required bool IsTemporary { get; init; }

    /// <summary>两阶段是否来自同一张原图（允许“原图 vs 裁切副本”）。</summary>
    public bool ClockPasswordShareSource { get; init; }

    public bool PrimarySkipped => IsTemporary;

    /// <summary>两阶段是否指向不同文件（含一边缺失）。用于决定是否分别显示两张预览。</summary>
    public bool StagesDiffer
    {
        get
        {
            bool clock = Clock.HasImage;
            bool password = Password.HasImage;
            if (!clock && !password)
            {
                return false;
            }
            if (clock != password)
            {
                return true;
            }
            return !string.Equals(Clock.ImagePath, Password.ImagePath, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>两阶段都有图，但不是同一张原图（不是原图/裁切副本的关系）。</summary>
    public bool SourceMismatch => Clock.HasImage && Password.HasImage && !ClockPasswordShareSource;
}

public static class CurrentConfigReader
{
    /// <summary>
    /// 读取当前配置。生产模式下主屏来自 Windows 当前锁屏图；--config-root 临时模式
    /// 绝不调用真实接口，改为从模拟状态文件读回上次设置的主屏图（用于关闭重开验收）。
    /// 副屏按“当前显示器”查询：Microzello 先查 PerMonitorImages，再回落 DefaultImagePath；
    /// VoidVolker 按 wallpaperMode 取 one 的 wallpaper 或 multiple 的 screens 条目。
    /// </summary>
    public static async Task<CurrentConfigSnapshot> ReadAsync(ConfigContext context, DisplayInfo? secondary)
    {
        CurrentStageConfig primary;
        if (context.IsTemporary)
        {
            primary = ReadSimulatedPrimary(context);
        }
        else
        {
            PrimaryReadResult read = await PrimaryLockScreen.ReadCurrentImageAsync().ConfigureAwait(false);
            primary = read.Ok
                ? new CurrentStageConfig
                {
                    ImagePath = read.Path,
                    Source = "Windows 当前锁屏图",
                    Error = read.Path is null ? read.Detail : null,
                }
                : new CurrentStageConfig
                {
                    Source = "Windows 当前锁屏图",
                    Error = "读取主屏锁屏图失败：" + read.Detail,
                };
        }

        (CurrentStageConfig clock, CurrentStageConfig password) = ReadSecondary(context, secondary);
        return new CurrentConfigSnapshot
        {
            Primary = primary,
            Clock = clock,
            Password = password,
            IsTemporary = context.IsTemporary,
            ClockPasswordShareSource = ShareSource(clock, password),
        };
    }

    /// <summary>
    /// 临时配置下模拟「当前主屏锁屏图」：内容就是一张图片的路径。
    /// 只有主屏设置成功时才会写这个文件，因此重开后显示的一定是真正被设置过的 A 图，
    /// 不会与副屏的 B 图合并，也不会读到本机真实锁屏图。
    /// </summary>
    private static CurrentStageConfig ReadSimulatedPrimary(ConfigContext context)
    {
        string? statePath = context.TestPrimaryStatePath;
        if (statePath is null)
        {
            return new CurrentStageConfig { Error = "临时配置模式，不读取真实主屏锁屏图。" };
        }

        try
        {
            if (!File.Exists(statePath))
            {
                return new CurrentStageConfig { Error = "临时配置模式：还没有模拟主屏状态（尚未设置过主屏图）。" };
            }

            string path = File.ReadAllText(statePath).Trim();
            if (path.Length == 0)
            {
                return new CurrentStageConfig { Error = "临时配置模式：模拟主屏状态为空。" };
            }
            if (!File.Exists(path))
            {
                return new CurrentStageConfig { Error = "模拟主屏锁屏图文件不存在：" + Path.GetFileName(path) };
            }

            return new CurrentStageConfig
            {
                ImagePath = path,
                Source = "临时配置模拟主屏状态",
            };
        }
        catch (Exception ex)
        {
            return new CurrentStageConfig { Error = "读取模拟主屏状态失败：" + ex.Message };
        }
    }

    /// <summary>
    /// 判断时钟与密码框是否来自同一张原图。密码框通常是 fitted-...-&lt;原图短哈希&gt;.png，
    /// 因此路径不同不代表图片不同；只有两边都有图且无法互相对应时才算不一致。
    /// </summary>
    private static bool ShareSource(CurrentStageConfig clock, CurrentStageConfig password)
    {
        if (!clock.HasImage || !password.HasImage)
        {
            return false;
        }

        if (string.Equals(clock.ImagePath, password.ImagePath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        try
        {
            string clockHash = Hashing.ShortSha256File(clock.ImagePath!);
            string passwordName = Path.GetFileNameWithoutExtension(password.ImagePath!);
            if (passwordName.StartsWith("fitted-", StringComparison.OrdinalIgnoreCase)
                && passwordName.EndsWith("-" + clockHash, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            string passwordHash = Hashing.ShortSha256File(password.ImagePath!);
            string clockName = Path.GetFileNameWithoutExtension(clock.ImagePath!);
            return clockName.StartsWith("fitted-", StringComparison.OrdinalIgnoreCase)
                && clockName.EndsWith("-" + passwordHash, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static (CurrentStageConfig Clock, CurrentStageConfig Password) ReadSecondary(
        ConfigContext context, DisplayInfo? secondary)
    {
        if (secondary is null)
        {
            var missing = new CurrentStageConfig { Error = "未检测到副屏，无法按当前显示器读取副屏配置。" };
            return (missing, missing);
        }

        return (ReadMicrozello(context, secondary), ReadVoidVolker(context, secondary));
    }

    private static CurrentStageConfig ReadMicrozello(ConfigContext context, DisplayInfo secondary)
    {
        string path = context.MicrozelloConfigPath;
        try
        {
            string? raw = JsonConfigDocument.ReadRaw(path);
            if (raw is null)
            {
                return new CurrentStageConfig { Error = "未找到 Microzello 配置：" + path };
            }

            JsonObject node = JsonConfigDocument.Parse(raw, path);
            string? perMonitor = null;
            if (node["PerMonitorImages"] is JsonObject entries)
            {
                perMonitor = ReadString(entries[secondary.ConfigKey]);
            }
            string? fallback = ReadString(node["DefaultImagePath"]);

            if (!string.IsNullOrWhiteSpace(perMonitor))
            {
                return new CurrentStageConfig
                {
                    ImagePath = perMonitor,
                    Source = "PerMonitorImages[" + secondary.ConfigKey + "]",
                };
            }

            if (!string.IsNullOrWhiteSpace(fallback))
            {
                return new CurrentStageConfig
                {
                    ImagePath = fallback,
                    Source = "DefaultImagePath（没有当前副屏的单独条目）",
                };
            }

            return new CurrentStageConfig
            {
                Error = $"Microzello 配置里没有 {secondary.ConfigKey} 的图片，也没有 DefaultImagePath。",
            };
        }
        catch (Exception ex)
        {
            return new CurrentStageConfig { Error = "Microzello 配置读取失败：" + SanitizePath(ex.Message, path) };
        }
    }

    private static CurrentStageConfig ReadVoidVolker(ConfigContext context, DisplayInfo secondary)
    {
        string path = context.VoidVolkerConfigPath;
        try
        {
            string? raw = JsonConfigDocument.ReadRaw(path);
            if (raw is null)
            {
                return new CurrentStageConfig { Error = "未找到 VoidVolker 配置：" + path };
            }

            JsonObject node = JsonConfigDocument.Parse(raw, path);
            string? mode = ReadString(node["wallpaperMode"]);
            string? wallpaper = ReadString(node["wallpaper"]);

            if (string.Equals(mode, "multiple", StringComparison.OrdinalIgnoreCase))
            {
                if (node["screens"] is JsonArray screens)
                {
                    foreach (JsonNode? item in screens)
                    {
                        if (item is not JsonObject entry)
                        {
                            continue;
                        }

                        string? id = ReadString(entry["id"]);
                        string? name = ReadString(entry["name"]);
                        if (!MatchesDisplay(id, secondary) && !MatchesDisplay(name, secondary))
                        {
                            continue;
                        }

                        string? image = ReadString(entry["wallpaper"]);
                        if (!string.IsNullOrWhiteSpace(image))
                        {
                            return new CurrentStageConfig
                            {
                                ImagePath = image,
                                Source = "wallpaperMode=multiple · screens[" + secondary.ConfigKey + "]",
                            };
                        }
                    }
                }

                return new CurrentStageConfig
                {
                    Error = $"VoidVolker 当前为 multiple 模式，但 screens 里没有 {secondary.ConfigKey} 的可用图片。",
                };
            }

            if (!string.IsNullOrWhiteSpace(wallpaper))
            {
                return new CurrentStageConfig
                {
                    ImagePath = wallpaper,
                    Source = mode is null
                        ? "wallpaper（wallpaperMode 缺失）"
                        : "wallpaperMode=" + mode + " · wallpaper",
                };
            }

            return new CurrentStageConfig
            {
                Error = "VoidVolker 配置里没有可用的 wallpaper。",
            };
        }
        catch (Exception ex)
        {
            return new CurrentStageConfig { Error = "VoidVolker 配置读取失败：" + SanitizePath(ex.Message, path) };
        }
    }

    private static bool MatchesDisplay(string? value, DisplayInfo display)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string deviceShort = display.DeviceName.Replace(@"\\.\", string.Empty);
        return value.Equals(display.ConfigKey, StringComparison.OrdinalIgnoreCase)
            || value.Equals(display.DeviceName, StringComparison.OrdinalIgnoreCase)
            || value.Equals(deviceShort, StringComparison.OrdinalIgnoreCase)
            || value.Equals(display.Title, StringComparison.OrdinalIgnoreCase)
            || value.Equals(display.FriendlyName, StringComparison.OrdinalIgnoreCase)
            || value.Contains(deviceShort, StringComparison.OrdinalIgnoreCase);
    }

    private static string? ReadString(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        try
        {
            return node.GetValue<string>();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>界面只展示文件名，避免读回错误把完整用户路径带到截图和提示里。</summary>
    private static string SanitizePath(string message, string path)
    {
        return message.Replace(path, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase);
    }
}
