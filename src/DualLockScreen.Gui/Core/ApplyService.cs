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

/// <summary>
/// 确认对话框用的「按屏改动清单」。主屏与副屏各自记录要换成什么，
/// 没有改动的一侧明确标成「保持当前」，不参与本轮写入。
/// </summary>
public sealed class ApplyRequest
{
    public required bool ApplyPrimary { get; init; }
    public required bool ApplySecondary { get; init; }
    public required bool SeparateMode { get; init; }
    public required bool TemporaryConfig { get; init; }
    public string? PrimaryImagePath { get; init; }
    public string? SecondaryImagePath { get; init; }
    public string PrimaryCurrent { get; init; } = "未读取到当前配置";
    public string SecondaryCurrent { get; init; } = "未读取到当前配置";
    public ApplyPlan? Plan { get; init; }
}

public sealed class ApplyOutcome
{
    public bool Success { get; init; }
    public bool Cancelled { get; init; }
    public string Summary { get; init; } = string.Empty;
    public IReadOnlyList<string> Steps { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    /// <summary>尝试恢复但失败、仍未回到原内容的配置文件。</summary>
    public IReadOnlyList<string> NotRestored { get; init; } = Array.Empty<string>();

    /// <summary>读不到、无法判断状态，需要人工检查的配置文件。</summary>
    public IReadOnlyList<string> NeedsManualCheck { get; init; } = Array.Empty<string>();

    public static ApplyOutcome Fail(
        string summary,
        IReadOnlyList<string>? steps = null,
        IReadOnlyList<string>? notRestored = null,
        IReadOnlyList<string>? needsManual = null) => new()
    {
        Success = false,
        Summary = summary,
        Steps = steps ?? Array.Empty<string>(),
        NotRestored = notRestored ?? Array.Empty<string>(),
        NeedsManualCheck = needsManual ?? Array.Empty<string>(),
    };

    public static ApplyOutcome Cancel(string summary = "已取消，未写入任何配置。") => new()
    {
        Success = false,
        Cancelled = true,
        Summary = summary,
    };
}

/// <summary>
/// 一次「应用」的完整流程：生成独立裁切图 → 先解析并生成两份新内容 → 依次写入 → 读回核对 → 必要时回滚。
///
/// 关键约束：
/// - 两份配置在<b>任何写入之前</b>就完成解析与内容生成，解析失败不会留下半套改动；
/// - 裁切图按原图指纹命名，换图一定落到新文件，不会被旧图覆盖；
/// - VoidVolker 需要提权时，结果只以退出码为准，随后一律读回实际配置核对，
///   因此"子进程结果丢失但配置已写入"能被正确识别，不会误判；
/// - 失败时两份配置都恢复原文，恢复失败或读不到状态都会逐条点名。
/// </summary>
public sealed class ApplyService
{
    private readonly ConfigContext _context;
    private readonly IElevationRunner _elevation;
    private readonly Func<string, bool> _requiresElevation;

