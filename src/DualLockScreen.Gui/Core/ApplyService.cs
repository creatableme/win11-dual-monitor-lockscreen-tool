namespace DualLockScreen.Core;

/// <summary>应用前的计划，用于确认对话框展示"到底会写哪里"。</summary>
public sealed class ApplyPlan
{
    public required string SourceImagePath { get; init; }
    public required int SourceWidth { get; init; }
    public required int SourceHeight { get; init; }
    public required DisplayInfo Secondary { get; init; }
    public required string FittedPath { get; init; }
    public required string MicrozelloConfigPath { get; init; }
    public required string VoidVolkerConfigPath { get; init; }
}

public sealed class ApplyOutcome
{
    public bool Success { get; init; }
    public bool Cancelled { get; init; }
    public string Summary { get; init; } = string.Empty;
    public IReadOnlyList<string> Steps { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    /// <summary>回滚失败、没能恢复原内容的配置文件，逐条点名。</summary>
    public IReadOnlyList<string> NotRestored { get; init; } = Array.Empty<string>();

    public static ApplyOutcome Fail(string summary, IReadOnlyList<string>? steps = null, IReadOnlyList<string>? notRestored = null) => new()
    {
        Success = false,
        Summary = summary,
        Steps = steps ?? Array.Empty<string>(),
        NotRestored = notRestored ?? Array.Empty<string>(),
    };

    public static ApplyOutcome Cancel(string summary = "已取消，未写入任何配置。") => new()
    {
        Success = false,
        Cancelled = true,
        Summary = summary,
    };
}

/// <summary>
/// 一次「应用」的完整流程：生成独立裁切图 → 写 Microzello → （必要时提权）写 VoidVolker → 读回校验。
///
/// 关键约束：
/// - 裁切图按"原图指纹"命名，换图一定落到新文件，上一张被配置引用的图不会被覆盖；
/// - 写入顺序是先可回滚的 Microzello，再受保护的 VoidVolker，任一步失败都恢复已改动的配置；
/// - 恢复失败时把具体路径记进 NotRestored，界面据此明确报告。
/// </summary>
public sealed class ApplyService
{
    private readonly ConfigContext _context;

    public ApplyService(ConfigContext context)
    {
        _context = context;
    }

    public ApplyPlan? BuildPlan(string imagePath, DisplayInfo secondary)
    {
        if (!File.Exists(imagePath))
        {
            return null;
        }

        using var image = WallpaperFit.LoadUnlocked(imagePath);
        return new ApplyPlan
        {
            SourceImagePath = Path.GetFullPath(imagePath),
            SourceWidth = image.Width,
            SourceHeight = image.Height,
            Secondary = secondary,
            FittedPath = _context.BuildFittedPath(secondary, imagePath),
            MicrozelloConfigPath = _context.MicrozelloConfigPath,
            VoidVolkerConfigPath = _context.VoidVolkerConfigPath,
        };
    }

    /// <summary>把两处配置读出来做预检，不写任何文件。</summary>
    public IReadOnlyList<string> Preflight(DisplayInfo? secondary, IReadOnlyList<DisplayInfo> secondaryCandidates)
    {
        var problems = new List<string>();

        if (secondary is null)
        {
            problems.Add("未检测到副屏。请在 Windows「设置 → 系统 → 显示」中选择「扩展这些显示器」。");
        }
        else if (secondaryCandidates.Count > 1)
        {
            problems.Add($"检测到 {secondaryCandidates.Count} 台副屏。第一轮仅支持单副屏，请先断开多余显示器。");
        }

        string? microRaw = JsonConfigDocument.ReadRaw(_context.MicrozelloConfigPath);
        if (microRaw is null)
        {
            problems.Add($"未找到 Microzello 配置：{_context.MicrozelloConfigPath}（请先安装并运行一次该程序）");
        }
        else
        {
            try
            {
                JsonConfigDocument.Parse(microRaw, _context.MicrozelloConfigPath);
            }
            catch (Exception ex)
            {
                problems.Add("Microzello 配置无法解析：" + ex.Message);
            }
        }

        string? voidRaw = JsonConfigDocument.ReadRaw(_context.VoidVolkerConfigPath);
        if (voidRaw is null)
        {
            problems.Add($"未找到 VoidVolker 配置：{_context.VoidVolkerConfigPath}（请先在设置页安装 Logon Service 并保存一次壁纸）");
        }
        else
        {
            try
            {
                JsonConfigDocument.Parse(voidRaw, _context.VoidVolkerConfigPath);
            }
            catch (Exception ex)
            {
                problems.Add("VoidVolker 配置无法解析：" + ex.Message);
            }
        }

        return problems;
    }

