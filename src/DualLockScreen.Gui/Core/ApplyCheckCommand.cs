using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Encodings.Web;

namespace DualLockScreen.Core;

/// <summary>
/// 无界面的应用流程自检：成功 / 取消 / 写入被拒回滚 / 换图失败不覆盖旧图 四条路径都走 ApplyService 的真实代码。
/// 必须带 --config-root，否则直接拒绝，避免误改系统配置。
/// </summary>
internal static class ApplyCheckCommand
{
    private static readonly JsonSerializerOptions ReportOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static int Run(CliOptions options)
    {
        var checks = new JsonArray();
        var report = new JsonObject();

        int Finish(bool ok, string summary)
        {
            report["ok"] = ok;
            report["summary"] = summary;
            report["checks"] = checks;
            string json = report.ToJsonString(ReportOptions);
            if (!string.IsNullOrWhiteSpace(options.ResultPath))
            {
                string? dir = Path.GetDirectoryName(Path.GetFullPath(options.ResultPath));
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllText(options.ResultPath, json);
            }
            Console.WriteLine();
            Console.WriteLine(json);
            return ok ? 0 : 1;
        }

        void Add(string name, bool pass, string detail, JsonObject? extra = null)
        {
            var item = new JsonObject
            {
                ["name"] = name,
                ["pass"] = pass,
                ["detail"] = detail,
            };
            if (extra is not null)
            {
                item["evidence"] = extra;
            }
            checks.Add(item);
        }

        if (string.IsNullOrWhiteSpace(options.ConfigRoot))
        {
            return Finish(false, "缺少 --config-root：自检会写配置，必须显式指定临时目录。");
        }
        if (string.IsNullOrWhiteSpace(options.ImagePath) || !File.Exists(options.ImagePath))
        {
            return Finish(false, "缺少 --image 或图片不存在。");
        }

        var context = new ConfigContext(options.ConfigRoot);
        var service = new ApplyService(context);
        var displays = DisplayLayout.Load();
        var (primary, secondary, secondaries) = DisplayLayout.Split(displays);

        report["image"] = Path.GetFullPath(options.ImagePath);
        report["displays"] = new JsonArray(displays.Select(d => (JsonNode)new JsonObject
        {
            ["device"] = d.DeviceName,
            ["name"] = d.FriendlyName,
            ["primary"] = d.IsPrimary,
            ["width"] = d.Width,
            ["height"] = d.Height,
        }).ToArray());

        if (secondary is null && !string.IsNullOrWhiteSpace(options.SecondarySize))
        {
            if (!TryParseSize(options.SecondarySize, out int width, out int height))
            {
                return Finish(false, "--secondary 格式应为 宽x高，例如 2560x1600。");
            }
            secondary = new DisplayInfo
            {
                DeviceName = @"\\.\DISPLAY9",
                FriendlyName = "模拟副屏",
                IsPrimary = false,
                Bounds = new Rectangle(0, 0, width, height),
                Index = 1,
            };
            secondaries = new[] { secondary };
            report["secondarySimulated"] = true;
        }

        if (secondary is null)
        {
            return Finish(false, "未检测到副屏，且未提供 --secondary 模拟尺寸。");
        }

        report["secondary"] = new JsonObject
        {
            ["device"] = secondary.DeviceName,
            ["width"] = secondary.Width,
            ["height"] = secondary.Height,
        };

        SeedStubConfigs(context);

        ApplyPlan? planA = service.BuildPlan(options.ImagePath, secondary);
        if (planA is null)
        {
            return Finish(false, "无法读取源图片。");
        }

        string imageBPath = Path.Combine(Path.GetFullPath(options.ConfigRoot), "image-b.png");
        CreateImageB(imageBPath);
        ApplyPlan? planB = service.BuildPlan(imageBPath, secondary);
        if (planB is null)
        {
            return Finish(false, "无法生成第二张测试图片。");
        }

        report["imageB"] = imageBPath;
        report["source"] = new JsonObject { ["width"] = planA.SourceWidth, ["height"] = planA.SourceHeight };
        Rectangle cover = WallpaperFit.ComputeCoverRect(planA.SourceWidth, planA.SourceHeight, secondary.Width, secondary.Height);
        report["coverRect"] = new JsonObject
        {
            ["x"] = cover.X,
            ["y"] = cover.Y,
            ["width"] = cover.Width,
            ["height"] = cover.Height,
            ["scale"] = Math.Round(Math.Max((double)secondary.Width / planA.SourceWidth, (double)secondary.Height / planA.SourceHeight), 6),
        };

        string microBefore = JsonConfigDocument.ReadRaw(context.MicrozelloConfigPath) ?? string.Empty;
        string voidBefore = JsonConfigDocument.ReadRaw(context.VoidVolkerConfigPath) ?? string.Empty;

        // 1. 取消：不写任何文件
        ApplyOutcome cancel = service.Apply(planA, _ => false, allowElevation: false);
        bool cancelUnchanged = RawEquals(context.MicrozelloConfigPath, microBefore) && RawEquals(context.VoidVolkerConfigPath, voidBefore);
        Add("取消时保留原配置", cancel.Cancelled && cancelUnchanged,
            cancelUnchanged ? "两处配置文件内容未变化" : "配置文件被改动");

        // 2. 成功：生成裁切图 + 写入两处配置
        ApplyOutcome success = service.Apply(planA, _ => true, allowElevation: false);
        bool fittedAOk = false;
        string fittedADetail = "未生成";
        if (File.Exists(planA.FittedPath))
        {
            using var fitted = WallpaperFit.LoadUnlocked(planA.FittedPath);
            fittedAOk = fitted.Width == secondary.Width && fitted.Height == secondary.Height;
            fittedADetail = $"{Path.GetFileName(planA.FittedPath)} = {fitted.Width}×{fitted.Height}";
        }
        Add("应用成功并生成副屏裁切图", success.Success && fittedAOk, fittedADetail);

        bool microWritten = MicrozelloConfig.Verify(context.MicrozelloConfigPath, secondary, planA.SourceImagePath, out string microDetail);
        bool voidWritten = VoidVolkerConfig.Verify(context.VoidVolkerConfigPath, planA.FittedPath, out string voidDetail);
        Add("Microzello 配置写入原图路径", microWritten, microDetail);
        Add("VoidVolker 配置写入裁切副本路径", voidWritten, voidDetail);

        string microAfterA = JsonConfigDocument.ReadRaw(context.MicrozelloConfigPath) ?? string.Empty;
        string voidAfterA = JsonConfigDocument.ReadRaw(context.VoidVolkerConfigPath) ?? string.Empty;
        Add("保留上游其它字段（RunAtStartup / screens）",
            microAfterA.Contains("RunAtStartup", StringComparison.Ordinal) && voidAfterA.Contains("\"screens\"", StringComparison.Ordinal),
            "Microzello 含 RunAtStartup，VoidVolker 含 screens 数组");

        string shaA = File.Exists(planA.FittedPath) ? Hashing.Sha256File(planA.FittedPath) : "(missing)";
        report["artifacts"] = new JsonObject
        {
            ["fittedA"] = planA.FittedPath,
            ["fittedB"] = planB.FittedPath,
            ["sha256FittedA"] = shaA,
        };

        // 3. VoidVolker 配置设为只读 → 写入被拒，Microzello 已写入的内容必须回滚
        var voidFile = new FileInfo(context.VoidVolkerConfigPath);
        ApplyOutcome blocked;
        bool blockedUnchanged;
        try
        {
            voidFile.IsReadOnly = true;
            blocked = service.Apply(planA, _ => true, allowElevation: false);
            blockedUnchanged = RawEquals(context.MicrozelloConfigPath, microAfterA) && RawEquals(context.VoidVolkerConfigPath, voidAfterA);
        }
        finally
        {
            voidFile.IsReadOnly = false;
        }

        Add("VoidVolker 写入被拒时回滚到原配置",
            !blocked.Success && !blocked.Cancelled && blockedUnchanged,
            blocked.Success ? "写入未失败，该路径未被触发" : $"{blocked.Summary} / {(blockedUnchanged ? "两份配置与失败前一致" : "配置被改动，回滚不完整")}");

        // 4. 回归：A 已成功应用后换图 B，写入失败不得覆盖 A 的裁切图，也不得改动 A 的配置
        ApplyOutcome regression;
        bool shaUnchanged;
        bool configsUnchanged;
        bool distinctFile;
        try
        {
            voidFile.IsReadOnly = true;
            regression = service.Apply(planB, _ => true, allowElevation: false);
            shaUnchanged = File.Exists(planA.FittedPath) && string.Equals(Hashing.Sha256File(planA.FittedPath), shaA, StringComparison.OrdinalIgnoreCase);
            configsUnchanged = RawEquals(context.MicrozelloConfigPath, microAfterA) && RawEquals(context.VoidVolkerConfigPath, voidAfterA);
            distinctFile = !string.Equals(planA.FittedPath, planB.FittedPath, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            voidFile.IsReadOnly = false;
        }

        Add("换图失败不覆盖旧裁切图（A→B 回归）",
            !regression.Success && shaUnchanged && configsUnchanged && distinctFile,
            regression.Success
                ? "换图竟然成功了，回归前提不成立"
                : $"失败=是，A 图 SHA 不变={(shaUnchanged ? "是" : "否")}，两份原配置一致={(configsUnchanged ? "是" : "否")}，B 使用独立文件名={(distinctFile ? "是" : "否")}",
            new JsonObject
            {
                ["sha256FittedAAfter"] = File.Exists(planA.FittedPath) ? Hashing.Sha256File(planA.FittedPath) : "(missing)",
                ["sha256FittedABefore"] = shaA,
                ["configsUnchanged"] = configsUnchanged,
                ["distinctFittedNames"] = distinctFile,
                ["summary"] = regression.Summary,
            });

        // 5. 回滚失败时必须点名具体文件
        string probeFile = Path.Combine(Path.GetFullPath(options.ConfigRoot), "rollback-probe.json");
        File.WriteAllText(probeFile, "{ \"marker\": \"original\" }");
        bool reported;
        string reportDetail;
        try
        {
            File.SetAttributes(probeFile, FileAttributes.ReadOnly);
            reported = !ConfigFiles.TryRestore(probeFile, "{ \"marker\": \"restored\" }", out string error);
            reportDetail = reported ? "恢复失败并被记录：" + error : "恢复竟然成功了，无法验证该分支";
        }
        finally
        {
            File.SetAttributes(probeFile, FileAttributes.Normal);
            try
            {
                File.Delete(probeFile);
            }
            catch
            {
                // 忽略清理失败。
            }
        }
        Add("回滚失败会点名未恢复的文件", reported, reportDetail);

        // 6. 提权子进程的边界：伪造一个指向其它文件的计划，必须被拒绝且不产生任何写入
        string rootPath = Path.GetFullPath(options.ConfigRoot!);
        string victim = Path.Combine(rootPath, "not-the-config.json");
        string elevatedPlanPath = Path.Combine(rootPath, "elevated-plan.json");
        string elevatedResultPath = Path.Combine(rootPath, "elevated-result.json");

        File.WriteAllText(victim, "{ \"marker\": \"untouched\" }");
        var tamperedPlan = new JsonObject
        {
            ["target"] = victim,
            ["expectedContent"] = "{ \"marker\": \"untouched\" }",
            ["newContent"] = "{ \"marker\": \"tampered\" }",
            ["resultPath"] = elevatedResultPath,
        };
        File.WriteAllText(elevatedPlanPath, tamperedPlan.ToJsonString(ReportOptions));
        int tamperedExit = ElevatedConfigWriter.Run(elevatedPlanPath, options.ConfigRoot);
        bool victimUntouched = File.ReadAllText(victim).Contains("untouched", StringComparison.Ordinal);
        Add("提权子进程拒绝非确认配置路径", tamperedExit != 0 && victimUntouched,
            $"退出码={tamperedExit}，目标文件未被改动={(victimUntouched ? "是" : "否")}");

        // 7. 正例：计划指向已确认的 VoidVolker 配置时，同一段写入逻辑生效（临时目录可写，无需真的提权）
        string voidRawNow = JsonConfigDocument.ReadRaw(context.VoidVolkerConfigPath) ?? string.Empty;
        var legitPlan = new JsonObject
        {
            ["target"] = context.VoidVolkerConfigPath,
            ["expectedContent"] = voidRawNow,
            ["newContent"] = VoidVolkerConfig.Compose(voidRawNow, planA.FittedPath),
            ["resultPath"] = elevatedResultPath,
        };
        File.WriteAllText(elevatedPlanPath, legitPlan.ToJsonString(ReportOptions));
        int legitExit = ElevatedConfigWriter.Run(elevatedPlanPath, options.ConfigRoot);
        bool legitWritten = VoidVolkerConfig.Verify(context.VoidVolkerConfigPath, planA.FittedPath, out string legitDetail);
        ConfigFiles.TryRestore(context.VoidVolkerConfigPath, voidRawNow, out _);
        Add("提权子进程只更新已确认的 VoidVolker 配置", legitExit == 0 && legitWritten,
            $"退出码={legitExit}，{legitDetail}");

        foreach (string temp in new[] { victim, elevatedPlanPath, elevatedResultPath })
        {
            try
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
            catch
            {
                // 临时文件清理失败不影响结论。
            }
        }

        bool allPassed = checks.All(c => (c as JsonObject)?["pass"]?.GetValue<bool>() == true);
        return Finish(allPassed, allPassed ? "全部检查通过" : "存在未通过的检查");
    }

    private static bool RawEquals(string path, string expected) =>
        string.Equals(JsonConfigDocument.ReadRaw(path) ?? string.Empty, expected, StringComparison.Ordinal);

    /// <summary>在临时目录生成第二张测试图（内容与示例图不同，用于验证"换图不覆盖"）。</summary>
    private static void CreateImageB(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var bitmap = new Bitmap(1920, 1080);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            using var brush = new LinearGradientBrush(
                new Rectangle(0, 0, 1920, 1080),
                Color.FromArgb(122, 44, 18),
                Color.FromArgb(16, 82, 64),
                35f);
            graphics.FillRectangle(brush, 0, 0, 1920, 1080);
            using var font = new Font("Segoe UI", 120, FontStyle.Bold, GraphicsUnit.Pixel);
            graphics.DrawString("IMAGE B", font, Brushes.WhiteSmoke, 140, 440);
        }
        bitmap.Save(path, ImageFormat.Png);
    }

    /// <summary>在临时目录里铺一份"假装已安装"的配置，验证流程而不碰系统配置。</summary>
    private static void SeedStubConfigs(ConfigContext context)
    {
        if (!File.Exists(context.MicrozelloConfigPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(context.MicrozelloConfigPath)!);
            File.WriteAllText(context.MicrozelloConfigPath,
                """
                {
                  "DefaultImagePath": "C:\\Temp\\previous-original.png",
                  "PerMonitorImages": {},
                  "RunAtStartup": true
                }
                """);
        }

        if (!File.Exists(context.VoidVolkerConfigPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(context.VoidVolkerConfigPath)!);
            File.WriteAllText(context.VoidVolkerConfigPath,
                """
                {
                  "wallpaper": "C:\\Temp\\previous-filled.png",
                  "wallpaperMode": "one",
                  "screens": []
                }
                """);
        }
    }

    private static bool TryParseSize(string text, out int width, out int height)
    {
        width = 0;
        height = 0;
        string[] parts = text.ToLowerInvariant().Split('x', '×', '*');
        return parts.Length == 2
               && int.TryParse(parts[0].Trim(), out width)
               && int.TryParse(parts[1].Trim(), out height)
               && width > 0
               && height > 0;
    }
}