    /// <param name="requiresElevation">
    /// 判断某个配置文件是否必须走提权路径。默认：临时测试目录永不提权，
    /// 生产环境则看目标文件当前是否可写。
    /// </param>
    public ApplyService(ConfigContext context, IElevationRunner? elevation = null, Func<string, bool>? requiresElevation = null)
    {
        _context = context;
        _elevation = elevation ?? new ElevationClient();
        _requiresElevation = requiresElevation ?? (path => !context.IsTemporary && !ConfigFiles.CanWrite(path));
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

    public ApplyOutcome Apply(ApplyPlan plan, Func<ApplyPlan, bool> confirm)
    {
        var steps = new List<string>();
        var warnings = new List<string>();
        var notRestored = new List<string>();
        var needsManual = new List<string>();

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

        // 2) 先把两份配置读出来、把新内容都生成好，再开始写。
        string? microRaw = JsonConfigDocument.ReadRaw(microPath);
        string? voidRaw = JsonConfigDocument.ReadRaw(voidPath);
        if (microRaw is null || voidRaw is null)
        {
            DeleteUnreferencedFitted(plan.FittedPath, microPath, voidPath);
            return ApplyOutcome.Fail("配置文件在应用过程中消失，已中止且未写入。", steps);
        }

        string microNew;
        string voidNew;
        try
        {
            microNew = MicrozelloConfig.Compose(microRaw, plan.Secondary, plan.SourceImagePath);
            voidNew = VoidVolkerConfig.Compose(voidRaw, plan.FittedPath);
        }
        catch (Exception ex)
        {
            DeleteUnreferencedFitted(plan.FittedPath, microPath, voidPath);
            return ApplyOutcome.Fail("配置解析失败，未写入任何文件：" + ex.Message, steps);
        }

        // 3) Microzello（用户目录，先写，回滚成本最低）。
        try
        {
            JsonConfigDocument.WriteAtomic(microPath, microNew);
            steps.Add("Microzello 配置已写入。");
        }
        catch (Exception ex)
        {
            DeleteUnreferencedFitted(plan.FittedPath, microPath, voidPath);
            return ApplyOutcome.Fail("写入 Microzello 配置失败，未改动任何配置：" + ex.Message, steps);
        }

        // 4) VoidVolker（ProgramData，通常需要提权）。
        ElevationResult? elevation = null;
        string? inProcessError = null;

        if (_requiresElevation(voidPath))
        {
            elevation = _elevation.Run(plan.FittedPath);

            if (elevation.Cancelled)
            {
                // UAC 被拒时子进程根本没起来，裁切图可以安全清理；
                // 但 Microzello 已经写过，是否"保持不变"取决于回滚是否真的成功。
                RestoreToOriginal(microPath, microRaw, notRestored, needsManual);
                DeleteUnreferencedFitted(plan.FittedPath, microPath, voidPath);

                bool fullyRestored = notRestored.Count == 0 && needsManual.Count == 0;
                if (!fullyRestored)
                {
                    steps.Add("Microzello 配置未能恢复，详见未恢复/待确认列表。");
                }

                return new ApplyOutcome
                {
                    Cancelled = true,
                    Summary = fullyRestored
                        ? "已取消：没有获得管理员授权，两处配置已恢复到应用前的内容。"
                        : "已取消：没有获得管理员授权，但恢复未完成，请按下列文件手动检查。",
                    Steps = steps,
                    NotRestored = notRestored,
                    NeedsManualCheck = needsManual,
                };
            }

            steps.Add(elevation.ResultLost
                ? "提权子进程未返回可信结果，改为读回实际配置判断。"
                : elevation.Ok
                    ? "提权子进程报告成功，读回核对中。"
                    : "提权子进程报告失败：" + elevation.Detail + "，读回核对中。");
        }
        else
        {
            try
            {
                JsonConfigDocument.WriteAtomic(voidPath, voidNew);
                steps.Add("VoidVolker 配置已写入（当前权限可写）。");
            }
            catch (Exception ex)
            {
                inProcessError = ex.Message;
                steps.Add("VoidVolker 配置写入失败：" + ex.Message);
            }
        }

        // 5) 一律读回两份实际配置，再下结论（子进程结果丢失时也能判对）。
        bool microOk = MicrozelloConfig.Verify(microPath, plan.Secondary, plan.SourceImagePath, out string microDetail);
        bool voidOk = VoidVolkerConfig.Verify(voidPath, plan.FittedPath, out string voidDetail);
        steps.Add($"读回核对：Microzello={(microOk ? "符合预期" : "未达预期")}（{microDetail}），VoidVolker={(voidOk ? "符合预期" : "未达预期")}（{voidDetail}）");

        if (microOk && voidOk)
        {
            if (elevation is { ResultLost: true })
            {
                warnings.Add("提权子进程没有返回可信结果，但读回两份配置均已生效。");
            }
            if (elevation is { MayStillBeRunning: true })
            {
                warnings.Add("提权子进程超时且未能确认结束；配置已读回生效，但后台可能仍有残留进程。");
            }

            if (ProcessIsRunning("LockScreenWallpaper"))
            {
                warnings.Add("Microzello 会在下次锁屏时重新读取配置，无需重启托盘程序。");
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
                NeedsManualCheck = needsManual,
            };
        }

        // 6) 没达到预期：按实际配置恢复，并逐条说明结果。
        bool childMayStillRun = elevation?.MayStillBeRunning == true;
        string reason = BuildFailureReason(elevation, inProcessError, microOk, voidOk);

        RestoreToOriginal(microPath, microRaw, notRestored, needsManual);

        if (childMayStillRun)
        {
            // 子进程可能仍在运行：它随时可能提交 VoidVolker 配置并引用这张裁切图，
            // 所以既不回滚该配置（会与子进程写入打架），也不删除裁切图。
            needsManual.Add($"{voidPath}（提权子进程可能仍在运行，状态待确认，未做回滚）");
            warnings.Add("裁切图已保留未删除：提权子进程可能仍在运行并引用它。");
            steps.Add("已保留裁切图，等待确认提权进程是否结束。");
        }
        else
        {
            RestoreToOriginal(voidPath, voidRaw, notRestored, needsManual);
            DeleteUnreferencedFitted(plan.FittedPath, microPath, voidPath);
        }

        if (notRestored.Count == 0 && needsManual.Count == 0)
        {
            steps.Add("两份配置已恢复到应用前的内容。");
        }

        return ApplyOutcome.Fail(reason, steps, notRestored, needsManual);
    }

    private static string BuildFailureReason(ElevationResult? elevation, string? inProcessError, bool microOk, bool voidOk)
    {
        if (elevation is { Cancelled: true })
        {
            return "已取消：没有获得管理员授权。";
        }
        if (elevation is { MayStillBeRunning: true })
        {
            return "提权子进程超时且未能确认结束，VoidVolker 配置状态待确认，未做完整回滚。";
        }
        if (!microOk)
        {
            return "Microzello 配置读回未达预期，已按实际配置回滚。";
        }
        if (elevation is { ResultLost: true })
        {
            return "提权子进程未返回可信结果，且读回 VoidVolker 配置未生效，已按实际配置回滚。";
        }
        if (elevation is { Ok: false })
        {
            return "VoidVolker 写入未成功：" + elevation.Detail + "。已按实际配置回滚。";
        }
        if (inProcessError is not null)
        {
            return "VoidVolker 写入失败：" + inProcessError + "。已按实际配置回滚。";
        }
        if (!voidOk)
        {
            return "VoidVolker 配置读回未达预期，已按实际配置回滚。";
        }
        return "应用未完成，已按实际配置回滚。";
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

    /// <summary>
    /// 把某个配置恢复到应用前的内容，并验证恢复结果。
    /// 读不到、已是原文、恢复失败、恢复后不一致，分别给出对应结论。
    /// </summary>
    private static void RestoreToOriginal(string path, string rawOriginal, List<string> notRestored, List<string> needsManual)
    {
        string? now;
        try
        {
            now = JsonConfigDocument.ReadRaw(path);
        }
        catch (Exception ex)
        {
            needsManual.Add($"{path}（无法读取，状态未知：{ex.Message}）");
            return;
        }

        if (now is null)
        {
            needsManual.Add($"{path}（文件已不存在，无法自动恢复）");
            return;
        }

        if (string.Equals(now, rawOriginal, StringComparison.Ordinal))
        {
            return; // 本来就是原内容，无需写入。
        }

        if (!ConfigFiles.TryRestore(path, rawOriginal, out string restoreError))
        {
            notRestored.Add($"{path}（{restoreError}）");
            return;
        }

        try
        {
            string after = JsonConfigDocument.ReadRaw(path) ?? string.Empty;
            if (!string.Equals(after, rawOriginal, StringComparison.Ordinal))
            {
                notRestored.Add($"{path}（恢复后内容与原文不一致）");
            }
        }
        catch (Exception ex)
        {
            notRestored.Add($"{path}（恢复后无法读回：{ex.Message}）");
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