    /// <param name="allowElevation">
    /// 是否允许在写受保护的 VoidVolker 配置时请求管理员授权。
    /// 无界面自检传 false：不弹 UAC，直接走"失败并回滚"的路径。
    /// </param>
    public ApplyOutcome Apply(ApplyPlan plan, Func<ApplyPlan, bool> confirm, bool allowElevation)
    {
        var steps = new List<string>();
        var warnings = new List<string>();
        var notRestored = new List<string>();

        if (!confirm(plan))
        {
            return ApplyOutcome.Cancel();
        }

        // 1) 裁切图：内容指纹命名，换图即新文件；同一张图复用已有文件。
        try
        {
            steps.Add(EnsureFittedImage(plan));
        }
        catch (Exception ex)
        {
            return ApplyOutcome.Fail("生成副屏裁切图失败，配置未改动：" + ex.Message);
        }

        string microPath = plan.MicrozelloConfigPath;
        string voidPath = plan.VoidVolkerConfigPath;

        string? microRaw = JsonConfigDocument.ReadRaw(microPath);
        string? voidRaw = JsonConfigDocument.ReadRaw(voidPath);
        if (microRaw is null || voidRaw is null)
        {
            DeleteUnreferencedFitted(plan.FittedPath, microPath, voidPath);
            return ApplyOutcome.Fail("配置文件在应用过程中消失，已中止且未写入。", steps);
        }

        // 2) Microzello（用户目录，先写；失败时回滚成本最低）。
        try
        {
            JsonConfigDocument.WriteAtomic(microPath, MicrozelloConfig.Compose(microRaw, plan.Secondary, plan.SourceImagePath));
        }
        catch (Exception ex)
        {
            DeleteUnreferencedFitted(plan.FittedPath, microPath, voidPath);
            return ApplyOutcome.Fail("写入 Microzello 配置失败，未改动任何配置：" + ex.Message, steps);
        }

        if (!MicrozelloConfig.Verify(microPath, plan.Secondary, plan.SourceImagePath, out string microDetail))
        {
            Restore(microPath, microRaw, notRestored);
            DeleteUnreferencedFitted(plan.FittedPath, microPath, voidPath);
            return ApplyOutcome.Fail($"Microzello 配置读回校验未通过（{microDetail}），已尝试回滚。", steps, notRestored);
        }
        steps.Add("Microzello 配置已写入并读回校验：" + microDetail);

        // 3) VoidVolker（ProgramData，通常需要管理员权限）。
        string voidNew = VoidVolkerConfig.Compose(voidRaw, plan.FittedPath);

        if (ConfigFiles.CanWrite(voidPath))
        {
            try
            {
                JsonConfigDocument.WriteAtomic(voidPath, voidNew);
            }
            catch (Exception ex)
            {
                Restore(microPath, microRaw, notRestored);
                DeleteUnreferencedFitted(plan.FittedPath, microPath, voidPath);
                return ApplyOutcome.Fail("写入 VoidVolker 配置失败，已尝试回滚：" + ex.Message, steps, notRestored);
            }

            if (!VoidVolkerConfig.Verify(voidPath, plan.FittedPath, out string voidDetail))
            {
                Restore(voidPath, voidRaw, notRestored);
                Restore(microPath, microRaw, notRestored);
                DeleteUnreferencedFitted(plan.FittedPath, microPath, voidPath);
                return ApplyOutcome.Fail($"VoidVolker 配置读回校验未通过（{voidDetail}），已尝试回滚。", steps, notRestored);
            }

            steps.Add("VoidVolker 配置已写入并读回校验：" + voidDetail);
        }
        else
        {
            if (!allowElevation)
            {
                Restore(microPath, microRaw, notRestored);
                DeleteUnreferencedFitted(plan.FittedPath, microPath, voidPath);
                return ApplyOutcome.Fail(
                    $"VoidVolker 配置受保护、需要管理员授权（{voidPath}），当前模式未提权，已回滚。", steps, notRestored);
            }

            ElevationResult elevation = ElevationClient.Write(_context, voidPath, voidRaw, voidNew);

            if (elevation.Cancelled)
            {
                Restore(microPath, microRaw, notRestored);
                DeleteUnreferencedFitted(plan.FittedPath, microPath, voidPath);
                return new ApplyOutcome
                {
                    Cancelled = true,
                    Summary = "已取消：没有获得管理员授权，原配置与原壁纸保持不变。",
                    Steps = steps,
                    NotRestored = notRestored,
                };
            }

            if (!elevation.Ok)
            {
                Restore(microPath, microRaw, notRestored);
                DeleteUnreferencedFitted(plan.FittedPath, microPath, voidPath);
                return ApplyOutcome.Fail(
                    "VoidVolker 配置写入失败，已尝试回滚：" + elevation.Detail, steps, notRestored);
            }

            steps.Add("VoidVolker 配置已通过管理员授权写入并读回校验：" + elevation.Detail);
        }

        if (ProcessIsRunning("LockScreenWallpaper"))
        {
            warnings.Add("Microzello 正在运行，替换壁纸后需重启托盘程序才会生效（本轮未自动重启）。");
        }
        if (ProcessIsRunning("LogonService"))
        {
            warnings.Add("VoidVolker Logon Service 正在运行，实际效果需锁屏验证。");
        }

        return new ApplyOutcome
        {
            Success = true,
            Summary = $"已应用：副屏使用 {plan.Secondary.Width}×{plan.Secondary.Height} 裁切副本（文件名含原图指纹），Microzello 使用原图。",
            Steps = steps,
            Warnings = warnings,
            NotRestored = notRestored,
        };
    }

    /// <summary>生成或复用副屏裁切图。同一张原图（指纹相同）复用已有文件，不会重写被引用的图片。</summary>
    private static string EnsureFittedImage(ApplyPlan plan)
    {
        if (File.Exists(plan.FittedPath))
        {
            try
            {
                using var existing = WallpaperFit.LoadUnlocked(plan.FittedPath);
                if (existing.Width == plan.Secondary.Width && existing.Height == plan.Secondary.Height)
                {
                    return $"复用已存在的副屏裁切图（同一原图指纹）：{plan.FittedPath}";
                }
            }
            catch
            {
                // 旧文件损坏时重新生成。
            }
        }

        WallpaperFit.ExportFittedPng(plan.SourceImagePath, plan.Secondary.Width, plan.Secondary.Height, plan.FittedPath);
        return $"已生成副屏裁切图 {plan.Secondary.Width}×{plan.Secondary.Height}：{plan.FittedPath}";
    }

    private static void Restore(string path, string? originalContent, List<string> notRestored)
    {
        if (!ConfigFiles.TryRestore(path, originalContent, out string error))
        {
            notRestored.Add($"{path}（{error}）");
        }
    }

    /// <summary>失败后清理本次新生成、且没有任何配置引用的裁切图；被引用的图一律保留。</summary>
    private static void DeleteUnreferencedFitted(string fittedPath, params string[] configPaths)
    {
        foreach (string configPath in configPaths)
        {
            if (ConfigFiles.References(configPath, fittedPath))
            {
                return;
            }
        }

        try
        {
            if (File.Exists(fittedPath))
            {
                File.Delete(fittedPath);
            }
        }
        catch
        {
            // 清理失败不影响结论：配置已经回滚，多一个孤立文件无副作用。
        }
    }

    public static bool ProcessIsRunning(string processName)
    {
        try
        {
            return System.Diagnostics.Process.GetProcessesByName(processName).Length > 0;
        }
        catch
        {
            return false;
        }
    }
}
